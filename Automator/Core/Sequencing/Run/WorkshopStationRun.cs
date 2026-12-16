using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Automator.Core.GameData;
using Automator.Core.Workshop;
using Automator.Integrations.Vnavmesh;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Component.GUI;
using GameObjectStruct = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;

namespace Automator.Core.Sequencing.Run;

/// <summary>
/// What the two workshop steps share: get to the FC workshop (the same trip crafting makes), walk with vnavmesh to
/// the fabrication station, interact with it, and then hand over to the step's own loop once its menu (or the
/// material window) is up. Knows how to pause and stop without leaving a workshop window open, and never picks
/// "Discontinue project": <see cref="PickMenuEntry"/> refuses it whatever the caller asks for.
/// </summary>
public abstract unsafe class WorkshopStationRun : IStepRun
{
    /// <summary>How close to the station the game lets the character interact with it.</summary>
    private const float InteractRange = 4.5f;

    /// <summary>The longest a pause waits for the workshop windows to be gone.</summary>
    private static readonly TimeSpan SettleLimit = TimeSpan.FromSeconds(10);

    /// <summary>How long nothing of the workshop must have been open for a pause to be at rest.</summary>
    private static readonly TimeSpan SettleClear = TimeSpan.FromSeconds(1);

    /// <summary>The longest the station may stay busy (an event, a cutscene) while it's being opened.</summary>
    private static readonly TimeSpan BusyCap = TimeSpan.FromMinutes(3);

    /// <summary>Walk until this close, a little inside <see cref="InteractRange"/> so a small drift doesn't undo it.</summary>
    private const float WalkedRange = 3.5f;

    private static readonly TimeSpan WalkTimeout = TimeSpan.FromSeconds(90);
    private static readonly TimeSpan MeshLimit = TimeSpan.FromMinutes(3);
    private static readonly TimeSpan FindTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan InteractRetry = TimeSpan.FromSeconds(4);
    private const int MaxInteractTries = 4;

    /// <summary>Conditions that mean an event, menu or cutscene is going and the character can't act.</summary>
    protected static readonly ConditionFlag[] BusyConditions =
    [
        ConditionFlag.OccupiedInEvent, ConditionFlag.OccupiedInQuestEvent, ConditionFlag.OccupiedInCutSceneEvent,
        ConditionFlag.WatchingCutscene, ConditionFlag.WatchingCutscene78, ConditionFlag.Occupied,
        ConditionFlag.Occupied30, ConditionFlag.Occupied33, ConditionFlag.Occupied38, ConditionFlag.Occupied39,
        ConditionFlag.BetweenAreas, ConditionFlag.BetweenAreas51, ConditionFlag.Casting,
    ];

    private enum Phase { Travel, Walk, Interact, Station }

    private readonly IStepRun travel;
    private readonly IObjectTable objects;
    private readonly VnavmeshIpc vnavmesh;
    private readonly ICondition condition;
    private readonly GameUi ui;
    private Phase phase;
    private DateTime phaseSince;
    private DateTime nextAction;
    private DateTime lastInteract;
    private DateTime? meshSince;
    private int interactTries;
    private bool failed;
    private bool finished;
    private StepOutcome finishOutcome = StepOutcome.Done;
    private bool paused;
    private bool settling;
    private DateTime settleSince;
    private DateTime? settleClearSince;
    private DateTime? busySince;
    private DateTime nextSkip;

    protected readonly WorkshopScreens Screens;
    protected readonly Action<LogLevel, string> Log;
    protected readonly Func<uint, string> ItemName;

    protected WorkshopStationRun(IStepRun travel, WorkshopScreens screens, GameUi ui, VnavmeshIpc vnavmesh, IObjectTable objects,
        ICondition condition, Func<uint, string> itemName, Action<LogLevel, string> log)
    {
        this.travel = travel;
        Screens = screens;
        this.ui = ui;
        this.vnavmesh = vnavmesh;
        this.objects = objects;
        this.condition = condition;
        ItemName = itemName;
        Log = log;
    }

    protected WorkshopStrings Strings => Screens.Strings;

    public string Status { get; protected set; } = "";
    public string? Message { get; protected set; }

    /// <summary>The time of the current tick.</summary>
    protected DateTime Now { get; private set; }

    // ---- What the step does at the station -------------------------------------------------------------------

    /// <summary>The station menu (or, when <paramref name="materialWindowOpen"/>, the material window) is up: begin the step's loop.</summary>
    protected abstract void OnStationOpen(bool materialWindowOpen, DateTime now);

    /// <summary>One tick of the step's loop at the station.</summary>
    protected abstract StepOutcome TickStation(DateTime now);

    /// <summary>A pause or stop: drop anything of the step's own that's in flight.</summary>
    protected virtual void OnInterrupted() { }

    /// <summary>
    /// Anything of the step's own (the merge's context menu or prompt) still closing, as text, or null once none is.
    /// Called every frame while pausing and after a stop or finish.
    /// </summary>
    protected virtual string? StillClosing(DateTime now) => null;

    // ---- IStepRun --------------------------------------------------------------------------------------------

    public void Start(DateTime now)
    {
        failed = false;
        finished = false;
        paused = false;
        settling = false;
        Screens.CancelExit(); // a previous step's windows are long closed; its exit mustn't shut this one's
        Now = now;
        BeginTrip(now);
    }

    private void BeginTrip(DateTime now)
    {
        interactTries = 0;
        meshSince = null;
        busySince = null;
        if (Screens.InWorkshop)
        {
            Enter(Phase.Walk, now);
            Status = "Walking to the fabrication station";
            return;
        }
        Enter(Phase.Travel, now);
        travel.Start(now);
        Status = travel.Status;
    }

    public StepOutcome Tick(DateTime now)
    {
        Now = now;
        if (failed) return StepOutcome.Failed;
        if (finished) return finishOutcome;

        if (phase == Phase.Travel)
        {
            var outcome = travel.Tick(now);
            Status = travel.Status;
            if (outcome == StepOutcome.Running) return outcome;
            if (outcome == StepOutcome.Failed) return Fail(travel.Message ?? "Couldn't get to the FC workshop.");
            if (travel.Message is { } m) Log(LogLevel.Info, m);
            if (!Screens.InWorkshop) return Fail("Couldn't get into the FC workshop.");
            Enter(Phase.Walk, now);
            return StepOutcome.Running;
        }

        // Past the trip, being anywhere but the workshop, or in a fight, ends it.
        var zoning = condition[ConditionFlag.BetweenAreas] || condition[ConditionFlag.BetweenAreas51];
        if (!zoning && !Screens.InWorkshop) return Fail("Left the FC workshop.");
        if (condition[ConditionFlag.InCombat]) return Fail("Stopped: the character is in combat.");

        if (now < nextAction) return StepOutcome.Running;
        return phase switch
        {
            Phase.Walk => TickWalk(now),
            Phase.Interact => TickInteract(now),
            _ => TickStation(now),
        };
    }

    public void Pause()
    {
        paused = true;
        if (phase == Phase.Travel)
        {
            travel.Pause();
            return;
        }
        vnavmesh.StopMoving();
        OnInterrupted();
        Screens.CloseAllNow();
        settling = true;
        settleSince = DateTime.Now;
        settleClearSince = null;
    }

    /// <summary>
    /// The controller asks every frame for as long as the pause lasts. Closes the workshop windows until none has been
    /// up for a second (or ten seconds have passed), then reports at rest: closing them for the whole pause would
    /// fight anything the user opens meanwhile.
    /// </summary>
    public string? Pausing(DateTime now)
    {
        if (phase == Phase.Travel) return travel.Pausing(now);
        if (!settling) return null;
        var open = Screens.Close(now) ?? StillClosing(now);
        if (open != null) settleClearSince = null;
        else settleClearSince ??= now;
        if (now - settleSince > SettleLimit || (settleClearSince is { } since && now - since >= SettleClear))
        {
            settling = false;
            return null;
        }
        return open != null ? $"closing {open}" : "making sure the workshop windows are closed";
    }

    public void Resume(DateTime now)
    {
        paused = false;
        settling = false;
        Now = now;
        if (phase == Phase.Travel)
        {
            travel.Resume(now);
            return;
        }
        // Wherever the pause left the character (another plugin may have moved it), start again from the way to the
        // station: opening it afresh is how the loop begins anyway.
        BeginTrip(now);
    }

    public void Stop()
    {
        if (phase == Phase.Travel) travel.Stop();
        vnavmesh.StopMoving();
        OnInterrupted();
        Screens.BeginExit(StillClosing);
    }

    // ---- Walking to the station ------------------------------------------------------------------------------

    private StepOutcome TickWalk(DateTime now)
    {
        var me = objects.LocalPlayer;
        var station = FindStation(out var distance);
        if (me == null) return StepOutcome.Running;
        if (station == null)
        {
            Status = "Looking for the fabrication station";
            return now - phaseSince > FindTimeout ? Fail("Couldn't find the fabrication station in the workshop.") : StepOutcome.Running;
        }
        // Close enough, or stopped within the game's interact range (vnavmesh may end its walk a little short of the target).
        if (distance <= WalkedRange || (distance <= InteractRange && !vnavmesh.Moving))
        {
            vnavmesh.StopMoving();
            Enter(Phase.Interact, now);
            return StepOutcome.Running;
        }
        Status = $"Walking to the fabrication station ({distance:0.0} y)";
        if (now - phaseSince > WalkTimeout) return Fail("Couldn't walk to the fabrication station.");
        if (vnavmesh.MeshProgress != null)
        {
            meshSince ??= now;
            if (now - meshSince > MeshLimit) return Fail("vnavmesh didn't finish mapping the workshop.");
            Status = "Waiting for vnavmesh to map the workshop";
            phaseSince = phaseSince.AddMilliseconds(500);
            nextAction = now.AddMilliseconds(500);
            return StepOutcome.Running;
        }
        if (!vnavmesh.Moving) vnavmesh.MoveCloseTo(station.Position, WalkedRange - 1f);
        nextAction = now.AddMilliseconds(500);
        return StepOutcome.Running;
    }

    // ---- Opening the station ---------------------------------------------------------------------------------

    private StepOutcome TickInteract(DateTime now)
    {
        Status = "Opening the fabrication station";
        if (Screens.StationMenu() is { } entries && Strings.IsStationMenu(entries))
        {
            EnterStation(false, now);
            return StepOutcome.Running;
        }
        // The material window can already be up (a loop picked up where the game is).
        if (Screens.MaterialWindow() != null)
        {
            EnterStation(true, now);
            return StepOutcome.Running;
        }
        if (IsBusy())
        {
            // An event or cutscene (the phase cutscene, after resuming) is going: skip it if it can be, and keep waiting
            // for it, but not forever.
            busySince ??= now;
            if (now - busySince > BusyCap) return Fail("The fabrication station didn't open (the character stayed busy for over three minutes).");
            phaseSince = now;
            TrySkipCutscene(now);
            return StepOutcome.Running;
        }
        if (AnyDialogOpen())
        {
            // A window is clearing; give it time, but not forever.
            if (now - phaseSince > TimeSpan.FromSeconds(40)) return Fail("The fabrication station didn't open (something else is open).");
            return StepOutcome.Running;
        }
        var station = FindStation(out var distance);
        if (station == null || distance > InteractRange)
        {
            // Pushed out of range (or the station isn't loaded): walk to it again.
            Enter(Phase.Walk, now);
            return StepOutcome.Running;
        }
        if (now - lastInteract < InteractRetry) return StepOutcome.Running;
        if (++interactTries > MaxInteractTries) return Fail("The fabrication station didn't open.");
        lastInteract = now;
        TargetSystem.Instance()->InteractWithObject((GameObjectStruct*)station.Address, false);
        nextAction = now.AddMilliseconds(600);
        return StepOutcome.Running;
    }

    /// <summary>Tries to skip the cutscene that's playing (at most once a second). True when one was skipped.</summary>
    protected bool TrySkipCutscene(DateTime now)
    {
        if (!condition[ConditionFlag.OccupiedInCutSceneEvent] || now < nextSkip) return false;
        nextSkip = now + TimeSpan.FromSeconds(1);
        if (!WorkshopScreens.TrySkipCutscene()) return false;
        Log(LogLevel.Info, "Skipping the cutscene");
        return true;
    }

    private void EnterStation(bool materialWindowOpen, DateTime now)
    {
        busySince = null;
        phase = Phase.Station;
        phaseSince = now;
        interactTries = 0;
        OnStationOpen(materialWindowOpen, now);
    }

    /// <summary>Back to opening the station, after <paramref name="delay"/>: for the loop's next look at its menu.</summary>
    protected void Reopen(DateTime now, TimeSpan delay)
    {
        phase = Phase.Interact;
        phaseSince = now;
        interactTries = 0;
        nextAction = now + delay;
        Status = "Opening the fabrication station";
    }

    /// <summary>Whether any of the windows that would be in the way of the station menu is up.</summary>
    protected bool AnyDialogOpen()
        => ui.IsVisible("SelectString") || ui.IsVisible("SelectYesno") || ui.IsVisible(WorkshopScreens.RequestWindow)
           || ui.IsVisible("Talk") || ui.IsVisible(WorkshopScreens.CraftingLogWindow);

    protected bool InCondition(ConditionFlag flag) => condition[flag];

    protected bool IsBusy() => BusyConditions.Any(c => condition[c]);

    protected bool Paused => paused;

    // ---- Menu and prompt helpers -----------------------------------------------------------------------------

    /// <summary>
    /// Picks an entry of the open station menu. Refuses "Discontinue project": it's never a thing this plugin does,
    /// so no code path can reach it. Returns false (and picks nothing) when refused or the menu has gone.
    /// </summary>
    protected bool PickMenuEntry(IReadOnlyList<string> entries, int index)
    {
        if (index < 0 || index >= entries.Count) return false;
        if (Strings.MenuDiscontinue.IsMatch(entries[index]))
        {
            Log(LogLevel.Error, "Refused to pick \"Discontinue project\" at the fabrication station.");
            return false;
        }
        var menu = ui.Ready("SelectString");
        if (menu == null) return false;
        GameUi.Fire(menu, index);
        return true;
    }

    /// <summary>Closes the station menu with its "Nothing" entry (or as the game's close button does).</summary>
    protected void CloseMenu(IReadOnlyList<string> entries)
    {
        var menu = ui.Ready("SelectString");
        if (menu == null) return;
        var nothing = entries.ToList().FindIndex(Strings.MenuNothing.IsMatch);
        GameUi.Fire(menu, nothing >= 0 ? nothing : -1);
    }

    /// <summary>Answers the open Yes/No window.</summary>
    protected void Answer(bool yes)
    {
        var yesno = ui.Ready("SelectYesno");
        if (yesno != null) GameUi.Fire(yesno, yes ? 0 : 1);
    }

    // ---- Ending ----------------------------------------------------------------------------------------------

    protected StepOutcome Fail(string message)
    {
        Message = message;
        failed = true;
        vnavmesh.StopMoving();
        OnInterrupted();
        Screens.BeginExit(StillClosing);
        return StepOutcome.Failed;
    }

    /// <summary>Ends the step: Done, or DoneWithWarning when <paramref name="warning"/> (something wasn't done or went wrong).</summary>
    protected StepOutcome Finish(string message, bool warning = false)
    {
        Message = message;
        finished = true;
        finishOutcome = warning ? StepOutcome.DoneWithWarning : StepOutcome.Done;
        OnInterrupted();
        Screens.BeginExit(StillClosing);
        return finishOutcome;
    }

    private void Enter(Phase next, DateTime now)
    {
        phase = next;
        phaseSince = now;
        nextAction = DateTime.MinValue;
    }

    /// <summary>The nearest fabrication station and how far it is, or null when none is loaded.</summary>
    private IGameObject? FindStation(out float distance)
    {
        distance = float.MaxValue;
        var me = objects.LocalPlayer;
        if (me == null) return null;
        IGameObject? best = null;
        foreach (var o in objects)
        {
            if (o.ObjectKind != ObjectKind.EventObj || !WorkshopScreens.StationIds.Contains(o.BaseId)) continue;
            // Flat distance, as the game measures interacting (a station on a platform is a little above or below).
            var d = Vector2.Distance(new Vector2(me.Position.X, me.Position.Z), new Vector2(o.Position.X, o.Position.Z));
            if (d >= distance) continue;
            distance = d;
            best = o;
        }
        return best;
    }
}

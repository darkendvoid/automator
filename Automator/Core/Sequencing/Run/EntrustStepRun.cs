using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Automator.Core.GameData;
using Automator.Core.Selling;
using Automator.Integrations.AutoRetainer;
using Automator.Integrations.Vnavmesh;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Component.GUI;
using GameObjectStruct = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;

namespace Automator.Core.Sequencing.Run;

/// <summary>
/// Entrust to Retainers: AutoRetainer's Quick Entrust, run from a sequence. At a summoning bell of the Retainer Location
/// For Buy/Sell, each retainer with an entrust plan in AutoRetainer, and something in the bags that plan takes, is called
/// and AutoRetainer's entrust task moves the items; Automator does the travelling, the bell and the retainer menus
/// around it (AutoRetainer only entrusts once a retainer's menu is open). When nothing in the bags matches a plan the
/// bell isn't visited at all.
/// </summary>
public sealed unsafe class EntrustStepRun : IStepRun
{
    private static readonly TimeSpan Throttle = TimeSpan.FromMilliseconds(450);
    private static readonly TimeSpan PhaseTimeout = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan WalkTimeout = TimeSpan.FromSeconds(90);

    /// <summary>How long AutoRetainer gets to show it has started entrusting.</summary>
    private static readonly TimeSpan StartLimit = TimeSpan.FromSeconds(8);

    /// <summary>How long one retainer's entrusting may take (a big plan moves many stacks, one at a time).</summary>
    private static readonly TimeSpan EntrustLimit = TimeSpan.FromMinutes(10);

    private const float InteractRange = 3f;

    private enum Phase { Travel, FindBell, Walk, Interact, AtList, OpenRetainer, Entrusting, LeaveRetainer, LeaveBell, Finished }

    private readonly AutoRetainerEntrust entrust;
    private readonly AutoRetainerIpc ipc;
    private readonly IStepRun? travel;
    private readonly RetainerScreens screens;
    private readonly RetainerExit exit;
    private readonly GameUi ui;
    private readonly VnavmeshIpc vnavmesh;
    private readonly IObjectTable objects;
    private readonly Action<LogLevel, string> log;

    private Phase phase;
    private DateTime phaseSince;
    private DateTime nextAction;
    private IGameObject? bell;
    private bool failed;
    private StepOutcome result = StepOutcome.Done;

    private readonly HashSet<string> done = new();
    private string? retainerName;
    private bool started;
    private bool sawBusy;
    private uint freeBefore;
    private int retainersDone;
    private int slotsFreed;

    public EntrustStepRun(AutoRetainerEntrust entrust, AutoRetainerIpc ipc, IStepRun? travel, RetainerScreens screens,
        RetainerExit exit, GameUi ui, VnavmeshIpc vnavmesh, IObjectTable objects, Action<LogLevel, string> log)
    {
        this.entrust = entrust;
        this.ipc = ipc;
        this.travel = travel;
        this.screens = screens;
        this.exit = exit;
        this.ui = ui;
        this.vnavmesh = vnavmesh;
        this.objects = objects;
        this.log = log;
    }

    public string Status { get; private set; } = "";
    public string? Message { get; private set; }

    // ---------------------------------------------------------------- lifecycle

    public void Start(DateTime now)
    {
        failed = false;
        done.Clear();
        var plans = entrust.Plans();
        if (plans == null)
        {
            Fail("Couldn't read AutoRetainer's entrust plans: is AutoRetainer loaded, and the character logged in? " +
                 "(An AutoRetainer update may also have changed them.)");
            return;
        }
        if (plans.All(p => p.Plan == null))
        {
            Message = "Entrust to Retainers: none of this character's retainers has an entrust plan. Set one for each " +
                      "retainer in AutoRetainer (its retainer settings), as Quick Entrust needs.";
            result = StepOutcome.DoneWithWarning;
            Enter(Phase.Finished, now);
            return;
        }
        if (!plans.Any(p => p.HasItems))
        {
            Message = "Entrust to Retainers: nothing in the bags matches a retainer's entrust plan; not going to the bell.";
            Enter(Phase.Finished, now);
            return;
        }
        var waiting = string.Join(", ", plans.Where(p => p.HasItems).Select(p => $"{p.Retainer} ({p.Plan})"));
        log(LogLevel.Info, $"Entrusting to {waiting}");
        if (travel != null)
        {
            travel.Start(now);
            Enter(Phase.Travel, now);
        }
        else
        {
            Enter(Phase.FindBell, now);
        }
    }

    public StepOutcome Tick(DateTime now)
    {
        if (failed) return StepOutcome.Failed;
        if (phase == Phase.Finished) return result;
        if (exit.IsActive) return StepOutcome.Running;
        if (phase != Phase.Travel && now < nextAction) return StepOutcome.Running;

        try
        {
            return phase switch
            {
                Phase.Travel => TickTravel(now),
                Phase.FindBell => TickFindBell(now),
                Phase.Walk => TickWalk(now),
                Phase.Interact => TickInteract(now),
                Phase.AtList => TickAtList(now),
                Phase.OpenRetainer => TickOpenRetainer(now),
                Phase.Entrusting => TickEntrusting(now),
                Phase.LeaveRetainer => TickLeaveRetainer(now),
                _ => TickLeaveBell(now),
            };
        }
        catch (Exception ex)
        {
            return Fail($"Entrusting hit an error: {ex.Message}");
        }
    }

    public void Pause()
    {
        if (phase == Phase.Travel) travel?.Pause();
        Abandon();
    }

    /// <summary>Starts over at the bell; retainers already done aren't called again.</summary>
    public void Resume(DateTime now)
    {
        if (phase == Phase.Travel)
        {
            travel?.Resume(now);
            return;
        }
        if (phase == Phase.Finished) return;
        Enter(Phase.FindBell, now);
    }

    public void Stop()
    {
        if (phase == Phase.Travel) travel?.Stop();
        Abandon();
    }

    /// <summary>Stops AutoRetainer's entrusting if it's under way, and leaves the bell.</summary>
    private void Abandon()
    {
        vnavmesh.StopMoving();
        if (phase == Phase.Entrusting)
        {
            ipc.AbortAllTasks();
            // That retainer gets another go after a pause.
            if (retainerName != null) done.Remove(retainerName);
        }
        // Leaving closes a retainer inventory window a stopped entrust left open.
        if (screens.AtBell) exit.Begin();
    }

    // ---------------------------------------------------------------- getting to the bell

    private StepOutcome TickTravel(DateTime now)
    {
        var outcome = travel!.Tick(now);
        Status = travel.Status;
        if (outcome == StepOutcome.Running) return outcome;
        if (outcome == StepOutcome.Failed) return Fail(travel.Message ?? "Couldn't get to the retainer location.");
        Enter(Phase.FindBell, now);
        return StepOutcome.Running;
    }

    private StepOutcome TickFindBell(DateTime now)
    {
        Status = "Looking for a summoning bell";
        if (ui.Ready("RetainerList") != null)
        {
            Enter(Phase.AtList, now);
            return StepOutcome.Running;
        }
        var me = objects.LocalPlayer;
        if (me == null) return StepOutcome.Running;
        bell = objects
            .Where(o => o.ObjectKind is ObjectKind.EventObj or ObjectKind.HousingEventObject && o.IsTargetable
                        && string.Equals(o.Name.TextValue, screens.Texts.BellName, StringComparison.OrdinalIgnoreCase))
            .OrderBy(o => Vector3.DistanceSquared(o.Position, me.Position))
            .FirstOrDefault();
        if (bell != null)
        {
            Enter(Phase.Walk, now);
            return StepOutcome.Running;
        }
        return now - phaseSince > TimeSpan.FromSeconds(10)
            ? Fail("No summoning bell near the character. Is there one at the Retainer Location For Buy/Sell?")
            : StepOutcome.Running;
    }

    private StepOutcome TickWalk(DateTime now)
    {
        var me = objects.LocalPlayer;
        if (me == null || bell == null) return StepOutcome.Running;
        var distance = Vector3.Distance(me.Position, bell.Position);
        Status = $"Walking to the summoning bell ({distance:0.0} y)";
        if (distance <= InteractRange)
        {
            vnavmesh.StopMoving();
            Enter(Phase.Interact, now);
            return StepOutcome.Running;
        }
        if (now - phaseSince > WalkTimeout) return Fail("Couldn't reach the summoning bell.");
        if (!vnavmesh.Moving)
        {
            if (!vnavmesh.MoveCloseTo(bell.Position, InteractRange - 0.5f) && now - phaseSince > TimeSpan.FromSeconds(5))
                return Fail("vnavmesh couldn't walk to the summoning bell (is vnavmesh installed?).");
            Wait(now, 1500);
        }
        return StepOutcome.Running;
    }

    private StepOutcome TickInteract(DateTime now)
    {
        Status = "Opening the summoning bell";
        if (ui.Ready("RetainerList") != null)
        {
            Enter(Phase.AtList, now);
            return StepOutcome.Running;
        }
        if (now - phaseSince > PhaseTimeout) return Fail("The summoning bell didn't open.");
        if (!screens.AtBell && bell != null)
        {
            TargetSystem.Instance()->InteractWithObject((GameObjectStruct*)bell.Address);
            Wait(now, 2000);
        }
        return StepOutcome.Running;
    }

    // ---------------------------------------------------------------- retainers

    /// <summary>The next retainer whose plan takes something from the bags, or the bell is done.</summary>
    private StepOutcome TickAtList(DateTime now)
    {
        var addon = ui.Ready("RetainerList");
        if (addon == null)
        {
            if (now - phaseSince > PhaseTimeout) return Fail("The retainer list didn't open.");
            return StepOutcome.Running;
        }
        // AutoRetainer still finishing something (its own bell work): let it.
        if (entrust.Busy() == true)
        {
            Status = "Waiting for AutoRetainer";
            if (now - phaseSince > PhaseTimeout) return Fail("AutoRetainer stayed busy at the bell.");
            return StepOutcome.Running;
        }

        var plans = entrust.Plans();
        if (plans == null) return Fail("Couldn't read AutoRetainer's entrust plans any more.");
        var retainers = RetainerScreens.Retainers();
        if (retainers.Count == 0)
            return now - phaseSince > PhaseTimeout ? Fail("No retainers at the bell.") : StepOutcome.Running;

        var next = retainers.FirstOrDefault(r => r.Usable && !done.Contains(r.Name)
                                                 && plans.Any(p => p.Retainer == r.Name && p.HasItems));
        if (next.Name == null)
        {
            Enter(Phase.LeaveBell, now);
            return StepOutcome.Running;
        }

        retainerName = next.Name;
        done.Add(next.Name);
        Status = $"Calling {retainerName}";
        GameUi.Fire(addon,
        [
            new AtkValue { Type = AtkValueType.Int, Int = 2 },
            new AtkValue { Type = AtkValueType.UInt, UInt = (uint)next.Index },
            new AtkValue { Type = AtkValueType.Undefined },
            new AtkValue { Type = AtkValueType.Undefined },
        ]);
        Wait(now, 600);
        Enter(Phase.OpenRetainer, now);
        return StepOutcome.Running;
    }

    /// <summary>Through the retainer's greeting to its menu, then AutoRetainer takes over.</summary>
    private StepOutcome TickOpenRetainer(DateTime now)
    {
        Status = $"Opening {retainerName}'s menu";
        if (now - phaseSince > PhaseTimeout) return Fail($"{retainerName}'s menu didn't open.");
        var talk = ui.Ready("Talk");
        if (talk != null)
        {
            GameUi.ClickThrough(talk);
            Wait(now);
            return StepOutcome.Running;
        }
        if (ui.Ready("SelectString") == null) return StepOutcome.Running;

        freeBefore = FreeBagSlots();
        started = entrust.Start(retainerName!);
        if (!started)
        {
            log(LogLevel.Warning, $"AutoRetainer wouldn't entrust to {retainerName} (its plan may have been removed)");
            Enter(Phase.LeaveRetainer, now);
            return StepOutcome.Running;
        }
        sawBusy = false;
        Enter(Phase.Entrusting, now);
        Wait(now, 300);
        return StepOutcome.Running;
    }

    /// <summary>Waits for AutoRetainer's entrust task to run and end.</summary>
    private StepOutcome TickEntrusting(DateTime now)
    {
        var busy = entrust.Busy();
        if (busy == null) return Fail("Lost track of AutoRetainer while it was entrusting.");
        Status = $"AutoRetainer is entrusting items to {retainerName}";
        if (busy == true)
        {
            sawBusy = true;
            if (now - phaseSince <= EntrustLimit) return StepOutcome.Running;
            ipc.AbortAllTasks();
            return Fail($"Entrusting to {retainerName} took over {EntrustLimit.TotalMinutes:0} minutes; stopped AutoRetainer.");
        }
        // Not busy: either it hasn't picked the task up yet, or it's done.
        if (!sawBusy && now - phaseSince < StartLimit) return StepOutcome.Running;

        var freed = (int)FreeBagSlots() - (int)freeBefore;
        retainersDone++;
        if (freed > 0) slotsFreed += freed;
        log(LogLevel.Success, freed > 0
            ? $"Entrusted items to {retainerName}: {freed} bag slot{(freed == 1 ? "" : "s")} freed"
            : $"Entrusted to {retainerName} (no bag slots freed: it may have topped up stacks, or had no room)");
        Enter(Phase.LeaveRetainer, now);
        return StepOutcome.Running;
    }

    private StepOutcome TickLeaveRetainer(DateTime now)
    {
        Status = $"Dismissing {retainerName}";
        if (screens.Leave(now, closeList: false) == null)
        {
            Enter(Phase.AtList, now);
            return StepOutcome.Running;
        }
        return now - phaseSince > PhaseTimeout ? Fail($"Couldn't get back to the retainer list from {retainerName}.") : StepOutcome.Running;
    }

    private StepOutcome TickLeaveBell(DateTime now)
    {
        Status = "Leaving the summoning bell";
        if (screens.Leave(now, closeList: true) != null && now - phaseSince < PhaseTimeout) return StepOutcome.Running;
        Message = retainersDone > 0
            ? $"Entrust to Retainers: {retainersDone} retainer{(retainersDone == 1 ? "" : "s")}, {slotsFreed} bag slot{(slotsFreed == 1 ? "" : "s")} freed."
            : "Entrust to Retainers: no retainer at the bell had anything to take.";
        Enter(Phase.Finished, now);
        return result;
    }

    // ---------------------------------------------------------------- helpers

    private static uint FreeBagSlots()
    {
        var inv = InventoryManager.Instance();
        return inv == null ? 0 : inv->GetEmptySlotsInBag();
    }

    private StepOutcome Fail(string message)
    {
        Message = message;
        failed = true;
        vnavmesh.StopMoving();
        if (phase == Phase.Entrusting) ipc.AbortAllTasks();
        if (screens.AtBell) exit.Begin();
        return StepOutcome.Failed;
    }

    private void Enter(Phase next, DateTime now)
    {
        phase = next;
        phaseSince = now;
    }

    private void Wait(DateTime now, int ms = 0) => nextAction = now + (ms > 0 ? TimeSpan.FromMilliseconds(ms) : Throttle);
}

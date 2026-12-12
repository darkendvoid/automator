using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using EventHandler = FFXIVClientStructs.FFXIV.Client.Game.Event.EventHandler;
using FFXIVClientStructs.FFXIV.Component.GUI;
using GameObjectStruct = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;

namespace Automator.Core.GameData;

/// <summary>
/// Closes the crafting log and the gathering window, the way the game's own close button does (the
/// window's callback with -1), and answers the "quit gathering?" prompt that can follow. Game thread only.
/// </summary>
public sealed unsafe class GameWindows
{
    private static readonly TimeSpan Throttle = TimeSpan.FromMilliseconds(500);

    /// <summary>Windows closed with callback -1, in the order to close them (the collectable window sits on the gathering one).</summary>
    private static readonly (string Addon, string Name, bool ForGathering)[] Closable =
    [
        ("GatheringMasterpiece", "collectable gathering", true),
        ("Gathering", "gathering", true),
        ("RecipeNote", "crafting log", false),
        ("WKSRecipeNotebook", "crafting log", false),
    ];

    /// <summary>Stop trying to close windows after this long, so nothing waits on them forever.</summary>
    private static readonly TimeSpan GiveUp = TimeSpan.FromSeconds(8);

    /// <summary>After this many closes a window ignored, it's closed outright instead of through its callback.</summary>
    private const int CallbackTries = 3;

    private string? lastClosed;
    private int closeTries;

    /// <summary>
    /// After a gathering action ends, how long the gathering window gets to settle before it's closed. Closing it
    /// while an action is going (or the instant one ends) leaves the game in its gathering state with no window; the
    /// stuck state that follows has only been fully cleared by restarting the game.
    /// </summary>
    private static readonly TimeSpan GatheringActionSettle = TimeSpan.FromSeconds(1);

    /// <summary>An action going this long with the window up is taken as stuck, and the window is closed anyway.</summary>
    private static readonly TimeSpan GatheringActionLimit = TimeSpan.FromSeconds(15);
    private DateTime lastGatheringActionAt = DateTime.MinValue;
    private DateTime? gatheringActionSince;
    private DateTime? gatheringWindowSince;

    private readonly IGameGui gui;
    private readonly ICondition condition;
    private DateTime lastAction = DateTime.MinValue;
    private DateTime closedGatheringAt = DateTime.MinValue;
    private string lastWhat = "closing windows";
    private DateTime? tryingSince;
    private DateTime lastCall = DateTime.MinValue;
    private bool reportedStuck;
    private readonly IPluginLog log;

    private readonly GamePrompts prompts;
    private readonly IObjectTable objects;

    /// <summary>
    /// The game can leave the character in its gathering state with no gathering window (seen after GatherBuddy
    /// Reborn's unstuck moved the character as a node opened): nothing can move, teleport or log out. Using the
    /// gathering point again brings its window back, which then closes the usual way.
    /// </summary>
    private static readonly TimeSpan NudgeAfter = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan NudgeGap = TimeSpan.FromSeconds(2.5);
    private const int MaxNudges = 3;
    private const float NudgeRange = 5f;
    private DateTime? noWindowSince;
    private DateTime nextNudge;
    private int nudges;
    private int hiddenCloses;

    /// <summary>
    /// Last resort when using the gathering point again changes nothing (the game says an action is still going and
    /// ignores everything): the game's own ways of ending a gathering interaction, called directly, one per try.
    /// </summary>
    private static readonly string[] ForceEnds = ["cancelling the interaction", "cancelling as if the character had moved", "ending the event"];
    private int forceEnds;

    /// <summary>
    /// A stuck gathering state was ended directly here: the node may stick again if it's used straight away, so the
    /// next gathering travels away first. Cleared once it has.
    /// </summary>
    public bool StuckNodeNearby { get; private set; }

    public void MovedAwayFromStuckNode() => StuckNodeNearby = false;

    public GameWindows(IGameGui gui, ICondition condition, IPluginLog log, GamePrompts prompts, IObjectTable objects)
    {
        this.prompts = prompts;
        this.objects = objects;
        this.gui = gui;
        this.condition = condition;
        this.log = log;
    }

    /// <summary>
    /// One step towards having no crafting or gathering window open. Returns what it's waiting on, or null
    /// once they're all closed. Call every frame until it returns null.
    /// </summary>
    /// <remarks>
    /// The game's conditions decide whether a window is really open: the game can keep a closed window
    /// loaded and still flagged as shown, and closing that one again does nothing. If the windows haven't
    /// closed after <see cref="GiveUp"/>, it stops trying (returns null) and logs what was stuck.
    /// </remarks>
    public string? CloseCraftingAndGathering(DateTime now)
    {
        // A caller that stopped asking left its give-up clock running: a new round of asking starts it afresh.
        if (now - lastCall > TimeSpan.FromSeconds(1))
        {
            tryingSince = null;
            closeTries = 0;
            reportedStuck = false;
            nudges = 0;
            hiddenCloses = 0;
            forceEnds = 0;
            noWindowSince = null;
        }
        // Times from later than now (the clock was set back) would read as "just closed the gathering window"
        // and hold every caller until the give-up.
        if (now < lastCall)
        {
            lastAction = DateTime.MinValue;
            closedGatheringAt = DateTime.MinValue;
            tryingSince = null;
        }
        lastCall = now;
        var waitingOn = Step(now);
        // Waiting out a gathering action (bounded by GatheringActionLimit) doesn't count towards giving up.
        if (waitingOn == WaitingForGatheringAction) tryingSince = null;
        if (waitingOn == null)
        {
            tryingSince = null;
            lastClosed = null;
            closeTries = 0;
            reportedStuck = false;
            return null;
        }
        tryingSince ??= now;
        if (now - tryingSince < GiveUp) return waitingOn;
        if (!reportedStuck)
        {
            reportedStuck = true;
            log.Warning("Gave up closing crafting / gathering windows after {Seconds}s: {What}. Conditions: {Conditions}; windows: {Windows}",
                GiveUp.TotalSeconds, waitingOn, ActiveConditions(), VisibleWindows());
        }
        return null;
    }

    private string? Step(DateTime now)
    {
        // A materia extraction window left open (by GatherBuddy Reborn or Artisan) blocks travel: close it.
        foreach (var addon in Materia.Windows)
        {
            var open = Visible(addon);
            if (open == null) continue;
            if (now - lastAction < Throttle) return lastWhat;
            open->Close(true);
            lastAction = now;
            return lastWhat = $"closing the materia extraction window ({addon})";
        }

        var gathering = condition[ConditionFlag.Gathering] || condition[ConditionFlag.ExecutingGatheringAction];
        var crafting = condition[ConditionFlag.Crafting] || condition[ConditionFlag.PreparingToCraft]
                       || condition[ConditionFlag.ExecutingCraftingAction];
        var confirming = now - closedGatheringAt < TimeSpan.FromSeconds(5);
        if (!gathering)
        {
            noWindowSince = null;
            nudges = 0;
            hiddenCloses = 0;
            forceEnds = 0;
        }
        if (!gathering && !crafting && !confirming) return null;

        // Mid-synthesis the log can't be closed: the craft has to end first.
        if (CraftInProgress) return "waiting for the current craft to finish";
        if (gathering && GatheringActionGoing(now)) return WaitingForGatheringAction;

        if (now - lastAction < Throttle) return lastWhat;

        // "Quit gathering?" after closing the gathering window.
        if (confirming)
        {
            var yesno = Visible("SelectYesno");
            if (yesno != null)
            {
                lastAction = now;
                var prompt = GameUi.YesNoPrompt(yesno);
                if (GameUi.SameText(prompt, prompts.AbandonNode))
                {
                    Fire(yesno, 0);
                    return lastWhat = "confirming the gathering window closing";
                }
                log.Information("Answered No to an unexpected prompt while closing windows: \"{Prompt}\"", prompt);
                Fire(yesno, 1);
                return lastWhat = "answering No to an unexpected prompt";
            }
            if (!gathering && !crafting) return null;
        }

        foreach (var (addon, name, forGathering) in Closable)
        {
            if (forGathering ? !gathering : !crafting) continue;
            var window = Visible(addon);
            if (window == null) continue;
            closeTries = lastClosed == addon ? closeTries + 1 : 1;
            lastClosed = addon;
            lastAction = now;
            if (closeTries > CallbackTries)
            {
                // The window ignored its close button: take it down directly.
                window->Close(true);
                return lastWhat = $"closing the {name} window ({addon}) directly";
            }
            Fire(window, -1);
            if (forGathering) closedGatheringAt = now;
            return lastWhat = $"closing the {name} window ({addon})";
        }

        if (gathering && Unstick(now) is { } unsticking) return lastWhat = unsticking;
        return gathering ? "waiting for the gathering window to close" : "waiting for the crafting log to close";
    }

    private const string WaitingForGatheringAction = "waiting for the gathering action to finish";

    /// <summary>
    /// A gathering action is going with the gathering window up, or one ended (or the window opened) under
    /// <see cref="GatheringActionSettle"/> ago: the window mustn't be closed yet. An action with no window up is a stuck state (handled by the closing),
    /// and one going past <see cref="GatheringActionLimit"/> is taken as stuck too.
    /// </summary>
    private bool GatheringActionGoing(DateTime now)
    {
        var windowUp = Closable.Any(c => c.ForGathering && Visible(c.Addon) != null);
        if (!windowUp) gatheringWindowSince = null;
        else gatheringWindowSince ??= now;
        if (condition[ConditionFlag.ExecutingGatheringAction])
        {
            gatheringActionSince ??= now;
            // An action with no window up is a stuck state (or the node still opening): nothing to close yet either way.
            if (now - gatheringActionSince > GatheringActionLimit) return false;
            lastGatheringActionAt = now;
            return windowUp;
        }
        gatheringActionSince = null;
        if (!windowUp || now < lastGatheringActionAt) return false;
        // Just opened, or an action just ended: the window is still being updated by the game.
        return now - lastGatheringActionAt < GatheringActionSettle || now - gatheringWindowSince < GatheringActionSettle;
    }

    /// <summary>A synthesis is going: the crafting log can't be closed until it ends.</summary>
    public bool CraftInProgress
        => condition[ConditionFlag.ExecutingCraftingAction]
           || ((condition[ConditionFlag.Crafting] || condition[ConditionFlag.PreparingToCraft])
               && (Visible("Synthesis") != null || Visible("SynthesisSimple") != null));

    /// <summary>
    /// The game says gathering, no gathering window is up and nothing is being gathered or fished: the state is stuck.
    /// </summary>
    public bool GatheringWithoutWindow()
        => condition[ConditionFlag.Gathering] && !condition[ConditionFlag.ExecutingGatheringAction] && !condition[ConditionFlag.Fishing]
           && !Closable.Any(c => c.ForGathering && Visible(c.Addon) != null);

    /// <summary>
    /// One step towards clearing a gathering state with no window shown: a gathering window that's loaded but hidden
    /// is closed; else, after a moment, the nearest gathering point is used again (a few times) so its window comes
    /// back and closes the usual way. Null when there's nothing more to try.
    /// </summary>
    private string? Unstick(DateTime now)
    {
        // An action can be what's stuck (it never ends), so only fishing is left alone; the nudge below waits a moment anyway.
        if (condition[ConditionFlag.Fishing]) return null;
        foreach (var (addon, name, forGathering) in Closable)
        {
            if (!forGathering) continue;
            var ptr = gui.GetAddonByName(addon);
            if (ptr.IsNull || ptr.IsVisible || hiddenCloses >= 2 * CallbackTries) continue;
            var hidden = (AtkUnitBase*)ptr.Address;
            hiddenCloses++;
            lastAction = now;
            closedGatheringAt = now;
            if (hiddenCloses > CallbackTries) hidden->Close(true);
            else Fire(hidden, -1);
            return $"closing the hidden {name} window ({addon})";
        }
        noWindowSince ??= now;
        if (now - noWindowSince < NudgeAfter || now < nextNudge) return null;
        var node = NearestGatheringPoint();
        if (node == null) return null;
        if (nudges >= MaxNudges) return forceEnds < ForceEnds.Length ? ForceEnd(node, now) : null;
        nudges++;
        nextNudge = now + NudgeGap;
        lastAction = now;
        log.Information("The game says gathering but no gathering window is open; using {Node} again (try {Try} of {Max}) so it can be closed",
            node.Name.TextValue, nudges, MaxNudges);
        var target = TargetSystem.Instance();
        if (target != null) target->InteractWithObject((GameObjectStruct*)node.Address, false);
        return "re-opening the gathering point to close it properly";
    }

    /// <summary>One of <see cref="ForceEnds"/> on the gathering point's event handler, logging the handler's state first.</summary>
    private string? ForceEnd(IGameObject node, DateTime now)
    {
        var what = ForceEnds[forceEnds];
        forceEnds++;
        nextNudge = now + NudgeGap;
        lastAction = now;
        var handler = GatheringHandler(node, out var found);
        if (handler == null)
        {
            log.Warning("Can't end the stuck gathering at {Node}: no gathering event handler found ({Found})", node.Name.TextValue, found);
            forceEnds = ForceEnds.Length;
            return null;
        }
        var gp = (GatheringPointEventHandler*)handler;
        log.Warning("Stuck gathering at {Node}: {What} (try {Try} of {Max}). Handler ({Found}): event {Event:X}, scene {Scene}, flags {Flags}, lua {Lua}, " +
                    "type {Type}, remaining {Remaining}/{Count}; conditions: {Conditions}",
            node.Name.TextValue, what, forceEnds, ForceEnds.Length, found, (uint)handler->Info.EventId, handler->Scene, handler->SceneFlags,
            handler->LuaStatus, handler->EventType, gp->RemainingCount, gp->Count, ActiveConditions());
        StuckNodeNearby = true;
        switch (forceEnds)
        {
            case 1:
                gp->CancelInteraction();
                break;
            case 2:
                gp->CancelByPlayerMovement(false, false);
                break;
            default:
                gp->EndEvent(false, 0, 0);
                break;
        }
        return $"{what} at the gathering point";
    }

    /// <summary>
    /// The gathering point event handler the character is stuck in, and where it was found (for the log): the node's
    /// own, the one its event id names, or among all the game's gathering point handlers, the one with a scene going
    /// for the character or this node.
    /// </summary>
    private EventHandler* GatheringHandler(IGameObject node, out string found)
    {
        var go = (GameObjectStruct*)node.Address;
        if (IsGathering(go->EventHandler))
        {
            found = "the node's own";
            return go->EventHandler;
        }
        var fw = EventFramework.Instance();
        if (fw == null)
        {
            found = "no event framework";
            return null;
        }
        var id = (uint)go->EventId;
        var byId = id != 0 ? fw->GetEventHandlerById(id) : null;
        if (IsGathering(byId))
        {
            found = $"by the node's event id {id:X}";
            return byId;
        }

        var me = objects.LocalPlayer;
        var player = me == null ? null : (GameObjectStruct*)me.Address;
        EventHandler* best = null;
        var bestScore = 0;
        var seen = new List<string>();
        foreach (ref var pair in fw->EventHandlerModule.EventHandlerMap)
        {
            var h = pair.Item2.Value;
            if (!IsGathering(h)) continue;
            var score = (h->SceneGameObject == go || h->EventGameObject == go ? 4 : 0)
                        + (player != null && h->SceneGameObject == player ? 2 : 0)
                        + (h->Scene != 0 || h->SceneGameObject != null ? 1 : 0);
            if (score > 0)
                seen.Add($"{(uint)h->Info.EventId:X} (scene {h->Scene}, scene object {(h->SceneGameObject == null ? "none" : h->SceneGameObject == player ? "the character" : h->SceneGameObject == go ? "the node" : "other")}, lua {h->LuaStatus})");
            if (score > bestScore)
            {
                best = h;
                bestScore = score;
            }
        }
        var summary = $"node event id {id:X}; gathering handlers in a scene: {(seen.Count == 0 ? "none" : string.Join(", ", seen))}";
        found = best == null ? summary : $"from the handler list; {summary}";
        return best;
    }

    private static bool IsGathering(EventHandler* h) => h != null && h->Info.EventId.ContentId == EventHandlerContent.GatheringPoint;

    private IGameObject? NearestGatheringPoint()
    {
        var me = objects.LocalPlayer;
        if (me == null) return null;
        return objects
            .Where(o => o.ObjectKind == ObjectKind.GatheringPoint && o.IsTargetable)
            .Select(o => (Node: o, Distance: Vector3.Distance(o.Position, me.Position)))
            .Where(o => o.Distance <= NudgeRange)
            .OrderBy(o => o.Distance)
            .Select(o => o.Node)
            .FirstOrDefault();
    }

    /// <summary>Writes the game's state to the Dalamud log (always): for a state Automator had to step in on.</summary>
    public void LogGameState(string why)
    {
        try
        {
            var me = objects.LocalPlayer;
            var node = NearestGatheringPoint();
            log.Warning("{Why}. Conditions: {Conditions}; gathering windows: {Windows}; windows shown: {Shown}; position: {Position}; nearest gathering point: {Node}",
                why, ActiveConditions(), VisibleWindows(), Automator.Core.GameSnapshot.VisibleWindows(),
                me == null ? "?" : $"({me.Position.X:0.0}, {me.Position.Y:0.0}, {me.Position.Z:0.0})",
                node == null ? "none within 5 y" : $"{node.Name.TextValue} ({Vector3.Distance(node.Position, me!.Position):0.0} y)");
        }
        catch (Exception ex)
        {
            log.Warning(ex, "{Why}; reading the game state failed", why);
        }
    }

    /// <summary>The condition flags that are set, for the log when closing gets stuck.</summary>
    private string ActiveConditions()
        => string.Join(", ", Enum.GetValues<ConditionFlag>().Where(f => f != ConditionFlag.None && condition[f]).Distinct());

    /// <summary>The crafting, gathering, materia and Yes / No windows loaded (shown or hidden), for the log when closing gets stuck.</summary>
    private string VisibleWindows()
    {
        var names = new List<string>();
        foreach (var name in Closable.Select(c => c.Addon).Concat(Materia.Windows).Append("SelectYesno").Append("Synthesis").Append("SynthesisSimple"))
        {
            var ptr = gui.GetAddonByName(name);
            if (!ptr.IsNull) names.Add(ptr.IsVisible ? name : $"{name} (hidden)");
        }
        return names.Count == 0 ? "none" : string.Join(", ", names);
    }

    /// <summary>
    /// Answers the game's "Log out?" prompt Yes. True when it did; a different prompt is answered No (logged), and
    /// false is returned for it as for no prompt at all.
    /// </summary>
    public bool ConfirmLogout()
    {
        var yesno = Visible("SelectYesno");
        if (yesno == null) return false;
        var prompt = GameUi.YesNoPrompt(yesno);
        if (GamePrompts.IsOneOf(prompt, prompts.Logout))
        {
            Fire(yesno, 0);
            return true;
        }
        log.Information("Answered No to an unexpected prompt while logging out: \"{Prompt}\"", prompt);
        Fire(yesno, 1);
        return false;
    }

    private AtkUnitBase* Visible(string name)
    {
        var ptr = gui.GetAddonByName(name);
        if (ptr.IsNull || !ptr.IsVisible) return null;
        return (AtkUnitBase*)ptr.Address;
    }

    private static void Fire(AtkUnitBase* addon, int value)
    {
        var v = new AtkValue { Type = AtkValueType.Int, Int = value };
        addon->FireCallback(1, &v, true);
    }
}

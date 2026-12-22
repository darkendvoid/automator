using System;
using System.Collections.Generic;
using System.Linq;
using Automator.Core.GameData;
using Automator.Integrations.GatherBuddy;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;

namespace Automator.Core.Sequencing.Run;

/// <summary>
/// Gather: switches on only the chosen GatherBuddy Reborn list, turns auto-gather on and waits until the
/// inventory holds every quantity on the list. Auto-gather then stays on until the character is out of the
/// gathering window (so the node in hand is finished), and only then goes off and the lists are put back. A pause at
/// a node finishes it the same way before auto-gather goes off; a stop at one switches auto-gather off and closes the
/// gathering window once no gathering action is going, so the game never keeps the character in its gathering state.
/// When GatherBuddy Reborn has nothing to gather because what's left is on timed nodes or fish that are down,
/// the step asks it when the next of them comes up and waits for that (up to the Settings tab's limit),
/// rather than giving up.
/// </summary>
public sealed class GatherStepRun : IStepRun
{
    /// <summary>
    /// Auto-gather with nothing to gather this long ends the step, when no timed node or fish on the list is due
    /// (or GatherBuddy Reborn can't say when one is).
    /// </summary>
    private static readonly TimeSpan WaitingLimit = TimeSpan.FromMinutes(15);

    /// <summary>Once a timed item is up, how long GatherBuddy Reborn gets to start on it (travel included).</summary>
    private static readonly TimeSpan UptimeGrace = TimeSpan.FromMinutes(10);

    /// <summary>How often the uptimes are asked again while waiting.</summary>
    private static readonly TimeSpan UptimeRefresh = TimeSpan.FromSeconds(30);

    /// <summary>After switching auto-gather on, how long before "it's off" means someone turned it off.</summary>
    private static readonly TimeSpan StartGrace = TimeSpan.FromSeconds(5);

    /// <summary>Once the list is complete, how long to let GatherBuddy Reborn finish the node it's on.</summary>
    private static readonly TimeSpan FinishLimit = TimeSpan.FromSeconds(60);

    /// <summary>Out of the gathering window this long counts as finished.</summary>
    private static readonly TimeSpan FinishSettle = TimeSpan.FromSeconds(1.5);

    /// <summary>The longest to wait for GatherBuddy Reborn to extract materia once the list is complete.</summary>
    private static readonly TimeSpan MateriaLimit = TimeSpan.FromSeconds(60);

    private readonly GameUi ui;
    private readonly GatherBuddySettings settings;
    private readonly GameWindows windows;
    private readonly GatheringExit exit;

    /// <summary>Paused at a node: auto-gather is left on until GatherBuddy Reborn has finished it (or <see cref="FinishLimit"/>).</summary>
    private DateTime? pauseFinishSince;
    private DateTime? pauseOutSince;

    /// <summary>In the gathering state with no gathering window this long: the game's state is stuck.</summary>
    private static readonly TimeSpan StuckAfter = TimeSpan.FromSeconds(20);

    /// <summary>The longest to try clearing a stuck gathering state before the step fails.</summary>
    private static readonly TimeSpan UnstickLimit = TimeSpan.FromSeconds(30);

    private DateTime? stuckSince;

    /// <summary>
    /// In the game's gathering state this long with nothing on the list gathered counts as stuck too, whatever the
    /// windows say (a gathering window flagged as shown but not on screen, an action that never ends). A node,
    /// collectables included, gives something well within this.
    /// </summary>
    private static readonly TimeSpan NoGainStuckAfter = TimeSpan.FromMinutes(2);
    private DateTime? noGainSince;

    /// <summary>The gathering state can drop for a moment and come straight back: gaps shorter than this don't count.</summary>
    private static readonly TimeSpan GatheringGap = TimeSpan.FromSeconds(5);
    private DateTime lastGatheringAt = DateTime.MinValue;

    /// <summary>A cleared stuck state has to stay clear this long before auto-gather goes back on.</summary>
    private static readonly TimeSpan ClearSettle = TimeSpan.FromSeconds(2);
    private DateTime? clearSince;

    /// <summary>
    /// After a stuck gathering state clears, GatherBuddy Reborn would use the same node again at once and get stuck
    /// again: the character travels away first (to the crafting location), and auto-gather goes back on after.
    /// </summary>
    private readonly Func<IStepRun> moveAway;
    private IStepRun? movingAway;

    /// <summary>
    /// Travelled away once already: when it sticks again, the game (or the server) won't let that node go, and only
    /// restarting the game has cleared it. The character is taken away once more and the run stops.
    /// </summary>
    private bool movedAwayBefore;
    private bool stopAfterMove;

    /// <summary>Starts the message a run stops with when the game needs restarting (the plugin adds a notification).</summary>
    public const string RestartNeeded = "Restart the game:";
    private long haveSum = -1;
    private long gainMark = -1;
    private DateTime? unstickSince;
    private DateTime? materiaSince;

    /// <summary>Waited <see cref="MateriaLimit"/> for extraction already: don't wait (or warn) again.</summary>
    private bool materiaGaveUp;

    /// <summary>This step switched auto-gather on: only then does GatherBuddy Reborn extract materia for it.</summary>
    private bool gathered;

    private readonly GatherBuddyIpc gbr;
    private readonly GatherListSource lists;
    private readonly string listName;
    private readonly Action<LogLevel, string> log;
    private readonly Func<uint, string> itemName;
    private readonly ICondition condition;
    private readonly Func<TimeSpan> maxTimedWait;
    private DateTime? completeAt;
    private DateTime? outOfWindowSince;

    /// <summary>Items that have reached their quantity, so each is reported once.</summary>
    private readonly HashSet<uint> reached = new();

    /// <summary>
    /// Items that reached their quantity but aren't logged yet: the node they came from may give more (a node of
    /// collectables gives several), so they're logged with the real count once the character has left it.
    /// </summary>
    private readonly Dictionary<uint, uint> unreported = new();
    private bool firstCheck = true;

    private Dictionary<string, bool> previousLists = new();
    private bool listsChanged;
    private DateTime onSince;
    private DateTime? waitingSince;
    private DateTime nextUptimeCheck;
    private Due? due;
    private DateTime reportedDue;
    private DateTime nextCheck;
    private (int Done, int Total) progress;

    public GatherStepRun(GatherBuddyIpc gbr, GatherListSource lists, string listName,
        Action<LogLevel, string> log, Func<uint, string> itemName, ICondition condition, Func<TimeSpan> maxTimedWait,
        GameUi ui, GatherBuddySettings settings, GameWindows windows, Func<IStepRun> moveAway, GatheringExit exit)
    {
        this.exit = exit;
        this.moveAway = moveAway;
        this.windows = windows;
        this.ui = ui;
        this.settings = settings;
        this.maxTimedWait = maxTimedWait;
        this.condition = condition;
        this.gbr = gbr;
        this.lists = lists;
        this.listName = listName;
        this.log = log;
        this.itemName = itemName;
    }

    public string Status { get; private set; } = "";
    public string? Message { get; private set; }

    public void Start(DateTime now)
    {
        Status = $"Gathering {listName}";
        var list = lists.Find(listName);
        if (list == null)
        {
            Message = lists.Problem ?? $"GatherBuddy Reborn has no gather list named \"{listName}\".";
            return;
        }
        if (list.Targets.Count == 0)
        {
            Message = $"The gather list \"{listName}\" has no items switched on.";
            return;
        }
        switch (gbr.SelectOnly(listName, out previousLists))
        {
            case GatherBuddyIpc.SelectResult.Selected:
                listsChanged = true;
                break;
            case GatherBuddyIpc.SelectResult.NotFound:
                Message = $"GatherBuddy Reborn has no gather list named \"{listName}\".";
                return;
            case GatherBuddyIpc.SelectResult.Refused:
                listsChanged = true;
                Message = $"GatherBuddy Reborn wouldn't switch on \"{listName}\" (its chat message says why).";
                return;
            case GatherBuddyIpc.SelectResult.Unsupported:
                // It may have switched some lists off before failing: put those back at the end.
                listsChanged = previousLists.Count > 0;
                log(LogLevel.Warning, $"Couldn't pick \"{listName}\" in GatherBuddy Reborn; it will gather whichever lists are switched on there.");
                break;
        }
        if (IsComplete()) return;
        if (windows.StuckNodeNearby)
        {
            log(LogLevel.Info, "A stuck gathering state was just cleared here; travelling away before gathering so the same node isn't used again at once.");
            BeginMoveAway(now);
            return;
        }
        TurnOn(now);
    }

    public StepOutcome Tick(DateTime now)
    {
        if (Message != null) return Finish(StepOutcome.Failed);
        if (movingAway != null) return TickMoveAway(now);
        if (Unstick(now) is { } unsticking) return unsticking;
        if (completeAt != null) return FinishNode(now);
        if (now < nextCheck) return StepOutcome.Running;
        nextCheck = now.AddSeconds(1);

        if (IsComplete())
        {
            completeAt = now;
            return FinishNode(now);
        }

        var on = gbr.AutoGatherEnabled;
        if (on == null)
        {
            Message = "GatherBuddy Reborn stopped answering (unloaded?).";
            return Finish(StepOutcome.Failed);
        }
        if (on == false && now - onSince > StartGrace)
        {
            Message = $"GatherBuddy Reborn turned auto-gather off before {listName} was complete.";
            return Finish(StepOutcome.DoneWithWarning);
        }

        if (gbr.Waiting == true)
        {
            waitingSince ??= now;
            if (now >= nextUptimeCheck)
            {
                nextUptimeCheck = now + UptimeRefresh;
                var before = due;
                due = NextDue();
                // The item that was up is now waiting for its next window, and GatherBuddy Reborn waited the whole
                // time: it won't gather that item (perception, a missing folklore book...), so don't wait round again.
                if (before is { UpNow: true } was && due is { Pending: true } next && next.Name == was.Name
                    && waitingSince is { } since && since.ToUniversalTime() <= was.Start.AddMinutes(1))
                {
                    Message = $"{was.Name} was up from {was.Start.ToLocalTime():HH:mm} to {was.End.ToLocalTime():HH:mm} but " +
                              "GatherBuddy Reborn didn't gather it (perception, a folklore book?); moving on.";
                    return Finish(StepOutcome.DoneWithWarning);
                }
            }
            if (WaitTooLong(now) is { } why)
            {
                Message = why;
                return Finish(StepOutcome.DoneWithWarning);
            }
            if (due is { Pending: true } d)
            {
                var left = d.Start - DateTime.UtcNow;
                Status = $"{listName}: waiting for {d.Name}, up in {Span(left)} (at {d.Start.ToLocalTime():HH:mm})";
                return StepOutcome.Running;
            }
        }
        else
        {
            waitingSince = null;
            due = null;
            nextUptimeCheck = default;
        }

        var what = gbr.Status is { Length: > 0 } s ? s : "Gathering...";
        Status = progress.Total > 0
            ? $"{listName} ({progress.Done}/{progress.Total} done): {what}"
            : $"{listName}: {what}";
        return StepOutcome.Running;
    }

    /// <summary>
    /// Watches for the game keeping the character in its gathering state with no gathering window (nothing can move,
    /// teleport or log out then). After <see cref="StuckAfter"/> it switches auto-gather off and has the windows
    /// cleared (the gathering point used again so its window closes properly); once clear, auto-gather goes back on.
    /// Fails the step, which stops the run, when it won't clear. Null while there's nothing stuck.
    /// </summary>
    private StepOutcome? Unstick(DateTime now)
    {
        if (unstickSince is { } since)
        {
            var doing = windows.CloseCraftingAndGathering(now);
            if (!condition[ConditionFlag.Gathering] && !condition[ConditionFlag.ExecutingGatheringAction])
            {
                // It can clear for a moment and come back: wait until it stays clear before gathering again.
                clearSince ??= now;
                if (now - clearSince >= ClearSettle)
                {
                    stuckSince = unstickSince = clearSince = null;
                    if (completeAt != null)
                    {
                        log(LogLevel.Info, "The stuck gathering state cleared; carrying on.");
                        return StepOutcome.Running;
                    }
                    if (movedAwayBefore)
                    {
                        stopAfterMove = true;
                        log(LogLevel.Warning, "The character got stuck at a gathering point again after travelling away; travelling away once more, then stopping the run.");
                    }
                    else
                        log(LogLevel.Info, "The stuck gathering state cleared; travelling away before gathering again so the same node isn't used again at once.");
                    BeginMoveAway(now);
                    return StepOutcome.Running;
                }
                Status = $"{listName}: the stuck gathering state cleared; making sure it stays clear";
                return StepOutcome.Running;
            }
            if (clearSince != null)
            {
                windows.LogGameState("The stuck gathering state came back after clearing");
                clearSince = null;
            }
            if (now - since > UnstickLimit)
            {
                windows.LogGameState("Clearing the stuck gathering state gave up");
                Message = $"{RestartNeeded} the game kept the character stuck gathering with no gathering window open (nothing can " +
                          "move, teleport or log out like that), and nothing Automator tried cleared it. Only restarting the game has fixed this.";
                return Finish(StepOutcome.Failed);
            }
            Status = $"{listName}: clearing a stuck gathering state ({doing ?? "waiting"})";
            return StepOutcome.Running;
        }
        // Gathering with nothing gained: the clock restarts whenever a list item's count changes or the state ends.
        var inGathering = (condition[ConditionFlag.Gathering] || condition[ConditionFlag.ExecutingGatheringAction])
                          && !condition[ConditionFlag.Fishing];
        if (inGathering) lastGatheringAt = now;
        var notGathering = now - lastGatheringAt > GatheringGap;
        if (notGathering || haveSum != gainMark)
        {
            gainMark = haveSum;
            noGainSince = notGathering ? null : now;
        }
        else noGainSince ??= now;

        if (windows.GatheringWithoutWindow()) stuckSince ??= now;
        else stuckSince = null;

        string why;
        if (stuckSince is { } s && now - s >= StuckAfter)
            why = $"The game has had the character in its gathering state with no gathering window for {StuckAfter.TotalSeconds:0} seconds";
        else if (noGainSince is { } g && now - g >= NoGainStuckAfter)
            why = $"The game has had the character in its gathering state for {NoGainStuckAfter.TotalMinutes:0} minutes without gathering anything on the list";
        else
            return null;

        unstickSince = now;
        noGainSince = null;
        gbr.SetAutoGather(false);
        log(LogLevel.Warning, $"{why}; switching auto-gather off and trying to clear it.");
        windows.LogGameState($"Gather step stuck ({why})");
        Status = $"{listName}: clearing a stuck gathering state";
        return StepOutcome.Running;
    }

    /// <summary>A timed item still to gather and its next window; Pending while that window hasn't opened.</summary>
    private sealed record Due(string Name, DateTime Start, DateTime End, bool UpNow)
    {
        public bool Pending => !UpNow;
    }

    /// <summary>
    /// What the list is waiting for: the timed item still short whose window opens first, or one that's up now.
    /// Null when nothing still short is timed, or GatherBuddy Reborn can't say.
    /// </summary>
    private Due? NextDue()
    {
        var list = lists.Find(listName);
        if (list == null) return null;
        var utc = DateTime.UtcNow;
        Due? fresh = null, pending = null, stale = null;
        foreach (var t in list.Targets)
        {
            if (GameState.ItemCount(t.ItemId) >= t.Quantity) continue;
            var up = gbr.NextUptime(t.ItemId);
            if (up.Kind != GatherBuddyIpc.UptimeKind.Window || up.End <= utc) continue;
            var d = new Due(itemName(t.ItemId), up.Start, up.End, up.Start <= utc);
            if (!d.UpNow) pending = pending == null || d.Start < pending.Start ? d : pending;
            else if (utc - d.Start < UptimeGrace) fresh ??= d;
            else stale ??= d;
        }
        // One that just came up (GatherBuddy Reborn is on its way), else the next to come up; one that's been up a
        // while without being gathered only when nothing else is due.
        return fresh ?? pending ?? stale;
    }

    /// <summary>Why waiting has gone on long enough to move on, or null to keep waiting.</summary>
    private string? WaitTooLong(DateTime now)
    {
        var utc = DateTime.UtcNow;
        if (due is { Pending: true } d)
        {
            var left = d.Start - utc;
            var limit = maxTimedWait();
            if (left > limit)
                return $"Nothing on {listName} is up; the next is {d.Name} in {Span(left)} (at {d.Start.ToLocalTime():HH:mm}), " +
                       $"past the {Span(limit)} wait limit (Settings tab). Moving on.";
            if (reportedDue != d.Start)
            {
                reportedDue = d.Start;
                log(LogLevel.Info, $"Nothing on {listName} is up; waiting for {d.Name} in {Span(left)} (at {d.Start.ToLocalTime():HH:mm}).");
            }
            return null;
        }
        if (due is { UpNow: true } up)
        {
            // Up, yet GatherBuddy Reborn isn't on it: give it time to get there, then the usual limit.
            if (utc - up.Start < UptimeGrace || now - waitingSince < WaitingLimit) return null;
            return $"{up.Name} has been up since {up.Start.ToLocalTime():HH:mm} but GatherBuddy Reborn hasn't gathered it " +
                   $"(waiting for {Span(now - waitingSince!.Value)}); moving on.";
        }
        if (now - waitingSince > WaitingLimit)
            return $"GatherBuddy Reborn has had nothing to gather for {WaitingLimit.TotalMinutes:0} minutes, and nothing still " +
                   $"needed on {listName} is a timed node or fish coming up; moving on.";
        return null;
    }

    private static string Span(TimeSpan t)
        => t.TotalMinutes < 1 ? "under a minute" : t.TotalHours >= 1 ? $"{(int)t.TotalHours}h {t.Minutes:00}m" : $"{(int)Math.Ceiling(t.TotalMinutes)} min";

    /// <summary>
    /// At a node (not fishing, nor clearing a stuck state) auto-gather stays on so GatherBuddy Reborn finishes it:
    /// switching it off there, and closing the window mid-action, is what left the game stuck in its gathering state.
    /// <see cref="Pausing"/> switches it off once the character is off the node.
    /// </summary>
    public void Pause()
    {
        if (movingAway != null)
        {
            movingAway.Pause();
            return;
        }
        var atNode = (condition[ConditionFlag.Gathering] || condition[ConditionFlag.ExecutingGatheringAction])
                     && !condition[ConditionFlag.Fishing];
        if (atNode && unstickSince == null && gbr.AutoGatherEnabled == true)
        {
            pauseFinishSince = DateTime.Now;
            pauseOutSince = null;
            return;
        }
        gbr.SetAutoGather(false);
    }

    public string? Pausing(DateTime now)
    {
        if (pauseFinishSince is not { } since) return null;
        if (condition[ConditionFlag.Gathering] || condition[ConditionFlag.ExecutingGatheringAction]) pauseOutSince = null;
        else pauseOutSince ??= now;
        var off = pauseOutSince is { } o && now - o >= FinishSettle;
        if (!off && now - since < FinishLimit && gbr.AutoGatherEnabled == true)
            return pauseOutSince == null ? "finishing the gathering node in hand" : "leaving the gathering node";
        // Off the node, or it took too long (the window is then closed once no action is going).
        gbr.SetAutoGather(false);
        pauseFinishSince = pauseOutSince = null;
        return null;
    }

    public void Resume(DateTime now)
    {
        // The time paused isn't time stuck at a node.
        stuckSince = noGainSince = null;
        lastGatheringAt = DateTime.MinValue;
        if (movingAway != null) movingAway.Resume(now);
        else if (pauseFinishSince != null)
        {
            // Resumed before the node was finished: auto-gather is still on, carry on as if never paused.
            pauseFinishSince = pauseOutSince = null;
            onSince = now;
        }
        else TurnOn(now);
    }

    public void Stop()
    {
        movingAway?.Stop();
        movingAway = null;
        pauseFinishSince = pauseOutSince = null;
        Finish(StepOutcome.Done);
        // Stopped at a node: leave it properly (no gathering action going) rather than with the window up.
        exit.Begin();
    }

    private void BeginMoveAway(DateTime now)
    {
        gbr.SetAutoGather(false);
        movingAway = moveAway();
        movingAway.Start(now);
    }

    /// <summary>The trip away from a node that got stuck; auto-gather back on once it ends, however it ends.</summary>
    private StepOutcome TickMoveAway(DateTime now)
    {
        var trip = movingAway!;
        var outcome = trip.Tick(now);
        if (outcome == StepOutcome.Running)
        {
            Status = $"{listName}: moving away from the node that got stuck ({trip.Status})";
            return StepOutcome.Running;
        }
        movingAway = null;
        movedAwayBefore = true;
        windows.MovedAwayFromStuckNode();
        if (stopAfterMove)
        {
            Message = $"{RestartNeeded} the character got stuck gathering at the same node again after travelling away and back " +
                      "(it can't move, teleport or log out while stuck). Automator cleared it and " +
                      (outcome == StepOutcome.Failed ? "tried to travel away" : "travelled away") +
                      ", but gathering there will stick again until the game is restarted.";
            return Finish(StepOutcome.Failed);
        }
        if (outcome == StepOutcome.Failed)
            log(LogLevel.Warning, $"Couldn't travel away from the node that got stuck ({trip.Message ?? "no reason given"}); gathering again from here.");
        else
            log(LogLevel.Info, "Moved away from the node that got stuck; gathering again.");
        TurnOn(now);
        return StepOutcome.Running;
    }

    private void TurnOn(DateTime now)
    {
        stuckSince = null;
        unstickSince = null;
        gathered = true;
        onSince = now;
        waitingSince = null;
        due = null;
        nextUptimeCheck = default;
        gbr.SetAutoGather(true);
    }

    /// <summary>
    /// The list is complete: leave auto-gather on while the character is still at the node (gathering,
    /// fishing, or mid-action), so GatherBuddy Reborn finishes what it's doing; then switch it off.
    /// </summary>
    private StepOutcome FinishNode(DateTime now)
    {
        var atNode = condition[ConditionFlag.Gathering] || condition[ConditionFlag.ExecutingGatheringAction]
                     || condition[ConditionFlag.Fishing];
        if (atNode)
        {
            outOfWindowSince = null;
            if (now - completeAt < FinishLimit)
            {
                Status = $"{listName} complete; finishing the current node";
                return StepOutcome.Running;
            }
            Message = $"Gathered everything on {listName} (still at the node after {FinishLimit.TotalSeconds:0} seconds; stopping there).";
            return Finish(StepOutcome.Done);
        }

        // Gear at 100% spiritbond: GatherBuddy Reborn extracts the materia (when that's on) as soon as it's off the
        // node. Auto-gather stays on until that's done, or its window would be left open and block what comes next.
        // It only extracts while auto-gathering: when the list was already complete, nothing will extract it here.
        var extracting = Materia.WindowOpen(ui);
        var ready = extracting || !gathered ? 0 : Materia.ReadyCount();
        if (!materiaGaveUp && (extracting || (ready > 0 && settings.ExtractsMateria)))
        {
            outOfWindowSince = null;
            if (materiaSince == null)
            {
                materiaSince = now;
                log(LogLevel.Info, "Waiting for GatherBuddy Reborn to extract materia before going on");
            }
            if (now - materiaSince < MateriaLimit)
            {
                Status = $"{listName} complete; GatherBuddy Reborn is extracting materia";
                return StepOutcome.Running;
            }
            materiaGaveUp = true;
            log(LogLevel.Warning, $"Materia extraction wasn't done after {MateriaLimit.TotalSeconds:0} seconds; going on");
        }

        outOfWindowSince ??= now;
        if (now - outOfWindowSince < FinishSettle) return StepOutcome.Running;
        Message = $"Gathered everything on {listName}.";
        return Finish(StepOutcome.Done);
    }

    private bool AtNode() => condition[ConditionFlag.Gathering] || condition[ConditionFlag.ExecutingGatheringAction]
                             || condition[ConditionFlag.Fishing];

    /// <summary>Logs the items that reached their quantity, with how many there are now ("9/1").</summary>
    private void ReportGathered()
    {
        foreach (var (item, quantity) in unreported)
            log(LogLevel.Success, $"Gathered {itemName(item)}: {GameState.ItemCount(item):N0}/{quantity:N0}");
        unreported.Clear();
    }

    private StepOutcome Finish(StepOutcome outcome)
    {
        ReportGathered();
        gbr.SetAutoGather(false);
        if (listsChanged)
        {
            gbr.Restore(previousLists);
            listsChanged = false;
        }
        return outcome;
    }

    /// <summary>True when the inventory holds every quantity on the list (as GatherBuddy Reborn counts it).</summary>
    private bool IsComplete()
    {
        var list = lists.Find(listName);
        if (list == null) return false;
        // Start refuses empty lists, so an empty one now had its finished items removed by GatherBuddy Reborn.
        if (list.Targets.Count == 0) return true;
        var already = new List<string>();
        var done = 0;
        long sum = 0;
        foreach (var t in list.Targets)
        {
            var have = GameState.ItemCount(t.ItemId);
            sum += have;
            if (have < t.Quantity) continue;
            done++;
            if (!reached.Add(t.ItemId)) continue;
            if (firstCheck) already.Add(itemName(t.ItemId));
            else unreported[t.ItemId] = t.Quantity;
        }
        haveSum = sum;
        if (!AtNode()) ReportGathered();
        if (firstCheck && already.Count > 0)
            log(LogLevel.Info, $"{listName}: already have enough {string.Join(", ", already)}");
        firstCheck = false;
        progress = (done, list.Targets.Count);
        return done == list.Targets.Count;
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using Automator.Core.GameData;
using Automator.Core.Workshop;
using Automator.Integrations.Navigation;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;

namespace Automator.Core.Sequencing.Run;

/// <summary>
/// Workshop Turn-in: at the fabrication station, hands in every material that can be handed in, advances the phase,
/// completes the construction and collects the finished product, all in one pass. Merges stacks (lowering HQ ones
/// only as needed) when the bags hold enough of a material but no single stack holds a step's count. Ends when
/// nothing more can be handed in, saying what's short. Everything is read off whichever window is open, one step
/// per tick.
/// </summary>
public sealed unsafe class WorkshopTurnInStepRun : WorkshopStationRun
{
    private enum S
    {
        ReadMenu, WaitMaterial, Contribute, WaitRequest, WaitPicker, WaitPlaced, WaitConfirm, WaitApplied, WaitPhase,
        WaitCollect, WaitCollected, Prep,
    }

    private static readonly TimeSpan StepTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan ClickDelay = TimeSpan.FromMilliseconds(300);
    private static readonly TimeSpan PhaseWait = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan PrepLimit = TimeSpan.FromMinutes(3);
    private const int MaxBusyRetries = 20;
    private const int MaxStuckCycles = 5;
    private static readonly TimeSpan CollectSettle = TimeSpan.FromSeconds(3);

    private readonly Func<StackPrep> makePrep;

    private S s;
    private DateTime continueAt;
    private DateTime deadline = DateTime.MaxValue;
    private int handIns;
    private int phasesAdvanced;
    private bool completed;
    private int collected;
    private string? projectName;
    private WorkshopMaterial? contributing;
    private int refreshBaseline;
    private int busyHandled;
    private int busyRetries;
    private DateTime nextSkip;
    private StackPrep? prep;
    private uint prepItem;
    private string prepName = "";
    private bool prepBegun;
    private int pendingNeed;
    private DateTime prepDeadline;
    private bool prepClosing;
    private readonly HashSet<uint> prepRetried = new();
    private bool advancePending;
    private bool phaseSeenComplete;
    private int stuckCycles;
    private uint resultItemId;
    private int collectBaseline;
    private DateTime collectSince;
    private bool anyWarning;

    /// <summary>Materials whose stacks couldn't be merged, and why, for this phase (cleared when it advances).</summary>
    private readonly Dictionary<uint, string> prepFailed = new();

    public WorkshopTurnInStepRun(IStepRun travel, WorkshopScreens screens, GameUi ui, NavigationIpc navigation, IObjectTable objects,
        ICondition condition, Func<uint, string> itemName, Func<StackPrep> makePrep, Action<LogLevel, string> log)
        : base(travel, screens, ui, navigation, objects, condition, itemName, log)
    {
        this.makePrep = makePrep;
    }

    protected override void OnStationOpen(bool materialWindowOpen, DateTime now)
    {
        busyHandled = Screens.ProjectBusySignals;
        if (materialWindowOpen) Go(S.Contribute, "Contributing materials", now);
        else Go(S.ReadMenu, "Reading the station menu", now, TimeSpan.Zero);
    }

    protected override void OnInterrupted()
    {
        prep?.Abort();
        prepBegun = false;
        prepClosing = false;
        contributing = null;
    }

    /// <summary>The merge's own context menu or prompt, while it's still closing after an abort.</summary>
    protected override string? StillClosing(DateTime now) => prep?.Closing(now);

    private void Go(S next, string status, DateTime now, TimeSpan? delay = null, TimeSpan? timeout = null)
    {
        s = next;
        Status = status;
        continueAt = now + (delay ?? ClickDelay);
        deadline = continueAt + (timeout ?? StepTimeout);
    }

    protected override StepOutcome TickStation(DateTime now)
    {
        // The game said the project is still being progressed: the phase change isn't done on the server yet.
        if (Screens.ProjectBusySignals != busyHandled)
        {
            busyHandled = Screens.ProjectBusySignals;
            if (s != S.Prep) return HandleBusy(now);
        }
        if (now < continueAt) return StepOutcome.Running;
        if (now > deadline) return Fail($"Timed out ({Status}).");

        var material = Screens.MaterialWindow();
        switch (s)
        {
            case S.ReadMenu: return TickMenu(now);
            case S.WaitMaterial:
                if (material != null) Go(S.Contribute, "Contributing materials", now);
                return StepOutcome.Running;
            case S.Contribute: return TickContribute(now);
            case S.WaitRequest: return TickWaitRequest(now);
            case S.WaitPicker: return TickWaitPicker(now);
            case S.WaitPlaced: return TickWaitPlaced(now);
            case S.WaitConfirm: return TickWaitConfirm(now);
            case S.WaitApplied: return TickWaitApplied(now);
            case S.WaitPhase: return TickWaitPhase(now);
            case S.WaitCollect: return TickWaitCollect(now);
            case S.WaitCollected: return TickWaitCollected(now);
            default: return TickPrep(now);
        }
    }

    // ---- Station menu ----------------------------------------------------------------------------------------

    private StepOutcome TickMenu(DateTime now)
    {
        var entries = Screens.StationMenu();
        if (entries == null)
        {
            if (Screens.MaterialWindow() != null) Go(S.Contribute, "Contributing materials", now);
            else if (now > deadline - TimeSpan.FromSeconds(1)) Reopen(now, TimeSpan.Zero); // the menu never showed: try again
            return StepOutcome.Running;
        }

        int Find(System.Text.RegularExpressions.Regex regex) => entries.FindIndex(regex.IsMatch);
        var contribute = Find(Strings.MenuContribute);
        var advance = Find(Strings.MenuAdvancePhase);
        var complete = Find(Strings.MenuCompleteConstruction);
        var collect = Find(Strings.MenuCollect);

        // The advance we picked last time did happen if the menu no longer offers it (the busy signal may have been missed).
        if (advancePending && advance < 0) CountAdvance();

        if (collect >= 0)
        {
            if (!PickMenuEntry(entries, collect)) return Fail("Couldn't pick \"Collect finished product\" at the station.");
            collectBaseline = resultItemId != 0 ? StackPrep.Total(resultItemId) : 0;
            collectSince = now;
            Go(S.WaitCollect, "Collecting the finished product", now);
        }
        else if (complete >= 0)
        {
            if (!PickMenuEntry(entries, complete)) return Fail("Couldn't pick \"Complete the construction\" at the station.");
            completed = true;
            phaseSeenComplete = false;
            Log(LogLevel.Info, $"Completing the construction of {(string.IsNullOrEmpty(projectName) ? "the project" : projectName)}");
            Go(S.WaitPhase, "Completing construction", now, TimeSpan.FromSeconds(1.5), PhaseWait);
        }
        else if (advance >= 0)
        {
            if (!PickMenuEntry(entries, advance)) return Fail("Couldn't pick \"Advance to the next phase\" at the station.");
            // Counted once the phase change shows (the game going busy); a busy retry picks it again.
            advancePending = true;
            phaseSeenComplete = false;
            Log(LogLevel.Info, "Advancing to the next phase");
            Go(S.WaitPhase, "Advancing to the next phase", now, TimeSpan.FromSeconds(1.5), PhaseWait);
        }
        else if (contribute >= 0)
        {
            // The material window said the phase is complete, yet the menu offers only Contribute: the game isn't
            // advancing it. Don't go round forever.
            if (phaseSeenComplete && ++stuckCycles >= MaxStuckCycles)
                return Fail("The phase shows as complete, but the station keeps offering \"Contribute materials\" instead of advancing it.");
            if (!PickMenuEntry(entries, contribute)) return Fail("Couldn't pick \"Contribute materials\" at the station.");
            Go(S.WaitMaterial, "Opening the material list", now);
        }
        else
        {
            // Finish closes the menu (once): no "Nothing" of our own as well.
            if (handIns + phasesAdvanced + collected > 0) return Finish(Summary("Nothing more to do at the station."), anyWarning);
            return Finish(Summary("No workshop project is in progress, so there's nothing to hand in."), true);
        }
        return StepOutcome.Running;
    }

    private StepOutcome TickWaitPhase(DateTime now)
    {
        // Advancing and completing play a cutscene: skip it (or wait it out), then open the station again.
        busyRetries = 0;
        if (IsBusy())
        {
            // The phase change is going on: that's when it counts as advanced.
            if (advancePending) CountAdvance();
            if (InCondition(ConditionFlag.OccupiedInCutSceneEvent) && now >= nextSkip)
            {
                nextSkip = now + TimeSpan.FromSeconds(1);
                if (WorkshopScreens.TrySkipCutscene()) Log(LogLevel.Info, "Skipping the phase cutscene");
            }
            deadline = now + PhaseWait; // an unskipped cutscene can take a while
            return StepOutcome.Running;
        }
        if (AnyDialogOpen()) return StepOutcome.Running;
        // The server is still applying the phase for a moment after the cutscene ends.
        Reopen(now, TimeSpan.FromSeconds(3));
        return StepOutcome.Running;
    }

    private void CountAdvance()
    {
        advancePending = false;
        phasesAdvanced++;
        stuckCycles = 0;
        prepFailed.Clear();
        prepRetried.Clear();
    }

    /// <summary>
    /// The game refused an action with "Unable to execute command while project is being progressed": close whatever
    /// opened, wait, and open the station again.
    /// </summary>
    private StepOutcome HandleBusy(DateTime now)
    {
        if (++busyRetries > MaxBusyRetries) return Fail("The project stayed busy (\"being progressed\") for over a minute.");
        Log(LogLevel.Info, $"The project is still being progressed, trying again ({busyRetries} of {MaxBusyRetries})");
        Screens.CloseAllNow();
        Reopen(now, TimeSpan.FromSeconds(3));
        return StepOutcome.Running;
    }

    private StepOutcome TickWaitCollect(DateTime now)
    {
        var prompt = Screens.YesNoPrompt();
        if (prompt == null) return StepOutcome.Running;
        if (Strings.ConfirmCollect.IsMatch(prompt))
        {
            Answer(true);
            Log(LogLevel.Info, $"Collecting: {prompt}");
            collectSince = now;
            Go(S.WaitCollected, "Collecting the finished product", now, TimeSpan.FromMilliseconds(500));
            return StepOutcome.Running;
        }
        return Unexpected(prompt);
    }

    private StepOutcome TickWaitCollected(DateTime now)
    {
        if (Screens.YesNoPrompt() != null) return StepOutcome.Running;
        // Confirmed by the product arriving in the bags, or the menu no longer offering it. The menu being up keeps the
        // character "busy", so that doesn't hold this up.
        var arrived = resultItemId != 0 && StackPrep.Total(resultItemId) > collectBaseline;
        var offersCollect = Screens.StationMenu() is { } menu && menu.Any(Strings.MenuCollect.IsMatch);
        if (arrived)
        {
            collected++;
            return Finish(Summary(null), anyWarning);
        }
        if (!offersCollect && IsBusy()) return StepOutcome.Running;
        if (now - collectSince < CollectSettle) return StepOutcome.Running; // the item may take a moment to land
        if (offersCollect)
        {
            anyWarning = true;
            return Finish(Summary("Couldn't collect the finished product: the game still offers it. Are the bags full?"), true);
        }
        collected++; // the menu no longer offers it (the bag count can't be checked, or the item went elsewhere)
        return Finish(Summary(null), anyWarning);
    }

    private StepOutcome Unexpected(string prompt)
    {
        Answer(false);
        return Fail($"The station asked something unexpected (\"{prompt}\"); answered No and stopped.");
    }

    // ---- Contributing ----------------------------------------------------------------------------------------

    private StepOutcome TickContribute(DateTime now)
    {
        var material = Screens.MaterialWindow();
        if (material == null)
        {
            // The window closed (when the phase completed, say): ask the station what's next.
            Reopen(now, TimeSpan.FromSeconds(1));
            return StepOutcome.Running;
        }
        var state = WorkshopScreens.ReadState(material);
        if (state == null || state.ResultItemId == 0) return StepOutcome.Running; // not filled in yet; the deadline covers a broken layout
        resultItemId = state.ResultItemId;
        if (string.IsNullOrEmpty(projectName)) projectName = ItemName(state.ResultItemId);

        if (state.PhaseComplete)
        {
            phaseSeenComplete = true;
            material->Close(true);
            Reopen(now, TimeSpan.FromSeconds(1));
            Status = "Phase complete, opening the fabrication station";
            return StepOutcome.Running;
        }

        var open = state.Materials.Where(m => !m.Done && m.ItemId != 0 && !prepFailed.ContainsKey(m.ItemId)).ToList();
        // Something one stack already covers goes first; merging only for what's left.
        var next = open.FirstOrDefault(m => StackPrep.HasStack(m.ItemId, (int)m.CountPerStep));
        if (next == null)
        {
            var merge = open.FirstOrDefault(m => StackPrep.Total(m.ItemId) >= (int)m.CountPerStep);
            if (merge != null)
            {
                material->Close(true);
                prepItem = merge.ItemId;
                prepName = merge.Name.Length > 0 ? merge.Name : ItemName(merge.ItemId);
                prep = makePrep();
                prepBegun = false;
                prepDeadline = now + PrepLimit;
                Log(LogLevel.Info, $"Merging stacks of {prepName} so {merge.CountPerStep} can be handed in at once");
                Go(S.Prep, $"Merging stacks of {prepName}", now, TimeSpan.FromMilliseconds(500), TimeSpan.FromDays(1));
                pendingNeed = (int)merge.CountPerStep;
                return StepOutcome.Running;
            }
            material->Close(true);
            var missing = DescribeMissing(state);
            return Finish(Summary(missing), missing != null || anyWarning);
        }

        Log(LogLevel.Info, $"Handing in {next.CountPerStep}x {next.Name} ({next.StepsComplete + 1} of {next.StepsTotal})");
        contributing = next;
        phaseSeenComplete = false;
        stuckCycles = 0;
        WorkshopScreens.Contribute(material, next.Index, next.CountPerStep);
        Go(S.WaitRequest, $"Handing in {next.CountPerStep}x {next.Name}", now);
        return StepOutcome.Running;
    }

    private StepOutcome TickWaitRequest(DateTime now)
    {
        var request = Screens.RequestReady();
        if (request == null) return StepOutcome.Running;
        WorkshopScreens.OpenItemPicker(request);
        Go(S.WaitPicker, Status, now);
        return StepOutcome.Running;
    }

    private StepOutcome TickWaitPicker(DateTime now)
    {
        var picker = Screens.PickerReady();
        if (picker == null) return StepOutcome.Running;
        refreshBaseline = Screens.RequestRefreshes; // the Request window refreshes once the item is in its slot
        WorkshopScreens.PickFirstStack(picker);
        Go(S.WaitPlaced, Status, now);
        return StepOutcome.Running;
    }

    private StepOutcome TickWaitPlaced(DateTime now)
    {
        if (Screens.RequestRefreshes == refreshBaseline) return StepOutcome.Running;
        var request = Screens.RequestReady();
        if (request == null) return StepOutcome.Running;
        WorkshopScreens.HandOver(request);
        Go(S.WaitConfirm, Status, now);
        return StepOutcome.Running;
    }

    private StepOutcome TickWaitConfirm(DateTime now)
    {
        var prompt = Screens.YesNoPrompt();
        if (prompt == null) return StepOutcome.Running;
        if (Strings.ConfirmHighQuality.IsMatch(prompt))
        {
            Log(LogLevel.Info, "Confirming the high-quality hand-in");
            Answer(true);
            Go(S.WaitConfirm, Status, now); // the contribute prompt follows
        }
        else if (Strings.ConfirmContribute.IsMatch(prompt))
        {
            Answer(true);
            handIns++;
            Go(S.WaitApplied, Status, now, TimeSpan.FromMilliseconds(500));
        }
        else
        {
            return Unexpected(prompt);
        }
        return StepOutcome.Running;
    }

    private StepOutcome TickWaitApplied(DateTime now)
    {
        if (Screens.IsOpen(WorkshopScreens.RequestWindow) || Screens.YesNoPrompt() != null) return StepOutcome.Running;

        // Wait for the material window to show the new count so the same step isn't handed in twice. It may also
        // close when the phase completes, or not refresh at all; after a few seconds carry on and read it again.
        var material = Screens.MaterialWindow();
        if (material != null && contributing != null && now < deadline - TimeSpan.FromSeconds(6))
        {
            var row = WorkshopScreens.ReadState(material)?.Materials.FirstOrDefault(m => m.Index == contributing.Index);
            if (row != null && row.ItemId == contributing.ItemId && !row.Done && row.StepsComplete == contributing.StepsComplete)
                return StepOutcome.Running;
        }
        contributing = null;
        Go(S.Contribute, "Contributing materials", now, TimeSpan.FromMilliseconds(500));
        return StepOutcome.Running;
    }

    // ---- Merging stacks --------------------------------------------------------------------------------------

    private StepOutcome TickPrep(DateTime now)
    {
        if (prep == null) return Fail("Merging stacks went wrong (no preparation was set up).");
        if (prepClosing)
        {
            // The merge's own menu or prompt may take a moment to close: the station mustn't be opened over it.
            if (prep.Closing(now) != null && now < prepDeadline + TimeSpan.FromSeconds(10)) return StepOutcome.Running;
            prepClosing = false;
            Reopen(now, TimeSpan.FromSeconds(1));
            return StepOutcome.Running;
        }
        if (!prepBegun)
        {
            // Nothing of the station may be up over the inventory, and the character must be free to move items: wait
            // for the windows to be gone and for no event, prompt or cutscene to be going.
            if (Screens.OpenWindow() != null)
            {
                Screens.CloseAllNow();
                continueAt = now + TimeSpan.FromMilliseconds(400);
                if (now > prepDeadline) return PrepFinished(now, false, "the station's windows wouldn't close");
                return StepOutcome.Running;
            }
            if (IsBusy() || AnyDialogOpen())
            {
                continueAt = now + TimeSpan.FromMilliseconds(250);
                Status = $"Waiting to merge stacks of {prepName}";
                if (now > prepDeadline) return PrepFinished(now, false, "the character stayed busy");
                return StepOutcome.Running;
            }
            prep.Begin(prepItem, pendingNeed);
            prepBegun = true;
            return StepOutcome.Running;
        }
        if (now > prepDeadline)
        {
            prep.Abort();
            return PrepFinished(now, false, "it took over three minutes");
        }
        var outcome = prep.Tick(now);
        Status = prep.Status.Length > 0 ? prep.Status : $"Merging stacks of {prepName}";
        switch (outcome)
        {
            case StackPrepOutcome.Running: return StepOutcome.Running;
            case StackPrepOutcome.Done: return PrepFinished(now, true, null);
            default: return PrepFinished(now, false, prep.Message ?? "it didn't work");
        }
    }

    private StepOutcome PrepFinished(DateTime now, bool ok, string? why)
    {
        prepBegun = false;
        if (!ok)
        {
            // The messages end in a full stop of their own; they're set into sentences here.
            var reason = (why ?? "it didn't work").Trim().TrimEnd('.', ' ');
            // The game can refuse a move or lag behind the bags: try once more before giving up on this material.
            if (prepRetried.Add(prepItem) && now < prepDeadline - TimeSpan.FromSeconds(20))
            {
                Log(LogLevel.Info, $"Merging the stacks of {prepName} didn't work ({reason}); trying once more.");
                prep?.Abort();
                prep = makePrep();
                continueAt = now + TimeSpan.FromSeconds(1);
                return StepOutcome.Running;
            }
            Log(LogLevel.Warning, $"Couldn't merge the stacks of {prepName}: {reason}. Skipping it for this phase.");
            prepFailed[prepItem] = reason;
            anyWarning = true;
        }
        // Reopen the station once the merge's own windows are gone: the material window was closed for the merge.
        prepClosing = true;
        return StepOutcome.Running;
    }

    // ---- What's left ------------------------------------------------------------------------------------------

    /// <summary>The materials still short: only real shortages (the bags hold less than a step's count), plus any whose stacks couldn't be merged.</summary>
    private string? DescribeMissing(WorkshopState state)
    {
        var parts = new List<string>();
        foreach (var m in state.Materials.Where(m => !m.Done && m.ItemId != 0))
        {
            var name = m.Name.Length > 0 ? m.Name : ItemName(m.ItemId);
            var have = StackPrep.Total(m.ItemId);
            var need = (int)m.CountPerStep * (int)(m.StepsTotal - m.StepsComplete);
            if (prepFailed.TryGetValue(m.ItemId, out var why))
                parts.Add($"{name} (couldn't merge its stacks: {why})");
            else
                parts.Add($"{name} ({have}/{need})");
        }
        return parts.Count == 0 ? null : $"Missing: {string.Join(", ", parts)}.";
    }

    /// <summary>The step's message: what was done, then <paramref name="tail"/>.</summary>
    private string Summary(string? tail)
    {
        var done = new List<string>();
        if (handIns > 0) done.Add($"handed in {handIns} time{(handIns == 1 ? "" : "s")}");
        if (phasesAdvanced > 0) done.Add($"advanced {phasesAdvanced} phase{(phasesAdvanced == 1 ? "" : "s")}");
        if (completed) done.Add("completed the construction");
        if (collected > 0) done.Add($"collected {(projectName is { Length: > 0 } ? projectName : "the finished product")}");
        if (done.Count == 0)
            return tail == null ? "Nothing handed in." : tail.StartsWith("Missing", StringComparison.Ordinal) ? $"Nothing handed in. {tail}" : tail;
        var head = string.Join(", ", done);
        head = char.ToUpperInvariant(head[0]) + head[1..];
        return tail == null ? $"{head}." : $"{head}. {tail}";
    }
}

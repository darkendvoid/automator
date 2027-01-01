using System;
using System.Collections.Generic;
using System.Linq;
using Automator.Core.GameData;
using Automator.Integrations.Artisan;
using Automator.Integrations.AutoRetainer;
using Automator.Integrations.GatherBuddy;
using Automator.Core.Buying;
using Automator.Core.Collectables;
using Automator.Core.Lists;
using Automator.Core.Selling;
using Automator.Core.Workshop;
using Automator.Integrations.Lifestream;

namespace Automator.Core.Sequencing.Run;

/// <summary>
/// Runs the sequence on the Automate tab: its blocks top to bottom, loops as their footers say, and then
/// the whole sequence again, until stopped. Between steps it waits for the character to be free.
/// </summary>
public sealed class SequenceRunner : IAutomation
{
    /// <summary>Structural moves (entering, leaving, repeating loops) allowed in one frame.</summary>
    private const int MovesPerFrame = 200;

    /// <summary>
    /// A loop pass (or round of the sequence) shorter than this counts as fast; <see cref="FastPassLimit"/>
    /// fast passes in a row mean the loop is spinning without doing anything, and the run fails.
    /// </summary>
    private static readonly TimeSpan FastPass = TimeSpan.FromSeconds(30);

    private const int FastPassLimit = 3;

    /// <summary>
    /// A While loop whose value hasn't moved for this many passes in a row isn't getting anywhere (a craft short of
    /// materials, a Buy short of currency), and the run fails rather than repeat it for hours.
    /// </summary>
    private const int UnchangedPassLimit = 2;

    /// <summary>Waiting between steps for the character to be free goes on at most this long.</summary>
    private static readonly TimeSpan BetweenStepsLimit = TimeSpan.FromSeconds(60);

    private readonly Plugin plugin;
    private readonly PlayerReadiness readiness;

    /// <summary>Where the run is: one frame per list being walked, the sequence itself at the bottom.</summary>
    private readonly List<Frame> frames = new();

    /// <summary>Steps that can't run yet and were already reported, so each is mentioned once per run.</summary>
    private readonly HashSet<Guid> skipped = new();

    /// <summary>Gather lists a Gatherable Now condition named that GatherBuddy Reborn doesn't have, warned about once a run.</summary>
    private readonly HashSet<string> missingGatherLists = new();

    private IStepRun? step;
    private SequenceNode? stepNode;
    private DateTime stepStartedAt;

    /// <summary>The value the last While or If condition was checked against.</summary>
    private long lastMeasured;

    /// <summary>A step that finishes normally after at least this long did something, so its pass isn't spinning.</summary>
    private static readonly TimeSpan WorkedFor = TimeSpan.FromSeconds(5);
    private bool waitForCharacter;
    private DateTime? waitingSince;
    private int round;

    public SequenceRunner(Plugin plugin)
    {
        this.plugin = plugin;
        readiness = new PlayerReadiness(Plugin.Condition, Plugin.ObjectTable);
    }

    private sealed class Frame(List<SequenceNode> list, SequenceNode? loop, DateTime now)
    {
        public List<SequenceNode> List { get; } = list;
        public SequenceNode? Loop { get; } = loop;

        /// <summary>This frame is an If block's Else blocks.</summary>
        public bool Else { get; init; }

        public int Index { get; set; }
        public int Pass { get; set; } = 1;
        public DateTime PassStartedAt { get; set; } = now;

        /// <summary>Passes in a row that took less than <see cref="FastPass"/>.</summary>
        public int FastPasses { get; set; }

        /// <summary>Steps run during this pass, nested ones included; a pass with none would spin forever.</summary>
        public int StepsThisPass { get; set; }

        /// <summary>
        /// A step in this pass did real work: it finished normally after <see cref="WorkedFor"/> or more (a Wait, a
        /// macro, a short craft). Such a pass isn't counted as fast, however short.
        /// </summary>
        public bool Worked { get; set; }

        /// <summary>A While loop's value when its current pass began.</summary>
        public long Measured { get; set; }

        /// <summary>Passes in a row that ended with the While loop's value where it began.</summary>
        public int UnchangedPasses { get; set; }
    }

    /// <summary>A single step to run once instead of the sequence (the Sell tab's "Sell now"), set before Start.</summary>
    private SequenceNode? pendingOnce;

    /// <summary>The blocks this run walks: the Automate tab's sequence, or the one-off step.</summary>
    private List<SequenceNode> nodes = new();

    private bool once;

    public string Name => once || pendingOnce != null
        ? $"{StepName((pendingOnce ?? nodes.FirstOrDefault())!)} (once)"
        : plugin.Configuration.SequenceName is { } n ? $"Sequence \"{n}\"" : "Sequence";

    /// <summary>Runs one step on its own, once, through the controller (Start / Pause / Stop as usual).</summary>
    public void RunOnce(AutomationController c, SequenceNode step)
    {
        if (c.IsActive) return;
        pendingOnce = step;
        c.Start();
        pendingOnce = null;
    }

    public string Status { get; private set; } = "";

    /// <summary>The step running now, for the editor to highlight.</summary>
    public Guid? CurrentStep => step != null ? stepNode?.Id : null;

    /// <summary>The step running now as "Gather: Maple Logs" (its action, and its choice when it has one), or null.</summary>
    public string? CurrentStepLabel => step != null && stepNode is { } n ? Label(n) : null;

    /// <summary>Which pass a loop is on while the run is inside it, or null.</summary>
    public int? PassOf(Guid loopId) => frames.FirstOrDefault(f => f.Loop?.Id == loopId)?.Pass;

    /// <summary>Whether the run is inside this If block's Else blocks.</summary>
    public bool InElse(Guid ifId) => frames.Any(f => f.Loop?.Id == ifId && f.Else);

    public int Round => round;

    // ---------------------------------------------------------------- lifecycle

    public void OnStart(AutomationController c)
    {
        Reset();
        once = pendingOnce != null;
        nodes = pendingOnce != null ? [pendingOnce] : plugin.Configuration.Sequence.Nodes;
        var problems = Check(c);
        if (problems.Count > 0)
        {
            foreach (var p in problems) c.Activity.Add(LogLevel.Error, p);
            c.Stop(problems.Count == 1 ? $"Can't start: {problems[0]}" : $"Can't start: {problems.Count} problems (see the Dashboard log)");
            return;
        }
        plugin.LogEnvironment($"Run start ({Name})");
        DebugLog.Write("Sequence: {Steps}", Outline(nodes));
        frames.Add(new Frame(nodes, null, DateTime.Now));
        round = 1;
        CountRun(c);
        waitForCharacter = true;
        waitingSince = null;
        Status = "Starting";
    }

    public void Tick(AutomationController c)
    {
        var now = DateTime.Now;
        readiness.Track(now);

        if (step != null)
        {
            var outcome = step.Tick(now);
            Status = step.Status;
            if (outcome == StepOutcome.Running) return;
            EndStep(c, outcome, now);
            return;
        }

        if (waitForCharacter)
        {
            waitingSince ??= now;
            // Artisan leaves the crafting log open after a list; a node can leave the gathering window up.
            var why = plugin.Windows.CloseCraftingAndGathering(now) is { } closing
                ? $"Between steps: {closing}"
                : readiness.Blocker(now) is { } blocker ? $"Waiting: {blocker}" : null;
            // A loading screen, cutscene or World Visit queue is waited out however long: the minute starts after it.
            if (readiness.Unsettled(now) is { } unsettled)
            {
                why ??= $"Waiting: {unsettled}";
                waitingSince = now;
            }
            if (why != null && now - waitingSince < BetweenStepsLimit)
            {
                Status = why;
                return;
            }
            if (why != null)
                c.Activity.Add(LogLevel.Warning, $"Carrying on after waiting {BetweenStepsLimit.TotalSeconds:0} seconds ({why})");
            waitForCharacter = false;
            waitingSince = null;
        }

        for (var moves = 0; moves < MovesPerFrame && c.IsRunning && step == null && !waitForCharacter; moves++)
            Advance(c, now);
    }

    public void OnPause(AutomationController c) => step?.Pause();

    public string? Pausing(AutomationController c) => step?.Pausing(DateTime.Now);

    public void OnResume(AutomationController c)
    {
        step?.Resume(DateTime.Now);
        waitForCharacter = step == null;
        waitingSince = null;
    }

    public void OnStop(AutomationController c)
    {
        try
        {
            if (step != null)
            {
                step.Stop();
                if (step.Message is { } m && m.StartsWith("Couldn't", StringComparison.Ordinal))
                    c.Activity.Add(LogLevel.Warning, m);
            }
        }
        finally
        {
            Reset();
        }
    }

    private void Reset()
    {
        step = null;
        stepNode = null;
        frames.Clear();
        skipped.Clear();
        missingGatherLists.Clear();
        once = false;
        round = 0;
        fastSwitches = 0;
        lastSwitchAt = DateTime.MinValue;
        Status = "";
    }

    // ---------------------------------------------------------------- walking the sequence

    /// <summary>One move: start the next step, enter / repeat / leave a loop, or begin the next round.</summary>
    private void Advance(AutomationController c, DateTime now)
    {
        var top = frames[^1];

        if (top.Index < top.List.Count)
        {
            var node = top.List[top.Index];
            if (node.Kind == NodeKind.Loop)
            {
                if (ShouldRun(c, node, 1)) frames.Add(new Frame(node.Children, node, now) { Measured = lastMeasured });
                else if (node.Loop == LoopKind.If && node.HasElse && node.ElseChildren.Count > 0) frames.Add(new Frame(node.ElseChildren, node, now) { Else = true });
                else top.Index++;
                return;
            }
            StartStep(c, node, now);
            if (step == null) top.Index++;
            return;
        }

        // End of a list.
        if (top.Loop == null)
        {
            if (once)
            {
                c.Stop("Finished");
                return;
            }
            if (top.StepsThisPass == 0)
            {
                // Only loops and If blocks at the top, and none ran a step (their conditions are false): the goal is
                // met. A step at the top that didn't run (skipped) is a problem instead.
                if (top.List.All(n => n.Kind == NodeKind.Loop))
                    c.Stop("Finished: nothing in the sequence ran this round (its While and If conditions are false), so there's nothing left to run");
                else
                    c.Fail("nothing in the sequence ran (its steps were skipped)");
                return;
            }
            if (Spinning(top, now))
            {
                c.Fail($"the sequence went round {FastPassLimit} times in a row in under {FastPass.TotalSeconds:0} seconds each; " +
                       "its steps are finishing without doing anything (lists already complete, or nothing to craft?)");
                return;
            }
            round++;
            c.Stats.EndPass();
            CountRun(c);
            NextPass(top, now);
            c.Activity.Add(LogLevel.Info, $"Sequence done; starting round {round}");
            return;
        }

        var loop = top.Loop;
        if (top.StepsThisPass > 0 && ShouldRun(c, loop, top.Pass + 1))
        {
            if (Spinning(top, now))
            {
                c.Fail($"{Describe(loop)} ran {FastPassLimit} passes in a row in under {FastPass.TotalSeconds:0} seconds each; " +
                       "its steps are finishing without doing anything (lists already complete, or nothing to craft?)");
                return;
            }
            if (Unchanged(top, loop))
            {
                c.Fail($"{Describe(loop)} is still at {lastMeasured:N0} after {UnchangedPassLimit} passes in a row, so the steps " +
                       "inside aren't changing it (a craft short of materials, or a Buy short of scrips?); stopped rather than go round again");
                return;
            }
            top.Pass++;
            NextPass(top, now);
            return;
        }
        if (top.StepsThisPass == 0)
            c.Activity.Add(LogLevel.Warning, loop.Loop == LoopKind.If
                ? top.Else ? $"{Describe(loop)}: nothing in its Else ran" : $"{Describe(loop)}: nothing inside it ran"
                : $"{Describe(loop)}: nothing inside it ran, leaving the loop");
        frames.RemoveAt(frames.Count - 1);
        frames[^1].Index++;
    }

    /// <summary>Counts a finished pass as fast or not; true once there have been too many fast ones in a row.</summary>
    private static bool Spinning(Frame frame, DateTime now)
    {
        frame.FastPasses = now - frame.PassStartedAt < FastPass && !frame.Worked ? frame.FastPasses + 1 : 0;
        return frame.FastPasses >= FastPassLimit;
    }

    /// <summary>
    /// Counts a finished While pass that left the loop's value where it began; true once too many in a row did. Gatherable
    /// Now is left out: what's up changes with the clock, so the same count can mean different items.
    /// </summary>
    private bool Unchanged(Frame frame, SequenceNode loop)
    {
        if (loop.Loop != LoopKind.While || loop.Metric == WhileMetric.GatherableNow) return false;
        frame.UnchangedPasses = lastMeasured == frame.Measured ? frame.UnchangedPasses + 1 : 0;
        frame.Measured = lastMeasured;
        return frame.UnchangedPasses >= UnchangedPassLimit;
    }

    private static void NextPass(Frame frame, DateTime now)
    {
        frame.Index = 0;
        frame.StepsThisPass = 0;
        frame.Worked = false;
        frame.PassStartedAt = now;
    }

    /// <summary>Whether a loop should do pass number <paramref name="pass"/>.</summary>
    private bool ShouldRun(AutomationController c, SequenceNode loop, int pass)
    {
        if (loop.Loop == LoopKind.Times)
        {
            var again = pass <= loop.Count;
            if (again) c.Activity.Add(LogLevel.Info, $"Repeat: pass {pass} of {loop.Count}");
            return again;
        }

        // If: the condition decides the one pass; there's never a second.
        if (loop.Loop == LoopKind.If)
        {
            if (pass > 1) return false;
            var now = lastMeasured = Measure(c, loop);
            var yes = Compare(now, loop.Comparison, loop.Value);
            c.Activity.Add(LogLevel.Info, yes
                ? $"If {ConditionText.Describe(loop)}: {now:N0}, so running what's inside"
                : loop.HasElse && loop.ElseChildren.Count > 0
                    ? $"If {ConditionText.Describe(loop)}: {now:N0}, so running its Else"
                    : $"If {ConditionText.Describe(loop)}: {now:N0}, so skipping it");
            return yes;
        }

        var current = lastMeasured = Measure(c, loop);
        var holds = Compare(current, loop.Comparison, loop.Value);
        c.Activity.Add(LogLevel.Info, holds
            ? $"While {ConditionText.Describe(loop)}: {current:N0}, so pass {pass}"
            : $"While {ConditionText.Describe(loop)}: {current:N0}, so done");
        return holds;
    }

    private long Measure(AutomationController c, SequenceNode loop) => loop.Metric switch
    {
        WhileMetric.Gil => GameState.Gil(),
        WhileMetric.CompanySeals => GameState.CompanySeals(),
        WhileMetric.Scrips => Automator.Core.Buying.Currencies.Count(loop.ItemId),
        WhileMetric.GatherableNow => GatherableNow(c, loop.Parameter),
        WhileMetric.Ventures => GameState.Ventures(),
        _ => GameState.ItemCount(loop.ItemId),
    };

    /// <summary>
    /// Items still short on the gather list that can be gathered now: not timed, or timed and up. One GatherBuddy
    /// Reborn can't place counts too (its Gather step will say), but a timed node or fish that's down doesn't.
    /// </summary>
    private long GatherableNow(AutomationController c, string? listName)
    {
        if (listName == null || plugin.GatherLists.Find(listName) is not { } list)
        {
            if (missingGatherLists.Add(listName ?? ""))
                c.Activity.Add(LogLevel.Warning, listName != null && plugin.GatherLists.Problem is { } problem
                    ? $"Gatherable Now: {problem} \"{listName}\" counts as 0"
                    : $"Gatherable Now: GatherBuddy Reborn has no gather list \"{listName}\" (renamed or deleted?), so it counts as 0");
            return 0;
        }
        var utc = DateTime.UtcNow;
        return list.Targets.Count(t =>
        {
            if (GameState.ItemCount(t.ItemId) >= t.Quantity) return false;
            var up = plugin.GatherBuddy.NextUptime(t.ItemId);
            return up.Kind == GatherBuddyIpc.UptimeKind.Unknown || up.UpAt(utc);
        });
    }

    private static bool Compare(long a, Comparison op, long b) => op switch
    {
        Comparison.Greater => a > b,
        Comparison.GreaterOrEqual => a >= b,
        Comparison.Less => a < b,
        Comparison.LessOrEqual => a <= b,
        Comparison.Equal => a == b,
        _ => a != b,
    };

    private void StartStep(AutomationController c, SequenceNode node, DateTime now)
    {
        if (RunControl(c, node, now)) return;
        var run = CreateRun(c, node);
        if (run == null)
        {
            if (skipped.Add(node.Id))
                c.Activity.Add(LogLevel.Warning, $"Skipped {StepName(node)}: it can't run yet");
            return;
        }
        // Held until the character is free, at the start and on every resume. Steps that run anywhere (or see to
        // their own position) wait for less.
        var anywhere = node.StepType is "gather" or "snd" or "wait"
                       || (node.StepType == "craft" && !plugin.Configuration.TeleportBeforeCrafting);
        Func<DateTime, string?> blocker = anywhere ? readiness.Unsettled
            : node.StepType is "workshop-start" or "workshop-turnin" ? NotFreeForStation
            : readiness.NotFree;
        run = new GatedStep(run, StepName(node), blocker,
            anywhere ? _ => null : _ => plugin.Lifestream.Busy == true ? "Lifestream is still travelling" : null,
            c.Activity.Add);
        step = run;
        stepNode = node;
        stepStartedAt = now;
        DebugLog.Write("Step start: {Step} (type {Type}, choice {Choice}, round {Round})", StepName(node), node.StepType,
            node.ParameterLabel ?? node.Parameter ?? "none", round);
        c.Activity.Add(LogLevel.Info, Label(node));
        run.Start(now);
        Status = run.Status;
    }

    // ---------------------------------------------------------------- control steps

    /// <summary>Switching to another sequence this often in a row, each under <see cref="FastPass"/> apart, is a loop doing nothing.</summary>
    private DateTime lastSwitchAt = DateTime.MinValue;
    private int fastSwitches;

    /// <summary>Stop, Log Out and Run Sequence act on the run itself. True when the node was one of them.</summary>
    private bool RunControl(AutomationController c, SequenceNode node, DateTime now)
    {
        switch (node.StepType)
        {
            case "stop":
                c.Stats.EndPass();
                c.Stop("Stopped by a Stop step");
                return true;
            case "logout":
                c.Stats.EndPass();
                c.Stop("Stopped by a Log Out step");
                plugin.Logout.Begin("a Log Out step");
                return true;
            case "run-sequence":
                SwitchTo(c, node.Parameter, now);
                return true;
            default:
                return false;
        }
    }

    /// <summary>Loads a saved sequence onto the Automate tab and runs it from the top, in place of this one.</summary>
    private void SwitchTo(AutomationController c, string? name, DateTime now)
    {
        if (name == null || !plugin.Sequences.Exists(name))
        {
            c.Fail($"Run Sequence: there's no saved sequence \"{name}\" (pick another on the Automate tab)");
            return;
        }
        if (plugin.SequenceDirtyNow)
        {
            c.Fail("Run Sequence: the sequence on the Automate tab has unsaved changes, which loading another would lose; save it first");
            return;
        }
        // Like a loop's passes: quick switches count only when no step since the last one did real work.
        fastSwitches = now - lastSwitchAt < FastPass && !frames.Any(f => f.Worked) ? fastSwitches + 1 : 0;
        lastSwitchAt = now;
        if (fastSwitches >= FastPassLimit)
        {
            c.Fail($"Run Sequence switched sequences {FastPassLimit} times in a row in under {FastPass.TotalSeconds:0} seconds each; " +
                   "the sequences are finishing without doing anything");
            return;
        }
        if (!plugin.LoadSequence(name))
        {
            c.Fail($"Run Sequence: couldn't load \"{name}\" (see /xllog)");
            return;
        }

        c.Stats.EndPass();
        c.Activity.Add(LogLevel.Info, $"Run Sequence: now running \"{name}\"");
        DebugLog.Write("Sequence: {Steps}", Outline(plugin.Configuration.Sequence.Nodes));
        step = null;
        stepNode = null;
        frames.Clear();
        skipped.Clear();
        nodes = plugin.Configuration.Sequence.Nodes;
        var problems = Check(c);
        if (problems.Count > 0)
        {
            foreach (var p in problems) c.Activity.Add(LogLevel.Error, p);
            c.Fail(problems.Count == 1 ? $"\"{name}\" can't run: {problems[0]}" : $"\"{name}\" can't run: {problems.Count} problems (see the Dashboard log)");
            return;
        }
        frames.Add(new Frame(nodes, null, now));
        round = 1;
        CountRun(c);
        waitForCharacter = true;
        waitingSince = null;
        Status = $"Starting \"{name}\"";
    }

    private IStepRun? CreateRun(AutomationController c, SequenceNode node) => node.StepType switch
    {
        "gather" when node.Parameter is { } list
            => new GatherStepRun(plugin.GatherBuddy, plugin.GatherLists, list, c.Activity.Add, plugin.Items.NameOf, Plugin.Condition,
                () => TimeSpan.FromMinutes(plugin.Configuration.MaxTimedWaitMinutes), plugin.GameUi, plugin.GatherSettings, plugin.Windows,
                // Gathering can be in a duty (the Diadem), which the trip mustn't wait out.
                () => GoTo(c, plugin.Configuration.TeleportBeforeCraftingTo, StepName(node), readiness.Unsettled), plugin.GatheringExit),
        "craft" when int.TryParse(node.Parameter, out var id) => CraftRun(c, id, node.ParameterLabel ?? $"list {id}"),
        "sell" when plugin.SellLists.For(node.Parameter) is { } list => SellRun(c, list),
        "buy" when plugin.BuyLists.For(node.Parameter) is { } list => BuyRun(c, list),
        "collectables-gathered" when plugin.BuyLists.For(node.Parameter) is { } list => CollectablesRun(c, CollectableKind.Gathered, list),
        "collectables-crafted" when plugin.BuyLists.For(node.Parameter) is { } list => CollectablesRun(c, CollectableKind.Crafted, list),
        "withdraw-gil" => new WithdrawGilStepRun(() => plugin.Configuration.RetainerGilToLeave,
            GoTo(c, plugin.Configuration.RetainerLocation, StepName(node)),
            plugin.RetainerScreens, plugin.RetainerExit, plugin.GameUi, plugin.Navigation, Plugin.ObjectTable, c.Stats, c.Activity.Add),
        "entrust" => new EntrustStepRun(plugin.AutoRetainer.Entrust, plugin.AutoRetainer.Ipc,
            GoTo(c, plugin.Configuration.RetainerLocation, StepName(node)),
            plugin.RetainerScreens, plugin.RetainerExit, plugin.GameUi, plugin.Navigation, Plugin.ObjectTable, c.Activity.Add),
        "wait" => new WaitStepRun(WaitStepRun.SecondsOf(node)),
        "snd" when node.Parameter is { } macro => new SndStepRun(plugin.Snd, macro, node.ParameterLabel ?? macro),
        "workshop-start" when plugin.WorkshopScreens.Ready && plugin.WorkshopProjects.Get(node.Parameter) is { } project
            => new WorkshopStartStepRun(project, GoTo(c, Destination.FcWorkshop, StepName(node), NotFreeForStation), plugin.WorkshopScreens, plugin.GameUi, plugin.Navigation,
                Plugin.ObjectTable, Plugin.Condition, plugin.Items.NameOf, c.Activity.Add),
        "workshop-turnin" when plugin.WorkshopScreens.Ready => new WorkshopTurnInStepRun(GoTo(c, Destination.FcWorkshop, StepName(node), NotFreeForStation), plugin.WorkshopScreens, plugin.GameUi, plugin.Navigation,
            Plugin.ObjectTable, Plugin.Condition, plugin.Items.NameOf, () => new StackPrep(Plugin.Log, plugin.GameUi, c.Activity.Add), c.Activity.Add),
        "gc-turnin" => new GcTurnInStepRun(plugin.AutoRetainer.Ipc, plugin.Lifestream, plugin.Navigation, plugin.GameUi, Plugin.CommandManager),
        _ => null,
    };

    /// <summary>The Sell step: its Sell list as it is now, sold at the bell of the Retainer Location.</summary>
    private IStepRun SellRun(AutomationController c, SellListData sell)
    {
        var cfg = plugin.Configuration;
        c.Activity.Add(LogLevel.Info, $"Selling the Sell list \"{sell.Name}\"");
        var list = sell.Items.Select(e => new SellEntry
        {
            Id = e.Id, ItemId = e.ItemId, ItemName = e.ItemName, Target = e.Target, Amount = e.Amount, Price = e.Price,
        }).ToList();
        var travel = GoTo(c, cfg.RetainerLocation, "Sell");
        return new SellStepRun(list, travel, plugin.RetainerScreens, plugin.RetainerExit, plugin.GameUi, plugin.Navigation,
            Plugin.ObjectTable, plugin.Items.NameOf, IsUnique, c.Stats, c.Activity.Add);
    }

    /// <summary>Whether an item is unique: one per inventory (the bags, a retainer, the saddlebag).</summary>
    private static bool IsUnique(uint itemId)
        => Plugin.DataManager.GetExcelSheet<Lumina.Excel.Sheets.Item>().GetRowOrDefault(itemId)?.IsUnique == true;

    /// <summary>The Buy step: its Buy list as it is now.</summary>
    private IStepRun BuyRun(AutomationController c, BuyListData buy)
    {
        c.Activity.Add(LogLevel.Info, $"Buying the Buy list \"{buy.Name}\"");
        return BuyRun(c, Copy(buy));
    }

    private static List<BuyEntry> Copy(BuyListData buy) => buy.Items.Select(e => e.Clone()).ToList();

    /// <summary>Buy for some rows of the Buy list (Collectable Turn-in spending a scrip before its cap).</summary>
    private IStepRun BuyRun(AutomationController c, IReadOnlyList<BuyEntry> list)
    {
        var npc = new BuyStepRun(list, plugin.Vendors, plugin.Deals, plugin.Shops, plugin.ShopExit, plugin.WorkshopScreens, plugin.Lifestream, plugin.Navigation,
            Plugin.ObjectTable, Plugin.ClientState, trip => Travel(c, trip), () => GoTo(c, Destination.FcHouse, "Buy"), () => Travel(c, Trip.ToFcWard(plugin.Lifestream, Plugin.ClientState)), PickedAppraiser,
            WhereNow, c.Stats, c.Activity.Add);

        // Rows bought on the market board: after the NPC vendors.
        var market = new List<MarketStepRun.Row>();
        foreach (var e in list.Where(e => e.ItemId != 0))
        {
            var item = plugin.Vendors.Get(e.ItemId);
            if (item != null && plugin.Deals.For(e, item, out _)?.Kind == VendorKind.Market) market.Add(new MarketStepRun.Row(e, item));
        }
        if (market.Count == 0) return npc;
        var board = new MarketStepRun(market, plugin.Vendors, plugin.Market, plugin.Shops, plugin.ShopExit, plugin.Lifestream, Plugin.ObjectTable,
            (spot, opened) => new VisitNpcRun(spot, opened, plugin.Vendors, plugin.Shops, plugin.Lifestream, plugin.Navigation,
                Plugin.ObjectTable, Plugin.ClientState, trip => Travel(c, trip), m => c.Activity.Add(LogLevel.Info, m), WhereNow),
            Plugin.Condition, plugin.Configuration, Plugin.Log, c.Stats, c.Activity.Add);
        return market.Count == list.Count(e => e.ItemId != 0) ? board : new ChainRun([npc, board], (o, m) => c.Activity.Add(LogLevel.Info, m));
    }

    /// <summary>A Collectable Turn-in step: to the nearest appraiser, spending scrips with its Buy list before the cap.</summary>
    private IStepRun CollectablesRun(AutomationController c, CollectableKind kind, BuyListData buy)
        => new CollectableTurnInStepRun(kind, plugin.Vendors, plugin.Deals, Copy(buy), plugin.Collectables, plugin.Shops, plugin.ShopExit,
            (spot, opened) => new VisitNpcRun(spot, opened, plugin.Vendors, plugin.Shops, plugin.Lifestream, plugin.Navigation,
                Plugin.ObjectTable, Plugin.ClientState, trip => Travel(c, trip), m => c.Activity.Add(LogLevel.Info, m), WhereNow),
            rows => BuyRun(c, rows), () => plugin.Configuration.CollectablesSkipAtCap, () => plugin.Configuration.CollectableAppraiser,
            c.Stats, c.Activity.Add);

    /// <summary>The Craft step, with the trip from Settings' "Teleport Prior To Crafting" first when it's on.</summary>
    private IStepRun CraftRun(AutomationController c, int listId, string listName)
    {
        var craft = new CraftStepRun(plugin.Artisan, listId, listName, () => plugin.ArtisanConsumables.MissingFor(listId),
            () => plugin.ArtisanProducts.Snapshot(listId), plugin.GameUi, Plugin.Condition, Plugin.ObjectTable, plugin.Windows, c.Activity.Add);
        var cfg = plugin.Configuration;
        if (!cfg.TeleportBeforeCrafting) return craft;
        var destination = cfg.TeleportBeforeCraftingTo;
        var travel = GoTo(c, destination, "Craft");
        // Resumed after a pause (a trip to the market board, say): back to the crafting spot first, then Artisan.
        return new ChainRun([travel, craft], (outcome, message)
            => c.Activity.Add(outcome == StepOutcome.Done ? LogLevel.Success : LogLevel.Warning, message),
            () => GoTo(c, destination, "Craft"));
    }

    /// <summary>
    /// <see cref="PlayerReadiness.NotFree(DateTime)"/> for the workshop steps: in the workshop a cutscene (a finished
    /// phase's) doesn't hold them, since they skip it themselves.
    /// </summary>
    private string? NotFreeForStation(DateTime now)
        => readiness.NotFree(now, cutsceneHolds: !HouseState.InWorkshop(Plugin.ClientState));

    /// <summary>A summoning bell this near counts as being at a city's bell.</summary>
    private const float BellNear = 30f;

    /// <summary>
    /// Being at one of the <see cref="Destination"/>s for a step: nothing when already there, else the trip, checked
    /// again on arrival.
    /// </summary>
    private IStepRun GoTo(AutomationController c, Destination destination, string stepName, Func<DateTime, string?>? notFree = null)
    {
        var city = plugin.Configuration.RetainerCity;
        var recorded = destination == Destination.Custom ? plugin.Configuration.CustomLocation : null;
        var place = recorded?.Describe(Plugin.DataManager) ?? DestinationText.Name(destination, city);
        return new PlaceRun(place, stepName, () => IsAt(destination, city), () => RawTrip(c, destination, city), WhereNow,
            notFree ?? readiness.NotFree, c.Activity.Add);
    }

    private bool IsAt(Destination destination, City city)
    {
        switch (destination)
        {
            case Destination.FcWorkshop:
                return HouseState.InWorkshop(Plugin.ClientState);
            case Destination.FcHouse:
                return HouseState.InFcHouse(Plugin.ClientState);
            case Destination.City:
                return plugin.GameUi.IsReady("RetainerList")
                       || (Plugin.ClientState.TerritoryType == Cities.Zone(city)
                           && plugin.RetainerScreens.BellWithin(Plugin.ObjectTable, BellNear));
            default:
                var spot = plugin.Configuration.CustomLocation;
                var me = Plugin.ObjectTable.LocalPlayer;
                return spot != null && me != null && Plugin.ClientState.TerritoryType == spot.Territory
                       && SpotRange.IsAt(me.Position, spot.Position, CustomLocationRun.ArriveRange)
                       && !Riding.Mounted(Plugin.Condition);
        }
    }

    /// <summary>The name of the zone the character is in.</summary>
    private string WhereNow()
    {
        var territory = Plugin.ClientState.TerritoryType;
        var zone = Plugin.DataManager.GetExcelSheet<Lumina.Excel.Sheets.TerritoryType>().GetRowOrDefault(territory)
            ?.PlaceName.ValueNullable?.Name.ExtractText();
        return string.IsNullOrEmpty(zone) ? $"zone {territory}" : zone;
    }

    /// <summary>
    /// The trip to one of the <see cref="Destination"/>s, a fresh one each time. The FC House is the workshop with Lifestream, then out
    /// through the workshop exit into the house (Lifestream's own way in follows the house's path setting,
    /// which may lead to the workshop). The FC Workshop, from inside the house, is a walk through the entrance
    /// to additional chambers, with Lifestream if that fails.
    /// </summary>
    private IStepRun RawTrip(AutomationController c, Destination destination, City city)
    {
        if (destination == Destination.Custom)
        {
            return new LazyRun(() => new CustomLocationRun(plugin.Configuration.CustomLocation, plugin.Configuration.TravelMount,
                plugin.Vendors, plugin.Lifestream, plugin.Navigation, Plugin.ObjectTable, Plugin.ClientState, Plugin.Condition,
                Plugin.DataManager, trip => Travel(c, trip), m => c.Activity.Add(LogLevel.Info, m)));
        }
        if (destination == Destination.City) return new LazyRun(() => ToCityBell(c, city));
        var trip = Trip.To(destination, plugin.Lifestream, Plugin.ClientState);
        if (destination == Destination.FcWorkshop)
        {
            // Already in the house (after buying from its staff, say): walk into the workshop instead of a teleport.
            return new LazyRun(() => !HouseState.InFcHouse(Plugin.ClientState)
                ? Travel(c, trip)
                : new FallbackRun(
                    new EnterWorkshopRun(Plugin.ObjectTable, plugin.Navigation, plugin.GameUi, Plugin.Condition, Plugin.ClientState, Plugin.DataManager),
                    () => Travel(c, trip),
                    m => c.Activity.Add(LogLevel.Warning, $"Couldn't walk into the workshop: {m} Using Lifestream instead.")));
        }
        var travel = Travel(c, trip);
        if (destination != Destination.FcHouse) return travel;
        var leave = new LeaveWorkshopRun(Plugin.ObjectTable, plugin.Navigation, plugin.GameUi, Plugin.Condition, Plugin.ClientState, Plugin.DataManager);
        return new ChainRun([travel, leave], (_, m) => c.Activity.Add(LogLevel.Info, m));
    }

    /// <summary>
    /// To the summoning bell in a city zone with the best route (the attuned aetheryte or aethernet shard nearest
    /// it), walked to and opened: done once the retainer list is up.
    /// </summary>
    private IStepRun ToCityBell(AutomationController c, City city)
    {
        var bell = plugin.Vendors.SummoningBellsIn(Cities.Zone(city))
            .Select(b => (Bell: b, Point: VendorRoutes.Best(b, out var d), Distance: d))
            .Where(b => b.Point != null)
            .OrderBy(b => b.Distance)
            .Select(b => b.Bell)
            .FirstOrDefault();
        if (bell == null)
            return new FailedRun($"No summoning bell found in {Cities.Name(city)} (or no attuned aetheryte there).");
        return new VisitNpcRun(bell, () => plugin.GameUi.IsReady("RetainerList"), plugin.Vendors, plugin.Shops, plugin.Lifestream,
            plugin.Navigation, Plugin.ObjectTable, Plugin.ClientState, trip => Travel(c, trip), m => c.Activity.Add(LogLevel.Info, m),
            WhereNow, logTrip: false);
    }

    /// <summary>
    /// The collectable appraiser picked in Settings, when this character can use it: scrips are spent at the
    /// exchange beside it too. Null for Nearest.
    /// </summary>
    private VendorSpot? PickedAppraiser()
    {
        var key = plugin.Configuration.CollectableAppraiser;
        if (key.Length == 0) return null;
        var picked = plugin.Vendors.Appraisers.FirstOrDefault(a => a.Spot.Key == key);
        return picked != null && Appraisers.Unlocked(picked) && Appraisers.Reachable(picked) ? picked.Spot : null;
    }

    /// <summary>A trip with Lifestream, with the usual retries.</summary>
    private TravelStepRun Travel(AutomationController c, Trip trip)
        => new(plugin.Lifestream, plugin.Navigation, plugin.Windows, readiness, Plugin.ClientState, Plugin.Condition, trip, c.Activity.Add);

    /// <summary>A pass of the sequence begins: counted for the Dashboard (not for a one-off step run alone).</summary>
    private void CountRun(AutomationController c)
    {
        if (!once) c.Stats.BeginPass(plugin.Configuration.SequenceName ?? "New sequence");
    }

    private void EndStep(AutomationController c, StepOutcome outcome, DateTime now)
    {
        if (outcome == StepOutcome.DoneWithWarning) c.Stats.PassWarning();
        if (outcome == StepOutcome.Done && stepNode is { } done)
        {
            var name = done.ParameterLabel ?? done.Parameter ?? "";
            if (done.StepType == "craft") c.Stats.Craft(name);
            else if (done.StepType == "gather") c.Stats.Gather(name);
            else if (done.StepType == "snd") c.Stats.Script(name);
        }
        var ended = step!;
        var message = ended.Message;
        DebugLog.Write("Step end: {Step} → {Outcome} after {Duration:hh\\:mm\\:ss}; last status \"{Status}\"; message: {Message}",
            stepNode == null ? "?" : StepName(stepNode), outcome, now - stepStartedAt, ended.Status, message ?? "none");
        step = null;
        stepNode = null;
        waitForCharacter = true;
        waitingSince = null;

        if (outcome == StepOutcome.Failed)
        {
            // Stop what the step had going (a delivery, a list, a trip) before the run ends; keep its own message.
            try
            {
                ended.Stop();
            }
            catch (Exception ex)
            {
                Plugin.Log.Warning(ex, "Stopping the failed step threw");
            }
            if (ended.Message is { } extra && extra != message && extra.StartsWith("Couldn't", StringComparison.Ordinal))
                c.Activity.Add(LogLevel.Warning, extra);
            c.Fail(message ?? "a step failed");
            return;
        }
        c.Activity.Add(outcome == StepOutcome.Done ? LogLevel.Success : LogLevel.Warning, message ?? "Step done");
        var worked = outcome == StepOutcome.Done && now - stepStartedAt >= WorkedFor;
        foreach (var f in frames)
        {
            f.StepsThisPass++;
            if (worked) f.Worked = true;
        }
        frames[^1].Index++;
    }

    // ---------------------------------------------------------------- checks before starting

    /// <summary>Everything that would stop the sequence from running; warnings go straight to the log.</summary>
    private List<string> Check(AutomationController c)
    {
        var problems = new List<string>();
        if (plugin.Dependencies.MissingRequired is { Count: > 0 } critical)
        {
            problems.Add($"Critical plugins are missing: {string.Join(", ", critical.Select(d => d.DisplayName))}. Install and enable them on the Plugins tab.");
            return problems;
        }
        if (nodes.Count == 0)
        {
            problems.Add("The sequence is empty. Build one on the Automate tab.");
            return problems;
        }

        var runnable = 0;
        var unsupported = new SortedSet<string>();
        foreach (var node in All(nodes))
        {
            if (node.Kind == NodeKind.Loop)
            {
                var block = node.Loop == LoopKind.If ? "An If block" : "A While loop";
                if (node.Loop != LoopKind.Times && node.Metric == WhileMetric.ItemCount && node.ItemId == 0)
                    problems.Add($"{block} counts an item but no item is chosen.");
                if (node.Loop != LoopKind.Times && node.Metric == WhileMetric.Scrips && node.ItemId == 0)
                    problems.Add($"{block} counts scrips but no scrip is chosen.");
                if (node.Loop != LoopKind.Times && node.Metric == WhileMetric.GatherableNow)
                {
                    if (node.Parameter == null)
                        problems.Add($"{block} checks what's gatherable now but no gather list is chosen.");
                    else if (!plugin.Dependencies.IsLoaded(GatherBuddyIpc.InternalName))
                        problems.Add($"{block} checks what's gatherable now, which needs GatherBuddy Reborn; it isn't installed or enabled (Plugins tab).");
                    else if (UnreadableGatherLists() is { } unreadable)
                        problems.Add(unreadable);
                    else if (plugin.GatherLists.Lists.Count > 0 && plugin.GatherLists.Find(node.Parameter) == null)
                        problems.Add($"{block} checks the gather list \"{node.Parameter}\", which isn't in GatherBuddy Reborn any more; pick another on the Automate tab.");
                }
                continue;
            }

            switch (node.StepType)
            {
                case "gather":
                    runnable++;
                    if (node.Parameter == null) problems.Add("A Gather step has no gather list chosen.");
                    if (!plugin.Dependencies.IsLoaded(GatherBuddyIpc.InternalName))
                        problems.Add("Gather needs GatherBuddy Reborn, which isn't installed or enabled (Plugins tab).");
                    else if (node.Parameter != null && UnreadableGatherLists() is { } unreadable)
                        problems.Add(unreadable);
                    break;
                case "craft":
                    runnable++;
                    if (!int.TryParse(node.Parameter, out _)) problems.Add("A Craft step has no crafting list chosen.");
                    if (!plugin.Dependencies.IsLoaded(ArtisanIpc.InternalName))
                        problems.Add("Craft needs Artisan, which isn't installed or enabled (Plugins tab).");
                    break;
                case "sell":
                    runnable++;
                    CheckSell(node, problems);
                    break;
                case "buy":
                    runnable++;
                    CheckBuy(node, problems);
                    break;
                case "stop" or "logout" or "wait":
                    runnable++;
                    break;
                case "run-sequence":
                    runnable++;
                    if (node.Parameter == null) problems.Add("A Run Sequence step has no sequence chosen.");
                    else if (!plugin.Sequences.Exists(node.Parameter))
                        problems.Add($"A Run Sequence step's sequence \"{node.Parameter}\" isn't saved any more; pick another on the Automate tab.");
                    if (!once && plugin.SequenceDirtyNow)
                        problems.Add("The sequence has a Run Sequence step, which loads another sequence in its place: save this one first so its unsaved changes aren't lost.");
                    break;
                case "snd":
                    runnable++;
                    if (node.Parameter == null)
                        problems.Add("A Run SomethingNeedDoing Script step has no macro chosen.");
                    else if (!plugin.Dependencies.IsLoaded(Integrations.SomethingNeedDoing.SndIpc.InternalName))
                        problems.Add("Run SomethingNeedDoing Script needs SomethingNeedDoing, which isn't installed or enabled (Plugins tab).");
                    else if (plugin.Snd.Macros.Count > 0 && plugin.Snd.Find(node.Parameter, node.ParameterLabel) == null)
                        problems.Add($"The SomethingNeedDoing macro \"{node.ParameterLabel ?? node.Parameter}\" isn't in SND any more; pick another on the Automate tab.");
                    break;
                case "withdraw-gil":
                    runnable++;
                    CheckWithdrawGil(problems);
                    break;
                case "gc-turnin":
                    runnable++;
                    CheckGcTurnIn(problems);
                    break;
                case "entrust":
                    runnable++;
                    if (!plugin.Dependencies.IsLoaded(AutoRetainerIntegration.PluginName))
                        problems.Add("Entrust to Retainers uses AutoRetainer's entrust plans, and AutoRetainer isn't installed or enabled (Plugins tab).");
                    CheckRetainerLocation(problems);
                    break;
                case "workshop-start":
                    runnable++;
                    if (plugin.WorkshopScreens.StringsError is { } startError) problems.Add(startError);
                    if (node.Parameter == null) problems.Add("A Start Workshop Project step has no project chosen.");
                    else if (plugin.WorkshopProjects.Get(node.Parameter) == null)
                        problems.Add($"A Start Workshop Project step's project \"{node.ParameterLabel ?? node.Parameter}\" isn't in the game data; pick another on the Automate tab.");
                    break;
                case "workshop-turnin":
                    runnable++;
                    if (plugin.WorkshopScreens.StringsError is { } turnInError) problems.Add(turnInError);
                    break;
                case "collectables-gathered" or "collectables-crafted":
                    runnable++;
                    CheckCollectables(node, problems);
                    break;
                default:
                    unsupported.Add(StepName(node));
                    break;
            }
        }

        if (runnable == 0)
            problems.Add("Nothing in the sequence can run.");
        else if (unsupported.Count > 0)
            c.Activity.Add(LogLevel.Warning, $"Not working yet, will be skipped: {string.Join(", ", unsupported)}");
        return problems.Distinct().ToList();
    }

    /// <summary>Why there are no gather lists to pick from, when reading them failed; null otherwise.</summary>
    private string? UnreadableGatherLists()
        => plugin.GatherLists.Lists.Count == 0 ? plugin.GatherLists.Problem : null;

    private void CheckSell(SequenceNode node, List<string> problems)
    {
        var list = plugin.SellLists.For(node.Parameter);
        if (list == null)
            problems.Add($"A Sell step's list \"{node.ParameterLabel ?? node.Parameter}\" was deleted; pick another on the Automate tab.");
        else if (!list.Items.Any(e => e.ItemId != 0))
            problems.Add($"Sell: the Sell list \"{list.Name}\" is empty.");
        CheckRetainerLocation(problems);
    }

    /// <summary>Going to a city's bell needs the game data (where the bells are) to be read.</summary>
    private void CheckRetainerLocation(List<string> problems)
    {
        var cfg = plugin.Configuration;
        if (cfg.RetainerLocation == Destination.City && !plugin.Vendors.IsReady)
            problems.Add($"The Retainer Location For Buy/Sell ({Cities.Name(cfg.RetainerCity)}) needs the game data, which is still loading; try again in a few seconds.");
    }

    private void CheckWithdrawGil(List<string> problems) => CheckRetainerLocation(problems);

    private unsafe void CheckGcTurnIn(List<string> problems)
    {
        if (!plugin.Dependencies.IsLoaded(AutoRetainerIntegration.PluginName))
            problems.Add("Grand Company Turn-in is done by AutoRetainer, and it isn't installed or enabled (Plugins tab).");
        var ps = FFXIVClientStructs.FFXIV.Client.Game.UI.PlayerState.Instance();
        if (ps != null && ps->IsLoaded && ps->GrandCompany == 0)
            problems.Add("Grand Company Turn-in: this character isn't in a Grand Company.");
    }

    private void CheckCollectables(SequenceNode node, List<string> problems)
    {
        if (plugin.BuyLists.For(node.Parameter) == null)
            problems.Add($"A Collectable Turn-in step's Buy list \"{node.ParameterLabel ?? node.Parameter}\" was deleted; pick another on the Automate tab.");
        if (!plugin.Vendors.IsReady)
            problems.Add("Collectable Turn-in: the game data is still loading; try again in a few seconds.");
    }

    private void CheckBuy(SequenceNode node, List<string> problems)
    {
        var list = plugin.BuyLists.For(node.Parameter);
        if (list == null)
            problems.Add($"A Buy step's list \"{node.ParameterLabel ?? node.Parameter}\" was deleted; pick another on the Automate tab.");
        else if (!list.Items.Any(e => e.ItemId != 0))
            problems.Add($"Buy: the Buy list \"{list.Name}\" is empty.");
        if (!plugin.Vendors.IsReady)
            problems.Add("Buy: the vendor list is still loading; try again in a few seconds.");
    }

    /// <summary>The blocks in order, loops with their contents in brackets, for the debug log.</summary>
    private static string Outline(IEnumerable<SequenceNode> blocks)
        => string.Join(", ", blocks.Select(n => n.Kind == NodeKind.Loop
            ? $"{Describe(n)} [{Outline(n.Children)}]{(n.Loop == LoopKind.If && n.HasElse ? $" Else [{Outline(n.ElseChildren)}]" : "")}"
            : (n.ParameterLabel ?? n.Parameter) is { } p ? $"{StepName(n)} ({p})" : StepName(n)));

    /// <summary>Every block, nested ones included (Else blocks only where the If has an Else: otherwise they never run).</summary>
    private static IEnumerable<SequenceNode> All(IEnumerable<SequenceNode> nodes)
        => nodes.SelectMany(n => All(n.HasElse ? n.Inner() : n.Children).Prepend(n));

    private static string StepName(SequenceNode node) => StepCatalog.Get(node.StepType)?.Name ?? node.StepType;

    /// <summary>"Gather: Maple Logs", "Wait: 30 seconds", or just the action's name when it has no choice.</summary>
    private static string Label(SequenceNode node)
    {
        var choice = node.ParameterLabel ?? (node.StepType == "wait" ? $"{WaitStepRun.SecondsOf(node)} seconds" : null);
        return string.IsNullOrEmpty(choice) ? StepName(node) : $"{StepName(node)}: {choice}";
    }

    private static string Describe(SequenceNode loop)
        => loop.Loop switch
        {
            LoopKind.While => $"While {ConditionText.Describe(loop)}",
            LoopKind.If => $"If {ConditionText.Describe(loop)}",
            _ => $"Repeat {loop.Count}×",
        };
}

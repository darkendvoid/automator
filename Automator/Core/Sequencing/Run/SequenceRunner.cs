using System;
using System.Collections.Generic;
using System.Linq;
using Automator.Core.GameData;
using Automator.Integrations.Artisan;
using Automator.Integrations.GatherBuddy;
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

    private readonly Plugin plugin;
    private readonly PlayerReadiness readiness;

    /// <summary>Where the run is: one frame per list being walked, the sequence itself at the bottom.</summary>
    private readonly List<Frame> frames = new();

    /// <summary>Steps that can't run yet and were already reported, so each is mentioned once per run.</summary>
    private readonly HashSet<Guid> skipped = new();

    private IStepRun? step;
    private SequenceNode? stepNode;
    private bool waitForCharacter;
    private int round;

    public SequenceRunner(Plugin plugin)
    {
        this.plugin = plugin;
        readiness = new PlayerReadiness(Plugin.Condition, Plugin.ObjectTable);
    }

    private sealed class Frame(List<SequenceNode> list, SequenceNode? loop)
    {
        public List<SequenceNode> List { get; } = list;
        public SequenceNode? Loop { get; } = loop;
        public int Index { get; set; }
        public int Pass { get; set; } = 1;

        /// <summary>Steps run during this pass, nested ones included; a pass with none would spin forever.</summary>
        public int StepsThisPass { get; set; }
    }

    private Sequence Sequence => plugin.Configuration.Sequence;

    public string Name => plugin.Configuration.SequenceName is { } n ? $"Sequence \"{n}\"" : "Sequence";

    public string Status { get; private set; } = "";

    /// <summary>The step running now, for the editor to highlight.</summary>
    public Guid? CurrentStep => step != null ? stepNode?.Id : null;

    /// <summary>Which pass a loop is on while the run is inside it, or null.</summary>
    public int? PassOf(Guid loopId) => frames.FirstOrDefault(f => f.Loop?.Id == loopId)?.Pass;

    public int Round => round;

    // ---------------------------------------------------------------- lifecycle

    public void OnStart(AutomationController c)
    {
        Reset();
        var problems = Check(c);
        if (problems.Count > 0)
        {
            foreach (var p in problems) c.Activity.Add(LogLevel.Error, p);
            c.Stop(problems.Count == 1 ? $"Can't start: {problems[0]}" : $"Can't start: {problems.Count} problems (see the Dashboard log)");
            return;
        }
        frames.Add(new Frame(Sequence.Nodes, null));
        round = 1;
        waitForCharacter = true;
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
            EndStep(c, outcome);
            return;
        }

        if (waitForCharacter)
        {
            if (readiness.Blocker(now) is { } why)
            {
                Status = $"Waiting: {why}";
                return;
            }
            waitForCharacter = false;
        }

        for (var moves = 0; moves < MovesPerFrame && c.IsRunning && step == null; moves++)
            Advance(c, now);
    }

    public void OnPause(AutomationController c) => step?.Pause();

    public void OnResume(AutomationController c)
    {
        step?.Resume(DateTime.Now);
        waitForCharacter = step == null;
    }

    public void OnStop(AutomationController c)
    {
        if (step != null)
        {
            step.Stop();
            if (step.Message is { } m && m.StartsWith("Couldn't", StringComparison.Ordinal))
                c.Activity.Add(LogLevel.Warning, m);
        }
        Reset();
    }

    private void Reset()
    {
        step = null;
        stepNode = null;
        frames.Clear();
        skipped.Clear();
        round = 0;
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
                if (ShouldRun(c, node, 1)) frames.Add(new Frame(node.Children, node));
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
            if (top.StepsThisPass == 0)
            {
                c.Stop("Stopped: nothing in the sequence ran (every loop's condition was false?)");
                return;
            }
            round++;
            top.Index = 0;
            top.StepsThisPass = 0;
            c.Activity.Add(LogLevel.Info, $"Sequence done; starting round {round}");
            return;
        }

        var loop = top.Loop;
        if (top.StepsThisPass > 0 && ShouldRun(c, loop, top.Pass + 1))
        {
            top.Pass++;
            top.Index = 0;
            top.StepsThisPass = 0;
            return;
        }
        if (top.StepsThisPass == 0)
            c.Activity.Add(LogLevel.Warning, $"{Describe(loop)}: nothing inside it ran, leaving the loop");
        frames.RemoveAt(frames.Count - 1);
        frames[^1].Index++;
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

        var current = Measure(loop);
        var holds = Compare(current, loop.Comparison, loop.Value);
        c.Activity.Add(LogLevel.Info, holds
            ? $"While {ConditionText.Describe(loop)}: {current:N0}, so pass {pass}"
            : $"While {ConditionText.Describe(loop)}: {current:N0}, so done");
        return holds;
    }

    private static long Measure(SequenceNode loop) => loop.Metric switch
    {
        WhileMetric.Gil => GameState.Gil(),
        WhileMetric.CompanySeals => GameState.CompanySeals(),
        _ => GameState.ItemCount(loop.ItemId),
    };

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
        var run = CreateRun(c, node);
        if (run == null)
        {
            if (skipped.Add(node.Id))
                c.Activity.Add(LogLevel.Warning, $"Skipped {StepName(node)}: it can't run yet");
            return;
        }
        step = run;
        stepNode = node;
        c.Activity.Add(LogLevel.Info, $"{StepName(node)}: {node.ParameterLabel ?? node.Parameter}");
        run.Start(now);
        Status = run.Status;
    }

    private IStepRun? CreateRun(AutomationController c, SequenceNode node) => node.StepType switch
    {
        "gather" when node.Parameter is { } list
            => new GatherStepRun(plugin.GatherBuddy, plugin.GatherLists, list, m => c.Activity.Add(LogLevel.Warning, m)),
        "craft" when int.TryParse(node.Parameter, out var id) => CraftRun(c, id, node.ParameterLabel ?? $"list {id}"),
        _ => null,
    };

    /// <summary>The Craft step, with the trip from Settings' "Teleport Prior To Crafting" first when it's on.</summary>
    private IStepRun CraftRun(AutomationController c, int listId, string listName)
    {
        var craft = new CraftStepRun(plugin.Artisan, listId, listName);
        var cfg = plugin.Configuration;
        if (!cfg.TeleportBeforeCrafting) return craft;
        var travel = new TravelStepRun(plugin.Lifestream, Plugin.ClientState, Plugin.Condition, cfg.TeleportBeforeCraftingTo);
        return new ChainRun([travel, craft], (outcome, message)
            => c.Activity.Add(outcome == StepOutcome.Done ? LogLevel.Success : LogLevel.Warning, message));
    }

    private void EndStep(AutomationController c, StepOutcome outcome)
    {
        var message = step!.Message;
        step = null;
        stepNode = null;
        waitForCharacter = true;

        if (outcome == StepOutcome.Failed)
        {
            c.Activity.Add(LogLevel.Error, message ?? "A step failed.");
            c.Stop($"Stopped: {message ?? "a step failed"}");
            return;
        }
        c.Activity.Add(outcome == StepOutcome.Done ? LogLevel.Success : LogLevel.Warning, message ?? "Step done");
        foreach (var f in frames) f.StepsThisPass++;
        frames[^1].Index++;
    }

    // ---------------------------------------------------------------- checks before starting

    /// <summary>Everything that would stop the sequence from running; warnings go straight to the log.</summary>
    private List<string> Check(AutomationController c)
    {
        var problems = new List<string>();
        if (Sequence.Nodes.Count == 0)
        {
            problems.Add("The sequence is empty. Build one on the Automate tab.");
            return problems;
        }

        var runnable = 0;
        var unsupported = new SortedSet<string>();
        foreach (var node in All(Sequence.Nodes))
        {
            if (node.Kind == NodeKind.Loop)
            {
                if (node.Loop == LoopKind.While && node.Metric == WhileMetric.ItemCount && node.ItemId == 0)
                    problems.Add("A While loop counts an item but no item is chosen.");
                continue;
            }

            switch (node.StepType)
            {
                case "gather":
                    runnable++;
                    if (node.Parameter == null) problems.Add("A Gather step has no gather list chosen.");
                    if (!plugin.Dependencies.IsLoaded(GatherBuddyIpc.InternalName))
                        problems.Add("Gather needs GatherBuddy Reborn, which isn't installed or enabled (Plugins tab).");
                    break;
                case "craft":
                    runnable++;
                    if (!int.TryParse(node.Parameter, out _)) problems.Add("A Craft step has no crafting list chosen.");
                    if (!plugin.Dependencies.IsLoaded(ArtisanIpc.InternalName))
                        problems.Add("Craft needs Artisan, which isn't installed or enabled (Plugins tab).");
                    if (plugin.Configuration.TeleportBeforeCrafting && !plugin.Dependencies.IsLoaded(LifestreamIpc.InternalName))
                        problems.Add("Teleport Prior To Crafting needs Lifestream, which isn't installed or enabled (Plugins tab).");
                    break;
                default:
                    unsupported.Add(StepName(node));
                    break;
            }
        }

        if (runnable == 0)
            problems.Add("Nothing in the sequence can run yet: only Gather and Craft work so far.");
        else if (unsupported.Count > 0)
            c.Activity.Add(LogLevel.Warning, $"Not working yet, will be skipped: {string.Join(", ", unsupported)}");
        return problems.Distinct().ToList();
    }

    private static IEnumerable<SequenceNode> All(IEnumerable<SequenceNode> nodes)
        => nodes.SelectMany(n => All(n.Children).Prepend(n));

    private static string StepName(SequenceNode node) => StepCatalog.Get(node.StepType)?.Name ?? node.StepType;

    private static string Describe(SequenceNode loop)
        => loop.Loop == LoopKind.While ? $"While {ConditionText.Describe(loop)}" : $"Repeat {loop.Count}×";
}

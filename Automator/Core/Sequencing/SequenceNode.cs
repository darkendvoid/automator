using System;
using System.Collections.Generic;
using System.Linq;

namespace Automator.Core.Sequencing;

public enum NodeKind
{
    Loop,
    Step,
}

public enum LoopKind
{
    /// <summary>Run the body <see cref="SequenceNode.Count"/> times.</summary>
    Times,

    /// <summary>Run the body while the condition holds (checked before each pass).</summary>
    While,

    /// <summary>
    /// Run the body once if the condition holds when the sequence gets to it; otherwise run its Else blocks, if it
    /// has an Else, or skip it. Not a loop.
    /// </summary>
    If,
}

/// <summary>What a While loop or an If block compares.</summary>
public enum WhileMetric
{
    Gil,
    CompanySeals,
    ItemCount,

    /// <summary>One kind of scrip (the scrip's item in <see cref="SequenceNode.ItemId"/>).</summary>
    Scrips,

    /// <summary>
    /// How many items still short on a GatherBuddy Reborn gather list (named in <see cref="SequenceNode.Parameter"/>)
    /// can be gathered right now: timed nodes and fish that are down don't count.
    /// </summary>
    GatherableNow,

    /// <summary>Venture tokens, which retainers spend on each venture (kept with the currencies).</summary>
    Ventures,
}

public enum Comparison
{
    Greater,
    GreaterOrEqual,
    Less,
    LessOrEqual,
    Equal,
    NotEqual,
}

public static class ConditionText
{
    public static string Name(WhileMetric m) => m switch
    {
        WhileMetric.Gil => "Gil",
        WhileMetric.CompanySeals => "Company Seals",
        WhileMetric.Scrips => "Scrips",
        WhileMetric.GatherableNow => "Gatherable Now",
        WhileMetric.Ventures => "Ventures",
        _ => "Item Count",
    };

    public static string Symbol(Comparison c) => c switch
    {
        Comparison.Greater => ">",
        Comparison.GreaterOrEqual => ">=",
        Comparison.Less => "<",
        Comparison.LessOrEqual => "<=",
        Comparison.Equal => "==",
        _ => "!=",
    };

    /// <summary>"Gil < 100,000", "Maple Log >= 500".</summary>
    public static string Describe(SequenceNode n)
    {
        var subject = n.Metric switch
        {
            WhileMetric.ItemCount => n.ItemName ?? "item count",
            WhileMetric.Scrips => n.ItemName ?? "scrips",
            WhileMetric.GatherableNow => $"Gatherable now on {n.ParameterLabel ?? "a gather list"}",
            _ => Name(n.Metric),
        };
        return $"{subject} {Symbol(n.Comparison)} {n.Value:N0}";
    }
}

/// <summary>
/// One block in a sequence: a loop or If block (which holds more blocks) or a step (one action). Kept as a single
/// flat class so the plugin configuration serialises it without type information.
/// </summary>
[Serializable]
public sealed class SequenceNode
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public NodeKind Kind { get; set; }

    // Loop
    public LoopKind Loop { get; set; } = LoopKind.Times;
    public int Count { get; set; } = 3;
    public List<SequenceNode> Children { get; set; } = new();

    /// <summary>If blocks only: whether it has an Else, run instead of <see cref="Children"/> when the condition is false.</summary>
    public bool HasElse { get; set; }

    /// <summary>The If block's Else blocks (see <see cref="HasElse"/>).</summary>
    public List<SequenceNode> ElseChildren { get; set; } = new();

    /// <summary>Every block directly inside this one: the body, then any Else blocks.</summary>
    public IEnumerable<SequenceNode> Inner() => Children.Concat(ElseChildren);

    // While loop condition
    public WhileMetric Metric { get; set; } = WhileMetric.Gil;
    public Comparison Comparison { get; set; } = Comparison.Less;
    public int Value { get; set; } = 100_000;

    /// <summary>For <see cref="WhileMetric.ItemCount"/> and <see cref="WhileMetric.Scrips"/>: the item (or scrip) and its name when picked.</summary>
    public uint ItemId { get; set; }
    public string? ItemName { get; set; }

    // Step
    /// <summary>Which action, an id from <see cref="StepCatalog"/>.</summary>
    public string StepType { get; set; } = "";

    /// <summary>
    /// The step's choice, e.g. the gather list name or the Artisan list id; for a <see cref="WhileMetric.GatherableNow"/>
    /// condition, the gather list.
    /// </summary>
    public string? Parameter { get; set; }

    /// <summary>What <see cref="Parameter"/> looked like when picked, shown when its source is unavailable.</summary>
    public string? ParameterLabel { get; set; }

    public static SequenceNode NewLoop(LoopKind kind) => new() { Kind = NodeKind.Loop, Loop = kind };

    public static SequenceNode NewStep(string stepType) => new() { Kind = NodeKind.Step, StepType = stepType };

    /// <summary>A copy with fresh ids all the way down.</summary>
    public SequenceNode Clone() => new()
    {
        Kind = Kind,
        Loop = Loop,
        Count = Count,
        Metric = Metric,
        Comparison = Comparison,
        Value = Value,
        ItemId = ItemId,
        ItemName = ItemName,
        StepType = StepType,
        Parameter = Parameter,
        ParameterLabel = ParameterLabel,
        Children = Children.Select(c => c.Clone()).ToList(),
        HasElse = HasElse,
        ElseChildren = ElseChildren.Select(c => c.Clone()).ToList(),
    };

    /// <summary>True when <paramref name="id"/> is this node or anywhere inside it.</summary>
    public bool Contains(Guid id) => Id == id || Inner().Any(c => c.Contains(id));
}

/// <summary>The sequence built on the Automate tab: its top-level blocks run in order, over and over until stopped.</summary>
[Serializable]
public sealed class Sequence
{
    public List<SequenceNode> Nodes { get; set; } = new();

    /// <summary>Total blocks, loops included.</summary>
    public int Count => CountIn(Nodes);

    /// <summary>The list holding <paramref name="id"/> and its index there, or null.</summary>
    public (List<SequenceNode> List, int Index)? Locate(Guid id) => Locate(Nodes, id);

    /// <summary>Takes <paramref name="id"/> out of wherever it is and returns it.</summary>
    public SequenceNode? Remove(Guid id)
    {
        if (Locate(id) is not var (list, index)) return null;
        var node = list[index];
        list.RemoveAt(index);
        return node;
    }

    /// <summary>Renames old step ids (see <see cref="StepCatalog.Migrate"/>). True when anything changed.</summary>
    public bool MigrateStepTypes() => MigrateIn(Nodes);

    private static bool MigrateIn(List<SequenceNode> nodes)
    {
        var changed = false;
        foreach (var n in nodes)
        {
            var id = StepCatalog.Migrate(n.StepType);
            if (id != n.StepType)
            {
                n.StepType = id;
                changed = true;
            }
            changed |= MigrateIn(n.Children);
            changed |= MigrateIn(n.ElseChildren);
        }
        return changed;
    }

    private static int CountIn(List<SequenceNode> nodes) => nodes.Sum(n => 1 + CountIn(n.Children) + CountIn(n.ElseChildren));

    private static (List<SequenceNode>, int)? Locate(List<SequenceNode> list, Guid id)
    {
        for (var i = 0; i < list.Count; i++)
        {
            if (list[i].Id == id) return (list, i);
            if (Locate(list[i].Children, id) is { } inner) return inner;
            if (Locate(list[i].ElseChildren, id) is { } inElse) return inElse;
        }
        return null;
    }
}

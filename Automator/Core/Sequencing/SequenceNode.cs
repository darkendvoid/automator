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

    /// <summary>Run the body until the run is stopped.</summary>
    Forever,
}

/// <summary>
/// One block in a sequence: a loop (which holds more blocks) or a step (one automation). Kept as a single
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

    // Step
    /// <summary>Which automation, an id from <see cref="StepCatalog"/>.</summary>
    public string StepType { get; set; } = "";

    /// <summary>The step's choice, e.g. the gather list name or the Artisan list id.</summary>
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
        StepType = StepType,
        Parameter = Parameter,
        ParameterLabel = ParameterLabel,
        Children = Children.Select(c => c.Clone()).ToList(),
    };

    /// <summary>True when <paramref name="id"/> is this node or anywhere inside it.</summary>
    public bool Contains(Guid id) => Id == id || Children.Any(c => c.Contains(id));
}

/// <summary>The sequence built on the Automate tab: its top-level blocks run in order, once.</summary>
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

    private static int CountIn(List<SequenceNode> nodes) => nodes.Sum(n => 1 + CountIn(n.Children));

    private static (List<SequenceNode>, int)? Locate(List<SequenceNode> list, Guid id)
    {
        for (var i = 0; i < list.Count; i++)
        {
            if (list[i].Id == id) return (list, i);
            if (Locate(list[i].Children, id) is { } inner) return inner;
        }
        return null;
    }
}

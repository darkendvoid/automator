using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Interface;

namespace Automator.Core.Sequencing;

/// <summary>What a step lets you pick.</summary>
public enum StepParameter
{
    None,

    /// <summary>A GatherBuddy Reborn auto-gather list, by name.</summary>
    GatherList,

    /// <summary>An Artisan crafting list, by id.</summary>
    CraftList,
}

/// <summary>An automation that can be dragged into a sequence.</summary>
public sealed record StepDefinition(
    string Id,
    string Name,
    string Category,
    FontAwesomeIcon Icon,
    Vector4 Color,
    string Description,
    StepParameter Parameter = StepParameter.None,
    string? RequiresPlugin = null);

/// <summary>Every step the Automate tab offers, in palette order.</summary>
public static class StepCatalog
{
    private static readonly Vector4 Green = new(0.42f, 0.82f, 0.46f, 1f);
    private static readonly Vector4 Amber = new(0.98f, 0.70f, 0.26f, 1f);
    private static readonly Vector4 Gold = new(0.95f, 0.82f, 0.36f, 1f);
    private static readonly Vector4 Blue = new(0.45f, 0.66f, 1.00f, 1f);

    public static readonly IReadOnlyList<StepDefinition> All =
    [
        new("gather", "Gather", "Gathering & crafting", FontAwesomeIcon.Leaf, Green,
            "Run a GatherBuddy Reborn auto-gather list until it's done.",
            StepParameter.GatherList, "GatherBuddyReborn"),
        new("craft", "Craft", "Gathering & crafting", FontAwesomeIcon.Hammer, Amber,
            "Run an Artisan crafting list until it's done.",
            StepParameter.CraftList, "Artisan"),
        new("sell-market", "Sell on Market", "Selling", FontAwesomeIcon.Coins, Gold,
            "List items on the market board."),
        new("gc-turnin", "Grand Company Turn-in", "Selling", FontAwesomeIcon.Flag, Blue,
            "Hand in items to your Grand Company for seals."),
    ];

    public static StepDefinition? Get(string id) => All.FirstOrDefault(s => s.Id == id);
}

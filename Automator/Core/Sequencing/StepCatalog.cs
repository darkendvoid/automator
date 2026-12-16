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

    /// <summary>One of the Sell tab's lists, by id; none means the one the Sell tab is on.</summary>
    SellList,

    /// <summary>One of the Buy tab's lists, by id; none means the one the Buy tab is on.</summary>
    BuyList,

    /// <summary>A saved sequence, by name.</summary>
    Sequence,

    /// <summary>A SomethingNeedDoing macro, by its id (its name in the label).</summary>
    SndMacro,

    /// <summary>A company crafting project, by its CompanyCraftSequence row id (its item's name in the label).</summary>
    WorkshopProject,

    /// <summary>A number of seconds, in the step's <see cref="SequenceNode.Parameter"/>.</summary>
    Seconds,
}

/// <summary>An action that can be dragged into a sequence (placed there, it's a step).</summary>
public sealed record StepDefinition(
    string Id,
    string Name,
    string Category,
    FontAwesomeIcon Icon,
    Vector4 Color,
    string Description,
    StepParameter Parameter = StepParameter.None,
    params string[] RequiresPlugins);

/// <summary>Every step the Automate tab offers, in palette order.</summary>
public static class StepCatalog
{
    private static readonly Vector4 Green = new(0.42f, 0.82f, 0.46f, 1f);
    private static readonly Vector4 Amber = new(0.98f, 0.70f, 0.26f, 1f);
    private static readonly Vector4 Violet = new(0.72f, 0.56f, 1.00f, 1f);
    private static readonly Vector4 Blue = new(0.45f, 0.66f, 1.00f, 1f);
    private static readonly Vector4 Gold = new(0.95f, 0.82f, 0.36f, 1f);
    private static readonly Vector4 Lime = new(0.66f, 0.86f, 0.36f, 1f);
    private static readonly Vector4 Red = new(0.95f, 0.45f, 0.45f, 1f);
    private static readonly Vector4 Coral = new(0.96f, 0.56f, 0.42f, 1f);
    private static readonly Vector4 Teal = new(0.30f, 0.80f, 0.76f, 1f);


    public static readonly IReadOnlyList<StepDefinition> All =
    [
        new("gather", "Gather", "Gathering & crafting", FontAwesomeIcon.Leaf, Green,
            "Run a GatherBuddy Reborn auto-gather list until it's done.",
            StepParameter.GatherList, "GatherBuddyReborn"),
        new("craft", "Craft", "Gathering & crafting", FontAwesomeIcon.Hammer, Amber,
            "Run an Artisan crafting list until it's done.",
            StepParameter.CraftList, "Artisan"),

        new("collectables-gathered", "Turn In Gathered Collectables", "Turn-ins", FontAwesomeIcon.Award, Violet,
            "Hand Miner, Botanist and Fisher collectables to the collectable appraiser picked in Settings (the nearest by default) for scrips. Near the scrip cap, buys the rows of the chosen Buy list priced in that scrip first.",
            StepParameter.BuyList),
        new("collectables-crafted", "Turn In Crafted Collectables", "Turn-ins", FontAwesomeIcon.Award, Violet,
            "Hand crafted collectables to the collectable appraiser picked in Settings (the nearest by default) for scrips. Near the scrip cap, buys the rows of the chosen Buy list priced in that scrip first.",
            StepParameter.BuyList),
        new("gc-turnin", "Grand Company Turn-in", "Turn-ins", FontAwesomeIcon.Flag, Blue,
            "AutoRetainer's Grand Company delivery: Expert Delivery hand-ins and its seal exchange plan.",
            StepParameter.None, "AutoRetainer"),

        new("sell", "Sell", "Buying & selling", FontAwesomeIcon.Coins, Gold,
            "Sell a Sell list through your retainers: NPC items to a vendor first, then Market items listed.",
            StepParameter.SellList),
        new("buy", "Buy", "Buying & selling", FontAwesomeIcon.ShoppingCart, Lime,
            "Top up a Buy list from NPC vendors and the market board: travels to each and buys what's missing.",
            StepParameter.BuyList),
        new("withdraw-gil", "Withdraw Gil", "Buying & selling", FontAwesomeIcon.MoneyBillWave, Gold,
            "At a summoning bell, take each retainer's gil above the amount Settings say to leave on it.",
            StepParameter.None),
        new("entrust", "Entrust to Retainers", "Buying & selling", FontAwesomeIcon.BoxOpen, Gold,
            "AutoRetainer's Quick Entrust: at a summoning bell, each retainer is given what its entrust plan in " +
            "AutoRetainer takes from the bags. Skipped when nothing in the bags matches a plan.",
            StepParameter.None, "AutoRetainer"),

        new("workshop-start", "Start Workshop Project", "FC Workshop", FontAwesomeIcon.Ship, Coral,
            "At the fabrication station, start the chosen company crafting project from the crafting log. A project already " +
            "in progress is never touched (nothing is discontinued or replaced), and a finished one is collected first.",
            StepParameter.WorkshopProject),
        new("workshop-turnin", "Workshop Turn-in", "FC Workshop", FontAwesomeIcon.HandHolding, Coral,
            "At the fabrication station, hand in every material that can be handed in, advance each phase, complete the " +
            "construction and collect the product. Stacks are merged (lowering HQ ones only when needed) when no single one holds a step's count.",
            StepParameter.None),

        new("run-sequence", "Run Sequence", "Control", FontAwesomeIcon.Forward, Teal,
            "Load another saved sequence and run it from the top, in place of this one: chain sequences together.",
            StepParameter.Sequence),
        new("snd", "Run SomethingNeedDoing Script", "Control", FontAwesomeIcon.Code, Teal,
            "Run a SomethingNeedDoing macro as part of the sequence, and carry on once it ends: support for plugins " +
            "Automator doesn't work with itself. The macro needs its own way to finish, or it runs forever.",
            StepParameter.SndMacro, "SomethingNeedDoing"),
        new("wait", "Wait", "Control", FontAwesomeIcon.Hourglass, Teal,
            "Wait a set time, then carry on. The character stays where it is.",
            StepParameter.Seconds),
        new("stop", "Stop", "Control", FontAwesomeIcon.Stop, Red,
            "End the run here, as if Stop were pressed."),
        new("logout", "Log Out", "Control", FontAwesomeIcon.SignOutAlt, Red,
            "End the run and log the character out."),
    ];

    public static StepDefinition? Get(string id) => All.FirstOrDefault(s => s.Id == Migrate(id));

    /// <summary>
    /// Step ids that were renamed: 0.10 had separate Sell on Market and Sell to NPC steps, now one Sell; Buy from
    /// NPC became Buy in 0.12; Collectable Turn-in became Turn In Gathered / Crafted Collectables in 0.15.
    /// </summary>
    public static string Migrate(string id) => id switch
    {
        "sell-market" or "sell-npc" => "sell",
        "buy-npc" => "buy",
        "collectable-turnin" => "collectables-gathered",
        _ => id,
    };
}

using System;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace Automator.Core.GameData;

/// <summary>
/// Closes the crafting log and the gathering window, the way the game's own close button does (the
/// window's callback with -1), and answers the "quit gathering?" prompt that can follow. Game thread only.
/// </summary>
public sealed unsafe class GameWindows
{
    private static readonly TimeSpan Throttle = TimeSpan.FromMilliseconds(500);

    /// <summary>Windows closed with callback -1, in the order to close them (the collectable window sits on the gathering one).</summary>
    private static readonly (string Addon, string Name)[] Closable =
    [
        ("GatheringMasterpiece", "collectable gathering"),
        ("Gathering", "gathering"),
        ("RecipeNote", "crafting log"),
        ("WKSRecipeNotebook", "crafting log"),
    ];

    private readonly IGameGui gui;
    private readonly ICondition condition;
    private DateTime lastAction = DateTime.MinValue;
    private DateTime closedGatheringAt = DateTime.MinValue;

    public GameWindows(IGameGui gui, ICondition condition)
    {
        this.gui = gui;
        this.condition = condition;
    }

    /// <summary>
    /// One step towards having no crafting or gathering window open. Returns what it's waiting on, or null
    /// once they're all closed. Call every frame until it returns null.
    /// </summary>
    public string? CloseCraftingAndGathering(DateTime now)
    {
        // Mid-synthesis the log can't be closed: the craft has to end first.
        if (Visible("Synthesis") != null || Visible("SynthesisSimple") != null || condition[ConditionFlag.ExecutingCraftingAction])
            return "waiting for the current craft to finish";

        if (now - lastAction < Throttle) return "closing windows";

        // "Quit gathering?" after closing the gathering window.
        var yesno = Visible("SelectYesno");
        if (now - closedGatheringAt < TimeSpan.FromSeconds(5) && yesno != null)
        {
            Fire(yesno, 0);
            lastAction = now;
            return "confirming";
        }

        foreach (var (addon, name) in Closable)
        {
            var window = Visible(addon);
            if (window == null) continue;
            Fire(window, -1);
            lastAction = now;
            if (addon.StartsWith("Gathering", StringComparison.Ordinal)) closedGatheringAt = now;
            return $"closing the {name} window";
        }

        if (condition[ConditionFlag.Gathering] || condition[ConditionFlag.ExecutingGatheringAction])
            return "waiting for the gathering window to close";
        if (condition[ConditionFlag.Crafting] || condition[ConditionFlag.PreparingToCraft])
            return "waiting for the crafting log to close";
        return null;
    }

    /// <summary>The Yes button of a visible Yes / No prompt. Returns false when there isn't one.</summary>
    public bool ConfirmYesNo()
    {
        var yesno = Visible("SelectYesno");
        if (yesno == null) return false;
        Fire(yesno, 0);
        return true;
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

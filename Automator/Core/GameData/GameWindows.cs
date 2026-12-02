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
    private static readonly (string Addon, string Name, bool ForGathering)[] Closable =
    [
        ("GatheringMasterpiece", "collectable gathering", true),
        ("Gathering", "gathering", true),
        ("RecipeNote", "crafting log", false),
        ("WKSRecipeNotebook", "crafting log", false),
    ];

    /// <summary>Stop trying to close windows after this long, so nothing waits on them forever.</summary>
    private static readonly TimeSpan GiveUp = TimeSpan.FromSeconds(15);

    private readonly IGameGui gui;
    private readonly ICondition condition;
    private DateTime lastAction = DateTime.MinValue;
    private DateTime closedGatheringAt = DateTime.MinValue;
    private string lastWhat = "closing windows";
    private DateTime? tryingSince;
    private bool reportedStuck;
    private readonly IPluginLog log;

    public GameWindows(IGameGui gui, ICondition condition, IPluginLog log)
    {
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
        var waitingOn = Step(now);
        if (waitingOn == null)
        {
            tryingSince = null;
            reportedStuck = false;
            return null;
        }
        tryingSince ??= now;
        if (now - tryingSince < GiveUp) return waitingOn;
        if (!reportedStuck)
        {
            reportedStuck = true;
            log.Warning("Gave up closing crafting / gathering windows after {Seconds}s: {What}", GiveUp.TotalSeconds, waitingOn);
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
        if (!gathering && !crafting && !confirming) return null;

        // Mid-synthesis the log can't be closed: the craft has to end first.
        if (condition[ConditionFlag.ExecutingCraftingAction] || (crafting && (Visible("Synthesis") != null || Visible("SynthesisSimple") != null)))
            return "waiting for the current craft to finish";

        if (now - lastAction < Throttle) return lastWhat;

        // "Quit gathering?" after closing the gathering window.
        if (confirming)
        {
            var yesno = Visible("SelectYesno");
            if (yesno != null)
            {
                Fire(yesno, 0);
                lastAction = now;
                return lastWhat = "confirming the gathering window closing";
            }
            if (!gathering && !crafting) return null;
        }

        foreach (var (addon, name, forGathering) in Closable)
        {
            if (forGathering ? !gathering : !crafting) continue;
            var window = Visible(addon);
            if (window == null) continue;
            Fire(window, -1);
            lastAction = now;
            if (forGathering) closedGatheringAt = now;
            return lastWhat = $"closing the {name} window ({addon})";
        }

        return gathering ? "waiting for the gathering window to close" : "waiting for the crafting log to close";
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

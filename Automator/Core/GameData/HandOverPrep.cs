using System;
using Automator.Core.Buying;
using Automator.Core.Selling;
using Automator.Core.Workshop;

namespace Automator.Core.GameData;

/// <summary>
/// Frees the character for whoever takes over after a pause (another plugin, AutoRetainer, the player): waits for
/// the retainer and vendor exits a paused step began, begins them itself when the character is still at a summoning
/// bell, an NPC, a shop or the market board, and closes the crafting log, gathering and fabrication station windows. Game thread only.
/// </summary>
public sealed class HandOverPrep
{
    private readonly GameWindows windows;
    private readonly RetainerScreens retainers;
    private readonly RetainerExit retainerExit;
    private readonly ShopScreens shops;
    private readonly ShopExit shopExit;
    private readonly GatheringExit gatheringExit;
    private readonly Func<string?> stepPausing;
    private readonly WorkshopScreens workshop;

    public HandOverPrep(GameWindows windows, RetainerScreens retainers, RetainerExit retainerExit, ShopScreens shops, ShopExit shopExit,
        GatheringExit gatheringExit, Func<string?> stepPausing, WorkshopScreens workshop)
    {
        this.workshop = workshop;
        this.gatheringExit = gatheringExit;
        this.stepPausing = stepPausing;
        this.windows = windows;
        this.retainers = retainers;
        this.retainerExit = retainerExit;
        this.shops = shops;
        this.shopExit = shopExit;
    }

    /// <summary>One step towards a free character: what it's waiting on, or null once nothing is left open. Call every frame.</summary>
    public string? Step(DateTime now)
    {
        // The paused step coming to rest first (the gathering node in hand finished): nothing is closed under it.
        if (stepPausing() is { } resting) return resting;
        // The crafting log and gathering windows next: closing a gathering window asks "Abandon the gathering node?",
        // which the vendor exit would answer No. A gathering action going is waited out before the window closes.
        if (gatheringExit.IsActive) return "leaving the gathering node";
        if (windows.CraftInProgress) return "waiting for the current craft to finish";
        if (windows.CloseCraftingAndGathering(now) is { } closing) return closing;

        // The fabrication station's windows (menu, material list, hand-over, crafting log) a paused workshop step left up.
        if (workshop.Close(now) is { } closingWorkshop) return closingWorkshop;

        if (retainerExit.IsActive) return "leaving the summoning bell";
        if (shopExit.IsActive) return "closing the vendor's windows";
        // A paused step began no exit (or its exit gave up while windows are still open): begin one here.
        if (retainers.AtBell)
        {
            retainerExit.Begin();
            return "leaving the summoning bell";
        }
        if (shops.Occupied)
        {
            shopExit.Begin();
            return "closing the vendor's windows";
        }
        return null;
    }
}

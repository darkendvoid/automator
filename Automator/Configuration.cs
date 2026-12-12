using System;
using System.Collections.Generic;
using Automator.Core.Buying;
using Automator.Core.GameData;
using Automator.Core.Market;
using Automator.Core.Lists;
using Automator.Core.Selling;
using Automator.Core.Sequencing;
using Automator.Core.Sequencing.Run;
using Dalamud.Configuration;

namespace Automator;

[Serializable]
public sealed class Configuration : IPluginConfiguration
{
    /// <summary>2: the floating window shows only while the main window is minimized (see <see cref="Migrate"/>).</summary>
    public int Version { get; set; } = 2;

    /// <summary>The master switch. Off: nothing runs and no game or Dalamud events are hooked.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Whether the main window was open when last seen, so it comes back that way when the plugin loads.</summary>
    public bool MainWindowOpen { get; set; }

    /// <summary>The main window was minimized to the floating window, so that comes back instead.</summary>
    public bool MainWindowMinimized { get; set; }

    /// <summary>Version 1 only, read once by <see cref="Migrate"/>: the floating window was shown.</summary>
    public bool ShowFloatingWindow { get; set; } = true;

    /// <summary>Version 1 only, read once by <see cref="Migrate"/>: the main window was collapsed to its title bar.</summary>
    public bool MainWindowCollapsed { get; set; }

    /// <summary>Keep the floating window where it is: no dragging or resizing.</summary>
    public bool LockFloatingWindow { get; set; }

    /// <summary>
    /// While a run is going, pause it when AutoRetainer reports retainers or deployables ready, let
    /// AutoRetainer handle them in single-character multi mode, then resume.
    /// </summary>
    public bool AutoRetainerIntegration { get; set; }

    /// <summary>The sequence being edited on the Automate tab (kept between sessions, saved or not).</summary>
    public Sequence Sequence { get; set; } = new();

    /// <summary>The saved sequence it was loaded from or last saved as; null for a new, unsaved one.</summary>
    public string? SequenceName { get; set; }

    /// <summary>The sequence as it was when last loaded or saved, to tell whether it has unsaved changes.</summary>
    public string? SequenceSnapshot { get; set; }

    /// <summary>Before each Craft step, travel with Lifestream to <see cref="TeleportBeforeCraftingTo"/>.</summary>
    public bool TeleportBeforeCrafting { get; set; }

    public Destination TeleportBeforeCraftingTo { get; set; } = Destination.FcWorkshop;

    /// <summary>The spot recorded for <see cref="Destination.Custom"/>, or null.</summary>
    public CustomLocation? CustomLocation { get; set; }

    /// <summary>The mount for getting to the Custom Location: a Mount row, or 0 for Mount Roulette.</summary>
    public uint TravelMount { get; set; }

    /// <summary>Where the Sell step goes to find a summoning bell.</summary>
    public Destination RetainerLocation { get; set; } = Destination.FcWorkshop;

    /// <summary>With <see cref="RetainerLocation"/> a city: which one.</summary>
    public Automator.Core.GameData.City RetainerCity { get; set; } = Automator.Core.GameData.City.Limsa;

    /// <summary>The Buy tab's lists, and the one in use (shown on the Buy tab, used by runs).</summary>
    public List<BuyListData> BuyLists { get; set; } = new();

    public Guid ActiveBuyList { get; set; }

    /// <summary>The Sell tab's lists, and the one in use.</summary>
    public List<SellListData> SellLists { get; set; } = new();

    public Guid ActiveSellList { get; set; }

    /// <summary>Before 0.17 there was one Buy list and one Sell list; read once into <see cref="BuyLists"/> / <see cref="SellLists"/>.</summary>
    public List<BuyEntry>? BuyList { get; set; }

    public List<SellEntry>? SellList { get; set; }

    /// <summary>Moves the pre-0.17 single lists into the named lists. True when something changed.</summary>
    public bool MigrateLists()
    {
        var changed = false;
        if (BuyList != null)
        {
            if (BuyLists.Count == 0 && BuyList.Count > 0)
            {
                var list = new BuyListData { Name = "Buy list", Items = BuyList };
                BuyLists.Add(list);
                ActiveBuyList = list.Id;
            }
            BuyList = null;
            changed = true;
        }
        if (SellList != null)
        {
            if (SellLists.Count == 0 && SellList.Count > 0)
            {
                var list = new SellListData { Name = "Sell list", Items = SellList };
                SellLists.Add(list);
                ActiveSellList = list.Id;
            }
            SellList = null;
            changed = true;
        }
        return changed;
    }

    /// <summary>When a run stops because of an error, log the character out.</summary>
    public bool LogoutOnError { get; set; }

    /// <summary>Empty the Dashboard's Activity log when the user starts a run (Start button, /automator start).</summary>
    public bool ClearActivityOnStart { get; set; }

    /// <summary>
    /// Gather: how long to wait for a timed node or fish on the list to come up when nothing else on it can be
    /// gathered. Further off than this, the step moves on.
    /// </summary>
    public int MaxTimedWaitMinutes { get; set; } = 90;

    /// <summary>Market board buying: home world only, or the cheapest worlds of the data center.</summary>
    public bool MarketCrossWorld { get; set; }

    /// <summary>The city whose market board Buy uses (and whose aetheryte it changes worlds at).</summary>
    public Automator.Core.GameData.City MarketCity { get; set; } = Automator.Core.GameData.City.Limsa;

    /// <summary>Market rows with no max price: pay at most this many times the item's recent average sale price.</summary>
    public float MarketAverageMultiple { get; set; } = 1.5f;

    /// <summary>Cross-world: only visit another world when it saves at least this much gil over the home world.</summary>
    public int MarketMinSaving { get; set; } = 2000;

    /// <summary>Print start, pause and stop messages to chat.</summary>
    public bool ChatNotifications { get; set; } = true;

    /// <summary>Also write the Activity stream, and extra [Debug] detail, to the Dalamud log (/xllog), to look at a run afterwards.</summary>
    public bool DebugLogging { get; set; }

    /// <summary>"Add to Sell list" / "Add to Buy list" in the game's right-click menus for items.</summary>
    public bool ItemContextMenu { get; set; }

    /// <summary>
    /// Collectable turn-in at a scrip's cap, with nothing left to spend it on: keep those collectables and carry on
    /// (a warning) rather than stop the run with an error.
    /// </summary>
    public bool CollectablesSkipAtCap { get; set; } = true;

    /// <summary>Where the collectable turn-ins go: an appraiser's <c>VendorSpot.Key</c>, or "" for the nearest.</summary>
    public string CollectableAppraiser { get; set; } = "";

    /// <summary>Withdraw Gil leaves this much on each retainer and takes the rest.</summary>
    public int RetainerGilToLeave { get; set; }

    /// <summary>
    /// Brings an older configuration up to date; true when anything changed and it should be saved. Version 1 had a
    /// floating window shown on its own and a main window that collapsed to its title bar: whoever saw only the
    /// floating window, or a collapsed main window, now gets the main window minimized to the floating window.
    /// </summary>
    public bool Migrate()
    {
        if (Version >= 2) return false;
        MainWindowMinimized = MainWindowOpen ? MainWindowCollapsed : ShowFloatingWindow;
        if (MainWindowMinimized) MainWindowOpen = false;
        MainWindowCollapsed = false;
        Version = 2;
        return true;
    }
}

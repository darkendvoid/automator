using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Automator.Core.GameData;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using Lumina.Excel;
using Lumina.Excel.Sheets;

namespace Automator.Core.Selling;

/// <summary>The game's own texts for the retainer windows, in the client's language.</summary>
public sealed class RetainerTexts
{
    public RetainerTexts(IDataManager data)
    {
        BellName = data.GetExcelSheet<EObjName>().GetRowOrDefault(2000401)?.Singular.ExtractText() ?? "Summoning Bell";
        var call = data.GetExcelSheet<RawRow>(name: "custom/000/CmnDefRetainerCall_00010");
        SellFromInventory = Row(call, 157, "Sell items in your inventory on the market.");
        Quit = Row(call, 160, "Quit.");
        EntrustGil = Row(call, 156, "Entrust or withdraw gil.");
        BuybackWarning = Row(call, 215, "Your retainer will be unable to process item buyback requests once recalled. Are you sure you wish to proceed?");
        var addon = data.GetExcelSheet<Addon>();
        PutUpForSale = addon.GetRowOrDefault(99)?.Text.ExtractText() ?? "Put Up for Sale";
        HaveRetainerSell = addon.GetRowOrDefault(5480)?.Text.ExtractText() ?? "Have Retainer Sell Items";
    }

    /// <summary>"Summoning Bell", the bell's object name.</summary>
    public string BellName { get; }

    /// <summary>Retainer menu: "Sell items in your inventory on the market."</summary>
    public string SellFromInventory { get; }

    /// <summary>Retainer menu: "Entrust or withdraw gil."</summary>
    public string EntrustGil { get; }

    /// <summary>Retainer menu: "Quit."</summary>
    public string Quit { get; }

    /// <summary>Asked on dismissing a retainer after vendor sales: "...unable to process item buyback requests once recalled...".</summary>
    public string BuybackWarning { get; }

    /// <summary>Item context menu: "Put Up for Sale".</summary>
    public string PutUpForSale { get; }

    /// <summary>Item context menu: "Have Retainer Sell Items" (to a vendor).</summary>
    public string HaveRetainerSell { get; }

    private static string Row(ExcelSheet<RawRow> sheet, uint row, string fallback)
    {
        try
        {
            var text = sheet.GetRow(row).ReadStringColumn(1).ExtractText();
            return text.Length > 0 ? text : fallback;
        }
        catch
        {
            return fallback;
        }
    }
}

/// <summary>Where an item sits in the character's bags.</summary>
public readonly record struct BagSlot(InventoryType Container, int Slot, int Quantity, bool HighQuality);

/// <summary>Reading the bags and the retainers, and stepping back out of the retainer windows.</summary>
public sealed unsafe class RetainerScreens
{
    public const int MarketSlots = 20;

    private static readonly InventoryType[] Bags =
        [InventoryType.Inventory1, InventoryType.Inventory2, InventoryType.Inventory3, InventoryType.Inventory4];

    private static readonly TimeSpan Throttle = TimeSpan.FromMilliseconds(400);

    private readonly GameUi ui;
    private readonly ICondition condition;
    private DateTime lastAction = DateTime.MinValue;

    public RetainerScreens(GameUi ui, ICondition condition, RetainerTexts texts, GamePrompts prompts)
    {
        Prompts = prompts;
        this.ui = ui;
        this.condition = condition;
        Texts = texts;
    }

    public RetainerTexts Texts { get; }

    /// <summary>The Yes / No prompts selling may raise.</summary>
    public GamePrompts Prompts { get; }

    /// <summary>Every stack of the item in the four bags (armoury and equipped items are never sold).</summary>
    public static List<BagSlot> SlotsOf(uint itemId)
    {
        var result = new List<BagSlot>();
        var inv = InventoryManager.Instance();
        if (inv == null) return result;
        foreach (var bag in Bags)
        {
            var container = inv->GetInventoryContainer(bag);
            if (container == null) continue;
            for (var i = 0; i < container->Size; i++)
            {
                var item = container->GetInventorySlot(i);
                // Collectables aren't sold: they're worth scrips, and their menu has no market or vendor entry. Nor is
                // gear with materia melded: selling it would lose the materia.
                if (item == null || item->GetBaseItemId() != itemId || item->IsCollectable() || item->GetMateriaCount() > 0) continue;
                result.Add(new BagSlot(bag, i, (int)item->GetQuantity(), item->IsHighQuality()));
            }
        }
        return result;
    }

    /// <summary>How many of the item are in the four bags.</summary>
    public static int BagCount(uint itemId)
    {
        var total = 0;
        foreach (var s in SlotsOf(itemId)) total += s.Quantity;
        return total;
    }

    /// <summary>Retainers in the order the bell lists them: (list index, name, market listings, usable).</summary>
    public static List<(int Index, string Name, int Listings, bool Usable)> Retainers()
    {
        var result = new List<(int, string, int, bool)>();
        var rm = RetainerManager.Instance();
        if (rm == null) return result;
        var count = rm->GetRetainerCount();
        for (uint i = 0; i < count; i++)
        {
            var r = rm->GetRetainerBySortedIndex(i);
            if (r == null || r->RetainerId == 0) continue;
            fixed (byte* name = r->Name)
                result.Add(((int)i, GameUi.Text(name), r->MarketItemCount, r->Available));
        }
        return result;
    }

    /// <summary>Market listings of the retainer whose windows are open now, or null.</summary>
    public static int? ActiveListings()
    {
        var rm = RetainerManager.Instance();
        var r = rm == null ? null : rm->GetActiveRetainer();
        return r == null ? null : r->MarketItemCount;
    }

    /// <summary>The open retainer's own containers: its inventory pages, its market listings and its gear.</summary>
    private static readonly InventoryType[] RetainerContainers =
    [
        InventoryType.RetainerPage1, InventoryType.RetainerPage2, InventoryType.RetainerPage3, InventoryType.RetainerPage4,
        InventoryType.RetainerPage5, InventoryType.RetainerPage6, InventoryType.RetainerPage7,
        InventoryType.RetainerMarket, InventoryType.RetainerEquippedItems,
    ];

    /// <summary>
    /// Whether the retainer open now already holds the item, in its inventory, on its market or equipped: a unique
    /// item (one per inventory) can't be put up for sale through it then. Null while its inventory isn't loaded yet.
    /// </summary>
    public static bool? ActiveRetainerHolds(uint itemId)
    {
        var inv = InventoryManager.Instance();
        if (inv == null) return null;
        foreach (var type in RetainerContainers)
        {
            var container = inv->GetInventoryContainer(type);
            if (container == null || !container->IsLoaded)
            {
                if (type == InventoryType.RetainerPage1 || type == InventoryType.RetainerMarket) return null;
                continue;
            }
            for (var i = 0; i < container->Size; i++)
            {
                var item = container->GetInventorySlot(i);
                if (item != null && item->GetBaseItemId() == itemId) return true;
            }
        }
        return false;
    }

    /// <summary>A retainer's own inventory window, small or large.</summary>
    private static readonly string[] RetainerInventories = ["InventoryRetainer", "InventoryRetainerLarge"];

    public bool AtBell => condition[ConditionFlag.OccupiedSummoningBell];

    /// <summary>Whether a summoning bell that can be used stands within <paramref name="range"/> yalms.</summary>
    public bool BellWithin(IObjectTable objects, float range)
    {
        var me = objects.LocalPlayer;
        return me != null && objects.Any(o => o.ObjectKind is ObjectKind.EventObj or ObjectKind.HousingEventObject && o.IsTargetable
                                              && string.Equals(o.Name.TextValue, Texts.BellName, StringComparison.OrdinalIgnoreCase)
                                              && Vector3.Distance(o.Position, me.Position) <= range);
    }

    /// <summary>
    /// One step out of the retainer windows, back to the retainer list (or out of the bell altogether with
    /// <paramref name="closeList"/>). Returns what it's doing, or null once there. Call every frame.
    /// </summary>
    public string? Leave(DateTime now, bool closeList)
    {
        if (now - lastAction < Throttle) return "leaving the retainer";

        var addon = ui.Visible("ContextMenu");
        if (addon != null)
        {
            addon->Close(true);
            return Acted(now, "closing the menu");
        }
        foreach (var inventory in RetainerInventories)
        {
            // Left open by an entrust that was stopped part-way (AutoRetainer's, for Entrust to Retainers).
            addon = ui.Ready(inventory);
            if (addon == null) continue;
            addon->Close(true);
            return Acted(now, "closing the retainer's inventory");
        }
        addon = ui.Ready("RetainerSell");
        if (addon != null)
        {
            if (!GameUi.ClickButton(addon, 22)) addon->Close(true);
            return Acted(now, "cancelling the listing window");
        }
        addon = ui.Ready("Bank");
        if (addon != null)
        {
            // The retainer's gil window: Cancel, moving nothing.
            if (!GameUi.ClickButton(addon, 36)) addon->Close(true);
            return Acted(now, "closing the gil window");
        }
        addon = ui.Ready("SelectYesno");
        if (addon != null)
        {
            // Dismissing a retainer after vendor sales warns that buyback won't be possible: that's expected, go on.
            // Anything else we didn't ask for gets No.
            var buyback = GameUi.SameText(GameUi.YesNoPrompt(addon), Texts.BuybackWarning);
            GameUi.Fire(addon, buyback ? 0 : 1);
            return Acted(now, buyback ? "confirming the buyback warning" : "answering No");
        }
        addon = ui.Ready("RetainerSellList");
        if (addon != null)
        {
            GameUi.Fire(addon, -1);
            return Acted(now, "closing the market list");
        }
        addon = ui.Ready("SelectString");
        if (addon != null)
        {
            var entries = GameUi.SelectStringEntries(addon);
            var quit = GameUi.Find(entries, Texts.Quit);
            GameUi.Fire(addon, quit >= 0 ? quit : entries.Count - 1);
            return Acted(now, "dismissing the retainer");
        }
        addon = ui.Ready("Talk");
        if (addon != null)
        {
            GameUi.ClickThrough(addon);
            return Acted(now, "dismissing the retainer");
        }

        addon = ui.Ready("RetainerList");
        if (addon != null)
        {
            if (!closeList) return null;
            GameUi.Fire(addon, -1);
            return Acted(now, "closing the retainer list");
        }
        if (closeList && AtBell) return "leaving the bell";
        if (!closeList && AtBell) return "waiting for the retainer list";
        return closeList ? null : "not at the bell";
    }

    private string Acted(DateTime now, string what)
    {
        lastAction = now;
        return what;
    }
}

/// <summary>
/// Leaves the bell in the background (after a pause or stop, when the step itself no longer ticks).
/// Hooks the framework update only while working, and gives up after a while.
/// </summary>
public sealed class RetainerExit : IDisposable
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);

    private readonly IFramework framework;
    private readonly RetainerScreens screens;
    private DateTime startedAt;

    public RetainerExit(IFramework framework, RetainerScreens screens)
    {
        this.framework = framework;
        this.screens = screens;
    }

    public bool IsActive { get; private set; }

    public void Begin()
    {
        if (IsActive) return;
        IsActive = true;
        startedAt = DateTime.Now;
        framework.Update += OnUpdate;
    }

    private void OnUpdate(IFramework _)
    {
        var now = DateTime.Now;
        if (screens.Leave(now, closeList: true) == null || now - startedAt > Limit)
            Dispose();
    }

    /// <summary>Stops leaving the bell, wherever it got to.</summary>
    public void Cancel() => Dispose();

    public void Dispose()
    {
        if (!IsActive) return;
        IsActive = false;
        framework.Update -= OnUpdate;
    }
}

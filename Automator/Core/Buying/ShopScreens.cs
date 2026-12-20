using System;
using System.Collections.Generic;
using System.Linq;
using Automator.Core.GameData;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using Lumina.Excel.Sheets;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using FFXIVClientStructs.Interop;

namespace Automator.Core.Buying;

/// <summary>One row of the Buy tab.</summary>
[Serializable]
public sealed class BuyEntry
{
    public const string AutoVendor = "auto";
    public const string HouseVendor = "fc";

    /// <summary>The quartermaster of the character's own Grand Company, for seals.</summary>
    public const string GcVendor = "gc";

    /// <summary>The nearest scrip exchange, for scrips.</summary>
    public const string ScripVendor = "scrip";

    /// <summary>The market board (Settings: which city, home world or the cheapest world of the data center).</summary>
    public const string MarketVendor = "market";

    /// <summary>The housing Material Supplier's item exchange (the supplier in the FC house's ward), for items it trades for others.</summary>
    public const string ExchangeVendor = "exchange";

    public Guid Id { get; set; } = Guid.NewGuid();
    public uint ItemId { get; set; }
    public string? ItemName { get; set; }

    /// <summary>
    /// Who to buy from: <see cref="AutoVendor"/>, <see cref="HouseVendor"/> (staff in the FC house),
    /// <see cref="GcVendor"/>, <see cref="ScripVendor"/>, <see cref="ExchangeVendor"/>, or a <see cref="VendorSpot.Key"/> (a gil vendor, or a
    /// scrip exchange).
    /// </summary>
    public string Vendor { get; set; } = AutoVendor;

    /// <summary>Top up to this many in the bags: Buy only buys what's missing.</summary>
    public int Amount { get; set; } = 99;

    /// <summary>
    /// Market board: the most to pay for one, tax included. 0: the Settings tab's multiple of the item's recent
    /// average sale price (from Universalis).
    /// </summary>
    public int MaxPrice { get; set; }

    /// <summary>
    /// Market board: 0 buys as few as possible (the listings that cover the amount for the least gil). Above 0, a
    /// listing of up to this many is bought instead when it's cheaper per item than that, even though it brings
    /// more than the amount.
    /// </summary>
    public int MaxStack { get; set; }

    /// <summary>
    /// Market board: only high-quality listings are bought, and only high-quality ones in the bags count towards
    /// the amount. NPCs sell normal quality only, so it means nothing for them.
    /// </summary>
    public bool HqOnly { get; set; }

    /// <summary>A copy of the row; the same id unless <paramref name="newId"/>.</summary>
    public BuyEntry Clone(bool newId = false) => new()
    {
        Id = newId ? Guid.NewGuid() : Id,
        ItemId = ItemId, ItemName = ItemName, Vendor = Vendor, Amount = Amount, MaxPrice = MaxPrice, MaxStack = MaxStack,
        HqOnly = HqOnly,
    };
}

/// <summary>A row of the Grand Company exchange window's list.</summary>
public readonly record struct SealRow(int Index, uint ItemId, uint Seals, uint Icon, uint Rank, bool Stackable, bool OpensDialog);

/// <summary>
/// Reading and driving an NPC's menus and its trade windows (the Shop for gil, the Grand Company exchange for
/// seals, the scrip exchange), the bags and the gil.
/// </summary>
public sealed unsafe class ShopScreens
{
    /// <summary>Most a gil shop sells in one purchase.</summary>
    public const int MaxPerPurchase = 99;

    public const string SealWindow = "GrandCompanyExchange";
    public const string ScripWindow = "InclusionShop";

    /// <summary>The quantity dialog some exchanges open before trading (stackable seal items).</summary>
    public const string QuantityDialog = "ShopExchangeCurrencyDialog";

    public const string ItemDialog = "ShopExchangeItemDialog";

    /// <summary>The window of an item-for-item exchange (a SpecialShop whose costs are items): the Material Supplier's.</summary>
    public const string ExchangeWindow = "ShopExchangeItem";

    /// <summary>
    /// Node ids of the Grand Company exchange's tabs: the rank tabs (one per tier) and the category tabs, which
    /// run Weapons, Armor, Materiel, Materials (GCScripShopCategory's SubCategory 2, 3, 1, 4).
    /// </summary>
    private const uint SealRankTab = 37, SealCategoryTab = 44;

    private static readonly int[] SealCategoryOrder = [2, 3, 1, 4];

    private static readonly TimeSpan Throttle = TimeSpan.FromMilliseconds(400);

    private readonly GameUi ui;
    private readonly ICondition condition;
    private readonly IPluginLog log;
    private readonly string[] exchangeWarnings;
    private DateTime lastAction = DateTime.MinValue;

    public ShopScreens(GameUi ui, ICondition condition, IDataManager data, IPluginLog log)
    {
        this.ui = ui;
        this.condition = condition;
        this.log = log;
        // Questions trading gear can ask besides "exchange?": the character can't equip it (yet), and so on.
        var addon = data.GetExcelSheet<Addon>();
        var warnings = new List<string>();
        foreach (var row in (uint[])[2436, 11502])
        {
            var text = addon.GetRowOrDefault(row)?.Text.ExtractText();
            if (!string.IsNullOrWhiteSpace(text)) warnings.Add(Clean(text));
        }
        exchangeWarnings = warnings.ToArray();
    }

    /// <summary>True for the questions an exchange asks about gear the character can't use yet.</summary>
    public bool IsExchangeWarning(string prompt)
    {
        foreach (var w in exchangeWarnings)
            if (GameUi.SameText(prompt, w)) return true;
        return false;
    }

    // ------------------------------------------------------------ Grand Company exchange (seals)

    public AtkUnitBase* SealExchange() => ui.Ready(SealWindow);

    /// <summary>The tab (rank index, category index) an item of this tier and sub-category is listed under.</summary>
    public static (int Rank, int Category) SealTab(int tier, int subCategory)
        => (Math.Max(0, tier - 1), Math.Max(0, Array.IndexOf(SealCategoryOrder, subCategory)));

    public const int SealRankTabs = 3, SealCategoryTabs = 4;

    /// <summary>Clicks the rank and category tab, if they aren't selected yet. True when both already were.</summary>
    public static bool ShowSealTab(AtkUnitBase* addon, int rank, int category)
    {
        var a = ClickRadio(addon, SealRankTab + (uint)rank);
        var b = ClickRadio(addon, SealCategoryTab + (uint)category);
        return a && b;
    }

    /// <summary>The list as the window shows it (for the selected tabs).</summary>
    public static List<SealRow> SealRows(AtkUnitBase* addon)
    {
        var rows = new List<SealRow>();
        var count = (int)Num(addon, 1);
        for (var i = 0; i < count && i < 50; i++)
        {
            rows.Add(new SealRow(i, (uint)Num(addon, 317 + i), (uint)Num(addon, 67 + i), (uint)Num(addon, 167 + i),
                (uint)Num(addon, 417 + i), Num(addon, 267 + i) != 0, Num(addon, 467 + i) != 0));
        }
        return rows;
    }

    /// <summary>
    /// Trades for a row. Items that open the quantity dialog are asked for one here and the dialog gets the
    /// amount (<see cref="SetQuantity"/>); the others go straight to the question (stackable ones for
    /// <paramref name="quantity"/>).
    /// </summary>
    public static void BuySeals(AtkUnitBase* addon, SealRow row, int quantity)
    {
        if (row.OpensDialog)
        {
            GameUi.Fire(addon,
            [
                new AtkValue { Type = AtkValueType.Int, Int = 0 },
                new AtkValue { Type = AtkValueType.Int, Int = row.Index },
                new AtkValue { Type = AtkValueType.Int, Int = 1 },
                new AtkValue { Type = AtkValueType.Undefined },
                new AtkValue { Type = AtkValueType.Bool, Byte = 1 },
                new AtkValue { Type = AtkValueType.Bool, Byte = 1 },
                new AtkValue { Type = AtkValueType.UInt, UInt = row.ItemId },
                new AtkValue { Type = AtkValueType.UInt, UInt = row.Icon },
                new AtkValue { Type = AtkValueType.UInt, UInt = row.Seals },
            ]);
            return;
        }
        GameUi.Fire(addon,
        [
            new AtkValue { Type = AtkValueType.Int, Int = 0 },
            new AtkValue { Type = AtkValueType.Int, Int = row.Index },
            new AtkValue { Type = AtkValueType.Int, Int = row.Stackable ? quantity : 1 },
            new AtkValue { Type = AtkValueType.Undefined },
            new AtkValue { Type = AtkValueType.Bool, Byte = 1 },
            new AtkValue { Type = AtkValueType.Bool, Byte = 0 },
            new AtkValue { Type = AtkValueType.Int, Int = 0 },
            new AtkValue { Type = AtkValueType.Int, Int = 0 },
            new AtkValue { Type = AtkValueType.Int, Int = 0 },
        ]);
    }

    // ------------------------------------------------------------ scrip exchange

    public AtkUnitBase* ScripExchange() => ui.Ready(ScripWindow);

    /// <summary>Shows a category of the scrip exchange (its first drop-down).</summary>
    public static void ScripPage(AtkUnitBase* addon, int page)
        => GameUi.Fire(addon, [new AtkValue { Type = AtkValueType.Int, Int = 12 }, new AtkValue { Type = AtkValueType.UInt, UInt = (uint)page }]);

    /// <summary>Shows a shop of the category (its second drop-down; counted from 1).</summary>
    public static void ScripSubPage(AtkUnitBase* addon, int subPage)
        => GameUi.Fire(addon, [new AtkValue { Type = AtkValueType.Int, Int = 13 }, new AtkValue { Type = AtkValueType.UInt, UInt = (uint)subPage }]);

    /// <summary>The scrip exchange's categories (its first drop-down), as this character sees them.</summary>
    public static List<string> ScripCategories(AtkUnitBase* addon)
    {
        var names = new List<string>();
        var count = (int)Num(addon, 0);
        for (var i = 0; i < count && i < 30; i++) names.Add(Clean(Str(addon, 3 + i)));
        return names;
    }

    /// <summary>The category's shops (the second drop-down): index 0 is "--Select a subcategory--".</summary>
    public static List<string> ScripLists(AtkUnitBase* addon)
    {
        var names = new List<string>();
        var count = (int)Num(addon, 99);
        for (var i = 0; i < count && i < 60; i++) names.Add(Clean(Str(addon, 101 + i)));
        return names;
    }

    /// <summary>The item ids of the scrip exchange's list, as shown.</summary>
    public static List<uint> ScripRows(AtkUnitBase* addon)
    {
        var rows = new List<uint>();
        var count = (int)Num(addon, 298);
        for (var i = 0; i < count && i < 100; i++) rows.Add((uint)Num(addon, 300 + i * 18));
        return rows;
    }

    public static void BuyScrips(AtkUnitBase* addon, int row, int quantity)
        => GameUi.Fire(addon,
        [
            new AtkValue { Type = AtkValueType.Int, Int = 14 },
            new AtkValue { Type = AtkValueType.UInt, UInt = (uint)row },
            new AtkValue { Type = AtkValueType.UInt, UInt = (uint)Math.Max(1, quantity) },
        ]);

    // ------------------------------------------------------------ item exchange (Material Supplier)

    public AtkUnitBase* ExchangeItem() => ui.Ready(ExchangeWindow);

    // The item exchange window (ShopExchangeItem) keeps its list in parallel runs of AtkValues. Layout as read by
    // ICE (Ices-Cosmic-Exploration, ShopExchangeItem AddonMaster; the same layout every plugin driving this window uses):
    // [3] = number of entries, [1066 + i] = the item id entry i gives, [1310 + i] = the index to send back in the
    // callback to pick it (0, index, quantity).
    private const int ExchangeCountValue = 3;
    private const int ExchangeItemIdValues = 1066;
    private const int ExchangeIndexValues = 1310;

    /// <summary>The number of entries the exchange window lists, 0 while it hasn't filled in yet.</summary>
    public static int ExchangeEntries(AtkUnitBase* addon)
    {
        var n = Num(addon, ExchangeCountValue);
        return n is > 0 and < 244 ? (int)n : 0; // 244 = the room between the id run and the index run
    }

    /// <summary>The item ids the exchange window lists, in its order.</summary>
    public static List<uint> ExchangeItems(AtkUnitBase* addon)
    {
        var ids = new List<uint>();
        for (var i = 0; i < ExchangeEntries(addon); i++)
            ids.Add((uint)Num(addon, ExchangeItemIdValues + i));
        return ids;
    }

    /// <summary>
    /// Whether the open exchange window is this offer's shop: it lists something, and everything it lists is one of
    /// the shop's items (a window the supplier opened for another exchange lists other things).
    /// </summary>
    public static bool ExchangeIsShop(AtkUnitBase* addon, ExchangeOffer offer, bool exact = false)
    {
        var ids = ExchangeItems(addon);
        if (ids.Count == 0 || !ids.All(id => id != 0 && offer.ShopItems.Contains(id))) return false;
        // The Moogle's shops overlap (two versions of the newest, one a part of the other): exact tells them apart
        // by the whole list, row by row.
        return !exact || offer.ShopList.Count == 0 || ids.SequenceEqual(offer.ShopList);
    }

    /// <summary>
    /// The callback index of an offer's item in the exchange window, or -1 when the window doesn't list it (not
    /// unlocked yet, or another shop). Only the window's own values are used, never the game data's row.
    /// </summary>
    public static int ExchangeRow(AtkUnitBase* addon, ExchangeOffer offer)
    {
        var count = ExchangeEntries(addon);
        var skip = offer.Occurrence; // the same item on more than one row (bought with another currency): which one
        for (var i = 0; i < count; i++)
        {
            if (Num(addon, ExchangeItemIdValues + i) != offer.ReceiveItem) continue;
            if (skip-- > 0) continue;
            if (ExchangeIndexValues + i >= addon->AtkValuesCount) return -1;
            return (int)Num(addon, ExchangeIndexValues + i);
        }
        return -1;
    }

    /// <summary>Trades for a row of the exchange window, <paramref name="quantity"/> times.</summary>
    public static void BuyExchange(AtkUnitBase* addon, int row, int quantity)
        => GameUi.Fire(addon, 0, row, Math.Max(1, quantity));

    // ------------------------------------------------------------ exchange dialogs

    /// <summary>
    /// Fills in the quantity dialog and presses its trade button. False when the dialog isn't up.
    /// </summary>
    public bool SetQuantity(int quantity)
    {
        var dialog = ui.Ready(QuantityDialog);
        if (dialog == null) return false;
        var input = FindNumericInput(dialog);
        if (input != null) input->SetValue(quantity);
        if (!GameUi.ClickButton(dialog, 17)) GameUi.Fire(dialog, 0, quantity);
        return true;
    }

    /// <summary>Confirms the item dialog some exchanges show (one item, no quantity). False when it isn't up.</summary>
    public bool ConfirmItemDialog()
    {
        var dialog = ui.Ready(ItemDialog);
        if (dialog == null) return false;
        GameUi.Fire(dialog, 0);
        return true;
    }

    /// <summary>The values of an addon, compact, for the log when a window doesn't look as expected.</summary>
    public void Describe(AtkUnitBase* addon, string what, int max = 600)
    {
        var parts = new List<string>();
        for (var i = 0; i < addon->AtkValuesCount && i < max; i++)
        {
            var v = addon->AtkValues[i];
            var text = v.Type switch
            {
                AtkValueType.Int => v.Int.ToString(),
                AtkValueType.UInt => v.UInt + "u",
                AtkValueType.Bool => v.Byte != 0 ? "T" : "F",
                AtkValueType.String or AtkValueType.ManagedString or AtkValueType.ConstString => "\"" + GameUi.Text(v.String) + "\"",
                _ => null,
            };
            if (text != null) parts.Add($"{i}={text}");
        }
        log.Information("{What}: {Values}", what, string.Join(" ", parts));
    }

    private static AtkComponentNumericInput* FindNumericInput(AtkUnitBase* addon)
    {
        for (var i = 0; i < addon->UldManager.NodeListCount; i++)
        {
            var node = addon->UldManager.NodeList[i];
            if (node == null || (int)node->Type < 1000) continue;
            var component = ((AtkComponentNode*)node)->Component;
            if (component != null && component->GetComponentType() == ComponentType.NumericInput)
                return (AtkComponentNumericInput*)component;
        }
        return null;
    }

    /// <summary>Clicks a radio button (a tab) by node id unless it's selected. True when it already was.</summary>
    private static bool ClickRadio(AtkUnitBase* addon, uint nodeId)
    {
        var node = addon->GetNodeById(nodeId);
        if (node == null || (int)node->Type < 1000) return false;
        var component = ((AtkComponentNode*)node)->Component;
        if (component == null || component->GetComponentType() != ComponentType.RadioButton) return false;
        var radio = (AtkComponentRadioButton*)component;
        if (radio->IsSelected) return true;
        var evt = ((AtkComponentNode*)node)->AtkResNode.AtkEventManager.Event;
        if (evt == null) return false;
        var data = new AtkEventData();
        addon->ReceiveEvent(evt->State.EventType, (int)evt->Param, evt, &data);
        return false;
    }

    /// <summary>An AtkValue of the addon as text, "" when it isn't text.</summary>
    private static string Str(AtkUnitBase* addon, int index)
    {
        if (index < 0 || index >= addon->AtkValuesCount) return "";
        var v = addon->AtkValues[index];
        return v.Type is AtkValueType.String or AtkValueType.ManagedString or AtkValueType.ConstString or AtkValueType.ConstString
            ? GameUi.Text(v.String)
            : "";
    }

    /// <summary>An AtkValue of the addon as a number (int, unsigned or bool), 0 when out of range.</summary>
    private static long Num(AtkUnitBase* addon, int index)
    {
        if (index < 0 || index >= addon->AtkValuesCount) return 0;
        var v = addon->AtkValues[index];
        return v.Type switch
        {
            AtkValueType.Int => v.Int,
            AtkValueType.UInt => v.UInt,
            AtkValueType.Bool => v.Byte,
            _ => 0,
        };
    }

    /// <summary>The open Shop window's handler, or null.</summary>
    public ShopEventHandler* Shop()
    {
        if (ui.Ready("Shop") == null) return null;
        var proxy = ShopEventHandler.AgentProxy.Instance();
        return proxy == null ? null : proxy->Handler;
    }

    /// <summary>Row of the item in the Shop window's list and its price, or -1 when this shop doesn't list it.</summary>
    public static int FindRow(ShopEventHandler* shop, uint itemId, out int price)
    {
        price = 0;
        for (var row = 0; row < shop->VisibleItemsCount && row < shop->VisibleItems.Length; row++)
        {
            var index = shop->VisibleItems[row];
            if (index < 0 || index >= shop->ItemsCount || index >= shop->Items.Length) continue;
            ref var item = ref shop->Items[index];
            if (item.ItemId != itemId) continue;
            price = item.PriceBuy;
            return row;
        }
        return -1;
    }

    /// <summary>Clicks Purchase on a row of the Shop window for <paramref name="quantity"/>.</summary>
    public void Buy(int row, int quantity)
    {
        var addon = ui.Ready("Shop");
        if (addon == null) return;
        GameUi.Fire(addon,
        [
            new AtkValue { Type = AtkValueType.Int, Int = 0 },
            new AtkValue { Type = AtkValueType.Int, Int = row },
            new AtkValue { Type = AtkValueType.Int, Int = quantity },
            new AtkValue { Type = AtkValueType.Undefined },
        ]);
    }

    /// <summary>An NPC's menu (SelectIconString for NPCs with several shops, or SelectString), or null.</summary>
    public (Pointer<AtkUnitBase> Addon, List<string> Entries)? Menu()
    {
        var icon = ui.Ready("SelectIconString");
        if (icon != null)
        {
            var menu = &((AddonSelectIconString*)icon)->PopupMenu.PopupMenu;
            var list = new List<string>(menu->EntryCount);
            for (var i = 0; i < menu->EntryCount; i++) list.Add(Clean(GameUi.Text(menu->EntryNames[i].Value)));
            return ((Pointer<AtkUnitBase>)icon, list);
        }
        var select = ui.Ready("SelectString");
        if (select != null)
            return ((Pointer<AtkUnitBase>)select, GameUi.SelectStringEntries(select).ConvertAll(Clean));
        return null;
    }

    /// <summary>The question a SelectYesno is asking, or null when none is open.</summary>
    public string? YesNo(out Pointer<AtkUnitBase> addon)
    {
        var yn = ui.Ready("SelectYesno");
        addon = yn;
        return yn == null ? null : Clean(GameUi.YesNoPrompt(yn));
    }

    /// <summary>Clicks through an NPC's dialogue box if one is up. True while there is one.</summary>
    public bool AdvanceTalk(DateTime now)
    {
        var talk = ui.Ready("Talk");
        if (talk == null) return false;
        if (now - lastAction < Throttle) return true;
        GameUi.ClickThrough(talk);
        lastAction = now;
        return true;
    }

    /// <summary>In conversation with an NPC (any of its windows open, or the game still in the event).</summary>
    public bool InEvent => condition[ConditionFlag.OccupiedInEvent] || condition[ConditionFlag.OccupiedInQuestEvent];

    /// <summary>One step out of the NPC's windows. Returns what it's doing, or null once out. Call every frame.</summary>
    public string? Leave(DateTime now)
    {
        if (now - lastAction < Throttle) return "leaving the vendor";
        var addon = ui.Ready("SelectYesno");
        if (addon != null)
        {
            GameUi.Fire(addon, 1);
            return Acted(now, "answering No");
        }
        // An item exchange's hand-over (the Request window and its item picker) first, then the shops.
        foreach (var name in (string[])["ContextIconMenu", "Request", QuantityDialog, ItemDialog, "Shop", ExchangeWindow, ScripWindow, "CollectablesShop", "ItemHistory", "ItemSearchResult", "ItemSearch"])
        {
            addon = ui.Ready(name);
            if (addon == null) continue;
            addon->Close(true);
            return Acted(now, "closing the shop");
        }
        addon = ui.Ready(SealWindow);
        if (addon != null)
        {
            GameUi.Fire(addon, -1);
            return Acted(now, "closing the exchange");
        }
        foreach (var name in (string[])["SelectIconString", "SelectString"])
        {
            addon = ui.Ready(name);
            if (addon == null) continue;
            GameUi.Fire(addon, -1);
            return Acted(now, "closing the menu");
        }
        addon = ui.Ready("Talk");
        if (addon != null)
        {
            GameUi.ClickThrough(addon);
            return Acted(now, "ending the conversation");
        }
        return InEvent ? "waiting for the conversation to end" : null;
    }

    /// <summary>The NPC, shop and market board windows <see cref="Leave"/> closes.</summary>
    private static readonly string[] NpcWindows =
    [
        "SelectYesno", QuantityDialog, ItemDialog, "Shop", ExchangeWindow, ScripWindow, "CollectablesShop", "ItemHistory",
        "ItemSearchResult", "ItemSearch", SealWindow, "SelectIconString", "SelectString", "Talk",
    ];

    /// <summary>Talking to an NPC or with one of its windows (a shop, the market board) up: <see cref="Leave"/> has work to do.</summary>
    public bool Occupied => InEvent || NpcWindows.Any(n => ui.Visible(n) != null);

    /// <summary>The conditions set and the NPC windows shown, for the log when leaving takes a while.</summary>
    public string Diagnose()
    {
        var flags = string.Join(", ", Enum.GetValues<ConditionFlag>().Where(f => f != ConditionFlag.None && condition[f]).Distinct());
        var shown = NpcWindows.Where(n => ui.Visible(n) != null).ToList();
        return $"conditions: {flags}; windows: {(shown.Count == 0 ? "none" : string.Join(", ", shown))}";
    }

    private string Acted(DateTime now, string what)
    {
        lastAction = now;
        return what;
    }

    /// <summary>How many of the item the character has: normal, high quality and collectable.</summary>
    public static int Count(uint itemId) => (int)System.Math.Min(int.MaxValue, GameState.ItemCount(itemId));

    /// <summary>How many of the item count towards the amount when buying on the market board (HQ only, or all).</summary>
    public static int Count(uint itemId, bool hqOnly)
        => hqOnly ? (int)System.Math.Min(int.MaxValue, GameState.HqItemCount(itemId)) : Count(itemId);

    public static long Gil()
    {
        var inv = InventoryManager.Instance();
        return inv == null ? 0 : inv->GetGil();
    }

    /// <summary>How many more of the item fit in the four bags: empty slots plus room on its normal stacks.</summary>
    public static long RoomFor(uint itemId, int stackSize)
    {
        var inv = InventoryManager.Instance();
        if (inv == null) return 0;
        long room = 0;
        for (var t = InventoryType.Inventory1; t <= InventoryType.Inventory4; t++)
        {
            var container = inv->GetInventoryContainer(t);
            if (container == null || !container->IsLoaded) continue;
            for (var i = 0; i < container->Size; i++)
            {
                var slot = container->GetInventorySlot(i);
                if (slot == null) continue;
                if (slot->ItemId == 0) room += stackSize;
                else if (slot->ItemId == itemId && !slot->IsHighQuality()) room += Math.Max(0, stackSize - slot->Quantity);
            }
        }
        return room;
    }

    public static string Clean(string s) => s.Replace("\r", "").Replace("\n", "").Trim();
}

/// <summary>Leaves an NPC's windows in the background after a pause or stop; gives up after a while.</summary>
public sealed class ShopExit : IDisposable
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(15);

    private readonly IFramework framework;
    private readonly ShopScreens screens;
    private DateTime startedAt;

    public ShopExit(IFramework framework, ShopScreens screens)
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
        if (screens.Leave(now) == null || now - startedAt > Limit) Dispose();
    }

    public void Cancel() => Dispose();

    public void Dispose()
    {
        if (!IsActive) return;
        IsActive = false;
        framework.Update -= OnUpdate;
    }
}

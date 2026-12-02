using System;
using System.Collections.Generic;
using Automator.Core.GameData;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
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

    public Guid Id { get; set; } = Guid.NewGuid();
    public uint ItemId { get; set; }
    public string? ItemName { get; set; }

    /// <summary>
    /// Who to buy from: <see cref="AutoVendor"/>, <see cref="HouseVendor"/> (staff in the FC house), or a
    /// <see cref="VendorSpot.Key"/>.
    /// </summary>
    public string Vendor { get; set; } = AutoVendor;

    /// <summary>Top up to this many in the bags: Buy only buys what's missing.</summary>
    public int Amount { get; set; } = 99;
}

/// <summary>Reading and driving an NPC's menus and the Shop window, the bags and the gil.</summary>
public sealed unsafe class ShopScreens
{
    /// <summary>Most a gil shop sells in one purchase.</summary>
    public const int MaxPerPurchase = 99;

    private static readonly TimeSpan Throttle = TimeSpan.FromMilliseconds(400);

    private readonly GameUi ui;
    private readonly ICondition condition;
    private DateTime lastAction = DateTime.MinValue;

    public ShopScreens(GameUi ui, ICondition condition)
    {
        this.ui = ui;
        this.condition = condition;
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
        addon = ui.Ready("Shop");
        if (addon != null)
        {
            addon->Close(true);
            return Acted(now, "closing the shop");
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

    private string Acted(DateTime now, string what)
    {
        lastAction = now;
        return what;
    }

    /// <summary>How many of the item are in the four bags, normal and high quality.</summary>
    public static int Count(uint itemId)
    {
        var inv = InventoryManager.Instance();
        return inv == null ? 0 : inv->GetInventoryItemCount(itemId) + inv->GetInventoryItemCount(itemId, true);
    }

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

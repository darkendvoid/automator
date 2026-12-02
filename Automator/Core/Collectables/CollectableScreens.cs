using System;
using System.Collections.Generic;
using Automator.Core.GameData;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace Automator.Core.Collectables;

/// <summary>One collectable in the bags.</summary>
public readonly record struct BagCollectable(uint ItemId, int Collectability);

/// <summary>
/// The collectable appraiser's window ("CollectablesShop"): a job tab per crafting and gathering job, the list of
/// what that job's collectables are, and Trade. Also the collectables in the bags. Game thread only.
/// </summary>
public sealed unsafe class CollectableScreens
{
    public const string Window = "CollectablesShop";

    private readonly GameUi ui;

    public CollectableScreens(GameUi ui) => this.ui = ui;

    public AtkUnitBase* Shop() => ui.Ready(Window);

    /// <summary>Shows a job's tab (0-7 the crafters, 8 Miner, 9 Botanist, 10 Fisher).</summary>
    public static void SelectTab(AtkUnitBase* addon, int tab)
        => GameUi.Fire(addon, [new AtkValue { Type = AtkValueType.Int, Int = 14 }, new AtkValue { Type = AtkValueType.UInt, UInt = (uint)tab }]);

    /// <summary>Picks an item in the tab's list (by its place among the items, headers not counted).</summary>
    public static void SelectItem(AtkUnitBase* addon, int index)
        => GameUi.Fire(addon, [new AtkValue { Type = AtkValueType.Int, Int = 12 }, new AtkValue { Type = AtkValueType.UInt, UInt = (uint)index }]);

    /// <summary>Trades the selected item's first collectable.</summary>
    public static void Trade(AtkUnitBase* addon)
        => GameUi.Fire(addon, [new AtkValue { Type = AtkValueType.Int, Int = 15 }, new AtkValue { Type = AtkValueType.UInt, UInt = 0 }]);

    /// <summary>The names in the window's list, headers left out, in order.</summary>
    public static List<string> ListedItems(AtkUnitBase* addon)
    {
        var names = new List<string>();
        var list = FindTreeList(addon);
        if (list == null) return names;
        foreach (var p in list->Items)
        {
            var item = p.Value;
            if (item == null || (item->Type & (TreeListItemType.Group | TreeListItemType.SectionHeader)) != 0) continue;
            names.Add(item->StringValues.Count > 0 ? Clean(GameUi.Text(item->StringValues[0].Value)) : "");
        }
        return names;
    }

    /// <summary>Where an item is in the list: an exact name match first, then one that contains it. -1 if absent.</summary>
    public static int IndexOf(List<string> names, string name)
    {
        var exact = names.FindIndex(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase));
        return exact >= 0 ? exact : names.FindIndex(n => n.Contains(name, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Every collectable in the four bags.</summary>
    public static List<BagCollectable> InBags()
    {
        var found = new List<BagCollectable>();
        var inv = InventoryManager.Instance();
        if (inv == null) return found;
        for (var t = InventoryType.Inventory1; t <= InventoryType.Inventory4; t++)
        {
            var container = inv->GetInventoryContainer(t);
            if (container == null || !container->IsLoaded) continue;
            for (var i = 0; i < container->Size; i++)
            {
                var slot = container->GetInventorySlot(i);
                if (slot == null || slot->ItemId == 0 || !slot->IsCollectable()) continue;
                found.Add(new BagCollectable(slot->ItemId, slot->GetCollectability()));
            }
        }
        return found;
    }

    private static AtkComponentTreeList* FindTreeList(AtkUnitBase* addon)
    {
        for (var i = 0; i < addon->UldManager.NodeListCount; i++)
        {
            var node = addon->UldManager.NodeList[i];
            if (node == null || (int)node->Type < 1000) continue;
            var component = ((AtkComponentNode*)node)->Component;
            if (component != null && component->GetComponentType() == ComponentType.TreeList)
                return (AtkComponentTreeList*)component;
        }
        return null;
    }

    private static string Clean(string s) => s.Replace("\r", "").Replace("\n", "").Trim();
}

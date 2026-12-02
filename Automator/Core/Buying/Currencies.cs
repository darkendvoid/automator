using System.Collections.Generic;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;

namespace Automator.Core.Buying;

/// <summary>
/// Scrips, seals and the Grand Company, read from the game. Call on the game thread.
/// Scrip exchanges price things in the game's own currency numbers (2 purple crafters', 4 purple gatherers',
/// 6 orange crafters', 7 orange gatherers' at the time of writing); the game turns those into the scrip items.
/// </summary>
public static unsafe class Currencies
{
    private static readonly Dictionary<byte, uint> ScripItems = new();

    /// <summary>The scrip item a currency number stands for, or 0 when the game can't say yet.</summary>
    public static uint ScripItem(byte currency)
    {
        if (ScripItems.TryGetValue(currency, out var item)) return item;
        var cm = CurrencyManager.Instance();
        if (cm == null) return 0;
        item = cm->GetItemIdBySpecialId(currency);
        if (item != 0) ScripItems[currency] = item;
        return item;
    }

    /// <summary>
    /// How many of a currency item (a scrip) the character holds. Scrips and the like are kept by the currency
    /// manager, not in an inventory container; anything it doesn't keep is counted in the inventory.
    /// </summary>
    public static long Count(uint itemId)
    {
        if (itemId == 0) return 0;
        var cm = CurrencyManager.Instance();
        if (cm != null && cm->HasItem(itemId)) return cm->GetItemCount(itemId);
        var inv = InventoryManager.Instance();
        return inv == null ? 0 : inv->GetInventoryItemCount(itemId);
    }

    /// <summary>The most of a currency item the character can hold (the scrip cap), or 0 when unknown.</summary>
    public static long Max(uint itemId)
    {
        var cm = CurrencyManager.Instance();
        return cm == null || itemId == 0 ? 0 : cm->GetItemMaxCount(itemId);
    }

    public static long Scrips(byte currency) => Count(ScripItem(currency));

    /// <summary>The character's Grand Company (1 Maelstrom, 2 Twin Adder, 3 Immortal Flames), 0 for none.</summary>
    public static byte GrandCompany()
    {
        var ps = PlayerState.Instance();
        return ps == null || !ps->IsLoaded ? (byte)0 : ps->GrandCompany;
    }

    /// <summary>The character's rank in its Grand Company (0 when in none).</summary>
    public static byte GrandCompanyRank()
    {
        var ps = PlayerState.Instance();
        return ps == null || !ps->IsLoaded || ps->GrandCompany == 0 ? (byte)0 : ps->GetGrandCompanyRank();
    }

    public static long Seals()
    {
        var inv = InventoryManager.Instance();
        var gc = GrandCompany();
        return inv == null || gc == 0 ? 0 : inv->GetCompanySeals(gc);
    }

    public static string GrandCompanyName(byte gc) => gc switch
    {
        1 => "Maelstrom",
        2 => "Order of the Twin Adder",
        3 => "Immortal Flames",
        _ => "no Grand Company",
    };
}

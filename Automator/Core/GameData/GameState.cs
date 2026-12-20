using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;

namespace Automator.Core.GameData;

/// <summary>Amounts read straight from the game. Call on the game thread.</summary>
public static unsafe class GameState
{
    public static long Gil()
    {
        var inv = InventoryManager.Instance();
        return inv == null ? 0 : inv->GetGil();
    }

    /// <summary>Seals of the Grand Company the character belongs to (0 when in none).</summary>
    public static long CompanySeals()
    {
        var inv = InventoryManager.Instance();
        var ps = PlayerState.Instance();
        if (inv == null || ps == null || ps->GrandCompany == 0) return 0;
        return inv->GetCompanySeals(ps->GrandCompany);
    }

    /// <summary>The Venture item retainers spend on each venture.</summary>
    public const uint VentureItemId = 21072;

    /// <summary>Venture tokens the character holds (they sit in the currency container, not the bags).</summary>
    public static long Ventures()
    {
        var inv = InventoryManager.Instance();
        if (inv == null) return 0;
        long inCurrency = 0;
        var container = inv->GetInventoryContainer(InventoryType.Currency);
        if (container != null && container->IsLoaded)
            for (var i = 0; i < container->Size; i++)
            {
                var slot = container->GetInventorySlot(i);
                if (slot != null && slot->ItemId == VentureItemId) inCurrency += slot->Quantity;
            }
        return System.Math.Max(inCurrency, inv->GetInventoryItemCount(VentureItemId));
    }

    /// <summary>How many of an item the character has, normal and high quality, armoury and equipped included.</summary>
    /// Collectables count too: the game's own count leaves them out, so the four bags are also added up slot by slot
    /// (collectables only ever sit there) and the larger of the two is the answer.
    public static long ItemCount(uint itemId)
    {
        var inv = InventoryManager.Instance();
        if (inv == null || itemId == 0) return 0;
        var counted = (long)inv->GetInventoryItemCount(itemId) + inv->GetInventoryItemCount(itemId, true);
        return System.Math.Max(counted, InBags(inv, itemId));
    }

    /// <summary>High-quality copies of the item the character carries.</summary>
    public static long HqItemCount(uint itemId)
    {
        var inv = InventoryManager.Instance();
        if (inv == null || itemId == 0) return 0;
        return inv->GetInventoryItemCount(itemId, true);
    }

    /// <summary>Every copy of the item in the four bags, whatever its quality or whether it's a collectable.</summary>
    private static long InBags(InventoryManager* inv, uint itemId)
    {
        long total = 0;
        // The bags, and the currency container (tokens and tomestones some exchanges take).
        foreach (var t in (InventoryType[])[InventoryType.Inventory1, InventoryType.Inventory2, InventoryType.Inventory3, InventoryType.Inventory4, InventoryType.Currency])
        {
            var container = inv->GetInventoryContainer(t);
            if (container == null || !container->IsLoaded) continue;
            for (var i = 0; i < container->Size; i++)
            {
                var slot = container->GetInventorySlot(i);
                if (slot != null && slot->ItemId == itemId) total += slot->Quantity;
            }
        }
        return total;
    }
}

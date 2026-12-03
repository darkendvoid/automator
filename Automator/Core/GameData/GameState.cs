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
        for (var t = InventoryType.Inventory1; t <= InventoryType.Inventory4; t++)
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

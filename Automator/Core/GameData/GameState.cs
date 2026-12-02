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
    public static long ItemCount(uint itemId)
    {
        var inv = InventoryManager.Instance();
        if (inv == null || itemId == 0) return 0;
        return (long)inv->GetInventoryItemCount(itemId) + inv->GetInventoryItemCount(itemId, true);
    }
}

using FFXIVClientStructs.FFXIV.Client.Game;

namespace Automator.Core.GameData;

/// <summary>Materia extraction: gear at full spiritbond, and the extraction windows. Game thread only.</summary>
public static unsafe class Materia
{
    /// <summary>The extraction window, and the confirmation that follows picking a piece.</summary>
    public static readonly string[] Windows = ["MaterializeDialog", "Materialize"];

    /// <summary>A full spiritbond: 100.00%.</summary>
    private const ushort Full = 10000;

    /// <summary>How many equipped pieces are at 100% spiritbond, ready to have materia extracted.</summary>
    public static int ReadyCount()
    {
        var inv = InventoryManager.Instance();
        var equipped = inv == null ? null : inv->GetInventoryContainer(InventoryType.EquippedItems);
        if (equipped == null) return 0;
        var count = 0;
        for (var i = 0; i < equipped->Size; i++)
        {
            var item = equipped->GetInventorySlot(i);
            if (item != null && item->ItemId != 0 && item->GetSpiritbondOrCollectability() >= Full) count++;
        }
        return count;
    }

    /// <summary>Whether an extraction window is up.</summary>
    public static bool WindowOpen(GameUi ui)
    {
        foreach (var w in Windows)
            if (ui.IsVisible(w)) return true;
        return false;
    }
}

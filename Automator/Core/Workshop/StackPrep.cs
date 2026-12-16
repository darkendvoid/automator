using System;
using Automator.Core.GameData;
using FFXIVClientStructs.FFXIV.Client.Game;

namespace Automator.Core.Workshop;

public enum StackPrepOutcome { Running, Done, Failed }

/// <summary>
/// Makes one stack in the main bags (InventoryType.Inventory1-4) holding at least `needed` of an item, from its NQ
/// and HQ stacks: merges stacks of the same quality, and lowers the quality of HQ stacks only when that's what it
/// takes (no stack, NQ or HQ, already holds `needed`).
/// </summary>
/// <remarks>Placeholder with the final interface: the real one replaces this file.</remarks>
public sealed class StackPrep
{
    private readonly Action<LogLevel, string> activity;
    private uint itemId;
    private int needed;

    public StackPrep(Dalamud.Plugin.Services.IPluginLog log, GameUi ui, Action<LogLevel, string> activity)
    {
        this.activity = activity;
    }

    /// <summary>True when some single stack (NQ or HQ) in the main bags already holds `needed`.</summary>
    public static unsafe bool HasStack(uint itemId, int needed)
    {
        var inv = InventoryManager.Instance();
        if (inv == null) return false;
        for (var t = InventoryType.Inventory1; t <= InventoryType.Inventory4; t++)
        {
            var container = inv->GetInventoryContainer(t);
            if (container == null) continue;
            for (var i = 0; i < container->Size; i++)
            {
                var slot = container->GetInventorySlot(i);
                if (slot != null && slot->ItemId == itemId && slot->Quantity >= needed) return true;
            }
        }
        return false;
    }

    /// <summary>Total of the item in the main bags, NQ + HQ.</summary>
    public static unsafe int Total(uint itemId)
    {
        var inv = InventoryManager.Instance();
        if (inv == null) return 0;
        var total = 0;
        for (var t = InventoryType.Inventory1; t <= InventoryType.Inventory4; t++)
        {
            var container = inv->GetInventoryContainer(t);
            if (container == null) continue;
            for (var i = 0; i < container->Size; i++)
            {
                var slot = container->GetInventorySlot(i);
                if (slot != null && slot->ItemId == itemId) total += (int)slot->Quantity;
            }
        }
        return total;
    }

    /// <summary>Starts preparing; call Tick every frame until it's no longer Running.</summary>
    public void Begin(uint itemId, int needed)
    {
        this.itemId = itemId;
        this.needed = needed;
    }

    public StackPrepOutcome Tick(DateTime now)
    {
        Message = "Merging stacks isn't available yet.";
        return StackPrepOutcome.Failed;
    }

    /// <summary>What it's doing (while Running) or why it failed.</summary>
    public string Status { get; private set; } = "";

    public string? Message { get; private set; }

    /// <summary>Closes any window it opened (inventory context menu, yes/no prompt). Safe to call any time.</summary>
    public void Abort()
    {
    }
}

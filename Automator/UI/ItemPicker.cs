using System;
using Automator.Core.GameData;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;

namespace Automator.UI;

/// <summary>A dropdown with a search box over every item in the game (only one is open at a time).</summary>
public static class ItemPicker
{
    private static string filter = "";

    /// <summary>
    /// Draws the picker; true when an item was picked, given in <paramref name="picked"/>. With
    /// <paramref name="only"/> it lists only the items that accepts (pass the same delegate each frame).
    /// </summary>
    public static bool Draw(string id, ItemCatalog items, uint currentId, string? currentName, float width, out ItemEntry picked,
        Func<uint, bool>? only = null, string? emptyText = null)
    {
        picked = default;
        ImGui.SetNextItemWidth(width);
        using var combo = ImRaii.Combo(id, currentName ?? "Choose an item...", ImGuiComboFlags.HeightLarge);
        if (!combo) return false;

        if (ImGui.IsWindowAppearing())
        {
            filter = "";
            ImGui.SetKeyboardFocusHere();
        }
        ImGui.SetNextItemWidth(-1);
        ImGui.InputTextWithHint("##itemFilter", "Search items...", ref filter, 64);

        if (!items.IsReady)
        {
            ImGui.TextDisabled("Loading the item list...");
            return false;
        }
        if (filter.Trim().Length < 2)
        {
            ImGui.TextDisabled("Type at least two letters.");
            return false;
        }
        var matches = items.Search(filter, 100, only);
        if (matches.Count == 0) ImGui.TextDisabled(emptyText ?? "No items match.");
        var chosen = false;
        foreach (var item in matches)
        {
            if (!ImGui.Selectable($"{item.Name}##{item.Id}", currentId == item.Id)) continue;
            picked = item;
            chosen = true;
        }
        if (matches.Count == 100) ImGui.TextDisabled("Showing the first 100; type more to narrow it down.");
        return chosen;
    }
}

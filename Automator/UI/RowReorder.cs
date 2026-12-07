using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;

namespace Automator.UI;

/// <summary>
/// Drag-to-reorder for the rows of a table: a grip in each row; while it's held, the row moves to wherever the
/// mouse is, live, and the change is saved on release. Call <see cref="Grip"/> in each row (in the row's first
/// cell), then <see cref="Apply{T}"/> after the rows.
/// </summary>
public sealed class RowReorder
{
    private readonly List<float> rowTops = new();
    private Guid? dragging;
    private bool moved;

    public bool Dragging => dragging != null;

    /// <summary>True when this row is the one being dragged (to highlight it).</summary>
    public bool IsDragging(Guid id) => dragging == id;

    /// <summary>The row's grip. <paramref name="index"/> must count up from 0 across the rows drawn this frame.</summary>
    public void Grip(int index, Guid id)
    {
        if (index == 0) rowTops.Clear();
        rowTops.Add(ImGui.GetCursorScreenPos().Y);

        var size = new Vector2(ImGui.GetFrameHeight());
        var pos = ImGui.GetCursorScreenPos();
        ImGui.InvisibleButton("##grip", size);
        var hovered = ImGui.IsItemHovered();
        if (ImGui.IsItemActive() && dragging == null) dragging = id;
        if (hovered || dragging == id) ImGui.SetMouseCursor(ImGuiMouseCursor.ResizeNs);
        if (hovered && dragging == null) ImGui.SetTooltip("Drag to move");

        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            var icon = FontAwesomeIcon.GripVertical.ToIconString();
            var iconSize = ImGui.CalcTextSize(icon);
            var color = dragging == id ? Theme.Accent : hovered ? Theme.Text : Theme.TextDim;
            ImGui.GetWindowDrawList().AddText(pos + (size - iconSize) / 2f, ImGui.GetColorU32(color), icon);
        }
    }

    /// <summary>
    /// Moves the dragged row to the row under the mouse. True once, when a drag that moved something ends
    /// (time to save).
    /// </summary>
    public bool Apply<T>(List<T> list, Func<T, Guid> idOf, bool locked = false)
    {
        if (dragging == null) return false;
        // Let go, or the table was locked mid-drag (a run started): the drag ends where it is.
        if (locked || !ImGui.IsMouseDown(ImGuiMouseButton.Left))
        {
            dragging = null;
            var save = moved;
            moved = false;
            return save;
        }

        var from = list.FindIndex(e => idOf(e) == dragging);
        if (from < 0 || rowTops.Count != list.Count)
        {
            // The row went away mid-drag: end it, keeping (saving) any moves already made.
            dragging = null;
            var save = moved;
            moved = false;
            return save;
        }

        var y = ImGui.GetMousePos().Y;
        var to = 0;
        for (var i = 0; i < rowTops.Count; i++)
            if (y >= rowTops[i]) to = i;
        if (to == from) return false;

        var item = list[from];
        list.RemoveAt(from);
        list.Insert(to, item);
        moved = true;
        return false;
    }
}

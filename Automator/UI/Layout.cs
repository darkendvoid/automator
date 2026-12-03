using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;

namespace Automator.UI;

/// <summary>A titled block of content that <see cref="Layout.Panes"/> arranges.</summary>
/// <summary>
/// One pane: its title, contents and narrowest width. <paramref name="HeaderButton"/>, when given, is a small button
/// at the right of the title row that calls <paramref name="OnHeaderButton"/>.
/// </summary>
public readonly record struct Pane(string Title, Action Draw, float MinWidth = 260f, string? HeaderButton = null,
    Action? OnHeaderButton = null);

/// <summary>
/// Layout that follows the window size. Panes sit side by side when there is room, each filling the
/// height and scrolling on its own; when the window is too narrow they wrap onto more rows and the
/// tab around them scrolls.
/// </summary>
public static class Layout
{
    /// <summary>
    /// A region that fills the remaining space and shows a vertical scroll bar only when its content
    /// is taller than it.
    /// </summary>
    public static void ScrollRegion(string id, Action draw, bool border = false, float height = 0f)
    {
        using var child = ImRaii.Child(id, new Vector2(0, height), border);
        if (child) draw();
    }

    /// <summary>Lays out panes in as many columns as fit (each pane at least its MinWidth wide).</summary>
    public static void Panes(string id, params Pane[] panes)
    {
        if (panes.Length == 0) return;
        var scale = ImGuiHelpers.GlobalScale;
        var spacing = ImGui.GetStyle().ItemSpacing.X;
        var avail = ImGui.GetContentRegionAvail();

        // How many columns fit, given every pane's minimum width.
        var columns = panes.Length;
        while (columns > 1 && MinRowWidth(panes, columns, scale, spacing) > avail.X)
            columns--;

        if (columns == panes.Length)
        {
            // One row: share the width out by MinWidth and fill the height.
            var totalMin = 0f;
            foreach (var p in panes) totalMin += p.MinWidth;
            var free = avail.X - spacing * (panes.Length - 1);
            for (var i = 0; i < panes.Length; i++)
            {
                if (i > 0) ImGui.SameLine();
                var w = i == panes.Length - 1
                    ? ImGui.GetContentRegionAvail().X
                    : MathF.Floor(free * panes[i].MinWidth / totalMin);
                DrawPane($"{id}{i}", panes[i], new Vector2(w, avail.Y), fixedHeight: true);
            }
            return;
        }

        // Too narrow for one row: wrap into rows of `columns` panes, each pane as tall as its
        // content. The tab body around them scrolls.
        for (var i = 0; i < panes.Length; i++)
        {
            var col = i % columns;
            if (col > 0) ImGui.SameLine();
            var remaining = columns - col;
            var w = col == columns - 1
                ? ImGui.GetContentRegionAvail().X
                : MathF.Floor((ImGui.GetContentRegionAvail().X - spacing * (remaining - 1)) / remaining);
            DrawPane($"{id}{i}", panes[i], new Vector2(w, 0), fixedHeight: false);
        }
    }

    /// <summary>
    /// True while a pane drawn by <see cref="Panes"/> has a fixed height (side by side). False when
    /// panes are stacked and grow with their content, so a nested list should pick its own height.
    /// </summary>
    public static bool PaneFillsHeight { get; private set; } = true;

    /// <summary>
    /// Equal-width cards in as many columns as fit (each at least <paramref name="minCellWidth"/>), wrapping
    /// onto more rows. Cards in a row share the height of the tallest one.
    /// </summary>
    public static void Grid(string id, float minCellWidth, IReadOnlyList<Pane> cells)
    {
        if (cells.Count == 0) return;
        var spacing = ImGui.GetStyle().ItemSpacing.X;
        var availX = ImGui.GetContentRegionAvail().X;
        var columns = Math.Clamp((int)((availX + spacing) / (minCellWidth * ImGuiHelpers.GlobalScale + spacing)), 1, cells.Count);
        var cellW = MathF.Floor((availX - spacing * (columns - 1)) / columns);

        for (var start = 0; start < cells.Count; start += columns)
        {
            var end = Math.Min(start + columns, cells.Count);
            var rowH = 0f;
            for (var i = start; i < end; i++)
                rowH = Math.Max(rowH, MeasuredHeights.GetValueOrDefault($"{id}{i}"));

            for (var i = start; i < end; i++)
            {
                if (i > start) ImGui.SameLine();
                var w = i == end - 1 && end - start == columns ? ImGui.GetContentRegionAvail().X : cellW;
                DrawPane($"{id}{i}", cells[i], new Vector2(w, rowH), fixedHeight: false);
            }
        }
    }

    private static float MinRowWidth(Pane[] panes, int columns, float scale, float spacing)
    {
        // Widest row when panes are wrapped into `columns` columns.
        var widest = 0f;
        for (var start = 0; start < panes.Length; start += columns)
        {
            var row = 0f;
            for (var i = start; i < Math.Min(start + columns, panes.Length); i++)
                row += panes[i].MinWidth * scale;
            row += spacing * (Math.Min(columns, panes.Length - start) - 1);
            widest = Math.Max(widest, row);
        }
        return widest;
    }

    /// <summary>Content height of each stacked pane, measured last frame.</summary>
    private static readonly Dictionary<string, float> MeasuredHeights = new();

    private static void DrawPane(string id, Pane pane, Vector2 size, bool fixedHeight)
    {
        var flags = ImGuiWindowFlags.AlwaysUseWindowPadding;
        if (!fixedHeight)
        {
            // Stacked: as tall as the content was last frame (or the height given, e.g. the tallest card
            // in a grid row), so the pane never scrolls on its own.
            if (size.Y <= 0)
                size.Y = MeasuredHeights.TryGetValue(id, out var h) ? h : ImGui.GetFrameHeightWithSpacing() * 3;
            flags |= ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse;
        }

        using (var child = ImRaii.Child($"##{id}", size, true, flags))
        {
            if (child)
            {
                PaneFillsHeight = fixedHeight;
                if (!string.IsNullOrEmpty(pane.Title))
                {
                    var top = ImGui.GetCursorPos();
                    var width = ImGui.GetContentRegionAvail().X;
                    Widgets.SectionHeader(pane.Title);
                    if (pane.HeaderButton is { } label && pane.OnHeaderButton is { } onClick)
                    {
                        var below = ImGui.GetCursorPos();
                        var buttonW = ImGui.CalcTextSize(label.Split("##")[0]).X + ImGui.GetStyle().FramePadding.X * 2;
                        ImGui.SetCursorPos(new Vector2(top.X + width - buttonW, top.Y - 1));
                        if (ImGui.SmallButton(label)) onClick();
                        ImGui.SetCursorPos(below);
                    }
                }
                pane.Draw();
                PaneFillsHeight = true;

                if (!fixedHeight)
                {
                    var style = ImGui.GetStyle();
                    MeasuredHeights[id] = ImGui.GetCursorPosY() - style.ItemSpacing.Y + style.WindowPadding.Y;
                }
            }
        }
    }
}

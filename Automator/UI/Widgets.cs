using System;
using System.Collections.Generic;
using System.Numerics;
using Automator.Core;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;

namespace Automator.UI;

/// <summary>Small reusable controls drawn in the plugin's theme.</summary>
public static class Widgets
{
    /// <summary>A heading with an accent bar on the left and a faint rule under it.</summary>
    public static void SectionHeader(string label)
    {
        var dl = ImGui.GetWindowDrawList();
        var pos = ImGui.GetCursorScreenPos();
        var h = ImGui.GetTextLineHeight();
        var w = ImGui.GetContentRegionAvail().X;
        var bar = 3f * ImGuiHelpers.GlobalScale;
        var gap = 8f * ImGuiHelpers.GlobalScale;

        dl.AddRectFilled(new Vector2(pos.X, pos.Y + 2), new Vector2(pos.X + bar, pos.Y + h - 2), ImGui.GetColorU32(Theme.Accent), 1.5f);
        dl.AddText(new Vector2(pos.X + bar + gap, pos.Y), ImGui.GetColorU32(Theme.Text), label);
        var lineY = pos.Y + h + 4;
        dl.AddLine(new Vector2(pos.X, lineY), new Vector2(pos.X + w, lineY), ImGui.GetColorU32(Theme.WithAlpha(Theme.PanelBorder, 0.8f)));
        ImGui.Dummy(new Vector2(w, h + 8));
    }

    public static bool AccentButton(string label, Vector2 size = default)
    {
        using var _ = ImRaii.PushColor(ImGuiCol.Button, Theme.Accent)
            .Push(ImGuiCol.ButtonHovered, Theme.AccentHover)
            .Push(ImGuiCol.ButtonActive, Theme.AccentActive)
            .Push(ImGuiCol.Text, Theme.AccentText);
        return ImGui.Button(label, size);
    }

    public static bool DangerButton(string label, Vector2 size = default)
    {
        using var _ = ImRaii.PushColor(ImGuiCol.Button, Theme.WithAlpha(Theme.Danger, 0.85f))
            .Push(ImGuiCol.ButtonHovered, Theme.DangerHover)
            .Push(ImGuiCol.ButtonActive, Theme.DangerActive);
        return ImGui.Button(label, size);
    }

    private static readonly Dictionary<uint, float> ToggleAnim = new();

    /// <summary>
    /// An on/off slider switch, frame-height tall: accent track and knob on the right when on, grey with the
    /// knob on the left when off. The knob slides between the two. Returns true when clicked.
    /// </summary>
    public static bool ToggleSwitch(string id, ref bool value)
    {
        var h = ImGui.GetFrameHeight();
        var w = h * 1.85f;
        var pos = ImGui.GetCursorScreenPos();
        var clicked = ImGui.InvisibleButton(id, new Vector2(w, h));
        if (clicked) value = !value;
        var hovered = ImGui.IsItemHovered();

        // Ease the knob towards its side.
        var key = ImGui.GetID(id);
        var target = value ? 1f : 0f;
        var t = ToggleAnim.TryGetValue(key, out var cur) ? cur : target;
        t += (target - t) * Math.Clamp(ImGui.GetIO().DeltaTime * 14f, 0f, 1f);
        if (Math.Abs(target - t) < 0.001f) t = target;
        ToggleAnim[key] = t;

        var off = new Vector4(0.30f, 0.32f, 0.36f, 1f);
        var track = Vector4.Lerp(off, Theme.Accent, t);
        if (hovered) track = Theme.Shade(track, 0.10f);
        var dl = ImGui.GetWindowDrawList();
        var r = h * 0.5f;
        dl.AddRectFilled(pos, pos + new Vector2(w, h), ImGui.GetColorU32(track), r);
        var knobR = r - 3f * ImGuiHelpers.GlobalScale;
        var knob = new Vector2(pos.X + r + (w - 2 * r) * t, pos.Y + r);
        dl.AddCircleFilled(knob + new Vector2(0, 1), knobR, ImGui.GetColorU32(new Vector4(0, 0, 0, 0.35f)));
        dl.AddCircleFilled(knob, knobR, ImGui.GetColorU32(new Vector4(0.97f, 0.98f, 0.98f, 1f)));
        return clicked;
    }

    /// <summary>A button filled with <paramref name="color"/>, dark text on top.</summary>
    public static bool ColorButton(string label, Vector4 color, Vector2 size = default)
    {
        using var _ = ImRaii.PushColor(ImGuiCol.Button, color)
            .Push(ImGuiCol.ButtonHovered, Theme.Shade(color, 0.15f))
            .Push(ImGuiCol.ButtonActive, Theme.Shade(color, -0.15f))
            .Push(ImGuiCol.Text, new Vector4(0.06f, 0.06f, 0.06f, 1f));
        return ImGui.Button(label, size);
    }

    /// <summary>A button with a FontAwesome icon before the label.</summary>
    public static bool IconLabelButton(FontAwesomeIcon icon, string label, Vector2 size, ButtonKind kind = ButtonKind.Normal)
    {
        var iconText = icon.ToIconString();
        Vector2 iconSize;
        using (ImRaii.PushFont(UiBuilder.IconFont))
            iconSize = ImGui.CalcTextSize(iconText);
        var visible = label.Split("##")[0];
        var textSize = ImGui.CalcTextSize(visible);
        var spacing = 6f * ImGuiHelpers.GlobalScale;

        // Width 0 means "fit the contents", as for ImGui's own buttons: the button itself has no visible
        // label (the icon and text are drawn over it), so it can't size itself.
        if (size.X == 0)
            size.X = iconSize.X + spacing + textSize.X + 2 * ImGui.GetStyle().FramePadding.X;

        var pos = ImGui.GetCursorScreenPos();
        var clicked = kind switch
        {
            ButtonKind.Accent => AccentButton($"##{label}", size),
            ButtonKind.Danger => DangerButton($"##{label}", size),
            _ => ImGui.Button($"##{label}", size),
        };
        var rectSize = ImGui.GetItemRectSize();
        // GetColorU32 applies the style alpha, so disabled buttons dim their label too.
        var col = ImGui.GetColorU32(kind == ButtonKind.Accent ? Theme.AccentText : Theme.Text);

        var total = iconSize.X + spacing + textSize.X;
        var x = pos.X + (rectSize.X - total) / 2f;
        var dl = ImGui.GetWindowDrawList();
        using (ImRaii.PushFont(UiBuilder.IconFont))
            dl.AddText(new Vector2(x, pos.Y + (rectSize.Y - iconSize.Y) / 2f), col, iconText);
        dl.AddText(new Vector2(x + iconSize.X + spacing, pos.Y + (rectSize.Y - textSize.Y) / 2f), col, visible);
        return clicked;
    }

    /// <summary>A coloured dot the height of a text line; pulses when <paramref name="pulse"/> is set.</summary>
    public static void StatusDot(Vector4 color, bool pulse = false)
    {
        var dl = ImGui.GetWindowDrawList();
        var pos = ImGui.GetCursorScreenPos();
        var h = ImGui.GetFrameHeight();
        var c = new Vector2(pos.X + h * 0.5f, pos.Y + h * 0.5f);
        var r = ImGui.GetTextLineHeight() * 0.30f;
        if (pulse)
            dl.AddCircleFilled(c, r * 2.2f, ImGui.GetColorU32(Theme.WithAlpha(color, Theme.Pulse(0.15f, 0.45f))));
        dl.AddCircleFilled(c, r, ImGui.GetColorU32(color));
        ImGui.Dummy(new Vector2(h, h));
    }

    /// <summary>Label, then a value right-aligned on the same line.</summary>
    public static void KeyValue(string key, string value, Vector4? valueColor = null)
    {
        var start = ImGui.GetCursorPosX();
        var avail = ImGui.GetContentRegionAvail().X;
        ImGui.TextDisabled(key);
        var keyEnd = start + ImGui.GetItemRectSize().X + ImGui.GetStyle().ItemSpacing.X;
        ImGui.SameLine(Math.Max(keyEnd, start + avail - ImGui.CalcTextSize(value).X));
        ImGui.TextColored(valueColor ?? Theme.Text, value);
    }

    public static void HelpMarker(string text)
    {
        ImGui.SameLine();
        using (ImRaii.PushFont(UiBuilder.IconFont))
            ImGui.TextDisabled(FontAwesomeIcon.QuestionCircle.ToIconString());
        if (ImGui.IsItemHovered())
        {
            using var tt = ImRaii.Tooltip();
            ImGui.PushTextWrapPos(ImGui.GetFontSize() * 28f);
            ImGui.TextUnformatted(text);
            ImGui.PopTextWrapPos();
        }
    }

    public static Vector4 StateColor(RunState state) => state switch
    {
        RunState.Running => Theme.Success,
        RunState.Paused => Theme.Warning,
        _ => Theme.Idle,
    };

    public static string StateLabel(RunState state) => state switch
    {
        RunState.Running => "Running",
        RunState.Paused => "Paused",
        _ => "Stopped",
    };

    public static Vector4 LevelColor(LogLevel level) => level switch
    {
        LogLevel.Success => Theme.Success,
        LogLevel.Warning => Theme.Warning,
        LogLevel.Error => Theme.Danger,
        _ => Theme.TextDim,
    };

    /// <summary><paramref name="text"/> cut down with "..." so it fits in <paramref name="width"/> pixels.</summary>
    public static string Ellipsize(string text, float width)
    {
        if (ImGui.CalcTextSize(text).X <= width) return text;
        const string dots = "...";
        var len = text.Length;
        while (len > 0 && ImGui.CalcTextSize(text[..len] + dots).X > width) len--;
        return len == 0 ? "" : text[..len].TrimEnd() + dots;
    }

    /// <summary>
    /// <paramref name="text"/> wrapped to the available width in exactly <paramref name="lines"/> lines of height:
    /// shorter text is padded with blank lines, longer text is cut with "..." and shown whole in a tooltip. For the
    /// mini window, whose size must not change as live text does.
    /// </summary>
    public static void FixedLinesText(string text, int lines, bool dimmed = true)
    {
        var width = ImGui.GetContentRegionAvail().X;
        var wrapped = new List<string>();
        var cut = false;
        foreach (var paragraph in (text ?? "").Split('\n'))
        {
            var line = "";
            foreach (var word in paragraph.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                var next = line.Length == 0 ? word : line + " " + word;
                if (line.Length == 0 || ImGui.CalcTextSize(next).X <= width)
                {
                    line = next;
                    continue;
                }
                wrapped.Add(line);
                line = word;
            }
            wrapped.Add(line);
        }
        if (wrapped.Count > lines)
        {
            cut = true;
            wrapped[lines - 1] = string.Join(" ", wrapped.GetRange(lines - 1, wrapped.Count - lines + 1));
            wrapped.RemoveRange(lines, wrapped.Count - lines);
        }
        // A last line still too wide (more text, or one long word) gets the dots.
        for (var i = 0; i < wrapped.Count; i++)
        {
            var fitted = Ellipsize(wrapped[i], width);
            if (fitted != wrapped[i]) cut = true;
            wrapped[i] = fitted;
        }

        ImGui.BeginGroup();
        for (var i = 0; i < lines; i++)
        {
            if (i >= wrapped.Count) ImGui.Dummy(new Vector2(0, ImGui.GetTextLineHeight()));
            else if (dimmed) ImGui.TextDisabled(wrapped[i]);
            else ImGui.TextUnformatted(wrapped[i]);
        }
        ImGui.EndGroup();
        if (cut && ImGui.IsItemHovered())
        {
            ImGui.BeginTooltip();
            ImGui.PushTextWrapPos(ImGui.GetFontSize() * 25f);
            ImGui.TextUnformatted(text);
            ImGui.PopTextWrapPos();
            ImGui.EndTooltip();
        }
    }

    public static string FormatElapsed(TimeSpan t) => $"{(int)t.TotalHours:00}:{t.Minutes:00}:{t.Seconds:00}";
}

public enum ButtonKind
{
    Normal,
    Accent,
    Danger,
}

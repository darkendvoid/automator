using System;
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

    public static string FormatElapsed(TimeSpan t) => $"{(int)t.TotalHours:00}:{t.Minutes:00}:{t.Seconds:00}";
}

public enum ButtonKind
{
    Normal,
    Accent,
    Danger,
}

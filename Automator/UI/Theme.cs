using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;

namespace Automator.UI;

/// <summary>
/// The plugin's look: a dark slate base with a teal accent. Push before a window draws and Pop after;
/// it only affects Automator's own windows.
/// </summary>
public static class Theme
{
    public static readonly Vector4 Accent       = new(0.20f, 0.78f, 0.74f, 1.00f);
    public static readonly Vector4 AccentHover  = new(0.32f, 0.88f, 0.84f, 1.00f);
    public static readonly Vector4 AccentActive = new(0.14f, 0.62f, 0.58f, 1.00f);
    public static readonly Vector4 AccentMuted  = new(0.20f, 0.78f, 0.74f, 0.35f);
    public static readonly Vector4 AccentText   = new(0.03f, 0.10f, 0.10f, 1.00f);

    public static readonly Vector4 Success      = new(0.36f, 0.86f, 0.50f, 1.00f);
    public static readonly Vector4 Warning      = new(0.98f, 0.76f, 0.24f, 1.00f);
    public static readonly Vector4 Danger       = new(0.90f, 0.32f, 0.34f, 1.00f);
    public static readonly Vector4 DangerHover  = new(0.98f, 0.42f, 0.44f, 1.00f);
    public static readonly Vector4 DangerActive = new(0.74f, 0.22f, 0.24f, 1.00f);
    public static readonly Vector4 Orange       = new(0.96f, 0.56f, 0.16f, 1.00f);
    public static readonly Vector4 Idle         = new(0.55f, 0.58f, 0.62f, 1.00f);

    public static readonly Vector4 WindowBg     = new(0.075f, 0.085f, 0.10f, 0.97f);
    public static readonly Vector4 PanelBg      = new(0.11f, 0.12f, 0.14f, 1.00f);
    public static readonly Vector4 PanelBorder  = new(0.21f, 0.23f, 0.27f, 1.00f);

    public static readonly Vector4 Text         = new(0.92f, 0.94f, 0.95f, 1.00f);
    public static readonly Vector4 TextDim      = new(0.60f, 0.64f, 0.68f, 1.00f);

    private static int pushedColors;
    private static int pushedVars;

    public static void Push()
    {
        Color(ImGuiCol.WindowBg, WindowBg);
        Color(ImGuiCol.ChildBg, PanelBg);
        Color(ImGuiCol.PopupBg, new Vector4(0.09f, 0.10f, 0.12f, 0.98f));
        Color(ImGuiCol.Border, PanelBorder);
        Color(ImGuiCol.BorderShadow, new Vector4(0, 0, 0, 0));

        Color(ImGuiCol.Text, Text);
        Color(ImGuiCol.TextDisabled, TextDim);

        Color(ImGuiCol.FrameBg, new Vector4(0.15f, 0.16f, 0.19f, 1.00f));
        Color(ImGuiCol.FrameBgHovered, new Vector4(0.19f, 0.21f, 0.24f, 1.00f));
        Color(ImGuiCol.FrameBgActive, new Vector4(0.22f, 0.25f, 0.28f, 1.00f));

        Color(ImGuiCol.TitleBg, new Vector4(0.06f, 0.07f, 0.08f, 1.00f));
        Color(ImGuiCol.TitleBgActive, new Vector4(0.09f, 0.11f, 0.13f, 1.00f));
        Color(ImGuiCol.TitleBgCollapsed, new Vector4(0.06f, 0.07f, 0.08f, 0.85f));

        Color(ImGuiCol.Button, new Vector4(0.20f, 0.22f, 0.26f, 1.00f));
        Color(ImGuiCol.ButtonHovered, new Vector4(0.27f, 0.30f, 0.34f, 1.00f));
        Color(ImGuiCol.ButtonActive, new Vector4(0.17f, 0.19f, 0.22f, 1.00f));

        Color(ImGuiCol.Header, WithAlpha(Accent, 0.16f));
        Color(ImGuiCol.HeaderHovered, WithAlpha(Accent, 0.28f));
        Color(ImGuiCol.HeaderActive, WithAlpha(Accent, 0.40f));

        Color(ImGuiCol.Tab, new Vector4(0.10f, 0.11f, 0.13f, 1.00f));
        Color(ImGuiCol.TabHovered, WithAlpha(Accent, 0.55f));
        Color(ImGuiCol.TabActive, WithAlpha(Accent, 0.80f));
        Color(ImGuiCol.TabUnfocused, new Vector4(0.08f, 0.09f, 0.10f, 1.00f));
        Color(ImGuiCol.TabUnfocusedActive, new Vector4(0.10f, 0.28f, 0.27f, 1.00f));

        Color(ImGuiCol.CheckMark, Accent);
        Color(ImGuiCol.SliderGrab, Accent);
        Color(ImGuiCol.SliderGrabActive, AccentHover);

        Color(ImGuiCol.Separator, new Vector4(0.25f, 0.27f, 0.31f, 1.00f));
        Color(ImGuiCol.SeparatorHovered, AccentMuted);
        Color(ImGuiCol.SeparatorActive, Accent);

        Color(ImGuiCol.ResizeGrip, new Vector4(0, 0, 0, 0));
        Color(ImGuiCol.ResizeGripHovered, AccentMuted);
        Color(ImGuiCol.ResizeGripActive, Accent);

        Color(ImGuiCol.TableHeaderBg, new Vector4(0.13f, 0.14f, 0.17f, 1.00f));
        Color(ImGuiCol.TableBorderStrong, new Vector4(0.25f, 0.27f, 0.31f, 1.00f));
        Color(ImGuiCol.TableBorderLight, new Vector4(0.18f, 0.20f, 0.23f, 1.00f));
        Color(ImGuiCol.TableRowBg, new Vector4(0, 0, 0, 0));
        Color(ImGuiCol.TableRowBgAlt, new Vector4(1, 1, 1, 0.025f));

        Color(ImGuiCol.PlotHistogram, Accent);
        Color(ImGuiCol.PlotHistogramHovered, AccentHover);

        Color(ImGuiCol.ScrollbarBg, new Vector4(0, 0, 0, 0));
        Color(ImGuiCol.ScrollbarGrab, new Vector4(0.27f, 0.29f, 0.33f, 1.00f));
        Color(ImGuiCol.ScrollbarGrabHovered, new Vector4(0.36f, 0.39f, 0.44f, 1.00f));
        Color(ImGuiCol.ScrollbarGrabActive, AccentMuted);

        Var(ImGuiStyleVar.WindowPadding, new Vector2(10, 10));
        Var(ImGuiStyleVar.FramePadding, new Vector2(7, 4));
        Var(ImGuiStyleVar.ItemSpacing, new Vector2(7, 6));
        // Dalamud places custom title bar buttons font-size + ItemInnerSpacing.X apart, starting from the
        // close button, which ImGui puts FramePadding.X in from the edge. ItemInnerSpacing.X must stay larger
        // than FramePadding.X or the first custom button overlaps the close button.
        Var(ImGuiStyleVar.ItemInnerSpacing, new Vector2(9, 4));
        Var(ImGuiStyleVar.CellPadding, new Vector2(6, 4));
        Var(ImGuiStyleVar.WindowRounding, 7f);
        Var(ImGuiStyleVar.ChildRounding, 6f);
        Var(ImGuiStyleVar.FrameRounding, 4f);
        Var(ImGuiStyleVar.PopupRounding, 5f);
        Var(ImGuiStyleVar.ScrollbarRounding, 4f);
        Var(ImGuiStyleVar.GrabRounding, 3f);
        Var(ImGuiStyleVar.TabRounding, 4f);
        Var(ImGuiStyleVar.WindowBorderSize, 1f);
        Var(ImGuiStyleVar.ChildBorderSize, 1f);
        Var(ImGuiStyleVar.FrameBorderSize, 0f);
        Var(ImGuiStyleVar.ScrollbarSize, 11f);
    }

    public static void Pop()
    {
        if (pushedVars > 0) ImGui.PopStyleVar(pushedVars);
        if (pushedColors > 0) ImGui.PopStyleColor(pushedColors);
        pushedVars = 0;
        pushedColors = 0;
    }

    /// <summary>A value that swings between min and max, for pulsing "busy" indicators.</summary>
    public static float Pulse(float min = 0.55f, float max = 1f, float speed = 2.4f)
        => min + (max - min) * (MathF.Sin((float)ImGui.GetTime() * speed) + 1f) * 0.5f;

    public static Vector4 WithAlpha(Vector4 c, float a) => new(c.X, c.Y, c.Z, a);

    /// <summary>The colour moved towards white (positive) or black (negative) by <paramref name="amount"/>.</summary>
    public static Vector4 Shade(Vector4 c, float amount)
    {
        var target = amount >= 0 ? 1f : 0f;
        var t = MathF.Abs(amount);
        return new Vector4(c.X + (target - c.X) * t, c.Y + (target - c.Y) * t, c.Z + (target - c.Z) * t, c.W);
    }

    private static void Color(ImGuiCol col, Vector4 value)
    {
        ImGui.PushStyleColor(col, value);
        pushedColors++;
    }

    // Sizes are in pixels at 100% and follow Dalamud's global UI scale, as its own style does; borders stay one pixel.
    private static void Var(ImGuiStyleVar var, float value)
    {
        var bordered = var is ImGuiStyleVar.WindowBorderSize or ImGuiStyleVar.ChildBorderSize or ImGuiStyleVar.FrameBorderSize;
        ImGui.PushStyleVar(var, bordered ? value : value * ImGuiHelpers.GlobalScale);
        pushedVars++;
    }

    private static void Var(ImGuiStyleVar var, Vector2 value)
    {
        ImGui.PushStyleVar(var, value * ImGuiHelpers.GlobalScale);
        pushedVars++;
    }
}

using System.Numerics;
using Automator.UI;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Windowing;

namespace Automator.Windows;

/// <summary>
/// Small always-available panel: state, elapsed time and Start / Pause / Stop. The cog opens the main
/// window; the close button hides it and unticks "Show floating window" in Settings.
/// </summary>
public sealed class FloatingWindow : Window
{
    private const float Width = 300f;
    private readonly Plugin plugin;

    public FloatingWindow(Plugin plugin)
        : base("Automator###AutomatorFloating",
               ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse
               | ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoCollapse)
    {
        this.plugin = plugin;
        ShowCloseButton = true;
        RespectCloseHotkey = false;
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(Width, 0), MaximumSize = new Vector2(Width, 600) };

        TitleBarButtons.Add(new TitleBarButton
        {
            Icon = FontAwesomeIcon.Cog,
            IconOffset = new Vector2(2f, 1f),
            Click = _ => plugin.OpenMainWindow(),
            ShowTooltip = () => ImGui.SetTooltip("Open Automator"),
        });
    }

    private bool shownLastFrame;

    /// <summary>
    /// Follows the setting, so the Settings checkbox and the main window's title bar button drive it. Hidden
    /// while Automator is disabled. The close button sets IsOpen to false between frames: that is taken as
    /// "hide it", so the setting is unticked (otherwise the setting would simply open it again).
    /// </summary>
    public override void PreOpenCheck()
    {
        if (shownLastFrame && !IsOpen && plugin.IsEnabled && plugin.Configuration.ShowFloatingWindow)
            plugin.SetFloatingWindowVisible(false);
        IsOpen = plugin.IsEnabled && plugin.Configuration.ShowFloatingWindow;
        shownLastFrame = IsOpen;
    }

    public override void PreDraw()
    {
        Theme.Push();
        if (plugin.Configuration.LockFloatingWindow)
            Flags |= ImGuiWindowFlags.NoMove;
        else
            Flags &= ~ImGuiWindowFlags.NoMove;

        // First appearance only: upper middle of the screen. After that ImGui keeps wherever it was dragged.
        var display = ImGui.GetIO().DisplaySize;
        ImGui.SetNextWindowPos(new Vector2(display.X / 2f, display.Y * 0.15f), ImGuiCond.FirstUseEver, new Vector2(0.5f, 0f));
    }

    public override void PostDraw() => Theme.Pop();

    public override void Draw()
    {
        var c = plugin.Controller;
        var color = Widgets.StateColor(c.State);

        Widgets.StatusDot(color, pulse: c.IsRunning);
        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(color, Widgets.StateLabel(c.State));

        var time = Widgets.FormatElapsed(c.Elapsed);
        ImGui.SameLine(ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X - ImGui.CalcTextSize(time).X);
        ImGui.AlignTextToFramePadding();
        if (c.IsActive) ImGui.TextUnformatted(time);
        else ImGui.TextDisabled(time);

        ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X);
        ImGui.TextDisabled(c.Status);
        ImGui.PopTextWrapPos();

        ImGui.Spacing();
        ControlButtons.Draw(c, 32f * ImGuiHelpers.GlobalScale);
    }
}

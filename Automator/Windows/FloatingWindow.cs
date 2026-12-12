using System.Numerics;
using Automator.UI;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Windowing;

namespace Automator.Windows;

/// <summary>
/// What the main window minimizes to: a small floating panel with state, elapsed time, status and
/// Start / Pause / Stop. The title bar button brings the main window back; the close button closes both.
/// Its size is fixed: the status has a fixed 2-line slot.
/// </summary>
public sealed class FloatingWindow : Window
{
    private const float Width = 300f;
    // Lines the status gets, whatever it says: the window's size must not change while it runs.
    private const int StatusLines = 2;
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
            Icon = FontAwesomeIcon.WindowMaximize,
            IconOffset = new Vector2(1.5f, 1f),
            Click = _ => plugin.RestoreMainWindow(),
            ShowTooltip = () => ImGui.SetTooltip("Open the full window"),
        });
    }

    /// <summary>Hidden while Automator is disabled, but still minimized: it comes back when Automator is enabled.</summary>
    public override bool DrawConditions() => plugin.IsEnabled;

    /// <summary>Closed with its own close button: nothing is minimized any more.</summary>
    public override void OnClose() => plugin.FloatingWindowClosed();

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

        // Always two lines tall, so the window keeps its size as the status changes.
        Widgets.FixedLinesText(c.Status, StatusLines);

        ImGui.Spacing();
        ControlButtons.Draw(c, 32f * ImGuiHelpers.GlobalScale);
    }
}

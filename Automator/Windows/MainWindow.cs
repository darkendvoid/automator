using System.Collections.Generic;
using System.Numerics;
using Automator.UI;
using Automator.Windows.Tabs;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;

namespace Automator.Windows;

/// <summary>The tabbed main window. Each tab draws into a region that fills the window and scrolls.</summary>
public sealed class MainWindow : Window
{
    private readonly Plugin plugin;
    private readonly List<ITab> tabs;
    private ITab? requestedTab;

    public MainWindow(Plugin plugin) : base("Automator###AutomatorMain")
    {
        this.plugin = plugin;
        Size = new Vector2(640, 420);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(340, 240), MaximumSize = new Vector2(4000, 4000) };
        Flags = ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse;

        Settings = new SettingsTab(plugin);
        Plugins = new PluginsTab(plugin.Dependencies);
        tabs = new List<ITab>
        {
            new DashboardTab(plugin),
            Plugins,
            Settings,
            new AboutTab(plugin),
        };

        TitleBarButtons.Add(new TitleBarButton
        {
            Icon = FontAwesomeIcon.WindowRestore,
            IconOffset = new Vector2(1.5f, 1f),
            Click = _ => plugin.SetFloatingWindowVisible(!plugin.Configuration.ShowFloatingWindow),
            ShowTooltip = () => ImGui.SetTooltip(plugin.Configuration.ShowFloatingWindow ? "Hide the floating window" : "Show the floating window"),
        });
    }

    public SettingsTab Settings { get; }

    public PluginsTab Plugins { get; }

    /// <summary>Open the window on a given tab.</summary>
    public void OpenTab(ITab tab)
    {
        requestedTab = tab;
        IsOpen = true;
        BringToFront();
    }

    public override void PreDraw() => Theme.Push();

    public override void PostDraw() => Theme.Pop();

    public override void Draw()
    {
        DrawHeader();

        using var bar = ImRaii.TabBar("##automatorTabs", ImGuiTabBarFlags.FittingPolicyScroll);
        if (!bar) return;

        foreach (var tab in tabs)
        {
            var flags = requestedTab == tab ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None;
            using var item = ImRaii.TabItem(tab.Title, flags);
            if (!item) continue;

            // The tab body fills what's left of the window and gets a scroll bar only if it needs one.
            ImGui.Spacing();
            Layout.ScrollRegion($"##body{tab.Title}", tab.Draw);
        }
        requestedTab = null;
    }

    private void DrawHeader()
    {
        var c = plugin.Controller;
        Widgets.StatusDot(Widgets.StateColor(c.State), pulse: c.IsRunning);
        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(Widgets.StateColor(c.State), Widgets.StateLabel(c.State));
        ImGui.SameLine();
        ImGui.TextDisabled(c.IsActive ? $"· {Widgets.FormatElapsed(c.Elapsed)} · {c.Status}" : $"· {c.Status}");
    }
}

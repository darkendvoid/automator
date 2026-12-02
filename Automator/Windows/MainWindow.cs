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
    private readonly string tabBarId;
    private ITab? requestedTab;

    public MainWindow(Plugin plugin) : base("Automator###AutomatorMain")
    {
        this.plugin = plugin;
        Size = new Vector2(980, 600);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(340, 240), MaximumSize = new Vector2(4000, 4000) };
        Flags = ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse;

        Settings = new SettingsTab(plugin);
        tabs = new List<ITab>
        {
            new DashboardTab(plugin),
            new AutomateTab(plugin),
            new SellTab(plugin),
            new BuyTab(plugin),
            Settings,
            new PluginsTab(plugin.Dependencies),
            new AboutTab(plugin),
        };

        tabBarId = "##automatorTabs" + string.Join("|", tabs.ConvertAll(t => t.Title));

        TitleBarButtons.Add(new TitleBarButton
        {
            Icon = FontAwesomeIcon.WindowRestore,
            IconOffset = new Vector2(1.5f, 1f),
            Click = _ => plugin.SetFloatingWindowVisible(!plugin.Configuration.ShowFloatingWindow),
            ShowTooltip = () => ImGui.SetTooltip(plugin.Configuration.ShowFloatingWindow ? "Hide the floating window" : "Show the floating window"),
        });
    }

    public SettingsTab Settings { get; }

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

        // ImGui remembers a tab bar's order for the whole game session (across plugin reloads), so the
        // ID includes the order: changing it in code then gives a fresh tab bar instead of the old order.
        using var bar = ImRaii.TabBar(tabBarId, ImGuiTabBarFlags.FittingPolicyScroll);
        if (!bar) return;

        foreach (var tab in tabs)
        {
            var flags = requestedTab == tab ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None;
            using var item = ImRaii.TabItem(tab.Title, flags);
            if (!item) continue;

            // The tab body fills what's left of the window and gets a scroll bar only if it needs one.
            // While Automator is disabled it is still shown, but nothing in it can be used.
            ImGui.Spacing();
            using (ImRaii.Disabled(!plugin.IsEnabled))
                Layout.ScrollRegion($"##body{tab.Title}", tab.Draw);
        }
        requestedTab = null;
    }

    private void DrawHeader()
    {
        var c = plugin.Controller;
        var enabled = plugin.IsEnabled;

        // Left: state. Right: the Enabled switch.
        var stateColor = enabled ? Widgets.StateColor(c.State) : Theme.Idle;
        Widgets.StatusDot(stateColor, pulse: c.IsRunning);
        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(stateColor, enabled ? Widgets.StateLabel(c.State) : "Disabled");
        const string label = "Enabled";
        var style = ImGui.GetStyle();
        var switchW = ImGui.GetFrameHeight() * 1.85f;
        var blockW = ImGui.CalcTextSize(label).X + style.ItemInnerSpacing.X + switchW;
        var switchX = ImGui.GetWindowContentRegionMax().X - blockW;

        // The status text gets whatever room is left before the switch, shortened with "..." if needed.
        ImGui.SameLine();
        var status = !enabled ? "· automations, listeners and commands are off"
            : c.IsActive ? $"· {Widgets.FormatElapsed(c.Elapsed)} · {c.Status}" : $"· {c.Status}";
        ImGui.TextDisabled(Widgets.Ellipsize(status, switchX - ImGui.GetCursorPosX() - style.ItemSpacing.X));

        ImGui.SameLine(System.Math.Max(switchX, ImGui.GetCursorPosX()));
        ImGui.AlignTextToFramePadding();
        if (enabled) ImGui.TextUnformatted(label);
        else ImGui.TextDisabled(label);
        ImGui.SameLine(0, style.ItemInnerSpacing.X);
        if (Widgets.ToggleSwitch("##automatorEnabled", ref enabled))
            plugin.SetEnabled(enabled);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(enabled
                ? "Automator is on. Switch off to stop everything: any run, every game and Dalamud\nlistener, the floating window and the commands."
                : "Automator is off. Switch on to hook everything up again.");
    }
}

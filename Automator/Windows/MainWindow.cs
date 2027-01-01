using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Automator.UI;
using Automator.Windows.Tabs;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;

namespace Automator.Windows;

/// <summary>The tabbed main window. Each tab draws into a region that fills the window and scrolls.</summary>
public sealed class MainWindow : Window
{
    private readonly Plugin plugin;
    private readonly List<ITab> tabs;
    private bool criticalMissing;
    private readonly string tabBarId;
    private ITab? requestedTab;

    // Reopened on its own when the plugin loads: no keyboard focus as it appears. Update runs before the window is
    // begun, so the flag is cleared on the second frame's Update, after the first frame has used it.
    private bool restoredWithoutFocus;
    private bool seenFrame;

    public MainWindow(Plugin plugin) : base("Automator###AutomatorMain")
    {
        this.plugin = plugin;
        Size = new Vector2(980, 600);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(340, 240), MaximumSize = new Vector2(4000, 4000) };
        // Minimizing goes to the floating window instead of collapsing to the title bar.
        Flags = ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse | ImGuiWindowFlags.NoCollapse;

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

        // Back the way it was left: open, closed, or minimized to the floating window.
        IsOpen = plugin.Configuration.MainWindowOpen && !plugin.Configuration.MainWindowMinimized;
        if (IsOpen)
        {
            // Reopened on its own: don't take keyboard focus, or the Esc meant for whatever you're using (the
            // plugin installer, after an update) would close this window instead.
            Flags |= ImGuiWindowFlags.NoFocusOnAppearing;
            restoredWithoutFocus = true;
        }

        tabBarId = "##automatorTabs" + string.Join("|", tabs.ConvertAll(t => t.Title));

        TitleBarButtons.Add(new TitleBarButton
        {
            Icon = FontAwesomeIcon.WindowMinimize,
            IconOffset = new Vector2(1.5f, 1f),
            Click = _ => plugin.MinimizeMainWindow(),
            ShowTooltip = () => ImGui.SetTooltip("Minimize to the floating window"),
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

    public override void Update()
    {
        if (!restoredWithoutFocus) return;
        if (!seenFrame)
        {
            seenFrame = true;
            return;
        }
        Flags &= ~ImGuiWindowFlags.NoFocusOnAppearing;
        restoredWithoutFocus = false;
    }

    public override void OnOpen() => Remember(true);

    public override void OnClose() => Remember(false);

    private void Remember(bool open)
    {
        var cfg = plugin.Configuration;
        if (cfg.MainWindowOpen == open) return;
        cfg.MainWindowOpen = open;
        plugin.SaveConfig();
    }

    public override void PreDraw() => Theme.Push();

    public override void PostDraw() => Theme.Pop();

    public override void Draw()
    {
        DrawHeader();
        criticalMissing = DrawMissingPlugins();

        // ImGui remembers a tab bar's order for the whole game session (across plugin reloads), so the
        // ID includes the order: changing it in code then gives a fresh tab bar instead of the old order.
        using var bar = ImRaii.TabBar(tabBarId, ImGuiTabBarFlags.FittingPolicyScroll);
        if (!bar) return;

        foreach (var tab in tabs)
        {
            var flags = requestedTab == tab ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None;
            using var item = ImRaii.TabItem(tab.Title, flags);
            if (!item) continue;

            // Until the game data is read (a few seconds after loading), the tabs wait: drawing them reads the same
            // game data sheets the background reading is building, and that would hold the game's frame up.
            ImGui.Spacing();
            if (!plugin.GameDataReady)
            {
                ImGui.TextDisabled("Reading game data (vendors, items, collectables)...");
                ImGui.TextDisabled("This takes a few seconds after Automator loads.");
                continue;
            }

            // The tab body fills what's left of the window and gets a scroll bar only if it needs one.
            // While Automator is disabled it is still shown, but nothing in it can be used.
            var started = System.Diagnostics.Stopwatch.GetTimestamp();
            // Without the required plugins only the Plugins and About tabs can be used.
            // A run already going stays controllable (Pause, Stop) even if one of them unloads mid-run.
            var locked = criticalMissing && !plugin.Controller.IsActive && tab is not (PluginsTab or AboutTab);
            if (locked)
            {
                ImGui.TextColored(Theme.Danger, "Install and enable the required plugins (MappingTheRealm and Lifestream) on the Plugins tab first.");
                ImGui.Spacing();
            }
            using (ImRaii.Disabled(!plugin.IsEnabled || locked))
                Layout.ScrollRegion($"##body{tab.Title}", tab.Draw);
            var ms = System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            if (ms > 250) Plugin.Log.Warning("The {Tab} tab took {Ms:0} ms to draw", tab.Title, ms);
        }
        requestedTab = null;
    }

    /// <summary>A red bar under the header while a required plugin (MappingTheRealm, Lifestream) isn't installed and loaded.</summary>
    private bool DrawMissingPlugins()
    {
        var missing = plugin.Dependencies.MissingRequired;
        if (missing.Count == 0) return false;
        var names = string.Join(", ", missing.Select(d => d.DisplayName));
        var w = ImGui.GetContentRegionAvail().X;
        var h = ImGui.GetFrameHeight() + 4f * ImGuiHelpers.GlobalScale;
        var pos = ImGui.GetCursorScreenPos();
        var dl = ImGui.GetWindowDrawList();
        dl.AddRectFilled(pos, pos + new Vector2(w, h), ImGui.GetColorU32(Theme.WithAlpha(Theme.Danger, 0.22f)), 4f * ImGuiHelpers.GlobalScale);
        dl.AddRect(pos, pos + new Vector2(w, h), ImGui.GetColorU32(Theme.Danger), 4f * ImGuiHelpers.GlobalScale);
        if (ImGui.InvisibleButton("##missingPlugins", new Vector2(w, h)))
            OpenTab(tabs.First(t => t is PluginsTab));
        if (ImGui.IsItemHovered())
        {
            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            ImGui.SetTooltip($"Not installed or not enabled: {names}.\nAutomator travels and walks to NPCs with them: everything but the Plugins and About tabs is locked until they're in. Click to open the Plugins tab.");
        }
        var text = $"Critical Plugins Are Missing: {names}";
        var size = ImGui.CalcTextSize(text);
        dl.AddText(pos + new Vector2(8f * ImGuiHelpers.GlobalScale, (h - size.Y) / 2f), ImGui.GetColorU32(Theme.Danger), text);
        ImGui.Spacing();
        return true;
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
        var status = !enabled ? "· runs, listeners and commands are off"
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

using Automator.UI;
using Dalamud.Bindings.ImGui;

namespace Automator.Windows.Tabs;

public sealed class SettingsTab : ITab
{
    private readonly Plugin plugin;

    public SettingsTab(Plugin plugin) => this.plugin = plugin;

    public string Title => "Settings";

    public void Draw()
    {
        Layout.Panes("settings",
            new Pane("Floating window", DrawFloating, 280f),
            new Pane("General", DrawGeneral, 280f));
    }

    private void DrawFloating()
    {
        var cfg = plugin.Configuration;

        var show = cfg.ShowFloatingWindow;
        if (ImGui.Checkbox("Show floating window", ref show))
            plugin.SetFloatingWindowVisible(show);
        Widgets.HelpMarker("The small Start / Pause / Stop window. Its close button unticks this; /automator float toggles it too.");

        var locked = cfg.LockFloatingWindow;
        if (ImGui.Checkbox("Lock position", ref locked))
        {
            cfg.LockFloatingWindow = locked;
            plugin.SaveConfig();
        }
        Widgets.HelpMarker("Stops the floating window from being dragged.");
    }

    private void DrawGeneral()
    {
        var cfg = plugin.Configuration;

        var chat = cfg.ChatNotifications;
        if (ImGui.Checkbox("Chat messages on start, pause and stop", ref chat))
        {
            cfg.ChatNotifications = chat;
            plugin.SaveConfig();
        }
    }
}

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
            new Pane("Floating window", DrawFloating, 260f),
            new Pane("General", DrawGeneral, 260f),
            new Pane("AutoRetainer", DrawAutoRetainer, 300f));
    }

    private void DrawAutoRetainer()
    {
        var cfg = plugin.Configuration;
        var ar = plugin.AutoRetainer;

        var on = cfg.AutoRetainerIntegration;
        if (ImGui.Checkbox("Enable AutoRetainer integration", ref on))
        {
            cfg.AutoRetainerIntegration = on;
            plugin.SaveConfig();
            ar.Apply();
        }
        Widgets.HelpMarker(
            "While an automation is running and AutoRetainer reports this character's retainers or deployables " +
            "(submarines, airships) ready: Automator pauses, waits until the character is free (out of combat, " +
            "not in a duty or cutscene, standing still), turns on AutoRetainer's single-character multi mode, " +
            "waits for AutoRetainer to finish everything, then resumes. Multi mode stays on this character: it " +
            "doesn't log in to other characters.");

        var loaded = ar.AutoRetainerLoaded;
        ImGui.TextColored(loaded ? Theme.Success : Theme.Orange, loaded ? "AutoRetainer is installed" : "AutoRetainer isn't installed or enabled");
        ImGui.PushTextWrapPos(0);
        ImGui.TextDisabled(ar.Status);
        ImGui.PopTextWrapPos();
    }

    private void DrawFloating()
    {
        var cfg = plugin.Configuration;

        var show = cfg.ShowFloatingWindow;
        if (ImGui.Checkbox("Show floating window", ref show))
            plugin.SetFloatingWindowVisible(show);
        Widgets.HelpMarker("The small Start / Pause / Stop window. Its close button unticks this.");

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

using Automator.UI;
using Dalamud.Bindings.ImGui;

namespace Automator.Windows.Tabs;

public sealed class AboutTab : ITab
{
    private readonly Plugin plugin;

    public AboutTab(Plugin plugin) => this.plugin = plugin;

    public string Title => "About";

    public void Draw()
    {
        Layout.Panes("about",
            new Pane("Automator", DrawAbout, 260f),
            new Pane("Commands", DrawCommands, 300f));
    }

    private void DrawAbout()
    {
        Widgets.KeyValue("Version", plugin.Version);
        Widgets.KeyValue("Author", "darkendvoid");
        ImGui.Spacing();
        ImGui.PushTextWrapPos(0);
        ImGui.TextUnformatted("A home for in-game automations. Pick one on the Dashboard and run it from there or from the floating window.");
        ImGui.PopTextWrapPos();
    }

    private static void DrawCommands()
    {
        Command("/automator", "Open this window");
        Command("/automator start", "Start, or resume when paused");
        Command("/automator pause", "Pause, or resume when paused");
        Command("/automator stop", "Stop");
        Command("/automator on", "Enable Automator");
        Command("/automator off", "Disable Automator");
    }

    private static void Command(string cmd, string what)
    {
        ImGui.TextColored(Theme.Accent, cmd);
        ImGui.SameLine();
        ImGui.TextDisabled(what);
    }
}

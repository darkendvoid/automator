using System.Numerics;
using Automator.Core;
using Automator.UI;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;

namespace Automator.Windows.Tabs;

/// <summary>What's running, the controls, and the activity log.</summary>
public sealed class DashboardTab : ITab
{
    private readonly Plugin plugin;
    private int seenRevision = -1;
    private bool followLog = true;

    public DashboardTab(Plugin plugin) => this.plugin = plugin;

    public string Title => "Dashboard";

    public void Draw()
    {
        Layout.Panes("dash",
            new Pane("Status", DrawStatus, 260f),
            new Pane("Activity", DrawActivity, 340f));
    }

    private void DrawStatus()
    {
        var c = plugin.Controller;

        Widgets.StatusDot(Widgets.StateColor(c.State), pulse: c.IsRunning);
        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(Widgets.StateColor(c.State), Widgets.StateLabel(c.State));

        ImGui.PushTextWrapPos(0);
        ImGui.TextDisabled(c.Status);
        ImGui.PopTextWrapPos();
        ImGui.Spacing();

        Widgets.KeyValue("Automation", c.Selected?.Name ?? "None");
        if (plugin.Runner.Round > 0)
            Widgets.KeyValue("Round", plugin.Runner.Round.ToString());
        Widgets.KeyValue("Elapsed", Widgets.FormatElapsed(c.Elapsed));
        Widgets.KeyValue("Started", c.StartedAt?.ToString("HH:mm:ss") ?? "-");

        ImGui.Spacing();
        ControlButtons.Draw(c, 34f * ImGuiHelpers.GlobalScale);

        ImGui.Spacing();
        ImGui.PushTextWrapPos(0);
        ImGui.TextDisabled("Start runs the sequence on the Automate tab, over and over until you stop it.");
        ImGui.PopTextWrapPos();
    }

    private void DrawActivity()
    {
        var log = plugin.Controller.Activity;

        ImGui.Checkbox("Follow", ref followLog);
        ImGui.SameLine(ImGui.GetContentRegionAvail().X - 60f * ImGuiHelpers.GlobalScale + ImGui.GetCursorPosX());
        if (ImGui.Button("Clear", new Vector2(60f * ImGuiHelpers.GlobalScale, 0)))
            log.Clear();

        // Fill the pane when panes sit side by side; a fixed height when they are stacked.
        var height = Layout.PaneFillsHeight ? -1f : 220f * ImGuiHelpers.GlobalScale;
        using var region = ImRaii.Child("##log", new Vector2(0, height), false, ImGuiWindowFlags.HorizontalScrollbar);
        if (!region) return;

        if (log.Entries.Count == 0)
            ImGui.TextDisabled("Nothing yet. Press Start to begin.");

        foreach (var e in log.Entries)
        {
            ImGui.TextDisabled(e.Time.ToString("HH:mm:ss"));
            ImGui.SameLine();
            ImGui.TextColored(Widgets.LevelColor(e.Level), e.Message);
        }

        if (followLog && seenRevision != log.Revision)
            ImGui.SetScrollHereY(1f);
        seenRevision = log.Revision;
    }
}

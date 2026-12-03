using System.Numerics;
using Automator.Core;
using Automator.UI;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;

namespace Automator.Windows;

/// <summary>Start / Pause (Resume) / Stop in one row that fills the available width.</summary>
public static class ControlButtons
{
    public static void Draw(AutomationController c, float height)
    {
        var spacing = ImGui.GetStyle().ItemSpacing.X;
        var w = (ImGui.GetContentRegionAvail().X - spacing * 2) / 3f;
        var size = new Vector2(w, height);

        var blocked = c.IsActive ? null : c.StartBlocker();
        using (ImRaii.Disabled(c.IsActive || blocked != null))
        {
            if (Widgets.IconLabelButton(FontAwesomeIcon.Play, "Start##ctlStart", size, ButtonKind.Accent))
                c.StartByUser();
        }
        Tooltip(c.IsActive ? "Already running." : blocked != null ? $"Can't start: {blocked}." : "Start the selected sequence.");

        ImGui.SameLine();
        using (ImRaii.Disabled(!c.IsActive || c.IsHeld))
        {
            var clicked = c.IsPaused
                ? Widgets.IconLabelButton(FontAwesomeIcon.Play, "Resume##ctlPause", size, ButtonKind.Accent)
                : Widgets.IconLabelButton(FontAwesomeIcon.Pause, "Pause##ctlPause", size);
            if (clicked) c.TogglePause();
        }
        Tooltip(!c.IsActive ? "Only while running."
            : c.IsHeld ? $"{c.HoldReason}.\nIt resumes by itself when that's done; Stop still works."
            : c.IsPaused ? "Carry on from where it paused." : "Hold where it is; Resume carries on.");

        ImGui.SameLine();
        using (ImRaii.Disabled(!c.IsActive))
        {
            if (Widgets.IconLabelButton(FontAwesomeIcon.Stop, "Stop##ctlStop", size, ButtonKind.Danger))
                c.Stop();
        }
        Tooltip(!c.IsActive ? "Nothing is running." : "Stop and reset.");
    }

    private static void Tooltip(string text)
    {
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(text);
    }
}

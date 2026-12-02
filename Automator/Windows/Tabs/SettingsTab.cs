using System;
using Automator.Core.Sequencing.Run;
using Automator.Integrations.Lifestream;
using Automator.UI;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;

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

        var logout = cfg.LogoutOnError;
        if (ImGui.Checkbox("Log out on error", ref logout))
        {
            cfg.LogoutOnError = logout;
            plugin.SaveConfig();
        }
        Widgets.HelpMarker(
            "When a run stops because of an error (a step that can't go on, a teleport that failed " +
            $"{TravelStepRun.MaxTries} times, a loop spinning without doing anything), stop moving, close " +
            "crafting and gathering windows and log out to the title screen. Not when you stop it yourself, " +
            "and not when it refuses to start.");

        ImGui.Spacing();
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("Wait for timed nodes up to");
        ImGui.SameLine();
        ImGui.SetNextItemWidth(90f * ImGuiHelpers.GlobalScale);
        var wait = cfg.MaxTimedWaitMinutes;
        if (ImGui.InputInt("min##timedWait", ref wait, 15, 60))
        {
            cfg.MaxTimedWaitMinutes = Math.Clamp(wait, 0, 24 * 60);
            plugin.SaveConfig();
        }
        Widgets.HelpMarker(
            "Gather: when everything still needed on the list is on timed nodes or fish that are down, GatherBuddy " +
            "Reborn waits. Automator asks it when the next of them comes up and waits for that, as long as it's no " +
            "further off than this; otherwise the step ends with a warning and the sequence goes on. An Eorzean day " +
            "is 70 minutes, so 90 covers any timed mining or botany node; rare fish can be hours away.\n" +
            "If nothing still needed is timed (GatherBuddy Reborn is waiting for some other reason), the step " +
            "moves on after 15 minutes. Retainers still get sent out while it waits, with the AutoRetainer option on.");

        ImGui.Spacing();
        var teleport = cfg.TeleportBeforeCrafting;
        if (ImGui.Checkbox("Teleport Prior To Crafting", ref teleport))
        {
            cfg.TeleportBeforeCrafting = teleport;
            plugin.SaveConfig();
        }
        Widgets.HelpMarker(
            "Before each Craft step, travel there with Lifestream and wait until the character has arrived, " +
            "then start the Artisan list. Nothing happens if the character is already there.\n" +
            "Before each try, crafting and gathering windows are closed and movement is stopped. If it fails " +
            $"{TravelStepRun.MaxTries} times the run stops with an error.\n" +
            "FC Workshop: Lifestream's \"/li ws\" (the Free Company house, then into the workshop).\n" +
            "FC House: the house itself, not its workshop: \"/li ws\" to the workshop, then out through the " +
            "workshop exit into the house.");

        using (ImRaii.Disabled(!cfg.TeleportBeforeCrafting))
        {
            ImGui.SetNextItemWidth(Math.Min(220f * ImGuiHelpers.GlobalScale, ImGui.GetContentRegionAvail().X));
            using var combo = ImRaii.Combo("##teleportTo", DestinationText.Name(cfg.TeleportBeforeCraftingTo));
            if (combo)
            {
                foreach (var t in Enum.GetValues<Destination>())
                {
                    if (!ImGui.Selectable(DestinationText.Name(t), cfg.TeleportBeforeCraftingTo == t)) continue;
                    cfg.TeleportBeforeCraftingTo = t;
                    plugin.SaveConfig();
                }
            }
        }
        if (cfg.TeleportBeforeCrafting && !plugin.Dependencies.IsLoaded(LifestreamIpc.InternalName))
            ImGui.TextColored(Theme.Orange, "Needs Lifestream (Plugins tab)");

        ImGui.Spacing();
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("Retainer Location");
        Widgets.HelpMarker(
            "Where the Sell step sells from: it travels there with Lifestream, walks to the nearest summoning " +
            "bell with vnavmesh and sells through your retainers.\n" +
            "FC Workshop: Lifestream's \"/li ws\" (the Free Company house, then into the workshop).\n" +
            "FC House: the house itself, not its workshop: \"/li ws\" to the workshop, then out through the " +
            "workshop exit into the house.");
        ImGui.SetNextItemWidth(Math.Min(220f * ImGuiHelpers.GlobalScale, ImGui.GetContentRegionAvail().X));
        using (var combo = ImRaii.Combo("##retainerLocation", DestinationText.Name(cfg.RetainerLocation)))
        {
            if (combo)
            {
                foreach (var d in Enum.GetValues<Destination>())
                {
                    if (!ImGui.Selectable(DestinationText.Name(d), cfg.RetainerLocation == d)) continue;
                    cfg.RetainerLocation = d;
                    plugin.SaveConfig();
                }
            }
        }
    }
}

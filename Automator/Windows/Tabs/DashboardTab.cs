using System.Numerics;
using System;
using System.Collections.Generic;
using System.Linq;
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
    private const string ConfirmPopup = "Unsaved changes##dashConfirm";

    private readonly Plugin plugin;
    private int seenRevision = -1;
    private string? loadAfterConfirm;

    public DashboardTab(Plugin plugin) => this.plugin = plugin;

    public string Title => "Dashboard";

    public void Draw()
    {
        Layout.Panes("dash",
            new Pane("Status", DrawStatus, 260f),
            new Pane("Activity", DrawActivity, 340f, "Clear##activityClear", () => plugin.Controller.Activity.Clear()));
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

        Widgets.KeyValue(c.IsActive ? "Running" : "Last run", c.Selected?.Name ?? "None");
        if (plugin.Runner.Round > 0)
            Widgets.KeyValue("Round", plugin.Runner.Round.ToString());
        Widgets.KeyValue("Elapsed", Widgets.FormatElapsed(c.Elapsed));
        Widgets.KeyValue("Started", c.StartedAt?.ToString("HH:mm:ss") ?? "-");

        ImGui.Spacing();
        ControlButtons.Draw(c, 34f * ImGuiHelpers.GlobalScale);

        ImGui.Spacing();
        using (ImRaii.Disabled(c.IsActive))
            DrawChoices();
        if (c.IsActive && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip("Stop to switch.");
        DrawConfirmPopup();

        ImGui.Spacing();
        ImGui.PushTextWrapPos(0);
        ImGui.TextDisabled("Start runs the chosen sequence over and over until you stop it. Choosing one here also " +
                           "loads it onto the Automate tab. Each step picks its own list there.");
        ImGui.PopTextWrapPos();

        DrawStats();
    }

    /// <summary>What the run (or the last one) has done: sequence runs, spending, listings, withdrawals.</summary>
    private void DrawStats()
    {
        var c = plugin.Controller;
        var s = c.Stats;
        ImGui.Spacing();
        Widgets.SectionHeader(c.IsActive ? "This run" : "Last run");
        if (s.IsEmpty)
        {
            ImGui.TextDisabled(c.IsActive ? "Nothing done yet." : "Figures appear here once a run starts.");
            return;
        }

        if (s.SequenceRuns.Count > 0)
        {
            Subheading("Sequence runs");
            foreach (var r in s.SequenceRuns)
            {
                var text = $"{r.Completed:N0}";
                if (r.WithWarnings > 0) text += $" ({r.WithWarnings:N0} with warnings)";
                if (s.CurrentPass == r.Name) text += c.IsActive ? " + running" : " + stopped";
                Widgets.KeyValue(r.Name, text, r.WithWarnings > 0 ? Theme.Warning : null);
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("Passes finished: run to the end of the sequence (or its Run Sequence, Stop or Log Out " +
                                     "step). \"With warnings\": a step in the pass ended with a warning (a crafting list " +
                                     "cancelled, something not bought); the Activity log says which.");
            }
        }

        var gilSpent = s.Spent.GetValueOrDefault(RunStats.Gil);
        if (gilSpent > 0 || s.Withdrawals > 0 || s.GilFromNpcSales > 0)
        {
            Subheading("Gil");
            if (s.GilFromNpcSales > 0)
            {
                Widgets.KeyValue("NPC sales", $"{s.GilFromNpcSales:N0}", Theme.Success);
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("Gil your retainers made selling items to a vendor. It goes to the retainer, " +
                                     "not to you, until a Withdraw Gil step takes it.");
            }
            if (gilSpent > 0) Widgets.KeyValue("Spent", $"{gilSpent:N0}", Theme.Danger);
            if (s.Withdrawals > 0)
                Widgets.KeyValue($"Withdrawn from retainers ({s.Withdrawals:N0}×)", $"{s.GilWithdrawn:N0}", Theme.Success);
            var total = s.GilFromNpcSales + s.GilWithdrawn - gilSpent;
            Widgets.KeyValue("Total", $"{(total > 0 ? "+" : "")}{total:N0}",
                total > 0 ? Theme.Success : total < 0 ? Theme.Danger : null);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("NPC sales plus withdrawn from retainers, minus spent.");
        }

        var currencies = s.Spent.Keys.Concat(s.Earned.Keys).Where(k => k != RunStats.Gil).Distinct().ToList();
        if (currencies.Count > 0)
        {
            Subheading("Scrips and seals");
            foreach (var cur in currencies)
            {
                var spent = s.Spent.GetValueOrDefault(cur);
                var earned = s.Earned.GetValueOrDefault(cur);
                var parts = new List<string>();
                if (earned > 0) parts.Add($"+{earned:N0}");
                if (spent > 0) parts.Add($"-{spent:N0}");
                Widgets.KeyValue(cur, string.Join("  ", parts));
                if (ImGui.IsItemHovered()) ImGui.SetTooltip($"{cur}: earned {earned:N0}, spent {spent:N0}");
            }
            if (s.CollectablesTurnedIn > 0) Widgets.KeyValue("Collectables turned in", $"{s.CollectablesTurnedIn:N0}");
        }

        if (s.Listed.Count > 0)
        {
            Subheading("Listed on the market");
            foreach (var (item, (listings, items, value)) in s.Listed)
            {
                Widgets.KeyValue(item, $"{items:N0}");
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip($"{listings:N0} listing{(listings == 1 ? "" : "s")}, {value:N0} gil at the asking price");
            }
            if (s.Listed.Count > 1 || s.Listed.Values.Any(v => v.Value > 0))
                Widgets.KeyValue("Asking price, all", $"{s.Listed.Values.Sum(v => v.Value):N0} gil", Theme.TextDim);
        }

        Group("Bought", s.Bought.Select(b => (b.Key, $"{b.Value:N0}")));
        Group("Sold to vendors", s.SoldToVendor.Select(v => (v.Key, $"{v.Value:N0}×")));
        Group("Crafting lists done", s.Crafted.Select(v => (v.Key, $"{v.Value:N0}×")));
        Group("Gathering lists done", s.Gathered.Select(v => (v.Key, $"{v.Value:N0}×")));
        Group("SND scripts run", s.Scripts.Select(v => (v.Key, $"{v.Value:N0}×")));
    }

    private static void Group(string heading, IEnumerable<(string Key, string Value)> rows)
    {
        var list = rows.ToList();
        if (list.Count == 0) return;
        Subheading(heading);
        foreach (var (key, value) in list) Widgets.KeyValue(key, value);
    }

    private static void Subheading(string text)
    {
        ImGui.Spacing();
        ImGui.TextColored(Theme.Accent, text);
    }

    /// <summary>The saved sequence a run uses.</summary>
    private void DrawChoices()
    {
        var scale = ImGuiHelpers.GlobalScale;
        // SameLine measures from the window's edge: the label's start, its width, then a gap.
        var labelW = ImGui.GetCursorPosX() + ImGui.CalcTextSize("Sequence").X + ImGui.GetStyle().ItemSpacing.X * 2;

        Label("Sequence", labelW);
        ImGui.SetNextItemWidth(-1);
        var cfg = plugin.Configuration;
        var dirty = plugin.SequenceDirty;
        var current = cfg.SequenceName is { } name ? dirty ? $"{name} (unsaved changes)" : name : "New sequence (not saved)";
        using (var combo = ImRaii.Combo("##dashSequence", current))
        {
            if (combo)
            {
                var names = plugin.Sequences.Names;
                if (names.Count == 0) ImGui.TextDisabled("Nothing saved yet (Automate tab).");
                foreach (var n in names)
                {
                    if (!ImGui.Selectable(n, n == cfg.SequenceName) || (n == cfg.SequenceName && !dirty)) continue;
                    if (dirty) loadAfterConfirm = n;
                    else plugin.LoadSequence(n);
                }
            }
        }
    }

    private static void Label(string text, float width)
    {
        ImGui.AlignTextToFramePadding();
        ImGui.TextDisabled(text);
        ImGui.SameLine(width);
    }

    private void DrawConfirmPopup()
    {
        if (loadAfterConfirm != null && !ImGui.IsPopupOpen(ConfirmPopup))
            ImGui.OpenPopup(ConfirmPopup);

        ImGui.SetNextWindowSize(new Vector2(400 * ImGuiHelpers.GlobalScale, 0));
        using var popup = ImRaii.PopupModal(ConfirmPopup, ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoMove);
        if (!popup) return;
        // Modals inherit the disabled state they were opened in; a run starting (or a plugin unloading) while one
        // is open would leave its buttons greyed out and the modal stuck.
        using var enabled = ImRaii.Enabled();

        var current = plugin.Configuration.SequenceName is { } n ? $"\"{n}\"" : "the new sequence";
        ImGui.PushTextWrapPos(0);
        ImGui.TextUnformatted($"Load \"{loadAfterConfirm}\"? Your unsaved changes to {current} on the Automate tab will be lost.");
        ImGui.PopTextWrapPos();
        ImGui.Spacing();

        var w = (ImGui.GetContentRegionAvail().X - ImGui.GetStyle().ItemSpacing.X) / 2f;
        if (Widgets.DangerButton("Discard changes", new Vector2(w, 0)))
        {
            if (loadAfterConfirm != null && !plugin.Controller.IsActive) plugin.LoadSequence(loadAfterConfirm);
            loadAfterConfirm = null;
            ImGui.CloseCurrentPopup();
        }
        ImGui.SameLine();
        if (ImGui.Button("Cancel", new Vector2(w, 0)))
        {
            loadAfterConfirm = null;
            ImGui.CloseCurrentPopup();
        }
    }

    private void DrawActivity()
    {
        var log = plugin.Controller.Activity;

        // Fill the pane when panes sit side by side; a fixed height when they are stacked.
        var height = Layout.PaneFillsHeight ? -1f : 220f * ImGuiHelpers.GlobalScale;
        // Up and down only: long lines wrap to the pane's width.
        using var region = ImRaii.Child("##log", new Vector2(0, height), false);
        if (!region) return;

        // Follows new lines until the user scrolls up to read; scrolling back to the bottom follows again. Only the
        // user's scrolling changes it: lines rewrapping taller when the pane narrows doesn't stop following.
        var scrollY = ImGui.GetScrollY();
        var atBottom = scrollY >= ImGui.GetScrollMaxY() - 2f;
        // At the bottom first: a pane growing wider clamps the scroll down, which isn't the user scrolling up.
        if (atBottom) follow = true;
        else if ((ImGui.IsWindowHovered() || ImGui.IsWindowFocused()) && scrollY < lastScrollY - 1f) follow = false;

        // Lines trimmed off the top while reading: scroll up by their height, so the text being read stays put.
        if (!follow && log.Dropped > heightsFrom)
        {
            var gone = 0f;
            for (var n = heightsFrom; n < log.Dropped && n - heightsFrom < heights.Count; n++) gone += heights[(int)(n - heightsFrom)];
            if (gone > 0)
            {
                scrollY = Math.Max(0, scrollY - gone);
                ImGui.SetScrollY(scrollY);
            }
        }

        if (log.Entries.Count == 0)
            ImGui.TextDisabled("Nothing yet. Press Start to begin.");

        // Each line's height from the last frame, so lines out of view take their space without being drawn (with
        // 500 wrapped lines that's most of them). A different width rewraps everything, so all are drawn then.
        var width = ImGui.GetContentRegionAvail().X;
        var known = Math.Abs(width - heightsWidth) < 0.5f;
        var viewTop = scrollY;
        var viewBottom = scrollY + ImGui.GetWindowHeight();
        var spacing = ImGui.GetStyle().ItemSpacing.Y;
        var fresh = new List<float>(log.Entries.Count);

        // A wrapped message is drawn as one block from where it starts, so its later lines line up under its first
        // line rather than under the time.
        ImGui.PushTextWrapPos(0);
        for (var i = 0; i < log.Entries.Count; i++)
        {
            var e = log.Entries[i];
            var top = ImGui.GetCursorPosY();
            var old = log.Dropped + i - heightsFrom;
            if (known && old >= 0 && old < heights.Count && heights[(int)old] is var h and > 0
                && (top + h < viewTop || top > viewBottom))
            {
                ImGui.Dummy(new Vector2(1, Math.Max(0, h - spacing)));
            }
            else
            {
                ImGui.TextDisabled(e.Time.ToString("HH:mm:ss"));
                ImGui.SameLine();
                ImGui.TextColored(Widgets.LevelColor(e.Level), e.Message);
            }
            fresh.Add(ImGui.GetCursorPosY() - top);
        }
        ImGui.PopTextWrapPos();
        heights = fresh;
        heightsFrom = log.Dropped;
        heightsWidth = width;

        // Following: back to the bottom for a new line, or when lines rewrapped taller pushed it off.
        if (follow && (seenRevision != log.Revision || !atBottom))
            ImGui.SetScrollHereY(1f);
        seenRevision = log.Revision;
        lastScrollY = ImGui.GetScrollY();
    }

    private bool follow = true;
    private float lastScrollY;
    private List<float> heights = new();
    private long heightsFrom;
    private float heightsWidth;
}

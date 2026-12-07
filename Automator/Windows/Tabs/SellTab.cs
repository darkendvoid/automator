using System;
using System.Linq;
using System.Numerics;
using Automator.Core.Selling;
using Automator.Core.Lists;
using Automator.Core.Sequencing;
using Automator.Core.Sequencing.Run;
using Automator.UI;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;

namespace Automator.Windows.Tabs;

/// <summary>
/// The Sell list: items to sell to a vendor (through a retainer) or to list on the market, used by the
/// Sell action. "Sell now" runs it once.
/// </summary>
public sealed class SellTab : ITab
{
    private readonly Plugin plugin;
    private readonly RowReorder reorder = new();
    private readonly ListBar<SellListData> lists;

    public SellTab(Plugin plugin)
    {
        this.plugin = plugin;
        lists = new ListBar<SellListData>(plugin.SellLists, "sell", m => plugin.Controller.Activity.Add(Core.LogLevel.Info, m),
            () => plugin.Controller.IsActive);
    }

    public string Title => "Sell";

    private Configuration Config => plugin.Configuration;

    public void Draw()
    {
        var running = plugin.Controller.IsActive;
        lists.Draw();
        ImGui.Spacing();
        DrawToolbar(running);
        if (running)
            ImGui.TextColored(Theme.Accent, "Running: changes here are used the next time a step uses this Sell list (the step running now keeps the list it started with).");
        ImGui.Spacing();
        DrawTable();
    }

    private void DrawToolbar(bool running)
    {
        if (Widgets.IconLabelButton(FontAwesomeIcon.Plus, "Add item", new Vector2(0, 0)))
        {
            plugin.SellLists.Active.Items.Add(new SellEntry());
            plugin.SaveConfig();
        }
        ImGui.SameLine();
        var canSell = plugin.SellLists.Active.Items.Any(e => e.ItemId != 0) && plugin.IsEnabled && !running;
        using (ImRaii.Disabled(!canSell))
        {
            if (Widgets.IconLabelButton(FontAwesomeIcon.Coins, "Sell now", new Vector2(0, 0), ButtonKind.Accent))
                plugin.Runner.RunOnce(plugin.Controller, SequenceNode.NewStep("sell"));
        }
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(running ? "A run is going: stop it first to run this on its own." : "Run the Sell action once, now. The Sell step in a sequence does the same each time it runs.");

        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        ImGui.TextDisabled($"Sells at a bell at the Retainer Location For Buy/Sell: {DestinationText.Name(Config.RetainerLocation, Config.RetainerCity)} (Settings → Retainers)");
        Widgets.HelpMarker(
            "NPC items are sold to a vendor through your first retainer (\"Have Retainer Sell Items\"), every " +
            "one in your bags. Then each Market item is put up for sale once, Amount at Price each, on the first " +
            $"retainer with a free market slot (of {RetainerScreens.MarketSlots}); when a retainer is full it moves " +
            "on to the next. A Market item is only listed when one stack in your bags holds at least Amount.");
    }

    private void DrawTable()
    {
        var scale = ImGuiHelpers.GlobalScale;
        var list = plugin.SellLists.Active.Items;
        if (list.Count == 0)
        {
            ImGui.TextDisabled("Nothing to sell yet. Add an item to start the list.");
            return;
        }

        const ImGuiTableFlags flags = ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.BordersOuter
                                      | ImGuiTableFlags.ScrollY | ImGuiTableFlags.SizingFixedFit | ImGuiTableFlags.PadOuterX;
        using var table = ImRaii.Table("##sellList", 8, flags, new Vector2(0, ImGui.GetContentRegionAvail().Y));
        if (!table) return;

        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableSetupColumn("", ImGuiTableColumnFlags.WidthFixed, ImGui.GetFrameHeight());
        ImGui.TableSetupColumn("Item", ImGuiTableColumnFlags.WidthStretch);
        ImGui.TableSetupColumn("Item ID", ImGuiTableColumnFlags.WidthFixed, 64f * scale);
        ImGui.TableSetupColumn("Sell to", ImGuiTableColumnFlags.WidthFixed, 96f * scale);
        ImGui.TableSetupColumn("Amount", ImGuiTableColumnFlags.WidthFixed, 120f * scale);
        ImGui.TableSetupColumn("Price (each)", ImGuiTableColumnFlags.WidthFixed, 150f * scale);
        ImGui.TableSetupColumn("In bags", ImGuiTableColumnFlags.WidthFixed, 60f * scale);
        ImGui.TableSetupColumn("", ImGuiTableColumnFlags.WidthFixed, ImGui.GetFrameHeight());
        ImGui.TableHeadersRow();

        int? remove = null;
        for (var i = 0; i < list.Count; i++)
        {
            var e = list[i];
            using var id = ImRaii.PushId(e.Id.ToString());
            ImGui.TableNextRow();
            if (reorder.IsDragging(e.Id))
                ImGui.TableSetBgColor(ImGuiTableBgTarget.RowBg1, ImGui.GetColorU32(Theme.WithAlpha(Theme.Accent, 0.18f)));

            ImGui.TableNextColumn();
            reorder.Grip(i, e.Id);

            ImGui.TableNextColumn();
            if (ItemPicker.Draw("##item", plugin.Items, e.ItemId, e.ItemName, ImGui.GetContentRegionAvail().X, out var picked))
            {
                e.ItemId = picked.Id;
                e.ItemName = picked.Name;
                plugin.SaveConfig();
            }

            ImGui.TableNextColumn();
            ImGui.AlignTextToFramePadding();
            if (e.ItemId == 0) ImGui.TextDisabled("-");
            else ImGui.TextUnformatted(e.ItemId.ToString());

            ImGui.TableNextColumn();
            ImGui.SetNextItemWidth(-1);
            using (var combo = ImRaii.Combo("##target", SellTargetText.Name(e.Target)))
            {
                if (combo)
                {
                    foreach (var t in Enum.GetValues<SellTarget>())
                    {
                        if (!ImGui.Selectable(SellTargetText.Name(t), e.Target == t)) continue;
                        e.Target = t;
                        plugin.SaveConfig();
                    }
                }
            }

            ImGui.TableNextColumn();
            if (e.Target == SellTarget.Market)
            {
                ImGui.SetNextItemWidth(-1);
                var amount = e.Amount;
                if (ImGui.InputInt("##amount", ref amount, 1, 10))
                {
                    e.Amount = Math.Clamp(amount, 1, 9999);
                    plugin.SaveConfigSoon();
                }
            }
            else
            {
                ImGui.AlignTextToFramePadding();
                ImGui.TextDisabled("all");
            }

            ImGui.TableNextColumn();
            if (e.Target == SellTarget.Market)
            {
                ImGui.SetNextItemWidth(-1);
                var price = e.Price;
                if (ImGui.InputInt("##price", ref price, 100, 10_000))
                {
                    e.Price = Math.Clamp(price, 1, 999_999_999);
                    plugin.SaveConfigSoon();
                }
            }
            else
            {
                ImGui.AlignTextToFramePadding();
                ImGui.TextDisabled("vendor price");
            }

            ImGui.TableNextColumn();
            ImGui.AlignTextToFramePadding();
            if (e.ItemId == 0)
            {
                ImGui.TextDisabled("-");
            }
            else
            {
                var have = RetainerScreens.BagCount(e.ItemId);
                var enough = e.Target == SellTarget.Npc ? have > 0 : have >= e.Amount;
                ImGui.TextColored(enough ? Theme.Text : Theme.TextDim, have.ToString("N0"));
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip(e.Target == SellTarget.Market && !enough
                        ? $"Not enough to list {e.Amount:N0}: it won't be listed."
                        : "How many are in your bags.");
            }

            ImGui.TableNextColumn();
            using (ImRaii.PushFont(UiBuilder.IconFont))
            using (ImRaii.PushColor(ImGuiCol.Text, Theme.Danger))
            {
                if (ImGui.Button(FontAwesomeIcon.Times.ToIconString(), new Vector2(ImGui.GetFrameHeight())))
                    remove = i;
            }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Remove");
        }

        if (reorder.Apply(list, e => e.Id))
            plugin.SaveConfig();

        if (remove is { } r && !reorder.Dragging)
        {
            list.RemoveAt(r);
            plugin.SaveConfig();
        }
    }
}

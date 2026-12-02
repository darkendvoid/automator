using System;
using System.Linq;
using System.Numerics;
using Automator.Core.Buying;
using Automator.Core.Sequencing;
using Automator.UI;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;

namespace Automator.Windows.Tabs;

/// <summary>
/// The Buy list: items to keep topped up from NPC vendors, used by the Buy automation. "Buy now" runs it once.
/// </summary>
public sealed class BuyTab : ITab
{
    private readonly Plugin plugin;
    private readonly Func<uint, bool> buyable;

    public BuyTab(Plugin plugin)
    {
        this.plugin = plugin;
        buyable = id => plugin.Vendors.IsBuyable(id);
    }

    public string Title => "Buy";

    private Configuration Config => plugin.Configuration;

    public void Draw()
    {
        var running = plugin.Controller.IsActive;
        using (ImRaii.Disabled(running))
            DrawToolbar();
        if (running)
            ImGui.TextColored(Theme.Accent, "Running. Stop to change the Buy list.");
        if (!plugin.Vendors.IsReady)
            ImGui.TextDisabled("Reading the vendor list...");
        ImGui.Spacing();
        using (ImRaii.Disabled(running))
            DrawTable();
    }

    private void DrawToolbar()
    {
        if (Widgets.IconLabelButton(FontAwesomeIcon.Plus, "Add item", Vector2.Zero))
        {
            Config.BuyList.Add(new BuyEntry());
            plugin.SaveConfig();
        }
        ImGui.SameLine();
        var canBuy = Config.BuyList.Any(e => e.ItemId != 0) && plugin.IsEnabled && plugin.Vendors.IsReady;
        using (ImRaii.Disabled(!canBuy))
        {
            if (Widgets.IconLabelButton(FontAwesomeIcon.ShoppingCart, "Buy now", Vector2.Zero, ButtonKind.Accent))
                plugin.Runner.RunOnce(plugin.Controller, SequenceNode.NewStep("buy"));
        }
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip("Run the Buy automation once, now. The Buy step in a sequence does the same each time it runs.");

        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        ImGui.TextDisabled("Tops each item up to its amount from an NPC vendor");
        Widgets.HelpMarker(
            "Only items an NPC sells for gil can be picked. For each one, Buy buys only what's missing to reach " +
            "Amount.\n\nVendor: who to buy from.\n" +
            "  Auto: the FC house's staff (a junkmonger, say) if one of them sells it; otherwise a vendor in the " +
            "zone you're in; otherwise the vendor closest to an aetheryte or aethernet shard you've attuned to.\n" +
            "  FC House: into the FC house with Lifestream (it needs the path to the door set up there, as for " +
            "\"/li ws\"), then to whichever of the staff sells it.\n" +
            "  A named vendor: teleports to the attuned aetheryte nearest them, takes the aethernet to the " +
            "nearest shard if that's closer, then walks there with vnavmesh.\n\n" +
            "Each vendor is visited once, buying everything on the list that's going to them, 99 at a time.");
    }

    private void DrawTable()
    {
        var scale = ImGuiHelpers.GlobalScale;
        var list = Config.BuyList;
        if (list.Count == 0)
        {
            ImGui.TextDisabled("Nothing to buy yet. Add an item to start the list.");
            return;
        }

        const ImGuiTableFlags flags = ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.BordersOuter
                                      | ImGuiTableFlags.ScrollY | ImGuiTableFlags.SizingFixedFit | ImGuiTableFlags.PadOuterX;
        using var table = ImRaii.Table("##buyList", 7, flags, new Vector2(0, ImGui.GetContentRegionAvail().Y));
        if (!table) return;

        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableSetupColumn("Item", ImGuiTableColumnFlags.WidthStretch, 1f);
        ImGui.TableSetupColumn("Item ID", ImGuiTableColumnFlags.WidthFixed, 64f * scale);
        ImGui.TableSetupColumn("Vendor", ImGuiTableColumnFlags.WidthStretch, 1f);
        ImGui.TableSetupColumn("Amount", ImGuiTableColumnFlags.WidthFixed, 110f * scale);
        ImGui.TableSetupColumn("Price (each)", ImGuiTableColumnFlags.WidthFixed, 80f * scale);
        ImGui.TableSetupColumn("In bags", ImGuiTableColumnFlags.WidthFixed, 60f * scale);
        ImGui.TableSetupColumn("", ImGuiTableColumnFlags.WidthFixed, ImGui.GetFrameHeight());
        ImGui.TableHeadersRow();

        int? remove = null;
        for (var i = 0; i < list.Count; i++)
        {
            var e = list[i];
            var item = e.ItemId == 0 ? null : plugin.Vendors.Get(e.ItemId);
            using var id = ImRaii.PushId(e.Id.ToString());
            ImGui.TableNextRow();

            ImGui.TableNextColumn();
            if (ItemPicker.Draw("##item", plugin.Items, e.ItemId, e.ItemName, ImGui.GetContentRegionAvail().X, out var picked,
                    buyable, plugin.Vendors.IsReady ? "No item an NPC sells matches." : "Still reading the vendor list..."))
            {
                e.ItemId = picked.Id;
                e.ItemName = picked.Name;
                e.Vendor = BuyEntry.AutoVendor;
                plugin.SaveConfig();
            }

            ImGui.TableNextColumn();
            ImGui.AlignTextToFramePadding();
            if (e.ItemId == 0) ImGui.TextDisabled("-");
            else ImGui.TextUnformatted(e.ItemId.ToString());

            ImGui.TableNextColumn();
            DrawVendor(e, item);

            ImGui.TableNextColumn();
            ImGui.SetNextItemWidth(-1);
            var amount = e.Amount;
            if (ImGui.InputInt("##amount", ref amount, 1, 10))
            {
                e.Amount = Math.Clamp(amount, 1, 99_999);
                plugin.SaveConfig();
            }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Top up to this many: Buy only buys what's missing.");

            ImGui.TableNextColumn();
            ImGui.AlignTextToFramePadding();
            if (item == null) ImGui.TextDisabled("-");
            else ImGui.TextUnformatted($"{item.Price:N0}");

            ImGui.TableNextColumn();
            ImGui.AlignTextToFramePadding();
            if (e.ItemId == 0)
            {
                ImGui.TextDisabled("-");
            }
            else
            {
                var have = ShopScreens.Count(e.ItemId);
                var enough = have >= e.Amount;
                ImGui.TextColored(enough ? Theme.TextDim : Theme.Text, have.ToString("N0"));
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip(enough
                        ? "Already enough: nothing to buy."
                        : $"{e.Amount - have:N0} to buy ({(long)(e.Amount - have) * (item?.Price ?? 0):N0} gil).");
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

        if (remove is { } r)
        {
            list.RemoveAt(r);
            plugin.SaveConfig();
        }
    }

    private void DrawVendor(BuyEntry e, BuyableItem? item)
    {
        ImGui.SetNextItemWidth(-1);
        if (item == null)
        {
            using (ImRaii.Disabled())
            {
                var none = "-";
                ImGui.InputText("##vendorNone", ref none, 4, ImGuiInputTextFlags.ReadOnly);
            }
            return;
        }

        var spot = item.Spots.FirstOrDefault(s => s.Key == e.Vendor);
        var preview = e.Vendor switch
        {
            BuyEntry.AutoVendor => "Auto",
            BuyEntry.HouseVendor => "FC House",
            _ => spot?.Label ?? "(vendor gone: pick again)",
        };
        using var combo = ImRaii.Combo("##vendor", preview, ImGuiComboFlags.HeightLarge);
        if (!combo) return;

        void Option(string key, string label, string? tip = null)
        {
            if (ImGui.Selectable(label, e.Vendor == key))
            {
                e.Vendor = key;
                plugin.SaveConfig();
            }
            if (tip != null && ImGui.IsItemHovered()) ImGui.SetTooltip(tip);
        }

        Option(BuyEntry.AutoVendor, "Auto", "The FC house's staff if they sell it, else a vendor in this zone, else the one nearest an attuned aetheryte.");
        if (item.AtHouse)
            Option(BuyEntry.HouseVendor, "FC House", "House staff (a junkmonger, say) sell it: Buy goes into the FC house.");
        if (item.Spots.Count > 0) ImGui.Separator();
        foreach (var s in item.Spots)
        {
            var point = VendorRoutes.Best(s, out var distance);
            var label = point == null ? $"{s.Label}  (no attuned aetheryte)" : s.Label;
            using (ImRaii.PushColor(ImGuiCol.Text, Theme.TextDim, point == null))
                Option(s.Key, $"{label}##{s.Key}", point == null
                    ? "You haven't attuned to an aetheryte in this zone."
                    : $"Arrives at {point.Name} ({(point.IsMain ? "aetheryte" : "aethernet")}), {distance:0} y from the vendor.");
        }
    }
}

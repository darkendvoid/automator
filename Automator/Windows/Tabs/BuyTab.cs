using Automator.Core.GameData;
using System;
using System.Linq;
using System.Numerics;
using Automator.Core.Buying;
using Automator.Core.Market;
using Automator.Core.Lists;
using Automator.Core.Sequencing;
using Automator.UI;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;

namespace Automator.Windows.Tabs;

/// <summary>
/// The Buy list: items to keep topped up from NPC vendors, used by the Buy action. "Buy now" runs it once.
/// </summary>
public sealed class BuyTab : ITab
{
    private readonly Plugin plugin;
    private readonly RowReorder reorder = new();
    private readonly ListBar<BuyListData> lists;
    private readonly Func<uint, bool> buyable;

    public BuyTab(Plugin plugin)
    {
        this.plugin = plugin;
        lists = new ListBar<BuyListData>(plugin.BuyLists, "buy", m => plugin.Controller.Activity.Add(Core.LogLevel.Info, m),
            () => plugin.Controller.IsActive);
        buyable = id => plugin.Vendors.IsBuyable(id);
    }

    public string Title => "Buy";

    private Configuration Config => plugin.Configuration;

    public void Draw()
    {
        var running = plugin.Controller.IsActive;
        lists.Draw();
        ImGui.Spacing();
        DrawToolbar(running);
        if (running)
            ImGui.TextColored(Theme.Accent, "Running: changes here are used the next time a step uses this Buy list (the step running now keeps the list it started with).");
        if (!plugin.Vendors.IsReady)
            ImGui.TextDisabled("Reading the vendor list...");
        ImGui.Spacing();
        DrawTable();
    }

    private void DrawToolbar(bool running)
    {
        if (Widgets.IconLabelButton(FontAwesomeIcon.Plus, "Add item", Vector2.Zero))
        {
            plugin.BuyLists.Active.Items.Add(new BuyEntry());
            plugin.SaveConfig();
        }
        ImGui.SameLine();
        var canBuy = plugin.BuyLists.Active.Items.Any(e => e.ItemId != 0) && plugin.IsEnabled && plugin.Vendors.IsReady && !running;
        using (ImRaii.Disabled(!canBuy))
        {
            if (Widgets.IconLabelButton(FontAwesomeIcon.ShoppingCart, "Buy now", Vector2.Zero, ButtonKind.Accent))
                plugin.Runner.RunOnce(plugin.Controller, SequenceNode.NewStep("buy"));
        }
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(running ? "A run is going: stop it first to run this on its own." : "Run the Buy action once, now. The Buy step in a sequence does the same each time it runs.");

        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        ImGui.TextDisabled("Tops each item up to its amount from an NPC vendor (gil, seals or scrips) or the market board");
        Widgets.HelpMarker(
            "Items an NPC sells for gil, your Grand Company's quartermaster trades for seals, or a scrip " +
            "exchange trades for crafters' or gatherers' scrips can be picked. For each one, Buy buys only what's " +
            "missing to reach Amount.\n\nVendor: who to buy from.\n" +
            "  Auto: for gil if any NPC sells it so: the FC house's staff (a junkmonger, say) if one of them " +
            "sells it, otherwise a vendor in the zone you're in, otherwise the vendor closest to an aetheryte or " +
            "aethernet shard you've attuned to. Otherwise for seals at your Grand Company, otherwise for scrips " +
            "at the nearest scrip exchange, otherwise on the market board.\n" +
            "  FC House: to the FC workshop with Lifestream (\"/li ws\"), out through the workshop exit into the " +
            "house, then to whichever of the staff sells it.\n" +
            "  Grand Company (seals): your Grand Company's quartermaster. The item's rank has to be reached.\n" +
            "  Scrip exchange: the nearest one, or the one picked.\n" +
            "  A named vendor: teleports to the attuned aetheryte nearest them, takes the aethernet to the " +
            "nearest shard if that's closer, then walks there with MappingTheRealm.\n\n" +
            "  Market board: the market board of the city chosen in Settings, on the home world or the cheapest world of " +
            "your data center. Items no NPC sells start on it. Each market row has a max price (gil each, tax included); 0 " +
            "means the Settings multiple of the recent average.\n\n" +
            "Each vendor is visited once, buying everything on the list that's going to them, 99 at a time. Market board " +
            "rows are bought after the NPC vendors.");
    }

    /// <summary>Whether the item comes in high quality (crafted things, mostly).</summary>
    private static bool CanBeHq(uint itemId)
        => Plugin.DataManager.GetExcelSheet<Lumina.Excel.Sheets.Item>().GetRowOrDefault(itemId)?.CanBeHq ?? false;

    private void DrawTable()
    {
        var scale = ImGuiHelpers.GlobalScale;
        var list = plugin.BuyLists.Active.Items;
        if (list.Count == 0)
        {
            ImGui.TextDisabled("Nothing to buy yet. Add an item to start the list.");
            return;
        }

        const ImGuiTableFlags flags = ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.BordersOuter
                                      | ImGuiTableFlags.ScrollY | ImGuiTableFlags.SizingFixedFit | ImGuiTableFlags.PadOuterX;
        using var table = ImRaii.Table("##buyList", 10, flags, new Vector2(0, ImGui.GetContentRegionAvail().Y));
        if (!table) return;

        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableSetupColumn("", ImGuiTableColumnFlags.WidthFixed, ImGui.GetFrameHeight());
        ImGui.TableSetupColumn("Item", ImGuiTableColumnFlags.WidthStretch, 1f);
        ImGui.TableSetupColumn("Item ID", ImGuiTableColumnFlags.WidthFixed, 64f * scale);
        ImGui.TableSetupColumn("Vendor", ImGuiTableColumnFlags.WidthStretch, 1f);
        ImGui.TableSetupColumn("Amount", ImGuiTableColumnFlags.WidthFixed, 110f * scale);
        ImGui.TableSetupColumn("Price (each)", ImGuiTableColumnFlags.WidthFixed, 130f * scale);
        ImGui.TableSetupColumn("Max stack", ImGuiTableColumnFlags.WidthFixed, 90f * scale);
        ImGui.TableSetupColumn("HQ", ImGuiTableColumnFlags.WidthFixed, 28f * scale);
        ImGui.TableSetupColumn("In bags", ImGuiTableColumnFlags.WidthFixed, 60f * scale);
        ImGui.TableSetupColumn("", ImGuiTableColumnFlags.WidthFixed, ImGui.GetFrameHeight());
        ImGui.TableHeadersRow();

        int? remove = null;
        for (var i = 0; i < list.Count; i++)
        {
            var e = list[i];
            var item = e.ItemId == 0 ? null : plugin.Vendors.Get(e.ItemId);
            string? whyNot = null;
            var deal = item == null ? null : plugin.Deals.For(e, item, out whyNot);
            using var id = ImRaii.PushId(e.Id.ToString());
            ImGui.TableNextRow();
            if (reorder.IsDragging(e.Id))
                ImGui.TableSetBgColor(ImGuiTableBgTarget.RowBg1, ImGui.GetColorU32(Theme.WithAlpha(Theme.Accent, 0.18f)));

            ImGui.TableNextColumn();
            reorder.Grip(i, e.Id);

            ImGui.TableNextColumn();
            if (ItemPicker.Draw("##item", plugin.Items, e.ItemId, e.ItemName, ImGui.GetContentRegionAvail().X, out var picked,
                    buyable, plugin.Vendors.IsReady ? "No item an NPC sells or the market board has matches." : "Still reading the vendor list..."))
            {
                e.ItemId = picked.Id;
                e.ItemName = picked.Name;
                // NPCs first when any sells it; otherwise straight to the market board.
                e.Vendor = plugin.Vendors.Get(picked.Id) is { FromNpc: false, Marketable: true } ? BuyEntry.MarketVendor : BuyEntry.AutoVendor;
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
                plugin.SaveConfigSoon();
            }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Top up to this many: Buy only buys what's missing.");

            ImGui.TableNextColumn();
            ImGui.AlignTextToFramePadding();
            if (item == null)
            {
                ImGui.TextDisabled("-");
            }
            else if (deal == null)
            {
                ImGui.TextColored(Theme.Danger, "can't buy");
                if (ImGui.IsItemHovered() && whyNot != null) ImGui.SetTooltip(Capitalise(whyNot) + ".");
            }
            else if (deal.Kind == VendorKind.Market)
            {
                var max = e.MaxPrice;
                if (MarketNumber("##maxPrice", ref max, e.MaxPrice == 0 ? $"avg × {Config.MarketAverageMultiple:0.##}" : "max"))
                {
                    e.MaxPrice = Math.Clamp(max, 0, 999_999_999);
                    plugin.SaveConfigSoon();
                }
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("Market board: the most to pay for one, tax included. Listings above it are skipped.\n" +
                                     $"0: {Config.MarketAverageMultiple:0.##}× the item's recent average sale price on Universalis (Settings).\n" +
                                     $"You have {ShopScreens.Gil():N0} gil.");
            }
            else
            {
                ImGui.TextUnformatted(deal.Format(deal.Each));
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip(PriceTip(item, deal));
            }

            ImGui.TableNextColumn();
            ImGui.AlignTextToFramePadding();
            if (deal?.Kind == VendorKind.Market)
            {
                var stack = e.MaxStack;
                if (MarketNumber("##maxStack", ref stack, e.MaxStack == 0 ? "fewest" : ""))
                {
                    e.MaxStack = Math.Clamp(stack, 0, 9_999);
                    plugin.SaveConfigSoon();
                }
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("Market board: the biggest listing worth buying in bulk.\n" +
                                     "0: buy as few as possible (the listings that cover the amount for the least gil).\n" +
                                     "Above 0: a listing of up to this many is bought instead when it's cheaper per item " +
                                     "than that, even though it brings more than the amount.");
            }
            else
            {
                ImGui.TextDisabled("-");
                if (ImGui.IsItemHovered() && e.ItemId != 0) ImGui.SetTooltip("Market board rows only.");
            }

            var hqOnly = deal?.Kind == VendorKind.Market && e.HqOnly;
            ImGui.TableNextColumn();
            ImGui.AlignTextToFramePadding();
            if (deal?.Kind == VendorKind.Market && CanBeHq(e.ItemId))
            {
                var hq = e.HqOnly;
                if (ImGui.Checkbox("##hqOnly", ref hq))
                {
                    e.HqOnly = hq;
                    plugin.SaveConfig();
                }
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("Market board: buy high-quality listings only. Only HQ ones in the bags count " +
                                     "towards the amount, and with no max price the cap is a multiple of the HQ average.");
            }
            else
            {
                ImGui.TextDisabled("-");
                if (ImGui.IsItemHovered() && e.ItemId != 0)
                    ImGui.SetTooltip(deal?.Kind == VendorKind.Market ? "This item has no high-quality version." : "Market board rows only.");
            }

            ImGui.TableNextColumn();
            ImGui.AlignTextToFramePadding();
            if (e.ItemId == 0)
            {
                ImGui.TextDisabled("-");
            }
            else
            {
                var have = ShopScreens.Count(e.ItemId, hqOnly);
                var enough = have >= e.Amount;
                ImGui.TextColored(enough ? Theme.TextDim : Theme.Text, have.ToString("N0"));
                if (ImGui.IsItemHovered())
                {
                    var missing = e.Amount - have;
                    var purchases = deal == null ? 0 : (missing + deal.PerPurchase - 1) / deal.PerPurchase;
                    ImGui.SetTooltip((hqOnly ? "High quality only.\n" : "") + (enough
                        ? "Already enough: nothing to buy."
                        : deal == null ? $"{missing:N0} to buy."
                        : deal.Kind == VendorKind.Market ? $"{missing:N0} to buy on the market board (whole listings, so it may end up with a few more)."
                        : $"{missing:N0} to buy ({deal.Format(purchases * deal.Each)})."));
                }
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

        var spot = item.Spots.Concat(item.ScripSpots).FirstOrDefault(s => s.Key == e.Vendor);
        var preview = e.Vendor switch
        {
            BuyEntry.AutoVendor => "Auto",
            BuyEntry.HouseVendor => "FC House",
            BuyEntry.GcVendor => "Grand Company (seals)",
            BuyEntry.ScripVendor => "Scrip exchange (nearest)",
            BuyEntry.MarketVendor => "Market board",
            BuyEntry.ExchangeVendor => item.Exchange is { } ex ? $"{ex.VendorName} (exchange: {ExchangeCostText(item)} each)" : "Material Supplier (exchange)",
            _ => spot == null ? "(vendor gone: pick again)" : spot.Kind == VendorKind.Scrip ? $"Scrip exchange: {spot.Label}" : spot.Label,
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

        Option(BuyEntry.AutoVendor, "Auto",
            "For gil if an NPC sells it so (the FC house's staff, else a vendor in this zone, else the one nearest an attuned aetheryte); " +
            "else for seals at your Grand Company; else for scrips at the nearest scrip exchange; else on the market board; " +
            "else (submersible frames, say) by handing in other items at the Material Supplier's exchange. " +
            "Items the Itinerant Moogle trades for irregular tomestones go to the Moogle before the market board when you have the tomestones.");
        if (item.Marketable)
            Option(BuyEntry.MarketVendor, "Market board",
                $"The market board in {Cities.Name(Config.MarketCity)}, " +
                (Config.MarketCrossWorld ? "on whichever world of your data center is cheapest (Settings)." : "on your home world (Settings)."));
        if (item.ForExchange && item.Exchange!.Source == ExchangeSource.Moogle)
            Option(BuyEntry.ExchangeVendor, $"Itinerant Moogle (exchange: {ExchangeCostText(item)} each)",
                $"The Itinerant Moogle's \"{item.Exchange.ShopName}\": hands in {ExchangeCostText(item)} for each. Buy goes to the moogle in " +
                "Limsa Lominsa, Gridania or Ul'dah (the one in your city, else the one nearest an attuned aetheryte) and walks to it.");
        else if (item.ForExchange)
            Option(BuyEntry.ExchangeVendor, $"Material Supplier (exchange: {item.Exchange!.CostText} each)",
                $"The housing Material Supplier's \"{item.Exchange.ShopName}\" exchange: hands in {item.Exchange.CostText} from the bags for each. " +
                "Buy goes to the ward of the FC house (or uses the supplier where you stand, in a housing district) and walks to it.");
        if (item.AtHouse)
            Option(BuyEntry.HouseVendor, "FC House", "House staff (a junkmonger, say) sell it: Buy goes into the FC house.");
        if (item.Seals.Count > 0)
        {
            var offer = Deals.SealOffer(item, out var whyNot);
            using (ImRaii.PushColor(ImGuiCol.Text, Theme.TextDim, offer == null))
                Option(BuyEntry.GcVendor, offer == null ? "Grand Company (seals)  (not yours)" : $"Grand Company ({offer.Seals:N0} seals)",
                    offer == null ? Capitalise(whyNot ?? "") + "." : $"Your Grand Company's quartermaster. Needs rank {offer.Rank} (you're {Currencies.GrandCompanyRank()}).");
        }
        if (item.ForScrips)
            Option(BuyEntry.ScripVendor, "Scrip exchange (nearest)", "The scrip exchange beside the collectable appraiser picked in Settings (Collectable turn-in location); " +
                "with Nearest there, the scrip exchange in this zone, else the one nearest an attuned aetheryte.");

        if (item.ForGil && item.Spots.Count > 0)
        {
            ImGui.Separator();
            foreach (var s in item.Spots) SpotOption(s, s.Label);
        }
        if (item.ForScrips)
        {
            ImGui.Separator();
            foreach (var s in item.ScripSpots) SpotOption(s, $"Scrip exchange: {s.Label}");
        }

        void SpotOption(VendorSpot s, string text)
        {
            var point = VendorRoutes.Best(s, out var distance);
            var label = point == null ? $"{text}  (no attuned aetheryte)" : text;
            using (ImRaii.PushColor(ImGuiCol.Text, Theme.TextDim, point == null))
                Option(s.Key, $"{label}##{s.Key}", point == null
                    ? "You haven't attuned to an aetheryte in this zone."
                    : $"Arrives at {point.Name} ({(point.IsMain ? "aetheryte" : "aethernet")}), {distance:0} y from the vendor.");
        }
    }

    /// <summary>What the price is in, what the character has of it, and the cap for scrips.</summary>
    private static string PriceTip(BuyableItem item, Deal deal)
    {
        var have = deal.Have();
        var tip = deal.Kind switch
        {
            VendorKind.Seals => $"{Currencies.GrandCompanyName(Currencies.GrandCompany())} seals. You have {have:N0}.",
            VendorKind.Scrip => $"{deal.Currency}. You have {have:N0}" + (Currencies.Max(deal.CurrencyItem) is > 0 and var max ? $" of {max:N0}." : "."),
            VendorKind.Market => $"Gil. You have {have:N0}.",
            VendorKind.Exchange => $"Handed in at the {item.Exchange?.VendorName}'s exchange: {ExchangeCostText(item)} each. You have {have:N0} {deal.Currency}.",
            _ => $"Gil. You have {have:N0}.",
        };
        if (deal.PerPurchase > 1) tip += $"\nEach purchase gives {deal.PerPurchase}.";
        if (deal.Kind == VendorKind.Gil && (item.Seals.Count > 0 || item.ForScrips))
            tip += "\nAlso traded for " + (item.Seals.Count > 0 ? "seals" : "scrips") + ": pick that in Vendor.";
        return tip;
    }

    /// <summary>A number box filling the cell with no +/- buttons, and a dim hint after the number.</summary>
    private static bool MarketNumber(string id, ref int value, string hint)
    {
        ImGui.SetNextItemWidth(-1);
        var changed = ImGui.InputInt(id, ref value, 0, 0);
        if (hint.Length > 0 && !ImGui.IsItemActive())
        {
            var min = ImGui.GetItemRectMin();
            var pad = ImGui.GetStyle().FramePadding;
            var at = min + pad + new Vector2(ImGui.CalcTextSize(value.ToString()).X + ImGui.GetStyle().ItemInnerSpacing.X, 0);
            if (at.X + ImGui.CalcTextSize(hint).X <= ImGui.GetItemRectMax().X - pad.X)
                ImGui.GetWindowDrawList().AddText(at, ImGui.GetColorU32(Theme.TextDim), hint);
        }
        return changed;
    }

    private static string Capitalise(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];

    /// <summary>What one trade costs; "15 Irregular Tomestone of Astronomy I or 15 … II" when several tomestones buy it.</summary>
    private static string ExchangeCostText(BuyableItem item)
        => string.Join(" or ", item.AllExchanges.Select(o => o.CostText).Distinct());
}

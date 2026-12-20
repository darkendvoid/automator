using System;
using System.Linq;
using Dalamud.Plugin.Services;
using Lumina.Excel.Sheets;

namespace Automator.Core.Buying;

/// <summary>
/// What a Buy row pays: in what (gil, seals or a scrip; for an item exchange, the first item handed in), how much
/// each, and how much the character has.
/// </summary>
public sealed record Deal(VendorKind Kind, long Each, uint PerPurchase, uint CurrencyItem, string Currency)
{
    /// <summary>How much of the currency the character has now. Game thread only.</summary>
    public long Have() => Kind switch
    {
        VendorKind.Gil or VendorKind.Market => ShopScreens.Gil(),
        VendorKind.Seals => Currencies.Seals(),
        VendorKind.Exchange => ShopScreens.Count(CurrencyItem),
        _ => Currencies.Count(CurrencyItem),
    };

    /// <summary>"345 seals", "1,200 gil", "500 Orange Crafters' Scrip".</summary>
    public string Format(long amount) => $"{amount:N0} {Currency}";
}

/// <summary>Works out a row's <see cref="Deal"/> from its vendor choice. Game thread only.</summary>
public sealed class Deals
{
    private readonly IDataManager data;

    public Deals(IDataManager data) => this.data = data;

    /// <summary>
    /// The kind of vendor a row goes to: a gil vendor (or the FC house), the Grand Company's quartermaster, or a
    /// scrip exchange, the market board, or the Material Supplier's item exchange. Auto prefers gil, then seals (when
    /// the character's own Grand Company trades it), then scrips, then the market board, and the item exchange last
    /// (it spends other items, so it's only picked when nothing else can supply the item, as with submersible frames). Null when none of them can sell it to this character, with why.
    /// </summary>
    public static VendorKind? KindFor(BuyEntry entry, BuyableItem item, out string? whyNot)
    {
        whyNot = null;
        var vendor = entry.Vendor;
        if (vendor == BuyEntry.MarketVendor)
        {
            if (item.Marketable) return VendorKind.Market;
            whyNot = "it can't be bought on the market board";
            return null;
        }
        if (vendor == BuyEntry.ExchangeVendor)
        {
            if (item.ForExchange) return VendorKind.Exchange;
            whyNot = "no item exchange gives it";
            return null;
        }
        if (vendor == BuyEntry.GcVendor)
            return SealOffer(item, out whyNot) != null ? VendorKind.Seals : null;
        if (vendor == BuyEntry.ScripVendor || vendor.StartsWith(BuyEntry.ScripVendor + ":", StringComparison.Ordinal))
        {
            if (item.ForScrips) return VendorKind.Scrip;
            whyNot = "no scrip exchange trades it";
            return null;
        }
        if (vendor != BuyEntry.AutoVendor)
        {
            if (item.ForGil) return VendorKind.Gil;
            whyNot = "no NPC sells it for gil (pick another vendor)";
            return null;
        }

        if (item.ForGil) return VendorKind.Gil;
        if (SealOffer(item, out var sealsWhy) != null) return VendorKind.Seals;
        if (item.ForScrips) return VendorKind.Scrip;
        // The Itinerant Moogle before the market board when the tomestones are there: they buy nothing else of use.
        if (item.ForExchange && item.Exchange!.Source == ExchangeSource.Moogle && item.AllExchanges.Any(o => o.Affordable()))
            return VendorKind.Exchange;
        if (item.Marketable) return VendorKind.Market;
        if (item.ForExchange) return VendorKind.Exchange;
        whyNot = sealsWhy ?? "nothing Buy can reach sells it";
        return null;
    }

    /// <summary>The character's own Grand Company's offer for the item, or null with why not.</summary>
    public static SealOffer? SealOffer(BuyableItem item, out string? whyNot)
    {
        whyNot = null;
        if (item.Seals.Count == 0)
        {
            whyNot = "no quartermaster trades it for seals";
            return null;
        }
        var gc = Currencies.GrandCompany();
        if (gc == 0)
        {
            whyNot = "the character isn't in a Grand Company";
            return null;
        }
        if (item.Seals.TryGetValue(gc, out var offer)) return offer;
        whyNot = $"the {Currencies.GrandCompanyName(gc)} quartermaster doesn't trade it (another Grand Company's does)";
        return null;
    }

    public Deal? For(BuyEntry entry, BuyableItem item, out string? whyNot)
    {
        var kind = KindFor(entry, item, out whyNot);
        switch (kind)
        {
            case VendorKind.Gil:
                return new Deal(VendorKind.Gil, item.Price, 1, 1, "gil");
            case VendorKind.Seals:
                var offer = SealOffer(item, out whyNot)!;
                return new Deal(VendorKind.Seals, offer.Seals, 1, 0, "seals");
            case VendorKind.Scrip:
                var scrip = item.Scrip!;
                var currencyItem = Currencies.ScripItem(scrip.Currency);
                return new Deal(VendorKind.Scrip, scrip.Cost, scrip.PerPurchase, currencyItem, ScripName(currencyItem));
            case VendorKind.Market:
                // Each: the row's max price (0 when it follows the average; see MarketStepRun).
                return new Deal(VendorKind.Market, entry.MaxPrice, 1, 1, "gil");
            case VendorKind.Exchange:
                // Of several rows (one per tomestone), the one the character can pay for.
                var row = item.AllExchanges.FirstOrDefault(o => o.Affordable()) ?? item.Exchange!;
                var cost = row.Costs[0];
                return new Deal(VendorKind.Exchange, cost.Count, (uint)Math.Max(1, row.ReceiveCount), cost.ItemId, cost.Name);
            default:
                return null;
        }
    }

    /// <summary>The scrip's name ("Orange Crafters' Scrip"), or "scrips" when the game can't say yet.</summary>
    public string ScripName(uint itemId)
    {
        if (itemId == 0) return "scrips";
        var name = data.GetExcelSheet<Item>().GetRowOrDefault(itemId)?.Name.ExtractText();
        return string.IsNullOrWhiteSpace(name) ? "scrips" : name;
    }
}

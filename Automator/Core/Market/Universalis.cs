using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;

namespace Automator.Core.Market;

/// <summary>A listing on some world's market board, as Universalis last saw it. Unit price includes tax.</summary>
public readonly record struct WorldListing(string World, long UnitPrice, int Quantity, bool Hq);

/// <summary>What Universalis knows about one item: its recent average sale price and current listings.</summary>
public sealed record ItemPrices(uint ItemId, double AveragePrice, double AveragePriceHq, IReadOnlyList<WorldListing> Listings)
{
    /// <summary>The recent average for high quality only, or for any quality.</summary>
    public double Average(bool hqOnly) => hqOnly ? AveragePriceHq : AveragePrice;
}

/// <summary>
/// Universalis (universalis.app), the crowd-sourced market board database the Market Board plugin also reads.
/// Only item ids and the data center's name are sent.
/// </summary>
public static class Universalis
{
    private static readonly HttpClient Http = new()
    {
        BaseAddress = new Uri("https://universalis.app/api/v2/"),
        Timeout = TimeSpan.FromSeconds(20),
        DefaultRequestHeaders = { { "User-Agent", "Automator-Dalamud-Plugin" } },
    };

    /// <summary>Prices for up to 100 items at a time, across a data center (or one world). Throws on failure.</summary>
    public static async Task<Dictionary<uint, ItemPrices>> Fetch(string dataCenterOrWorld, IReadOnlyCollection<uint> itemIds)
    {
        var result = new Dictionary<uint, ItemPrices>();
        foreach (var chunk in itemIds.Distinct().Chunk(100))
        {
            var url = $"{Uri.EscapeDataString(dataCenterOrWorld)}/{string.Join(",", chunk)}?listings=50&entries=20";
            using var response = await Http.GetAsync(url).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync().ConfigureAwait(false));
            var root = doc.RootElement;
            if (root.TryGetProperty("items", out var items))
            {
                foreach (var p in items.EnumerateObject())
                    if (uint.TryParse(p.Name, out var id)) result[id] = Parse(id, p.Value, dataCenterOrWorld);
            }
            else if (chunk.Length == 1)
            {
                result[chunk[0]] = Parse(chunk[0], root, dataCenterOrWorld);
            }
        }
        return result;
    }

    private static ItemPrices Parse(uint id, JsonElement item, string fallbackWorld)
    {
        // Recent sales only: the listings' own average (currentAveragePrice) would let one overpriced listing raise
        // the cap on a thin market. No sales means no average, and a row without a max price isn't bought.
        var average = Number(item, "averagePrice");
        var averageHq = Number(item, "averagePriceHQ");
        var listings = new List<WorldListing>();
        if (item.TryGetProperty("listings", out var ls) && ls.ValueKind == JsonValueKind.Array)
        {
            foreach (var l in ls.EnumerateArray())
            {
                var quantity = (int)Number(l, "quantity");
                if (quantity <= 0) continue;
                var total = Number(l, "total");
                var tax = Number(l, "tax");
                var unit = total > 0 ? (long)Math.Ceiling((total + tax) / quantity) : (long)Number(l, "pricePerUnit");
                var world = l.TryGetProperty("worldName", out var w) && w.ValueKind == JsonValueKind.String ? w.GetString()! : fallbackWorld;
                var hq = l.TryGetProperty("hq", out var h) && h.ValueKind == JsonValueKind.True;
                listings.Add(new WorldListing(world, unit, quantity, hq));
            }
        }
        return new ItemPrices(id, average, averageHq, listings);
    }

    private static double Number(JsonElement e, string name)
        => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;
}

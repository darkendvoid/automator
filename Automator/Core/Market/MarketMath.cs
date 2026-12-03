using System;
using System.Buffers;
using System.Collections.Generic;
using System.Linq;

namespace Automator.Core.Market;

/// <summary>Which market listings to buy: whole listings only, so the question is which ones.</summary>
public static class MarketMath
{
    /// <summary>Above this many still needed, the exact search is skipped for cheapest-each-first (overshoot is small then).</summary>
    private const int ExactUpTo = 2000;

    /// <summary>
    /// The next listing to buy toward <paramref name="need"/>, or null when none will do. With
    /// <paramref name="maxStack"/> 0, the first of <see cref="CheapestCover"/> (as few as possible for the least
    /// gil). Above 0, the cheapest each of the listings holding at most that many instead, when it's cheaper per item
    /// than what that plan pays: bulk is worth it then, though it brings more than needed.
    /// </summary>
    public static int? Next(IReadOnlyList<(int Quantity, long Total)> listings, int need, int maxStack)
    {
        var plan = CheapestCover(listings, need);
        if (plan.Pick.Count == 0) return null;
        if (maxStack <= 0) return plan.Pick[0];

        var planEach = (double)plan.Cost / plan.Quantity;
        int? bulk = null;
        for (var i = 0; i < listings.Count; i++)
        {
            var (quantity, total) = listings[i];
            if (quantity <= 0 || quantity > maxStack) continue;
            if (bulk is not { } b || (double)total / quantity < (double)listings[b].Total / listings[b].Quantity) bulk = i;
        }
        return bulk is { } best && (double)listings[best].Total / listings[best].Quantity < planEach ? best : plan.Pick[0];
    }

    /// <summary>
    /// The listings (quantity, total price) that get at least <paramref name="need"/> items for the least gil in all.
    /// A big stack that's cheapest per item isn't bought when a few smaller listings cost less overall; it is when it
    /// really is cheapest in total. When everything listed together isn't enough, it's all of them. Returns indexes
    /// into <paramref name="listings"/>, cheapest each first, the total cost and how many that makes.
    /// </summary>
    public static (List<int> Pick, long Cost, int Quantity) CheapestCover(IReadOnlyList<(int Quantity, long Total)> listings, int need)
    {
        var order = Enumerable.Range(0, listings.Count).Where(i => listings[i].Quantity > 0)
            .OrderBy(i => (double)listings[i].Total / listings[i].Quantity).ToList();
        if (need <= 0 || order.Count == 0) return ([], 0, 0);

        var available = order.Sum(i => (long)listings[i].Quantity);
        if (available <= need || need > ExactUpTo)
        {
            // Everything, or cheapest each first until there's enough.
            var pick = new List<int>();
            long cost = 0;
            var got = 0;
            foreach (var i in order)
            {
                if (got >= need) break;
                pick.Add(i);
                cost += listings[i].Total;
                got += listings[i].Quantity;
            }
            return (pick, cost, got);
        }

        // best[j]: least gil for at least j items (j capped at need); from[k][j]: where listing k came in, or -1.
        // One table, rented and given back: cross-world planning runs this for every item on every world, on the
        // game thread, so it mustn't allocate a fresh one each time.
        var width = need + 1;
        var best = ArrayPool<long>.Shared.Rent(width);
        var from = ArrayPool<int>.Shared.Rent(order.Count * width);
        try
        {
            Array.Fill(best, long.MaxValue, 0, width);
            best[0] = 0;
            Array.Fill(from, -1, 0, order.Count * width);
            for (var k = 0; k < order.Count; k++)
            {
                var (quantity, total) = listings[order[k]];
                var row = k * width;
                for (var j = need; j >= 0; j--)
                {
                    if (best[j] == long.MaxValue) continue;
                    var to = Math.Min(need, j + quantity);
                    var cost = best[j] + total;
                    if (cost >= best[to]) continue;
                    best[to] = cost;
                    from[row + to] = j;
                }
            }

            // Walk back from "need" to see which listings made it.
            var chosen = new List<int>();
            var at = need;
            for (var k = order.Count - 1; k >= 0 && at > 0; k--)
            {
                var came = from[k * width + at];
                if (came < 0) continue;
                chosen.Add(order[k]);
                at = came;
            }
            chosen.Reverse();
            return (chosen, best[need], chosen.Sum(i => listings[i].Quantity));
        }
        finally
        {
            ArrayPool<long>.Shared.Return(best);
            ArrayPool<int>.Shared.Return(from);
        }
    }
}

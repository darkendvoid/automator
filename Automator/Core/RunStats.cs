using System;
using System.Collections.Generic;

namespace Automator.Core;

/// <summary>
/// What a run has done, for the Dashboard: sequence runs, what was bought and spent, scrips earned, market
/// listings, vendor sales and gil withdrawn. Steps record as they go; Start clears it, and the last run's figures
/// stay until the next Start. Game thread only.
/// </summary>
public sealed class RunStats
{
    public const string Gil = "gil";

    /// <summary>Times each sequence started a pass (a round, or being switched to by Run Sequence), in first-seen order.</summary>
    public List<(string Name, int Runs)> SequenceRuns { get; } = new();

    /// <summary>Spent, by currency ("gil", "seals", "Purple Crafters' Scrip").</summary>
    public Dictionary<string, long> Spent { get; } = new();

    /// <summary>Earned by currency (scrips from collectable turn-ins).</summary>
    public Dictionary<string, long> Earned { get; } = new();

    /// <summary>Items bought, from NPCs and the market board.</summary>
    public Dictionary<string, long> Bought { get; } = new();

    /// <summary>Market listings made: how many listings, items and their value at the asking price.</summary>
    public Dictionary<string, (int Listings, long Items, long Value)> Listed { get; } = new();

    /// <summary>Items sold to a vendor through a retainer, by how many sales.</summary>
    public Dictionary<string, int> SoldToVendor { get; } = new();

    public long GilWithdrawn { get; private set; }
    public int Withdrawals { get; private set; }
    public int CollectablesTurnedIn { get; private set; }

    /// <summary>Crafting lists finished and gathering lists completed, by name.</summary>
    public Dictionary<string, int> Crafted { get; } = new();
    public Dictionary<string, int> Gathered { get; } = new();

    public bool IsEmpty => SequenceRuns.Count == 0 && Spent.Count == 0 && Earned.Count == 0 && Bought.Count == 0
                           && Listed.Count == 0 && SoldToVendor.Count == 0 && Withdrawals == 0 && Crafted.Count == 0
                           && Gathered.Count == 0;

    public void Reset()
    {
        SequenceRuns.Clear();
        Spent.Clear();
        Earned.Clear();
        Bought.Clear();
        Listed.Clear();
        SoldToVendor.Clear();
        Crafted.Clear();
        Gathered.Clear();
        GilWithdrawn = 0;
        Withdrawals = 0;
        CollectablesTurnedIn = 0;
    }

    public void SequenceRun(string name)
    {
        var i = SequenceRuns.FindIndex(s => s.Name == name);
        if (i < 0) SequenceRuns.Add((name, 1));
        else SequenceRuns[i] = (name, SequenceRuns[i].Runs + 1);
    }

    public void Spend(string currency, long amount)
    {
        if (amount > 0) Add(Spent, currency, amount);
    }

    public void Earn(string currency, long amount)
    {
        if (amount > 0) Add(Earned, currency, amount);
    }

    public void Buy(string item, long quantity)
    {
        if (quantity > 0) Add(Bought, item, quantity);
    }

    public void List(string item, long quantity, long priceEach)
    {
        var (listings, items, value) = Listed.GetValueOrDefault(item);
        Listed[item] = (listings + 1, items + quantity, value + quantity * priceEach);
    }

    public void SellToVendor(string item) => SoldToVendor[item] = SoldToVendor.GetValueOrDefault(item) + 1;

    public void Withdraw(long gil)
    {
        if (gil <= 0) return;
        GilWithdrawn += gil;
        Withdrawals++;
    }

    public void TurnIn(int count) => CollectablesTurnedIn += Math.Max(0, count);

    public void Craft(string list) => Crafted[list] = Crafted.GetValueOrDefault(list) + 1;

    public void Gather(string list) => Gathered[list] = Gathered.GetValueOrDefault(list) + 1;

    private static void Add(Dictionary<string, long> d, string key, long amount) => d[key] = d.GetValueOrDefault(key) + amount;
}

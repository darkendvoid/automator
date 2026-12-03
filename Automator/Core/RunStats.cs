using System;
using System.Collections.Generic;
using System.Linq;

namespace Automator.Core;

/// <summary>
/// What a run has done, for the Dashboard: sequence runs, what was bought and spent, scrips earned, market
/// listings, vendor sales and gil withdrawn. Steps record as they go; Start clears it, and the last run's figures
/// stay until the next Start. Game thread only.
/// </summary>
public sealed class RunStats
{
    public const string Gil = "gil";

    /// <summary>A sequence's passes: finished ones, and how many of those had a step end with a warning.</summary>
    public sealed class Passes
    {
        public required string Name { get; init; }
        public int Completed { get; set; }
        public int WithWarnings { get; set; }
    }

    /// <summary>Each sequence's passes (a round, or a turn between Run Sequence switches), in first-seen order.</summary>
    public List<Passes> SequenceRuns { get; } = new();

    /// <summary>The sequence whose pass is under way (or was, when the run stopped), or null.</summary>
    public string? CurrentPass { get; private set; }

    private bool currentWarned;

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

    /// <summary>Gil retainers made selling items to a vendor (it goes to the retainer, not the character).</summary>
    public long GilFromNpcSales { get; private set; }

    public long GilWithdrawn { get; private set; }
    public int Withdrawals { get; private set; }
    public int CollectablesTurnedIn { get; private set; }

    /// <summary>Crafting lists finished and gathering lists completed, by name.</summary>
    public Dictionary<string, int> Crafted { get; } = new();
    public Dictionary<string, int> Gathered { get; } = new();

    /// <summary>SomethingNeedDoing macros run to their end, by name.</summary>
    public Dictionary<string, int> Scripts { get; } = new();

    public bool IsEmpty => SequenceRuns.Count == 0 && Spent.Count == 0 && Earned.Count == 0 && Bought.Count == 0
                           && Listed.Count == 0 && SoldToVendor.Count == 0 && Withdrawals == 0 && Crafted.Count == 0
                           && Gathered.Count == 0 && Scripts.Count == 0 && GilFromNpcSales == 0;

    public void Reset()
    {
        SequenceRuns.Clear();
        CurrentPass = null;
        currentWarned = false;
        Spent.Clear();
        Earned.Clear();
        Bought.Clear();
        Listed.Clear();
        SoldToVendor.Clear();
        Crafted.Clear();
        Gathered.Clear();
        Scripts.Clear();
        GilFromNpcSales = 0;
        GilWithdrawn = 0;
        Withdrawals = 0;
        CollectablesTurnedIn = 0;
    }

    /// <summary>A pass of the sequence begins.</summary>
    public void BeginPass(string name)
    {
        CurrentPass = name;
        currentWarned = false;
        if (SequenceRuns.All(s => s.Name != name)) SequenceRuns.Add(new Passes { Name = name });
    }

    /// <summary>The pass under way reached its end (the end of the sequence, a Run Sequence, Stop or Log Out step).</summary>
    public void EndPass()
    {
        if (CurrentPass is not { } name) return;
        var p = SequenceRuns.First(s => s.Name == name);
        p.Completed++;
        if (currentWarned) p.WithWarnings++;
        CurrentPass = null;
    }

    /// <summary>A step of the pass under way ended with a warning (a list cancelled, something not bought...).</summary>
    public void PassWarning()
    {
        if (CurrentPass != null) currentWarned = true;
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

    public void NpcSaleGil(long gil)
    {
        if (gil > 0) GilFromNpcSales += gil;
    }

    public void Withdraw(long gil)
    {
        if (gil <= 0) return;
        GilWithdrawn += gil;
        Withdrawals++;
    }

    public void TurnIn(int count) => CollectablesTurnedIn += Math.Max(0, count);

    public void Craft(string list) => Crafted[list] = Crafted.GetValueOrDefault(list) + 1;

    public void Gather(string list) => Gathered[list] = Gathered.GetValueOrDefault(list) + 1;

    public void Script(string macro) => Scripts[macro] = Scripts.GetValueOrDefault(macro) + 1;

    private static void Add(Dictionary<string, long> d, string key, long amount) => d[key] = d.GetValueOrDefault(key) + amount;
}

using System;

namespace Automator.Core.Selling;

public enum SellTarget
{
    /// <summary>Sold to a vendor through a retainer ("Have Retainer Sell Items"): every one in the inventory.</summary>
    Npc,

    /// <summary>One market listing on a retainer: <see cref="SellEntry.Amount"/> at <see cref="SellEntry.Price"/> each.</summary>
    Market,
}

/// <summary>One row of the Sell tab.</summary>
[Serializable]
public sealed class SellEntry
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public uint ItemId { get; set; }
    public string? ItemName { get; set; }
    public SellTarget Target { get; set; } = SellTarget.Npc;

    /// <summary>Market: how many go in the listing.</summary>
    public int Amount { get; set; } = 1;

    /// <summary>Market: asking price per item, in gil.</summary>
    public int Price { get; set; } = 1000;
}

public static class SellTargetText
{
    public static string Name(SellTarget t) => t == SellTarget.Npc ? "NPC" : "Market";
}

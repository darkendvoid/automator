using System;
using System.Collections.Generic;
using Automator.Core.GameData;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace Automator.Core.Market;

/// <summary>A listing in the market board window. <see cref="Each"/> includes tax.</summary>
public readonly record struct BoardListing(int Index, ulong ListingId, uint UnitPrice, uint Quantity, long Total, bool Hq)
{
    public long Each => (Total + Quantity - 1) / Math.Max(1u, Quantity);
}

/// <summary>
/// The market board's windows: ItemSearch (search box and results) and ItemSearchResult (an item's listings).
/// Clicks go through the windows' own lists, as a mouse click would. Game thread only.
/// </summary>
public sealed unsafe class MarketScreens
{
    public const string SearchWindow = "ItemSearch";
    public const string ListingsWindow = "ItemSearchResult";

    private readonly GameUi ui;

    public MarketScreens(GameUi ui) => this.ui = ui;

    public AtkUnitBase* Search() => ui.Ready(SearchWindow);

    public AtkUnitBase* Listings() => ui.Ready(ListingsWindow);

    /// <summary>Types the name into the search box and searches. False when the box isn't there.</summary>
    public static bool RunSearch(AtkUnitBase* addon, string name)
    {
        var search = (AddonItemSearch*)addon;
        if (search->SearchTextInput == null) return false;
        search->SearchTextInput->SetText(name);
        search->RunSearch(false);
        return true;
    }

    /// <summary>The item ids in the search results, in the order shown.</summary>
    public static List<uint> SearchResults()
    {
        var ids = new List<uint>();
        var agent = AgentItemSearch.Instance();
        if (agent == null) return ids;
        var count = Math.Min(agent->ListingPageItemCount, 100u);
        for (var i = 0; i < count; i++) ids.Add(agent->ListingPageItems[i].ItemId);
        if (ids.Count == 0 && agent->ItemBuffer != null)
            for (var i = 0; i < Math.Min(agent->ItemCount, 100u); i++) ids.Add(agent->ItemBuffer[i]);
        return ids;
    }

    /// <summary>Clicks a search result, which opens its listings.</summary>
    public static bool OpenResult(AtkUnitBase* addon, int index)
    {
        var list = ((AddonItemSearch*)addon)->ResultsList;
        if (list == null || index >= list->GetItemCount()) return false;
        list->DispatchItemEvent(index, AtkEventType.ListItemClick);
        return true;
    }

    /// <summary>
    /// The listings shown for <paramref name="itemId"/>, cheapest first as the window lists them; null while they're
    /// still loading (or the window shows another item).
    /// </summary>
    public static List<BoardListing>? ListingsOf(uint itemId)
    {
        var agent = AgentItemSearch.Instance();
        if (agent == null || agent->InfoProxyItemSearch == null) return null;
        var proxy = agent->InfoProxyItemSearch;
        if (proxy->WaitingForListings || proxy->SearchItemId != itemId) return null;
        var listings = new List<BoardListing>();
        var count = Math.Min(proxy->ListingCount, 100u);
        for (var i = 0; i < count; i++)
        {
            var l = proxy->Listings[i];
            if (l.ItemId != itemId || l.Quantity == 0) continue;
            listings.Add(new BoardListing(i, l.ListingId, l.UnitPrice, l.Quantity, (long)l.UnitPrice * l.Quantity + l.TotalTax, l.IsHqItem));
        }
        return listings;
    }

    /// <summary>Clicks a listing, which asks to confirm the purchase.</summary>
    public static bool ClickListing(AtkUnitBase* addon, int index)
    {
        var list = ((AddonItemSearchResult*)addon)->Results;
        if (list == null || index >= list->GetItemCount()) return false;
        list->DispatchItemEvent(index, AtkEventType.ListItemClick);
        return true;
    }

    /// <summary>Whether a purchase prompt names this total (digits compared, so "1,234" and "1.234" both match).</summary>
    public static bool PromptShows(string prompt, long total)
    {
        var digits = new System.Text.StringBuilder();
        foreach (var c in prompt)
        {
            if (char.IsDigit(c)) digits.Append(c);
            else if (c is not (',' or '.' or ' ' or ' ' or ' ')) digits.Append('|');
        }
        return digits.ToString().Split('|').Contains(total.ToString());
    }

    /// <summary>Dumps a window's values to the Dalamud log, for working out what changed after a game update.</summary>
    public static void Describe(AtkUnitBase* addon, string what, Dalamud.Plugin.Services.IPluginLog log)
    {
        if (addon == null) return;
        var parts = new List<string>();
        for (var i = 0; i < Math.Min((int)addon->AtkValuesCount, 40); i++)
        {
            var v = addon->AtkValues[i];
            parts.Add(v.Type switch
            {
                AtkValueType.Int => $"[{i}]i{v.Int}",
                AtkValueType.UInt => $"[{i}]u{v.UInt}",
                AtkValueType.Bool => $"[{i}]b{v.Byte}",
                AtkValueType.String or AtkValueType.ManagedString or AtkValueType.String8 => $"[{i}]s'{GameUi.Text(v.String.Value)}'",
                _ => $"[{i}]{v.Type}",
            });
        }
        log.Information("{What}: {Values}", what, string.Join(" ", parts));
    }
}

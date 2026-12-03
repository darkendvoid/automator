using System;
using System.Collections.Generic;
using Automator.Core.GameData;
using FFXIVClientStructs.FFXIV.Client.UI;
using Dalamud.Game.Network.Structures;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Client.UI.Info;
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
public sealed unsafe class MarketScreens : IDisposable
{
    public const string SearchWindow = "ItemSearch";
    public const string ListingsWindow = "ItemSearchResult";

    /// <summary>Listings arrive from the server in pages of ten; this long with no new page means they're all in.</summary>
    private static readonly TimeSpan PageQuiet = TimeSpan.FromMilliseconds(1200);

    private readonly GameUi ui;
    private readonly IMarketBoard board;
    private readonly IPluginLog log;
    private readonly object gate = new();

    // Listings Dalamud read from the server's replies, for the item last opened.
    private uint expected;
    private readonly List<BoardListing> offered = new();
    private DateTime lastPage = DateTime.MinValue;

    public MarketScreens(GameUi ui, IMarketBoard board, IPluginLog log)
    {
        this.ui = ui;
        this.board = board;
        this.log = log;
        board.OfferingsReceived += OnOfferings;
    }

    public void Dispose() => board.OfferingsReceived -= OnOfferings;

    /// <summary>Call just before opening an item's listings: forgets any listings read for an earlier request.</summary>
    public void Expect(uint itemId)
    {
        lock (gate)
        {
            expected = itemId;
            offered.Clear();
            lastPage = DateTime.MinValue;
        }
    }

    private void OnOfferings(IMarketBoardCurrentOfferings offers)
    {
        lock (gate)
        {
            foreach (var l in offers.ItemListings)
            {
                if (l.ItemId != expected || l.ItemQuantity == 0) continue;
                offered.Add(new BoardListing(offered.Count, l.ListingId, l.PricePerUnit, l.ItemQuantity,
                    (long)l.PricePerUnit * l.ItemQuantity + l.TotalTax, l.IsHq));
            }
            lastPage = DateTime.UtcNow;
        }
    }

    /// <summary>The game's item search proxy (through the info module, falling back to the agent's pointer).</summary>
    private static InfoProxyItemSearch* Proxy()
    {
        var module = InfoModule.Instance();
        var proxy = module == null ? null : (InfoProxyItemSearch*)module->GetInfoProxyById(InfoProxyId.ItemSearch);
        if (proxy != null) return proxy;
        var agent = AgentItemSearch.Instance();
        return agent == null ? null : agent->InfoProxyItemSearch;
    }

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
    /// The listings shown for <paramref name="itemId"/>, in the window's order; null while they're still loading.
    /// Read from the game's item search proxy, or else from the server's replies as Dalamud parsed them.
    /// </summary>
    public List<BoardListing>? ListingsOf(uint itemId)
    {
        var fromGame = FromProxy(itemId);
        if (fromGame is { Count: > 0 }) return fromGame;
        lock (gate)
        {
            if (expected == itemId && lastPage != DateTime.MinValue && DateTime.UtcNow - lastPage >= PageQuiet)
                return new List<BoardListing>(offered);
        }
        return fromGame; // empty (truly no listings) or null (still loading)
    }

    /// <summary>What both sources say, for the log when listings don't load.</summary>
    public string Diagnose(uint itemId)
    {
        var module = InfoModule.Instance();
        var viaModule = module == null ? null : (InfoProxyItemSearch*)module->GetInfoProxyById(InfoProxyId.ItemSearch);
        var agent = AgentItemSearch.Instance();
        var viaAgent = agent == null ? null : agent->InfoProxyItemSearch;
        var p = Proxy();
        var proxy = p == null ? "no proxy"
            : $"searchItem {p->SearchItemId}, listings {p->ListingCount}, entries {p->EntryCount}, waiting {p->WaitingForListings}";
        lock (gate)
            return $"want {itemId}; proxy via module {(nint)viaModule:X}, via agent {(nint)viaAgent:X}: {proxy}; " +
                   $"Dalamud offerings for {expected}: {offered.Count} (last page {(lastPage == DateTime.MinValue ? "never" : $"{(DateTime.UtcNow - lastPage).TotalSeconds:0.0}s ago")})";
    }

    private static List<BoardListing>? FromProxy(uint itemId)
    {
        var proxy = Proxy();
        if (proxy == null || proxy->WaitingForListings || proxy->SearchItemId != itemId) return null;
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
    public static bool PromptShows(string prompt, long total) => Numbers(prompt, true).Contains(total.ToString());

    /// <summary>
    /// Whether a purchase prompt is for this many: "Purchase 5 Iron Ore for 1,250 gil?" names the quantity, the
    /// prompt for a single one names none (game text: Addon rows 1963 and 1964).
    /// </summary>
    public static bool PromptQuantity(string prompt, long quantity)
        => quantity <= 1 || Numbers(prompt, false).Contains(quantity.ToString());

    /// <summary>
    /// The numbers in a text. With <paramref name="grouped"/>, separators inside a number are skipped ("1,234" and
    /// "1 234" are 1234); without, every non-digit ends one (quantities are written without separators).
    /// </summary>
    private static string[] Numbers(string text, bool grouped)
    {
        var digits = new System.Text.StringBuilder();
        foreach (var c in text)
        {
            if (char.IsDigit(c)) digits.Append(c);
            else if (!grouped || c is not (',' or '.' or ' ' or '\u00A0' or '\u202F')) digits.Append('|');
        }
        return digits.ToString().Split('|', StringSplitOptions.RemoveEmptyEntries);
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
                AtkValueType.String or AtkValueType.ManagedString or AtkValueType.ConstString => $"[{i}]s'{GameUi.Text(v.String.Value)}'",
                _ => $"[{i}]{v.Type}",
            });
        }
        log.Information("{What}: {Values}", what, string.Join(" ", parts));
    }
}

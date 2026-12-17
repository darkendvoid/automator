using Automator.Core.GameData;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Automator.Core.Buying;
using Automator.Core.Market;
using Automator.Integrations.Lifestream;
using Dalamud.Plugin.Services;

namespace Automator.Core.Sequencing.Run;

/// <summary>
/// The Buy list's market board rows. Asks Universalis for prices first (for rows with no max price, the cap is a
/// multiple of the recent average; cross-world, also where each item is cheapest). Then, world by world: changes
/// world at the chosen city's aetheryte with Lifestream, walks to that city's market board, and for each item
/// searches it, opens its listings and buys the cheapest at or under the cap until the bags hold the amount (or the
/// gil runs out). The home world comes last, buying whatever is still short there, so the character ends at home.
/// A purchase is only confirmed when the game's prompt shows the total the listing should cost.
/// </summary>
public sealed unsafe class MarketStepRun : IStepRun
{
    private static readonly TimeSpan PriceTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan WorldTimeout = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan WindowTimeout = TimeSpan.FromSeconds(10);

    /// <summary>The market board refuses requests that come too fast.</summary>
    private static readonly TimeSpan RequestGap = TimeSpan.FromSeconds(3);

    private enum Phase { Prices, World, Visit, Search, Results, Listings, Confirm, Bought, Leave, Home, Finished }

    public sealed record Row(BuyEntry Entry, BuyableItem Item);

    private sealed class Want
    {
        public required BuyEntry Entry { get; init; }
        public required BuyableItem Item { get; init; }
        public long Cap { get; set; }
        public int Need => Math.Max(0, Entry.Amount - Have);

        /// <summary>How many in the bags count towards the amount (high quality only, for an HQ-only row).</summary>
        public int Have => ShopScreens.Count(Entry.ItemId, Entry.HqOnly);

        /// <summary>" HQ" for an HQ-only row, to put after counts.</summary>
        public string Hq => Entry.HqOnly ? " HQ" : "";
    }

    private sealed record Trip(string World, List<Want> Items);

    private readonly IReadOnlyList<Row> rows;
    private readonly VendorCatalog catalog;
    private readonly MarketScreens screens;
    private readonly ShopScreens shops;
    private readonly ShopExit exit;
    private readonly LifestreamIpc lifestream;
    private readonly IObjectTable objects;
    private readonly Func<VendorSpot, Func<bool>, IStepRun> visitNpc;
    private readonly ICondition condition;
    private DateTime? queuedSince;
    private readonly Configuration config;
    private readonly IPluginLog pluginLog;
    private readonly Action<LogLevel, string> log;
    private readonly RunStats stats;

    private Phase phase;
    private DateTime phaseSince;
    private bool reportedSlowLeave;
    private static readonly TimeSpan SlowLeave = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan LeaveLimit = TimeSpan.FromSeconds(15);
    private DateTime nextAction;
    private DateTime lastRequest;
    private Task<Dictionary<uint, ItemPrices>>? pricing;
    private Dictionary<uint, ItemPrices> prices = new();
    private readonly List<Want> wants = new();
    private readonly List<Trip> trips = new();
    private int tripIndex;
    private int itemIndex;
    private IStepRun? sub;
    private bool worldRequested;
    private string? homeWorld;
    private BoardListing? pending;
    private int countBefore;
    private int mismatches;
    private bool failed;
    private long gilAtStart;
    private bool started;
    private long spentRecorded;
    private readonly Dictionary<uint, int> haveAtStart = new();
    private readonly Dictionary<uint, int> bought = new();

    /// <summary>Items a purchase was confirmed for: only these can have had a late arrival.</summary>
    private readonly HashSet<uint> pendingIds = new();

    /// <summary>Listings bought already: never clicked again, even if a stale copy of the list still shows them.</summary>
    private readonly HashSet<ulong> boughtListings = new();

    public MarketStepRun(IReadOnlyList<Row> rows, VendorCatalog catalog, MarketScreens screens, ShopScreens shops, ShopExit exit,
        LifestreamIpc lifestream, IObjectTable objects, Func<VendorSpot, Func<bool>, IStepRun> visitNpc, ICondition condition, Configuration config,
        IPluginLog pluginLog, RunStats stats, Action<LogLevel, string> log)
    {
        this.rows = rows;
        this.catalog = catalog;
        this.screens = screens;
        this.shops = shops;
        this.exit = exit;
        this.lifestream = lifestream;
        this.objects = objects;
        this.visitNpc = visitNpc;
        this.condition = condition;
        this.config = config;
        this.pluginLog = pluginLog;
        this.log = log;
        this.stats = stats;
    }

    public string Status { get; private set; } = "";
    public string? Message { get; private set; }

    private City City => config.MarketCity;

    // ---------------------------------------------------------------- lifecycle

    public void Start(DateTime now)
    {
        failed = false;
        sub = null;
        // Once, not again on Resume (which starts over from here): the step's spending counts from its very start.
        if (!started)
        {
            started = true;
            gilAtStart = ShopScreens.Gil();
        }
        wants.Clear();
        foreach (var r in rows)
        {
            var w = new Want { Entry = r.Entry, Item = r.Item };
            haveAtStart.TryAdd(r.Entry.ItemId, w.Have);
            if (w.Need == 0)
            {
                log(LogLevel.Info, $"Already have {w.Have:N0}{w.Hq} {r.Item.Name} (want {r.Entry.Amount:N0})");
                continue;
            }
            wants.Add(w);
        }
        if (wants.Count == 0)
        {
            Finish(now);
            return;
        }

        var dc = DataCenter();
        if (dc == null)
        {
            Fail("Couldn't tell which data center the character is on.");
            return;
        }
        // Prices are needed for caps (rows without a max) and, cross-world, for where to go.
        if (config.MarketCrossWorld || wants.Any(w => w.Entry.MaxPrice <= 0))
        {
            Status = "Looking up prices on Universalis";
            var ids = wants.Select(w => w.Entry.ItemId).ToList();
            pricing = Task.Run(() => Universalis.Fetch(dc, ids));
            Enter(Phase.Prices, now);
            return;
        }
        Plan(now);
    }

    public StepOutcome Tick(DateTime now)
    {
        if (failed) return StepOutcome.Failed;
        if (phase == Phase.Finished) return StepOutcome.Done;
        if (phase is not (Phase.Visit or Phase.Prices) && now < nextAction) return StepOutcome.Running;
        try
        {
            return phase switch
            {
                Phase.Prices => TickPrices(now),
                Phase.World => TickWorld(now),
                Phase.Home => TickWorld(now),
                Phase.Visit => TickVisit(now),
                Phase.Search => TickSearch(now),
                Phase.Results => TickResults(now),
                Phase.Listings => TickListings(now),
                Phase.Confirm => TickConfirm(now),
                Phase.Bought => TickBought(now),
                _ => TickLeave(now),
            };
        }
        catch (Exception ex)
        {
            pluginLog.Error(ex, "Market board buying failed");
            return Fail($"Buying on the market board hit an error: {ex.Message}");
        }
    }

    public void Pause()
    {
        sub?.Pause();
        if (lifestream.Busy == true) lifestream.Abort();
        if (AtBoard) exit.Begin(); // close the board's windows (a purchase prompt gets No)
    }

    /// <summary>At the market board, with its windows (or a purchase prompt) possibly open.</summary>
    private bool AtBoard => phase is Phase.Search or Phase.Results or Phase.Listings or Phase.Confirm or Phase.Bought or Phase.Leave;

    /// <summary>Starts over: needs are read from the bags again; prices already fetched are kept.</summary>
    public void Resume(DateTime now)
    {
        sub = null;
        if (prices.Count > 0 && wants.Count > 0)
        {
            Plan(now);
            return;
        }
        Start(now);
    }

    public void Stop()
    {
        sub?.Stop();
        if (lifestream.Busy == true) lifestream.Abort();
        if (AtBoard) exit.Begin();
        if (phase != Phase.Finished) Reconcile();
    }

    // ---------------------------------------------------------------- planning

    private StepOutcome TickPrices(DateTime now)
    {
        Status = "Looking up prices on Universalis";
        if (pricing == null) return Fail("Price lookup lost.");
        if (!pricing.IsCompleted)
        {
            if (now - phaseSince < PriceTimeout) return StepOutcome.Running;
            log(LogLevel.Warning, "Universalis didn't answer in time");
        }
        else if (pricing.IsFaulted)
        {
            log(LogLevel.Warning, $"Universalis lookup failed: {pricing.Exception?.GetBaseException().Message}");
        }
        else
        {
            prices = pricing.Result;
        }
        pricing = null;
        Plan(now);
        return StepOutcome.Running;
    }

    /// <summary>Caps for each row, then which world each item is bought on.</summary>
    private void Plan(DateTime now)
    {
        trips.Clear();
        var home = HomeWorld();
        if (home == null)
        {
            Fail("Couldn't tell the character's home world.");
            return;
        }

        var buyable = new List<Want>();
        foreach (var w in wants)
        {
            if (w.Need == 0) continue;
            var p = prices.GetValueOrDefault(w.Entry.ItemId);
            if (w.Entry.MaxPrice > 0) w.Cap = w.Entry.MaxPrice;
            else if (p != null && p.Average(w.Entry.HqOnly) > 0)
                w.Cap = (long)Math.Ceiling(p.Average(w.Entry.HqOnly) * Math.Max(1f, config.MarketAverageMultiple));
            else
            {
                log(LogLevel.Warning, $"Not buying {w.Item.Name}: it has no max price and Universalis has no recent{w.Hq} average for it");
                continue;
            }
            buyable.Add(w);
        }
        if (buyable.Count == 0)
        {
            Finish(now);
            return;
        }

        if (!config.MarketCrossWorld || prices.Count == 0)
        {
            if (config.MarketCrossWorld) log(LogLevel.Warning, "No Universalis prices: buying everything on the home world");
            trips.Add(new Trip(home, buyable));
        }
        else
        {
            PlanCrossWorld(home, buyable);
        }

        foreach (var t in trips)
            log(LogLevel.Info, $"Market board on {t.World}: {string.Join(", ", t.Items.Select(i => $"{i.Need:N0}×{i.Hq} {i.Item.Name} (≤ {i.Cap:N0} each)"))}");
        tripIndex = 0;
        BeginTrip(now);
    }

    /// <summary>
    /// Each item goes to the world that fills it cheapest by Universalis's listings; a world that saves less than
    /// the Settings minimum over the home world (for items home can fill too) is dropped. The home world is the
    /// last trip and buys whatever is still short.
    /// </summary>
    private void PlanCrossWorld(string home, List<Want> items)
    {
        var byWorld = new Dictionary<string, List<(Want Want, long Cost, long HomeCost)>>();
        foreach (var w in items)
        {
            var listings = (prices.GetValueOrDefault(w.Entry.ItemId)?.Listings ?? []).Where(l => l.Hq || !w.Entry.HqOnly);
            var costs = listings.GroupBy(l => l.World)
                .Select(g => (World: g.Key, Fill: Fill(g, w.Need, w.Cap)))
                .Where(x => x.Fill.Filled >= w.Need && visitable(x.World))
                .ToList();
            var homeCost = costs.FirstOrDefault(c => c.World == home).Fill.Cost;
            if (costs.Count == 0) continue; // nowhere has enough under the cap: home tries with live listings
            var best = costs.MinBy(c => c.Fill.Cost);
            if (best.World == home) continue;
            if (!byWorld.TryGetValue(best.World, out var list)) byWorld[best.World] = list = new();
            list.Add((w, best.Fill.Cost, homeCost));
        }

        foreach (var (world, list) in byWorld.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            var homeCanFill = list.All(i => i.HomeCost > 0);
            var saving = list.Sum(i => i.HomeCost - i.Cost);
            if (homeCanFill && saving < config.MarketMinSaving)
            {
                log(LogLevel.Info, $"Not going to {world}: it saves only {saving:N0} gil");
                continue;
            }
            trips.Add(new Trip(world, list.Select(i => i.Want).ToList()));
        }
        trips.Add(new Trip(home, items));

        bool visitable(string world) => world == home || lifestream.CanVisit(world) != false;
    }

    /// <summary>What getting <paramref name="need"/> on one world costs, buying whole listings at or under the cap.</summary>
    private static (int Filled, long Cost) Fill(IEnumerable<WorldListing> listings, int need, long cap)
    {
        var usable = listings.Where(l => l.UnitPrice <= cap).Select(l => (l.Quantity, l.UnitPrice * l.Quantity)).ToList();
        var plan = MarketMath.CheapestCover(usable, need);
        return (plan.Quantity, plan.Cost);
    }

    // ---------------------------------------------------------------- worlds and the board

    private void BeginTrip(DateTime now)
    {
        if (tripIndex >= trips.Count)
        {
            Finish(now);
            return;
        }
        var trip = trips[tripIndex];
        if (trip.Items.All(i => i.Need == 0))
        {
            tripIndex++;
            BeginTrip(now);
            return;
        }
        itemIndex = 0;
        worldRequested = false;
        if (CurrentWorld() == trip.World)
        {
            BeginVisit(now);
            return;
        }
        Enter(Phase.World, now);
    }

    /// <summary>To the current trip's world (<see cref="Phase.World"/>) or, once done, back home (<see cref="Phase.Home"/>).</summary>
    private StepOutcome TickWorld(DateTime now)
    {
        var goingHome = phase == Phase.Home;
        var world = goingHome ? homeWorld! : trips[tripIndex].World;
        Status = goingHome ? $"Returning to {world}" : $"Travelling to {world}";
        if (CurrentWorld() == world && objects.LocalPlayer != null && lifestream.Busy != true)
        {
            if (goingHome)
            {
                log(LogLevel.Info, $"Back on {world}");
                Enter(Phase.Finished, now);
            }
            else
            {
                BeginVisit(now);
            }
            return StepOutcome.Running;
        }
        // The World Visit queue can take a while: its time doesn't count, up to a limit.
        if (WorldTravel.Queued(condition))
        {
            queuedSince ??= now;
            phaseSince = now;
            if (now - queuedSince > WorldTravel.QueueLimit)
                return Fail($"Still in the World Visit queue for {world} after {WorldTravel.QueueLimit.TotalMinutes:0} minutes.");
            Status = $"Travelling to {world}: in the World Visit queue ({(now - queuedSince.Value).TotalMinutes:0} min)";
            return Wait(now, 1000);
        }
        queuedSince = null;
        if (now - phaseSince > WorldTimeout) return Fail(goingHome ? $"Couldn't get back to {world} in time." : $"Couldn't get to {world} in time.");
        if (!worldRequested)
        {
            if (lifestream.Busy == true) return Wait(now, 1000);
            if (!lifestream.ChangeWorld(world, Cities.Gateway(City)))
                return Fail(goingHome ? $"Lifestream wouldn't travel back to {world}." : $"Lifestream wouldn't travel to {world}.");
            log(LogLevel.Info, goingHome ? $"Returning to {world}, the home world" : $"Travelling to {world} for the market board");
            worldRequested = true;
            return Wait(now, 3000);
        }
        return Wait(now, 1000);
    }

    private void BeginVisit(DateTime now)
    {
        var board = catalog.MarketBoardsIn(Cities.Zone(City))
            .Select(b => (Board: b, Point: VendorRoutes.Best(b, out var d), Distance: d))
            .Where(b => b.Point != null)
            .OrderBy(b => b.Distance)
            .Select(b => b.Board)
            .FirstOrDefault();
        if (board == null)
        {
            Fail($"No market board found in {Cities.Name(City)} (or no attuned aetheryte there).");
            return;
        }
        sub = visitNpc(board, () => screens.Search() != null);
        sub.Start(now);
        Enter(Phase.Visit, now);
    }

    private StepOutcome TickVisit(DateTime now)
    {
        var outcome = sub!.Tick(now);
        Status = sub.Status;
        if (outcome == StepOutcome.Failed) return Fail(sub.Message ?? "Couldn't get to the market board.");
        if (outcome != StepOutcome.Done) return StepOutcome.Running;
        sub = null;
        NextItem(now);
        return StepOutcome.Running;
    }

    // ---------------------------------------------------------------- buying an item

    private Want? Current => tripIndex < trips.Count && itemIndex < trips[tripIndex].Items.Count ? trips[tripIndex].Items[itemIndex] : null;

    /// <summary>The next item of this trip still short, or leaving the board when there's none.</summary>
    private void NextItem(DateTime now)
    {
        var trip = trips[tripIndex];
        while (itemIndex < trip.Items.Count && trip.Items[itemIndex].Need == 0) itemIndex++;
        mismatches = 0;
        if (itemIndex >= trip.Items.Count)
        {
            reportedSlowLeave = false;
            Enter(Phase.Leave, now);
            return;
        }
        Enter(Phase.Search, now);
    }

    private StepOutcome TickSearch(DateTime now)
    {
        var w = Current!;
        Status = $"Searching for {w.Item.Name}";
        // Back to the search window: the previous item's listings may still be open.
        var open = screens.Listings();
        if (open != null)
        {
            open->Close(true);
            return Wait(now, 500);
        }
        var search = screens.Search();
        if (search == null)
        {
            if (now - phaseSince > WindowTimeout) return Fail("The market board's search window closed.");
            return StepOutcome.Running;
        }
        if (!MarketScreens.RunSearch(search, w.Item.Name)) return Fail("Couldn't type into the market board's search box.");
        Enter(Phase.Results, now);
        return Wait(now, 800);
    }

    private StepOutcome TickResults(DateTime now)
    {
        var w = Current!;
        var search = screens.Search();
        if (search == null) return Fail("The market board's search window closed.");
        var index = MarketScreens.SearchResults().IndexOf(w.Entry.ItemId);
        if (index < 0)
        {
            if (now - phaseSince < TimeSpan.FromSeconds(5)) return StepOutcome.Running;
            MarketScreens.Describe(search, "ItemSearch (item not in results)", pluginLog);
            log(LogLevel.Warning, $"Not buying {w.Item.Name}: the market board's search didn't find it");
            return SkipItem(now);
        }
        if (now - lastRequest < RequestGap) return StepOutcome.Running;
        screens.Expect(w.Entry.ItemId);
        if (!MarketScreens.OpenResult(search, index)) return Fail("Couldn't open the item's listings.");
        lastRequest = now;
        Enter(Phase.Listings, now);
        return Wait(now, 1000);
    }

    private StepOutcome TickListings(DateTime now)
    {
        var w = Current!;
        Status = $"Reading the listings for {w.Item.Name}";
        var addon = screens.Listings();
        var listings = addon == null ? null : screens.ListingsOf(w.Entry.ItemId)?.Where(l => l.Hq || !w.Entry.HqOnly).ToList();
        if (listings == null)
        {
            if (now - phaseSince < WindowTimeout) return StepOutcome.Running;
            if (addon != null) MarketScreens.Describe(addon, "ItemSearchResult (listings didn't load)", pluginLog);
            pluginLog.Warning("Market listings didn't load: {State}", screens.Diagnose(w.Entry.ItemId));
            log(LogLevel.Warning, $"Not buying {w.Item.Name}: its listings didn't load");
            return SkipItem(now);
        }

        var need = w.Need;
        if (need == 0) return DoneItem(now);
        var gil = ShopScreens.Gil();
        // Whole listings only, under the cap: by default the set that gets enough for the least gil in all (a 99 stack
        // isn't bought for 4 unless it really is cheapest overall), cheapest each of that set first.
        var underCap = listings.Where(l => l.Each <= w.Cap && !boughtListings.Contains(l.ListingId)).ToList();
        // Only listings the character can pay for and has bag room for: one that doesn't fit isn't a reason to give up
        // on smaller ones that do.
        var room = ShopScreens.RoomFor(w.Entry.ItemId, w.Item.StackSize);
        var usable = underCap.Where(l => l.Total <= gil && l.Quantity <= room).ToList();
        // With a max stack, a bigger listing (up to it) that's cheaper per item wins over buying as few as possible.
        var next = MarketMath.Next(usable.Select(l => ((int)l.Quantity, l.Total)).ToList(), need, w.Entry.MaxStack);
        BoardListing? pick = next is { } n ? usable[n] : null;
        if (pick == null && underCap.Count > 0)
        {
            log(LogLevel.Warning, room <= 0
                ? $"{w.Item.Name}: no room in the bags; {need:N0} still to buy"
                : $"{w.Item.Name}: no listing under the cap fits your gil ({gil:N0}) and bag room ({room:N0}); {need:N0} still to buy");
            return DoneItem(now);
        }
        if (pick == null)
        {
            long? cheapest = listings.Count == 0 ? null : listings.Min(l => l.Each);
            log(LogLevel.Warning, cheapest == null
                ? $"{w.Item.Name}: no{w.Hq} listings on {CurrentWorld()}; {need:N0} still to buy"
                : cheapest > w.Cap
                    ? $"{w.Item.Name}: cheapest on {CurrentWorld()} is {cheapest:N0} gil each, over the {w.Cap:N0} cap; {need:N0} still to buy"
                    : $"{w.Item.Name}: every listing under the cap has been bought; {need:N0} still to buy");
            return DoneItem(now);
        }

        if (!MarketScreens.ClickListing(addon, pick.Value.Index)) return Fail("Couldn't click the market board listing.");
        pending = pick;
        countBefore = w.Have;
        Enter(Phase.Confirm, now);
        return Wait(now, 400);
    }

    private StepOutcome TickConfirm(DateTime now)
    {
        var w = Current!;
        var l = pending!.Value;
        var prompt = shops.YesNo(out var yesno);
        if (prompt == null)
        {
            if (now - phaseSince < TimeSpan.FromSeconds(5)) return StepOutcome.Running;
            log(LogLevel.Warning, $"{w.Item.Name}: the purchase didn't ask to confirm; reading the listings again");
            return Relist(now);
        }
        // The prompt may show the total with or without tax, and (for more than one) the quantity; anything else isn't
        // the listing we picked.
        if ((!MarketScreens.PromptShows(prompt, l.Total) && !MarketScreens.PromptShows(prompt, (long)l.UnitPrice * l.Quantity))
            || !MarketScreens.PromptQuantity(prompt, l.Quantity))
        {
            GameData.GameUi.Fire(yesno.Value, 1);
            pluginLog.Warning("Market purchase prompt \"{Prompt}\" doesn't show the expected {Quantity}× for {Total}", prompt, l.Quantity, l.Total);
            if (++mismatches >= 3)
            {
                log(LogLevel.Warning, $"Not buying {w.Item.Name}: the purchase prompt kept showing a different price than the listing");
                return SkipItem(now);
            }
            return Relist(now);
        }
        GameData.GameUi.Fire(yesno.Value, 0);
        boughtListings.Add(l.ListingId);
        pendingIds.Add(w.Entry.ItemId);
        Enter(Phase.Bought, now);
        return Wait(now, 500);
    }

    private StepOutcome TickBought(DateTime now)
    {
        var w = Current!;
        var l = pending!.Value;
        var count = w.Have;
        if (count > countBefore)
        {
            bought[w.Entry.ItemId] = bought.GetValueOrDefault(w.Entry.ItemId) + (count - countBefore);
            stats.Buy(w.Item.Name, count - countBefore);
            stats.Spend(RunStats.Gil, l.Total);
            spentRecorded += l.Total;
            log(LogLevel.Success, $"Bought {l.Quantity:N0}× {w.Item.Name}{(l.Hq ? " (HQ)" : "")} for {l.Total:N0} gil on {CurrentWorld()} ({count:N0}/{w.Entry.Amount:N0})");
            pending = null;
            return w.Need == 0 ? DoneItem(now) : Relist(now);
        }
        if (now - phaseSince < WindowTimeout) return StepOutcome.Running;
        log(LogLevel.Warning, $"{w.Item.Name}: the purchase didn't arrive (sold to someone else, or the bags are full?)");
        pending = null;
        return Relist(now);
    }

    /// <summary>Reads the item's listings again (they change as things sell), from the search results.</summary>
    private StepOutcome Relist(DateTime now)
    {
        var open = screens.Listings();
        if (open != null) open->Close(true);
        Enter(Phase.Results, now);
        return Wait(now, 800);
    }

    private StepOutcome DoneItem(DateTime now)
    {
        itemIndex++;
        NextItem(now);
        return Wait(now, 300);
    }

    private StepOutcome SkipItem(DateTime now)
    {
        // Not this trip; later trips (the home world) may still try it.
        return DoneItem(now);
    }

    private StepOutcome TickLeave(DateTime now)
    {
        var waiting = shops.Leave(now);
        Status = waiting == null ? "Leaving the market board" : $"Leaving the market board: {waiting}";
        if (waiting != null && now - phaseSince > SlowLeave && !reportedSlowLeave)
        {
            reportedSlowLeave = true;
            pluginLog.Warning("Leaving the market board is taking a while: {What}; {State}", waiting, shops.Diagnose());
        }
        if (waiting != null && now - phaseSince < LeaveLimit) return StepOutcome.Running;
        if (waiting != null) pluginLog.Warning("Gave up leaving the market board after {Seconds}s: {What}; {State}", LeaveLimit.TotalSeconds, waiting, shops.Diagnose());
        else if (reportedSlowLeave) pluginLog.Information("Left the market board after {Seconds:0.0}s", (now - phaseSince).TotalSeconds);
        reportedSlowLeave = false;
        tripIndex++;
        BeginTrip(now);
        return StepOutcome.Running;
    }

    // ---------------------------------------------------------------- helpers

    private string? CurrentWorld() => objects.LocalPlayer?.CurrentWorld.ValueNullable?.Name.ExtractText();

    private string? HomeWorld() => objects.LocalPlayer?.HomeWorld.ValueNullable?.Name.ExtractText();

    private string? DataCenter() => objects.LocalPlayer?.CurrentWorld.ValueNullable?.DataCenter.ValueNullable?.Name.ExtractText();

    /// <summary>
    /// Counts purchases that arrived after their wait ran out (a slow server), so the run's figures match the bags
    /// and the gil. Safe to call more than once.
    /// </summary>
    private void Reconcile()
    {
        foreach (var r in rows)
        {
            var id = r.Entry.ItemId;
            if (!pendingIds.Contains(id) || !haveAtStart.TryGetValue(id, out var start)) continue;
            var late = ShopScreens.Count(id, r.Entry.HqOnly) - start - bought.GetValueOrDefault(id);
            if (late <= 0) continue;
            bought[id] = bought.GetValueOrDefault(id) + late;
            stats.Buy(r.Item.Name, late);
        }
        var lateGil = gilAtStart - ShopScreens.Gil() - spentRecorded;
        if (lateGil > 0 && bought.Values.Sum() > 0)
        {
            stats.Spend(RunStats.Gil, lateGil);
            spentRecorded += lateGil;
        }
    }

    private void Finish(DateTime now)
    {
        Reconcile();
        var spent = gilAtStart - ShopScreens.Gil();
        var short_ = wants.Where(w => w.Need > 0).Select(w => $"{w.Need:N0}× {w.Item.Name}").ToList();
        var got = bought.Where(b => b.Value > 0).Select(b => $"{b.Value:N0}× {rows.FirstOrDefault(r => r.Entry.ItemId == b.Key)?.Item.Name ?? $"item {b.Key}"}").ToList();
        Message = got.Count == 0 && short_.Count == 0
            ? "Market board: nothing to buy."
            : $"Market board: {(got.Count == 0 ? "bought nothing" : $"bought {string.Join(", ", got)} for {spent:N0} gil")}" +
              (short_.Count > 0 ? $"; still short {string.Join(", ", short_)}." : ".");
        // Never leave the character on another world for the next step: back home first.
        homeWorld = HomeWorld();
        if (homeWorld != null && CurrentWorld() is { } here && here != homeWorld)
        {
            worldRequested = false;
            queuedSince = null;
            Enter(Phase.Home, now);
            return;
        }
        Enter(Phase.Finished, now);
    }

    private StepOutcome Fail(string message)
    {
        Message = message;
        failed = true;
        sub?.Stop();
        return StepOutcome.Failed;
    }

    private void Enter(Phase next, DateTime now)
    {
        phase = next;
        phaseSince = now;
    }

    private StepOutcome Wait(DateTime now, int ms)
    {
        nextAction = now + TimeSpan.FromMilliseconds(ms);
        return StepOutcome.Running;
    }
}

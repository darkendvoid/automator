using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Automator.Core.Buying;
using Automator.Core.GameData;
using Automator.Integrations.Lifestream;
using Automator.Integrations.Navigation;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using GameObjectStruct = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;

namespace Automator.Core.Sequencing.Run;

/// <summary>
/// Buy: tops each item on the Buy tab up to its amount from NPC vendors, for gil, Grand Company seals or scrips,
/// or (submersible frames, say) by handing in other items at the housing Material Supplier's exchange, or irregular
/// tomestones at the Itinerant Moogle's (in Limsa Lominsa, Gridania and Ul'dah, reached like any named vendor).
/// Works out who to buy each item from (the row's vendor, or Auto: for gil if any NPC sells it so, the FC
/// house's staff, else a vendor in this zone, else the one nearest an attuned aetheryte; else for seals at the
/// character's own Grand Company's quartermaster; else for scrips at the nearest scrip exchange), then visits
/// each vendor once: teleports to the nearest attuned aetheryte and takes the aethernet to the nearest shard
/// (or goes into the FC house), walks to the NPC (see NavigationIpc), opens its shop or exchange and buys what's
/// missing, 99 at a time. The Material Supplier is the one in the ward of the FC house (Lifestream takes the
/// character to the ward's aetheryte, outside), the nearest of its two spots (main division or subdivision) is walked to.
/// </summary>
public sealed unsafe class BuyStepRun : IStepRun
{
    private static readonly TimeSpan Throttle = TimeSpan.FromMilliseconds(400);
    private static readonly TimeSpan PhaseTimeout = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan WalkTimeout = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan ItemTimeout = TimeSpan.FromSeconds(10);
    private const float InteractRange = 4f;

    /// <summary>Already in the vendor's zone: walk unless an aetheryte or shard is this much closer to it.</summary>
    private const float WalkRatherThanTeleport = 100f;

    private enum Phase { Travel, Locate, Approach, Interact, Shopping, Leave, Finished }

    private enum Buying { Menu, Purchase, Confirm, Delivered }

    private sealed class Visit
    {
        public required string Label { get; init; }
        public required VendorKind Kind { get; init; }
        public VendorSpot? Spot { get; init; }
        public List<(BuyEntry Entry, BuyableItem Item, Deal Deal)> Items { get; } = new();
        public HashSet<uint> Npcs { get; } = new();
    }

    private readonly IReadOnlyList<BuyEntry> list;
    private readonly VendorCatalog catalog;
    private readonly Deals deals;
    private readonly ShopScreens shops;
    private readonly Core.Workshop.WorkshopScreens handOverScreens;
    private readonly ShopExit exit;
    private readonly LifestreamIpc lifestream;
    private readonly NavigationIpc navigation;
    private readonly IObjectTable objects;
    private readonly IClientState clientState;
    private readonly Func<Trip, IStepRun> travelTo;
    private readonly Func<IStepRun> toFcHouse;
    private readonly Func<IStepRun> toSupplier;
    private readonly Func<string> whereNow;
    private readonly Action<LogLevel, string> log;
    private readonly RunStats stats;

    private readonly List<Visit> visits = new();
    private int visitIndex;
    private int itemIndex;
    private Phase phase;
    private DateTime phaseSince;
    private DateTime nextAction;
    private IStepRun? travel;
    private IGameObject? npc;
    private int interactTries;
    private bool interactAgain;
    private DateTime lastProgress;
    private float bestDistance;

    private Buying buying;
    private DateTime itemSince;
    private int countBefore;
    private int pending;
    private int boughtThisItem;
    private string? lastLabel;
    private readonly HashSet<string> triedLabels = new(StringComparer.OrdinalIgnoreCase);

    // Exchanges: which of the seal exchange's tabs is being looked through, how often it was clicked, how far
    // through picking the scrip exchange's page it got, and the quantity the dialog still wants.
    private int tabIndex;
    private int tabClicks;
    private ScripSearch? scripSearch;
    private int dialogQuantity;
    private bool itemDialogDone;

    /// <summary>Handing the cost item over in the Request window an item exchange opens after the trade is picked.</summary>
    private enum HandOver { None, PickerOpened, Picked, Done }

    private HandOver handOver;

    // The exchange row the trade in progress was made from (an item can have one per tomestone).
    private ExchangeOffer? activeOffer;

    /// <summary>At the housing Material Supplier (reached through the FC house's ward, no spot of its own).</summary>
    private bool AtSupplier => Current.Kind == VendorKind.Exchange && Current.Spot == null;
    private int requestRefreshBaseline;
    private DateTime handOverSince;

    // The Material Supplier opens one window for all its exchanges (which one is showing is read from the window's
    // item list): how many times the right one was asked for, and when our own trade was sent.
    private int exchangeTries;
    private DateTime tradeSentAt;

    private int itemsBought;
    private int totalBought;
    private readonly Dictionary<string, (Deal Deal, long Start)> spending = new();
    private bool failed;

    public BuyStepRun(IReadOnlyList<BuyEntry> list, VendorCatalog catalog, Deals deals, ShopScreens shops, ShopExit exit, Core.Workshop.WorkshopScreens handOverScreens,
        LifestreamIpc lifestream, NavigationIpc navigation, IObjectTable objects, IClientState clientState,
        Func<Trip, IStepRun> travelTo, Func<IStepRun> toFcHouse, Func<IStepRun> toSupplier, Func<VendorSpot?> scripNear, Func<string> whereNow, RunStats stats, Action<LogLevel, string> log)
    {
        this.scripNear = scripNear;
        this.list = list;
        this.catalog = catalog;
        this.deals = deals;
        this.shops = shops;
        this.handOverScreens = handOverScreens;
        this.exit = exit;
        this.lifestream = lifestream;
        this.navigation = navigation;
        this.objects = objects;
        this.clientState = clientState;
        this.travelTo = travelTo;
        this.toFcHouse = toFcHouse;
        this.toSupplier = toSupplier;
        this.whereNow = whereNow;
        this.log = log;
        this.stats = stats;
    }

    public string Status { get; private set; } = "";
    public string? Message { get; private set; }

    private Visit Current => visits[visitIndex];

    // ---------------------------------------------------------------- lifecycle

    public void Start(DateTime now)
    {
        spending.Clear();
        if (!catalog.IsReady)
        {
            // Read in the background after loading: wait for it rather than find nothing to buy.
            catalogWaitSince = now;
            Status = "Waiting for the vendor list to load";
            return;
        }
        catalogWaitSince = null;
        Plan();
        BeginVisit(0, now);
    }

    private DateTime? catalogWaitSince;

    /// <summary>What the exchange purchase just asked for should cost: each, and in all.</summary>
    private long[] expectedCost = [];

    /// <summary>How many trades the item exchange was just asked for.</summary>
    private int tradeCount;

    public StepOutcome Tick(DateTime now)
    {
        if (failed) return StepOutcome.Failed;
        if (catalogWaitSince is { } since)
        {
            if (catalog.IsReady) Start(now);
            else if (now - since > TimeSpan.FromMinutes(2)) return Fail("The vendor list didn't finish loading.");
            return StepOutcome.Running;
        }
        if (phase == Phase.Finished) return StepOutcome.Done;
        if (exit.IsActive) return StepOutcome.Running;
        if (phase != Phase.Travel && now < nextAction) return StepOutcome.Running;

        try
        {
            return phase switch
            {
                Phase.Travel => TickTravel(now),
                Phase.Locate => TickLocate(now),
                Phase.Approach => TickApproach(now),
                Phase.Interact => TickInteract(now),
                Phase.Shopping => TickShopping(now),
                _ => TickLeave(now),
            };
        }
        catch (Exception ex)
        {
            return Fail($"Buying hit an error: {ex.Message}");
        }
    }

    public void Pause()
    {
        if (phase == Phase.Travel) travel?.Pause();
        navigation.StopMoving();
        if (shops.InEvent) exit.Begin();
    }

    /// <summary>Starts over: the bags may have changed, so plan again.</summary>
    public void Resume(DateTime now)
    {
        if (catalogWaitSince != null)
        {
            Start(now);
            return;
        }
        // A trip under way is dropped, not resumed: its legs may start from a city the character is no longer in (the
        // aethernet one), so the visit is worked out again from where it is now.
        if (phase == Phase.Travel) travel?.Stop();
        Plan();
        BeginVisit(0, now);
    }

    public void Stop()
    {
        if (phase == Phase.Travel) travel?.Stop();
        navigation.StopMoving();
        if (shops.InEvent) exit.Begin();
    }

    // ---------------------------------------------------------------- planning

    /// <summary>What's missing, and who to buy it from, grouped into one visit per vendor.</summary>
    private void Plan()
    {
        visits.Clear();
        if (!catalog.IsReady)
        {
            log(LogLevel.Warning, "The vendor list is still loading; try again in a moment");
            return;
        }
        var byKey = new Dictionary<string, Visit>();
        foreach (var entry in list.Where(e => e.ItemId != 0))
        {
            var item = catalog.Get(entry.ItemId);
            // An item several exchange rows give (one per tomestone): plan with the one the character can pay for.
            if (item is { ExchangeOptions.Count: > 1 } && item.ExchangeOptions.FirstOrDefault(o => o.Affordable()) is { } payable && payable != item.Exchange)
                item = item.WithExchange(payable, item.ExchangeSpots);
            var name = item?.Name ?? entry.ItemName ?? $"item {entry.ItemId}";
            if (item == null)
            {
                log(LogLevel.Warning, $"Not buying {name}: no NPC Buy can get to sells it for gil");
                continue;
            }
            var deal = deals.For(entry, item, out var why);
            if (deal?.Kind == VendorKind.Market) continue; // the market board part of the step buys (and counts) these
            var have = ShopScreens.Count(entry.ItemId);
            if (have >= entry.Amount)
            {
                log(LogLevel.Info, $"Already have {have:N0} {name} (want {entry.Amount:N0})");
                continue;
            }
            if (deal == null)
            {
                log(LogLevel.Warning, $"Not buying {name}: {why}");
                continue;
            }
            if (deal.Kind == VendorKind.Exchange && item.Exchange is { } trade)
            {
                // The supplier is reached through the FC house's ward, or by standing in any ward: with neither
                // possible the trip would only fail, so say so and leave the row out.
                if (trade.Source == ExchangeSource.MaterialSupplier && !HouseState.InHousingDistrict(clientState))
                {
                    var hasHouse = lifestream.HasFreeCompanyHouse;
                    if (hasHouse == false)
                    {
                        log(LogLevel.Warning, $"Not buying {name}: the Material Supplier is in the housing wards, and this character's Free Company has no house (stand in any housing ward to buy it)");
                        continue;
                    }
                    // Away from the home world Lifestream can't tell, but its trip to the FC house goes home first.
                    if (hasHouse == null && !AwayFromHome())
                    {
                        log(LogLevel.Warning, $"Not buying {name}: the Material Supplier is in the housing wards, and Lifestream doesn't know whether the Free Company has a house; stand in a housing ward to buy it");
                        continue;
                    }
                }
                var short1 = trade.Costs.FirstOrDefault(c => ShopScreens.Count(c.ItemId) < c.Count);
                if (short1 != null)
                {
                    log(LogLevel.Warning, $"Not buying {name}: needs {trade.CostText} in the bags for each; you have {ShopScreens.Count(short1.ItemId):N0} {short1.Name}");
                    continue;
                }
            }
            // Not even one affordable: no trip for it.
            else if (deal.Each > 0 && deal.Have() < deal.Each)
            {
                log(LogLevel.Info, $"Not buying {name}: one costs {deal.Format(deal.Each)}, you have {deal.Have():N0}");
                continue;
            }
            var (key, spot, label) = Choose(entry, item, deal.Kind);
            if (key == null)
            {
                log(LogLevel.Warning, $"Not buying {name}: {label}");
                continue;
            }
            if (!byKey.TryGetValue(key, out var visit))
            {
                byKey[key] = visit = new Visit { Label = label, Kind = deal.Kind, Spot = spot };
                visits.Add(visit);
            }
            visit.Items.Add((entry, item, deal));
            spending.TryAdd(deal.Currency, (deal, deal.Have()));
            if (spot != null) visit.Npcs.Add(spot.NpcId);
            else if (deal.Kind == VendorKind.Exchange) visit.Npcs.UnionWith(item.ExchangeSpots.Select(s => s.NpcId));
            else visit.Npcs.UnionWith(item.HouseNpcs);
        }
        // One shop at a time at the supplier: the exchanges share a window, so items of the same shop go together.
        foreach (var v in visits.Where(v => v.Kind == VendorKind.Exchange))
        {
            var sorted = v.Items.OrderBy(i => i.Item.Exchange?.ShopOrdinal ?? 0).ToList();
            v.Items.Clear();
            v.Items.AddRange(sorted);
        }
        // The supplier last: it's the longest trip, and the other vendors' purchases shouldn't wait on it (or be lost to it).
        var suppliers = visits.Where(v => v.Kind == VendorKind.Exchange).ToList();
        visits.RemoveAll(v => v.Kind == VendorKind.Exchange);
        visits.AddRange(suppliers);
    }

    /// <summary>
    /// Where scrip rows on the nearest exchange go instead: the exchange beside this spot (the collectable appraiser
    /// picked in Settings), when one there trades the item. Null for the nearest.
    /// </summary>
    private readonly Func<VendorSpot?> scripNear;

    /// <summary>The vendor for a row: (visit key, spot or null for the FC house, label), or (null, null, why not).</summary>
    private (string? Key, VendorSpot? Spot, string Label) Choose(BuyEntry entry, BuyableItem item, VendorKind kind)
    {
        if (kind == VendorKind.Exchange)
        {
            if (item.Exchange?.Source != ExchangeSource.Moogle)
                return (BuyEntry.ExchangeVendor, null, "the Material Supplier");
            // The Itinerant Moogle: the one in this city, else the one nearest an attuned aetheryte.
            var moogle = Nearest(item.ExchangeSpots);
            return moogle != null
                ? (moogle.Key, moogle, moogle.Label)
                : (null, null, "none of the Itinerant Moogles (Limsa Lominsa, Gridania, Ul'dah) is near an aetheryte this character has attuned to");
        }
        if (kind == VendorKind.Seals)
        {
            var gc = Currencies.GrandCompany();
            var quartermaster = catalog.Quartermaster(gc);
            return quartermaster != null
                ? (BuyEntry.GcVendor, quartermaster, $"the {Currencies.GrandCompanyName(gc)} quartermaster")
                : (null, null, "couldn't find where the Grand Company's quartermaster stands");
        }
        if (kind == VendorKind.Scrip)
        {
            if (entry.Vendor.StartsWith(BuyEntry.ScripVendor + ":", StringComparison.Ordinal))
            {
                var picked = item.ScripSpots.FirstOrDefault(s => s.Key == entry.Vendor);
                return picked != null ? (picked.Key, picked, picked.Label) : (null, null, "the chosen scrip exchange no longer trades it (pick another)");
            }
            var exchange = BesideAppraiser(item.ScripSpots) ?? Nearest(item.ScripSpots);
            return exchange != null
                ? (exchange.Key, exchange, exchange.Label)
                : (null, null, "none of the scrip exchanges that trade it is near an aetheryte this character has attuned to");
        }

        const string house = "the FC house";
        if (entry.Vendor == BuyEntry.HouseVendor)
            return item.AtHouse ? (BuyEntry.HouseVendor, null, house) : (null, null, "no house staff sells it (pick another vendor)");

        if (entry.Vendor != BuyEntry.AutoVendor)
        {
            var chosen = item.Spots.FirstOrDefault(s => s.Key == entry.Vendor);
            return chosen != null ? (chosen.Key, chosen, chosen.Label) : (null, null, "the chosen vendor no longer sells it (pick another)");
        }

        if (item.AtHouse && lifestream.HasFreeCompanyHouse != false) return (BuyEntry.HouseVendor, null, house);

        var best = Nearest(item.Spots);
        return best != null
            ? (best.Key, best, best.Label)
            : (null, null, "none of its vendors is near an aetheryte this character has attuned to");
    }

    /// <summary>The exchange in the zone of the appraiser picked in Settings (the closest to it), or null.</summary>
    private VendorSpot? BesideAppraiser(IReadOnlyList<VendorSpot> spots)
    {
        var appraiser = scripNear();
        return appraiser == null
            ? null
            : spots.Where(s => s.Territory == appraiser.Territory)
                .OrderBy(s => Vector3.Distance(s.Position, appraiser.Position)).FirstOrDefault();
    }

    /// <summary>One in the zone the character is in (the closest), else the one nearest an attuned aetheryte or shard.</summary>
    private VendorSpot? Nearest(IReadOnlyList<VendorSpot> spots)
    {
        var me = objects.LocalPlayer;
        var local = me == null
            ? null
            : spots.Where(s => s.Territory == clientState.TerritoryType)
                .OrderBy(s => Vector3.Distance(s.Position, me.Position)).FirstOrDefault();
        if (local != null) return local;

        VendorSpot? best = null;
        var bestD = float.MaxValue;
        foreach (var s in spots)
        {
            if (VendorRoutes.Best(s, out var d) == null || d >= bestD) continue;
            best = s;
            bestD = d;
        }
        return best;
    }

    // ---------------------------------------------------------------- phases

    private void BeginVisit(int index, DateTime now)
    {
        visitIndex = index;
        itemIndex = 0;
        npc = null;
        travel = null;
        ResetItem();
        if (visitIndex >= visits.Count)
        {
            Message = Summary();
            Enter(Phase.Finished, now);
            return;
        }

        var visit = Current;
        var spot = visit.Spot;
        if (visit.Kind == VendorKind.Exchange && spot == null)
        {
            travel = toSupplier();
        }
        else if (spot == null)
        {
            travel = toFcHouse();
        }
        else
        {
            var point = VendorRoutes.Best(spot, out bestDistance);
            var me = objects.LocalPlayer;
            var here = me != null && clientState.TerritoryType == spot.Territory;
            var myDistance = me == null ? float.MaxValue
                : Vector2.Distance(new Vector2(me.Position.X, me.Position.Z), new Vector2(spot.Position.X, spot.Position.Z));
            if (point == null && !here)
            {
                SkipVisit(now, $"no attuned aetheryte in {spot.Zone} (the character is in {whereNow()})");
                return;
            }
            if (point != null && !(here && myDistance <= bestDistance + WalkRatherThanTeleport))
            {
                var legs = VendorRoutes.Legs(point, catalog, lifestream, clientState, objects).Select(travelTo).ToList();
                travel = legs.Count == 1 ? legs[0] : new ChainRun(legs, (_, m) => log(LogLevel.Info, m));
            }
        }

        log(LogLevel.Info, $"Buying from {visit.Label}: {string.Join(", ", visit.Items.Select(i => $"{i.Item.Name} ({i.Deal.Format(i.Deal.Each)})"))}");
        // The FC house's staff: the trip into the house says for itself whether it's needed.
        if (spot != null)
            log(LogLevel.Info, travel == null
                ? $"Already in {spot.Zone}, no teleport needed for {spot.NpcName}"
                : $"Travelling from {whereNow()} to {spot.Zone} for {spot.NpcName}");
        else if (visit.Kind == VendorKind.Exchange)
            log(LogLevel.Info, HouseState.InHousingDistrict(clientState)
                ? "Already in a housing district, no teleport needed for the Material Supplier"
                : $"Travelling from {whereNow()} to the FC house's ward for the Material Supplier");
        if (travel != null)
        {
            travel.Start(now);
            Enter(Phase.Travel, now);
        }
        else
        {
            Enter(Phase.Locate, now);
        }
    }

    private StepOutcome TickTravel(DateTime now)
    {
        var outcome = travel!.Tick(now);
        Status = travel.Status;
        if (outcome == StepOutcome.Running) return outcome;
        if (outcome == StepOutcome.Failed)
        {
            var why = travel.Message ?? $"Couldn't get to {Current.Label}.";
            // The trip into the FC house says where the character is already.
            if (Current.Spot != null || Current.Kind == VendorKind.Exchange) why += $" (the character is in {whereNow()})";
            // The supplier is last and optional: a failed trip costs only its own rows, not the rest of the step.
            if (Current.Kind == VendorKind.Exchange)
            {
                travel = null;
                SkipVisit(now, why);
                return StepOutcome.Running;
            }
            return Fail(why);
        }
        Enter(Phase.Locate, now);
        return StepOutcome.Running;
    }

    /// <summary>Find the NPC; for a vendor at a known spot, walk towards it until the NPC shows up.</summary>
    private StepOutcome TickLocate(DateTime now)
    {
        var me = objects.LocalPlayer;
        if (me == null) return StepOutcome.Running;
        npc = FindNpc(me.Position);
        if (npc != null)
        {
            Enter(Phase.Approach, now);
            return StepOutcome.Running;
        }

        var spot = Current.Spot;
        if (AtSupplier)
        {
            // The supplier of the ward the character stands in: the nearer of its main division and subdivision spots.
            spot = Current.Items.SelectMany(i => i.Item.ExchangeSpots).Where(s => s.Territory == clientState.TerritoryType)
                .OrderBy(s => Vector3.Distance(s.Position, me.Position)).FirstOrDefault();
            if (spot == null)
            {
                SkipVisit(now, "the character isn't in a housing district, so there's no Material Supplier to walk to");
                return StepOutcome.Running;
            }
        }
        if (spot == null)
        {
            // In the house the staff are there or not.
            if (now - phaseSince > TimeSpan.FromSeconds(8))
                SkipVisit(now, "none of the house's staff sells it (hire a junkmonger, or pick another vendor)");
            Status = "Looking for the vendor in the FC house";
            return StepOutcome.Running;
        }

        var distance = Vector3.Distance(me.Position, spot.Position);
        Status = $"Walking to {spot.NpcName} ({distance:0} y)";
        if (distance < 8 && now - phaseSince > TimeSpan.FromSeconds(5))
        {
            SkipVisit(now, $"{spot.NpcName} isn't where the game data puts them");
            return StepOutcome.Running;
        }
        return Walk(now, spot.Position, 3f, AtSupplier
            ? $"{navigation.Name} couldn't find a path from the FC estate's aetheryte to the Material Supplier (the ward's mesh may not be built yet: wait for {navigation.Name}, or walk there and run Buy again)"
            : null);
    }

    private StepOutcome TickApproach(DateTime now)
    {
        var me = objects.LocalPlayer;
        if (me == null) return StepOutcome.Running;
        npc = FindNpc(me.Position) ?? npc;
        if (npc == null)
        {
            Enter(Phase.Locate, now);
            return StepOutcome.Running;
        }
        var distance = Vector3.Distance(me.Position, npc.Position);
        Status = $"Walking to {npc.Name} ({distance:0.0} y)";
        if (distance <= InteractRange)
        {
            navigation.StopMoving();
            interactTries = 0;
            Enter(Phase.Interact, now);
            Wait(now, 500);
            return StepOutcome.Running;
        }
        return Walk(now, npc.Position, InteractRange - 1.5f);
    }

    /// <summary>Keeps the character walking to a point; skips the visit when it gets nowhere.</summary>
    private StepOutcome Walk(DateTime now, Vector3 to, float range, string? noPath = null)
    {
        if (phase is Phase.Locate or Phase.Approach && now - phaseSince > WalkTimeout)
        {
            SkipVisit(now, AtSupplier ? "couldn't walk to the Material Supplier in time" : "couldn't walk there in time");
            return StepOutcome.Running;
        }
        if (navigation.Moving)
        {
            lastProgress = now;
            return StepOutcome.Running;
        }
        if (navigation.MeshProgress is { } progress)
        {
            // The first visit to a zone: the zone's navmesh is built before it can walk anywhere.
            Status = progress >= 0 ? $"{navigation.Name} is mapping this zone ({progress:P0})" : $"Waiting for {navigation.Name} to map this zone";
            lastProgress = now;
            phaseSince = phaseSince.AddMilliseconds(Throttle.TotalMilliseconds); // don't count it against the walk
            Wait(now);
            return StepOutcome.Running;
        }
        if (!navigation.MoveCloseTo(to, range))
        {
            if (now - lastProgress > TimeSpan.FromSeconds(15))
                SkipVisit(now, noPath ?? $"{navigation.Name} couldn't find a path to the vendor");
        }
        else
        {
            lastProgress = now;
        }
        Wait(now, 1500);
        return StepOutcome.Running;
    }

    private StepOutcome TickInteract(DateTime now)
    {
        Status = $"Talking to {npc?.Name}";
        if (WindowOpen() || shops.Menu() != null || shops.InEvent)
        {
            buying = Buying.Menu;
            itemSince = now;
            Enter(Phase.Shopping, now);
            return StepOutcome.Running;
        }
        if (npc == null || interactTries >= 4)
        {
            SkipVisit(now, "the vendor didn't answer");
            return StepOutcome.Running;
        }
        interactTries++;
        TargetSystem.Instance()->InteractWithObject((GameObjectStruct*)npc.Address, false);
        Wait(now, 2000);
        return StepOutcome.Running;
    }

    private StepOutcome TickShopping(DateTime now)
    {
        if (itemIndex >= Current.Items.Count)
        {
            interactAgain = false;
            Enter(Phase.Leave, now);
            return StepOutcome.Running;
        }
        var (entry, item, deal) = Current.Items[itemIndex];
        return buying switch
        {
            Buying.Menu => OpenShop(now, item),
            Buying.Purchase => Purchase(now, entry, item, deal),
            Buying.Confirm => Confirm(now, item),
            _ => AwaitDelivery(now, entry, item),
        };
    }

    /// <summary>Through the NPC's menus to the shop that sells the item.</summary>
    private StepOutcome OpenShop(DateTime now, BuyableItem item)
    {
        if (WindowOpen())
        {
            SetBuying(Buying.Purchase, now);
            return StepOutcome.Running;
        }
        Status = $"Opening the shop for {item.Name}";
        if (now - itemSince > PhaseTimeout) return SkipItem(now, "the shop didn't open");

        var menu = shops.Menu();
        if (menu is { } m)
        {
            var labels = Current.Kind == VendorKind.Exchange && item.Exchange is { } trade
                ? new HashSet<string>(trade.MenuLabels.Prepend(trade.ShopName), StringComparer.OrdinalIgnoreCase)
                : catalog.MenuLabels(npc?.BaseId ?? 0, item.ItemId);
            var index = m.Entries.FindIndex(e => labels.Contains(e) && !triedLabels.Contains(e));
            if (index < 0 && Current.Kind == VendorKind.Exchange && item.Exchange is { } offer
                && offer.ShopOrdinal < m.Entries.Count && !triedLabels.Contains(m.Entries[offer.ShopOrdinal]))
            {
                // The menu's text isn't the shop's name in this game language: the shops come in the order the NPC lists them.
                index = offer.ShopOrdinal;
                log(LogLevel.Info, $"The {offer.VendorName}'s menu has no \"{offer.ShopName}\" entry (it offers: {string.Join(" | ", m.Entries)}); trying entry {index + 1}");
            }
            if (index < 0)
                return SkipItem(now, $"the vendor's menu has no shop for it (it offers: {string.Join(" | ", m.Entries)})");
            lastLabel = m.Entries[index];
            GameUi.Fire(m.Addon.Value, index);
            Wait(now, 700);
            return StepOutcome.Running;
        }
        // Dialogue before the menu: click through it.
        if (shops.AdvanceTalk(now)) return StepOutcome.Running;
        if (!shops.InEvent && now - itemSince > TimeSpan.FromSeconds(3))
        {
            // The conversation ended without a shop: talk to the NPC again.
            interactTries = 0;
            Enter(Phase.Interact, now);
        }
        return StepOutcome.Running;
    }

    private StepOutcome Purchase(DateTime now, BuyEntry entry, BuyableItem item, Deal deal)
    {
        if (!WindowOpen())
        {
            SetBuying(Buying.Menu, now);
            return StepOutcome.Running;
        }

        var have = ShopScreens.Count(item.ItemId);
        var need = entry.Amount - have;
        if (need <= 0) return NextItem(now, item);
        if (Current.Kind == VendorKind.Exchange && item.Exchange != null && shops.ExchangeItem() is var window && window != null
            && ShopScreens.ExchangeEntries(window) > 0 && !item.AllExchanges.Any(o => ShopScreens.ExchangeIsShop(window, o)))
        {
            // The window is up but its list isn't this item's shop (the one before's, or one the supplier opened by
            // itself): close it and ask the supplier for the right one.
            if (++exchangeTries > 3) return SkipItem(now, $"couldn't open the {item.Exchange.VendorName}'s exchange for it");
            interactAgain = true;
            Enter(Phase.Leave, now);
            return StepOutcome.Running;
        }
        Status = $"Buying {item.Name}: {have:N0} / {entry.Amount:N0}";
        return Current.Kind switch
        {
            VendorKind.Seals => PurchaseForSeals(now, item, have, need),
            VendorKind.Scrip => PurchaseForScrips(now, item, deal, have, need),
            VendorKind.Exchange => PurchaseForExchange(now, item, have, need),
            _ => PurchaseForGil(now, item, have, need),
        };
    }

    private StepOutcome PurchaseForGil(DateTime now, BuyableItem item, int have, int need)
    {
        var shop = shops.Shop();
        var row = ShopScreens.FindRow(shop, item.ItemId, out var price);
        if (row < 0)
        {
            // A vendor whose shop opened straight away (no menu) has no other shop to try.
            if (lastLabel == null) return SkipItem(now, "the vendor's shop doesn't offer it");
            // This shop doesn't have it: try the NPC's other shops.
            triedLabels.Add(lastLabel);
            interactAgain = true;
            Enter(Phase.Leave, now);
            return StepOutcome.Running;
        }

        var room = ShopScreens.RoomFor(item.ItemId, item.StackSize);
        var gil = ShopScreens.Gil();
        var quantity = (int)Math.Min(Math.Min(need, ShopScreens.MaxPerPurchase), room);
        if (price > 0) quantity = (int)Math.Min(quantity, gil / price);
        if (quantity <= 0)
            return SkipItem(now, room <= 0 ? "no room left in the bags" : $"out of gil ({price:N0} each, {gil:N0} left)");

        countBefore = have;
        pending = quantity;
        shops.Buy(row, quantity);
        SetBuying(Buying.Confirm, now);
        Wait(now, 250);
        return StepOutcome.Running;
    }

    /// <summary>At the quartermaster: the item's rank and category tab (then the others), then trade.</summary>
    private StepOutcome PurchaseForSeals(DateTime now, BuyableItem item, int have, int need)
    {
        var addon = shops.SealExchange();
        var offer = Deals.SealOffer(item, out var whyNot);
        if (offer == null) return SkipItem(now, whyNot ?? "the quartermaster doesn't trade it");
        var rank = Currencies.GrandCompanyRank();
        if (rank < offer.Rank) return SkipItem(now, $"it needs Grand Company rank {offer.Rank} (the character is rank {rank})");

        var rows = ShopScreens.SealRows(addon);
        var index = rows.FindIndex(r => r.ItemId == item.ItemId);
        if (index < 0)
        {
            var tabs = SealTabs(offer);
            if (tabIndex >= tabs.Count)
            {
                shops.Describe(addon, ShopScreens.SealWindow);
                return SkipItem(now, "it isn't in any of the quartermaster's lists");
            }
            var (rankTab, categoryTab) = tabs[tabIndex];
            Status = $"Looking for {item.Name} in the exchange's lists";
            // Showing that tab already (or it won't switch): on to the next.
            if (ShopScreens.ShowSealTab(addon, rankTab, categoryTab) || ++tabClicks > 3)
            {
                tabIndex++;
                tabClicks = 0;
            }
            Wait(now, 600);
            return StepOutcome.Running;
        }

        var row = rows[index];
        var seals = Currencies.Seals();
        var room = ShopScreens.RoomFor(item.ItemId, item.StackSize);
        var quantity = (int)Math.Min(Math.Min(need, ShopScreens.MaxPerPurchase), room);
        if (!row.Stackable && !row.OpensDialog) quantity = Math.Min(quantity, 1);
        if (row.Seals > 0) quantity = (int)Math.Min(quantity, seals / row.Seals);
        if (quantity <= 0)
            return SkipItem(now, room <= 0 ? "no room left in the bags" : $"not enough seals ({row.Seals:N0} each, {seals:N0} left)");

        countBefore = have;
        pending = quantity;
        expectedCost = [row.Seals, row.Seals * (long)quantity];
        dialogQuantity = row.OpensDialog ? quantity : 0;
        ShopScreens.BuySeals(addon, row, quantity);
        SetBuying(Buying.Confirm, now);
        Wait(now, 400);
        return StepOutcome.Running;
    }

    /// <summary>The seal exchange's tabs to look through: where the game data puts the item first, then the rest.</summary>
    private static List<(int Rank, int Category)> SealTabs(SealOffer offer)
    {
        var first = ShopScreens.SealTab(offer.Tier, offer.SubCategory);
        var tabs = new List<(int, int)> { first };
        for (var c = 0; c < ShopScreens.SealCategoryTabs; c++)
            if (c != first.Category) tabs.Add((first.Rank, c));
        for (var r = 0; r < ShopScreens.SealRankTabs; r++)
        {
            if (r == first.Rank) continue;
            for (var c = 0; c < ShopScreens.SealCategoryTabs; c++) tabs.Add((r, c));
        }
        return tabs;
    }

    /// <summary>At a scrip exchange: the item's category and shop (the two drop-downs), then trade.</summary>
    private StepOutcome PurchaseForScrips(DateTime now, BuyableItem item, Deal deal, int have, int need)
    {
        var addon = shops.ScripExchange();
        var offer = item.Scrip!;
        var shopId = catalog.ScripShopOf(npc?.BaseId ?? 0);
        if (!offer.Routes.TryGetValue(shopId, out var route))
            return SkipItem(now, "this scrip exchange doesn't trade it (pick another)");

        // Already showing? Otherwise find it: the window lists only what this character has unlocked. An item also
        // traded for another scrip is always looked for, so it's bought from a list that takes the right one.
        var index = offer.OtherLists.Count == 0 ? ShopScreens.ScripRows(addon).IndexOf(item.ItemId) : -1;
        if (index < 0)
        {
            scripSearch ??= new ScripSearch(shopId, item.ItemId, route, offer.OtherLists);
            var state = scripSearch.Tick(addon, out index, out var waitMs);
            Status = $"Looking for {item.Name} in the exchange ({scripSearch.Where})";
            if (state == ScripSearchState.NotFound)
            {
                shops.Describe(addon, ShopScreens.ScripWindow);
                return SkipItem(now, "it isn't in any of this exchange's lists this character can see (not unlocked yet?)");
            }
            if (state == ScripSearchState.Searching)
            {
                Wait(now, waitMs);
                return StepOutcome.Running;
            }
        }

        var scrips = deal.Have();
        var per = (int)offer.PerPurchase;
        var room = ShopScreens.RoomFor(item.ItemId, item.StackSize);
        var purchases = (int)Math.Min(Math.Min((need + per - 1) / per, ShopScreens.MaxPerPurchase), room / per);
        if (offer.Cost > 0) purchases = (int)Math.Min(purchases, scrips / offer.Cost);
        if (purchases <= 0)
            return SkipItem(now, room < per ? "no room left in the bags" : $"not enough {deal.Currency} ({offer.Cost:N0} each, {scrips:N0} left)");

        countBefore = have;
        pending = purchases * per;
        expectedCost = [offer.Cost, offer.Cost * (long)purchases];
        ShopScreens.BuyScrips(addon, index, purchases);
        SetBuying(Buying.Confirm, now);
        Wait(now, 400);
        return StepOutcome.Running;
    }

    /// <summary>
    /// At the Material Supplier's exchange: hands in the cost items for as many of the item as the bags hold the cost
    /// for (and have room for), up to what's wanted.
    /// </summary>
    private StepOutcome PurchaseForExchange(DateTime now, BuyableItem item, int have, int need)
    {
        var addon = shops.ExchangeItem();
        // Of the rows that give it, one of the shop on screen: one the character can pay for if there is one.
        var inWindow = item.AllExchanges.Where(o => ShopScreens.ExchangeIsShop(addon, o, exact: true)).ToList();
        if (inWindow.Count == 0) inWindow = item.AllExchanges.Where(o => ShopScreens.ExchangeIsShop(addon, o)).ToList();
        var offer = inWindow.FirstOrDefault(o => o.Affordable()) ?? inWindow.FirstOrDefault() ?? item.Exchange!;
        activeOffer = offer;
        // The window fills its list a moment after it opens.
        if (ShopScreens.ExchangeEntries(addon) == 0)
        {
            if (now - itemSince > TimeSpan.FromSeconds(5))
            {
                shops.Describe(addon, ShopScreens.ExchangeWindow, 3600);
                return SkipItem(now, $"the {offer.VendorName}'s exchange window stayed empty");
            }
            return StepOutcome.Running;
        }
        var row = ShopScreens.ExchangeRow(addon, offer);
        if (row < 0)
        {
            shops.Describe(addon, ShopScreens.ExchangeWindow, 3600);
            return SkipItem(now, $"the \"{offer.ShopName}\" exchange doesn't list it (not unlocked yet?)");
        }

        var per = Math.Max(1, offer.ReceiveCount);
        var room = ShopScreens.RoomFor(item.ItemId, item.StackSize);
        var trades = (int)Math.Min(Math.Min((need + per - 1) / per, ShopScreens.MaxPerPurchase), room / per);
        ExchangeCost? limit = null;
        foreach (var c in offer.Costs)
        {
            var affordable = ShopScreens.Count(c.ItemId) / Math.Max(1, c.Count);
            if (affordable >= trades) continue;
            trades = affordable;
            limit = c;
        }
        if (trades <= 0)
        {
            if (limit == null) return SkipItem(now, "no room left in the bags");
            var held = ShopScreens.Count(limit.ItemId);
            // Some bought already: the rest isn't a failure, only a shortfall to report.
            if (boughtThisItem > 0)
            {
                log(LogLevel.Warning, $"{item.Name}: out of {limit.Name} ({need:N0} short of {Current.Items[itemIndex].Entry.Amount:N0})");
                return NextItem(now, item);
            }
            return SkipItem(now, $"needs {limit.Count:N0} {limit.Name} in the bags for each; you have {held:N0}");
        }

        // The Material Supplier takes the part through a Request window, one stack per trade: one frame at a time,
        // and the loop comes back for the next. The Moogle's exchange may ask how many instead.
        if (offer.Source == ExchangeSource.MaterialSupplier) trades = Math.Min(trades, 1);
        else dialogQuantity = trades;
        countBefore = have;
        pending = trades * per;
        expectedCost = [offer.Costs[0].Count, offer.Costs[0].Count * (long)trades];
        tradeCount = trades;
        tradeSentAt = now;
        handOver = HandOver.None;
        ShopScreens.BuyExchange(addon, row, trades);
        SetBuying(Buying.Confirm, now);
        Wait(now, 400);
        return StepOutcome.Running;
    }

    private StepOutcome Confirm(DateTime now, BuyableItem item)
    {
        if (ShopScreens.Count(item.ItemId) > countBefore)
        {
            SetBuying(Buying.Delivered, now);
            return StepOutcome.Running;
        }
        if (Current.Kind != VendorKind.Gil)
        {
            // The exchanges may ask for the quantity, or show the item, before (or instead of) a question.
            if (dialogQuantity > 0 && shops.SetQuantity(dialogQuantity))
            {
                dialogQuantity = 0;
                Wait(now, 500);
                return StepOutcome.Running;
            }
            if (!itemDialogDone && shops.ConfirmItemDialog())
            {
                itemDialogDone = true;
                Wait(now, 500);
                return StepOutcome.Running;
            }
            if (Current.Kind == VendorKind.Exchange && HandOverCost(now, item) is { } handing)
                return handing;
        }

        var prompt = shops.YesNo(out var yesno);
        if (prompt == null)
            return now - itemSince > ItemTimeout ? SkipItem(now, "the purchase didn't go through") : StepOutcome.Running;

        bool ours;
        if (Current.Kind == VendorKind.Gil)
        {
            var shop = shops.Shop();
            ours = (shop != null && shop->TransactionItemId == item.ItemId) || prompt.Contains(item.Name, StringComparison.OrdinalIgnoreCase);
        }
        else
        {
            // The exchange asking about the trade just made: "Exchange 1,000 seals for ...?" (it names the item or the
            // currency, and what it costs: each or in all), or that the character can't equip it yet. Anything else,
            // a different price included, is unexpected.
            var costShown = expectedCost.Any(c => c > 0 && Core.Market.MarketScreens.PromptShows(prompt, c));
            ours = shops.IsExchangeWarning(prompt)
                   || (costShown && (prompt.Contains(item.Name, StringComparison.OrdinalIgnoreCase)
                                     || prompt.Contains(Current.Items[itemIndex].Deal.Currency, StringComparison.OrdinalIgnoreCase)))
                   // An item exchange names what's handed in and what's given, with no price to check.
                   || (Current.Kind == VendorKind.Exchange && ExchangePromptIsOurs(prompt, item, now));
            if (ours && !prompt.Contains(item.Name, StringComparison.OrdinalIgnoreCase))
                log(LogLevel.Info, $"Answered Yes to \"{prompt}\"");
        }
        GameUi.Fire(yesno.Value, ours ? 0 : 1);
        if (!ours) return SkipItem(now, $"an unexpected question came up (\"{prompt}\"), answered No");
        SetBuying(Buying.Delivered, now);
        Wait(now, 250);
        return StepOutcome.Running;
    }

    /// <summary>Whether the character is visiting another world (null-safe: false when it can't tell).</summary>
    private bool AwayFromHome()
    {
        var me = objects.LocalPlayer;
        return me != null && me.CurrentWorld.RowId != 0 && me.CurrentWorld.RowId != me.HomeWorld.RowId;
    }

    /// <summary>
    /// The item exchange asks for the cost item through a Request window, like the workshop's hand-ins: click its
    /// slot to open the item picker, pick the stack (the picker lists only items the trade takes), wait for the slot
    /// to fill (the window refreshes), then press Hand Over. Returns null when there's nothing to do here (no Request
    /// window, or already handed over), so Confirm goes on to the question and the delivery.
    /// </summary>
    private StepOutcome? HandOverCost(DateTime now, BuyableItem item)
    {
        if (handOver == HandOver.Done) return null;
        var request = handOverScreens.RequestReady();
        switch (handOver)
        {
            case HandOver.None:
                if (request == null) return null;
                Status = $"Handing over {(activeOffer ?? item.Exchange!).Costs[0].Name} for {item.Name}";
                Core.Workshop.WorkshopScreens.OpenItemPicker(request);
                handOver = HandOver.PickerOpened;
                handOverSince = now;
                Wait(now, 300);
                return StepOutcome.Running;
            case HandOver.PickerOpened:
            {
                var picker = handOverScreens.PickerReady();
                if (picker == null)
                {
                    // The picker didn't come up: click the slot again (the first click can land before the window's ready).
                    if (request != null && now - handOverSince > TimeSpan.FromSeconds(3))
                    {
                        Core.Workshop.WorkshopScreens.OpenItemPicker(request);
                        handOverSince = now;
                    }
                    return StepOutcome.Running;
                }
                requestRefreshBaseline = handOverScreens.RequestRefreshes;
                Core.Workshop.WorkshopScreens.PickFirstStack(picker);
                handOver = HandOver.Picked;
                handOverSince = now;
                Wait(now, 300);
                return StepOutcome.Running;
            }
            case HandOver.Picked:
                // The Request window refreshes once the item is in its slot.
                if (request == null || handOverScreens.RequestRefreshes <= requestRefreshBaseline) return StepOutcome.Running;
                Core.Workshop.WorkshopScreens.HandOver(request);
                handOver = HandOver.Done;
                Wait(now, 500);
                return StepOutcome.Running;
        }
        return null;
    }

    /// <summary>
    /// Whether a Yes/No question is the one the item exchange asks about the trade just sent. It must come within
    /// seconds of our trade (Confirm only runs then), and name what's given or handed in, or the number of trades or
    /// items, in the game's own text. Names are matched by their stems because some languages inflect them in a
    /// sentence (German endings, say) and a Japanese prompt puts them first; a question naming none of these, and
    /// no matching number, isn't ours.
    /// </summary>
    private bool ExchangePromptIsOurs(string prompt, BuyableItem item, DateTime now)
    {
        if (now - tradeSentAt > TimeSpan.FromSeconds(15)) return false;
        var offer = activeOffer ?? item.Exchange!;
        if (NameShown(prompt, item.Name) || offer.Costs.Any(c => NameShown(prompt, c.Name))) return true;
        var per = Math.Max(1, offer.ReceiveCount);
        return Core.Market.MarketScreens.PromptQuantity(prompt, tradeCount) && tradeCount > 1
               || Core.Market.MarketScreens.PromptShows(prompt, (long)tradeCount * per)
               || offer.Costs.Any(c => Core.Market.MarketScreens.PromptShows(prompt, (long)tradeCount * c.Count));
    }

    /// <summary>Whether a text shows an item's name, or its stem (the name without its last few letters: inflected forms).</summary>
    private static bool NameShown(string text, string name)
    {
        if (name.Length == 0) return false;
        if (text.Contains(name, StringComparison.OrdinalIgnoreCase)) return true;
        var stem = name.Length > 8 ? name[..^3] : name.Length > 5 ? name[..^2] : name;
        return stem.Length >= 4 && text.Contains(stem, StringComparison.OrdinalIgnoreCase);
    }

    private StepOutcome AwaitDelivery(DateTime now, BuyEntry entry, BuyableItem item)
    {
        var count = ShopScreens.Count(item.ItemId);
        var shop = shops.Shop();
        var settled = shop == null || !shop->WaitingForTransactionToFinish;
        if (count >= countBefore + pending || (count > countBefore && settled))
        {
            boughtThisItem += count - countBefore;
            SetBuying(Buying.Purchase, now);
            Wait(now);
            return StepOutcome.Running;
        }
        return now - itemSince > ItemTimeout ? SkipItem(now, "the purchase didn't arrive") : StepOutcome.Running;
    }

    private StepOutcome TickLeave(DateTime now)
    {
        Status = "Leaving the vendor";
        if (shops.Leave(now) != null && now - phaseSince < PhaseTimeout) return StepOutcome.Running;
        if (interactAgain && itemIndex < Current.Items.Count)
        {
            interactAgain = false;
            interactTries = 0;
            SetBuying(Buying.Menu, now);
            Enter(Phase.Interact, now);
            return StepOutcome.Running;
        }
        BeginVisit(visitIndex + 1, now);
        return StepOutcome.Running;
    }

    // ---------------------------------------------------------------- helpers

    /// <summary>The nearest targetable NPC of this visit's vendors.</summary>
    private IGameObject? FindNpc(Vector3 from)
        => objects.Where(o => o.ObjectKind == ObjectKind.EventNpc && o.IsTargetable && Current.Npcs.Contains(o.BaseId))
            .OrderBy(o => Vector3.DistanceSquared(o.Position, from))
            .FirstOrDefault();

    private StepOutcome NextItem(DateTime now, BuyableItem item)
    {
        if (boughtThisItem > 0)
        {
            itemsBought++;
            totalBought += boughtThisItem;
            Record(boughtThisItem);
            log(LogLevel.Success, $"Bought {boughtThisItem:N0} {item.Name} (now {ShopScreens.Count(item.ItemId):N0})");
        }
        itemIndex++;
        ResetItem();
        if (itemIndex >= Current.Items.Count)
        {
            interactAgain = false;
            Enter(Phase.Leave, now);
            return StepOutcome.Running;
        }
        // The next item may be in this same shop; if not, Purchase goes back through the NPC.
        SetBuying(WindowOpen() ? Buying.Purchase : Buying.Menu, now);
        Wait(now);
        return StepOutcome.Running;
    }

    private StepOutcome SkipItem(DateTime now, string why)
    {
        var (_, item, _) = Current.Items[itemIndex];
        log(LogLevel.Warning, $"Stopped buying {item.Name}: {why}");
        var bought = boughtThisItem;
        if (bought > 0)
        {
            itemsBought++;
            totalBought += bought;
            Record(bought);
            log(LogLevel.Success, $"Bought {bought:N0} {item.Name} (now {ShopScreens.Count(item.ItemId):N0})");
        }
        boughtThisItem = 0;
        itemIndex++;
        ResetItem();
        interactAgain = itemIndex < Current.Items.Count;
        Enter(Phase.Leave, now);
        return StepOutcome.Running;
    }

    /// <summary>The current item's purchases, for the Dashboard's run figures.</summary>
    private void Record(int bought)
    {
        var (_, item, deal) = Current.Items[itemIndex];
        stats.Buy(item.Name, bought);
        // Each is the price of one purchase, which can hand over several (some scrip items come in bundles).
        stats.Spend(deal.Currency, bought * deal.Each / Math.Max(1, deal.PerPurchase));
    }

    private void SkipVisit(DateTime now, string why)
    {
        log(LogLevel.Warning, $"Skipped {Current.Label} ({string.Join(", ", Current.Items.Select(i => i.Item.Name))}): {why}");
        navigation.StopMoving();
        itemIndex = Current.Items.Count;
        interactAgain = false;
        Enter(Phase.Leave, now);
    }

    private void ResetItem()
    {
        boughtThisItem = 0;
        lastLabel = null;
        triedLabels.Clear();
        buying = Buying.Menu;
        tabIndex = 0;
        tabClicks = 0;
        scripSearch = null;
        dialogQuantity = 0;
        itemDialogDone = false;
        handOver = HandOver.None;
        activeOffer = null;
        exchangeTries = 0;
    }

    /// <summary>The trade window this visit's vendor opens: the Shop, the seal, scrip or item exchange.</summary>
    private bool WindowOpen() => Current.Kind switch
    {
        VendorKind.Seals => shops.SealExchange() != null,
        VendorKind.Scrip => shops.ScripExchange() != null,
        VendorKind.Exchange => shops.ExchangeItem() != null,
        _ => shops.Shop() != null,
    };

    private string Summary()
    {
        if (totalBought == 0) return "Buy: nothing needed buying.";
        var spent = spending.Values
            .Select(s => (s.Deal, Amount: s.Start - s.Deal.Have()))
            .Where(s => s.Amount > 0)
            .Select(s => s.Deal.Format(s.Amount))
            .ToList();
        var cost = spent.Count == 0 ? "" : $" for {string.Join(", ", spent)}";
        return $"Buy: bought {totalBought:N0} of {itemsBought} item{(itemsBought == 1 ? "" : "s")}{cost}.";
    }

    private StepOutcome Fail(string message)
    {
        Message = message;
        failed = true;
        navigation.StopMoving();
        if (shops.InEvent) exit.Begin();
        return StepOutcome.Failed;
    }

    private void SetBuying(Buying next, DateTime now)
    {
        buying = next;
        itemSince = now;
    }

    private void Enter(Phase next, DateTime now)
    {
        phase = next;
        phaseSince = now;
        lastProgress = now;
    }

    private void Wait(DateTime now, int ms = 0) => nextAction = now + (ms > 0 ? TimeSpan.FromMilliseconds(ms) : Throttle);
}

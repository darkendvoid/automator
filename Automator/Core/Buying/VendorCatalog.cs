using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Dalamud.Plugin.Services;
using Lumina.Data.Files;
using Lumina.Data.Parsing.Layer;
using Lumina.Excel;
using Lumina.Excel.Sheets;

namespace Automator.Core.Buying;

/// <summary>
/// An aetheryte or aethernet shard as a place to arrive at: where it stands (X/Z, from its map marker), and
/// the main aetheryte to teleport to first (itself for a main aetheryte).
/// </summary>
public sealed record AetherPoint(uint AetheryteId, uint MainId, uint PlaceNameId, uint Territory, Vector2 Position, string Name)
{
    public bool IsMain => AetheryteId == MainId;
}

/// <summary>
/// What a vendor takes: gil (a Shop), Grand Company seals (a quartermaster) or scrips (a scrip exchange); or a
/// collectable appraiser, who takes collectables for scrips; or the housing Material Supplier's item-for-item
/// exchange (<see cref="Exchange"/>: one item handed in for another, no currency).
/// </summary>
public enum VendorKind { Gil, Seals, Scrip, Appraiser, Market, Bell, Exchange }

/// <summary>A vendor NPC standing at a fixed spot in a zone, with the aetherytes and shards of that zone.</summary>
public sealed record VendorSpot(VendorKind Kind, uint NpcId, string NpcName, uint Territory, string Zone, Vector3 Position, IReadOnlyList<AetherPoint> Points)
{
    /// <summary>How a Buy row names this vendor (see <see cref="BuyEntry.Vendor"/>).</summary>
    public string Key => $"{Kind switch { VendorKind.Scrip => "scrip", VendorKind.Seals => "gc", VendorKind.Appraiser => "appraiser", VendorKind.Market => "board", VendorKind.Bell => "bell", VendorKind.Exchange => "exchange", _ => "npc" }}:{NpcId}:{Territory}";

    public string Label => $"{NpcName} ({Zone})";
}

/// <summary>What an item exchange asks for one trade: how many of which item.</summary>
public sealed record ExchangeCost(uint ItemId, string Name, int Count);

/// <summary>
/// One row of an item-for-item exchange (a SpecialShop whose costs are items, such as the Material Supplier's
/// "Submersible Frames"): what one trade gives and costs, which shop it is, and where it sits in the window.
/// </summary>
/// <param name="ShopId">The SpecialShop row.</param>
/// <param name="ShopName">The shop's name, which is also its entry in the supplier's menu.</param>
/// <param name="ShopOrdinal">Which of the supplier's shops it is (0 is the first shop the NPC opens): the menu entry's place when the name doesn't match.</param>
/// <param name="Row">The row's place in the window by the game data (empty rows left out); the window's own list wins when it can be read.</param>
/// <param name="ShopItems">Everything the shop gives, to find a row in the window by its item.</param>
public sealed record ExchangeOffer(uint ShopId, string ShopName, int ShopOrdinal, int Row, uint ReceiveItem, int ReceiveCount,
    IReadOnlyList<ExchangeCost> Costs, IReadOnlySet<uint> ShopItems)
{
    /// <summary>"1 Shark-class Bow", "2 Althyk Lavender and 1 Voidrake".</summary>
    public string CostText => string.Join(" and ", Costs.Select(c => $"{c.Count:N0} {c.Name}"));

    /// <summary>Who trades it: the housing Material Supplier or the Itinerant Moogle in the cities.</summary>
    public ExchangeSource Source { get; init; } = ExchangeSource.MaterialSupplier;

    /// <summary>Everything the shop gives, row by row in its order (an item twice when two currencies buy it).</summary>
    public IReadOnlyList<uint> ShopList { get; init; } = [];

    /// <summary>Which of the shop's rows giving this item it is (0: the first): the window lists each such row.</summary>
    public int Occurrence { get; init; }

    /// <summary>Other menu entries leading to the shop (the NPC's own first menu).</summary>
    public IReadOnlyList<string> MenuLabels { get; init; } = [];

    /// <summary>Whether the character holds what one trade costs.</summary>
    public bool Affordable() => Costs.All(c => ShopScreens.Count(c.ItemId) >= c.Count);

    public string VendorName => Source == ExchangeSource.Moogle ? "Itinerant Moogle" : "Material Supplier";
}

/// <summary>The NPCs with an item-for-item exchange Buy can use.</summary>
public enum ExchangeSource
{
    /// <summary>In every housing ward, reached through the FC house's ward.</summary>
    MaterialSupplier,

    /// <summary>The Itinerant Moogle in Limsa Lominsa, Gridania and Ul'dah: irregular tomestones for goods.</summary>
    Moogle,
}

/// <summary>An item a Grand Company's quartermaster trades for seals, and where it is in the exchange window.</summary>
public sealed record SealOffer(byte GrandCompany, uint Seals, uint Rank, int Tier, int SubCategory);

/// <summary>Where an item is in a scrip exchange's window: the category (page) and the shop under it (sub-page, from 1).</summary>
/// <summary>
/// Where an item sits in a scrip exchange window by the game data: the category (first drop-down, from 0) and
/// shop (second, from 1), and their names. A character sees only what it has unlocked, so the names count.
/// </summary>
public sealed record ScripRoute(int Page, int SubPage, string CategoryName, string ListName);

/// <summary>
/// An item scrip exchanges trade for scrips: which scrip (the game's currency number, turned into the scrip
/// item with <see cref="Currencies.ScripItem"/>), how many, how many come per purchase, and where it is in
/// each scrip exchange window (by InclusionShop row).
/// </summary>
public sealed record ScripOffer(byte Currency, uint Cost, uint PerPurchase, IReadOnlyDictionary<uint, ScripRoute> Routes)
{
    /// <summary>
    /// Exchange lists (by name) that trade the item for a different scrip or price: never bought from. A few items
    /// (Pellitory, Wool Top, Flannel, New World Macrame) are on both the crafters' and the gatherers' lists.
    /// </summary>
    public IReadOnlySet<string> OtherLists { get; init; } = new HashSet<string>();
}

/// <summary>
/// A collectable the collectable appraisers take: on which tab of their window (0-7 the crafters in Recipe
/// CraftType order, 8 Miner, 9 Botanist, 10 Fisher), the collectability each reward tier needs, and the
/// scrips each tier pays (the game's currency number, see <see cref="Currencies.ScripItem"/>).
/// </summary>
public sealed record CollectableInfo(uint ItemId, string Name, int Tab, int Low, int Mid, int High, byte Currency,
    int LowReward, int MidReward, int HighReward, uint RequiredQuest)
{
    public bool Crafted => Tab <= 7;

    /// <summary>The scrips one with this collectability earns, 0 when it's below the lowest tier.</summary>
    public int Reward(int collectability)
    {
        if (High > 0 && collectability >= High) return HighReward;
        if (Mid > 0 && collectability >= Mid) return MidReward;
        return collectability >= Low ? LowReward : 0;
    }
}

/// <summary>A collectable appraiser, and the quest that lets the character trade with them (0 for none).</summary>
public sealed record Appraiser(VendorSpot Spot, uint Quest);

/// <summary>An item NPCs sell, for gil, seals or scrips, and where.</summary>
public sealed class BuyableItem
{
    public required uint ItemId { get; init; }
    public required string Name { get; init; }

    /// <summary>Gil each, as the shops charge; 0 when no NPC sells it for gil.</summary>
    public required int Price { get; init; }

    public required int StackSize { get; init; }

    /// <summary>Gil vendors at fixed spots that can be reached by aetheryte (the zone has one).</summary>
    public required IReadOnlyList<VendorSpot> Spots { get; init; }

    /// <summary>House staff that sell it (a junkmonger, say), hired into houses: found inside the FC house.</summary>
    public required IReadOnlySet<uint> HouseNpcs { get; init; }

    /// <summary>For seals, by Grand Company (1 Maelstrom, 2 Twin Adder, 3 Immortal Flames).</summary>
    public required IReadOnlyDictionary<byte, SealOffer> Seals { get; init; }

    /// <summary>For scrips, or null.</summary>
    public ScripOffer? Scrip { get; init; }

    /// <summary>The scrip exchanges that trade it (when <see cref="Scrip"/> is set).</summary>
    public required IReadOnlyList<VendorSpot> ScripSpots { get; init; }

    /// <summary>It can be bought on the market board (it has a market category and can be traded).</summary>
    public bool Marketable { get; init; }

    /// <summary>The item-for-item exchange (the Material Supplier's or the Itinerant Moogle's) that gives it, or null.</summary>
    public ExchangeOffer? Exchange { get; init; }

    /// <summary>
    /// Every exchange row that gives it, <see cref="Exchange"/> among them (the Moogle's shops have a row for each
    /// tomestone that buys it, and two versions of its newest shop): the one used is picked by what the character holds
    /// and which shop the window shows.
    /// </summary>
    public IReadOnlyList<ExchangeOffer> ExchangeOptions { get; init; } = [];

    public IReadOnlyList<ExchangeOffer> AllExchanges => ExchangeOptions.Count > 0 ? ExchangeOptions : Exchange == null ? [] : [Exchange];

    /// <summary>The Material Suppliers (one per housing district, main division and subdivision) that open it.</summary>
    public IReadOnlyList<VendorSpot> ExchangeSpots { get; init; } = [];

    /// <summary>Some NPC sells it, for gil, seals or scrips, or trades it for other items.</summary>
    public bool FromNpc => ForGil || Seals.Count > 0 || ForScrips || ForExchange;

    public bool ForExchange => Exchange != null && ExchangeSpots.Count > 0;

    public bool AtHouse => HouseNpcs.Count > 0;

    public bool ForGil => Price > 0 && (Spots.Count > 0 || AtHouse);

    public bool ForScrips => Scrip != null && ScripSpots.Count > 0;

    /// <summary>The same item, marked as sold on the market board too.</summary>
    public BuyableItem WithMarket() => new()
    {
        ItemId = ItemId, Name = Name, Price = Price, StackSize = StackSize, Spots = Spots, HouseNpcs = HouseNpcs,
        Seals = Seals, Scrip = Scrip, ScripSpots = ScripSpots, Marketable = true, Exchange = Exchange, ExchangeSpots = ExchangeSpots,
        ExchangeOptions = ExchangeOptions,
    };

    /// <summary>The same item, marked as given by an item exchange too.</summary>
    public BuyableItem WithExchange(ExchangeOffer offer, IReadOnlyList<VendorSpot> spots, IReadOnlyList<ExchangeOffer>? options = null) => new()
    {
        ItemId = ItemId, Name = Name, Price = Price, StackSize = StackSize, Spots = Spots, HouseNpcs = HouseNpcs,
        Seals = Seals, Scrip = Scrip, ScripSpots = ScripSpots, Marketable = Marketable, Exchange = offer, ExchangeSpots = spots,
        ExchangeOptions = options ?? ExchangeOptions,
    };
}

/// <summary>
/// What NPCs sell, built from the game data on a background thread the first time it's needed: the gil shops
/// (GilShop / GilShopItem), which NPCs open them (directly or through a PreHandler or a TopicSelect menu), the
/// Grand Company quartermasters' seal exchanges (GCScripShopItem), the scrip exchanges (InclusionShop, its
/// categories and their SpecialShops, for the scrips collectables are turned in for), where all those NPCs
/// stand (the Level sheet and each zone's planevent and planner layouts), and the aetherytes and aethernet shards of every
/// zone (map markers).
/// </summary>
public sealed class VendorCatalog
{
    private readonly IDataManager data;
    private readonly IPluginLog log;
    private Task<Built>? loading;

    public VendorCatalog(IDataManager data, IPluginLog log, DirectoryInfo? cacheDir = null)
    {
        this.data = data;
        this.log = log;
        cacheFile = cacheDir == null ? null : new FileInfo(Path.Combine(cacheDir.FullName, "layout-cache.json"));
    }

    // ---------------------------------------------------------------- layout cache
    //
    // Where NPCs and market boards stand comes from every zone's layout files, hundreds of them, which takes
    // seconds and competes with the game and other plugins for the game data. It only changes with a game patch,
    // so it's kept in a file keyed by the game data's version and read back on later loads.

    /// <summary>Bump when what the layout scans find changes, so old caches are thrown away.</summary>
    private const int LayoutCacheFormat = 4;

    private readonly FileInfo? cacheFile;
    private LayoutCache? layoutCache;
    private bool layoutCacheDirty;

    private sealed class LayoutCache
    {
        public int Format { get; set; }
        public string Game { get; set; } = "";
        /// <summary>Vendor NPCs in the planevent / planner layouts: [npc, territory, x, y, z].</summary>
        public List<double[]> Npcs { get; set; } = new();
        /// <summary>Market boards: [eobj, territory, x, y, z].</summary>
        public List<double[]> Boards { get; set; } = new();
        /// <summary>Summoning bells in the cities: [eobj, territory, x, y, z].</summary>
        public List<double[]> Bells { get; set; } = new();
    }

    /// <summary>The game data's version (the base game's and each expansion's).</summary>
    private string GameVersion()
    {
        try
        {
            return string.Join(";", data.GameData.Repositories.OrderBy(r => r.Key, StringComparer.Ordinal).Select(r => $"{r.Key}={r.Value.Version}"));
        }
        catch
        {
            return "";
        }
    }

    private void LoadLayoutCache()
    {
        var game = GameVersion();
        layoutCache = null;
        if (cacheFile == null || game.Length == 0) return;
        try
        {
            cacheFile.Refresh();
            if (!cacheFile.Exists) return;
            var cached = System.Text.Json.JsonSerializer.Deserialize<LayoutCache>(File.ReadAllText(cacheFile.FullName));
            if (cached != null && cached.Format == LayoutCacheFormat && cached.Game == game) layoutCache = cached;
        }
        catch (Exception ex)
        {
            log.Debug(ex, "Reading the layout cache failed; scanning the layouts again");
            DebugLog.Throttled(ex, "Reading the layout cache failed; scanning the layouts again", "Reading the layout cache failed; scanning the layouts again");
        }
    }

    private void SaveLayoutCache(LayoutCache cache)
    {
        if (cacheFile == null || cache.Game.Length == 0) return;
        try
        {
            File.WriteAllText(cacheFile.FullName, System.Text.Json.JsonSerializer.Serialize(cache));
        }
        catch (Exception ex)
        {
            log.Debug(ex, "Writing the layout cache failed");
            DebugLog.Throttled(ex, "Writing the layout cache failed", "Writing the layout cache failed");
        }
    }

    private sealed class Built
    {
        public Dictionary<uint, BuyableItem> Items { get; } = new();

        /// <summary>For each vendor NPC: its gil shops and the menu entries that lead to each.</summary>
        public Dictionary<uint, List<(uint Shop, string[] Labels)>> NpcShops { get; } = new();

        public Dictionary<uint, HashSet<uint>> ShopItems { get; } = new();

        public Dictionary<uint, AetherPoint> Points { get; } = new();

        /// <summary>Scrip exchange NPCs: the InclusionShop each opens and the menu entry that leads to it.</summary>
        public Dictionary<uint, (uint Shop, string Label)> ScripNpcs { get; } = new();

        /// <summary>Grand Company (1-3) to its quartermaster NPC.</summary>
        public Dictionary<byte, uint> Quartermasters { get; } = new();

        public Dictionary<byte, VendorSpot> QuartermasterSpots { get; } = new();

        /// <summary>Collectable appraiser NPCs and the quest each needs.</summary>
        public Dictionary<uint, uint> AppraiserNpcs { get; } = new();

        /// <summary>The CollectablesShop the appraisers open.</summary>
        public uint AppraiserShop { get; set; }

        public List<Appraiser> Appraisers { get; } = new();

        public Dictionary<uint, CollectableInfo> Collectables { get; } = new();

        /// <summary>Market boards in the cities (not the housing districts').</summary>
        public List<VendorSpot> MarketBoards { get; } = new();
        public List<VendorSpot> Bells { get; } = new();

        /// <summary>The Material Suppliers (ENpc rows) and what their item exchanges give, by item.</summary>
        public HashSet<uint> Suppliers { get; } = new();
        public Dictionary<uint, ExchangeOffer> Exchanges { get; } = new();
        public List<VendorSpot> SupplierSpots { get; } = new();

        /// <summary>The Itinerant Moogles (ENpc rows) and their tomestone exchanges' rows, by item.</summary>
        public HashSet<uint> Moogles { get; } = new();
        public Dictionary<uint, List<ExchangeOffer>> MoogleOffers { get; } = new();
        public List<VendorSpot> MoogleSpots { get; } = new();
    }

    /// <summary>False until built; the first call starts building.</summary>
    public bool IsReady
    {
        get
        {
            loading ??= StartBuild();
            return loading.IsCompletedSuccessfully;
        }
    }

    /// <summary>
    /// Reads the game data on a thread of its own at below-normal priority, so the game and other plugins come first.
    /// </summary>
    private Task<Built> StartBuild()
    {
        var done = new TaskCompletionSource<Built>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new System.Threading.Thread(() => done.SetResult(Build()))
        {
            IsBackground = true,
            Name = "Automator game data",
            Priority = System.Threading.ThreadPriority.BelowNormal,
        };
        thread.Start();
        return done.Task;
    }

    /// <summary>The item if an NPC sells it (for gil, seals or scrips) somewhere Buy can get to, else null (also while loading).</summary>
    public BuyableItem? Get(uint itemId)
        => IsReady && loading!.Result.Items.TryGetValue(itemId, out var item) ? item : null;

    public bool IsBuyable(uint itemId) => Get(itemId) != null;

    /// <summary>Where a Grand Company's quartermaster stands, or null.</summary>
    public VendorSpot? Quartermaster(byte grandCompany)
        => IsReady && loading!.Result.QuartermasterSpots.TryGetValue(grandCompany, out var s) ? s : null;

    /// <summary>The scrip exchange window (InclusionShop row) an NPC opens, or 0.</summary>
    public uint ScripShopOf(uint npcId)
        => IsReady && loading!.Result.ScripNpcs.TryGetValue(npcId, out var s) ? s.Shop : 0;

    /// <summary>What the collectable appraisers give for a collectable, or null when they don't take it.</summary>
    public CollectableInfo? Collectable(uint itemId)
        => IsReady && loading!.Result.Collectables.TryGetValue(itemId, out var c) ? c : null;

    /// <summary>The market boards in a zone.</summary>
    public IReadOnlyList<VendorSpot> MarketBoardsIn(uint territory)
        => IsReady ? loading!.Result.MarketBoards.Where(b => b.Territory == territory).ToList() : [];

    /// <summary>The summoning bells in a zone's layout (the cities', not the housing districts').</summary>
    public IReadOnlyList<VendorSpot> SummoningBellsIn(uint territory)
        => IsReady ? loading!.Result.Bells.Where(b => b.Territory == territory).ToList() : [];

    /// <summary>The collectable appraisers Buy's travel can reach (their zone has an aetheryte).</summary>
    public IReadOnlyList<Appraiser> Appraisers => IsReady ? loading!.Result.Appraisers : [];

    /// <summary>The aetherytes and aethernet shards in a zone (none while loading).</summary>
    public IReadOnlyList<AetherPoint> PointsIn(uint territory)
        => IsReady ? loading!.Result.Points.Values.Where(p => p.Territory == territory).ToList() : [];

    /// <summary>An aetheryte or shard by its Aetheryte row.</summary>
    public AetherPoint? Point(uint aetheryteId)
        => IsReady && loading!.Result.Points.TryGetValue(aetheryteId, out var p) ? p : null;

    /// <summary>
    /// The menu entries (shop names, and the topic menus they sit under) that lead from <paramref name="npcId"/>
    /// to a shop selling <paramref name="itemId"/>.
    /// </summary>
    public IReadOnlySet<string> MenuLabels(uint npcId, uint itemId)
    {
        var labels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!IsReady) return labels;
        var built = loading!.Result;
        if (built.NpcShops.TryGetValue(npcId, out var shops))
        {
            foreach (var (shop, path) in shops)
            {
                if (!built.ShopItems.TryGetValue(shop, out var items) || !items.Contains(itemId)) continue;
                foreach (var l in path) labels.Add(l);
            }
        }
        if (built.ScripNpcs.TryGetValue(npcId, out var scrip) && scrip.Label.Length > 0) labels.Add(scrip.Label);
        return labels;
    }

    private Built Build()
    {
        var built = new Built();
        var timer = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            LoadLayoutCache();
            var fromCache = layoutCache != null;
            layoutCache ??= new LayoutCache { Format = LayoutCacheFormat, Game = GameVersion() };
            layoutCacheDirty = !fromCache;

            BuildShops(built);
            BuildExchanges(built);
            BuildCollectables(built);
            BuildSupplierExchanges(built);
            BuildMoogleExchanges(built);
            var vendors = built.NpcShops.Keys.Concat(built.ScripNpcs.Keys).Concat(built.Quartermasters.Values)
                .Concat(built.AppraiserNpcs.Keys).Concat(built.Suppliers).Concat(built.Moogles).ToHashSet();
            var positions = BuildPositions(vendors);
            BuildPoints(built);
            BuildItems(built, positions);
            if (layoutCacheDirty) SaveLayoutCache(layoutCache);
            log.Information($"Collectables: {built.Collectables.Count} taken by {built.Appraisers.Count} appraisers");
            log.Information($"Material Supplier exchanges: {built.Exchanges.Count} items from {built.Suppliers.Count} NPCs, {built.SupplierSpots.Count} spots");
            log.Information($"Itinerant Moogle exchanges: {built.MoogleOffers.Count} items ({built.MoogleOffers.Values.Sum(o => o.Count)} rows) from {built.Moogles.Count} NPCs, {built.MoogleSpots.Count} spots");
            log.Information($"Game data read in {timer.Elapsed.TotalSeconds:0.0}s ({(fromCache ? "zone layouts from the cache" : "zone layouts scanned and cached")})");
            log.Information($"Vendor catalog: {built.Items.Count} items ({built.Items.Values.Count(i => i.Seals.Count > 0)} for seals, " +
                            $"{built.Items.Values.Count(i => i.ForScrips)} for scrips) from {vendors.Count} NPCs, {built.Points.Count} aetherytes and shards");
        }
        catch (Exception ex)
        {
            log.Error(ex, "Reading the vendor data failed");
        }
        return built;
    }

    private void BuildShops(Built built)
    {
        foreach (var rows in data.GetSubrowExcelSheet<GilShopItem>())
        {
            foreach (var r in rows)
            {
                if (r.Item.RowId == 0) continue;
                if (!built.ShopItems.TryGetValue(rows.RowId, out var set)) built.ShopItems[rows.RowId] = set = new HashSet<uint>();
                set.Add(r.Item.RowId);
            }
        }

        var gilShops = data.GetExcelSheet<GilShop>();
        void Collect(RowRef r, List<string> labels, int depth, List<(uint, string[])> into)
        {
            if (r.RowId == 0) return;
            if (r.Is<GilShop>())
            {
                if (!built.ShopItems.ContainsKey(r.RowId)) return;
                var name = Clean(gilShops.GetRowOrDefault(r.RowId)?.Name.ExtractText());
                into.Add((r.RowId, name.Length > 0 ? [.. labels, name] : [.. labels]));
                return;
            }
            if (depth >= 2) return;
            if (r.TryGetValue<PreHandler>(out var pre))
                Collect(pre.Target, labels, depth + 1, into);
            else if (r.TryGetValue<TopicSelect>(out var topic))
            {
                var name = Clean(topic.Name.ExtractText());
                var next = name.Length > 0 ? new List<string>(labels) { name } : labels;
                foreach (var s in topic.Shop) Collect(s, next, depth + 1, into);
            }
        }

        foreach (var npc in data.GetExcelSheet<ENpcBase>())
        {
            List<(uint, string[])>? shops = null;
            foreach (var r in npc.ENpcData)
            {
                if (r.RowId == 0) continue;
                shops ??= new List<(uint, string[])>();
                Collect(r, [], 0, shops);
            }
            if (shops is { Count: > 0 }) built.NpcShops[npc.RowId] = shops;
        }
    }

    /// <summary>The housing Material Suppliers' item-for-item exchange: the SpecialShop that gives submersible frames.</summary>
    private const uint SubmersibleFramesShop = 1769994;

    /// <summary>
    /// The Material Suppliers (the NPCs that open the "Submersible Frames" SpecialShop, one in each housing district)
    /// and the frames exchange only (<see cref="SubmersibleFramesShop"/>). A row that gives several things, or takes
    /// none, or asks for something that isn't an item in the bags, is left out. The supplier's other shops and
    /// other NPCs' special shops are not read.
    /// </summary>
    private void BuildSupplierExchanges(Built built)
    {
        var specials = data.GetExcelSheet<SpecialShop>();
        var items = data.GetExcelSheet<Item>();
        foreach (var npc in data.GetExcelSheet<ENpcBase>())
        {
            if (!npc.ENpcData.Any(r => r.RowId == SubmersibleFramesShop)) continue;
            built.Suppliers.Add(npc.RowId);
            var ordinal = 0;
            foreach (var r in npc.ENpcData)
            {
                if (r.RowId == 0) continue;
                var isShop = r.Is<GilShop>() || r.Is<SpecialShop>();
                if (!isShop) continue;
                var place = ordinal++;
                // Only the frames exchange: the supplier's other special shops (the Curious Crop Exchange, say) take
                // crops for ores and hides, which would make those look like something an NPC sells.
                if (r.RowId != SubmersibleFramesShop || !specials.TryGetRow(r.RowId, out var shop) || shop.UseCurrencyType != 2) continue;
                var shopName = Clean(shop.Name.ExtractText());
                var all = new HashSet<uint>();
                foreach (var e in shop.Item)
                    if (e.ReceiveItems[0].Item.RowId != 0) all.Add(e.ReceiveItems[0].Item.RowId);

                var row = 0;
                foreach (var e in shop.Item)
                {
                    var receive = e.ReceiveItems[0];
                    if (receive.Item.RowId == 0) continue;
                    var at = row++;
                    if (e.ReceiveItems[1].Item.RowId != 0 || receive.ReceiveCount == 0) continue;
                    var costs = new List<ExchangeCost>();
                    var ok = true;
                    foreach (var c in e.ItemCosts)
                    {
                        if (c.ItemCost.RowId == 0 || c.CurrencyCost == 0) continue;
                        var name = Clean(items.GetRowOrDefault(c.ItemCost.RowId)?.Name.ExtractText());
                        if (name.Length == 0) ok = false;
                        costs.Add(new ExchangeCost(c.ItemCost.RowId, name, (int)c.CurrencyCost));
                    }
                    if (!ok || costs.Count == 0) continue;
                    built.Exchanges.TryAdd(receive.Item.RowId,
                        new ExchangeOffer(r.RowId, shopName, place, at, receive.Item.RowId, (int)receive.ReceiveCount, costs, all));
                }
            }
        }
    }

    /// <summary>
    /// The Itinerant Moogle's irregular tomestone exchanges: the newest (two versions of it in the data) and the
    /// previous one. Its talk script opens them, so no game data links the NPC to them; the shops are known by row.
    /// </summary>
    private static readonly (uint Shop, int Ordinal)[] MoogleShops = [(1769929, 0), (1770710, 0), (1769930, 1)];

    /// <summary>The Itinerant Moogle's talk script (CustomTalk "CtsEtcVoyagerMoogle_…"): the NPCs that run it are the moogles.</summary>
    private const string MoogleTalkPrefix = "CtsEtcVoyagerMoogle";

    /// <summary>
    /// The Itinerant Moogles (the NPCs running the moogle's talk script, in Limsa Lominsa, Gridania and Ul'dah) and
    /// every row of their tomestone exchanges: an item bought with either of two tomestones has a row for each.
    /// </summary>
    private void BuildMoogleExchanges(Built built)
    {
        var talks = data.GetExcelSheet<CustomTalk>();
        var menu = new List<string>();
        foreach (var npc in data.GetExcelSheet<ENpcBase>())
        {
            foreach (var r in npc.ENpcData)
            {
                if (r.RowId == 0 || !r.Is<CustomTalk>() || !talks.TryGetRow(r.RowId, out var talk)) continue;
                if (!talk.Name.ExtractText().StartsWith(MoogleTalkPrefix, StringComparison.Ordinal)) continue;
                built.Moogles.Add(npc.RowId);
                var option = Clean(talk.MainOption.ExtractText());
                if (option.Length > 0 && !menu.Contains(option)) menu.Add(option);
            }
        }
        if (built.Moogles.Count == 0) return;

        var specials = data.GetExcelSheet<SpecialShop>();
        var items = data.GetExcelSheet<Item>();
        foreach (var (shopId, ordinal) in MoogleShops)
        {
            if (!specials.TryGetRow(shopId, out var shop)) continue;
            var shopName = Clean(shop.Name.ExtractText());
            var list = shop.Item.Select(e => e.ReceiveItems[0].Item.RowId).Where(id => id != 0).ToList();
            var all = list.ToHashSet();
            var seen = new Dictionary<uint, int>();
            var row = 0;
            foreach (var e in shop.Item)
            {
                var receive = e.ReceiveItems[0];
                if (receive.Item.RowId == 0) continue;
                var at = row++;
                var occurrence = seen.GetValueOrDefault(receive.Item.RowId);
                seen[receive.Item.RowId] = occurrence + 1;
                if (e.ReceiveItems[1].Item.RowId != 0 || receive.ReceiveCount == 0) continue;
                var costs = new List<ExchangeCost>();
                var ok = true;
                foreach (var c in e.ItemCosts)
                {
                    if (c.ItemCost.RowId == 0 || c.CurrencyCost == 0) continue;
                    var name = Clean(items.GetRowOrDefault(c.ItemCost.RowId)?.Name.ExtractText());
                    if (name.Length == 0) ok = false;
                    costs.Add(new ExchangeCost(c.ItemCost.RowId, name, (int)c.CurrencyCost));
                }
                if (!ok || costs.Count == 0) continue;
                if (!built.MoogleOffers.TryGetValue(receive.Item.RowId, out var offers))
                    built.MoogleOffers[receive.Item.RowId] = offers = new List<ExchangeOffer>();
                offers.Add(new ExchangeOffer(shopId, shopName, ordinal, at, receive.Item.RowId, (int)receive.ReceiveCount, costs, all)
                {
                    Source = ExchangeSource.Moogle, ShopList = list, Occurrence = occurrence, MenuLabels = menu,
                });
            }
        }
    }

    /// <summary>The NPCs that open a scrip exchange (InclusionShop) or a Grand Company's seal exchange (GCShop).</summary>
    private void BuildExchanges(Built built)
    {
        var inclusion = data.GetExcelSheet<InclusionShop>();
        foreach (var npc in data.GetExcelSheet<ENpcBase>())
        {
            foreach (var r in npc.ENpcData)
            {
                if (r.RowId == 0) continue;
                var target = r.TryGetValue<PreHandler>(out var pre) ? pre.Target : r;
                if (target.Is<InclusionShop>())
                {
                    var name = Clean(inclusion.GetRowOrDefault(target.RowId)?.ShopName.ExtractText());
                    built.ScripNpcs.TryAdd(npc.RowId, (target.RowId, name));
                }
                else if (target.TryGetValue<GCShop>(out var gc) && gc.GrandCompany.RowId is > 0 and <= 3)
                {
                    built.Quartermasters.TryAdd((byte)gc.GrandCompany.RowId, npc.RowId);
                }
            }
        }
    }

    /// <summary>
    /// The collectable appraisers and what they take. The appraisers run one talk script
    /// (CmnDefRowenasCollectablesShop), whose arguments name each appraiser (NPC_x) and the quest it needs
    /// (PREQUEST_x, else the first one, PREQUEST_LAK); that first quest is also the one the appraisers' shop needs,
    /// which is how the shop is found. Each of the shop's item lists is one tab of the window.
    /// </summary>
    private void BuildCollectables(Built built)
    {
        uint baseQuest = 0;
        foreach (var talk in data.GetExcelSheet<CustomTalk>())
        {
            if (!talk.Name.ExtractText().StartsWith("CmnDefRowenasCollectablesShop", StringComparison.Ordinal)) continue;
            var args = new Dictionary<string, uint>();
            foreach (var sc in talk.Script)
            {
                var name = sc.ScriptInstruction.ExtractText();
                if (name.Length > 0) args.TryAdd(name, sc.ScriptArg);
            }
            baseQuest = args.GetValueOrDefault("PREQUEST_LAK");
            foreach (var (name, npc) in args)
            {
                if (!name.StartsWith("NPC_", StringComparison.Ordinal) || npc == 0) continue;
                var quest = args.GetValueOrDefault("PREQUEST_" + name[4..], baseQuest);
                built.AppraiserNpcs.TryAdd(npc, quest);
            }
            break;
        }

        var shops = data.GetExcelSheet<CollectablesShop>();
        var shop = shops.FirstOrDefault(s => baseQuest != 0 && s.Quest.RowId == baseQuest && s.RewardType == 1);
        if (shop.RowId == 0) shop = shops.Where(s => s.RewardType == 1).OrderByDescending(s => s.ShopItems.Count(i => i.RowId != 0)).FirstOrDefault();
        if (shop.RowId == 0) return;
        built.AppraiserShop = shop.RowId;

        var items = data.GetExcelSheet<Item>();
        var rows = data.GetSubrowExcelSheet<CollectablesShopItem>();
        for (var tab = 0; tab < shop.ShopItems.Count; tab++)
        {
            if (shop.ShopItems[tab].RowId == 0 || !rows.TryGetRow(shop.ShopItems[tab].RowId, out var list)) continue;
            foreach (var r in list)
            {
                if (r.Item.RowId == 0 || built.Collectables.ContainsKey(r.Item.RowId)) continue;
                var refine = r.CollectablesShopRefine.ValueNullable;
                var reward = r.CollectablesShopRewardScrip.ValueNullable;
                if (refine == null || reward == null || reward.Value.Currency == 0 || refine.Value.LowCollectability == 0) continue;
                var name = Clean(items.GetRowOrDefault(r.Item.RowId)?.Name.ExtractText());
                if (name.Length == 0) continue;
                built.Collectables[r.Item.RowId] = new CollectableInfo(r.Item.RowId, name, tab,
                    refine.Value.LowCollectability, refine.Value.MidCollectability, refine.Value.HighCollectability,
                    (byte)reward.Value.Currency, reward.Value.LowReward, reward.Value.MidReward, reward.Value.HighReward,
                    r.RequiredQuest.RowId);
            }
        }
    }

    /// <summary>
    /// Where each vendor stands: the Level sheet, then every zone's planevent and planner layouts (the city
    /// collectable appraisers and scrip exchanges, Limsa's and Gridania's, are only in planner). Layers for seasonal
    /// events are left out: their NPCs are only there during the event.
    /// </summary>
    private Dictionary<uint, List<(uint Territory, Vector3 Position)>> BuildPositions(HashSet<uint> vendors)
    {
        var result = new Dictionary<uint, List<(uint, Vector3)>>();
        void Add(uint npc, uint territory, Vector3 pos)
        {
            if (!result.TryGetValue(npc, out var list)) result[npc] = list = new List<(uint, Vector3)>();
            if (list.Any(e => e.Item1 == territory && Vector3.Distance(e.Item2, pos) < 5)) return;
            list.Add((territory, pos));
        }

        foreach (var level in data.GetExcelSheet<Level>())
        {
            if (level.Type != 8 || !vendors.Contains(level.Object.RowId) || level.Territory.RowId == 0) continue;
            Add(level.Object.RowId, level.Territory.RowId, new Vector3(level.X, level.Y, level.Z));
        }

        if (!layoutCacheDirty)
        {
            foreach (var n in layoutCache!.Npcs)
                if (n.Length == 5 && vendors.Contains((uint)n[0])) Add((uint)n[0], (uint)n[1], new Vector3((float)n[2], (float)n[3], (float)n[4]));
            return result;
        }

        var seen = new HashSet<string>();
        foreach (var tt in data.GetExcelSheet<TerritoryType>())
        {
            var bg = tt.Bg.ExtractText();
            var cut = bg.IndexOf("/level/", StringComparison.Ordinal);
            if (cut <= 0 || !seen.Add(bg[..cut])) continue;
            foreach (var file in (string[])["planevent", "planner"])
            {
                LgbFile? lgb;
                try
                {
                    lgb = data.GetFile<LgbFile>($"bg/{bg[..cut]}/level/{file}.lgb");
                }
                catch
                {
                    continue;
                }
                if (lgb == null) continue;
                foreach (var layer in lgb.Layers)
                {
                    if (layer.FestivalID != 0) continue;
                    foreach (var obj in layer.InstanceObjects)
                    {
                        if (obj.AssetType != LayerEntryType.EventNPC) continue;
                        var npc = ((LayerCommon.ENPCInstanceObject)obj.Object).ParentData.ParentData.BaseId;
                        if (!vendors.Contains(npc)) continue;
                        var t = obj.Transform.Translation;
                        Add(npc, tt.RowId, new Vector3(t.X, t.Y, t.Z));
                        layoutCache!.Npcs.Add([npc, tt.RowId, t.X, t.Y, t.Z]);
                    }
                }
            }
        }
        return result;
    }

    /// <summary>Every aetheryte and aethernet shard with a map marker, keyed by Aetheryte row.</summary>
    private void BuildPoints(Built built)
    {
        var aetherytes = data.GetExcelSheet<Aetheryte>();
        var shardByPlaceName = new Dictionary<uint, Aetheryte>();
        var mainOfGroup = new Dictionary<byte, uint>();
        foreach (var a in aetherytes)
        {
            if (a.IsAetheryte)
            {
                if (a.AethernetGroup != 0) mainOfGroup.TryAdd(a.AethernetGroup, a.RowId);
            }
            else if (a.AethernetName.RowId != 0)
            {
                shardByPlaceName.TryAdd(a.AethernetName.RowId, a);
            }
        }

        var markers = data.GetSubrowExcelSheet<MapMarker>();
        var maps = new HashSet<uint>();
        foreach (var tt in data.GetExcelSheet<TerritoryType>())
        {
            if (tt.Map.RowId == 0 || !maps.Add(tt.Map.RowId) || tt.Map.ValueNullable is not { } map) continue;
            if (!markers.TryGetRow(map.MapMarkerRange, out var rows)) continue;
            var scale = map.SizeFactor / 100f;
            foreach (var m in rows)
            {
                Aetheryte a;
                if (m.DataType == 3 && aetherytes.TryGetRow(m.DataKey.RowId, out var main) && main.IsAetheryte)
                    a = main;
                else if (m.DataType == 4 && shardByPlaceName.TryGetValue(m.DataKey.RowId, out var shard))
                    a = shard;
                else
                    continue;
                if (built.Points.ContainsKey(a.RowId) || a.Territory.RowId == 0) continue;

                var mainId = a.IsAetheryte ? a.RowId : mainOfGroup.GetValueOrDefault(a.AethernetGroup);
                if (mainId == 0) continue;
                var name = Clean(a.IsAetheryte ? a.PlaceName.ValueNullable?.Name.ExtractText() : a.AethernetName.ValueNullable?.Name.ExtractText());
                var pos = new Vector2((m.X - 1024f) / scale - map.OffsetX, (m.Y - 1024f) / scale - map.OffsetY);
                built.Points[a.RowId] = new AetherPoint(a.RowId, mainId, a.AethernetName.RowId, a.Territory.RowId, pos, name);
            }
        }
    }

    private void BuildItems(Built built, Dictionary<uint, List<(uint Territory, Vector3 Position)>> positions)
    {
        var house = new HashSet<uint>();
        foreach (var rows in data.GetSubrowExcelSheet<HousingEmploymentNpcList>())
        {
            foreach (var h in rows)
            {
                house.Add(h.MaleENpcBase.RowId);
                house.Add(h.FemaleENpcBase.RowId);
            }
        }

        var territories = data.GetExcelSheet<TerritoryType>();
        var residents = data.GetExcelSheet<ENpcResident>();
        var pointsByTerritory = built.Points.Values.GroupBy(p => p.Territory).ToDictionary(g => g.Key, g => (IReadOnlyList<AetherPoint>)g.ToList());

        // Every vendor's spots, once per kind of vendor it is.
        List<VendorSpot> SpotsOf(uint npc, VendorKind kind)
        {
            var list = new List<VendorSpot>();
            if (!positions.TryGetValue(npc, out var places)) return list;
            var npcName = Capitalise(Clean(residents.GetRowOrDefault(npc)?.Singular.ExtractText()));
            foreach (var (territory, pos) in places)
            {
                if (!pointsByTerritory.TryGetValue(territory, out var points)) continue; // no aetheryte: can't get there
                var zone = Clean(territories.GetRowOrDefault(territory)?.PlaceName.ValueNullable?.Name.ExtractText());
                list.Add(new VendorSpot(kind, npc, npcName.Length > 0 ? npcName : $"NPC {npc}", territory, zone, pos, points));
            }
            return list;
        }
        var spotsOf = built.NpcShops.Keys.ToDictionary(n => n, n => SpotsOf(n, VendorKind.Gil));
        var scripSpotsOf = built.ScripNpcs.Keys.ToDictionary(n => n, n => SpotsOf(n, VendorKind.Scrip));
        foreach (var (gc, npc) in built.Quartermasters)
        {
            var spot = SpotsOf(npc, VendorKind.Seals).FirstOrDefault();
            if (spot != null) built.QuartermasterSpots[gc] = spot;
        }

        foreach (var (npc, quest) in built.AppraiserNpcs)
            foreach (var spot in SpotsOf(npc, VendorKind.Appraiser))
                built.Appraisers.Add(new Appraiser(spot, quest));

        var seals = BuildSeals();
        var scrips = BuildScrips();

        // Item -> NPCs.
        var npcsOf = new Dictionary<uint, HashSet<uint>>();
        foreach (var (npc, shops) in built.NpcShops)
        {
            foreach (var (shop, _) in shops)
            {
                if (!built.ShopItems.TryGetValue(shop, out var items)) continue;
                foreach (var item in items)
                {
                    if (!npcsOf.TryGetValue(item, out var set)) npcsOf[item] = set = new HashSet<uint>();
                    set.Add(npc);
                }
            }
        }

        var itemSheet = data.GetExcelSheet<Item>();
        var noSeals = new Dictionary<byte, SealOffer>();
        foreach (var itemId in npcsOf.Keys.Concat(seals.Keys).Concat(scrips.Keys).Distinct())
        {
            if (!itemSheet.TryGetRow(itemId, out var row)) continue;
            var name = Clean(row.Name.ExtractText());
            if (name.Length == 0) continue;

            List<VendorSpot> spots = [];
            HashSet<uint> houseNpcs = [];
            if (row.PriceMid > 0 && npcsOf.TryGetValue(itemId, out var npcs))
            {
                spots = npcs.Where(spotsOf.ContainsKey).SelectMany(n => spotsOf[n]).OrderBy(s => s.Zone, StringComparer.CurrentCultureIgnoreCase).ThenBy(s => s.NpcName).ToList();
                houseNpcs = npcs.Where(house.Contains).ToHashSet();
            }

            var scrip = scrips.GetValueOrDefault(itemId);
            var scripSpots = scrip == null
                ? []
                : built.ScripNpcs.Where(n => scrip.Routes.ContainsKey(n.Value.Shop)).SelectMany(n => scripSpotsOf[n.Key])
                    .OrderBy(s => s.Zone, StringComparer.CurrentCultureIgnoreCase).ThenBy(s => s.NpcName).ToList();
            var sealOffers = seals.TryGetValue(itemId, out var byGc)
                ? byGc.Where(kv => built.QuartermasterSpots.ContainsKey(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value)
                : noSeals;

            var item = new BuyableItem
            {
                ItemId = itemId,
                Name = name,
                Price = (int)row.PriceMid,
                StackSize = (int)Math.Max(1, row.StackSize),
                Spots = spots,
                HouseNpcs = houseNpcs,
                Seals = sealOffers,
                Scrip = scripSpots.Count > 0 ? scrip : null,
                ScripSpots = scripSpots,
            };
            if (item.ForGil || item.Seals.Count > 0 || item.ForScrips) built.Items[itemId] = item;
        }

        // Everything else that can be bought on the market board.
        foreach (var row in itemSheet)
        {
            if (!Marketable(row)) continue;
            if (built.Items.TryGetValue(row.RowId, out var known))
            {
                built.Items[row.RowId] = known.WithMarket();
                continue;
            }
            var name = Clean(row.Name.ExtractText());
            if (name.Length == 0) continue;
            built.Items[row.RowId] = new BuyableItem
            {
                ItemId = row.RowId, Name = name, Price = 0, StackSize = (int)Math.Max(1, row.StackSize),
                Spots = [], HouseNpcs = new HashSet<uint>(), Seals = noSeals, ScripSpots = [], Marketable = true,
            };
        }

        static bool Marketable(Item row) => row.ItemSearchCategory.RowId != 0 && !row.IsUntradable;

        // The Material Suppliers (each housing district has one in its main division and one in its subdivision, in
        // every ward) and what their exchanges give. Housing districts have no aetheryte of the usual kind: the way
        // there is the FC house's ward, so the spots need none.
        foreach (var npc in built.Suppliers)
        {
            if (!positions.TryGetValue(npc, out var places)) continue;
            var npcName = Capitalise(Clean(residents.GetRowOrDefault(npc)?.Singular.ExtractText()));
            foreach (var (territory, pos) in places)
            {
                var zone = Clean(territories.GetRowOrDefault(territory)?.PlaceName.ValueNullable?.Name.ExtractText());
                built.SupplierSpots.Add(new VendorSpot(VendorKind.Exchange, npc, npcName.Length > 0 ? npcName : "Material supplier", territory, zone, pos,
                    pointsByTerritory.GetValueOrDefault(territory) ?? []));
            }
        }
        if (built.SupplierSpots.Count > 0)
        {
            foreach (var (itemId, offer) in built.Exchanges)
            {
                if (!itemSheet.TryGetRow(itemId, out var row)) continue;
                var name = Clean(row.Name.ExtractText());
                if (name.Length == 0) continue;
                built.Items[itemId] = built.Items.TryGetValue(itemId, out var known)
                    ? known.WithExchange(offer, built.SupplierSpots)
                    : new BuyableItem
                    {
                        ItemId = itemId, Name = name, Price = 0, StackSize = (int)Math.Max(1, row.StackSize),
                        Spots = [], HouseNpcs = new HashSet<uint>(), Seals = noSeals, ScripSpots = [], Marketable = false,
                        Exchange = offer, ExchangeSpots = built.SupplierSpots,
                    };
            }
        }

        // The Itinerant Moogles: one in each of the three starting cities, reached like any vendor (aetheryte, then a walk).
        foreach (var npc in built.Moogles)
        {
            if (!positions.TryGetValue(npc, out var places)) continue;
            var npcName = Capitalise(Clean(residents.GetRowOrDefault(npc)?.Singular.ExtractText()));
            foreach (var (territory, pos) in places)
            {
                var zone = Clean(territories.GetRowOrDefault(territory)?.PlaceName.ValueNullable?.Name.ExtractText());
                built.MoogleSpots.Add(new VendorSpot(VendorKind.Exchange, npc, npcName.Length > 0 ? npcName : "Itinerant Moogle", territory, zone, pos,
                    pointsByTerritory.GetValueOrDefault(territory) ?? []));
            }
        }
        if (built.MoogleSpots.Count > 0)
        {
            foreach (var (itemId, offers) in built.MoogleOffers)
            {
                if (!itemSheet.TryGetRow(itemId, out var row)) continue;
                var name = Clean(row.Name.ExtractText());
                if (name.Length == 0) continue;
                // An item the Material Supplier gives keeps that (none do now; the two exchanges don't overlap).
                if (built.Items.TryGetValue(itemId, out var known) && known.Exchange != null) continue;
                built.Items[itemId] = known != null
                    ? known.WithExchange(offers[0], built.MoogleSpots, offers)
                    : new BuyableItem
                    {
                        ItemId = itemId, Name = name, Price = 0, StackSize = (int)Math.Max(1, row.StackSize),
                        Spots = [], HouseNpcs = new HashSet<uint>(), Seals = noSeals, ScripSpots = [], Marketable = Marketable(row),
                        Exchange = offers[0], ExchangeSpots = built.MoogleSpots, ExchangeOptions = offers,
                    };
            }
        }

        // The market boards: in the cities' planlive layout (Limsa, Gridania, Ul'dah, Ishgard, Kugane), or planevent
        // and bg (the Crystarium, Old Sharlayan, Tuliyollal). The housing districts' (planmap) are left out.
        var boardIds = data.GetExcelSheet<EObjName>()
            .Where(n => n.Singular.ExtractText().Equals("market board", StringComparison.OrdinalIgnoreCase))
            .Select(n => n.RowId).ToHashSet();
        // Summoning bells, matched by the bell's own name (EObjName 2000401) so any client language works.
        var eobjNames = data.GetExcelSheet<EObjName>();
        var bellName = eobjNames.GetRowOrDefault(2000401)?.Singular.ExtractText() ?? "summoning bell";
        var bellIds = eobjNames.Where(n => n.Singular.ExtractText().Equals(bellName, StringComparison.OrdinalIgnoreCase))
            .Select(n => n.RowId).ToHashSet();
        bellIds.Add(2000401);
        if (!layoutCacheDirty)
        {
            var byId = territories.ToDictionary(t => t.RowId);
            void FromCache(List<double[]> rows, List<VendorSpot> into, VendorKind kind, string name)
            {
                foreach (var b in rows)
                {
                    if (b.Length != 5 || !byId.TryGetValue((uint)b[1], out var tt) || !pointsByTerritory.TryGetValue(tt.RowId, out var points)) continue;
                    into.Add(new VendorSpot(kind, (uint)b[0], name, tt.RowId,
                        Clean(tt.PlaceName.ValueNullable?.Name.ExtractText()), new Vector3((float)b[2], (float)b[3], (float)b[4]), points));
                }
            }
            FromCache(layoutCache!.Boards, built.MarketBoards, VendorKind.Market, "Market board");
            FromCache(layoutCache.Bells, built.Bells, VendorKind.Bell, "Summoning bell");
            return;
        }

        var seen = new HashSet<string>();
        foreach (var tt in territories)
        {
            var bg = tt.Bg.ExtractText();
            var cut = bg.IndexOf("/level/", StringComparison.Ordinal);
            if (cut <= 0 || !seen.Add(bg[..cut]) || !pointsByTerritory.TryGetValue(tt.RowId, out var points)) continue;
            var zone = Clean(tt.PlaceName.ValueNullable?.Name.ExtractText());
            foreach (var file in (string[])["planlive", "planevent", "bg"])
            {
                LgbFile? lgb;
                try
                {
                    lgb = data.GetFile<LgbFile>($"bg/{bg[..cut]}/level/{file}.lgb");
                }
                catch
                {
                    continue;
                }
                if (lgb == null) continue;
                foreach (var layer in lgb.Layers)
                {
                    if (layer.FestivalID != 0) continue;
                    foreach (var obj in layer.InstanceObjects)
                    {
                        if (obj.Object is not LayerCommon.EventInstanceObject ev) continue;
                        var t = obj.Transform.Translation;
                        if (bellIds.Contains(ev.ParentData.BaseId))
                        {
                            built.Bells.Add(new VendorSpot(VendorKind.Bell, ev.ParentData.BaseId, "Summoning bell", tt.RowId, zone,
                                new Vector3(t.X, t.Y, t.Z), points));
                            layoutCache!.Bells.Add([ev.ParentData.BaseId, tt.RowId, t.X, t.Y, t.Z]);
                            continue;
                        }
                        if (!boardIds.Contains(ev.ParentData.BaseId)) continue;
                        built.MarketBoards.Add(new VendorSpot(VendorKind.Market, ev.ParentData.BaseId, "Market board", tt.RowId, zone,
                            new Vector3(t.X, t.Y, t.Z), points));
                        layoutCache!.Boards.Add([ev.ParentData.BaseId, tt.RowId, t.X, t.Y, t.Z]);
                    }
                }
            }
        }
    }

    /// <summary>Everything the quartermasters trade for seals: item -> Grand Company -> offer.</summary>
    private Dictionary<uint, Dictionary<byte, SealOffer>> BuildSeals()
    {
        var result = new Dictionary<uint, Dictionary<byte, SealOffer>>();
        var categories = data.GetExcelSheet<GCScripShopCategory>();
        foreach (var rows in data.GetSubrowExcelSheet<GCScripShopItem>())
        {
            if (!categories.TryGetRow(rows.RowId, out var cat) || cat.GrandCompany.RowId is 0 or > 3) continue;
            var gc = (byte)cat.GrandCompany.RowId;
            foreach (var r in rows)
            {
                if (r.Item.RowId == 0 || r.CostGCSeals == 0) continue;
                if (!result.TryGetValue(r.Item.RowId, out var byGc)) result[r.Item.RowId] = byGc = new Dictionary<byte, SealOffer>();
                byGc.TryAdd(gc, new SealOffer(gc, r.CostGCSeals, r.RequiredGrandCompanyRank.RowId, cat.Tier, cat.SubCategory));
            }
        }
        return result;
    }

    /// <summary>
    /// Everything the scrip exchanges trade for the scrips collectables are turned in for (the currencies of
    /// CollectablesShopRewardScrip): item -> offer, with where it sits in each exchange window.
    /// </summary>
    private Dictionary<uint, ScripOffer> BuildScrips()
    {
        var scripCurrencies = data.GetExcelSheet<CollectablesShopRewardScrip>().Select(r => (uint)r.Currency).Where(c => c != 0).ToHashSet();
        var categories = data.GetExcelSheet<InclusionShopCategory>();
        var series = data.GetSubrowExcelSheet<InclusionShopSeries>();
        var specials = data.GetExcelSheet<SpecialShop>();
        var offers = new Dictionary<uint, (byte Currency, uint Cost, uint Per)>();
        var routes = new Dictionary<uint, Dictionary<uint, ScripRoute>>();
        var listsOf = new Dictionary<uint, List<((byte, uint, uint) Offer, string List)>>();

        foreach (var shop in data.GetExcelSheet<InclusionShop>())
        {
            for (var page = 0; page < shop.Category.Count; page++)
            {
                var catRef = shop.Category[page];
                if (catRef.RowId == 0 || !categories.TryGetRow(catRef.RowId, out var cat)) continue;
                if (!series.TryGetRow(cat.InclusionShopSeries.RowId, out var subs)) continue;
                for (var sub = 0; sub < subs.Count; sub++)
                {
                    if (!specials.TryGetRow(subs[sub].SpecialShop.RowId, out var special) || special.UseCurrencyType != 16) continue;
                    foreach (var entry in special.Item)
                    {
                        var receive = entry.ReceiveItems[0];
                        var cost = entry.ItemCosts[0];
                        // One thing for one kind of scrip: nothing else asked, nothing else given.
                        if (receive.Item.RowId == 0 || entry.ReceiveItems[1].Item.RowId != 0) continue;
                        if (!scripCurrencies.Contains(cost.ItemCost.RowId) || cost.CurrencyCost == 0 || entry.ItemCosts[1].ItemCost.RowId != 0) continue;
                        var itemId = receive.Item.RowId;
                        var offer = ((byte)cost.ItemCost.RowId, cost.CurrencyCost, Math.Max(1u, (uint)receive.ReceiveCount));
                        offers.TryAdd(itemId, offer);
                        var listName = Clean(special.Name.ExtractText());
                        if (!listsOf.TryGetValue(itemId, out var seen)) listsOf[itemId] = seen = new();
                        seen.Add((offer, listName));
                        // Routes only to lists that trade it for the offer's scrip and price.
                        if (offer != offers[itemId]) continue;
                        if (!routes.TryGetValue(itemId, out var byShop)) routes[itemId] = byShop = new Dictionary<uint, ScripRoute>();
                        byShop.TryAdd(shop.RowId, new ScripRoute(page, sub + 1, Clean(cat.Name.ExtractText()), listName));
                    }
                }
            }
        }
        return offers.ToDictionary(o => o.Key, o =>
        {
            var seen = listsOf[o.Key];
            var good = seen.Where(s => s.Offer == o.Value).Select(s => s.List).ToHashSet();
            var other = seen.Where(s => s.Offer != o.Value && !good.Contains(s.List)).Select(s => s.List).ToHashSet();
            return new ScripOffer(o.Value.Currency, o.Value.Cost, o.Value.Per, routes[o.Key]) { OtherLists = other };
        });
    }

    private static string Clean(string? s) => (s ?? "").Replace("\r", "").Replace("\n", "").Trim();

    private static string Capitalise(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];
}

using System;
using System.Collections.Generic;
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

/// <summary>A vendor NPC standing at a fixed spot in a zone, with the aetherytes and shards of that zone.</summary>
public sealed record VendorSpot(uint NpcId, string NpcName, uint Territory, string Zone, Vector3 Position, IReadOnlyList<AetherPoint> Points)
{
    /// <summary>How a Buy row names this vendor (see <see cref="BuyEntry.Vendor"/>).</summary>
    public string Key => $"npc:{NpcId}:{Territory}";

    public string Label => $"{NpcName} ({Zone})";
}

/// <summary>An item some NPC sells for gil, and where.</summary>
public sealed class BuyableItem
{
    public required uint ItemId { get; init; }
    public required string Name { get; init; }

    /// <summary>Gil each, as the shops charge.</summary>
    public required int Price { get; init; }

    public required int StackSize { get; init; }

    /// <summary>Vendors at fixed spots that can be reached by aetheryte (the zone has one).</summary>
    public required IReadOnlyList<VendorSpot> Spots { get; init; }

    /// <summary>House staff that sell it (a junkmonger, say), hired into houses: found inside the FC house.</summary>
    public required IReadOnlySet<uint> HouseNpcs { get; init; }

    public bool AtHouse => HouseNpcs.Count > 0;
}

/// <summary>
/// What NPCs sell for gil, built from the game data on a background thread the first time it's needed:
/// the gil shops (GilShop / GilShopItem), which NPCs open them (directly or through a PreHandler or a
/// TopicSelect menu), where those NPCs stand (the Level sheet and each zone's planevent layout), and the
/// aetherytes and aethernet shards of every zone (map markers).
/// </summary>
public sealed class VendorCatalog
{
    private readonly IDataManager data;
    private readonly IPluginLog log;
    private Task<Built>? loading;

    public VendorCatalog(IDataManager data, IPluginLog log)
    {
        this.data = data;
        this.log = log;
    }

    private sealed class Built
    {
        public Dictionary<uint, BuyableItem> Items { get; } = new();

        /// <summary>For each vendor NPC: its gil shops and the menu entries that lead to each.</summary>
        public Dictionary<uint, List<(uint Shop, string[] Labels)>> NpcShops { get; } = new();

        public Dictionary<uint, HashSet<uint>> ShopItems { get; } = new();

        public Dictionary<uint, AetherPoint> Points { get; } = new();
    }

    /// <summary>False until built; the first call starts building.</summary>
    public bool IsReady
    {
        get
        {
            loading ??= Task.Run(Build);
            return loading.IsCompletedSuccessfully;
        }
    }

    /// <summary>The item if an NPC sells it for gil somewhere Buy can get to, else null (also while loading).</summary>
    public BuyableItem? Get(uint itemId)
        => IsReady && loading!.Result.Items.TryGetValue(itemId, out var item) ? item : null;

    public bool IsBuyable(uint itemId) => Get(itemId) != null;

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
        if (!built.NpcShops.TryGetValue(npcId, out var shops)) return labels;
        foreach (var (shop, path) in shops)
        {
            if (!built.ShopItems.TryGetValue(shop, out var items) || !items.Contains(itemId)) continue;
            foreach (var l in path) labels.Add(l);
        }
        return labels;
    }

    private Built Build()
    {
        var built = new Built();
        try
        {
            BuildShops(built);
            var positions = BuildPositions(built.NpcShops.Keys.ToHashSet());
            BuildPoints(built);
            BuildItems(built, positions);
            log.Information($"Vendor catalog: {built.Items.Count} items sold by {built.NpcShops.Count} NPCs, {built.Points.Count} aetherytes and shards");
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

    /// <summary>Where each vendor stands: the Level sheet, then every zone's planevent layout.</summary>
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

        var seen = new HashSet<string>();
        foreach (var tt in data.GetExcelSheet<TerritoryType>())
        {
            var bg = tt.Bg.ExtractText();
            var cut = bg.IndexOf("/level/", StringComparison.Ordinal);
            if (cut <= 0 || !seen.Add(bg[..cut])) continue;
            LgbFile? lgb;
            try
            {
                lgb = data.GetFile<LgbFile>($"bg/{bg[..cut]}/level/planevent.lgb");
            }
            catch
            {
                continue;
            }
            if (lgb == null) continue;
            foreach (var layer in lgb.Layers)
            {
                foreach (var obj in layer.InstanceObjects)
                {
                    if (obj.AssetType != LayerEntryType.EventNPC) continue;
                    var npc = ((LayerCommon.ENPCInstanceObject)obj.Object).ParentData.ParentData.BaseId;
                    if (!vendors.Contains(npc)) continue;
                    var t = obj.Transform.Translation;
                    Add(npc, tt.RowId, new Vector3(t.X, t.Y, t.Z));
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

        // Every vendor's spots, once.
        var spotsOf = new Dictionary<uint, List<VendorSpot>>();
        foreach (var (npc, places) in positions)
        {
            var npcName = Capitalise(Clean(residents.GetRowOrDefault(npc)?.Singular.ExtractText()));
            foreach (var (territory, pos) in places)
            {
                if (!pointsByTerritory.TryGetValue(territory, out var points)) continue; // no aetheryte: can't get there
                var zone = Clean(territories.GetRowOrDefault(territory)?.PlaceName.ValueNullable?.Name.ExtractText());
                if (!spotsOf.TryGetValue(npc, out var list)) spotsOf[npc] = list = new List<VendorSpot>();
                list.Add(new VendorSpot(npc, npcName.Length > 0 ? npcName : $"NPC {npc}", territory, zone, pos, points));
            }
        }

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
        foreach (var (itemId, npcs) in npcsOf)
        {
            if (!itemSheet.TryGetRow(itemId, out var row) || row.PriceMid == 0) continue;
            var spots = npcs.Where(spotsOf.ContainsKey).SelectMany(n => spotsOf[n])
                .OrderBy(s => s.Zone, StringComparer.CurrentCultureIgnoreCase).ThenBy(s => s.NpcName).ToList();
            var houseNpcs = npcs.Where(house.Contains).ToHashSet();
            if (spots.Count == 0 && houseNpcs.Count == 0) continue;
            var name = Clean(row.Name.ExtractText());
            if (name.Length == 0) continue;
            built.Items[itemId] = new BuyableItem
            {
                ItemId = itemId,
                Name = name,
                Price = (int)row.PriceMid,
                StackSize = (int)Math.Max(1, row.StackSize),
                Spots = spots,
                HouseNpcs = houseNpcs,
            };
        }
    }

    private static string Clean(string? s) => (s ?? "").Replace("\r", "").Replace("\n", "").Trim();

    private static string Capitalise(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];
}

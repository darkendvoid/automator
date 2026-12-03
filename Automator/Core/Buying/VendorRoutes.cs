using System.Collections.Generic;
using System.Numerics;
using Automator.Core.Sequencing.Run;
using Automator.Integrations.Lifestream;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.UI;

namespace Automator.Core.Buying;

/// <summary>Getting to a vendor: the best aetheryte or aethernet shard to arrive at, and the trips there.</summary>
public static unsafe class VendorRoutes
{
    /// <summary>How close to an aetheryte or shard counts as having arrived there.</summary>
    private const float ArrivedWithin = 35f;

    public static bool Attuned(uint aetheryteId)
    {
        var ui = UIState.Instance();
        return ui != null && ui->IsAetheryteUnlocked(aetheryteId);
    }

    /// <summary>
    /// The attuned aetheryte or shard (whose city aetheryte is attuned too) nearest the vendor, and how far it
    /// is from the vendor; null when there's none.
    /// </summary>
    public static AetherPoint? Best(VendorSpot spot, out float distance) => Best(spot.Points, spot.Position, out distance);

    /// <summary>Of <paramref name="points"/>, the attuned one nearest <paramref name="position"/>, and how far it is.</summary>
    public static AetherPoint? Best(IEnumerable<AetherPoint> points, Vector3 position, out float distance)
    {
        AetherPoint? best = null;
        distance = float.MaxValue;
        var npc = new Vector2(position.X, position.Z);
        foreach (var p in points)
        {
            if (!Attuned(p.AetheryteId) || !Attuned(p.MainId)) continue;
            var d = Vector2.Distance(p.Position, npc);
            if (d >= distance) continue;
            distance = d;
            best = p;
        }
        return best;
    }

    /// <summary>Teleport to the city aetheryte, then (for a shard) take the aethernet.</summary>
    public static List<Trip> Legs(AetherPoint point, VendorCatalog catalog, LifestreamIpc lifestream, IClientState clientState, IObjectTable objects)
    {
        bool At(AetherPoint p)
        {
            var me = objects.LocalPlayer;
            return me != null && clientState.TerritoryType == p.Territory
                   && Vector2.Distance(new Vector2(me.Position.X, me.Position.Z), p.Position) < ArrivedWithin;
        }

        var legs = new List<Trip>();
        var main = catalog.Point(point.MainId) ?? point;
        legs.Add(new Trip($"the {main.Name} aetheryte", () => lifestream.Teleport(main.AetheryteId), () => At(main)));
        if (!point.IsMain)
            legs.Add(new Trip($"{point.Name} (aethernet)", () => lifestream.AethernetTo(point.PlaceNameId), () => At(point)));
        return legs;
    }
}

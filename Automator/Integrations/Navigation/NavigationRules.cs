using System;
using System.Numerics;

namespace Automator.Integrations.Navigation;

/// <summary>The parts of <c>NavigationIpc</c> that need nothing from the game.</summary>
public static class NavigationRules
{
    /// <summary>
    /// How far above a destination to look for the floor under it: MappingTheRealm only returns floors at or below
    /// the point asked about, and an NPC can stand a little below the floor.
    /// </summary>
    private const float FloorLookUp = 1f;

    /// <summary>The Dalamud repository MappingTheRealm is installed from.</summary>
    public const string Feed = "https://love.puni.sh/ment.json";

    private const string NotThere = "MappingTheRealm isn't loaded or ready (install it from " + Feed + ")";

    /// <summary>The status while waiting for <paramref name="what"/> ("this zone") to be mapped.</summary>
    public static string MeshWaitText(bool available, string what, float progress)
        => !available ? "Waiting: " + NotThere
            : progress >= 0 ? $"MappingTheRealm is mapping {what} ({progress:P0})"
            : $"Waiting for MappingTheRealm to map {what}";

    /// <summary>Why waiting for <paramref name="what"/> to be mapped was given up.</summary>
    public static string MeshFailText(bool available, string what)
        => available ? $"MappingTheRealm didn't finish mapping {what}." : NotThere + ".";

    /// <summary>
    /// Null when MappingTheRealm's mesh for the current zone can be pathed on; otherwise its build progress (0-1,
    /// or below 0 when it hasn't started).
    /// </summary>
    public static float? MeshProgress(uint currentTerritory,
        (uint TerritoryId, bool GroundReady, bool FlightReady, bool JumpsReady, bool IsBuilding, float Progress) status)
        => status.TerritoryId == currentTerritory && (status.GroundReady || (status.FlightReady && !status.IsBuilding))
            ? null
            : status.Progress;

    /// <summary>
    /// Where to walk to get within <paramref name="range"/> of a point that may not be on the mesh (behind a
    /// counter, say): the reachable floor at it, else the nearest point on the mesh, if either is within the range;
    /// else the point itself.
    /// </summary>
    /// <param name="floor">The reachable floor at or below a point, within a radius.</param>
    /// <param name="nearest">The nearest point on the mesh, within a horizontal and a vertical distance.</param>
    public static Vector3 WalkTarget(Vector3 destination, float range, Func<Vector3, float, Vector3?> floor,
        Func<Vector3, float, float, Vector3?> nearest)
    {
        bool Near(Vector3? point) => point is { } p && Vector3.Distance(p, destination) <= range;

        var under = floor(destination + new Vector3(0, Math.Min(range, FloorLookUp), 0), range);
        if (Near(under)) return under!.Value;
        var close = nearest(destination, range, range);
        return Near(close) ? close!.Value : destination;
    }
}

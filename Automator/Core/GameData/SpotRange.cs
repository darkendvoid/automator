using System;
using System.Numerics;

namespace Automator.Core.GameData;

/// <summary>
/// Whether the character is still at a recorded spot. Looser than the trip's own arrival: getting off a mount drops
/// the character (from well up, when the spot was flown to), and it can drift a little as it comes to rest. Judged
/// strictly, a trip that arrived would be made again and then count as failed.
/// </summary>
public static class SpotRange
{
    /// <summary>Yalms allowed across the ground beyond the trip's arrival range: the drift.</summary>
    public const float Drift = 1f;

    /// <summary>Yalms allowed up or down: the drop off the mount.</summary>
    public const float Drop = 10f;

    public static bool IsAt(Vector3 position, Vector3 spot, float arriveRange)
        => Vector2.Distance(new Vector2(position.X, position.Z), new Vector2(spot.X, spot.Z)) <= arriveRange + Drift
           && Math.Abs(position.Y - spot.Y) <= Drop;
}

using System;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;

namespace Automator.Core.GameData;

/// <summary>World Visit: whether the character is queued (or getting ready) to travel to another World.</summary>
public static class WorldTravel
{
    /// <summary>The most a World Visit queue may hold a trip up before it counts as failed.</summary>
    public static readonly TimeSpan QueueLimit = TimeSpan.FromMinutes(30);

    /// <summary>
    /// In the World Visit queue, or about to leave: standing still while Lifestream waits is the trip going, not
    /// stuck, and cancelling would lose the place in the queue.
    /// </summary>
    public static bool Queued(ICondition condition)
        => condition[ConditionFlag.WaitingToVisitOtherWorld] || condition[ConditionFlag.ReadyingVisitOtherWorld];
}

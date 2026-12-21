using System;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;

namespace Automator.Core.GameData;

/// <summary>
/// Whether the character is free to be handed to another plugin: not in combat, a duty, a cutscene, a
/// craft, a gathering window, a cast or a menu, and still for a moment. Mounted or hovering in the air is free for
/// Automator's own steps (they travel, gather and teleport from there); only the AutoRetainer hand-over needs the
/// character on the ground (<c>groundOnly</c>). Call <see cref="Track"/> every frame so it knows how long the
/// character has been still.
/// </summary>
public sealed class PlayerReadiness
{
    private static readonly TimeSpan SettleTime = TimeSpan.FromSeconds(1);

    private readonly ICondition condition;
    private readonly IObjectTable objects;
    private Vector3 lastPosition;
    private DateTime stillSince = DateTime.MinValue;

    private readonly bool groundOnly;

    public PlayerReadiness(ICondition condition, IObjectTable objects, bool groundOnly = false)
    {
        this.condition = condition;
        this.objects = objects;
        this.groundOnly = groundOnly;
    }

    /// <summary>Remembers since when the character has been standing still.</summary>
    public void Track(DateTime now)
    {
        var me = objects.LocalPlayer;
        if (me == null)
        {
            stillSince = DateTime.MinValue;
            return;
        }
        if (Vector3.DistanceSquared(me.Position, lastPosition) > 0.0004f)
        {
            lastPosition = me.Position;
            stillSince = DateTime.MinValue;
        }
        else if (stillSince == DateTime.MinValue)
        {
            stillSince = now;
        }
    }

    /// <summary>
    /// Why the character can't be handed to any step yet (loading, a cutscene, a cast, the World Visit queue), or
    /// null. For steps that run anywhere or see to their own position.
    /// </summary>
    public string? Unsettled(DateTime now) => Unsettled(cutsceneHolds: true);

    private string? Unsettled(bool cutsceneHolds)
    {
        if (objects.LocalPlayer == null) return "the character isn't loaded";
        if (condition[ConditionFlag.BetweenAreas] || condition[ConditionFlag.BetweenAreas51]) return "changing areas";
        if (cutsceneHolds && (condition[ConditionFlag.OccupiedInCutSceneEvent] || condition[ConditionFlag.WatchingCutscene]
                              || condition[ConditionFlag.WatchingCutscene78]))
            return "in a cutscene";
        if (condition[ConditionFlag.Casting]) return "casting";
        return WorldTravel.Queued(condition) ? "in the World Visit queue" : null;
    }

    /// <summary>
    /// <see cref="Unsettled"/>, or anything else that keeps the character from going where a step needs it: a duty,
    /// combat, being knocked out.
    /// </summary>
    public string? NotFree(DateTime now) => NotFree(now, cutsceneHolds: true);

    /// <param name="cutsceneHolds">False for a step that deals with a cutscene itself.</param>
    public string? NotFree(DateTime now, bool cutsceneHolds)
    {
        if (Unsettled(cutsceneHolds) is { } why) return why;
        if (condition[ConditionFlag.BoundByDuty] || condition[ConditionFlag.BoundByDuty56] || condition[ConditionFlag.BoundByDuty95])
            return "in a duty";
        if (condition[ConditionFlag.InCombat]) return "in combat";
        return condition[ConditionFlag.Unconscious] ? "knocked out" : null;
    }

    /// <summary>Why the character isn't free right now ("in combat", "still moving"...), or null when it is.</summary>
    public string? Blocker(DateTime now)
    {
        if (objects.LocalPlayer == null) return "the character isn't loaded";
        if (condition[ConditionFlag.InCombat]) return "in combat";
        if (condition[ConditionFlag.BoundByDuty] || condition[ConditionFlag.BoundByDuty56] || condition[ConditionFlag.BoundByDuty95])
            return "in a duty";
        if (condition[ConditionFlag.BetweenAreas] || condition[ConditionFlag.BetweenAreas51]) return "changing areas";
        if (condition[ConditionFlag.OccupiedInCutSceneEvent] || condition[ConditionFlag.WatchingCutscene] || condition[ConditionFlag.WatchingCutscene78])
            return "in a cutscene";
        if (condition[ConditionFlag.Crafting] || condition[ConditionFlag.PreparingToCraft] || condition[ConditionFlag.ExecutingCraftingAction])
            return "crafting";
        if (condition[ConditionFlag.Gathering] || condition[ConditionFlag.ExecutingGatheringAction]) return "gathering";
        if (condition[ConditionFlag.Casting]) return "casting";
        var flying = condition[ConditionFlag.InFlight];
        if (groundOnly && flying) return "flying";
        if (condition[ConditionFlag.Mounting]) return "mounting";
        // A jump on the ground lands in a moment; in the air the game can report jumping too, which is just flying.
        if (!flying && condition[ConditionFlag.Jumping]) return "jumping";
        if (condition[ConditionFlag.OccupiedInQuestEvent] || condition[ConditionFlag.OccupiedInEvent] || condition[ConditionFlag.Occupied])
            return "busy with an event or menu";
        if (condition[ConditionFlag.Unconscious]) return "knocked out";
        if (stillSince == DateTime.MinValue || now - stillSince < SettleTime) return "still moving";
        return null;
    }
}

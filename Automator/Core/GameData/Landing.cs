using System;
using Automator.Integrations.Navigation;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;

namespace Automator.Core.GameData;

/// <summary>
/// Brings a flying character down: the mount's Dismount, which mid-air descends and lands first. Where the game
/// won't land (over water, say), it flies to the nearest ground the navmesh says can be landed on and tries there.
/// For a run that stopped in the air between gathering nodes, so another plugin can take over. Game thread only.
/// </summary>
public sealed unsafe class Landing
{
    /// <summary>The Dismount general action.</summary>
    private const uint DismountAction = 23;

    private static readonly TimeSpan Retry = TimeSpan.FromSeconds(2);

    /// <summary>Still in the air this long after the first try: look for somewhere else to land.</summary>
    private static readonly TimeSpan FindGroundAfter = TimeSpan.FromSeconds(6);

    /// <summary>How far sideways to look for ground that can be landed on.</summary>
    private const float GroundSearch = 60f;

    private readonly ICondition condition;
    private readonly IObjectTable objects;
    private readonly NavigationIpc navigation;
    private DateTime nextTry = DateTime.MinValue;
    private DateTime? since;

    public Landing(ICondition condition, IObjectTable objects, NavigationIpc navigation)
    {
        this.condition = condition;
        this.objects = objects;
        this.navigation = navigation;
    }

    public bool Flying => condition[ConditionFlag.InFlight];

    /// <summary>One step down while flying: true while it's landing, false once on the ground. Call every frame.</summary>
    public bool Step(DateTime now)
    {
        if (!Flying)
        {
            // Down: end the flight to the ground found, if one was under way.
            if (since != null) navigation.StopMoving();
            since = null;
            return false;
        }
        since ??= now;
        if (now < nextTry) return true;
        nextTry = now + Retry;

        if (now - since > FindGroundAfter && !navigation.Moving
            && objects.LocalPlayer is { } me && navigation.LandableGround(me.Position, GroundSearch) is { } ground)
        {
            navigation.MoveCloseTo(ground, 1f, fly: true);
            return true;
        }
        var am = ActionManager.Instance();
        if (am != null && am->GetActionStatus(ActionType.GeneralAction, DismountAction) == 0)
            am->UseAction(ActionType.GeneralAction, DismountAction);
        return true;
    }
}

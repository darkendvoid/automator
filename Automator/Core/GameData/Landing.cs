using System;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;

namespace Automator.Core.GameData;

/// <summary>
/// Brings a flying character down: the mount's Dismount, which mid-air descends and lands first. For a run that
/// stopped in the air between gathering nodes, so another plugin can take over. Game thread only.
/// </summary>
public sealed unsafe class Landing
{
    /// <summary>The Dismount general action.</summary>
    private const uint DismountAction = 23;

    private static readonly TimeSpan Retry = TimeSpan.FromSeconds(2);

    private readonly ICondition condition;
    private DateTime nextTry = DateTime.MinValue;

    public Landing(ICondition condition) => this.condition = condition;

    public bool Flying => condition[ConditionFlag.InFlight];

    /// <summary>One step down while flying: true while it's landing, false once on the ground. Call every frame.</summary>
    public bool Step(DateTime now)
    {
        if (!Flying) return false;
        if (now < nextTry) return true;
        nextTry = now + Retry;
        var am = ActionManager.Instance();
        if (am != null && am->GetActionStatus(ActionType.GeneralAction, DismountAction) == 0)
            am->UseAction(ActionType.GeneralAction, DismountAction);
        return true;
    }
}

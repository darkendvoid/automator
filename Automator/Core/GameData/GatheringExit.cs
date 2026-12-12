using System;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;

namespace Automator.Core.GameData;

/// <summary>
/// After a run stops at a gathering node: closes the gathering window the way the game's close button does, once no
/// gathering action is going (<see cref="GameWindows"/> waits for that), and confirms leaving the node. Runs on the
/// framework update by itself, since nothing ticks once a run has stopped.
/// </summary>
public sealed class GatheringExit : IDisposable
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);

    private readonly IFramework framework;
    private readonly GameWindows windows;
    private readonly ICondition condition;
    private DateTime startedAt;

    public GatheringExit(IFramework framework, GameWindows windows, ICondition condition)
    {
        this.framework = framework;
        this.windows = windows;
        this.condition = condition;
    }

    public bool IsActive { get; private set; }

    /// <summary>Starts leaving the node, if the character is at one.</summary>
    public void Begin()
    {
        if (IsActive || (!condition[ConditionFlag.Gathering] && !condition[ConditionFlag.ExecutingGatheringAction])) return;
        IsActive = true;
        startedAt = DateTime.Now;
        framework.Update += OnUpdate;
    }

    private void OnUpdate(IFramework _)
    {
        var now = DateTime.Now;
        if (windows.CloseCraftingAndGathering(now) == null || now - startedAt > Limit) Dispose();
    }

    /// <summary>Stops leaving the node (a new run closes what's open itself).</summary>
    public void Cancel() => Dispose();

    public void Dispose()
    {
        if (!IsActive) return;
        IsActive = false;
        framework.Update -= OnUpdate;
    }
}

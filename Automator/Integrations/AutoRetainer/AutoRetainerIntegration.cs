using System;
using System.Numerics;
using Automator.Core;
using Automator.Core.Dependencies;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;

namespace Automator.Integrations.AutoRetainer;

/// <summary>
/// While an automation runs: when AutoRetainer reports this character's retainers or deployables
/// (submarines, airships) ready, pause the run, let AutoRetainer handle them in single-character multi mode,
/// wait until it is finished, then resume.
/// </summary>
/// <remarks>
/// Hooks into the framework update and AutoRetainer's finished event only while Automator is enabled and
/// "Enable AutoRetainer integration" is ticked.
/// </remarks>
public sealed class AutoRetainerIntegration : ISwitchable, IDisposable
{
    public const string PluginName = "AutoRetainer";

    private enum Phase
    {
        /// <summary>Checking every few seconds whether anything is ready.</summary>
        Watching,

        /// <summary>Run held; waiting until the character is free to hand over.</summary>
        WaitingToStart,

        /// <summary>AutoRetainer is working; waiting for it to finish.</summary>
        HandedOver,
    }

    private static readonly TimeSpan CheckInterval = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan SettleTime = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan StartTimeout = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan MinHandOver = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan HandOverTimeout = TimeSpan.FromMinutes(30);
    // If the finished event never comes: idle with multi mode off this long = done.
    private static readonly TimeSpan IdleMultiModeOff = TimeSpan.FromSeconds(8);
    // Or idle with nothing left ready for this character this long = done.
    private static readonly TimeSpan IdleNothingReady = TimeSpan.FromSeconds(15);
    // After a hand-over that left work undone (AutoRetainer won't act on it, e.g. a disabled retainer
    // type), wait this long before trying again so it can't loop.
    private static readonly TimeSpan RetryCooldown = TimeSpan.FromMinutes(10);
    // After a normal finish, give AutoRetainer's data a moment to catch up.
    private static readonly TimeSpan FinishCooldown = TimeSpan.FromSeconds(30);

    private readonly Configuration config;
    private readonly AutomationController controller;
    private readonly DependencyService deps;
    private readonly IFramework framework;
    private readonly ICondition condition;
    private readonly IObjectTable objects;
    private readonly IPlayerState player;
    private readonly IPluginLog log;
    private readonly AutoRetainerIpc ipc;

    private bool masterOn;
    private Phase phase = Phase.Watching;
    private DateTime nextCheck = DateTime.MinValue;
    private DateTime cooldownUntil = DateTime.MinValue;
    private DateTime phaseSince;
    private DateTime idleSince = DateTime.MinValue;
    private volatile bool finishedSignal;
    private string what = "";
    private Vector3 lastPosition;
    private DateTime stillSince = DateTime.MinValue;

    public AutoRetainerIntegration(IDalamudPluginInterface pi, Configuration config, AutomationController controller,
        DependencyService deps, IFramework framework, ICondition condition, IObjectTable objects, IPlayerState player,
        IPluginLog log)
    {
        this.config = config;
        this.controller = controller;
        this.deps = deps;
        this.framework = framework;
        this.condition = condition;
        this.objects = objects;
        this.player = player;
        this.log = log;
        ipc = new AutoRetainerIpc(pi, log);
    }

    /// <summary>Hooked up: Automator is on and the setting is ticked.</summary>
    public bool IsEnabled { get; private set; }

    public bool AutoRetainerLoaded => deps.IsLoaded(PluginName);

    /// <summary>One line for the Settings tab.</summary>
    public string Status
    {
        get
        {
            if (!config.AutoRetainerIntegration) return "Off";
            if (!masterOn) return "Off while Automator is disabled";
            if (!AutoRetainerLoaded) return "Waiting for AutoRetainer to be installed and enabled";
            return phase switch
            {
                Phase.WaitingToStart => $"{Capitalise(what)} ready: waiting for the character to be free",
                Phase.HandedOver => $"AutoRetainer is handling {what}",
                _ when !controller.IsRunning => "Watching: acts while an automation is running",
                _ when DateTime.UtcNow < cooldownUntil => $"Watching (next check in {(cooldownUntil - DateTime.UtcNow).TotalSeconds:0}s)",
                _ => "Watching for retainers and deployables",
            };
        }
    }

    /// <summary>The master switch turned on.</summary>
    public void Enable()
    {
        masterOn = true;
        Apply();
    }

    /// <summary>The master switch turned off.</summary>
    public void Disable()
    {
        masterOn = false;
        Apply();
    }

    /// <summary>Call after the setting changes.</summary>
    public void Apply()
    {
        var want = masterOn && config.AutoRetainerIntegration;
        if (want == IsEnabled) return;
        if (want)
        {
            IsEnabled = true;
            phase = Phase.Watching;
            nextCheck = DateTime.MinValue;
            ipc.SubscribeFinished(OnFinished);
            framework.Update += OnUpdate;
            log.Information("AutoRetainer integration on");
        }
        else
        {
            framework.Update -= OnUpdate;
            ipc.UnsubscribeFinished();
            IsEnabled = false;
            // Setting switched off mid hand-over: hand the run back (AutoRetainer finishes on its own).
            // When Automator itself is being disabled the controller stops the run instead.
            if (masterOn && phase != Phase.Watching && controller.IsHeld)
                controller.ReleaseHold("Resumed: AutoRetainer integration switched off");
            phase = Phase.Watching;
            log.Information("AutoRetainer integration off");
        }
    }

    private void OnFinished()
    {
        if (phase == Phase.HandedOver) finishedSignal = true;
    }

    private void OnUpdate(IFramework _)
    {
        var now = DateTime.UtcNow;
        TrackMovement(now);

        switch (phase)
        {
            case Phase.Watching:
                Watch(now);
                break;
            case Phase.WaitingToStart:
                WaitToStart(now);
                break;
            case Phase.HandedOver:
                WaitForFinish(now);
                break;
        }
    }

    private void Watch(DateTime now)
    {
        if (!controller.IsRunning || now < nextCheck || now < cooldownUntil) return;
        nextCheck = now + CheckInterval;
        if (!AutoRetainerLoaded || !player.IsLoaded || player.ContentId == 0) return;

        var retainers = ipc.RetainersReady() == true;
        var deployables = ipc.DeployablesReady(player.ContentId) == true;
        if (!retainers && !deployables) return;

        what = retainers && deployables ? "retainers and deployables" : retainers ? "retainers" : "deployables";
        if (!controller.Hold($"Waiting for AutoRetainer ({what} ready)")) return;
        log.Information("AutoRetainer reports {What} ready; holding the run", what);
        Enter(Phase.WaitingToStart, now);
    }

    private void WaitToStart(DateTime now)
    {
        // Stopped by the user meanwhile: nothing to hand back.
        if (!controller.IsHeld)
        {
            Enter(Phase.Watching, now);
            return;
        }

        // AutoRetainer may already be at it (its own multi mode, or the bell); count that as started.
        var busy = ipc.IsBusy() == true;
        if (!busy)
        {
            var blocker = HandOverBlocker(now);
            if (blocker != null)
            {
                if (now - phaseSince > StartTimeout)
                {
                    controller.Activity.Add(LogLevel.Warning, $"AutoRetainer hand-over didn't start: {blocker}. Trying again in 10 minutes.");
                    cooldownUntil = now + RetryCooldown;
                    controller.ReleaseHold("Resumed: AutoRetainer hand-over didn't start");
                    Enter(Phase.Watching, now);
                }
                return;
            }

            if (!ipc.EnableSingleMultiMode())
            {
                controller.Activity.Add(LogLevel.Error, "AutoRetainer refused single-character multi mode. Trying again in 10 minutes.");
                cooldownUntil = now + RetryCooldown;
                controller.ReleaseHold("Resumed: AutoRetainer hand-over failed");
                Enter(Phase.Watching, now);
                return;
            }
        }

        controller.Activity.Add(LogLevel.Info, $"AutoRetainer is handling {what} (single-character multi mode)");
        finishedSignal = false;
        idleSince = DateTime.MinValue;
        Enter(Phase.HandedOver, now);
    }

    private void WaitForFinish(DateTime now)
    {
        if (!controller.IsHeld)
        {
            // Stopped by the user; AutoRetainer carries on by itself.
            Enter(Phase.Watching, now);
            return;
        }

        if (finishedSignal)
        {
            Finish(now, "AutoRetainer finished");
            return;
        }
        if (now - phaseSince > HandOverTimeout)
        {
            controller.Stop("Stopped: AutoRetainer took over 30 minutes");
            Enter(Phase.Watching, now);
            return;
        }
        if (now - phaseSince < MinHandOver) return;

        // Fallbacks in case the finished event doesn't come.
        if (ipc.IsBusy() == true || condition[ConditionFlag.OccupiedSummoningBell])
        {
            idleSince = DateTime.MinValue;
            return;
        }
        if (idleSince == DateTime.MinValue)
        {
            idleSince = now;
            return;
        }
        if (ipc.MultiModeEnabled() == false && now - idleSince > IdleMultiModeOff)
        {
            Finish(now, "AutoRetainer is idle with multi mode off");
            return;
        }
        if (now - idleSince > IdleNothingReady && !AnythingReady())
            Finish(now, "AutoRetainer is idle and nothing is left to do");
    }

    private void Finish(DateTime now, string why)
    {
        log.Information("AutoRetainer hand-over done: {Why}", why);
        // Still something ready means AutoRetainer won't act on it: don't loop on it.
        var leftover = AnythingReady();
        cooldownUntil = now + (leftover ? RetryCooldown : FinishCooldown);
        if (leftover)
            controller.Activity.Add(LogLevel.Warning, "AutoRetainer left some retainers or deployables ready (check its settings). Not trying again for 10 minutes.");
        controller.ReleaseHold($"Resumed: {why}");
        Enter(Phase.Watching, now);
    }

    private bool AnythingReady()
        => player.IsLoaded && player.ContentId != 0
           && (ipc.RetainersReady() == true || ipc.DeployablesReady(player.ContentId) == true);

    /// <summary>Why the character can't be handed over right now, or null when it can.</summary>
    private string? HandOverBlocker(DateTime now)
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
        if (condition[ConditionFlag.Gathering]) return "gathering";
        if (condition[ConditionFlag.Casting]) return "casting";
        if (condition[ConditionFlag.Jumping] || condition[ConditionFlag.InFlight] || condition[ConditionFlag.Mounting])
            return "jumping, flying or mounting";
        if (condition[ConditionFlag.OccupiedInQuestEvent] || condition[ConditionFlag.OccupiedInEvent] || condition[ConditionFlag.Occupied])
            return "busy with an event or menu";
        if (condition[ConditionFlag.Unconscious]) return "knocked out";
        if (stillSince == DateTime.MinValue || now - stillSince < SettleTime) return "still moving";
        return null;
    }

    /// <summary>Remembers since when the character has been standing still.</summary>
    private void TrackMovement(DateTime now)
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

    private void Enter(Phase next, DateTime now)
    {
        phase = next;
        phaseSince = now;
    }

    private static string Capitalise(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];

    public void Dispose()
    {
        masterOn = false;
        Apply();
        ipc.Dispose();
    }
}

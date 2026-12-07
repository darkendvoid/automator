using System;
using Automator.Core;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Services;
using Dalamud.Utility;

namespace Automator.Integrations.Ipc;

/// <summary>
/// What Automator offers other plugins and scripts over Dalamud IPC: whether it's on, whether a run is going and what
/// it's doing, and Start / Pause / Resume / Stop (as /automator does). Every name starts with "Automator.". Nothing
/// here says anything about the character, its retainers or its items. Listed in the README under "IPC for other
/// plugins"; <see cref="ApiVersion"/> goes up when any of it changes shape.
/// </summary>
public sealed class AutomatorIpc : IDisposable
{
    /// <summary>Bumped when a call is removed or changes its arguments; new calls don't bump it.</summary>
    public const int ApiVersion = 1;

    private readonly Plugin plugin;
    private readonly IFramework framework;
    private readonly IPluginLog log;

    private readonly ICallGateProvider<int> apiVersion;
    private readonly ICallGateProvider<bool> isEnabled;
    private readonly ICallGateProvider<string> getState;
    private readonly ICallGateProvider<string> getStatus;
    private readonly ICallGateProvider<string> getCurrentStep;
    private readonly ICallGateProvider<string> getRunName;
    private readonly ICallGateProvider<int> getRound;
    private readonly ICallGateProvider<bool> start;
    private readonly ICallGateProvider<bool> pause;
    private readonly ICallGateProvider<bool> resume;
    private readonly ICallGateProvider<bool> stop;
    private readonly ICallGateProvider<string, string, object> stateChanged;

    public AutomatorIpc(Plugin plugin, IDalamudPluginInterface pi, IFramework framework, IPluginLog log)
    {
        this.plugin = plugin;
        this.framework = framework;
        this.log = log;

        apiVersion = pi.GetIpcProvider<int>("Automator.ApiVersion");
        isEnabled = pi.GetIpcProvider<bool>("Automator.IsEnabled");
        getState = pi.GetIpcProvider<string>("Automator.GetState");
        getStatus = pi.GetIpcProvider<string>("Automator.GetStatus");
        getCurrentStep = pi.GetIpcProvider<string>("Automator.GetCurrentStep");
        getRunName = pi.GetIpcProvider<string>("Automator.GetRunName");
        getRound = pi.GetIpcProvider<int>("Automator.GetRound");
        start = pi.GetIpcProvider<bool>("Automator.Start");
        pause = pi.GetIpcProvider<bool>("Automator.Pause");
        resume = pi.GetIpcProvider<bool>("Automator.Resume");
        stop = pi.GetIpcProvider<bool>("Automator.Stop");
        stateChanged = pi.GetIpcProvider<string, string, object>("Automator.StateChanged");

        apiVersion.RegisterFunc(() => ApiVersion);
        isEnabled.RegisterFunc(() => plugin.IsEnabled);
        getState.RegisterFunc(() => StateName(plugin.Controller.State));
        getStatus.RegisterFunc(() => plugin.Controller.Status);
        getCurrentStep.RegisterFunc(() => plugin.Controller.IsActive ? plugin.Runner.CurrentStepLabel ?? "" : "");
        getRunName.RegisterFunc(() => plugin.Controller.IsActive ? plugin.Controller.Selected?.Name ?? "" : "");
        getRound.RegisterFunc(() => plugin.Controller.IsActive ? plugin.Runner.Round : 0);
        start.RegisterFunc(() => OnGameThread(Start));
        pause.RegisterFunc(() => OnGameThread(Pause));
        resume.RegisterFunc(() => OnGameThread(Resume));
        stop.RegisterFunc(() => OnGameThread(Stop));

        plugin.Controller.StateChanged += OnStateChanged;
    }

    /// <summary>"Idle", "Running" or "Paused", as <c>Automator.GetState</c> and <c>Automator.StateChanged</c> give it.</summary>
    public static string StateName(RunState state) => state switch
    {
        RunState.Running => "Running",
        RunState.Paused => "Paused",
        _ => "Idle",
    };

    /// <summary>True when a run is going afterwards (it started, or one already was).</summary>
    private bool Start()
    {
        if (!plugin.IsEnabled) return false;
        if (!plugin.Controller.IsActive) plugin.Controller.StartByUser();
        return plugin.Controller.IsActive;
    }

    /// <summary>True when the run is paused afterwards. A run Automator itself has paused (for AutoRetainer) stays as it is.</summary>
    private bool Pause()
    {
        if (plugin.Controller.IsRunning) plugin.Controller.Pause();
        return plugin.Controller.IsPaused;
    }

    /// <summary>True when the run is going afterwards. False while Automator itself holds it paused.</summary>
    private bool Resume()
    {
        if (plugin.Controller.IsPaused) plugin.Controller.Resume();
        return plugin.Controller.IsRunning;
    }

    /// <summary>True when nothing is running afterwards.</summary>
    private bool Stop()
    {
        if (plugin.Controller.IsActive) plugin.Controller.Stop("Stopped by another plugin");
        return !plugin.Controller.IsActive;
    }

    /// <summary>
    /// Runs <paramref name="action"/> on the game's main thread and returns its answer: right away when called there
    /// (a framework update, or another plugin's window, which is drawn on that thread outside the update and would
    /// never see a queued call finish), otherwise waiting for the next framework update.
    /// </summary>
    private bool OnGameThread(Func<bool> action)
    {
        try
        {
            return ThreadSafety.IsMainThread ? action() : framework.RunOnFrameworkThread(action).GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            log.Warning(ex, "An IPC call from another plugin failed");
            return false;
        }
    }

    private void OnStateChanged(RunState state, string reason)
    {
        try
        {
            stateChanged.SendMessage(StateName(state), reason);
        }
        catch (Exception ex)
        {
            log.Warning(ex, "Telling other plugins that the run is now {State} failed", state);
        }
    }

    public void Dispose()
    {
        plugin.Controller.StateChanged -= OnStateChanged;
        apiVersion.UnregisterFunc();
        isEnabled.UnregisterFunc();
        getState.UnregisterFunc();
        getStatus.UnregisterFunc();
        getCurrentStep.UnregisterFunc();
        getRunName.UnregisterFunc();
        getRound.UnregisterFunc();
        start.UnregisterFunc();
        pause.UnregisterFunc();
        resume.UnregisterFunc();
        stop.UnregisterFunc();
    }
}

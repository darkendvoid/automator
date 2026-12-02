using System;
using System.Diagnostics;
using Dalamud.Plugin.Services;

namespace Automator.Core;

public enum RunState
{
    Stopped,
    Running,
    Paused,
}

/// <summary>
/// Owns the Start / Pause / Resume / Stop lifecycle and drives the selected <see cref="IAutomation"/>
/// from the framework update, so automations run on the game thread.
/// </summary>
public sealed class AutomationController : ISwitchable, IDisposable
{
    private readonly IFramework framework;
    private readonly IPluginLog log;
    private readonly Stopwatch elapsed = new();

    public AutomationController(IFramework framework, IPluginLog log)
    {
        this.framework = framework;
        this.log = log;
    }

    /// <summary>Off: nothing runs and the framework update isn't hooked.</summary>
    public bool IsEnabled { get; private set; }

    public void Enable()
    {
        if (IsEnabled) return;
        IsEnabled = true;
        framework.Update += OnUpdate;
    }

    public void Disable()
    {
        if (!IsEnabled) return;
        Stop("Stopped: Automator disabled");
        framework.Update -= OnUpdate;
        IsEnabled = false;
    }

    public RunState State { get; private set; } = RunState.Stopped;
    public bool IsRunning => State == RunState.Running;
    public bool IsPaused => State == RunState.Paused;
    public bool IsActive => State != RunState.Stopped;

    /// <summary>Time spent running, pauses not counted.</summary>
    public TimeSpan Elapsed => elapsed.Elapsed;

    public DateTime? StartedAt { get; private set; }

    /// <summary>The automation Start runs. Can't be changed while one is active.</summary>
    public IAutomation? Selected { get; private set; }

    public ActivityLog Activity { get; } = new();

    /// <summary>Raised on the game thread after every state change, with a short reason.</summary>
    public event Action<RunState, string>? StateChanged;

    public string Status => State switch
    {
        RunState.Stopped when !IsEnabled => "Disabled",
        RunState.Stopped => Selected == null ? "Idle: no automation selected" : "Idle",
        RunState.Paused => "Paused",
        _ => Selected?.Status is { Length: > 0 } s ? s : "Running",
    };

    public void Select(IAutomation? automation)
    {
        if (IsActive) return;
        Selected = automation;
    }

    public void Start()
    {
        if (IsActive || !IsEnabled) return;
        State = RunState.Running;
        StartedAt = DateTime.Now;
        elapsed.Restart();
        Activity.Add(LogLevel.Success, Selected == null ? "Started" : $"Started {Selected.Name}");
        Safely(() => Selected?.OnStart(this));
        if (State == RunState.Running)
            StateChanged?.Invoke(State, "Started");
    }

    public void Pause()
    {
        if (State != RunState.Running) return;
        State = RunState.Paused;
        elapsed.Stop();
        Activity.Add(LogLevel.Warning, "Paused");
        Safely(() => Selected?.OnPause(this));
        StateChanged?.Invoke(State, "Paused");
    }

    public void Resume()
    {
        if (State != RunState.Paused) return;
        State = RunState.Running;
        elapsed.Start();
        Activity.Add(LogLevel.Success, "Resumed");
        Safely(() => Selected?.OnResume(this));
        StateChanged?.Invoke(State, "Resumed");
    }

    public void TogglePause()
    {
        if (IsPaused) Resume();
        else Pause();
    }

    public void Stop(string reason = "Stopped")
    {
        if (!IsActive) return;
        State = RunState.Stopped;
        elapsed.Stop();
        Activity.Add(LogLevel.Info, reason);
        Safely(() => Selected?.OnStop(this));
        StateChanged?.Invoke(State, reason);
    }

    private void OnUpdate(IFramework _)
    {
        if (State != RunState.Running || Selected == null) return;
        Safely(() => Selected.Tick(this));
    }

    /// <summary>An automation that throws is stopped rather than taking the plugin down.</summary>
    private void Safely(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            log.Error(ex, "Automation {Name} failed", Selected?.Name ?? "(none)");
            Activity.Add(LogLevel.Error, $"Error: {ex.Message}");
            if (IsActive)
            {
                State = RunState.Stopped;
                elapsed.Stop();
                StateChanged?.Invoke(State, $"Stopped after an error: {ex.Message}");
            }
        }
    }

    public void Dispose()
    {
        Stop("Plugin unloaded");
        Disable();
    }
}

using System;
using System.Collections.Generic;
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

    /// <summary>What the current (or last) run has done, for the Dashboard. Cleared on Start.</summary>
    public RunStats Stats { get; } = new();

    /// <summary>Raised on the game thread after every state change, with a short reason.</summary>
    public event Action<RunState, string>? StateChanged;

    /// <summary>Raised after a run stopped because of an error (<see cref="Fail"/> or an exception), with the error.</summary>
    public event Action<string>? Failed;

    /// <summary>
    /// Why another part of Automator (e.g. the AutoRetainer integration) has paused the run, or null.
    /// While held, Pause / Resume are locked; the holder resumes with <see cref="ReleaseHold"/>.
    /// Stop still works and clears the hold.
    /// </summary>
    public string? HoldReason { get; private set; }

    public bool IsHeld => HoldReason != null;

    /// <summary>What the status said just before the run last stopped, for the log when it stopped with an error.</summary>
    public string StatusAtStop { get; private set; } = "";

    public string Status => State switch
    {
        RunState.Stopped when !IsEnabled => "Disabled",
        RunState.Stopped => Selected == null ? "Idle: no sequence selected" : "Idle",
        RunState.Paused when HoldReason != null => HoldReason,
        RunState.Paused when pendingPause != null => $"Pausing: {settlingOn ?? StepPausing ?? "closing windows"}",
        RunState.Paused => "Paused",
        _ => Selected?.Status is { Length: > 0 } s ? s : "Running",
    };

    public void Select(IAutomation? automation)
    {
        if (IsActive) return;
        Selected = automation;
    }

    /// <summary>Whether a Start by the user (<see cref="StartByUser"/>) empties the Activity log first.</summary>
    public Func<bool> ClearActivityOnUserStart { get; set; } = () => false;

    /// <summary>Start as the user asked for it (the Start button, /automator start): may clear the Activity log first.</summary>
    public void StartByUser()
    {
        if (IsActive || !IsEnabled) return;
        if (ClearActivityOnUserStart()) Activity.Clear();
        Start();
    }

    /// <summary>Why nothing can start right now (critical plugins missing), or null.</summary>
    public Func<string?> StartBlocker { get; set; } = () => null;

    public void Start()
    {
        if (IsActive || !IsEnabled) return;
        if (StartBlocker() is { } blocked)
        {
            Activity.Add(LogLevel.Error, $"Can't start: {blocked}");
            return;
        }
        State = RunState.Running;
        StartedAt = DateTime.Now;
        elapsed.Restart();
        Stats.Reset();
        Activity.Add(LogLevel.Success, Selected == null ? "Started" : $"Started {Selected.Name}");
        Safely(() => Selected?.OnStart(this));
        if (State == RunState.Running)
            StateChanged?.Invoke(State, "Started");
    }

    /// <summary>
    /// After a pause by the user or another plugin, called every frame until it returns null: one step towards closing
    /// what the paused step left open (the crafting log, a gathering window), returning what it's waiting on. The
    /// pause is announced (<see cref="StateChanged"/>) only once it has, so whoever takes over finds the character free.
    /// </summary>
    public Func<DateTime, string?> SettleOnPause { get; set; } = _ => null;

    /// <summary>Paused, but still closing what the paused step left open; <see cref="StateChanged"/> hasn't said Paused yet.</summary>
    public bool IsPausing => State == RunState.Paused && pendingPause != null;

    /// <summary>Give up closing windows after this long and announce the pause anyway.</summary>
    private static readonly TimeSpan SettleLimit = TimeSpan.FromMinutes(2);

    /// <summary>
    /// While paused (held or not): what the paused automation is still doing to come to rest (the gathering node in
    /// hand being finished), or null once it's at rest. Asked of it every paused frame.
    /// </summary>
    public string? StepPausing { get; private set; }

    /// <summary>The pause reason still to announce while <see cref="IsPausing"/>.</summary>
    private string? pendingPause;
    private string? settlingOn;
    private DateTime settleSince;

    /// <summary>Pause by the user (button or command) or another plugin. Ignored while held.</summary>
    public void Pause()
    {
        if (IsHeld) return;
        PauseInternal("Paused", settle: true);
    }

    /// <summary>Resume by the user (button or command). Ignored while held.</summary>
    public void Resume()
    {
        if (IsHeld) return;
        ResumeInternal("Resumed");
    }

    public void TogglePause()
    {
        if (IsPaused) Resume();
        else Pause();
    }

    /// <summary>
    /// Pause on behalf of another part of Automator. Only takes a running run; returns false otherwise.
    /// </summary>
    public bool Hold(string reason)
    {
        if (State != RunState.Running) return false;
        HoldReason = reason;
        PauseInternal($"Paused: {reason}");
        return IsPaused;
    }

    /// <summary>Ends a hold and resumes, unless the run was stopped meanwhile.</summary>
    public void ReleaseHold(string reason)
    {
        if (HoldReason == null) return;
        HoldReason = null;
        ResumeInternal(reason);
    }

    /// <remarks>
    /// With <paramref name="settle"/> the pause is announced only once <see cref="SettleOnPause"/> has closed what was
    /// left open. A hold doesn't settle: its holder frees the character itself (the AutoRetainer hand-over also lands).
    /// </remarks>
    private void PauseInternal(string reason, bool settle = false)
    {
        if (State != RunState.Running) return;
        State = RunState.Paused;
        elapsed.Stop();
        Activity.Add(LogLevel.Warning, reason);
        // A step that threw while pausing has stopped the run (and said so): don't also announce a pause.
        if (!Safely(() => Selected?.OnPause(this))) return;
        if (!AskPausing()) return;
        if (settle)
        {
            pendingPause = reason;
            settlingOn = null;
            settleSince = DateTime.Now;
            if (!Settled(DateTime.Now)) return;
        }
        StateChanged?.Invoke(State, reason);
    }

    /// <summary>
    /// One step of closing what the paused step left open. True (and the pending pause cleared) once nothing is left,
    /// or after <see cref="SettleLimit"/>.
    /// </summary>
    private bool Settled(DateTime now)
    {
        string? waiting;
        try
        {
            waiting = SettleOnPause(now);
        }
        catch (Exception ex)
        {
            log.Warning(ex, "Closing windows after a pause failed");
            waiting = null;
        }
        if (waiting != null && now - settleSince < SettleLimit)
        {
            settlingOn = waiting;
            return false;
        }
        if (waiting != null)
            Activity.Add(LogLevel.Warning, $"Paused without closing everything after {SettleLimit.TotalMinutes:0} minutes ({waiting})");
        pendingPause = null;
        settlingOn = null;
        return true;
    }

    private void ClearPendingPause()
    {
        pendingPause = null;
        settlingOn = null;
        StepPausing = null;
    }

    /// <summary>Asks the paused automation how it's coming to rest (<see cref="StepPausing"/>). False when it threw (the run stopped).</summary>
    private bool AskPausing()
    {
        string? resting = null;
        var ok = Safely(() => resting = Selected?.Pausing(this));
        StepPausing = ok ? resting : null;
        return ok;
    }

    private void ResumeInternal(string reason)
    {
        if (State != RunState.Paused) return;
        ClearPendingPause();
        State = RunState.Running;
        elapsed.Start();
        Activity.Add(LogLevel.Success, reason);
        if (!Safely(() => Selected?.OnResume(this))) return;
        StateChanged?.Invoke(State, reason);
    }

    public void Stop(string reason = "Stopped") => StopInternal(reason, LogLevel.Info);

    /// <summary>Stops the run because something went wrong: logged as an error, and <see cref="Failed"/> is raised.</summary>
    public void Fail(string error)
    {
        if (!IsActive) return;
        StopInternal($"Stopped with an error: {error}", LogLevel.Error);
        Failed?.Invoke(error);
    }

    private void StopInternal(string reason, LogLevel level)
    {
        if (!IsActive) return;
        StatusAtStop = Status;
        HoldReason = null;
        ClearPendingPause();
        State = RunState.Stopped;
        elapsed.Stop();
        Activity.Add(level, reason);
        Safely(() => Selected?.OnStop(this));
        StateChanged?.Invoke(State, reason);
    }

    private void OnUpdate(IFramework _)
    {
        if (State == RunState.Paused)
        {
            if (!AskPausing()) return;
            if (pendingPause is { } pausing && Settled(DateTime.Now)) StateChanged?.Invoke(State, pausing);
            return;
        }
        if (pendingPause != null) ClearPendingPause();
        if (State != RunState.Running || Selected == null) return;
        Safely(() => Selected.Tick(this));
        TraceStatus();
    }

    private static readonly System.Text.RegularExpressions.Regex Numbers = new(@"\d[\d.,:%]*", System.Text.RegularExpressions.RegexOptions.Compiled);
    private static readonly TimeSpan StatusRepeat = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan StatusHeartbeat = TimeSpan.FromMinutes(5);
    private readonly Dictionary<string, (DateTime Seen, DateTime Logged)> statusSeen = new();
    private string? lastStatusShape;

    /// <summary>
    /// Debug Logging: each new status ("Walking to the summoning bell (12 y)") once, so the log shows what a step was
    /// doing between its start and end. Counts and distances don't make a status new. Statuses that keep taking turns
    /// (another plugin's "Moving to node" / "Gathering") are written again only after half a minute without them, or
    /// every few minutes while they go on, so a long step can't flood the log.
    /// </summary>
    private void TraceStatus()
    {
        if (!DebugLog.On) return;
        var status = Status;
        var shape = Numbers.Replace(status, "#");
        if (shape == lastStatusShape) return;
        lastStatusShape = shape;
        var now = DateTime.UtcNow;
        var write = !statusSeen.TryGetValue(shape, out var last) || now - last.Seen >= StatusRepeat || now - last.Logged >= StatusHeartbeat;
        if (statusSeen.Count > 500) statusSeen.Clear();
        statusSeen[shape] = (now, write ? now : last.Logged);
        if (write) DebugLog.Write("Status: {Status}", status);
    }

    /// <summary>An automation that throws is stopped rather than taking the plugin down. False when it threw.</summary>
    private bool Safely(Action action)
    {
        try
        {
            action();
            return true;
        }
        catch (Exception ex)
        {
            log.Error(ex, "Automation {Name} failed", Selected?.Name ?? "(none)");
            Activity.Add(LogLevel.Error, $"Error: {ex.Message}");
            if (IsActive)
            {
                StatusAtStop = Status;
                HoldReason = null;
                ClearPendingPause();
                State = RunState.Stopped;
                elapsed.Stop();
                // Let the automation tidy up (switch other plugins off), but never loop back in here.
                try
                {
                    Selected?.OnStop(this);
                }
                catch (Exception stopEx)
                {
                    log.Error(stopEx, "Stopping {Name} after an error failed too", Selected?.Name ?? "(none)");
                }
                StateChanged?.Invoke(State, $"Stopped after an error: {ex.Message}");
                Failed?.Invoke(ex.Message);
            }
            return false;
        }
    }

    public void Dispose()
    {
        Stop("Plugin unloaded");
        Disable();
    }
}

using Automator.Core;
using System;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Services;

namespace Automator.Integrations.AutoRetainer;

/// <summary>
/// The parts of AutoRetainer's IPC that Automator uses. Calls return null when AutoRetainer isn't loaded
/// or a call fails, so callers treat "unknown" separately from "no".
/// </summary>
public sealed class AutoRetainerIpc : IDisposable
{
    private const string PluginState = "AutoRetainer.PluginState.";

    private readonly IPluginLog log;
    private readonly ICallGateSubscriber<bool> retainersReady;
    private readonly ICallGateSubscriber<ulong, bool?> vesselsReady;
    private readonly ICallGateSubscriber<bool> isBusy;
    private readonly ICallGateSubscriber<bool> multiModeEnabled;
    private readonly ICallGateSubscriber<int?, object> enableSingleMultiMode;
    private readonly ICallGateSubscriber<object> singleMultiModeFinished;
    private readonly ICallGateSubscriber<object> abortAllTasks;
    private Action? finishedHandler;

    public AutoRetainerIpc(IDalamudPluginInterface pi, IPluginLog log)
    {
        this.log = log;
        retainersReady = pi.GetIpcSubscriber<bool>(PluginState + "AreAnyRetainersAvailableForCurrentChara");
        vesselsReady = pi.GetIpcSubscriber<ulong, bool?>(PluginState + "AreAnyEnabledVesselsReady");
        isBusy = pi.GetIpcSubscriber<bool>(PluginState + "IsBusy");
        multiModeEnabled = pi.GetIpcSubscriber<bool>("AutoRetainer.GetMultiModeEnabled");
        // AutoRetainer's parameter is its MultiModeType?; null means "use AutoRetainer's own setting".
        enableSingleMultiMode = pi.GetIpcSubscriber<int?, object>(PluginState + "EnableSingleMultiMode");
        singleMultiModeFinished = pi.GetIpcSubscriber<object>(PluginState + "OnSingleMultiModeFinished");
        abortAllTasks = pi.GetIpcSubscriber<object>(PluginState + "AbortAllTasks");
    }

    /// <summary>Any of this character's enabled retainers back from their venture.</summary>
    public bool? RetainersReady() => Call(() => retainersReady.InvokeFunc());

    /// <summary>Any of the character's enabled submarines or airships back.</summary>
    public bool? DeployablesReady(ulong contentId) => Call(() => vesselsReady.InvokeFunc(contentId) ?? false);

    /// <summary>AutoRetainer has work queued or under way.</summary>
    public bool? IsBusy() => Call(() => isBusy.InvokeFunc());

    /// <summary>Stops whatever AutoRetainer has queued (a Grand Company delivery, say).</summary>
    public void AbortAllTasks()
    {
        try
        {
            abortAllTasks.InvokeAction();
        }
        catch (Exception ex)
        {
            log.Verbose("AutoRetainer AbortAllTasks failed: {Message}", ex.Message);
            DebugLog.Throttled("AutoRetainer AbortAllTasks failed: {Message}", "AutoRetainer AbortAllTasks failed: {Message}", ex.Message);
        }
    }

    /// <summary>The Multi Mode box in AutoRetainer.</summary>
    public bool? MultiModeEnabled() => Call(() => multiModeEnabled.InvokeFunc());

    /// <summary>
    /// Multi mode for this character only (no relogging to other characters). AutoRetainer handles its
    /// retainers and deployables, turns multi mode off again and raises <see cref="SubscribeFinished"/>.
    /// </summary>
    public bool EnableSingleMultiMode()
    {
        try
        {
            enableSingleMultiMode.InvokeAction(null);
            return true;
        }
        catch (Exception ex)
        {
            log.Warning(ex, "AutoRetainer EnableSingleMultiMode failed");
            return false;
        }
    }

    /// <summary>Calls <paramref name="handler"/> when AutoRetainer finishes single-character multi mode.</summary>
    public void SubscribeFinished(Action handler)
    {
        UnsubscribeFinished();
        finishedHandler = handler;
        singleMultiModeFinished.Subscribe(handler);
    }

    public void UnsubscribeFinished()
    {
        if (finishedHandler == null) return;
        try
        {
            singleMultiModeFinished.Unsubscribe(finishedHandler);
        }
        catch (Exception ex)
        {
            log.Debug(ex, "Unsubscribing from AutoRetainer failed");
            DebugLog.Throttled(ex, "Unsubscribing from AutoRetainer failed", "Unsubscribing from AutoRetainer failed");
        }
        finishedHandler = null;
    }

    private T? Call<T>(Func<T> f) where T : struct
    {
        try
        {
            return f();
        }
        catch (Exception ex)
        {
            // IpcNotReadyError when AutoRetainer isn't loaded; anything else is worth a debug line.
            log.Verbose("AutoRetainer IPC call failed: {Message}", ex.Message);
            DebugLog.Throttled("AutoRetainer IPC call failed: {Message}", "AutoRetainer IPC call failed: {Message}", ex.Message);
            return null;
        }
    }

    public void Dispose() => UnsubscribeFinished();
}

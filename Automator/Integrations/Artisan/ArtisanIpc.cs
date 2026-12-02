using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Automator.Core.Dependencies;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Services;

namespace Automator.Integrations.Artisan;

public sealed record CraftList(int Id, string Name);

/// <summary>Artisan's IPC: its crafting lists, and starting, pausing and watching one.</summary>
public sealed class ArtisanIpc
{
    public const string InternalName = "Artisan";

    private readonly ICallGateSubscriber<Dictionary<int, string>> getLists;
    private readonly ICallGateSubscriber<int, object> startListById;
    private readonly ICallGateSubscriber<bool> isListRunning;
    private readonly ICallGateSubscriber<bool> isListPaused;
    private readonly ICallGateSubscriber<bool> isBusy;
    private readonly ICallGateSubscriber<bool> getEndurance;
    private readonly ICallGateSubscriber<bool, object> setStopRequest;
    private readonly IPluginLog log;
    private DateTime fetchedAt = DateTime.MinValue;
    private IReadOnlyList<CraftList> lists = [];

    public ArtisanIpc(IDalamudPluginInterface pi, IPluginLog log)
    {
        this.log = log;
        getLists = pi.GetIpcSubscriber<Dictionary<int, string>>("Artisan.GetLists");
        startListById = pi.GetIpcSubscriber<int, object>("Artisan.StartListById");
        isListRunning = pi.GetIpcSubscriber<bool>("Artisan.IsListRunning");
        isListPaused = pi.GetIpcSubscriber<bool>("Artisan.IsListPaused");
        isBusy = pi.GetIpcSubscriber<bool>("Artisan.IsBusy");
        getEndurance = pi.GetIpcSubscriber<bool>("Artisan.GetEnduranceStatus");
        setStopRequest = pi.GetIpcSubscriber<bool, object>("Artisan.SetStopRequest");
    }

    public bool? ListRunning => Try<bool?>(() => isListRunning.InvokeFunc(), null);

    public bool? ListPaused => Try<bool?>(() => isListPaused.InvokeFunc(), null);

    /// <summary>Crafting, running a list or Endurance, or with tasks queued.</summary>
    public bool? Busy => Try<bool?>(() => isBusy.InvokeFunc(), null);

    public bool? Endurance => Try<bool?>(() => getEndurance.InvokeFunc(), null);

    /// <summary>Starts a crafting list. Returns null, or why Artisan wouldn't start it.</summary>
    public string? StartList(int id)
    {
        try
        {
            startListById.InvokeAction(id);
            return null;
        }
        catch (Exception ex)
        {
            // Artisan throws with a readable message: already running, unknown list, Endurance on.
            return (ex.InnerException ?? ex).Message;
        }
    }

    /// <summary>
    /// Artisan's "stop request": true leaves the current craft and pauses the list, false carries on.
    /// </summary>
    public void RequestStop(bool stop)
    {
        try
        {
            setStopRequest.InvokeAction(stop);
        }
        catch (Exception ex)
        {
            log.Warning("Artisan.SetStopRequest failed: {Message}", ex.Message);
        }
    }

    /// <summary>
    /// Cancels the running list, as Artisan's own Cancel button does. There is no IPC for it, so this sets
    /// Artisan's list state by reflection; returns false when that isn't possible (the list is then left
    /// paused, for the user to cancel in Artisan).
    /// </summary>
    public bool CancelList()
    {
        RequestStop(true);
        try
        {
            var asm = PluginInstances.Find(InternalName)?.GetType().Assembly;
            var ui = asm?.GetType("Artisan.CraftingLists.CraftingListUI");
            var functions = asm?.GetType("Artisan.CraftingLists.CraftingListFunctions");
            var processing = ui?.GetField("Processing", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
            var paused = functions?.GetProperty("Paused", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
            if (processing == null || paused == null) return false;
            processing.SetValue(null, false);
            paused.SetValue(null, false);
            return true;
        }
        catch (Exception ex)
        {
            log.Warning(ex, "Cancelling the Artisan list failed");
            return false;
        }
        finally
        {
            // Clear the request so Artisan will take the next list.
            RequestStop(false);
        }
    }

    private T Try<T>(Func<T> call, T fallback)
    {
        try
        {
            return call();
        }
        catch (Exception ex)
        {
            log.Verbose("Artisan IPC failed: {Message}", ex.Message);
            return fallback;
        }
    }

    /// <summary>Why the lists couldn't be fetched, or null.</summary>
    public string? Problem { get; private set; }

    /// <summary>Artisan's crafting lists by name. Asks Artisan at most every 5 seconds.</summary>
    public IReadOnlyList<CraftList> Lists
    {
        get
        {
            var now = DateTime.UtcNow;
            if (now - fetchedAt < TimeSpan.FromSeconds(5)) return lists;
            fetchedAt = now;
            try
            {
                lists = getLists.InvokeFunc()
                    .Select(kv => new CraftList(kv.Key, kv.Value))
                    .OrderBy(l => l.Name, StringComparer.CurrentCultureIgnoreCase)
                    .ToList();
                Problem = lists.Count == 0 ? "Artisan has no crafting lists." : null;
            }
            catch (Exception ex)
            {
                log.Verbose("Artisan.GetLists failed: {Message}", ex.Message);
                lists = [];
                Problem = "Artisan isn't installed or enabled.";
            }
            return lists;
        }
    }
}

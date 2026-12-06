using Automator.Core;
using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;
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
    private IReadOnlyList<CraftList> ownLists = [];

    // Artisan's saved config holds only the user's own lists; its premade lists are made in memory each load.
    private readonly FileInfo? artisanConfig;
    private DateTime configWritten = DateTime.MinValue;
    private Task<HashSet<int>?>? readingOwnIds;
    private HashSet<int>? ownIds;
    private volatile bool ownIdsReadFailed;

    public ArtisanIpc(IDalamudPluginInterface pi, IPluginLog log)
    {
        this.log = log;
        var dir = pi.ConfigFile.Directory;
        artisanConfig = dir == null ? null : new FileInfo(Path.Combine(dir.FullName, "Artisan.json"));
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
        var cancelled = false;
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
            cancelled = true;
            return true;
        }
        catch (Exception ex)
        {
            log.Warning(ex, "Cancelling the Artisan list failed");
            return false;
        }
        finally
        {
            // Cancelled: clear the request so Artisan will take the next list. Not cancelled: leave it, so the list
            // stays paused in Artisan instead of carrying on crafting.
            if (cancelled) RequestStop(false);
        }
    }

    /// <summary>
    /// Cancels the list (<see cref="CancelList"/>) and also empties Artisan's queue of pre-craft tasks (switching
    /// class, using food, opening the recipe...), which starting a list doesn't: a task there that keeps retrying
    /// holds the next list up without a word. For getting a stalled list going again. Returns false when the list
    /// couldn't be cancelled.
    /// </summary>
    public bool ResetList()
    {
        var cancelled = CancelList();
        try
        {
            var asm = PluginInstances.Find(InternalName)?.GetType().Assembly;
            var tasks = asm?.GetType("Artisan.GameInterop.PreCrafting")
                ?.GetField("Tasks", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)?.GetValue(null);
            if (tasks is System.Collections.IList list && list.Count > 0)
            {
                log.Information("Clearing {Count} queued Artisan pre-craft task(s)", list.Count);
                list.Clear();
            }
        }
        catch (Exception ex)
        {
            log.Warning(ex, "Clearing Artisan's pre-craft tasks failed");
        }
        return cancelled;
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
            DebugLog.Throttled("Artisan IPC failed: {Message}", "Artisan IPC failed: {Message}", ex.Message);
            return fallback;
        }
    }

    /// <summary>Why the lists couldn't be fetched, or null.</summary>
    public string? Problem { get; private set; }

    /// <summary>
    /// The user's own crafting lists by name, without Artisan's premade lists (its "Premade Lists" tab). Asks Artisan
    /// at most every 5 seconds. Should Artisan's config not be readable, it's every list.
    /// </summary>
    public IReadOnlyList<CraftList> Lists
    {
        get
        {
            Refresh();
            return ownLists;
        }
    }

    /// <summary>Every list Artisan knows, premade ones included: for finding the list a step already names.</summary>
    public IReadOnlyList<CraftList> AllLists
    {
        get
        {
            Refresh();
            return lists;
        }
    }

    private void Refresh()
    {
        CheckOwnIds();
        var now = DateTime.UtcNow;
        if (now - fetchedAt < TimeSpan.FromSeconds(5)) return;
        fetchedAt = now;
        try
        {
            lists = getLists.InvokeFunc()
                .Select(kv => new CraftList(kv.Key, kv.Value))
                .OrderBy(l => l.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
        }
        catch (Exception ex)
        {
            log.Verbose("Artisan.GetLists failed: {Message}", ex.Message);
            DebugLog.Throttled("Artisan.GetLists failed: {Message}", "Artisan.GetLists failed: {Message}", ex.Message);
            lists = [];
            ownLists = [];
            Problem = "Artisan isn't installed or enabled.";
            return;
        }
        ownLists = ownIds == null ? lists : lists.Where(l => ownIds.Contains(l.Id)).ToList();
        Problem = ownLists.Count == 0 ? "Artisan has no crafting lists of yours." : null;
    }

    /// <summary>Re-reads the ids of the user's lists from Artisan's config when it was saved again (in the background: it's large).</summary>
    private void CheckOwnIds()
    {
        if (readingOwnIds is { IsCompleted: true } done)
        {
            readingOwnIds = null;
            if (done.IsCompletedSuccessfully && done.Result != null)
            {
                ownIds = done.Result;
                fetchedAt = DateTime.MinValue; // filter again now
            }
            else if (ownIdsReadFailed)
            {
                // Read while Artisan was writing it: read it again next time rather than keep the old lists.
                ownIdsReadFailed = false;
                configWritten = DateTime.MinValue;
            }
        }
        if (readingOwnIds != null || artisanConfig == null) return;
        artisanConfig.Refresh();
        if (!artisanConfig.Exists || artisanConfig.LastWriteTimeUtc == configWritten) return;
        configWritten = artisanConfig.LastWriteTimeUtc;
        var path = artisanConfig.FullName;
        readingOwnIds = Task.Run(() => ReadOwnIds(path));
    }

    private HashSet<int>? ReadOwnIds(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var doc = JsonDocument.Parse(stream);
            if (!doc.RootElement.TryGetProperty("NewCraftingLists", out var node)) return null;
            if (node.ValueKind == JsonValueKind.Object && node.TryGetProperty("$values", out var values)) node = values;
            if (node.ValueKind != JsonValueKind.Array) return null;
            var ids = new HashSet<int>();
            foreach (var l in node.EnumerateArray())
                if (l.TryGetProperty("ID", out var id) && id.TryGetInt32(out var n)) ids.Add(n);
            return ids;
        }
        catch (Exception ex)
        {
            ownIdsReadFailed = true;
            log.Verbose("Reading Artisan's lists from its config failed: {Message}", ex.Message);
            DebugLog.Throttled("Reading Artisan's lists from its config failed: {Message}", "Reading Artisan's lists from its config failed: {Message}", ex.Message);
            return null;
        }
    }
}

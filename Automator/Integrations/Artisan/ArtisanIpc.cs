using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Services;

namespace Automator.Integrations.Artisan;

public sealed record CraftList(int Id, string Name);

/// <summary>Artisan's IPC. For now only its crafting lists, for the Craft step's dropdown.</summary>
public sealed class ArtisanIpc
{
    private readonly ICallGateSubscriber<Dictionary<int, string>> getLists;
    private readonly IPluginLog log;
    private DateTime fetchedAt = DateTime.MinValue;
    private IReadOnlyList<CraftList> lists = [];

    public ArtisanIpc(IDalamudPluginInterface pi, IPluginLog log)
    {
        this.log = log;
        getLists = pi.GetIpcSubscriber<Dictionary<int, string>>("Artisan.GetLists");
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

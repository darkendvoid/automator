using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Dalamud.Plugin.Services;

namespace Automator.Integrations.GatherBuddy;

public sealed record GatherList(string Name, string Description, string Folder, int Order);

/// <summary>
/// GatherBuddy Reborn's auto-gather lists. It has no IPC for them, so they are read (never written) from
/// its saved <c>auto_gather_lists.json</c>, and read again when the file changes.
/// </summary>
public sealed class GatherListSource
{
    private readonly FileInfo file;
    private readonly IPluginLog log;
    private DateTime readStamp = DateTime.MinValue;
    private DateTime checkedAt = DateTime.MinValue;
    private IReadOnlyList<GatherList> lists = [];

    /// <param name="pluginConfigs">Dalamud's pluginConfigs folder (the parent of Automator's own config folder).</param>
    public GatherListSource(DirectoryInfo pluginConfigs, IPluginLog log)
    {
        file = new FileInfo(Path.Combine(pluginConfigs.FullName, "GatherBuddyReborn", "auto_gather_lists.json"));
        this.log = log;
    }

    /// <summary>Why the lists couldn't be read, or null.</summary>
    public string? Problem { get; private set; }

    /// <summary>The lists in GatherBuddy Reborn's order. Checks the file at most once a second.</summary>
    public IReadOnlyList<GatherList> Lists
    {
        get
        {
            var now = DateTime.UtcNow;
            if (now - checkedAt < TimeSpan.FromSeconds(1)) return lists;
            checkedAt = now;

            file.Refresh();
            if (!file.Exists)
            {
                Problem = "No GatherBuddy Reborn gather lists found.";
                lists = [];
                return lists;
            }
            if (file.LastWriteTimeUtc == readStamp) return lists;

            try
            {
                using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var doc = JsonDocument.Parse(stream);
                lists = doc.RootElement.EnumerateArray()
                    .Select(e => new GatherList(
                        Str(e, "Name"),
                        Str(e, "Description"),
                        Str(e, "FolderPath"),
                        e.TryGetProperty("Order", out var o) && o.TryGetInt32(out var order) ? order : int.MaxValue))
                    .Where(l => l.Name.Length > 0)
                    .OrderBy(l => l.Order)
                    .ToList();
                readStamp = file.LastWriteTimeUtc;
                Problem = null;
            }
            catch (Exception ex)
            {
                // Mid-write by GatherBuddy, or a format change: keep what we had and try again next time.
                log.Debug(ex, "Reading GatherBuddy Reborn lists failed");
                Problem = "Couldn't read GatherBuddy Reborn's gather lists.";
            }
            return lists;
        }
    }

    private static string Str(JsonElement e, string name)
        => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
}

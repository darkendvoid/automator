using Automator.Core;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Dalamud.Plugin.Services;

namespace Automator.Integrations.GatherBuddy;

/// <summary>
/// GatherBuddy Reborn's auto-gather lists. It has no IPC for them, so they are read (never written) from
/// its saved <c>auto_gather_lists.json</c> (a bare array, or since 7.5.8.27 an object with the array in
/// <c>Data</c>; see <see cref="GatherBuddyFiles.ParseLists"/>), and read again when the file changes.
/// </summary>
public sealed class GatherListSource
{
    /// <summary>This many failed reads in a row is no mid-write by GatherBuddy Reborn: warned about in the log.</summary>
    private const int FailuresBeforeWarning = 3;

    private readonly FileInfo file;
    private readonly IPluginLog log;
    private DateTime readStamp = DateTime.MinValue;
    private DateTime checkedAt = DateTime.MinValue;
    private IReadOnlyList<GatherList> lists = [];
    private int failures;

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
                readStamp = DateTime.MinValue;
                failures = 0;
                return lists;
            }
            if (file.LastWriteTimeUtc == readStamp) return lists;

            try
            {
                // Taken before reading, so a save that lands during the read is picked up next time.
                var stamp = file.LastWriteTimeUtc;
                // GatherBuddy Reborn saves by moving a new file over this one: sharing Delete lets it.
                using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var doc = JsonDocument.Parse(stream);
                lists = GatherBuddyFiles.ParseLists(doc.RootElement);
                readStamp = stamp;
                failures = 0;
                Problem = null;
            }
            catch (Exception ex)
            {
                // Mid-write by GatherBuddy, or a format change: keep what we had and try again next time.
                if (++failures == FailuresBeforeWarning)
                    log.Warning(ex, "Reading GatherBuddy Reborn's gather lists keeps failing");
                DebugLog.Throttled(ex, "Reading GatherBuddy Reborn lists failed", "Reading GatherBuddy Reborn lists failed");
                Problem = "Couldn't read GatherBuddy Reborn's gather lists (an update may have changed their format; see /xllog).";
            }
            return lists;
        }
    }

    public GatherList? Find(string name) => Lists.FirstOrDefault(l => l.Name == name);
}

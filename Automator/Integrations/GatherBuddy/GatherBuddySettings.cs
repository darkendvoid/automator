using Automator.Core;
using System;
using System.IO;
using System.Text.Json;
using Dalamud.Plugin.Services;

namespace Automator.Integrations.GatherBuddy;

/// <summary>
/// The GatherBuddy Reborn settings Automator needs to know about, read from its saved configuration
/// (<c>GatherBuddyReborn.json</c>) and read again when that changes.
/// </summary>
public sealed class GatherBuddySettings
{
    private readonly FileInfo file;
    private readonly IPluginLog log;
    private DateTime readStamp = DateTime.MinValue;
    private bool extractsMateria;

    /// <param name="pluginConfigs">Dalamud's pluginConfigs folder.</param>
    public GatherBuddySettings(DirectoryInfo pluginConfigs, IPluginLog log)
    {
        file = new FileInfo(Path.Combine(pluginConfigs.FullName, "GatherBuddyReborn.json"));
        this.log = log;
    }

    /// <summary>Auto-gather's "Enable materia extraction": it extracts materia from gear at 100% spiritbond.</summary>
    public bool ExtractsMateria
    {
        get
        {
            Refresh();
            return extractsMateria;
        }
    }

    private void Refresh()
    {
        try
        {
            file.Refresh();
            if (!file.Exists || file.LastWriteTimeUtc == readStamp) return;
            var stamp = file.LastWriteTimeUtc;
            using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var doc = JsonDocument.Parse(stream);
            extractsMateria = doc.RootElement.TryGetProperty("AutoGatherConfig", out var auto)
                              && auto.TryGetProperty("DoMaterialize", out var on) && on.ValueKind == JsonValueKind.True;
            // Only once it's read: a read that failed (the file mid-write) is tried again.
            readStamp = stamp;
        }
        catch (Exception ex)
        {
            log.Debug(ex, "Reading GatherBuddy Reborn's settings failed");
            DebugLog.Throttled(ex, "Reading GatherBuddy Reborn's settings failed", "Reading GatherBuddy Reborn's settings failed");
        }
    }
}

using Automator.Core;
using System;
using System.IO;
using System.Text.Json;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Services;

namespace Automator.Integrations.GatherBuddy;

/// <summary>
/// The GatherBuddy Reborn settings Automator needs to know about, asked over its <c>Config.Get</c> IPC (7.5.8.27 on).
/// Without an answer they're read from its saved configuration (<c>GatherBuddyReborn.json</c>), read again when that
/// changes.
/// </summary>
public sealed class GatherBuddySettings
{
    private readonly ICallGateSubscriber<string, string?> getConfig;
    private readonly FileInfo file;
    private readonly IPluginLog log;
    private DateTime readStamp = DateTime.MinValue;
    private bool extractsMateria;
    private DateTime askedAt = DateTime.MinValue;
    private bool? answer;
    private bool warned;

    /// <param name="pluginConfigs">Dalamud's pluginConfigs folder.</param>
    public GatherBuddySettings(IDalamudPluginInterface pi, DirectoryInfo pluginConfigs, IPluginLog log)
    {
        getConfig = pi.GetIpcSubscriber<string, string?>("GatherBuddyReborn.Config.Get");
        file = new FileInfo(Path.Combine(pluginConfigs.FullName, "GatherBuddyReborn.json"));
        this.log = log;
    }

    /// <summary>Auto-gather's "Enable materia extraction": it extracts materia from gear at 100% spiritbond.</summary>
    public bool ExtractsMateria
    {
        get
        {
            if (Ask() is { } asked) return asked;
            Refresh();
            return extractsMateria;
        }
    }

    /// <summary>GatherBuddy Reborn's own answer, asked at most once a second; null when it gives none.</summary>
    private bool? Ask()
    {
        var now = DateTime.UtcNow;
        if (now - askedAt < TimeSpan.FromSeconds(1)) return answer;
        askedAt = now;
        try
        {
            answer = bool.TryParse(getConfig.InvokeFunc("autogather.DoMaterialize"), out var on) ? on : null;
        }
        catch (Exception ex)
        {
            // Not loaded, or a version from before the IPC: the file says.
            answer = null;
            DebugLog.Throttled(ex, "Asking GatherBuddy Reborn for a setting failed", "Asking GatherBuddy Reborn for a setting failed");
        }
        return answer;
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
            var parsed = GatherBuddyFiles.ParseExtractsMateria(doc.RootElement);
            if (parsed == null && !warned)
            {
                warned = true;
                log.Warning("GatherBuddy Reborn's saved settings have a layout Automator doesn't know; taking materia extraction as off");
            }
            extractsMateria = parsed ?? false;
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

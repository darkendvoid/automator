using Automator.Core;
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using Automator.Core.Dependencies;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Services;

namespace Automator.Integrations.SomethingNeedDoing;

/// <summary>One SomethingNeedDoing macro: its id (kept across renames), name, folder and description.</summary>
public sealed record SndMacro(string Id, string Name, string Folder, string Description)
{
    public string Label => Folder.Length > 0 ? $"{Folder}/{Name}" : Name;
}

/// <summary>Where a macro is, as SomethingNeedDoing tracks it.</summary>
public enum SndState
{
    /// <summary>Can't tell: SND isn't loaded, or it changed shape.</summary>
    Unknown,

    /// <summary>Not running: never started, finished, stopped or failed.</summary>
    Idle,
    Running,
    Paused,
}

/// <summary>
/// SomethingNeedDoing: its macros, and running, pausing, stopping and watching one. SND's IPC offers only "is any
/// macro running", so macros are started and stopped with its own chat commands (<c>/snd run "name"</c>), and one
/// macro's state is read from SND's loaded configuration by reflection, falling back to that IPC when it can't be.
/// The macro list comes from the same place, or from SND's saved configuration when SND isn't loaded.
/// </summary>
public sealed class SndIpc
{
    public const string InternalName = "SomethingNeedDoing";

    private static readonly TimeSpan LiveCacheFor = TimeSpan.FromSeconds(1);

    private readonly ICallGateSubscriber<bool> isAnyMacroRunning;
    private readonly ICommandManager commands;
    private readonly IPluginLog log;
    private readonly FileInfo savedConfig;

    private IReadOnlyList<SndMacro> fileMacros = [];
    private DateTime fileStamp = DateTime.MinValue;
    private IReadOnlyList<SndMacro>? liveMacros;
    private DateTime liveReadAt = DateTime.MinValue;
    private bool reflectionWarned;
    private IList? macroObjects;
    private DateTime macroObjectsAt = DateTime.MinValue;

    /// <param name="pluginConfigs">Dalamud's pluginConfigs folder.</param>
    public SndIpc(IDalamudPluginInterface pi, ICommandManager commands, DirectoryInfo pluginConfigs, IPluginLog log)
    {
        this.commands = commands;
        this.log = log;
        savedConfig = new FileInfo(Path.Combine(pluginConfigs.FullName, InternalName, "ezSomethingNeedDoing.json"));
        isAnyMacroRunning = pi.GetIpcSubscriber<bool>("SomethingNeedDoing.IsAnyMacroRunning");
    }

    /// <summary>Every macro, in SND's order: live from SND when it's loaded, otherwise from its saved settings.</summary>
    public IReadOnlyList<SndMacro> Macros
    {
        get
        {
            if (DateTime.UtcNow - liveReadAt > LiveCacheFor)
            {
                liveReadAt = DateTime.UtcNow;
                liveMacros = ReadLive();
            }
            if (liveMacros != null) return liveMacros;
            ReadFile();
            return fileMacros;
        }
    }

    /// <summary>
    /// A macro by its id, or failing that by its name. SND gives every macro a new id each time it loads (its saved
    /// id isn't read back), so after a game restart only the name still matches; SND runs macros by name anyway,
    /// ignoring case, as this does. A macro found by name is then followed by its new id until the game closes, so
    /// renaming it in SND afterwards doesn't lose it.
    /// </summary>
    public SndMacro? Find(string id, string? name)
    {
        var macros = Macros;
        var byId = macros.FirstOrDefault(m => m.Id == id);
        if (byId != null) return byId;
        if (newIds.TryGetValue(id, out var newId) && macros.FirstOrDefault(m => m.Id == newId) is { } moved) return moved;
        if (string.IsNullOrWhiteSpace(name)) return null;
        var wanted = name.Trim();
        var byName = macros.FirstOrDefault(m => string.Equals(m.Name.Trim(), wanted, StringComparison.OrdinalIgnoreCase));
        if (byName != null) newIds[id] = byName.Id;
        return byName;
    }

    /// <summary>A saved macro id (from before SND last loaded) and the id the same macro has now, found by its name.</summary>
    private readonly Dictionary<string, string> newIds = new();

    /// <summary>Whether SND has any macro running (its IPC), or null when that can't be asked.</summary>
    public bool? AnyRunning
    {
        get
        {
            try
            {
                return isAnyMacroRunning.InvokeFunc();
            }
            catch
            {
                return null;
            }
        }
    }

    /// <summary>One macro's state, from SND itself; <see cref="SndState.Unknown"/> when that can't be read.</summary>
    public SndState StateOf(string id)
    {
        if (LiveMacroObjects() is not { } objects) return SndState.Unknown;
        List<object> macros;
        try
        {
            // A copy: SND can change the list on its own thread.
            macros = objects.Cast<object>().ToList();
        }
        catch
        {
            return SndState.Unknown;
        }
        foreach (var m in macros)
        {
            var type = m.GetType();
            if (type.GetProperty("Id")?.GetValue(m) as string != id) continue;
            return type.GetProperty("State")?.GetValue(m)?.ToString() switch
            {
                "Running" => SndState.Running,
                "Paused" => SndState.Paused,
                null => SndState.Unknown,
                _ => SndState.Idle,
            };
        }
        return SndState.Unknown;
    }

    // SND matches the name case-insensitively and trims quotes; quoting keeps a name like "loop x" from reading as
    // the "run loop" command.
    public void Run(string name) => Send($"/snd run \"{name}\"");

    public void Stop(string name) => Send($"/snd stop \"{name}\"");

    public void Pause(string name) => Send($"/snd pause \"{name}\"");

    public void Resume(string name) => Send($"/snd resume \"{name}\"");

    private void Send(string command)
    {
        try
        {
            if (!commands.ProcessCommand(command))
                log.Warning("SomethingNeedDoing didn't take the command {Command}", command);
        }
        catch (Exception ex)
        {
            log.Warning(ex, "Sending {Command} failed", command);
        }
    }

    /// <summary>SND's loaded macros (its static configuration's <c>Macros</c>), or null when they can't be reached.</summary>
    private IList? LiveMacroObjects()
    {
        // Found again every second at most: finding SND's plugin object walks Dalamud's plugin list.
        if (DateTime.UtcNow - macroObjectsAt < LiveCacheFor) return macroObjects;
        macroObjectsAt = DateTime.UtcNow;
        return macroObjects = FindMacroObjects();
    }

    private IList? FindMacroObjects()
    {
        try
        {
            var asm = PluginInstances.Find(InternalName)?.GetType().Assembly;
            if (asm == null) return null;
            var config = asm.GetType("SomethingNeedDoing.Plugin")
                ?.GetProperty("C", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(null);
            var macros = config?.GetType().GetProperty("Macros")?.GetValue(config) as IList;
            if (macros == null && !reflectionWarned)
            {
                reflectionWarned = true;
                log.Warning("Couldn't read SomethingNeedDoing's macros; watching with its IPC instead");
            }
            return macros;
        }
        catch (Exception ex)
        {
            if (!reflectionWarned)
            {
                reflectionWarned = true;
                log.Warning(ex, "Couldn't read SomethingNeedDoing's macros; watching with its IPC instead");
            }
            return null;
        }
    }

    private IReadOnlyList<SndMacro>? ReadLive()
    {
        if (LiveMacroObjects() is not { } objects) return null;
        var result = new List<SndMacro>();
        try
        {
            // A copy: SND can change the list on its own thread.
            foreach (var m in objects.Cast<object>().ToList())
            {
                var t = m.GetType();
                var id = t.GetProperty("Id")?.GetValue(m) as string;
                var name = t.GetProperty("Name")?.GetValue(m) as string;
                if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(name)) continue;
                var folder = t.GetProperty("FolderPath")?.GetValue(m) as string ?? "";
                var meta = t.GetProperty("Metadata")?.GetValue(m);
                var description = meta?.GetType().GetProperty("Description")?.GetValue(meta) as string ?? "";
                result.Add(new SndMacro(id, name, folder, description));
            }
        }
        catch (Exception ex)
        {
            log.Debug(ex, "Reading SomethingNeedDoing's macros failed");
            DebugLog.Throttled(ex, "Reading SomethingNeedDoing's macros failed", "Reading SomethingNeedDoing's macros failed");
            return null;
        }
        return result;
    }

    private DateTime fileCheckedAt = DateTime.MinValue;

    private void ReadFile()
    {
        // At most once a second: the editor asks every frame.
        if (DateTime.UtcNow - fileCheckedAt < LiveCacheFor) return;
        fileCheckedAt = DateTime.UtcNow;
        try
        {
            savedConfig.Refresh();
            if (!savedConfig.Exists || savedConfig.LastWriteTimeUtc == fileStamp) return;
            using var doc = JsonDocument.Parse(File.ReadAllText(savedConfig.FullName));
            var result = new List<SndMacro>();
            if (doc.RootElement.TryGetProperty("Macros", out var macros) && macros.ValueKind == JsonValueKind.Array)
            {
                foreach (var m in macros.EnumerateArray())
                {
                    var id = Str(m, "Id");
                    var name = Str(m, "Name");
                    if (id.Length == 0 || name.Length == 0) continue;
                    var description = m.TryGetProperty("Metadata", out var meta) ? Str(meta, "Description") : "";
                    result.Add(new SndMacro(id, name, Str(m, "FolderPath"), description));
                }
            }
            fileMacros = result;
            fileStamp = savedConfig.LastWriteTimeUtc;
        }
        catch (Exception ex)
        {
            log.Debug(ex, "Reading SomethingNeedDoing's settings failed");
            DebugLog.Throttled(ex, "Reading SomethingNeedDoing's settings failed", "Reading SomethingNeedDoing's settings failed");
        }
    }

    private static string Str(JsonElement e, string name)
        => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString() ?? "" : "";
}

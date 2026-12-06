using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI;

namespace Automator.Core;

/// <summary>
/// Extra detail for bug reports: written to the Dalamud log (/xllog, dalamud.log) only while Settings → Debug Logging
/// is on, marked [Debug]. Safe from any thread.
/// </summary>
public static class DebugLog
{
    /// <summary>A problem that repeats (a check made every frame) is written at most this often, with a count of repeats.</summary>
    private static readonly TimeSpan RepeatGap = TimeSpan.FromMinutes(5);

    private static readonly object Gate = new();
    private static readonly Dictionary<string, (DateTime At, int Repeats)> Seen = new();
    private static IPluginLog? log;
    private static Func<bool> enabled = () => false;

    public static void Init(IPluginLog pluginLog, Func<bool> isOn)
    {
        log = pluginLog;
        enabled = isOn;
    }

    public static bool On
    {
        get
        {
            try
            {
                return log != null && enabled();
            }
            catch
            {
                return false;
            }
        }
    }

    public static void Write(string template, params object[] args)
    {
        if (On) log!.Information("[Debug] " + template, args);
    }

    public static void Write(Exception ex, string template, params object[] args)
    {
        if (On) log!.Information(ex, "[Debug] " + template, args);
    }

    /// <summary>
    /// For something that can go wrong every frame (an IPC call that throws): written once per <paramref name="key"/>
    /// every few minutes, saying how many times it happened in between.
    /// </summary>
    public static void Throttled(string key, string template, params object[] args) => Throttled(null, key, template, args);

    /// <inheritdoc cref="Throttled(string, string, object[])"/>
    public static void Throttled(Exception? ex, string key, string template, params object[] args)
    {
        if (!On) return;
        int repeats;
        lock (Gate)
        {
            var now = DateTime.UtcNow;
            if (Seen.TryGetValue(key, out var last) && now - last.At < RepeatGap)
            {
                Seen[key] = (last.At, last.Repeats + 1);
                return;
            }
            repeats = last.Repeats;
            Seen[key] = (now, 0);
        }
        var suffix = repeats > 0 ? $" (and {repeats} more time{(repeats == 1 ? "" : "s")} since it was last logged)" : "";
        if (ex == null) log!.Information("[Debug] " + template + suffix, args);
        else log!.Information(ex, "[Debug] " + template + suffix, args);
    }

    public static void Reset()
    {
        lock (Gate) Seen.Clear();
    }
}

/// <summary>What the game is doing right now, in one line, for the log when something goes wrong. Game thread only.</summary>
public static unsafe class GameSnapshot
{
    public static string Describe(ICondition condition, IClientState clientState, IObjectTable objects, IDataManager data)
    {
        var parts = new List<string>();
        try
        {
            var territory = clientState.TerritoryType;
            var zone = data.GetExcelSheet<Lumina.Excel.Sheets.TerritoryType>().GetRowOrDefault(territory) is { } tt
                ? tt.PlaceName.ValueNullable?.Name.ExtractText()
                : null;
            parts.Add($"zone {territory} ({zone ?? "?"})");
            var me = objects.LocalPlayer;
            parts.Add(me == null ? "no character" : $"at ({me.Position.X:0.0}, {me.Position.Y:0.0}, {me.Position.Z:0.0})");
            parts.Add($"conditions: {Conditions(condition)}");
            parts.Add($"windows: {VisibleWindows()}");
        }
        catch (Exception ex)
        {
            parts.Add($"(reading the game state failed: {ex.Message})");
        }
        return string.Join("; ", parts);
    }

    public static string Conditions(ICondition condition)
    {
        var set = Enum.GetValues<ConditionFlag>().Where(f => f != ConditionFlag.None && condition[f]).Distinct().ToList();
        return set.Count == 0 ? "none" : string.Join(", ", set);
    }

    /// <summary>Every game window shown right now, by name.</summary>
    public static string VisibleWindows()
    {
        var manager = RaptureAtkUnitManager.Instance();
        if (manager == null) return "?";
        var list = &manager->AtkUnitManager.AllLoadedUnitsList;
        var names = new List<string>();
        for (var i = 0; i < list->Count && i < list->Entries.Length; i++)
        {
            var unit = list->Entries[i].Value;
            if (unit != null && unit->IsVisible) names.Add(unit->NameString);
        }
        return names.Count == 0 ? "none" : string.Join(", ", names);
    }
}

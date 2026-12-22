using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace Automator.Integrations.GatherBuddy;

/// <summary>An item on a gather list and how many of it the list wants in the inventory.</summary>
public readonly record struct GatherTarget(uint ItemId, uint Quantity);

/// <param name="Targets">The list's switched-on items.</param>
public sealed record GatherList(string Name, string Description, string Folder, int Order, IReadOnlyList<GatherTarget> Targets);

/// <summary>
/// Reading what GatherBuddy Reborn saves: its auto-gather lists and the one setting Automator needs, in both the layout
/// from before 7.5.8.27 and the one since. BCL only, so the tests can run it.
/// </summary>
public static class GatherBuddyFiles
{
    /// <summary>
    /// The lists in <c>auto_gather_lists.json</c>, in GatherBuddy Reborn's order: a bare array (before 7.5.8.27) or an
    /// object holding the array in <c>Data</c> (whatever its <c>Version</c>).
    /// </summary>
    /// <exception cref="FormatException">Neither shape, or an array with entries none of which is a named list.</exception>
    public static IReadOnlyList<GatherList> ParseLists(JsonElement root)
    {
        var array = root;
        if (root.ValueKind == JsonValueKind.Object)
        {
            if (!root.TryGetProperty("Data", out array) || array.ValueKind != JsonValueKind.Array)
            {
                var version = root.TryGetProperty("Version", out var v) ? $" (Version {v.GetRawText()})" : "";
                throw new FormatException($"Expected the gather lists as an array or in a Data array, found an object without one{version}.");
            }
        }
        else if (root.ValueKind != JsonValueKind.Array)
            throw new FormatException($"Expected the gather lists as an array or in a Data array, found: {root.ValueKind}.");

        var lists = array.EnumerateArray()
            .Where(e => e.ValueKind == JsonValueKind.Object)
            .Select(e => new GatherList(
                Str(e, "Name"),
                Str(e, "Description"),
                Str(e, "FolderPath"),
                e.TryGetProperty("Order", out var o) && o.ValueKind == JsonValueKind.Number && o.TryGetInt32(out var order) ? order : int.MaxValue,
                Targets(e)))
            .Where(l => l.Name.Length > 0)
            .OrderBy(l => l.Order)
            .ToList();
        if (lists.Count == 0 && array.GetArrayLength() > 0)
            throw new FormatException($"Found {array.GetArrayLength()} entries in the gather lists, none of them a named list.");
        return lists;
    }

    /// <summary>
    /// Auto-gather's materia extraction switch in <c>GatherBuddyReborn.json</c>. Since 7.5.8.27 it's under
    /// <c>Nodes.autogather.Values</c>, where a value left at its default (off) isn't written; before, under
    /// <c>AutoGatherConfig</c>. Null when the file has neither layout.
    /// </summary>
    public static bool? ParseExtractsMateria(JsonElement root)
    {
        if (Object(root, "Nodes") is { } nodes)
            return Object(nodes, "autogather") is { } node && Object(node, "Values") is { } values && IsOn(values);
        if (Object(root, "AutoGatherConfig") is { } auto) return IsOn(auto);
        return null;

        static bool IsOn(JsonElement e) => e.TryGetProperty("DoMaterialize", out var on) && on.ValueKind == JsonValueKind.True;
    }

    /// <summary>ItemIds with their Quantities, leaving out items switched off in EnabledItems.</summary>
    private static IReadOnlyList<GatherTarget> Targets(JsonElement e)
    {
        if (!e.TryGetProperty("ItemIds", out var ids) || ids.ValueKind != JsonValueKind.Array) return [];
        e.TryGetProperty("Quantities", out var quantities);
        e.TryGetProperty("EnabledItems", out var enabled);
        var result = new List<GatherTarget>();
        foreach (var idElement in ids.EnumerateArray())
        {
            if (idElement.ValueKind != JsonValueKind.Number || !idElement.TryGetUInt32(out var id)) continue;
            var key = id.ToString();
            if (enabled.ValueKind == JsonValueKind.Object && enabled.TryGetProperty(key, out var on) && on.ValueKind == JsonValueKind.False)
                continue;
            var quantity = quantities.ValueKind == JsonValueKind.Object && quantities.TryGetProperty(key, out var q)
                           && q.ValueKind == JsonValueKind.Number && q.TryGetUInt32(out var n) ? n : 1u;
            result.Add(new GatherTarget(id, quantity));
        }
        return result;
    }

    /// <summary>The object's property of that name when it's an object too, else null.</summary>
    private static JsonElement? Object(JsonElement e, string name)
        => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Object ? v : null;

    private static string Str(JsonElement e, string name)
        => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
}

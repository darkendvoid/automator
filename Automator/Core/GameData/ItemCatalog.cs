using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Dalamud.Plugin.Services;
using Lumina.Excel.Sheets;

namespace Automator.Core.GameData;

public readonly record struct ItemEntry(uint Id, string Name);

/// <summary>
/// Every named item in the game, for item pickers. Built once from the Item sheet on a background thread
/// the first time it is needed.
/// </summary>
public sealed class ItemCatalog
{
    private readonly IDataManager data;
    private readonly IPluginLog log;
    private Task<IReadOnlyList<ItemEntry>>? loading;
    private string? lastFilter;
    private int lastMax;
    private Func<uint, bool>? lastOnly;
    private IReadOnlyList<ItemEntry> lastResult = [];

    public ItemCatalog(IDataManager data, IPluginLog log)
    {
        this.data = data;
        this.log = log;
    }

    /// <summary>False until the list has been built; the first call starts building it.</summary>
    public bool IsReady
    {
        get
        {
            if (loading is { IsFaulted: true }) loading = null;
            loading ??= Task.Run(Build);
            return loading.IsCompletedSuccessfully;
        }
    }

    /// <summary>
    /// Items whose name contains every word of <paramref name="filter"/>, shortest names first; only those
    /// <paramref name="only"/> accepts, when given (pass the same delegate each frame).
    /// </summary>
    public IReadOnlyList<ItemEntry> Search(string filter, int max = 100, Func<uint, bool>? only = null)
    {
        if (!IsReady) return [];
        // A picker asks every frame while open; only search again when the text changes.
        if (filter == lastFilter && max == lastMax && only == lastOnly) return lastResult;
        lastFilter = filter;
        lastMax = max;
        lastOnly = only;
        var words = filter.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return lastResult = loading!.Result
            .Where(i => (only == null || only(i.Id)) && words.All(w => i.Name.Contains(w, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(i => i.Name.Length)
            .ThenBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase)
            .Take(max)
            .ToList();
    }

    /// <summary>An item's name, read straight from the sheet (no need to wait for the list).</summary>
    public string NameOf(uint itemId)
    {
        try
        {
            return data.GetExcelSheet<Item>().GetRowOrDefault(itemId) is { } row && row.Name.ExtractText() is { Length: > 0 } name
                ? name
                : $"item {itemId}";
        }
        catch
        {
            return $"item {itemId}";
        }
    }

    private IReadOnlyList<ItemEntry> Build()
    {
        try
        {
            return data.GetExcelSheet<Item>()
                .Select(row => new ItemEntry(row.RowId, row.Name.ExtractText()))
                .Where(i => i.Name.Length > 0)
                .ToList();
        }
        catch (Exception ex)
        {
            // Thrown on, so the task faults: IsReady stays false and the next ask reads the list again.
            log.Error(ex, "Reading the item list failed");
            throw;
        }
    }
}

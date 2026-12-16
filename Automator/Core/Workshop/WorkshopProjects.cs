using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Plugin.Services;
using Lumina.Excel.Sheets;

namespace Automator.Core.Workshop;

/// <summary>One company crafting project: a row of the CompanyCraftSequence sheet.</summary>
/// <param name="Id">The row id, kept in a step's parameter.</param>
/// <param name="Name">The finished item's name.</param>
/// <param name="TypeId">CompanyCraftType row (what the crafting log files it under).</param>
/// <param name="TypeName">"Airship Hull", "Submersible Bow", "Roof"...</param>
/// <param name="CategoryId">CompanyCraftDraftCategory row (the log's top tabs: wheels, airships and submersibles, housing).</param>
/// <param name="TypeOrder">Where the type sits in its category's type list (the log's order of its sub-tabs).</param>
/// <param name="Order">CompanyCraftSequence.Order: the project's place in the log's list.</param>
public sealed record WorkshopProject(uint Id, string Name, uint ResultItemId, uint TypeId, string TypeName, uint CategoryId,
    int TypeOrder = 0, uint Order = 0);

/// <summary>
/// Every project the fabrication station can build, read from the game data once: for the Automate tab's picker
/// and to find a project in the crafting log.
/// </summary>
public sealed class WorkshopProjects
{
    private readonly IDataManager data;
    private readonly IPluginLog log;
    private IReadOnlyList<WorkshopProject>? all;

    public WorkshopProjects(IDataManager data, IPluginLog log)
    {
        this.data = data;
        this.log = log;
    }

    /// <summary>All projects in the crafting log's own order: by category, then the type's place in it, then the project's order.</summary>
    public IReadOnlyList<WorkshopProject> All => all ??= Build();

    public WorkshopProject? Get(uint id) => All.FirstOrDefault(p => p.Id == id);

    public WorkshopProject? Get(string? parameter) => uint.TryParse(parameter, out var id) ? Get(id) : null;

    private IReadOnlyList<WorkshopProject> Build()
    {
        try
        {
            // The log lists a category's types in the order of the category row's CompanyCraftType list.
            var typeOrder = new Dictionary<(uint Category, uint Type), int>();
            foreach (var category in data.GetExcelSheet<CompanyCraftDraftCategory>())
            {
                var position = 0;
                foreach (var type in category.CompanyCraftType)
                    typeOrder.TryAdd((category.RowId, type.RowId), position++);
            }
            return data.GetExcelSheet<CompanyCraftSequence>()
                .Where(r => r.ResultItem.RowId != 0 && r.ResultItem.IsValid)
                .Select(r => new WorkshopProject(r.RowId, r.ResultItem.Value.Name.ExtractText(), r.ResultItem.RowId,
                    r.CompanyCraftType.RowId, r.CompanyCraftType.IsValid ? r.CompanyCraftType.Value.Name.ExtractText() : "",
                    r.CompanyCraftDraftCategory.RowId,
                    typeOrder.TryGetValue((r.CompanyCraftDraftCategory.RowId, r.CompanyCraftType.RowId), out var pos) ? pos : int.MaxValue,
                    r.Order))
                .Where(p => p.Name.Length > 0)
                .OrderBy(p => p.CategoryId)
                .ThenBy(p => p.TypeOrder)
                .ThenBy(p => p.TypeId)
                .ThenBy(p => p.Order)
                .ThenBy(p => p.Id)
                .ToList();
        }
        catch (Exception ex)
        {
            log.Error(ex, "Reading the workshop projects failed");
            return [];
        }
    }
}

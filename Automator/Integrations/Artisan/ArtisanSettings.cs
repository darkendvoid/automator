using Automator.Core;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Dalamud.Plugin.Services;

namespace Automator.Integrations.Artisan;

/// <summary>
/// The food, potion and manuals Artisan is set to use for one recipe, as item ids. <see cref="None"/> (Artisan's
/// "Disabled") means it uses none; 0 never appears here, since that means "Artisan's default" and is resolved.
/// </summary>
public sealed record RecipeConsumables(uint Food, bool FoodHq, uint Potion, bool PotionHq, uint Manual, uint SquadronManual)
{
    public const uint None = 1;

    public static readonly RecipeConsumables Nothing = new(None, false, None, false, None, None);
}

/// <summary>
/// The Artisan settings Automator needs to know about, read from its saved configuration (<c>Artisan.json</c>)
/// and read again when that changes: which recipes each crafting list holds, and what food, potion and manuals
/// each recipe is set to use.
/// </summary>
public sealed class ArtisanSettings
{
    private readonly FileInfo file;
    private readonly IPluginLog log;
    private DateTime readStamp = DateTime.MinValue;

    private Dictionary<int, List<uint>> lists = new();
    private Dictionary<int, ListPlan> plans = new();
    private Dictionary<uint, RawConsumables> recipes = new();
    private RawConsumables defaults = new(RecipeConsumables.None, false, RecipeConsumables.None, false, RecipeConsumables.None, RecipeConsumables.None);
    private bool abortWithoutConsumables;
    private int levelGap = int.MaxValue;

    /// <summary>A recipe's own settings as saved: 0 is "use Artisan's default".</summary>
    private sealed record RawConsumables(uint Food, bool FoodHq, uint Potion, bool PotionHq, uint Manual, uint SquadronManual);

    /// <param name="pluginConfigs">Dalamud's pluginConfigs folder.</param>
    public ArtisanSettings(DirectoryInfo pluginConfigs, IPluginLog log)
    {
        file = new FileInfo(Path.Combine(pluginConfigs.FullName, "Artisan.json"));
        this.log = log;
    }

    /// <summary>Whether the settings could be read at all (Artisan saved them, in a shape Automator knows).</summary>
    public bool Readable
    {
        get
        {
            Refresh();
            return readStamp != DateTime.MinValue;
        }
    }

    /// <summary>
    /// Artisan's "Abort if no food/potion": it won't craft a recipe whose consumables are neither up nor in the
    /// bags. Off, it crafts without them.
    /// </summary>
    public bool AbortWithoutConsumables
    {
        get
        {
            Refresh();
            return abortWithoutConsumables;
        }
    }

    /// <summary>Artisan skips consumables when the crafter is more than this many levels above the recipe.</summary>
    public int ConsumableLevelGap
    {
        get
        {
            Refresh();
            return levelGap;
        }
    }

    /// <summary>The recipes on a crafting list, each once, in list order; empty when the list isn't known.</summary>
    public IReadOnlyList<uint> RecipesOf(int listId)
    {
        Refresh();
        return lists.TryGetValue(listId, out var r) ? r : [];
    }

    /// <summary>One recipe on a crafting list, crafted <paramref name="Crafts"/> times (each makes the recipe's own yield).</summary>
    public sealed record ListEntry(uint RecipeId, int Crafts);

    /// <summary>
    /// A crafting list's recipes, as Artisan will craft them (none set to skip, none at 0), and whether Artisan skips
    /// a recipe when the bags already hold enough of what it makes.
    /// </summary>
    public sealed record ListPlan(IReadOnlyList<ListEntry> Entries, bool SkipIfEnough);

    /// <summary>The list's recipes and their quantities; null when the list isn't known.</summary>
    public ListPlan? PlanOf(int listId)
    {
        Refresh();
        return plans.GetValueOrDefault(listId);
    }

    /// <summary>What a recipe is set to use, with Artisan's defaults filled in where the recipe has none of its own.</summary>
    public RecipeConsumables ConsumablesFor(uint recipeId)
    {
        Refresh();
        var own = recipes.GetValueOrDefault(recipeId);
        var d = defaults;
        if (own == null)
            return new RecipeConsumables(Or(d.Food), d.FoodHq, Or(d.Potion), d.PotionHq, Or(d.Manual), Or(d.SquadronManual));
        return new RecipeConsumables(
            own.Food != 0 ? own.Food : Or(d.Food), own.Food != 0 ? own.FoodHq : d.FoodHq,
            own.Potion != 0 ? own.Potion : Or(d.Potion), own.Potion != 0 ? own.PotionHq : d.PotionHq,
            own.Manual != 0 ? own.Manual : Or(d.Manual),
            own.SquadronManual != 0 ? own.SquadronManual : Or(d.SquadronManual));

        static uint Or(uint id) => id == 0 ? RecipeConsumables.None : id;
    }

    private void Refresh()
    {
        try
        {
            file.Refresh();
            if (!file.Exists || file.LastWriteTimeUtc == readStamp) return;
            using var doc = JsonDocument.Parse(File.ReadAllText(file.FullName));
            var root = doc.RootElement;

            var newLists = new Dictionary<int, List<uint>>();
            var newPlans = new Dictionary<int, ListPlan>();
            if (root.TryGetProperty("NewCraftingLists", out var ls) && ls.ValueKind == JsonValueKind.Array)
            {
                foreach (var l in ls.EnumerateArray())
                {
                    if (!l.TryGetProperty("ID", out var id) || !id.TryGetInt32(out var listId)) continue;
                    var ids = new List<uint>();
                    if (l.TryGetProperty("ExpandedList", out var ex) && ex.ValueKind == JsonValueKind.Array)
                        ids.AddRange(ex.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.Number).Select(e => e.GetUInt32()));
                    if (ids.Count == 0 && l.TryGetProperty("Recipes", out var rs) && rs.ValueKind == JsonValueKind.Array)
                        ids.AddRange(rs.EnumerateArray().Where(r => r.TryGetProperty("ID", out _)).Select(r => r.GetProperty("ID").GetUInt32()));
                    newLists[listId] = ids.Distinct().ToList();
                    newPlans[listId] = Plan(l);
                }
            }

            var newRecipes = new Dictionary<uint, RawConsumables>();
            if (root.TryGetProperty("RecipeConfigs", out var rc) && rc.ValueKind == JsonValueKind.Object)
            {
                foreach (var p in rc.EnumerateObject())
                    if (uint.TryParse(p.Name, out var recipe) && p.Value.ValueKind == JsonValueKind.Object)
                        newRecipes[recipe] = Raw(p.Value);
            }

            if (root.TryGetProperty("DefaultConsumables", out var dc) && dc.ValueKind == JsonValueKind.Object)
                defaults = Raw(dc);
            abortWithoutConsumables = root.TryGetProperty("AbortIfNoFoodPot", out var abort) && abort.ValueKind == JsonValueKind.True;
            levelGap = root.TryGetProperty("ConsumableLevelGapDifference", out var gap) && gap.TryGetInt32(out var g) ? g : int.MaxValue;
            lists = newLists;
            plans = newPlans;
            recipes = newRecipes;
            readStamp = file.LastWriteTimeUtc;
        }
        catch (Exception ex)
        {
            log.Debug(ex, "Reading Artisan's settings failed");
            DebugLog.Throttled(ex, "Reading Artisan's settings failed", "Reading Artisan's settings failed");
        }
    }

    /// <summary>A list's recipes as Artisan crafts them: each list item's quantity is a number of crafts.</summary>
    private static ListPlan Plan(JsonElement list)
    {
        var entries = new List<ListEntry>();
        if (list.TryGetProperty("Recipes", out var rs) && rs.ValueKind == JsonValueKind.Array)
        {
            foreach (var r in rs.EnumerateArray())
            {
                if (r.ValueKind != JsonValueKind.Object || U(r, "ID") is not (> 0 and var recipe)) continue;
                var crafts = r.TryGetProperty("Quantity", out var q) && q.TryGetInt32(out var n) ? n : 0;
                var skipping = r.TryGetProperty("ListItemOptions", out var o) && o.ValueKind == JsonValueKind.Object && B(o, "Skipping");
                if (crafts > 0 && !skipping) entries.Add(new ListEntry(recipe, crafts));
            }
        }
        return new ListPlan(entries, B(list, "SkipIfEnough"));
    }

    private static RawConsumables Raw(JsonElement e) => new(
        U(e, "requiredFood"), B(e, "requiredFoodHQ"), U(e, "requiredPotion"), B(e, "requiredPotionHQ"),
        U(e, "requiredManual"), U(e, "requiredSquadronManual"));

    private static uint U(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.TryGetUInt32(out var u) ? u : 0;

    private static bool B(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
}

using System.Collections.Generic;
using System.Linq;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using Lumina.Excel.Sheets;

namespace Automator.Integrations.Artisan;

/// <summary>
/// Which of the food, potions and manuals Artisan is set to use for a crafting list the character can't use: not
/// up (or about to run out) and none in the bags. Artisan won't craft those recipes with "Abort if no food/potion"
/// on, and keeps the list running without crafting anything, so Craft checks first.
/// </summary>
public sealed unsafe class ArtisanConsumables
{
    private const uint WellFed = 48;
    private const uint Medicated = 49;
    private const uint ManualBuff = 45;
    private static readonly uint[] SquadronManualBuffs = [1082, 1083, 1084, 1085];

    /// <summary>A buff with less than this left counts as not up: Artisan uses another before the craft.</summary>
    private const float MinRemaining = 10f;

    private readonly ArtisanSettings settings;
    private readonly IDataManager data;
    private readonly IObjectTable objects;
    private readonly IPlayerState player;

    public ArtisanConsumables(ArtisanSettings settings, IDataManager data, IObjectTable objects, IPlayerState player)
    {
        this.settings = settings;
        this.data = data;
        this.objects = objects;
        this.player = player;
    }

    /// <summary>
    /// What's missing for the list, each as "HQ Superior Spiritbond Potion (for Craftsman's Tri-solution)"; empty
    /// when nothing is, or when Artisan would craft without them anyway (its abort setting off, or its settings
    /// unreadable).
    /// </summary>
    public List<string> MissingFor(int listId)
    {
        var result = new List<string>();
        if (!settings.Readable || !settings.AbortWithoutConsumables) return result;
        var recipeSheet = data.GetExcelSheet<Recipe>();
        var missing = new Dictionary<string, List<string>>();
        foreach (var recipeId in settings.RecipesOf(listId))
        {
            if (recipeSheet.GetRowOrDefault(recipeId) is not { } recipe) continue;
            if (OverLevelled(recipe)) continue;
            var c = settings.ConsumablesFor(recipeId);
            var recipeName = recipe.ItemResult.Value.Name.ExtractText();
            if (c.Food != RecipeConsumables.None && !BuffFrom(WellFed, c.Food, c.FoodHq) && !Has(c.Food, c.FoodHq))
                Add(Name(c.Food, c.FoodHq), recipeName);
            if (c.Potion != RecipeConsumables.None && !BuffFrom(Medicated, c.Potion, c.PotionHq) && !Has(c.Potion, c.PotionHq))
                Add(Name(c.Potion, c.PotionHq), recipeName);
            if (c.Manual != RecipeConsumables.None && !AnyBuff(ManualBuff) && !Has(c.Manual, false))
                Add(Name(c.Manual, false), recipeName);
            if (c.SquadronManual != RecipeConsumables.None && !AnyBuff(SquadronManualBuffs) && !Has(c.SquadronManual, false))
                Add(Name(c.SquadronManual, false), recipeName);
        }
        foreach (var (what, forRecipes) in missing)
            result.Add($"{what} (for {string.Join(", ", forRecipes)})");
        return result;

        void Add(string what, string recipe)
        {
            if (!missing.TryGetValue(what, out var list)) missing[what] = list = new();
            if (!list.Contains(recipe)) list.Add(recipe);
        }
    }

    /// <summary>Artisan doesn't use consumables when the crafter is far enough above the recipe's level.</summary>
    private bool OverLevelled(Recipe recipe)
    {
        var classJob = data.GetExcelSheet<ClassJob>().GetRowOrDefault(recipe.CraftType.RowId + 8);
        if (classJob == null) return false;
        var level = player.GetClassJobLevel(classJob.Value);
        return level - recipe.RecipeLevelTable.Value.ClassJobLevel > settings.ConsumableLevelGap;
    }

    /// <summary>The food or potion buff is up, from this item (HQ, or either quality when HQ isn't required).</summary>
    private bool BuffFrom(uint statusId, uint itemId, bool hq)
    {
        var me = objects.LocalPlayer;
        var status = me?.StatusList.FirstOrDefault(s => s.StatusId == statusId && s.RemainingTime > MinRemaining);
        if (status == null) return false;
        if (data.GetExcelSheet<Item>().GetRowOrDefault(itemId) is not { } item || !item.ItemAction.IsValid) return false;
        var action = item.ItemAction.Value;
        if (status.Param == action.DataHQ[1] + 10000) return true;
        return !hq && status.Param == action.Data[1];
    }

    private bool AnyBuff(params uint[] statusIds)
        => objects.LocalPlayer?.StatusList.Any(s => statusIds.Contains(s.StatusId)) == true;

    private static bool Has(uint itemId, bool hq)
    {
        var inv = InventoryManager.Instance();
        return inv != null && inv->GetInventoryItemCount(itemId, hq) > 0;
    }

    private string Name(uint itemId, bool hq)
    {
        var name = data.GetExcelSheet<Item>().GetRowOrDefault(itemId)?.Name.ExtractText() ?? $"item {itemId}";
        return hq ? $"HQ {name}" : name;
    }
}

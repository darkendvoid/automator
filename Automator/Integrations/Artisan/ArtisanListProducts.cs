using System.Collections.Generic;
using System.Linq;
using Automator.Core.GameData;
using Dalamud.Plugin.Services;
using Lumina.Excel.Sheets;

namespace Automator.Integrations.Artisan;

/// <summary>
/// What an Artisan crafting list is for: the items its recipes make that no other recipe on the list uses (the rest
/// are parts for those), and how many of each the list should make. Artisan finishes a list the same way whether it
/// crafted everything or gave up on recipes for want of materials ("Insufficient materials ... Moving on" goes only to
/// its own log), so the Craft step counts these before and after. Game thread only.
/// </summary>
public sealed class ArtisanListProducts
{
    /// <summary>
    /// One item the list is for: <paramref name="Planned"/> to make, <paramref name="Before"/> carried when the list
    /// started. With <paramref name="SkipIfEnough"/> Artisan only tops the bags up to the planned amount.
    /// </summary>
    public sealed record Product(uint ItemId, string Name, long Planned, long Before, bool SkipIfEnough)
    {
        /// <summary>How many the list made, or for a top-up list, how many the bags hold.</summary>
        public long Made(long now) => SkipIfEnough ? now : now - Before;
    }

    private readonly ArtisanSettings settings;
    private readonly IDataManager data;

    public ArtisanListProducts(ArtisanSettings settings, IDataManager data)
    {
        this.settings = settings;
        this.data = data;
    }

    /// <summary>The list's end products with how many the character carries now; empty when the list isn't known.</summary>
    public List<Product> Snapshot(int listId)
    {
        var result = new List<Product>();
        if (settings.PlanOf(listId) is not { } plan) return result;
        var sheet = data.GetExcelSheet<Recipe>();
        var recipes = plan.Entries
            .Select(e => (Entry: e, Recipe: sheet.GetRowOrDefault(e.RecipeId)))
            .Where(r => r.Recipe is { } x && x.ItemResult.RowId != 0)
            .Select(r => (r.Entry, Recipe: r.Recipe!.Value))
            .ToList();
        var parts = recipes
            .SelectMany(r => r.Recipe.Ingredient.Zip(r.Recipe.AmountIngredient).Where(i => i.Second > 0).Select(i => i.First.RowId))
            .ToHashSet();
        foreach (var group in recipes.GroupBy(r => r.Recipe.ItemResult.RowId))
        {
            var itemId = group.Key;
            if (parts.Contains(itemId)) continue;
            var planned = group.Sum(r => (long)r.Entry.Crafts * System.Math.Max((byte)1, r.Recipe.AmountResult));
            var name = group.First().Recipe.ItemResult.ValueNullable?.Name.ExtractText() is { Length: > 0 } n ? n : $"item {itemId}";
            result.Add(new Product(itemId, name, planned, GameState.ItemCount(itemId), plan.SkipIfEnough));
        }
        return result;
    }
}

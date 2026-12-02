using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using Lumina.Excel.Sheets;

namespace Automator.Core.Buying;

/// <summary>Whether a collectable appraiser can be used by this character. Game thread only.</summary>
public static class Appraisers
{
    /// <summary>The appraiser's unlock quest is done (or it needs none).</summary>
    public static bool Unlocked(Appraiser a) => a.Quest == 0 || QuestManager.IsQuestComplete(a.Quest);

    /// <summary>An attuned aetheryte or shard leads to it, or the character is in its zone.</summary>
    public static bool Reachable(Appraiser a)
        => VendorRoutes.Best(a.Spot, out _) != null || Plugin.ClientState.TerritoryType == a.Spot.Territory;

    /// <summary>The name of the quest that unlocks it, or "".</summary>
    public static string QuestName(Appraiser a)
        => a.Quest == 0 ? "" : Plugin.DataManager.GetExcelSheet<Quest>().GetRowOrDefault(a.Quest)?.Name.ExtractText() ?? "";
}

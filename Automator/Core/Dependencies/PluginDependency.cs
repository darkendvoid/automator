using System.Collections.Generic;

namespace Automator.Core.Dependencies;

/// <summary>
/// A plugin Automator works with, and the custom repository it is installed from. An optional one is needed only by
/// one step, so Install All leaves it out.
/// </summary>
public sealed record PluginDependency(string InternalName, string DisplayName, string RepoUrl, string Description, bool Optional = false)
{
    /// <summary>The plugins listed on the Plugins tab.</summary>
    public static readonly IReadOnlyList<PluginDependency> All =
    [
        new("AutoRetainer", "AutoRetainer", "https://love.puni.sh/ment.json",
            "Sends retainers and submarines out again when they come back."),
        new("GatherBuddyReborn", "GatherBuddy Reborn",
            "https://raw.githubusercontent.com/FFXIV-CombatReborn/CombatRebornRepo/main/pluginmaster.json",
            "Gathering lists, timed nodes and auto-gathering."),
        new("Artisan", "Artisan", "https://love.puni.sh/ment.json",
            "Crafting lists, macros and endurance crafting."),
        new("vnavmesh", "vnavmesh", "https://puni.sh/api/repository/veyn",
            "Navigation mesh pathfinding, used to move around automatically."),
        new("Lifestream", "Lifestream", "https://raw.githubusercontent.com/NightmareXIV/MyDalamudPlugins/main/pluginmaster.json",
            "Aethernet travel, world and data center changes, and housing travel."),
        new("SomethingNeedDoing", "SomethingNeedDoing", "https://puni.sh/api/repository/croizat",
            "Optional: Lua and native macros, for the Run SomethingNeedDoing Script step.", Optional: true),
    ];
}

public enum DependencyState
{
    /// <summary>Not in Dalamud's installed plugin list.</summary>
    NotInstalled,

    /// <summary>Installed but switched off or failed to load.</summary>
    Disabled,

    /// <summary>Installed and loaded.</summary>
    Loaded,
}

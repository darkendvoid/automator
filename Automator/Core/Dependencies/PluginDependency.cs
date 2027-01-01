using System;
using System.Collections.Generic;
using System.Linq;

namespace Automator.Core.Dependencies;

/// <summary>
/// A plugin Automator works with, and the custom repository it is installed from. A required one is needed by
/// Automator's own features (travel, walking to NPCs); the rest are needed only by the automations that use them.
/// </summary>
/// <param name="StandIn">Another plugin that meets the requirement when it's loaded instead (an obsolete predecessor).</param>
public sealed record PluginDependency(string InternalName, string DisplayName, string RepoUrl, string Description, bool Required = false,
    string? StandIn = null)
{
    /// <summary>The plugin, or the one that can stand in for it, is loaded.</summary>
    public bool SatisfiedBy(Func<string, bool> isLoaded) => isLoaded(InternalName) || (StandIn != null && isLoaded(StandIn));

    public static string NameOf(string internalName)
        => All.FirstOrDefault(d => d.InternalName == internalName)?.DisplayName ?? internalName;

    /// <summary>"Missing Artisan Plugin", "Missing Lifestream and MappingTheRealm Plugins".</summary>
    public static string MissingText(IReadOnlyList<string> internalNames)
    {
        var names = internalNames.Select(NameOf).ToList();
        return names.Count == 1
            ? $"Missing {names[0]} Plugin"
            : $"Missing {string.Join(", ", names.Take(names.Count - 1))} and {names[^1]} Plugins";
    }

    /// <summary>The plugins listed on the Plugins tab.</summary>
    public static readonly IReadOnlyList<PluginDependency> All =
    [
        new("AutoRetainer", "AutoRetainer", "https://love.puni.sh/ment.json",
            "Sends retainers and submarines out again when they come back; Grand Company Turn-in and Entrust to Retainers."),
        new("GatherBuddyReborn", "GatherBuddy Reborn",
            "https://raw.githubusercontent.com/FFXIV-CombatReborn/CombatRebornRepo/main/pluginmaster.json",
            "Gathering lists, timed nodes and auto-gathering."),
        new("Artisan", "Artisan", "https://love.puni.sh/ment.json",
            "Crafting lists, macros and endurance crafting."),
        new("MappingTheRealm", "MappingTheRealm", "https://love.puni.sh/ment.json",
            "Required. Navigation mesh pathfinding, used to move around automatically. Replaces vnavmesh, which is " +
            "obsolete but still works in its place.", Required: true, StandIn: "vnavmesh"),
        new("Lifestream", "Lifestream", "https://raw.githubusercontent.com/NightmareXIV/MyDalamudPlugins/main/pluginmaster.json",
            "Required. Aethernet travel, world and data center changes, and housing travel.", Required: true),
        new("SomethingNeedDoing", "SomethingNeedDoing", "https://puni.sh/api/repository/croizat",
            "Lua and native macros, for the Run SomethingNeedDoing Script step."),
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

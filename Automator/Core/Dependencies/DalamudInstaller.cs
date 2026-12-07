using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;

namespace Automator.Core.Dependencies;

/// <summary>
/// Installs a plugin from a custom repository through Dalamud's own plugin manager, the same code path
/// the /xlplugins Install button takes.
/// </summary>
/// <remarks>
/// Dalamud has no public install API, so this reaches its internal services by reflection:
/// <c>Service&lt;PluginManager&gt;</c> (repos, available manifests, <c>InstallPluginAsync</c>) and
/// <c>Service&lt;DalamudConfiguration&gt;</c> (the custom repository list). Every member is looked up by
/// name and checked; if Dalamud changes them, <see cref="IsSupported"/> turns false and the caller falls
/// back to opening the plugin installer.
/// </remarks>
public sealed class DalamudInstaller
{
    private readonly IPluginLog log;

    private readonly object? pluginManager;
    private readonly object? dalamudConfig;
    private readonly PropertyInfo? availablePlugins;
    private readonly PropertyInfo? repos;
    private readonly MethodInfo? installPluginAsync;
    private readonly MethodInfo? reposFromConfigAsync;
    private readonly PropertyInfo? thirdRepoList;
    private readonly MethodInfo? queueSave;
    private readonly Type? repoSettingsType;
    private readonly object? loadReasonInstaller;

    public DalamudInstaller(IPluginLog log)
    {
        this.log = log;
        try
        {
            var dalamud = typeof(IDalamudPluginInterface).Assembly;
            var serviceType = dalamud.GetType("Dalamud.Service`1", throwOnError: true)!;
            var pmType = dalamud.GetType("Dalamud.Plugin.Internal.PluginManager", true)!;
            var cfgType = dalamud.GetType("Dalamud.Configuration.Internal.DalamudConfiguration", true)!;
            repoSettingsType = dalamud.GetType("Dalamud.Configuration.ThirdPartyRepoSettings", true)!;
            var reasonType = dalamud.GetType("Dalamud.Plugin.PluginLoadReason", true)!;

            pluginManager = GetService(serviceType, pmType);
            dalamudConfig = GetService(serviceType, cfgType);

            availablePlugins = pmType.GetProperty("AvailablePlugins");
            repos = pmType.GetProperty("Repos");
            installPluginAsync = pmType.GetMethod("InstallPluginAsync");
            reposFromConfigAsync = pmType.GetMethod("SetPluginReposFromConfigAsync");
            thirdRepoList = cfgType.GetProperty("ThirdRepoList");
            queueSave = cfgType.GetMethod("QueueSave");
            loadReasonInstaller = Enum.Parse(reasonType, "Installer");

            IsSupported = pluginManager != null && dalamudConfig != null && availablePlugins != null && repos != null
                          && installPluginAsync is { } m && m.GetParameters().Length == 3
                          && reposFromConfigAsync != null && thirdRepoList != null && queueSave != null;
        }
        catch (Exception ex)
        {
            log.Warning(ex, "Plugin install from Automator is unavailable on this Dalamud version");
        }

        if (!IsSupported)
            log.Warning("Plugin install from Automator is unavailable; Install opens /xlplugins instead");
    }

    /// <summary>False when Dalamud's internals don't look as expected; Install then opens /xlplugins.</summary>
    public bool IsSupported { get; }

    /// <summary>Is <paramref name="url"/> in Dalamud's custom repository list (and switched on)?</summary>
    public (bool Listed, bool Enabled) RepoStatus(string url)
    {
        if (!IsSupported) return (false, false);
        foreach (var repo in (IEnumerable)thirdRepoList!.GetValue(dalamudConfig)!)
        {
            if (!SameUrl(Get<string>(repo, "Url"), url)) continue;
            return (true, Get<bool>(repo, "IsEnabled"));
        }
        return (false, false);
    }

    /// <summary>
    /// Install <paramref name="dep"/>. When its repository isn't listed or is switched off, it is added or
    /// switched on first (the caller asks the user before passing <paramref name="allowRepoChange"/>).
    /// Returns null on success, or what went wrong.
    /// </summary>
    public async Task<string?> InstallAsync(PluginDependency dep, bool allowRepoChange)
    {
        if (!IsSupported) return "Installing from Automator isn't supported on this Dalamud version.";

        var manifest = FindManifest(dep.InternalName);
        if (manifest == null)
        {
            var (listed, enabled) = RepoStatus(dep.RepoUrl);
            if (!listed || !enabled)
            {
                if (!allowRepoChange) return "Its repository isn't added in Dalamud.";
                AddOrEnableRepo(dep.RepoUrl);
            }

            // Re-read the repositories (also needed when the repo was there but hadn't loaded yet).
            await (Task)reposFromConfigAsync!.Invoke(pluginManager, [true])!;
            manifest = FindManifest(dep.InternalName);
            if (manifest == null)
                return $"{dep.DisplayName} wasn't found in {dep.RepoUrl}.";
        }

        log.Information("Installing {Plugin} through Dalamud's plugin manager", dep.InternalName);
        var task = (Task)installPluginAsync!.Invoke(pluginManager, [manifest, false, loadReasonInstaller])!;
        await task;
        var localPlugin = task.GetType().GetProperty("Result")?.GetValue(task);
        if (localPlugin != null && !Get<bool>(localPlugin, "IsLoaded"))
            return $"{dep.DisplayName} was installed but didn't load; check /xllog.";
        return null;
    }

    /// <summary>
    /// Whether Dalamud can install the plugin as things are: some enabled repository already offers it (not
    /// necessarily the one Automator knows it from).
    /// </summary>
    public bool CanInstallNow(string internalName)
    {
        if (!IsSupported) return false;
        try
        {
            return FindManifest(internalName) != null;
        }
        catch (Exception ex)
        {
            log.Debug(ex, "Looking for {Plugin} in Dalamud's repositories failed", internalName);
            return false;
        }
    }

    /// <summary>The newest non-hidden manifest for the plugin in any loaded repository.</summary>
    private object? FindManifest(string internalName)
    {
        bool Match(object m) => string.Equals(Get<string>(m, "InternalName"), internalName, StringComparison.OrdinalIgnoreCase)
                                && !Get<bool>(m, "IsHide");

        // AvailablePlugins is what the installer lists (filtered for this API level), so prefer it.
        var available = ((IEnumerable)availablePlugins!.GetValue(pluginManager)!).Cast<object>().FirstOrDefault(Match);
        if (available != null) return available;

        // Otherwise a repository's own list, but only manifests Dalamud itself would offer (this API level and game
        // version, not banned or testing-only): its IsManifestEligible. Without that check, nothing.
        var eligible = pluginManager!.GetType().GetMethod("IsManifestEligible", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        if (eligible == null) return null;
        foreach (var repo in (IEnumerable)repos!.GetValue(pluginManager)!)
        {
            if (Get<object?>(repo, "PluginMaster") is not IEnumerable master) continue;
            var hit = master.Cast<object>().FirstOrDefault(m => Match(m) && eligible.Invoke(pluginManager, [m]) is true);
            if (hit != null) return hit;
        }
        return null;
    }

    /// <summary>Adds the repository to Dalamud's custom repositories, or switches it on. Call on the UI or framework thread.</summary>
    public void AddOrEnableRepo(string url)
    {
        if (!IsSupported) return;
        var list = (IList)thirdRepoList!.GetValue(dalamudConfig)!;
        foreach (var repo in list)
        {
            if (!SameUrl(Get<string>(repo, "Url"), url)) continue;
            repo.GetType().GetProperty("IsEnabled")!.SetValue(repo, true);
            queueSave!.Invoke(dalamudConfig, null);
            log.Information("Switched on custom repository {Url}", url);
            return;
        }

        var entry = Activator.CreateInstance(repoSettingsType!)!;
        repoSettingsType!.GetProperty("Url")!.SetValue(entry, url);
        repoSettingsType.GetProperty("IsEnabled")!.SetValue(entry, true);
        list.Add(entry);
        queueSave!.Invoke(dalamudConfig, null);
        log.Information("Added custom repository {Url}", url);
    }

    private static object? GetService(Type serviceType, Type service)
        => serviceType.MakeGenericType(service).GetMethod("Get", BindingFlags.Public | BindingFlags.Static)?.Invoke(null, null);

    private static T Get<T>(object obj, string property)
        => obj.GetType().GetProperty(property)?.GetValue(obj) is T v ? v : default!;

    private static bool SameUrl(string? a, string? b)
        => string.Equals(a?.Trim().TrimEnd('/'), b?.Trim().TrimEnd('/'), StringComparison.OrdinalIgnoreCase);
}

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Dalamud.Interface;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using Automator.Core;

namespace Automator.Core.Dependencies;

/// <summary>What's known about one dependency right now.</summary>
public sealed record DependencyInfo(PluginDependency Dependency, DependencyState State, Version? Version, IExposedPlugin? Plugin);

/// <summary>
/// Tracks whether each <see cref="PluginDependency"/> is installed and loaded, from Dalamud's public
/// installed-plugin list, and installs missing ones.
/// </summary>
public sealed class DependencyService : ISwitchable, IDisposable
{
    private readonly IDalamudPluginInterface pi;
    private readonly IPluginLog log;
    private readonly DalamudInstaller installer;
    private readonly ConcurrentDictionary<string, string> installing = new();
    private readonly ConcurrentDictionary<string, string> lastError = new();
    private Dictionary<string, DependencyInfo> current = new();
    private HashSet<string> loadedPlugins = new(StringComparer.OrdinalIgnoreCase);
    private volatile bool dirty = true;
    private DateTime refreshedAt;

    public DependencyService(IDalamudPluginInterface pi, IPluginLog log)
    {
        this.pi = pi;
        this.log = log;
        installer = new DalamudInstaller(log);
    }

    /// <summary>Off: no plugin-change listener and no installs.</summary>
    public bool IsEnabled { get; private set; }

    public void Enable()
    {
        if (IsEnabled) return;
        IsEnabled = true;
        pi.ActivePluginsChanged += OnActivePluginsChanged;
        dirty = true;
    }

    public void Disable()
    {
        if (!IsEnabled) return;
        pi.ActivePluginsChanged -= OnActivePluginsChanged;
        IsEnabled = false;
    }

    /// <summary>False when Install can only open /xlplugins (Dalamud internals not as expected).</summary>
    public bool CanInstallDirectly => installer.IsSupported;

    public IReadOnlyList<DependencyInfo> All
    {
        get
        {
            // The change event covers load/unload; the timed refresh is a safety net.
            if (dirty || DateTime.UtcNow - refreshedAt > TimeSpan.FromSeconds(2)) Refresh();
            return PluginDependency.All.Select(d => current[d.InternalName]).ToList();
        }
    }

    public DependencyInfo Get(PluginDependency dep)
    {
        if (dirty) Refresh();
        return current[dep.InternalName];
    }

    /// <summary>"Installing ...", "Adding repository ..." while an install runs, otherwise null.</summary>
    public string? Progress(PluginDependency dep) => installing.TryGetValue(dep.InternalName, out var s) ? s : null;

    public string? Error(PluginDependency dep) => lastError.TryGetValue(dep.InternalName, out var s) ? s : null;

    /// <summary>
    /// True when installing needs its repository added to or switched on in Dalamud first: no enabled repository
    /// offers the plugin yet (another one may, under a different URL), and its own isn't listed and on. Asked every
    /// frame while the Plugins tab's confirm popup is open, so each answer is kept for a second.
    /// </summary>
    public bool NeedsRepoChange(PluginDependency dep)
    {
        if (!installer.IsSupported) return false;
        var now = DateTime.UtcNow;
        if (repoChecks.TryGetValue(dep.InternalName, out var known) && now - known.At < RepoCheckFor) return known.Needs;
        var (listed, enabled) = installer.RepoStatus(dep.RepoUrl);
        var needs = (!listed || !enabled) && !installer.CanInstallNow(dep.InternalName);
        repoChecks[dep.InternalName] = (needs, now);
        return needs;
    }

    private static readonly TimeSpan RepoCheckFor = TimeSpan.FromSeconds(1);
    private readonly Dictionary<string, (bool Needs, DateTime At)> repoChecks = new();

    /// <summary>Start installing. Returns at once; <see cref="Progress"/> and <see cref="Error"/> report how it goes.</summary>
    public void Install(PluginDependency dep, bool allowRepoChange)
    {
        if (!IsEnabled) return;
        if (!installer.IsSupported)
        {
            OpenInInstaller(dep);
            return;
        }
        if (!installing.TryAdd(dep.InternalName, allowRepoChange && NeedsRepoChange(dep) ? "Adding repository..." : "Installing..."))
            return;
        lastError.TryRemove(dep.InternalName, out _);

        _ = RunInstall(dep, allowRepoChange);
    }

    private async Task RunInstall(PluginDependency dep, bool allowRepoChange)
    {
        try
        {
            var error = await installer.InstallAsync(dep, allowRepoChange);
            if (error != null)
            {
                lastError[dep.InternalName] = error;
                log.Warning("Installing {Plugin}: {Error}", dep.InternalName, error);
            }
        }
        catch (Exception ex)
        {
            var inner = ex is System.Reflection.TargetInvocationException { InnerException: { } ie } ? ie : ex;
            lastError[dep.InternalName] = inner.Message;
            log.Error(inner, "Installing {Plugin} failed", dep.InternalName);
        }
        finally
        {
            installing.TryRemove(dep.InternalName, out _);
            dirty = true;
        }
    }

    /// <summary>Is the plugin installed and loaded right now?</summary>
    public bool IsLoaded(string internalName)
    {
        if (dirty || DateTime.UtcNow - refreshedAt > TimeSpan.FromSeconds(2)) Refresh();
        return loadedPlugins.Contains(internalName);
    }

    public IReadOnlyList<PluginDependency> Missing
        => All.Where(i => i.State == DependencyState.NotInstalled).Select(i => i.Dependency).ToList();

    /// <summary>Required plugins (MappingTheRealm, Lifestream) that aren't loaded, nor is anything standing in.</summary>
    public IReadOnlyList<PluginDependency> MissingRequired
        => PluginDependency.All.Where(d => d.Required && !d.SatisfiedBy(IsLoaded)).ToList();

    /// <summary>Which of <paramref name="internalNames"/> aren't loaded.</summary>
    public IReadOnlyList<string> NotLoaded(IEnumerable<string> internalNames)
        => internalNames.Where(n => !IsLoaded(n)).ToList();

    public bool AnyInstalling => !installing.IsEmpty;

    /// <summary>
    /// Install every plugin that isn't installed, one after another (Dalamud installs one at a time
    /// most reliably). Returns at once; each card shows its own progress.
    /// </summary>
    public void InstallAllMissing(bool allowRepoChange)
    {
        if (!IsEnabled) return;
        var missing = Missing.Where(d => !installing.ContainsKey(d.InternalName)).ToList();
        if (missing.Count == 0) return;
        if (!installer.IsSupported)
        {
            OpenInInstaller(missing[0]);
            return;
        }

        foreach (var dep in missing)
        {
            installing[dep.InternalName] = "Queued...";
            lastError.TryRemove(dep.InternalName, out _);
            // Repository changes happen here, on the calling (UI) thread: Dalamud's settings window
            // reads the same list while it draws. Each install below reloads the repos if needed.
            if (allowRepoChange && NeedsRepoChange(dep))
                installer.AddOrEnableRepo(dep.RepoUrl);
        }
        _ = Task.Run(async () =>
        {
            foreach (var dep in missing)
            {
                if (!IsEnabled)
                {
                    installing.TryRemove(dep.InternalName, out _);
                    continue;
                }
                installing[dep.InternalName] = "Installing...";
                await RunInstall(dep, allowRepoChange: false);
            }
        });
    }

    /// <summary>Opens /xlplugins searching for the plugin.</summary>
    public void OpenInInstaller(PluginDependency dep, PluginInstallerOpenKind kind = PluginInstallerOpenKind.AllPlugins)
        => pi.OpenPluginInstallerTo(kind, dep.DisplayName);

    public void Refresh()
    {
        dirty = false;
        refreshedAt = DateTime.UtcNow;
        var installed = pi.InstalledPlugins.ToList();
        var next = new Dictionary<string, DependencyInfo>();
        foreach (var dep in PluginDependency.All)
        {
            // Prefer a loaded copy when there are several (e.g. a dev build and a repo build).
            var plugin = installed
                .Where(p => string.Equals(p.InternalName, dep.InternalName, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(p => p.IsLoaded)
                .FirstOrDefault();
            var state = plugin == null ? DependencyState.NotInstalled
                : plugin.IsLoaded ? DependencyState.Loaded
                : DependencyState.Disabled;
            next[dep.InternalName] = new DependencyInfo(dep, state, plugin?.Version, plugin);
        }
        current = next;
        loadedPlugins = installed.Where(p => p.IsLoaded).Select(p => p.InternalName).ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    private void OnActivePluginsChanged(IActivePluginsChangedEventArgs args) => dirty = true;

    public void Dispose() => Disable();
}

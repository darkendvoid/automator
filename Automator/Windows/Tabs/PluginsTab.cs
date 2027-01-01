using System.Linq;
using System.Numerics;
using Automator.Core.Dependencies;
using Automator.UI;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;

namespace Automator.Windows.Tabs;

/// <summary>
/// The plugins Automator works with: green name when installed and loaded, orange with an Install
/// button when not.
/// </summary>
public sealed class PluginsTab : ITab
{
    private const string ConfirmPopup = "Add repository?##automatorAddRepo";

    private readonly DependencyService deps;
    private PluginDependency? confirming;
    private bool confirmingAll;

    public PluginsTab(DependencyService deps) => this.deps = deps;

    public string Title => "Plugins";

    public void Draw()
    {
        var all = deps.All;
        DrawSummary(all.Count(d => d.State == DependencyState.Loaded), all.Count);
        ImGui.Spacing();

        Layout.Grid("deps", 230f, all.Select(info => new Pane("", () => DrawCard(info.Dependency))).ToList());

        DrawConfirmPopup();
    }

    private void DrawSummary(int loaded, int total)
    {
        var color = loaded == total ? Theme.Success : Theme.Orange;
        Widgets.StatusDot(color);
        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(color, $"{loaded} of {total} installed");
        if (!deps.CanInstallDirectly)
        {
            ImGui.SameLine();
            ImGui.TextDisabled("· Install opens /xlplugins on this Dalamud version");
        }

        // Right side: Install All Missing, then Refresh.
        var scale = ImGuiHelpers.GlobalScale;
        var refreshW = 80f * scale;
        var allW = 160f * scale;
        var spacing = ImGui.GetStyle().ItemSpacing.X;
        ImGui.SameLine(System.Math.Max(ImGui.GetCursorPosX(),
            ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X - refreshW - allW - spacing));

        var missing = deps.Missing;
        using (ImRaii.Disabled(missing.Count == 0 || deps.AnyInstalling))
        {
            if (Widgets.IconLabelButton(FontAwesomeIcon.Download, "Install All Missing##depsAll", new Vector2(allW, 0),
                    missing.Count == 0 ? ButtonKind.Normal : ButtonKind.Accent))
            {
                if (missing.Any(deps.NeedsRepoChange)) confirmingAll = true; // DrawConfirmPopup asks first
                else deps.InstallAllMissing(allowRepoChange: false);
            }
        }
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(missing.Count == 0 ? "Everything is installed."
                : deps.AnyInstalling ? "An install is already running."
                : "Install, one after another:\n" + string.Join("\n", missing.Select(d => "  " + d.DisplayName)));

        ImGui.SameLine();
        if (Widgets.IconLabelButton(FontAwesomeIcon.SyncAlt, "Refresh##depsRefresh", new Vector2(refreshW, 0)))
            deps.Refresh();
    }

    private void DrawCard(PluginDependency dep)
    {
        var info = deps.Get(dep);
        var progress = deps.Progress(dep);
        var error = deps.Error(dep);
        var height = 34f * ImGuiHelpers.GlobalScale;
        var full = new Vector2(-1, height);

        // The name button: green when installed and loaded, orange otherwise.
        var loaded = info.State == DependencyState.Loaded;
        if (Widgets.ColorButton($"{dep.DisplayName}##name{dep.InternalName}", loaded ? Theme.Success : Theme.Orange, full))
        {
            if (loaded && info.Plugin is { HasMainUi: true } p) p.OpenMainUi();
            else if (loaded && info.Plugin is { HasConfigUi: true } c) c.OpenConfigUi();
            else deps.OpenInInstaller(dep, info.State == DependencyState.NotInstalled
                ? PluginInstallerOpenKind.AllPlugins
                : PluginInstallerOpenKind.InstalledPlugins);
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(info.State switch
            {
                DependencyState.Loaded => info.Plugin is { HasMainUi: true } or { HasConfigUi: true }
                    ? $"{dep.DisplayName} is installed and running. Click to open its window."
                    : $"{dep.DisplayName} is installed and running.",
                DependencyState.Disabled => $"{dep.DisplayName} is installed but not enabled. Click to open it in /xlplugins.",
                _ => $"{dep.DisplayName} isn't installed. Click to find it in /xlplugins, or use Install.",
            });

        // Status line. A stand-in (obsolete vnavmesh) meets a requirement, so it isn't shown as a problem.
        var standIn = !loaded && dep.StandIn is { } other && deps.IsLoaded(other) ? other : null;
        var (statusColor, status) = info.State switch
        {
            DependencyState.Loaded => (Theme.Success, $"Installed · v{info.Version}"),
            DependencyState.Disabled => (Theme.Orange, $"Installed, not enabled · v{info.Version}"),
            _ => standIn != null ? (Theme.Orange, $"Not installed. Using {standIn} (obsolete)")
                : dep.Required ? (Theme.Danger, "Not installed (required)") : (Theme.Orange, "Not installed"),
        };
        ImGui.TextColored(statusColor, status);

        ImGui.PushTextWrapPos(0);
        ImGui.TextDisabled(dep.Description);
        ImGui.PopTextWrapPos();

        // Separate action button when it isn't ready.
        if (info.State == DependencyState.NotInstalled)
        {
            ImGui.Spacing();
            // One install at a time: Dalamud installs most reliably one after another.
            using (ImRaii.Disabled(progress != null || deps.AnyInstalling))
            {
                if (Widgets.IconLabelButton(FontAwesomeIcon.Download, $"{progress ?? "Install"}##install{dep.InternalName}", full, ButtonKind.Accent))
                {
                    if (deps.NeedsRepoChange(dep))
                        confirming = dep; // DrawConfirmPopup opens the question
                    else
                    {
                        deps.Install(dep, allowRepoChange: false);
                    }
                }
            }
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip(deps.CanInstallDirectly
                    ? $"Install {dep.DisplayName} from\n{dep.RepoUrl}"
                    : $"Open /xlplugins at {dep.DisplayName}");
        }
        else if (info.State == DependencyState.Disabled)
        {
            ImGui.Spacing();
            if (Widgets.IconLabelButton(FontAwesomeIcon.ToggleOn, $"Enable in /xlplugins##enable{dep.InternalName}", full))
                deps.OpenInInstaller(dep, PluginInstallerOpenKind.InstalledPlugins);
        }

        if (error != null && info.State != DependencyState.Loaded)
        {
            ImGui.PushTextWrapPos(0);
            ImGui.TextColored(Theme.Danger, error);
            ImGui.PopTextWrapPos();
            if (ImGui.SmallButton($"Open /xlplugins##fallback{dep.InternalName}"))
                deps.OpenInInstaller(dep);
        }
    }

    /// <summary>Asked before Automator adds or switches on a custom repository in Dalamud.</summary>
    private void DrawConfirmPopup()
    {
        // Opened here rather than in the card, so OpenPopup and BeginPopupModal share an ID scope.
        if ((confirming != null || confirmingAll) && !ImGui.IsPopupOpen(ConfirmPopup))
            ImGui.OpenPopup(ConfirmPopup);

        ImGui.SetNextWindowSize(new Vector2(440 * ImGuiHelpers.GlobalScale, 0));
        using var popup = ImRaii.PopupModal(ConfirmPopup, ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoMove);
        if (!popup)
            return;
        // Modals inherit the disabled state they were opened in; a run starting (or a plugin unloading) while one
        // is open would leave its buttons greyed out and the modal stuck.
        using var enabled = ImRaii.Enabled();

        // One plugin, or every missing one whose repository needs adding.
        var plugins = confirmingAll ? deps.Missing.ToList() : confirming != null ? [confirming] : [];
        var repos = plugins.Where(deps.NeedsRepoChange).Select(d => d.RepoUrl).Distinct().ToList();
        if (plugins.Count == 0)
        {
            Close();
            return;
        }

        ImGui.PushTextWrapPos(0);
        ImGui.TextUnformatted(plugins.Count == 1
            ? $"{plugins[0].DisplayName} comes from a custom repository that isn't switched on in Dalamud:"
            : $"Installing {string.Join(", ", plugins.Select(d => d.DisplayName))} needs these custom repositories, which aren't switched on in Dalamud:");
        foreach (var url in repos)
            ImGui.TextColored(Theme.Accent, url);
        ImGui.TextUnformatted(repos.Count == 1
            ? "Add it to Dalamud's custom repositories (/xlsettings → Experimental) and install?"
            : "Add them to Dalamud's custom repositories (/xlsettings → Experimental) and install?");
        ImGui.PopTextWrapPos();
        ImGui.Spacing();

        var w = (ImGui.GetContentRegionAvail().X - ImGui.GetStyle().ItemSpacing.X) / 2f;
        if (Widgets.AccentButton("Add and install", new Vector2(w, 0)))
        {
            if (confirmingAll) deps.InstallAllMissing(allowRepoChange: true);
            else deps.Install(plugins[0], allowRepoChange: true);
            Close();
        }
        ImGui.SameLine();
        if (ImGui.Button("Cancel", new Vector2(w, 0)))
            Close();

        void Close()
        {
            confirming = null;
            confirmingAll = false;
            ImGui.CloseCurrentPopup();
        }
    }
}

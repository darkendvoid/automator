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

        var w = 80f * ImGuiHelpers.GlobalScale;
        ImGui.SameLine(ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X - w);
        if (Widgets.IconLabelButton(FontAwesomeIcon.SyncAlt, "Refresh##depsRefresh", new Vector2(w, 0)))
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

        // Status line.
        var (statusColor, status) = info.State switch
        {
            DependencyState.Loaded => (Theme.Success, $"Installed · v{info.Version}"),
            DependencyState.Disabled => (Theme.Orange, $"Installed, not enabled · v{info.Version}"),
            _ => (Theme.Orange, "Not installed"),
        };
        ImGui.TextColored(statusColor, status);

        ImGui.PushTextWrapPos(0);
        ImGui.TextDisabled(dep.Description);
        ImGui.PopTextWrapPos();

        // Separate action button when it isn't ready.
        if (info.State == DependencyState.NotInstalled)
        {
            ImGui.Spacing();
            using (ImRaii.Disabled(progress != null))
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

        if (error != null)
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
        if (confirming != null && !ImGui.IsPopupOpen(ConfirmPopup))
            ImGui.OpenPopup(ConfirmPopup);

        ImGui.SetNextWindowSize(new Vector2(420 * ImGuiHelpers.GlobalScale, 0));
        using var popup = ImRaii.PopupModal(ConfirmPopup, ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoMove);
        if (!popup)
            return;

        var dep = confirming;
        if (dep == null)
        {
            ImGui.CloseCurrentPopup();
            return;
        }

        ImGui.PushTextWrapPos(0);
        ImGui.TextUnformatted($"{dep.DisplayName} comes from a custom repository that isn't switched on in Dalamud:");
        ImGui.TextColored(Theme.Accent, dep.RepoUrl);
        ImGui.TextUnformatted("Add it to Dalamud's custom repositories (/xlsettings → Experimental) and install the plugin?");
        ImGui.PopTextWrapPos();
        ImGui.Spacing();

        var w = (ImGui.GetContentRegionAvail().X - ImGui.GetStyle().ItemSpacing.X) / 2f;
        if (Widgets.AccentButton("Add and install", new Vector2(w, 0)))
        {
            deps.Install(dep, allowRepoChange: true);
            confirming = null;
            ImGui.CloseCurrentPopup();
        }
        ImGui.SameLine();
        if (ImGui.Button("Cancel", new Vector2(w, 0)))
        {
            confirming = null;
            ImGui.CloseCurrentPopup();
        }
    }
}

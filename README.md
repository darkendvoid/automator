# Automator

Dalamud plugin (API 15): a framework for in-game automations, with a tabbed main window and a floating
Start / Pause / Stop panel. No automations are in it yet; this is the base they will plug into.

## Windows

**Main window** (`/automator`): tabs for Dashboard, Settings, Plugins and About, with an **Enabled** switch in
the top right. Each tab lays out its content in panes
that sit side by side when the window is wide enough and wrap onto more rows when it isn't. A pane, or the whole
tab, gets a scroll bar only when its content doesn't fit. The title bar button shows or hides the floating window.

- **Enabled switch**: the master on/off. Off stops any run, unhooks every game and Dalamud listener (the framework
  update, the plugin-change event), hides the floating window, blocks Start / Pause / Stop and installs, and
  greys out the tabs. On hooks everything up again. It is remembered between sessions; `/automator on` and
  `/automator off` do the same.
- **Dashboard**: current state, elapsed time, Start / Pause / Stop, and an activity log.
- **Settings**: *Show floating window*, *Lock position*, chat messages on start / pause / stop.
- **Plugins**: AutoRetainer, GatherBuddy Reborn, Artisan and vnavmesh as cards. The name button is **green** when the
  plugin is installed and loaded (click it to open that plugin's window) and **orange** when it isn't, with a
  separate **Install** button under it (or *Enable in /xlplugins* when it is installed but switched off).
- **About**: version and commands.

**Floating window**: state, elapsed time, the current step and Start / Pause (Resume) / Stop. The cog opens the
main window. The close button hides it and unticks *Show floating window*; tick it again in Settings or use
`/automator float`.

## Commands

| Command | What it does |
| --- | --- |
| `/automator` | open or close the main window |
| `/automator on` / `off` | enable or disable Automator |
| `/automator float` | show or hide the floating window |
| `/automator plugins` | open the Plugins tab |
| `/automator settings` | open the Settings tab |
| `/automator start` | start (or resume when paused) |
| `/automator pause` | pause, or resume when paused |
| `/automator stop` | stop |

## Layout of the code

| Path | What's there |
| --- | --- |
| `Core/ISwitchable.cs` | what the Enabled switch drives: `Enable()` hooks a part up, `Disable()` stops it and removes its handlers |
| `Core/AutomationController.cs` | Start / Pause / Resume / Stop, elapsed time, ticks the selected automation every frame |
| `Core/IAutomation.cs` | what an automation implements: `OnStart`, `Tick`, `OnPause`, `OnResume`, `OnStop`, `Status` |
| `Core/ActivityLog.cs` | capped log shown on the Dashboard |
| `Core/Dependencies/PluginDependency.cs` | the plugins on the Plugins tab: internal name, display name, repository URL |
| `Core/Dependencies/DependencyService.cs` | installed / loaded detection from `IDalamudPluginInterface.InstalledPlugins`, refreshed on `ActivePluginsChanged` |
| `Core/Dependencies/DalamudInstaller.cs` | installs through Dalamud's own plugin manager (see below) |
| `UI/Theme.cs` | colours and style (dark slate with a teal accent), pushed around Automator's windows only |
| `UI/Layout.cs` | `Layout.Panes` (responsive panes) and `Layout.ScrollRegion` |
| `UI/Widgets.cs` | section headers, accent / danger / icon buttons, status dot, key-value rows |
| `Windows/MainWindow.cs`, `Windows/Tabs/*` | the main window; add a tab by implementing `ITab` and adding it to the list |
| `Windows/FloatingWindow.cs` | the floating panel |

## Installing plugins from the Plugins tab

Detection uses Dalamud's public API: `IDalamudPluginInterface.InstalledPlugins` gives each plugin's internal
name, version and whether it is loaded, and `ActivePluginsChanged` says when that changes.

Dalamud has no public API to install a plugin, so Install goes through its internal services by reflection, the
same code path as the Install button in `/xlplugins`:

1. find the plugin's manifest in `PluginManager.AvailablePlugins` (or any loaded repository's plugin master);
2. if it isn't there and its repository isn't in Dalamud's custom repositories, or is switched off, ask first,
   then add or switch it on in `DalamudConfiguration.ThirdRepoList`, save, and reload the repositories with
   `PluginManager.SetPluginReposFromConfigAsync`;
3. call `PluginManager.InstallPluginAsync(manifest, useTesting: false, PluginLoadReason.Installer)`, which
   downloads, installs and loads it.

Every member is looked up by name when Automator loads. If Dalamud changes them, Install falls back to
`OpenPluginInstallerTo`, which opens `/xlplugins` searching for the plugin, and the tab says so.

An automation that throws is stopped and the error goes to the activity log and `/xllog`.

## Install

From my plugin repository (see [ffxiv-plugins](https://git.lab.coylebox.net/acoyle/ffxiv-plugins)): add
`https://git.lab.coylebox.net/acoyle/ffxiv-plugins/raw/branch/main/pluginmaster.json` under `/xlsettings` →
Experimental → Custom Plugin Repositories, then install Automator in `/xlplugins`.

## Build as a dev plugin

```sh
dotnet build -c Release
```

In game, open `/xlsettings` → Experimental → Dev Plugin Locations and add
`Z:\home\acoyle\Apps\FFXIV\automator\Automator\dist\Automator.dll`, save, then enable "Automator" under
Dev Tools → Installed Dev Plugins in `/xlplugins`.

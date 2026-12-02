# Automator

Dalamud plugin (API 15): a framework for in-game automations, with a tabbed main window and a floating
Start / Pause / Stop panel. No automations are in it yet; this is the base they will plug into.

## Windows

**Main window** (`/automator`): tabs for Dashboard, Settings and About. Each tab lays out its content in panes
that sit side by side when the window is wide enough and wrap onto more rows when it isn't. A pane, or the whole
tab, gets a scroll bar only when its content doesn't fit. The title bar button shows or hides the floating window.

- **Dashboard**: current state, elapsed time, Start / Pause / Stop, and an activity log.
- **Settings**: *Show floating window*, *Lock position*, chat messages on start / pause / stop.
- **About**: version and commands.

**Floating window**: state, elapsed time, the current step and Start / Pause (Resume) / Stop. The cog opens the
main window. The close button hides it and unticks *Show floating window*; tick it again in Settings or use
`/automator float`.

## Commands

| Command | What it does |
| --- | --- |
| `/automator` | open or close the main window |
| `/automator float` | show or hide the floating window |
| `/automator settings` | open the Settings tab |
| `/automator start` | start (or resume when paused) |
| `/automator pause` | pause, or resume when paused |
| `/automator stop` | stop |

## Layout of the code

| Path | What's there |
| --- | --- |
| `Core/AutomationController.cs` | Start / Pause / Resume / Stop, elapsed time, ticks the selected automation every frame |
| `Core/IAutomation.cs` | what an automation implements: `OnStart`, `Tick`, `OnPause`, `OnResume`, `OnStop`, `Status` |
| `Core/ActivityLog.cs` | capped log shown on the Dashboard |
| `UI/Theme.cs` | colours and style (dark slate with a teal accent), pushed around Automator's windows only |
| `UI/Layout.cs` | `Layout.Panes` (responsive panes) and `Layout.ScrollRegion` |
| `UI/Widgets.cs` | section headers, accent / danger / icon buttons, status dot, key-value rows |
| `Windows/MainWindow.cs`, `Windows/Tabs/*` | the main window; add a tab by implementing `ITab` and adding it to the list |
| `Windows/FloatingWindow.cs` | the floating panel |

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

![Automator: less manual, more Eorzea](Automator/images/banner.jpeg)

# Automator

Dalamud plugin (API 15) that chains plugins and its own actions into one long-running routine. A sequence of
steps, loops and If blocks (gather, craft, turn in collectables, Grand Company delivery, buy, sell, withdraw gil,
entrust to retainers, SomethingNeedDoing macros, waits) runs top to bottom, over and over, until stopped. It needs Lifestream and MappingTheRealm
(or the obsolete vnavmesh, still accepted in its place) to travel; GatherBuddy Reborn, Artisan, AutoRetainer and SomethingNeedDoing are needed only by the actions that use
them. It has a tabbed main window that minimizes to a small floating Start / Pause / Stop panel.

## Install

1. In game, open `/xlsettings` → **Experimental** → **Custom Plugin Repositories**.
2. Paste this URL into an empty row and click **+**:

   ```
   https://raw.githubusercontent.com/darkendvoid/DalamudPlugins/main/repo.json
   ```

3. Make sure its **Enabled** box is ticked, then click **Save and Close**.
4. Open `/xlplugins`, search for **Automator** and click **Install**.
5. Open it with `/automator`. On its **Plugins** tab, install **Lifestream** and **MappingTheRealm** (both required), plus the
   plugins for the actions you want: GatherBuddy Reborn (Gather), Artisan (Craft), AutoRetainer (Grand Company
   Turn-in, Entrust to Retainers, retainer hand-over) and SomethingNeedDoing (macros). Automator asks before adding another plugin's
   repository to Dalamud.
6. The **About** tab has a getting-started guide.

Updates arrive through `/xlplugins` like any other plugin. Releases and changelogs:
[github.com/darkendvoid/automator/releases](https://github.com/darkendvoid/automator/releases).

## Windows

**Main window** (`/automator`): tabs for Dashboard, Automate, Sell, Buy, Settings, Plugins and About, with an **Enabled** switch in
the top right. Each tab lays out its content in panes
that sit side by side when the window is wide enough and wrap onto more rows when it isn't. A pane, or the whole
tab, gets a scroll bar only when its content doesn't fit. The title bar's minimize button swaps it for the floating
window. Open, closed or minimized, it comes back the way it was left when the plugin loads.

- **Enabled switch**: the master on/off. Off stops any run, unhooks every game and Dalamud listener (the framework
  update, the plugin-change event), hides the floating window, blocks Start / Pause / Stop and installs, and
  greys out the tabs. On hooks everything up again. It is remembered between sessions; `/automator on` and
  `/automator off` do the same.
- **Dashboard**: current state, elapsed time, Start / Pause / Stop, a picker for the **Sequence** (a saved
  sequence; choosing one loads it onto the Automate tab, asking first if that has unsaved changes; locked while
  running), the run's figures, and an activity log. **This run** (or *Last run*, kept until the next Start)
  counts: finished passes of each sequence (a round, or a turn between Run Sequence switches; how many had a step
  end with a warning, and the one under way as "+ running"), gil (NPC sales through retainers, spent, withdrawn from retainers, and a green or red Total), scrips
  and seals spent and earned, collectables turned in, items listed on the market (hover for listings and their
  value at the asking price), items bought, vendor sales, the crafting and gathering lists finished and the SomethingNeedDoing scripts run. The
  Activity log follows new lines while scrolled to the bottom and stays put while scrolled up; **Clear** sits in
  its title row.
- **Automate**: build a sequence of steps, loops and If blocks by drag and drop (see below). **Start** runs it.
- **Sell**: the Sell lists (see below), and **Sell now** to run the one in use once.
- **Buy**: the Buy lists, items kept topped up from NPC vendors and the market board (see below), and **Buy now**.
- **Settings**, in three panes:
  - *General*: *Chat messages on start, pause and stop*, *Clear Activity on Start* (empties the Activity log
    when you press Start or use `/automator start`; not on a Run Sequence hand-over or a one-off Sell / Buy run),
    *Log out on error*, *At the scrip cap, keep collectables
    and carry on*, *Collectable turn-in location* (Nearest, or a named appraiser; also where scrips are spent), *Debug Logging* (also write the Activity stream to the Dalamud log, marked `[Activity]`, plus `[Debug]` detail: versions, other plugins and settings at each start, each step's start, end, result and time, status changes, and problems talking to other plugins; turn it on when reporting a problem and send `dalamud.log`), *Add to Sell / Buy list in item right-click menus* (see below),
    *Wait for timed nodes up to* (minutes, for Gather), *Teleport Prior To Crafting* (a checkbox and where to: FC
    Workshop, FC House or *Custom Location*: a spot recorded with *Record current location*, shown as its zone and
    map coordinates, with a *Mount* drop-down of the character's mounts, Mount Roulette by default), and under a *Floating window* heading, *Lock position*.
  - *Retainers*: *Enable AutoRetainer integration* (see below) with its live status; *Retainer Location For
    Buy/Sell* (where Sell, Withdraw Gil and Entrust to Retainers find a summoning bell: FC Workshop, FC House, or a major city:
    Limsa Lominsa, Gridania, Ul'dah, Ishgard, Kugane, the Crystarium, Old Sharlayan, Radz-at-Han, Tuliyollal or Solution Nine; FC House is `/li ws`, then out through the workshop exit into the house; a city
    is the summoning bell there (by the market boards, in most) with the best route from an attuned aetheryte or
    aethernet shard, and the trip ends with the retainer list open) and *Gil to leave on each retainer* (for Withdraw Gil).
  - *Market board*: the city (Limsa Lominsa, Gridania, Ul'dah, Ishgard, Kugane, the Crystarium, Old Sharlayan or
    Tuliyollal: the major cities with a market board), *Home world only* or *Cheapest world in my data
    center*, *Only travel to save at least* (gil) and, for rows with no max price, the multiple of the Universalis
    average to pay up to.
- **Plugins**: AutoRetainer, GatherBuddy Reborn, Artisan, MappingTheRealm, Lifestream and SomethingNeedDoing as cards.
  **MappingTheRealm and Lifestream are required**: Automator's own travel and walking to NPCs use them. vnavmesh is
  obsolete but still accepted in MappingTheRealm's place (when both are loaded, MappingTheRealm is used). While a
  requirement isn't installed and enabled, a red **Critical Plugins Are Missing** bar shows under the window header (click it for the
  Plugins tab), every tab but Plugins and About is locked, and nothing can start (Start is greyed out, and
  `/automator start` says why in the Activity log). The others are needed only by the actions that use them:
  GatherBuddy Reborn for Gather, Artisan for Craft, AutoRetainer for Grand Company Turn-in, Entrust to Retainers and the
  retainer/deployable hand-over, SomethingNeedDoing for Run SomethingNeedDoing Script. Selling, withdrawing gil and
  buying (gil, seals, scrips, the market board) are Automator's own and don't need AutoRetainer. The name button is **green** when the
  plugin is installed and loaded (click it to open that plugin's window) and **orange** when it isn't, with a
  separate **Install** button under it (or *Enable in /xlplugins* when it is installed but switched off).
  **Install All Missing** installs every plugin on the list that isn't installed, one after another (one install
  runs at a time, so the single Install buttons wait while one is going). Before adding a custom repository to
  Dalamud or switching one on, it asks first. Only versions Dalamud itself would offer (this API level and game
  version) are installed. **Refresh** checks again what's installed and loaded.
- **About**: a guide to how Automator works and how to set it up (collapsible sections), with the version and commands.

**Floating window**: what the main window minimizes to: state, elapsed time, the current status and Start / Pause
(Resume) / Stop. Its restore button, `/automator` and the plugin installer's open and settings buttons bring the full
window back. Its close button closes it without bringing the main window back. It is hidden while Automator is
disabled and comes back when it's enabled again.

## Commands

| Command | What it does |
| --- | --- |
| `/automator` | open or close the main window (brings it back if minimized) |
| `/automator start` | start (or resume when paused) |
| `/automator pause` | pause, or resume when paused |
| `/automator stop` | stop |
| `/automator on` | enable Automator |
| `/automator off` | disable Automator |

## IPC for other plugins

Other plugins can watch and control Automator through Dalamud IPC. Every call starts with `Automator.`.
`GetStatus` and `GetCurrentStep` pass on the Dashboard's own text as it is, which can name retainers, items and lists.

| Name | Type | What it gives or does |
| --- | --- | --- |
| `Automator.ApiVersion` | `int` | `1`; goes up only when a call below is removed or changes shape |
| `Automator.IsEnabled` | `bool` | whether Automator is switched on |
| `Automator.GetState` | `string` | `Idle`, `Running`, `Pausing` (paused, still closing windows) or `Paused` |
| `Automator.GetStatus` | `string` | the status line the Dashboard shows, e.g. "Moving to the summoning bell" |
| `Automator.GetCurrentStep` | `string` | the step running now, e.g. `Gather: Maple Logs`; empty when idle or between steps |
| `Automator.GetRunName` | `string` | what's running, e.g. `Sequence "Daily"` (`Sell (once)` for the Sell tab's Sell now); empty when idle |
| `Automator.GetRound` | `int` | which round of the sequence the run is on (starting again at 1 after Run Sequence); `0` when idle |
| `Automator.Start` | `bool` | like `/automator start`: starts the sequence, or resumes a paused run; true when a run is going (running or paused) afterwards |
| `Automator.Pause` | `bool` | pauses; true when paused (or pausing) afterwards |
| `Automator.Resume` | `bool` | resumes; true when running afterwards |
| `Automator.Stop` | `bool` | stops; true when idle afterwards |
| `Automator.StateChanged` | event `(string state, string reason)` | sent after every start, pause, resume and stop, with the new state and why |

Start, Pause, Resume and Stop run on the game thread. When called from another thread they wait for the next
framework update, for up to 5 seconds (then they return false). Start returns false while Automator is switched off,
or when it can't start: a required plugin is missing, or the sequence fails its pre-start checks (the Activity log
says why, and StateChanged reports `Idle`). While Automator itself has paused the run for AutoRetainer, Pause
returns true (it is paused) and Resume returns false; the run resumes when AutoRetainer is done.

A pause (from another plugin, the Pause button or `/automator pause`) first frees the character from whatever the
paused step left open. At a gathering node, GatherBuddy Reborn finishes the node first (up to a minute) and auto-gather
goes off once the character is off it. Then the crafting log closes once the craft going on has ended, a gathering
window once no gathering action is going (answering "Abandon the gathering node?"), a materia extraction window, the retainer windows (leaving the summoning bell), and a vendor's,
shop's or the market board's windows, menus and conversation (any Yes / No prompt there gets No). Until then GetState says `Pausing` and the status reads "Pausing: …"; StateChanged sends
`Paused` once they're closed, so a plugin waiting for it finds the character free. It gives up after 2 minutes and
reports the pause anyway, with a warning in the Activity log.

StateChanged is sent on the framework update after the change, so a listener that starts a run when it hears `Idle`
does so after Automator has finished stopping. Besides Start, Pause, Resume and Stop it also reports the AutoRetainer
pause (`Paused`, "Paused: Waiting for AutoRetainer (… ready)") and its end, switching Automator off ("Stopped: Automator
disabled") and the plugin unloading. A Stop over IPC shows in the Activity log as "Stopped by another plugin".

```csharp
private readonly ICallGateSubscriber<string> state;
private readonly ICallGateSubscriber<bool> stop;
private readonly ICallGateSubscriber<string, string, object> changed;

// In the constructor:
state = pluginInterface.GetIpcSubscriber<string>("Automator.GetState");
stop = pluginInterface.GetIpcSubscriber<bool>("Automator.Stop");
changed = pluginInterface.GetIpcSubscriber<string, string, object>("Automator.StateChanged");
changed.Subscribe(OnAutomatorChanged);
if (state.InvokeFunc() != "Idle") stop.InvokeFunc();

private void OnAutomatorChanged(string s, string why) => log.Information($"Automator is now {s}: {why}");

// In Dispose:
changed.Unsubscribe(OnAutomatorChanged);
```

## Layout of the code

| Path | What's there |
| --- | --- |
| `Core/DebugLog.cs` | `[Debug]` lines written only with Debug Logging on (repeating ones throttled), and the game-state line written whenever a run stops with an error |
| `Core/Lists/ItemContextMenu.cs` | *Add to Sell / Buy list* in the game's item right-click menus: which item (inventory slot, the window's agent, or the hovered item) and adding it |
| `Core/ISwitchable.cs` | what the Enabled switch drives: `Enable()` hooks a part up, `Disable()` stops it and removes its handlers |
| `Core/AutomationController.cs` | Start / Pause / Resume / Stop (Start refused while required plugins are missing), holds for the AutoRetainer hand-over, the activity log and elapsed time; ticks the sequence runner every frame |
| `Core/IAutomation.cs` | what the controller runs (the sequence runner): `Name`, `OnStart`, `Tick`, `OnPause`, `OnResume`, `OnStop`, `Status` |
| `Core/ActivityLog.cs` | capped log shown on the Dashboard |
| `Core/RunStats.cs` | the run's figures on the Dashboard, recorded by the steps as they go; cleared on Start |
| `Core/Dependencies/PluginDependency.cs` | the plugins on the Plugins tab: internal name, display name, repository URL, required or not |
| `Core/Dependencies/DependencyService.cs` | installed / loaded detection from `IDalamudPluginInterface.InstalledPlugins`, refreshed on `ActivePluginsChanged` |
| `Core/Dependencies/DalamudInstaller.cs` | installs through Dalamud's own plugin manager (see below) |
| `Integrations/AutoRetainer/AutoRetainerIpc.cs` | AutoRetainer's IPC calls through Dalamud call gates |
| `Integrations/AutoRetainer/AutoRetainerIntegration.cs` | the pause, hand over, wait, resume flow |
| `Core/Sequencing/Run/GcTurnInStepRun.cs` | Grand Company Turn-in: asks AutoRetainer to deliver and waits for it |
| `Core/Sequencing/Run/WorkshopStationRun.cs`, `WorkshopTurnInStepRun.cs`, `WorkshopStartStepRun.cs` | the two FC workshop steps: getting to the fabrication station, the hand-in loop, starting a project from the company crafting log |
| `Core/Workshop/WorkshopScreens.cs`, `WorkshopStrings.cs`, `WorkshopProjects.cs` | the station's windows and callbacks, its menu and prompt texts from the game data, the list of projects |
| `Core/Workshop/StackPrep.cs` | merging stacks and lowering high quality so one stack holds a hand-in step |
| `Core/Sequencing/Run/CollectableTurnInStepRun.cs` | Turn In Gathered / Crafted Collectables: the appraiser, each hand-in, spending scrips before the cap |
| `Core/Sequencing/Run/VisitNpcRun.cs` | to an NPC at a known spot (teleport, aethernet, walk) and into their window |
| `Core/Collectables/CollectableScreens.cs` | the collectable appraiser's window (job tabs, the list, Trade) and the collectables in the bags |
| `Plugin.cs`, `Configuration.cs` | the plugin entry point (services, windows, the command) and the saved settings |
| `Core/Sequencing/SequenceNode.cs` | the sequence model: Repeat and While loops and If blocks (their blocks and any Else) and steps, and their conditions |
| `Core/Sequencing/Run/IStepRun.cs` | what a running step implements: `Start`, `Tick`, `Pause`, `Resume`, `Stop`, `Status`, `Message` |
| `Core/Sequencing/StepCatalog.cs` | the actions offered in the Actions column, and the plugins each needs |
| `Core/GameData/ItemCatalog.cs` | item names from the game data, for item pickers |
| `Core/Sequencing/SequenceLibrary.cs` | saving and loading sequences as JSON files |
| `Core/Sequencing/Run/SequenceRunner.cs` | runs the sequence: walks blocks and loops, checks While and If conditions, waits for the character between steps |
| `Core/Sequencing/Run/GatherStepRun.cs`, `CraftStepRun.cs` | one step each: hand the character to GatherBuddy Reborn / Artisan and watch it finish |
| `Core/GameData/GameState.cs`, `PlayerReadiness.cs` | gil, seals and item counts; whether the character is free |
| `Core/Dependencies/PluginInstances.cs` | finds another plugin's main object, for things it has no IPC for |
| `Windows/Tabs/AutomateTab.cs`, `Windows/Automate/*` | the Automate tab: the block types and Actions columns, block editor, drag and drop |
| `Integrations/GatherBuddy/GatherListSource.cs` | reads GatherBuddy Reborn's gather lists (names, items, quantities) from its saved file |
| `Integrations/GatherBuddy/GatherBuddyFiles.cs` | parses what GatherBuddy Reborn saves (lists and materia setting, before and since 7.5.8.27) |
| `Integrations/GatherBuddy/GatherBuddyIpc.cs` | auto-gather on / off / status over IPC; switching its lists on and off; when a timed item is next up |
| `Core/GameData/HandOverPrep.cs` | frees the character after a pause or before an AutoRetainer hand-over: crafting and gathering windows, the retainer bell, a vendor or the market board |
| `Core/GameData/GameWindows.cs` | closes the crafting log, gathering and materia extraction windows (and the "quit gathering?" prompt); a gathering window only once no gathering action is going and it has settled |
| `Core/GameData/GatheringExit.cs` | after a run stops at a gathering node, closes the gathering window properly by itself |
| `Core/GameData/GamePrompts.cs` | the game's Yes / No prompts Automator answers Yes to (log out, abandon a node, selling warnings), from the Addon sheet |
| `Core/GameData/Materia.cs` | materia extraction: gear at full spiritbond, the extraction windows |
| `Core/GameData/Logout.cs` | logs out: stop moving, close windows, `/logout`, confirm |
| `Integrations/Navigation/NavigationIpc.cs` | MappingTheRealm (or vnavmesh): walk close to a point, is it moving, stop |
| `Core/GameData/GameUi.cs` | driving game windows: find, fire callbacks, click buttons, advance dialogue, read menus |
| `Core/Selling/*` | the Sell list model; retainer texts from game data, bag and retainer reading, leaving the bell |
| `Core/Sequencing/Run/SellStepRun.cs` | the Sell step |
| `Core/Sequencing/Run/WithdrawGilStepRun.cs` | the Withdraw Gil step |
| `Core/Sequencing/Run/EntrustStepRun.cs`, `Integrations/AutoRetainer/AutoRetainerEntrust.cs` | the Entrust to Retainers step; AutoRetainer's entrust plans and entrust task, read through reflection (it has no IPC for them) |
| `Core/Sequencing/Run/WaitStepRun.cs` | the Wait step |
| `Core/Lists/NamedLists.cs`, `UI/ListBar.cs` | the named Buy and Sell lists, which one is in use; the bar above them (pick, New, Duplicate, Rename, Delete) |
| `Windows/Tabs/SellTab.cs`, `UI/ItemPicker.cs` | the Sell tab; the searchable item picker it shares with While and If conditions and the Buy tab |
| `Core/Buying/VendorCatalog.cs` | what NPCs sell for gil, seals and scrips, who sells it, where they stand; collectable appraisers, market boards and summoning bells; every zone's aetherytes and shards (game data) |
| `Core/Buying/Deals.cs` | which currency a Buy row pays in, given its vendor, and the price |
| `Core/Buying/Currencies.cs` | scrips (and their cap), seals, Grand Company and rank, read from the game |
| `Core/Buying/Appraisers.cs` | whether a collectable appraiser is unlocked and reachable for this character |
| `Core/Buying/VendorRoutes.cs` | the nearest attuned aetheryte or shard to a vendor, and the trips there |
| `Core/Buying/ScripSearch.cs` | finds an item in the scrip exchange window by category and shop name, looking through the others when it isn't where expected |
| `Core/Buying/ShopScreens.cs` | the Buy row model; NPC menus, the Shop window, the Grand Company and scrip exchanges, bags and gil; leaving a vendor |
| `Core/Sequencing/Run/BuyStepRun.cs`, `Windows/Tabs/BuyTab.cs` | the Buy step; the Buy tab |
| `Core/Sequencing/Run/MarketStepRun.cs` | Buy's market board rows: prices, the world plan, world changes, buying listings |
| `Core/Market/MarketScreens.cs`, `Core/Market/Universalis.cs`, `Core/GameData/Cities.cs` | the market board's windows; Universalis prices; the major cities (their board and bell zone, world-change gateway) |
| `Core/Market/MarketMath.cs` | which listings to buy: the least gil in total for the amount, or bulk up to Max stack |
| `Core/Sequencing/Run/LeaveWorkshopRun.cs` | from the FC workshop into the house, through the workshop exit |
| `Core/Sequencing/Run/EnterWorkshopRun.cs` | from the FC house into the workshop, through the entrance to additional chambers |
| `Core/Sequencing/Run/FallbackRun.cs` | one run, and another when it fails |
| `Core/GameData/CustomLocation.cs` | the Custom Location: the recorded spot, its zone and map coordinates |
| `Core/Sequencing/Run/CustomLocationRun.cs` | getting to the Custom Location: teleport, then mount and fly or ride to the spot |
| `Integrations/Ipc/AutomatorIpc.cs` | Automator's own IPC for other plugins: state, current step, start / pause / resume / stop |
| `Integrations/Lifestream/LifestreamIpc.cs` | Lifestream's travel commands, busy state and abort |
| `Integrations/SomethingNeedDoing/SndIpc.cs` | SomethingNeedDoing: its macros (live, or from its saved settings), `/snd` run / pause / resume / stop, one macro's state |
| `Core/Sequencing/Run/SndStepRun.cs` | the Run SomethingNeedDoing Script step: starts the macro and waits for it to end |
| `Core/Sequencing/Run/GatedStep.cs`, `PlaceRun.cs` | holds a step's Start and Resume until the character is free; checks it's where the step needs it and travels there if not |
| `Core/Sequencing/Run/TravelStepRun.cs`, `ChainRun.cs`, `LazyRun.cs` | travel with Lifestream (before crafting, to a bell, to a world) with retries and the World Visit queue; running parts of a step one after another; a part made only when it starts |
| `Integrations/Artisan/ArtisanIpc.cs` | Artisan's crafting lists over IPC: list them, start, pause, watch, cancel |
| `Integrations/Artisan/ArtisanSettings.cs`, `ArtisanConsumables.cs`, `ArtisanListProducts.cs` | Artisan's saved settings (each list's recipes and quantities, their food, potions and manuals); which of those the character lacks; what each list is for and how many it should make |
| `Integrations/GatherBuddy/GatherBuddySettings.cs` | GatherBuddy Reborn's settings Gather needs (materia extraction): its `Config.Get` IPC, else its saved file |
| `Core/GameData/Landing.cs`, `Core/GameData/WorldTravel.cs` | landing the mount before an AutoRetainer hand-over; whether the character is in the World Visit queue |
| `UI/Theme.cs` | colours and style (dark slate with a teal accent), pushed around Automator's windows only |
| `UI/Layout.cs` | `Layout.Panes` (responsive panes) and `Layout.ScrollRegion` |
| `UI/Widgets.cs` | section headers, accent / danger / icon buttons, status dot, key-value rows |
| `UI/RowReorder.cs` | dragging Buy and Sell rows by their grip to reorder them |
| `Windows/ControlButtons.cs` | the Start / Pause / Stop buttons shared by the Dashboard and the floating window |
| `Windows/MainWindow.cs`, `Windows/Tabs/*` | the main window; add a tab by implementing `ITab` and adding it to the list |
| `Windows/FloatingWindow.cs` | the floating panel the main window minimizes to |

## Automate tab

Three columns:

| Left (narrow) | Middle | Right |
| --- | --- | --- |
| Block types: **Repeat**, **While** and **If** | The sequence: blocks run top to bottom, then start again, until stopped | Actions: Gather, Craft; Turn In Gathered Collectables, Turn In Crafted Collectables, Grand Company Turn-in; Start Workshop Project, Workshop Turn-in; Sell, Buy, Withdraw Gil, Entrust to Retainers; Run Sequence, Run SomethingNeedDoing Script, Wait, Stop, Log Out |

- An action is what a step does; dragged into the sequence, it becomes a step. An action whose plugin isn't
  installed and enabled is greyed out in the Actions column and can't be added; hovering it says which ("Missing
  Artisan Plugin"). A step already in the sequence says the same under it. (Lifestream and MappingTheRealm aren't listed
  per action: without them nothing can be used at all.)
- Drag a block or an action into the sequence, into the gaps between blocks or into a loop, an If block or its Else. Clicking a block
  type, or double-clicking an action, adds it at the end.
- Loops (green) nest. Their bottom line says how long they go on:
  - **Repeat** `[N −+] times`;
  - **While** `[Gil | Company Seals | Item Count | Scrips | Gatherable Now | Ventures] [> >= < <= == !=] [value −+]`. Item Count adds a searchable
    picker of every item in the game; Scrips adds a picker of the scrips collectables pay in (purple and orange,
    crafters' and gatherers', from game data). **Gatherable Now** adds a GatherBuddy Reborn gather list picker and
    counts the items still needed on that list that can be gathered right now: timed nodes and fish that are down
    (asked of GatherBuddy Reborn, as the Gather step does) don't count, so `Gatherable Now > 0` means "there's
    something to gather". **Ventures** counts the Venture tokens retainers spend (`While Ventures > 50` keeps going
    while there are some to spare; `If Ventures < 100` can run a Grand Company Turn-in to buy more with seals). The
    +/− steps suit the amount (1,000 gil, 100 seals, 50 scrips, 10 ventures, 1 item; Ctrl for bigger steps).
- **If** blocks (pink) aren't loops: `If [condition] [> >= < <= == !=] [value −+]` checks once when the sequence
  gets to it, runs what's inside once if it holds, and skips it otherwise (the Activity log says which). Same
  conditions and pickers as While; If blocks nest with loops either way. **+ Else** under the condition adds an
  **Else** section: blocks that run instead when the condition is false (`If Gatherable now on Timed nodes > 0
  { Gather } Else { Craft }`). Remove Else takes it away (Ctrl+click when it has blocks in it).
- Steps (blue) carry their choice: **Gather** picks a GatherBuddy Reborn auto-gather list (read from its
  `auto_gather_lists.json`, since it has no IPC for them; if that can't be read, the block says so), **Craft** picks an Artisan crafting list
  (`Artisan.GetLists` IPC), **Sell** and **Buy** pick one of the Sell or Buy tab's lists, and the two Collectable
  Turn-in steps pick the Buy list they spend scrips with near the cap, **Run Sequence** picks a saved sequence, **Run
  SomethingNeedDoing Script** a SomethingNeedDoing macro, and **Wait** a number of seconds. A new Sell, Buy or Turn In … Collectables step starts on the list
  its tab is on; *The Sell/Buy tab's list* instead follows whatever the tab is on when the step runs (what
  sequences from before 0.18 use). Each step logs which list it's using; a deleted list stops the run from starting.
- Drag a block by its header to move it, anywhere: into or out of a loop, or from one loop to another. Drop it
  between blocks, on a step (before it over its top half, after it over its bottom half), or on a loop or If block (before
  it over its header row, otherwise into it at the end; it's outlined). Drop it on the Actions column to
  remove it. Each block has duplicate
  and remove buttons. Ctrl+click *Clear* empties the sequence.

The toolbar saves and loads sequences: a dropdown of saved ones, **New**, **Save**, **Save As**, **Duplicate** (save what's
on screen as a new sequence named "… (copy)" and switch to it; the original keeps what was last saved), and **Delete**
(Ctrl+click; the file goes, but the sequence stays on screen, unsaved, until you load or start another). Each is a JSON file in `pluginConfigs/Automator/sequences/`. Changes not yet saved are flagged, and
loading another sequence or starting a new one asks first. The sequence on screen is kept between sessions
whether it was saved or not.

### Running a sequence

**Start** (Dashboard, floating window or `/automator start`) runs the sequence on the Automate tab: blocks top to
bottom, each loop as its footer says, then the whole sequence again, until **Stop**. While it runs the Automate tab
is locked; the running step has a teal outline and each loop shows which pass it's on. The Dashboard log says what
happened at each step and each loop check.

Before starting it checks that Lifestream and MappingTheRealm (or vnavmesh) are loaded, then the whole sequence, and refuses to start,
listing what's wrong: a Gather or Craft step with no list, a Sell, Buy or Collectable Turn-in step whose list was
deleted (or an empty Sell or Buy list), a Run Sequence step whose sequence isn't saved any more, a Run
SomethingNeedDoing Script step with no macro (or one deleted in SND), a While loop or If block with no item, scrip or gather list
chosen (or a gather list no longer in GatherBuddy Reborn, or gather lists that can't be read), a Grand Company Turn-in for a character in no Grand Company, the game data still loading, and any plugin a
step needs that isn't loaded (GatherBuddy Reborn for Gather, Artisan for Craft, AutoRetainer for Grand Company
Turn-in and Entrust to Retainers, SomethingNeedDoing for Run SomethingNeedDoing Script). A Free Company with no house stops the run. Between steps, before an AutoRetainer handover and before each trip with Lifestream, a crafting log, gathering
window or materia extraction window left open is closed. A trip Lifestream refused is tried again 3 seconds later
(3 tries in all). The game's crafting / gathering state decides whether one is really open; a window that ignores its close
button 3 times is closed directly, and closing gives up after 8 seconds (logging the game's condition flags and the
windows shown); the wait between steps gives up after 60 seconds and logs what it was waiting on.
Between steps it waits until the character is free (out of the gathering or crafting window, not casting or
moving). Mounted, or hovering still in the air, counts as free: steps start from there (only the AutoRetainer
hand-over needs the character on the ground, and lands it first). A loading screen, cutscene, cast or World Visit
queue is waited out however long, and the minute starts after it.

### Where each step needs to be

Another plugin (or you) can move the character while a run is paused, or between steps, so nothing is assumed from
before:

- **Before a step starts, and on every Resume**, it waits until the character is free: loaded, not changing areas,
  in a cutscene, casting or in the World Visit queue, and also not in a duty, in combat or knocked out. A Gather,
  Run SomethingNeedDoing Script or Wait step (and Craft with *Teleport Prior To Crafting* off) runs wherever the
  character is, so duties and combat don't hold it. A cutscene doesn't hold the two workshop steps while the character
  is in the FC workshop: they skip it themselves. While Lifestream is still travelling, the other steps give it up
  to 60 seconds. The log says what a step is waiting for, and warns once after 5 minutes.
- **A step that needs a place** (the retainer bell for Sell, Withdraw Gil and Entrust to Retainers, the FC workshop
  for the workshop steps, the crafting spot for Craft, the FC house for Buy from its staff) then checks the
  character is there, and travels only when it isn't: in the FC workshop or house; off the mount and within 4 yalms
  of the Custom Location across the ground and 10 up or down (getting off drops the character); for a city's bell, with the retainer list open or in that city's zone with a summoning
  bell within 30 yalms. A trip that ends somewhere else is made once more, then the run stops with an error naming
  the place needed, where the character is and why. Each decision is in the log.
- Buy, Turn In Collectables and the market board work out their route from wherever the character is, afresh on
  every Resume.

| Step | What it does | Done when |
| --- | --- | --- |
| **Gather** | Switches on only the chosen list in GatherBuddy Reborn (the others go off for the duration and are put back afterwards) and turns auto-gather on. The game can leave the character stuck gathering with no gathering window (it can't move, teleport or log out). Automator treats it as stuck after 20 seconds with no window and no action, or 2 minutes gathering nothing on the list. It turns auto-gather off, closes any gathering window, uses the node again, and as a last resort ends the node's gathering event directly. Once it has cleared, it travels to the *Teleport Prior To Crafting* destination before gathering again. If the character gets stuck again after that, it is cleared and taken away once more, and the run stops with "Restart the game". This has only been fixed by restarting the game; a notification and a chat error say so | the inventory holds every quantity on the list (NQ + HQ, as GatherBuddy Reborn counts); each item that reaches its quantity is logged with how many are in the bags once the character has left the node it came from (a node of collectables gives several, so "9/1", not "1/1"). Auto-gather then stays on until the character leaves the gathering window (up to 60 seconds), so the node in hand is finished, and, when equipped gear is at 100% spiritbond and GatherBuddy Reborn's *Enable materia extraction* is on (or its extraction window is open), until the materia has been extracted (up to 60 seconds more). When everything still needed is on timed nodes or fish that are down, it asks GatherBuddy Reborn when the next comes up and waits for it (the status shows which and when), as long as that's within the Settings tab's *Wait for timed nodes up to* (90 minutes by default; an Eorzean day is 70). It moves on, with a warning, if auto-gather is turned off, if the next window is further off than that, if a timed item's window opens and closes while GatherBuddy Reborn waits without gathering it (perception, a folklore book), if an item has been up 10 minutes while GatherBuddy Reborn has had nothing to gather for 15, or if it has had nothing to gather for 15 minutes with nothing timed due. Closing windows between steps, before travel, before the AutoRetainer hand-over and before logging out clears a stuck gathering state the same way (see the first column) |
| **Turn In Gathered Collectables** / **Turn In Crafted Collectables** | Hands the collectables in the bags (gathered: Miner, Botanist, Fisher; crafted: the eight crafters) to the collectable appraiser picked in Settings (*Collectable turn-in location*; when that one isn't unlocked or reachable, or it's set to Nearest, the one this character has unlocked (*Inscrutable Tastes*, and later quests for Idyllshire, Rhalgr's Reach, Eulmore, Radz-at-Han and Solution Nine) that's closest to an attuned aetheryte, or one in the zone you're in). Travels and walks there like Buy, opens the appraiser's window, then for each collectable picks its job tab and the item and trades it, logging the scrips it earned. Collectables below the appraiser's lowest collectability stay in the bags (logged at the start). Before a hand-in that would take a scrip over its cap (or when the appraiser warns that it would), it answers No, leaves, runs the rows of the step's Buy list priced in that scrip at a scrip exchange, and comes back. If there are no such rows, or buying them didn't make room, it keeps those collectables, turns in the rest and ends with a warning (Settings: *At the scrip cap, keep collectables and carry on*, on by default; off, it stops with an error). Either way no scrips are lost | No collectables of its kind the appraiser takes are left in the bags. The summary gives the scrips earned |
| **Grand Company Turn-in** | Sends `/autoretainer deliver` (when AutoRetainer is already busy, retainers say, it first waits for that to finish, up to 30 minutes): AutoRetainer travels to your Grand Company with Lifestream (`/li gc`), spends seals at the quartermaster by its exchange plan and hands in Expert Delivery items at the personnel officer, repeating until nothing is left. Needs AutoRetainer, a Grand Company, and the character's GC delivery mode in AutoRetainer not *Disabled*. Pause and Stop call `AutoRetainer.PluginState.AbortAllTasks`, stop Lifestream and any walking and close the delivery windows; Resume asks again | AutoRetainer (`PluginState.IsBusy`) has been idle for 5 seconds. Fails if it hasn't started within 20 seconds (it says why in chat), or after 30 minutes |
| **Craft** | With *Teleport Prior To Crafting* on (Settings → General), first travels with Lifestream and waits until the character has arrived (checked at the start and again on every Resume, see [Where each step needs to be](#where-each-step-needs-to-be); FC Workshop: `/li ws` through `Lifestream.ExecuteCommand`; skipped when already in a workshop; when already inside the FC house, after buying from its staff say, it walks to the *entrance to additional chambers* and picks *Move to the company workshop* instead, falling back to `/li ws` if that fails; Custom Location: teleports to the attuned aetheryte or aethernet shard nearest the recorded spot, unless already in its zone and no more than 100 yalms further from it than that aetheryte; when the spot is more than 30 yalms off in a zone that allows mounts, summons the chosen mount (Mount Roulette by default; walks if it can't be summoned); when the character can fly there (the zone's aether currents all attuned), jumps to take off and flies with MappingTheRealm (or vnavmesh), else rides or walks; gets off within 3 yalms of the spot. Recording is refused in duties, houses, housing districts and zones without an aetheryte). Before each try it closes crafting and gathering windows and stops movement (Lifestream abort, navigation stop). A try has failed only when the trip has gone completely quiet outside the workshop for 10 seconds (Lifestream idle, no navigation path, no zone change, the character still and not casting), since Lifestream reports itself idle for moments between its own tasks; when Lifestream says it's busy but the character has stood still for 15 seconds (not casting, loading, in a menu or on a path: stuck at the door, say), the try is cancelled rather than left to Lifestream's own timeout; or after 3 minutes. Waiting in the World Visit queue (the game's `WaitingToVisitOtherWorld` / `ReadyingVisitOtherWorld` conditions) is the trip going, not stuck: it isn't cancelled and doesn't count towards the 3 minutes, for up to 30 minutes. After 3 failed tries the run stops with an error. Then, with Artisan's *Abort if no food/potion* on, checks the list's food, potions and manuals (read from Artisan's saved settings, `Artisan.json`: each recipe's own, else Artisan's defaults, skipped for recipes far enough below the crafter's level): if one is neither up nor in the bags, the list isn't started and the step ends with a warning naming it, since Artisan would keep the list running without crafting those recipes. Otherwise starts the chosen Artisan list (`Artisan.StartListById`). It fails at once if Artisan's Endurance mode is on or Artisan is already running a list, and if the list hasn't started within 20 seconds (time paused doesn't count). When a list can't be cancelled (Artisan changed), it's left paused in Artisan and the log says so | Artisan has finished the list, and made what it's for. Artisan finishes a list the same way when it skipped recipes for want of materials (its own log says "Insufficient materials ... Moving on"), so the items the list is for (its recipes' results that no other recipe on it uses, each crafts × the recipe's yield; with Artisan's *Skip if enough*, the amount to have) are counted from Artisan's saved list before it starts and again after: none made of one is an error that stops the run, some made is a warning. If Artisan pauses the list on its own for 30 seconds (usually out of materials), the list is cancelled and the sequence moves on. The same when the list stays running but nothing happens for 90 seconds (no synthesis, repair or materia window, no crafting action, the character not moving), except that a list that hasn't crafted anything yet is first restarted, up to 2 times: Automator cancels it, empties Artisan's queue of pre-craft tasks (a task stuck retrying there holds a list up silently), closes the crafting log, waits for Artisan to settle (3 to 20 seconds) and starts the list again |
| **Start Workshop Project** | Starts the chosen free company workshop project (picked from a list grouped by type, in the game's order). Goes to the FC workshop with Lifestream (`/li ws`, or on foot from inside the house), walks to the fabrication station with MappingTheRealm and opens it. **It never touches a project already under way**: if the station offers contribute, advance, complete or *Discontinue project*, it ends with a warning naming that project and starts nothing. A finished product waiting at the station is collected first. Then it opens the company crafting log, selects the project's type and the project, and answers *Craft …?* with Yes. Nothing anywhere in Automator picks *Discontinue project* | The station shows the new project under way. Fails when the project isn't in the log (its draft isn't registered) or the game refuses |
| **Workshop Turn-in** | Same trip to the fabrication station, then hands in every material it can, one step at a time (confirming the high-quality and contribute prompts), advances each finished phase (skipping the cutscene), completes the construction and collects the finished product, all in one pass. **Stacks**: the station takes each step from a single stack. When no stack holds a step's count but the bags do in total, it merges stacks of the same quality first; only when neither normal nor high quality alone is enough does it lower high-quality items to normal quality, as few as possible (splitting a stack first when there's a free bag slot), and merge them into one stack. Example: 1 HQ + 2 NQ for a step of 3 → the HQ one is lowered and merged into a stack of 3. Only the main bags are touched | Nothing more can be handed in. The message says what was handed in, phases advanced, what was collected, and what's still missing (a warning). No project under way: done with a warning |

**Control steps**:

- **Run Sequence** picks a saved sequence: it loads it onto the Automate tab and runs it from the top, in place of
  the one running, so sequences can hand over to each other (A ends with *Run Sequence B*, B with *Run Sequence A*),
  or one can start itself over. The sequence it loads is checked like any other before it runs; a problem stops the
  run. A sequence with a Run Sequence step has to be saved before it starts, since loading another would lose its
  unsaved changes. Three switches in a row, each under 30 seconds after the one before, stop the run as spinning.
- **Run SomethingNeedDoing Script** picks a SomethingNeedDoing (SND) macro from a dropdown (folder/name, its
  description as a tooltip). It's kept by SND's macro id while the game runs, so a rename in SND follows it, and
  found by its name after a restart, since SND gives every macro a new id each time it loads (a macro renamed while
  the game was closed has to be picked again). It runs the macro
  as part of the sequence, for plugins Automator doesn't work with itself, and carries on once the macro ends.
  - **The macro needs its own exit conditions.** Automator waits for it to end however long that takes, with no
    time limit: a macro that loops forever keeps the sequence on this step forever (until you press Stop).
  - It starts the macro with SND's `/snd run "name"`, then watches that one macro's state in SND (running, paused,
    ended). If SND's state can't be read, it falls back to SND's IPC (`IsAnyMacroRunning`), which only says whether
    *any* macro is running.
  - If the macro is already running when the step starts, the step waits for it rather than start it twice.
  - If SND doesn't show the macro running within 15 seconds, the step ends with a warning and the run carries on.
    SND says why in chat, for example a plugin the macro needs isn't loaded. A macro that ends at once also shows
    up this way.
  - Pausing the run (or an AutoRetainer hand-over) pauses the macro with `/snd pause`, and Resume resumes it (once
    the character is free: not changing areas, in a cutscene or casting).
    Stopping the run stops it with `/snd stop`. A macro paused in SND itself keeps the step waiting until it's
    resumed there.
  - Scripts run to their end are counted on the Dashboard under *SND scripts run*.
- **Wait** `[N −+] seconds` (5 a click, Ctrl for 60; up to a day) waits that long, then carries on. Pausing the run
  pauses the countdown.
- **Stop** ends the run there, as the Stop button does (not an error, so *Log out on error* doesn't apply).
- **Log Out** ends the run and logs the character out (stop moving, close windows, `/logout`, confirm).

**Sell**, **Buy** and **Withdraw Gil** are described with their tabs below ([Sell tab](#sell-tab),
[Withdraw Gil](#withdraw-gil), [Buy tab](#buy-tab)).

An If block checks its condition once, when the sequence gets to it, and runs either its blocks or its Else. A While loop checks its condition before each pass (gil, the seals of your current Grand Company, the
chosen scrip's balance, the item's NQ + HQ count, or how many items still short on a gather list can be gathered
now). A loop pass in which no step ran ends the loop. A round of the sequence in which no step ran ends the run: as
**Finished** (not an error) when everything at the top of the sequence is a loop or If block and none of them ran a
step: every While false, every If false with no Else (the goal is met: `While Gil < 1,000,000 { … }`); as an error
when there are steps at the top and they were skipped. A loop
that keeps going round too fast is an error too: 3 passes in a row (or 3 rounds of the sequence) under 30
seconds each means its steps are finishing without doing anything. A pass in which a step finished normally
after 5 seconds or more (a Wait, a macro, a quick craft) did real work, so it isn't counted, however short. A
While loop whose value is the same at the end of 2 passes in a row as at their start is an error as well: the steps
inside aren't changing it (a craft short of materials, a Buy short of scrips). Gatherable Now is left out, since the
same count can mean different items as the clock moves.

**Errors** (a step that can't go on, the teleport failing 3 times, a spinning loop, an exception) stop the run
with an error in the log. A step that fails is stopped first, so whatever it had going (an AutoRetainer delivery, an
Artisan list, a trip, a macro) is stopped too. With *Log out on error* on, Automator then stops movement, closes crafting and
gathering windows, sends `/logout` and confirms it (only the game's own "Log out?" prompt is answered Yes;
closing a gathering window likewise only confirms "Abandon the gathering node?", and anything else gets No). Stopping it yourself, or a run refusing to start, doesn't
log out.

Pause turns auto-gather off (at a node, once GatherBuddy Reborn has finished it; Stop switches it off and then closes
the gathering window once no gathering action is going, since closing it mid-action leaves the game stuck in its
gathering state), or asks Artisan to stop (`Artisan.SetStopRequest`, which leaves the craft and pauses
the list); Resume turns them back on, once the character is free
([Where each step needs to be](#where-each-step-needs-to-be)). With *Teleport Prior To Crafting* on, Resume during a
Craft first goes back to that spot (Lifestream, or a walk into the workshop from the house; nothing when already
there), then resumes the list. Stop also cancels the Artisan list. Artisan has no IPC for cancelling, so this
sets its list state the way its own Cancel button does; GatherBuddy Reborn has no IPC for its lists, so they are
switched with its own `ToggleList` (which also checks bait and perception and saves). Both go through reflection
and fall back safely: if they can't be reached, Gather runs whichever lists are switched on, and a list Automator
couldn't cancel is left paused in Artisan.

## Sell tab

There can be several Sell lists. The bar on top picks the one the tab shows (and that *Sell now* and Sell steps set to
follow the tab use), and has **New**, **Duplicate** (a copy of the list in use, switched to), **Rename** and **Delete**
(Ctrl+click; the last list stays). Drag a row by its grip (⋮ on the left) to move it up or down. Lists are saved with the configuration as they're edited. The single Sell list
of earlier versions becomes the first, "Sell list".

Lists can be changed while a run is going: rows added, edited, removed or moved, and lists made, renamed or switched. A step
takes its list as it is when the step starts, so a change is used the next time a step with that list starts (the step
running already keeps what it started with). *Sell now* / *Buy now* and *Delete* wait until the run stops.

**Right-click menus** (Settings → General, *Add to Sell / Buy list in item right-click menus*, off by default): right-clicking an
item in the game shows *Add to Sell list "…"* and *Add to Buy list "…"*, marked with a boxed A, wherever the game's
menu is for an item: your bags, armoury, saddlebags and retainers, item links in chat, the crafting and gathering logs,
recipe trees, the market board search and other item lists (elsewhere it uses the item the mouse was over as the menu
opened). The item goes on the list shown on the Sell or Buy tab: Sell to an NPC vendor (or the market, for an item with no
vendor price); Buy from an NPC when one sells it, else the market board, topped up to 99. Sell is offered for items a
vendor buys or the market board takes, Buy for items an NPC sells or the market board has; an item already on the list
shows as *On … list* instead. Chat confirms each one.

A list of items, one row each: **Item** (searchable, like the While loop's item picker), **Item ID** (filled in),
**Sell to** (NPC or Market), and for Market items an **Amount** and a **Price (each)** in gil. *In bags* shows how
many you have. **Sell now** runs the Sell action once; the **Sell** step in a sequence runs the same thing.

What Sell does:

1. Travels to the *Retainer Location For Buy/Sell* (Settings → Retainers: FC Workshop or FC House through
   Lifestream, with the same retries as Teleport Prior To Crafting; or a bell in a major city), finds the nearest summoning bell and walks to it with MappingTheRealm.
2. **NPC items first**: opens the first retainer's "Sell items in your inventory on the market." and, for every
   stack of each NPC item in the bags, picks *Have Retainer Sell Items* from the item's menu (answering a
   confirmation if one comes up).
3. **Then Market items**: each is put up for sale once, Amount at Price each, on the first retainer with a free
   market slot (of 20). When a retainer is full it dismisses it and moves on to the next. A unique item (one per inventory, like
   treasure maps) can't go on a retainer that already has one, in its inventory or on its market: that retainer is
   passed over for it and the next one with a free slot is tried, until it's listed or no retainer is left. A Market item is only
   listed when a single stack in the bags holds at least Amount; otherwise it's skipped with a note in the log.
4. Dismisses the retainer and leaves the bell. The log has a line for every sale and listing.

It drives the game's own windows: the retainer list, the retainer's menu (matched by the game's own text, so any
client language works), the item's context menu (*Put Up for Sale*, *Have Retainer Sell Items*) and the listing
window (price, quantity, Confirm). An item whose menu lacks the entry (untradeable, can't be sold to a vendor) is
skipped. Collectable copies of an item are never sold or listed (they're worth scrips), nor is gear with materia
melded (the materia would be lost). Selling to a vendor, the game's "Are you certain?" (100% spiritbond, unique
and untradable) is answered Yes, matched by the game's own text in any language; any other question gets No and
the item is skipped with a warning. Pause or Stop leaves the bell in the background; Resume plans again from the bags, goes back to the
*Retainer Location For Buy/Sell* if the character was moved, and starts over at the bell.

Old sequences with *Sell on Market* or *Sell to NPC* steps load with the single **Sell** step.

### Withdraw Gil

The **Withdraw Gil** step keeps a long-running loop in gil: put it before Buy so what your retainers made selling
comes back to the character. It travels to the *Retainer Location For Buy/Sell*, opens the nearest summoning bell, and
for each retainer holding more than *Gil to leave on each retainer* (Settings → Retainers; 0 takes it all) opens "Entrust or withdraw
gil." and withdraws the difference. Retainers at or under that amount aren't called. It never takes the character
past the 999,999,999 gil cap. The gil window is checked to be in withdraw mode, and that its limit matches the
retainer's gil, before the amount is set; anything unexpected cancels the window without moving gil. When the
character and the retainer hold exactly the same gil the window's mode can't be told apart, so that retainer is
left alone that time (logged). With the character already at the gil cap the step ends at once, without
travelling. Resume goes back to the *Retainer Location For Buy/Sell* if the character was moved, then starts over at
the bell.

### Entrust to Retainers

The **Entrust to Retainers** step is AutoRetainer's *Quick Entrust* (the button on its retainer list overlay) as a
sequence step, for keeping the bags clear in a long loop. Give each retainer an entrust plan in AutoRetainer first
(its retainer settings: which items, categories and duplicates go to that retainer). The step reads those plans and
checks the bags: when nothing matches any retainer's plan it ends at once without travelling. That check can't be
the whole answer: for a plan that entrusts duplicates AutoRetainer always says yes (what's a duplicate depends on the
retainer's inventory, which the game only loads at the bell), and for any plan it can't tell that the retainer's
inventory is full or that the plan excludes the item. So after AutoRetainer has finished with a retainer the bags are
remembered as they were then, and that retainer is called again only once the bags hold an item they didn't then
(HQ counts as a different item from NQ). More of an item it left behind doesn't count (it was left because the
retainer has none of it, its stack or inventory is full, or the plan leaves it out). The memory is kept per
character and lasts until the plugin is reloaded, so the first run after that calls every retainer once. A retainer
AutoRetainer never started on isn't remembered. When none of the retainers has an entrust plan the step ends with a
warning, without travelling. Otherwise it travels to
the *Retainer Location For Buy/Sell*, opens the nearest summoning bell, and for each retainer whose plan takes
something from the bags calls the retainer, hands over to AutoRetainer's own entrust task (which opens the
inventories, moves the items and closes them), then dismisses the retainer. AutoRetainer does no travelling or bell
handling for this, so Automator does both. If AutoRetainer is busy with its own work when the bell opens (ventures,
say), the step waits up to 5 minutes for it; each retainer's entrusting may take up to 10 minutes. The Activity log
says how many items each retainer took. AutoRetainer
has no IPC for entrusting, so its plans and task are reached through reflection; when an AutoRetainer update changes
them, the step fails with a message saying so rather than guessing. Pause or Stop stops AutoRetainer's entrusting and
leaves the bell; Resume goes back to the *Retainer Location For Buy/Sell* if the character was moved, then starts
over at the bell, skipping retainers already done (a retainer that was called but not
finished gets another go).

## Buy tab

Buy lists work like Sell lists: several of them, the one shown picked on the tab, and **New**,
**Duplicate**, **Rename** and **Delete**. The earlier single list becomes "Buy list". Each Buy and Collectable Turn-in
step in a sequence picks its own Buy list.

A list of items to keep topped up from NPC vendors (for gil, Grand Company seals or scrips) and the market board:
**Item** (searchable: items some NPC sells for gil, a Grand Company quartermaster trades for seals, or a scrip
exchange trades for crafters' or gatherers' scrips, and anything that can be traded on the market board),
**Item ID**, **Vendor**, **Amount** (top up to this many: Buy only buys what's missing, so it's safe in a loop; a row whose currency can't
pay for even one is skipped without a trip),
**Price (each)** (from a vendor: its price in its currency, hover for how much you have and the scrip cap; on the
market board: the max price, see below), **Max stack** (market board rows only, see below), **HQ** (market board rows of items
that come in high quality, see below) and how many are *In bags*. Rows can be dragged by their grip to reorder them. **Buy now** runs the Buy action once; the **Buy** step
in a sequence does the same.

**Vendor** is one of:

- **Auto** (the default): for gil if any NPC sells it so: the FC house's staff if one of them sells it (a
  junkmonger sells Grade 6 Dark Matter, for instance), otherwise a vendor in the zone you're in, otherwise the
  vendor closest to an aetheryte or aethernet shard you've attuned to. Otherwise for seals at your Grand Company,
  otherwise for scrips at the nearest scrip exchange, otherwise on the market board.
- **FC House**: to the FC workshop with Lifestream (`/li ws`), out through the workshop exit into the house
  (answering *Leave the company workshop?* with Yes), then to whichever of the house's staff sells it.
- **Grand Company (seals)**: your Grand Company's quartermaster (storm, serpent or flame). Only items your own
  Grand Company trades; items above your rank are skipped with a note.
- **Scrip exchange (nearest)**, or **Scrip exchange: *name (zone)***: a scrip exchange, for the purple and orange
  crafters' and gatherers' scrips (the ones collectables are turned in for). "Nearest" (and Auto) means the exchange
  beside the appraiser picked in Settings (*Collectable turn-in location*) when that one trades the item, otherwise
  the one in this zone, otherwise the one nearest an attuned aetheryte. The exchange window only lists the
  categories and shops a character has unlocked, so the item is found by its category and shop *names*; when it
  isn't there, every shop of that category and then the others are looked through, and where it was found is
  remembered for the session.
- **Material Supplier (exchange)**: the housing districts' Material Supplier trades submersible frames (Shark,
  Unkiu, Whale, Coelacanth and Syldra classes; the *Modified* part projects need them) for the matching finished
  part, one part per frame. Frames come from nowhere else, so Auto picks this for them. Lifestream teleports to the
  FC estate's aetheryte (or, standing in any housing district already, it stays there), MappingTheRealm walks to the ward's
  supplier, and it trades only as many parts as the row is short, never more than the parts in the bags. A row
  whose part isn't in the bags is skipped with a note ("needs 1 Shark-class Bow in the bags for each"). With no FC
  house (and not standing in a housing district), these rows are skipped with a note and the rest of the list is
  still bought. Visiting another world is fine: Lifestream's trip to the FC house goes back to the home world first.
- **Itinerant Moogle (exchange)**: the moogle in Limsa Lominsa, Gridania and Ul'dah trades goods (the special
  timeworn maps, for one) for irregular tomestones, in its newest and previous *Irregular Tomestone Exchange*. Buy
  goes to the moogle in the city you're in, else the one nearest an attuned aetheryte, like a named vendor. An item
  that two tomestones buy uses whichever you hold. Auto picks the moogle before the market board when you have
  the tomestones for at least one, and falls back to the market board when you don't.
- **A named vendor** (*name (zone)*): teleports with Lifestream to the attuned aetheryte nearest them, takes the
  aethernet to the shard nearest them when that's closer, then walks there with MappingTheRealm. Already in their zone,
  it just walks unless an aetheryte is much closer. Vendors in zones without an attuned aetheryte are greyed out.

Each vendor is visited once, buying everything on the list that's going to them: it talks to the NPC, picks
the shop that sells the item from their menus (by the shop's own name, in the client's language), and buys up
to 99 at a time, answering the purchase confirmation. It stops buying an item, with a note in the log, if the
gil, seals, scrips or bag space run out. At the quartermaster it shows the item's rank and category tab
(looking through the others if it isn't there) and fills in the quantity dialog for stackable items. At a scrip
exchange it picks the item's category and shop in the two drop-downs by their names, looking through the others
when the item isn't there (see above). A few items are on both the crafters' and the gatherers' lists for
different scrips (Pellitory, Wool Top, Flannel, New World Macrame); those are only bought from a list that takes
the scrip their row is set to, never the other. An exchange's confirmation is answered Yes only when it names the
item (or the currency) and the cost Automator expects, each or in all; anything else gets No. If an
exchange window doesn't look as expected, its values go to the Dalamud log (`/xllog`). The summary says what was
spent in each currency.

Where vendors are comes from the game data: the gil shops and who opens them, the quartermasters' seal
exchanges (GCScripShopItem), the scrip exchanges (InclusionShop and the shops under it), each NPC's position (the Level
sheet and every zone's event layout), the market boards and city summoning bells (zone layouts; all of these
layout scans are cached in `layout-cache.json` until the next game patch) and every zone's aetherytes and shards (map markers). Pause or Stop leaves
the vendor's windows; Resume plans again from the bags and works out the route from where the character is now, a
trip under way included. A Buy step that starts while the vendor list is still
being read (just after loading) waits for it, up to 2 minutes. Old sequences with *Buy from NPC* load with **Buy**.

### Market board

Any item that can be traded on the market board can go on a Buy list. One no NPC sells starts with **Market board**
as its vendor; one an NPC sells starts on **Auto** (the NPC), and **Market board** can be picked instead. Auto also
falls back to the market board when no NPC Buy can reach sells it.

A market row's price column is its **max price**: the most to pay for one, tax included. Listings above it are
skipped. Left at 0, the cap is the Settings multiple (1.5× by default) of the item's recent average sale price on
Universalis; a row with neither isn't bought.

Market rows are bought after the NPC vendors, at the market board of the city picked in Settings (Limsa Lominsa,
Gridania, Ul'dah, Ishgard, Kugane, the Crystarium, Old Sharlayan or Tuliyollal). Settings choose between:

- **Home world only**: teleports to the attuned aetheryte or aethernet shard nearest one of the city's market
  boards, walks to it, and buys.
- **Cheapest world in my data center**: first looks every market row up on Universalis
  (universalis.app, the database the Market Board plugin reads; only item ids and the data center name are sent)
  and plans, per item, the world that has enough under its cap for least; a world is dropped when the home world could
  supply what's planned for it for less than the Settings minimum (2,000 gil) more; a world with items the home
  world can't supply under the cap is always visited. Then it visits each planned world (Lifestream changes world at
  the city's aetheryte for Limsa Lominsa, Gridania and Ul'dah; for the other cities at its usual gateway, and Buy
  then travels to the city), buys everything planned for it, and finishes on the home world, which buys whatever is still
  short. The log shows the plan. The step never ends on another world: when the home world had nothing left to buy
  (or the step began elsewhere), it travels back home before the next step.

At the board, for each item it types the name into the search and opens the item's listings. Listings can only be
bought whole, so it works out which listings under the cap get the amount still needed for the **least gil in
total**: needing 4, a stack of 99 at 100 each (9,900) loses to four singles at 300 (1,200), but a stack of 99 at 5
each (495) wins, since that really is the cheapest way to get 4. It buys one listing of that plan, re-reads the
listings (a few seconds apart so the board doesn't refuse; they change as things sell) and plans again, until the
bags hold the amount. The cross-world plan compares worlds the same way.

A market row's **Max stack** changes that for buying in bulk: at 0 it buys as few as possible (above). Above 0, the
cheapest-per-item listing holding at most that many is bought instead whenever it's cheaper per item than the
as-few-as-possible plan, even though it brings more than the amount: with Max stack 99, a stack of 99 at 100 each
beats four singles at 300. (World choice, cross-world, still compares the cost of just the amount needed.) Only
listings the character can pay for and has bag room for are considered; when none under the cap fits, the row
ends with a warning saying why. A purchase is confirmed only when the game's prompt shows the total that listing
should cost and, for more than one, the quantity; anything else is answered No. Pause or Stop at the board
closes its windows (a purchase prompt gets No). Purchases that arrive after Automator stopped waiting for them (a
slow server) are still counted in the run's figures.

A market row's **HQ** box buys high-quality listings only (potions and food, say). Only high-quality copies in the
bags count towards the amount, a row with no max price takes its cap from the high-quality average on Universalis,
and the cross-world plan looks at high-quality listings only. The summary gives what was bought, the gil spent and anything still short.

## AutoRetainer integration

Ticked in Settings, and only while a run is going (Start pressed):

1. every 3 seconds it asks AutoRetainer whether this character's retainers
   (`AreAnyRetainersAvailableForCurrentChara`) or submarines / airships (`AreAnyEnabledVesselsReady`) are ready;
2. if so it pauses the run with a hold ("Waiting for AutoRetainer"). The running step is paused as with Pause,
   and Pause / Resume are locked until the hold ends (Stop still works);
3. it waits until the character is free: out of combat, not in a duty, cutscene, event or menu, not crafting,
   gathering, casting, jumping or flying, and standing still for a second. Caught in the air (paused between
   gathering nodes), the character is landed with the mount's Dismount (where the game won't land, over water say, it first flies to the nearest ground MappingTheRealm says can be landed on);
4. it turns on AutoRetainer's single-character multi mode (`EnableSingleMultiMode`), which handles this
   character only and never logs in to others;
5. it waits for AutoRetainer's `OnSingleMultiModeFinished`. Fallbacks: AutoRetainer idle with multi mode off
   for 8 s, or idle with nothing left ready for 15 s. More than 30 minutes stops the run (a normal stop, not an
   error, so *Log out on error* doesn't log out);
6. it resumes the run.

It doesn't step in while AutoRetainer is already busy (a Grand Company Turn-in step it was asked for, say), or
while the character is in the World Visit queue (holding the run would cancel the trip and lose the place).

If the character never becomes free within 2 minutes, or AutoRetainer leaves things ready that it won't act on,
the run resumes and it waits 10 minutes before trying again, so it can't loop. Everything goes to the Dashboard's
activity log.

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

A step that throws an exception stops the run, and the error goes to the activity log and `/xllog`.

## Icon

`Automator/images/icon.png` (512×512): a conveyor belt carrying the Sell, Craft and Gather step icons (moving right, so Gather comes off first). It's drawn
by `tools/icon/make.py` (Pillow, with the FontAwesome font Dalamud ships) and listed in the manifest's `IconUrl`.

## Build as a dev plugin

```sh
dotnet build -c Release
```

In game, open `/xlsettings` → Experimental → Dev Plugin Locations and add
the full path of `Automator/dist/Automator.dll` (under XIVLauncher on Linux, prefix it with `Z:`), save, then enable "Automator" under
Dev Tools → Installed Dev Plugins in `/xlplugins`.

## Tests

```sh
dotnet test -c Release
```

`Automator.Tests` compiles the parts of a run that don't touch the game or Dalamud (the step gate, the place check,
chaining) and the reading of GatherBuddy Reborn's saved lists and settings, and runs them without it.

## License

Automator is free software under the [GNU Affero General Public License v3.0 or later](LICENSE) (AGPL-3.0-or-later),
the same licence as Dalamud. You may use, change and share it; if you share a changed version, or run one for others,
its source has to be available under the same licence.

## Disclaimer

- **Use at your own risk.** All efforts were taken to error-trap and to fail safe (stop rather than guess), but
  unexpected behaviour may still occur, especially after a game patch or an update to one of the plugins Automator
  works with.
- **No responsibility for damages or loss.** The author isn't responsible for any loss of gil, items, scrips, seals,
  retainer sales, time or anything else, however it happens.
- **No responsibility for Terms of Service violations.** Automating gameplay is against Square Enix's Terms of
  Service. Whether you use Automator, and any action taken against your account if you do, is on you.
- **Not affiliated** with Square Enix, the Dalamud / XIVLauncher team, or the authors of the plugins it works with.
  FINAL FANTASY XIV © SQUARE ENIX CO., LTD.
- **Vibe coded** using Claude, with human direction, testing and decisions.
- **Maintenance:** this plugin will remain actively maintained as long as I continue to play the game, because I'm
  too lazy to do this stuff myself.

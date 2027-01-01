using Dalamud.Game.ClientState.Conditions;
using System.Collections.Generic;
using System.Linq;
using Automator.Core;
using Automator.Core.Dependencies;
using Automator.Core.Buying;
using Automator.Core.Collectables;
using Automator.Core.GameData;
using Automator.Core.Lists;
using Automator.Core.Market;
using Automator.Core.Selling;
using Automator.Core.Sequencing;
using Automator.Core.Sequencing.Run;
using Automator.Integrations.Artisan;
using Automator.Integrations.AutoRetainer;
using Automator.Integrations.GatherBuddy;
using Automator.Integrations.Lifestream;
using Automator.Integrations.Navigation;
using Automator.Core.Workshop;
using Automator.Windows;
using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;

namespace Automator;

public sealed class Plugin : IDalamudPlugin
{
    private const string CommandName = "/automator";

    [PluginService] internal static IDalamudPluginInterface PluginInterface { get; private set; } = null!;
    [PluginService] internal static ICommandManager CommandManager { get; private set; } = null!;
    [PluginService] internal static IFramework Framework { get; private set; } = null!;
    [PluginService] internal static IChatGui ChatGui { get; private set; } = null!;
    [PluginService] internal static ICondition Condition { get; private set; } = null!;
    [PluginService] internal static INotificationManager Notifications { get; private set; } = null!;
    [PluginService] internal static IObjectTable ObjectTable { get; private set; } = null!;
    [PluginService] internal static IPlayerState PlayerState { get; private set; } = null!;
    [PluginService] internal static IDataManager DataManager { get; private set; } = null!;
    [PluginService] internal static IClientState ClientState { get; private set; } = null!;
    [PluginService] internal static IGameGui GameGui { get; private set; } = null!;
    [PluginService] internal static IPluginLog Log { get; private set; } = null!;
    [PluginService] internal static IMarketBoard MarketBoard { get; private set; } = null!;
    [PluginService] internal static IToastGui ToastGui { get; private set; } = null!;
    [PluginService] internal static IAddonLifecycle AddonLifecycle { get; private set; } = null!;
    [PluginService] internal static IContextMenu ContextMenu { get; private set; } = null!;

    public Configuration Configuration { get; }
    public AutomationController Controller { get; }
    public DependencyService Dependencies { get; }
    public AutoRetainerIntegration AutoRetainer { get; }
    public SequenceLibrary Sequences { get; }
    public ListBook<BuyListData> BuyLists { get; }
    public ListBook<SellListData> SellLists { get; }
    public GatherListSource GatherLists { get; }
    public GatherBuddySettings GatherSettings { get; }

    /// <summary>What food, potions and manuals Artisan's lists need, and whether the character has them.</summary>
    public ArtisanConsumables ArtisanConsumables { get; }

    /// <summary>What each Artisan crafting list is for, so Craft can tell a finished list from one Artisan gave up on.</summary>
    public ArtisanListProducts ArtisanProducts { get; }
    public ArtisanIpc Artisan { get; }
    public Integrations.SomethingNeedDoing.SndIpc Snd { get; }
    public GatherBuddyIpc GatherBuddy { get; }
    public LifestreamIpc Lifestream { get; }
    public NavigationIpc Navigation { get; }
    public GameWindows Windows { get; }
    public Logout Logout { get; }
    public GameUi GameUi { get; }
    public RetainerScreens RetainerScreens { get; }
    public RetainerExit RetainerExit { get; }
    public VendorCatalog Vendors { get; }
    public ShopScreens Shops { get; }
    public Deals Deals { get; }
    public CollectableScreens Collectables { get; }
    public MarketScreens Market { get; }
    public ShopExit ShopExit { get; }

    /// <summary>Leaves a gathering node properly after a run stopped at one.</summary>
    public GatheringExit GatheringExit { get; }

    /// <summary>Closes what a paused step left open, before a pause is reported or AutoRetainer takes over.</summary>
    public HandOverPrep HandOverPrep { get; }
    public ItemContextMenu ItemMenu { get; }
    public Integrations.Ipc.AutomatorIpc Ipc { get; }

    public GamePrompts Prompts { get; }
    public SequenceRunner Runner { get; }
    public ItemCatalog Items { get; }

    /// <summary>The fabrication station's windows and game signals, for the two FC workshop steps.</summary>
    public WorkshopScreens WorkshopScreens { get; }

    /// <summary>Every company crafting project, for the Start Workshop Project step's picker.</summary>
    public WorkshopProjects WorkshopProjects { get; }
    public string Version { get; }

    private readonly WindowSystem windowSystem = new("Automator");
    private readonly MainWindow mainWindow;
    private readonly FloatingWindow floatingWindow;

    /// <summary>Everything the Enabled switch turns on and off.</summary>
    private readonly List<ISwitchable> switchables = new();

    public Plugin()
    {
        Configuration = PluginInterface.GetPluginConfig() as Configuration ?? new Configuration();
        if (Configuration.Migrate()) SaveConfig();
        DebugLog.Init(Log, () => Configuration.DebugLogging);
        Condition.ConditionChange += OnConditionChange;
        Version = typeof(Plugin).Assembly.GetName().Version?.ToString(3) ?? "?";

        Controller = new AutomationController(Framework, Log);
        Controller.Activity.Mirror = (level, message) =>
        {
            if (!Configuration.DebugLogging) return;
            if (level == Core.LogLevel.Error) Log.Error("[Activity] {Message}", message);
            else if (level == Core.LogLevel.Warning) Log.Warning("[Activity] {Message}", message);
            else Log.Information("[Activity] {Message}", message);
        };
        Controller.StateChanged += OnStateChanged;
        Controller.ClearActivityOnUserStart = () => Configuration.ClearActivityOnStart;
        Controller.StartBlocker = () => Dependencies?.MissingRequired is { Count: > 0 } missing
            ? $"critical plugins are missing ({string.Join(", ", missing.Select(d => d.DisplayName))}); install them on the Plugins tab"
            : null;
        Dependencies = new DependencyService(PluginInterface, Log);
        Sequences = new SequenceLibrary(PluginInterface.ConfigDirectory, Log);
        if (Configuration.MigrateLists()) SaveConfig();
        BuyLists = new ListBook<BuyListData>("Buy list", () => Configuration.BuyLists, () => Configuration.ActiveBuyList,
            id => Configuration.ActiveBuyList = id, name => new BuyListData { Name = name }, (l, name) => l.CopyAs(name), SaveConfig);
        SellLists = new ListBook<SellListData>("Sell list", () => Configuration.SellLists, () => Configuration.ActiveSellList,
            id => Configuration.ActiveSellList = id, name => new SellListData { Name = name }, (l, name) => l.CopyAs(name), SaveConfig);
        GatherLists = new GatherListSource(PluginInterface.ConfigDirectory.Parent!, Log);
        GatherSettings = new GatherBuddySettings(PluginInterface, PluginInterface.ConfigDirectory.Parent!, Log);
        var artisanSettings = new ArtisanSettings(PluginInterface.ConfigDirectory.Parent!, Log);
        ArtisanConsumables = new ArtisanConsumables(artisanSettings, DataManager, ObjectTable, PlayerState);
        ArtisanProducts = new ArtisanListProducts(artisanSettings, DataManager);
        Artisan = new ArtisanIpc(PluginInterface, Log);
        Snd = new Integrations.SomethingNeedDoing.SndIpc(PluginInterface, CommandManager, PluginInterface.ConfigDirectory.Parent!, Log);
        Items = new ItemCatalog(DataManager, Log);
        GatherBuddy = new GatherBuddyIpc(PluginInterface, Log);
        Lifestream = new LifestreamIpc(PluginInterface, Log);
        Navigation = new NavigationIpc(PluginInterface, ClientState, CommandManager, Framework, Log);
        Prompts = new GamePrompts(DataManager);
        Windows = new GameWindows(GameGui, Condition, Log, Prompts, ObjectTable);
        GameUi = new GameUi(GameGui);
        // The workshop texts come from game sheets that may change shape: if they can't be read, the plugin still loads
        // and only the two workshop steps are unavailable (their check says why).
        WorkshopStrings? workshopStrings = null;
        string? workshopStringsError = null;
        try
        {
            workshopStrings = new WorkshopStrings(DataManager, Log);
        }
        catch (System.Exception ex)
        {
            Log.Error(ex, "Reading the fabrication station's texts failed");
            workshopStringsError = $"The fabrication station's menu and prompt texts couldn't be read from the game data ({ex.Message}).";
        }
        WorkshopScreens = new WorkshopScreens(GameUi, ClientState, AddonLifecycle, ChatGui, ToastGui, Framework, workshopStrings, workshopStringsError);
        WorkshopProjects = new WorkshopProjects(DataManager, Log);
        RetainerScreens = new RetainerScreens(GameUi, Condition, new RetainerTexts(DataManager), Prompts);
        RetainerExit = new RetainerExit(Framework, RetainerScreens);
        Vendors = new VendorCatalog(DataManager, Log, PluginInterface.ConfigDirectory);
        Shops = new ShopScreens(GameUi, Condition, DataManager, Log);
        Deals = new Deals(DataManager);
        Collectables = new CollectableScreens(GameUi);
        Market = new MarketScreens(GameUi, MarketBoard, Log);
        ShopExit = new ShopExit(Framework, Shops);
        // A pause can leave the crafting log, a gathering window, a retainer or a vendor's windows open: close them
        // before saying Paused, so whoever takes over finds the character free.
        GatheringExit = new GatheringExit(Framework, Windows, Condition);
        HandOverPrep = new HandOverPrep(Windows, RetainerScreens, RetainerExit, Shops, ShopExit, GatheringExit, () => Controller.StepPausing, WorkshopScreens);
        Controller.SettleOnPause = HandOverPrep.Step;
        // Start reading the game data in the background now, so it's ready by the time anything wants it.
        _ = Vendors.IsReady;
        _ = Items.IsReady;
        if (Configuration.Sequence.MigrateStepTypes())
        {
            Configuration.SequenceSnapshot = Configuration.SequenceSnapshot?
                .Replace("\"sell-market\"", "\"sell\"").Replace("\"sell-npc\"", "\"sell\"").Replace("\"buy-npc\"", "\"buy\"").Replace("\"collectable-turnin\"", "\"collectables-gathered\"");
            SaveConfig();
        }
        Logout = new Logout(Framework, ClientState, Condition, Windows, Lifestream, Navigation, Controller.Activity);
        Controller.Failed += OnFailed;
        Runner = new SequenceRunner(this);
        Controller.Select(Runner);
        AutoRetainer = new AutoRetainerIntegration(PluginInterface, Configuration, Controller, Dependencies,
            Framework, Condition, ObjectTable, PlayerState, HandOverPrep, Navigation, Log);
        switchables.Add(Controller);
        switchables.Add(Dependencies);
        switchables.Add(AutoRetainer);
        ItemMenu = new ItemContextMenu(this, ContextMenu, GameGui, DataManager, ChatGui, Log);
        Ipc = new Integrations.Ipc.AutomatorIpc(this, PluginInterface, Framework, Log);
        switchables.Add(ItemMenu);
        if (Configuration.Enabled)
            switchables.ForEach(s => s.Enable());

        mainWindow = new MainWindow(this);
        floatingWindow = new FloatingWindow(this) { IsOpen = Configuration.MainWindowMinimized };
        windowSystem.AddWindow(mainWindow);
        windowSystem.AddWindow(floatingWindow);

        CommandManager.AddHandler(CommandName, new CommandInfo(OnCommand)
        {
            HelpMessage = "Open or close Automator. /automator start | pause | stop runs it; /automator on | off enables or disables it.",
        });

        PluginInterface.UiBuilder.Draw += windowSystem.Draw;
        Framework.Update += SaveWhenQuiet;
        PluginInterface.UiBuilder.OpenMainUi += OpenMainWindow;
        PluginInterface.UiBuilder.OpenConfigUi += OpenSettings;
    }

    public void SaveConfig()
    {
        saveAt = null;
        PluginInterface.SavePluginConfig(Configuration);
    }

    /// <summary>
    /// Saves once the setting has stopped changing for a moment: for number boxes, whose +/- buttons (held down) and
    /// typing change the value many times a second.
    /// </summary>
    public void SaveConfigSoon() => saveAt = System.DateTime.UtcNow + SaveDelay;

    private static readonly System.TimeSpan SaveDelay = System.TimeSpan.FromSeconds(1);
    private System.DateTime? saveAt;

    private void SaveWhenQuiet(IFramework _)
    {
        if (saveAt is { } at && System.DateTime.UtcNow >= at) SaveConfig();
    }

    /// <summary>
    /// Debug Logging: the versions, other plugins and settings a run starts with, so a log sent in with a problem says
    /// what it ran on.
    /// </summary>
    public unsafe void LogEnvironment(string why)
    {
        if (!DebugLog.On) return;
        try
        {
            var fw = FFXIVClientStructs.FFXIV.Client.System.Framework.Framework.Instance();
            DebugLog.Write("{Why}: Automator {Version}, game {Game}, client language {Language}, Dalamud API {Api}",
                why, Version, fw == null ? "?" : fw->GameVersionString, ClientState.ClientLanguage, PluginInterface.Manifest.DalamudApiLevel);
            var plugins = PluginInterface.InstalledPlugins
                .Where(p => p.IsLoaded)
                .OrderBy(p => p.InternalName, System.StringComparer.OrdinalIgnoreCase)
                .Select(p => $"{p.InternalName} {p.Version}");
            DebugLog.Write("Plugins loaded: {Plugins}", string.Join(", ", plugins));
            var settings = typeof(Configuration).GetProperties()
                .Where(p => p.CanRead && p.GetIndexParameters().Length == 0
                            && (p.PropertyType.IsPrimitive || p.PropertyType.IsEnum || p.PropertyType == typeof(string))
                            && p.Name != nameof(Configuration.SequenceSnapshot))
                .Select(p => $"{p.Name}={p.GetValue(Configuration)}");
            DebugLog.Write("Settings: {Settings}; Custom Location: {Custom}", string.Join(", ", settings),
                Configuration.CustomLocation?.Describe(DataManager) ?? "none");
            DebugLog.Write("Game state: {State}", GameSnapshot.Describe(Condition, ClientState, ObjectTable, DataManager));
        }
        catch (System.Exception ex)
        {
            DebugLog.Write(ex, "Writing the versions and settings to the log failed");
        }
    }

    /// <summary>The vendor catalog and the item list have been read (in the background, after loading).</summary>
    public bool GameDataReady => Vendors.IsReady && Items.IsReady;

    /// <summary>
    /// True when the sequence on the Automate tab differs from what was last saved or loaded. For drawing: worked out
    /// at most every quarter second (it serialises the whole sequence), or at once when the sequence or snapshot changes.
    /// </summary>
    public bool SequenceDirty
    {
        get
        {
            var now = System.Environment.TickCount64;
            if (dirtyFor.Sequence == Configuration.Sequence && dirtyFor.Snapshot == Configuration.SequenceSnapshot
                && now - dirtyAt < 250)
                return dirtyCached;
            dirtyCached = SequenceDirtyNow;
            dirtyFor = (Configuration.Sequence, Configuration.SequenceSnapshot);
            dirtyAt = now;
            return dirtyCached;
        }
    }

    /// <summary><see cref="SequenceDirty"/> worked out now, for decisions that mustn't use a stale answer.</summary>
    public bool SequenceDirtyNow
        => SequenceLibrary.Snapshot(Configuration.Sequence) != (Configuration.SequenceSnapshot ?? SequenceLibrary.Snapshot(new Sequence()));

    private (Sequence? Sequence, string? Snapshot) dirtyFor;
    private bool dirtyCached;
    private long dirtyAt;

    /// <summary>Loads a saved sequence onto the Automate tab (what Start runs). False, logged, when it can't be read.</summary>
    public bool LoadSequence(string name)
    {
        var loaded = Sequences.Load(name);
        if (loaded == null)
        {
            Controller.Activity.Add(LogLevel.Error, $"Couldn't load \"{name}\" (see /xllog)");
            return false;
        }
        Configuration.Sequence = loaded;
        Configuration.SequenceName = name;
        Configuration.SequenceSnapshot = SequenceLibrary.Snapshot(loaded);
        SaveConfig();
        return true;
    }

    /// <summary>Open the main window (bringing it back if it was minimized) and in front.</summary>
    public void OpenMainWindow()
    {
        if (Configuration.MainWindowMinimized) RestoreMainWindow();
        mainWindow.IsOpen = true;
        mainWindow.BringToFront();
    }

    /// <summary>/automator on its own: open (or bring back from minimized) or close the main window.</summary>
    public void ToggleMainWindow()
    {
        if (Configuration.MainWindowMinimized) RestoreMainWindow();
        else mainWindow.Toggle();
    }

    public void OpenSettings()
    {
        if (Configuration.MainWindowMinimized) RestoreMainWindow();
        mainWindow.OpenTab(mainWindow.Settings);
    }

    /// <summary>The main window's minimize button: swap it for the floating window.</summary>
    public void MinimizeMainWindow()
    {
        Configuration.MainWindowMinimized = true;
        SaveConfig();
        floatingWindow.IsOpen = true;
        mainWindow.IsOpen = false;
    }

    /// <summary>The floating window's restore button: back to the full window.</summary>
    public void RestoreMainWindow()
    {
        Configuration.MainWindowMinimized = false;
        SaveConfig();
        floatingWindow.IsOpen = false;
        mainWindow.IsOpen = true;
        mainWindow.BringToFront();
    }

    /// <summary>The floating window was closed with its own close button (or by the restore button).</summary>
    public void FloatingWindowClosed()
    {
        if (!Configuration.MainWindowMinimized) return;
        Configuration.MainWindowMinimized = false;
        SaveConfig();
    }

    public bool IsEnabled => Configuration.Enabled;

    /// <summary>
    /// The master switch. Off stops any run, unhooks every listener and blocks the commands and buttons;
    /// on hooks everything up again.
    /// </summary>
    public void SetEnabled(bool enabled)
    {
        if (Configuration.Enabled == enabled) return;
        if (enabled)
        {
            Configuration.Enabled = true;
            switchables.ForEach(s => s.Enable());
        }
        else
        {
            // Disable in reverse order, then mark as off so the stop message above still reaches chat.
            var wasRunning = Controller.IsActive;
            for (var i = switchables.Count - 1; i >= 0; i--)
                switchables[i].Disable();
            HaltBackgroundWork(wasRunning);
            Configuration.Enabled = false;
        }
        SaveConfig();
        ChatGui.Print(enabled ? "Enabled." : "Disabled: everything is switched off until you enable it again.", "Automator");
    }

    /// <summary>
    /// Off means off: cancel everything that would otherwise go on by itself after a run stops (leaving the
    /// retainer bell, logging out), and if a run was going, stop the movement it started.
    /// </summary>
    private void HaltBackgroundWork(bool runWasActive)
    {
        RetainerExit.Cancel();
        ShopExit.Cancel();
        GatheringExit.Cancel();
        Logout.Cancel();
        if (!runWasActive) return;
        Navigation.StopMoving();
        Lifestream.Abort();
    }

    /// <summary>A run stopped with an error: note what the game was doing (always), and log out if Settings says so.</summary>
    private void OnFailed(string error)
    {
        try
        {
            Log.Warning("Run stopped with an error: {Error}. Status was: {Status}. Game state: {State}",
                error.TrimEnd('.'), Controller.StatusAtStop, GameSnapshot.Describe(Condition, ClientState, ObjectTable, DataManager));
        }
        catch (System.Exception ex)
        {
            Log.Warning(ex, "Reading the game state after an error failed");
        }
        if (error.StartsWith(Automator.Core.Sequencing.Run.GatherStepRun.RestartNeeded, System.StringComparison.Ordinal))
        {
            // Said everywhere, whatever the chat setting: the run can't go on until the game is restarted.
            ChatGui.PrintError($"Automator stopped. {error}", "Automator");
            try
            {
                Notifications.AddNotification(new Dalamud.Interface.ImGuiNotification.Notification
                {
                    Title = "Automator: restart the game",
                    Content = error,
                    Type = Dalamud.Interface.ImGuiNotification.NotificationType.Error,
                    InitialDuration = System.TimeSpan.FromMinutes(30),
                });
            }
            catch (System.Exception ex)
            {
                Log.Warning(ex, "Showing the restart notification failed");
            }
        }
        if (!Configuration.LogoutOnError || !IsEnabled) return;
        ChatGui.PrintError("Logging out because the run stopped with an error (Log out on error is on).", "Automator");
        Logout.Begin();
    }

    /// <summary>Game states worth a line in a debug log when they change: the ones a stuck character shows.</summary>
    private static readonly System.Collections.Generic.HashSet<ConditionFlag> TracedConditions =
    [
        ConditionFlag.Gathering, ConditionFlag.ExecutingGatheringAction, (ConditionFlag)85, ConditionFlag.Fishing,
        ConditionFlag.OccupiedInEvent, ConditionFlag.OccupiedInQuestEvent, ConditionFlag.Occupied, ConditionFlag.Occupied30,
        ConditionFlag.Occupied33, ConditionFlag.Occupied38, ConditionFlag.Occupied39, ConditionFlag.BetweenAreas,
    ];

    private int conditionLines;
    private System.DateTime conditionMinute;

    /// <summary>Debug Logging: changes to <see cref="TracedConditions"/>, at most 30 lines a minute.</summary>
    private void OnConditionChange(ConditionFlag flag, bool value)
    {
        if (!TracedConditions.Contains(flag) || !DebugLog.On) return;
        var now = System.DateTime.UtcNow;
        if (now - conditionMinute > System.TimeSpan.FromMinutes(1))
        {
            if (conditionLines > 30) DebugLog.Write("Condition changes: {Count} more in the last minute not written", conditionLines - 30);
            conditionMinute = now;
            conditionLines = 0;
        }
        if (++conditionLines > 30) return;
        DebugLog.Write("Condition {Flag} {State}", flag, value ? "on" : "off");
    }

    private void OnStateChanged(RunState state, string reason)
    {
        // A run stopped by hand is often stopped because it looked stuck: note what the game was doing.
        if (state == RunState.Stopped && DebugLog.On)
        {
            try
            {
                DebugLog.Write("Run stopped ({Reason}). Status was: {Status}. Game state: {State}",
                    reason, Controller.StatusAtStop, GameSnapshot.Describe(Condition, ClientState, ObjectTable, DataManager));
            }
            catch (System.Exception ex)
            {
                DebugLog.Write(ex, "Reading the game state after a stop failed");
            }
        }
        if (Configuration.ChatNotifications)
            ChatGui.Print(reason, "Automator");
    }

    private void OnCommand(string command, string args)
    {
        var arg = args.Trim().ToLowerInvariant();
        if (!IsEnabled && arg is "start" or "pause" or "stop")
        {
            ChatGui.PrintError("Automator is disabled. \"/automator on\" or the switch in the main window enables it.", "Automator");
            return;
        }

        switch (arg)
        {
            case "":
                ToggleMainWindow();
                break;
            case "on":
                SetEnabled(true);
                break;
            case "off":
                SetEnabled(false);
                break;
            case "start":
                if (Controller.IsPaused) Controller.Resume();
                else Controller.StartByUser();
                break;
            case "pause":
                Controller.TogglePause();
                break;
            case "stop":
                Controller.Stop();
                break;
            default:
                ChatGui.PrintError($"Unknown option \"{args.Trim()}\". Use /automator, or /automator start | pause | stop | on | off.", "Automator");
                break;
        }
    }

    public void Dispose()
    {
        PluginInterface.UiBuilder.Draw -= windowSystem.Draw;
        Framework.Update -= SaveWhenQuiet;
        // A change still waiting to be saved isn't lost on unload.
        if (saveAt != null) SaveConfig();
        PluginInterface.UiBuilder.OpenMainUi -= OpenMainWindow;
        PluginInterface.UiBuilder.OpenConfigUi -= OpenSettings;
        CommandManager.RemoveHandler(CommandName);
        ItemMenu.Disable();
        Condition.ConditionChange -= OnConditionChange;
        Controller.StateChanged -= OnStateChanged;
        Controller.Failed -= OnFailed;
        // The run first: stopping its step may start leaving a bell or a shop, which needs the helpers below.
        Controller.Dispose();
        // After the run: its stop still reaches other plugins.
        Ipc.Dispose();
        Logout.Dispose();
        RetainerExit.Dispose();
        ShopExit.Dispose();
        GatheringExit.Dispose();
        WorkshopScreens.Dispose();
        Market.Dispose();
        windowSystem.RemoveAllWindows();
        AutoRetainer.Dispose();
        Dependencies.Dispose();
        switchables.Clear();
    }
}

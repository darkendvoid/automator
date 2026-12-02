using System.Collections.Generic;
using Automator.Core;
using Automator.Core.Dependencies;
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
    [PluginService] internal static IPluginLog Log { get; private set; } = null!;

    public Configuration Configuration { get; }
    public AutomationController Controller { get; }
    public DependencyService Dependencies { get; }
    public string Version { get; }

    private readonly WindowSystem windowSystem = new("Automator");
    private readonly MainWindow mainWindow;
    private readonly FloatingWindow floatingWindow;

    /// <summary>Everything the Enabled switch turns on and off.</summary>
    private readonly List<ISwitchable> switchables = new();

    public Plugin()
    {
        Configuration = PluginInterface.GetPluginConfig() as Configuration ?? new Configuration();
        Version = typeof(Plugin).Assembly.GetName().Version?.ToString(3) ?? "?";

        Controller = new AutomationController(Framework, Log);
        Controller.StateChanged += OnStateChanged;
        Dependencies = new DependencyService(PluginInterface, Log);
        switchables.Add(Controller);
        switchables.Add(Dependencies);
        if (Configuration.Enabled)
            switchables.ForEach(s => s.Enable());

        mainWindow = new MainWindow(this);
        floatingWindow = new FloatingWindow(this);
        windowSystem.AddWindow(mainWindow);
        windowSystem.AddWindow(floatingWindow);

        CommandManager.AddHandler(CommandName, new CommandInfo(OnCommand)
        {
            HelpMessage = "Open Automator. \"on\" / \"off\" enable or disable it; \"float\" shows or hides the floating window; \"start\", \"pause\" and \"stop\" control the run.",
        });

        PluginInterface.UiBuilder.Draw += windowSystem.Draw;
        PluginInterface.UiBuilder.OpenMainUi += ToggleMainWindow;
        PluginInterface.UiBuilder.OpenConfigUi += OpenSettings;
    }

    public void SaveConfig() => PluginInterface.SavePluginConfig(Configuration);

    public void OpenMainWindow()
    {
        mainWindow.IsOpen = true;
        mainWindow.BringToFront();
    }

    public void ToggleMainWindow() => mainWindow.Toggle();

    public void OpenSettings() => mainWindow.OpenTab(mainWindow.Settings);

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
            for (var i = switchables.Count - 1; i >= 0; i--)
                switchables[i].Disable();
            Configuration.Enabled = false;
        }
        SaveConfig();
        ChatGui.Print(enabled ? "Enabled." : "Disabled: everything is switched off until you enable it again.", "Automator");
    }

    public void SetFloatingWindowVisible(bool visible)
    {
        if (Configuration.ShowFloatingWindow == visible) return;
        Configuration.ShowFloatingWindow = visible;
        SaveConfig();
    }

    private void OnStateChanged(RunState state, string reason)
    {
        if (Configuration.ChatNotifications)
            ChatGui.Print(reason, "Automator");
    }

    private void OnCommand(string command, string args)
    {
        var arg = args.Trim().ToLowerInvariant();
        if (!IsEnabled && arg is "start" or "pause" or "stop" or "float" or "floating")
        {
            ChatGui.PrintError("Automator is disabled. \"/automator on\" or the switch in the main window enables it.", "Automator");
            return;
        }

        switch (arg)
        {
            case "on":
            case "enable":
                SetEnabled(true);
                break;
            case "off":
            case "disable":
                SetEnabled(false);
                break;
            case "start":
                if (Controller.IsPaused) Controller.Resume();
                else Controller.Start();
                break;
            case "pause":
                Controller.TogglePause();
                break;
            case "stop":
                Controller.Stop();
                break;
            case "float":
            case "floating":
                SetFloatingWindowVisible(!Configuration.ShowFloatingWindow);
                break;
            case "plugins":
                mainWindow.OpenTab(mainWindow.Plugins);
                break;
            case "settings":
            case "config":
                OpenSettings();
                break;
            default:
                ToggleMainWindow();
                break;
        }
    }

    public void Dispose()
    {
        PluginInterface.UiBuilder.Draw -= windowSystem.Draw;
        PluginInterface.UiBuilder.OpenMainUi -= ToggleMainWindow;
        PluginInterface.UiBuilder.OpenConfigUi -= OpenSettings;
        CommandManager.RemoveHandler(CommandName);
        Controller.StateChanged -= OnStateChanged;
        windowSystem.RemoveAllWindows();
        Controller.Dispose();
        Dependencies.Dispose();
        switchables.Clear();
    }
}

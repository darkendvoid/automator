using System;
using Automator.Integrations.Lifestream;
using Automator.Integrations.Navigation;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.System.String;
using FFXIVClientStructs.FFXIV.Client.UI;

namespace Automator.Core.GameData;

/// <summary>
/// Logs the character out: stops movement, closes crafting and gathering windows, sends <c>/logout</c> and
/// answers its Yes / No prompt. Hooks the framework update only while it's working.
/// </summary>
public sealed unsafe class Logout : IDisposable
{
    private static readonly TimeSpan PrepareLimit = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan PromptWait = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan LoggedOutWait = TimeSpan.FromSeconds(30);
    private const int Tries = 3;

    private enum Phase { Preparing, Sending, Confirming, WaitingForTitle }

    private readonly IFramework framework;
    private readonly IClientState clientState;
    private readonly ICondition condition;
    private readonly GameWindows windows;
    private readonly LifestreamIpc lifestream;
    private readonly NavigationIpc navigation;
    private readonly ActivityLog activity;

    private Phase phase;
    private DateTime phaseSince;
    private int tries;

    public Logout(IFramework framework, IClientState clientState, ICondition condition, GameWindows windows,
        LifestreamIpc lifestream, NavigationIpc navigation, ActivityLog activity)
    {
        this.framework = framework;
        this.clientState = clientState;
        this.condition = condition;
        this.windows = windows;
        this.lifestream = lifestream;
        this.navigation = navigation;
        this.activity = activity;
    }

    public bool IsActive { get; private set; }

    /// <param name="why">Said in the log: what asked for it.</param>
    public void Begin(string why = "Log out on error")
    {
        if (IsActive || !clientState.IsLoggedIn) return;
        IsActive = true;
        tries = 0;
        lifestream.Abort();
        navigation.StopMoving();
        Enter(Phase.Preparing);
        activity.Add(LogLevel.Warning, $"Logging out ({why})");
        framework.Update += OnUpdate;
    }

    public void Cancel()
    {
        if (!IsActive) return;
        IsActive = false;
        framework.Update -= OnUpdate;
    }

    private void OnUpdate(IFramework _)
    {
        var now = DateTime.Now;
        if (!clientState.IsLoggedIn)
        {
            Cancel();
            return;
        }

        switch (phase)
        {
            case Phase.Preparing:
                if (windows.CloseCraftingAndGathering(now) != null && now - phaseSince < PrepareLimit) return;
                Enter(Phase.Sending);
                return;

            case Phase.Sending:
                if (condition[ConditionFlag.BetweenAreas] || condition[ConditionFlag.BetweenAreas51]) return;
                if (++tries > Tries)
                {
                    activity.Add(LogLevel.Error, "Couldn't log out: the game didn't ask to confirm /logout");
                    Cancel();
                    return;
                }
                SendChat("/logout");
                Enter(Phase.Confirming);
                return;

            case Phase.Confirming:
                if (windows.ConfirmLogout())
                {
                    Enter(Phase.WaitingForTitle);
                    return;
                }
                if (now - phaseSince > PromptWait) Enter(Phase.Preparing);
                return;

            case Phase.WaitingForTitle:
                if (now - phaseSince > LoggedOutWait) Enter(Phase.Preparing);
                return;
        }
    }

    private void Enter(Phase next)
    {
        phase = next;
        phaseSince = DateTime.Now;
    }

    /// <summary>Runs a line as if typed into the chat box (game commands included).</summary>
    private static void SendChat(string text)
    {
        var ui = UIModule.Instance();
        if (ui == null) return;
        var line = Utf8String.FromString(text);
        try
        {
            ui->ProcessChatBoxEntry(line);
        }
        finally
        {
            line->Dtor(true);
        }
    }

    public void Dispose() => Cancel();
}

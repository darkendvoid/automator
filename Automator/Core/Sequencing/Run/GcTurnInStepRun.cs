using System;
using Automator.Core.GameData;
using Automator.Integrations.AutoRetainer;
using Automator.Integrations.Lifestream;
using Automator.Integrations.Navigation;
using Dalamud.Plugin.Services;

namespace Automator.Core.Sequencing.Run;

/// <summary>
/// Grand Company Turn-in, done by AutoRetainer: <c>/autoretainer deliver</c> travels to the character's Grand
/// Company with Lifestream, spends seals at the quartermaster by AutoRetainer's exchange plan and hands in
/// Expert Delivery items at the personnel officer, round and round until there's nothing left. The step waits
/// until AutoRetainer reports itself idle again.
/// </summary>
public sealed unsafe class GcTurnInStepRun : IStepRun
{
    private const string Command = "/autoretainer deliver";

    /// <summary>How long AutoRetainer gets to show it has started.</summary>
    private static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(20);

    /// <summary>Idle this long counts as finished (it's briefly idle between its own tasks).</summary>
    private static readonly TimeSpan IdleToFinish = TimeSpan.FromSeconds(5);

    private static readonly TimeSpan RunTimeout = TimeSpan.FromMinutes(30);

    private static readonly string[] DeliveryWindows =
        ["GrandCompanySupplyReward", "GrandCompanySupplyList", "GrandCompanyExchange", "ShopExchangeCurrencyDialog", "SelectYesno", "SelectString"];

    private enum Phase { WaitingForIdle, Starting, Delivering }

    private readonly AutoRetainerIpc autoRetainer;
    private readonly LifestreamIpc lifestream;
    private readonly NavigationIpc navigation;
    private readonly GameUi ui;
    private readonly ICommandManager commands;

    private Phase phase;
    private DateTime phaseSince;
    private DateTime? idleSince;
    private long sealsAtStart;
    private bool failed;

    public GcTurnInStepRun(AutoRetainerIpc autoRetainer, LifestreamIpc lifestream, NavigationIpc navigation, GameUi ui, ICommandManager commands)
    {
        this.autoRetainer = autoRetainer;
        this.lifestream = lifestream;
        this.navigation = navigation;
        this.ui = ui;
        this.commands = commands;
    }

    public string Status { get; private set; } = "";
    public string? Message { get; private set; }

    public void Start(DateTime now)
    {
        sealsAtStart = GameState.CompanySeals();
        Begin(now);
    }

    public StepOutcome Tick(DateTime now)
    {
        if (failed) return StepOutcome.Failed;
        var busy = autoRetainer.IsBusy();
        if (busy == null) return Fail("AutoRetainer stopped answering (unloaded?).");

        if (phase == Phase.WaitingForIdle)
        {
            Status = "Waiting for AutoRetainer to finish what it's doing";
            if (busy == true)
            {
                if (now - phaseSince > RunTimeout)
                    return Fail($"AutoRetainer stayed busy for {RunTimeout.TotalMinutes:0} minutes, so the Grand Company delivery couldn't start.");
                return StepOutcome.Running;
            }
            phase = Phase.Starting;
            phaseSince = now;
            commands.ProcessCommand(Command);
            return StepOutcome.Running;
        }

        if (phase == Phase.Starting)
        {
            Status = "Asking AutoRetainer for a Grand Company delivery";
            if (busy == true)
            {
                phase = Phase.Delivering;
                phaseSince = now;
                return StepOutcome.Running;
            }
            if (now - phaseSince < StartTimeout) return StepOutcome.Running;
            return Fail("AutoRetainer didn't start a Grand Company delivery. Check that the character is in a Grand " +
                        "Company with Expert Delivery unlocked, and that its GC delivery mode in AutoRetainer isn't " +
                        "Disabled (its chat or notifications may say why).");
        }

        Status = $"AutoRetainer: Grand Company delivery ({Seals()})";
        if (now - phaseSince > RunTimeout)
        {
            Abort();
            return Fail($"The Grand Company delivery took over {RunTimeout.TotalMinutes:0} minutes; stopped it.");
        }
        if (busy == true)
        {
            idleSince = null;
            return StepOutcome.Running;
        }
        idleSince ??= now;
        if (now - idleSince < IdleToFinish) return StepOutcome.Running;

        var seals = GameState.CompanySeals();
        Message = $"Grand Company turn-in done: seals {sealsAtStart:N0} → {seals:N0}.";
        return StepOutcome.Done;
    }

    public void Pause() => AbortOurs();

    /// <summary>Asks again: AutoRetainer works out what's left.</summary>
    public void Resume(DateTime now) => Begin(now);

    public void Stop() => AbortOurs();

    /// <summary>
    /// Stops the delivery once it has been asked for; while still waiting for AutoRetainer's own work, that work is
    /// AutoRetainer's and is left alone.
    /// </summary>
    private void AbortOurs()
    {
        if (phase != Phase.WaitingForIdle) Abort();
    }

    private void Begin(DateTime now)
    {
        idleSince = null;
        phase = Phase.Starting;
        phaseSince = now;
        if (autoRetainer.IsBusy() == true)
        {
            // Something of AutoRetainer's own is running (retainers, say): let it finish, then ask for the delivery.
            phase = Phase.WaitingForIdle;
            return;
        }
        commands.ProcessCommand(Command);
    }

    /// <summary>Stops AutoRetainer's delivery, the travel and walking it started, and closes its windows.</summary>
    private void Abort()
    {
        autoRetainer.AbortAllTasks();
        lifestream.Abort();
        navigation.StopMoving();
        foreach (var name in DeliveryWindows)
        {
            var addon = ui.Visible(name);
            if (addon != null) addon->Close(true);
        }
    }

    private string Seals()
    {
        var now = GameState.CompanySeals();
        var diff = now - sealsAtStart;
        return diff == 0 ? $"{now:N0} seals" : $"{now:N0} seals, {diff:+#,0;-#,0}";
    }

    private StepOutcome Fail(string message)
    {
        Message = message;
        failed = true;
        return StepOutcome.Failed;
    }
}

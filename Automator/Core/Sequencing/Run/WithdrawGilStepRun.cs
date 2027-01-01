using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Automator.Core.GameData;
using Automator.Core.Selling;
using Automator.Integrations.Navigation;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Component.GUI;
using GameObjectStruct = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;

namespace Automator.Core.Sequencing.Run;

/// <summary>
/// Withdraw Gil: at a summoning bell of the Retainer Location For Buy/Sell, takes each retainer's gil above the amount the
/// Settings say to leave on it ("Entrust or withdraw gil."), so the character has gil for Buy and the market board.
/// Retainers at or under that amount aren't called. The gil window is checked to be in withdraw mode before
/// anything is moved: a deposit is never made.
/// </summary>
public sealed unsafe class WithdrawGilStepRun : IStepRun
{
    /// <summary>The most gil a character can carry.</summary>
    public const long GilCap = 999_999_999;

    private const string GilWindow = "Bank";
    private const uint AmountInputNode = 32;
    private const uint ProceedButtonNode = 35;
    private const uint CancelButtonNode = 36;

    private static readonly TimeSpan Throttle = TimeSpan.FromMilliseconds(450);
    private static readonly TimeSpan PhaseTimeout = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan WalkTimeout = TimeSpan.FromSeconds(90);
    private const float InteractRange = 3f;

    private enum Phase { Travel, FindBell, Walk, Interact, AtList, OpenRetainer, GilWindow, Withdrawn, LeaveRetainer, LeaveBell, Finished }

    private readonly Func<long> keep;
    private readonly IStepRun? travel;
    private readonly RetainerScreens screens;
    private readonly RetainerExit exit;
    private readonly GameUi ui;
    private readonly NavigationIpc navigation;
    private readonly IObjectTable objects;
    private readonly Action<LogLevel, string> log;
    private readonly RunStats stats;

    private Phase phase;
    private DateTime phaseSince;
    private DateTime nextAction;
    private IGameObject? bell;
    private bool failed;

    private readonly HashSet<string> done = new();
    private string? retainerName;
    private long retainerGilBefore;
    private long gilBefore;
    private long amount;
    private bool amountSet;
    private int swaps;
    private long withdrawn;
    private int retainersEmptied;

    public WithdrawGilStepRun(Func<long> keep, IStepRun? travel, RetainerScreens screens, RetainerExit exit, GameUi ui,
        NavigationIpc navigation, IObjectTable objects, RunStats stats, Action<LogLevel, string> log)
    {
        this.keep = keep;
        this.travel = travel;
        this.screens = screens;
        this.exit = exit;
        this.ui = ui;
        this.navigation = navigation;
        this.objects = objects;
        this.log = log;
        this.stats = stats;
    }

    public string Status { get; private set; } = "";
    public string? Message { get; private set; }

    // ---------------------------------------------------------------- lifecycle

    public void Start(DateTime now)
    {
        failed = false;
        done.Clear();
        if (GameState.Gil() >= GilCap)
        {
            Message = "Withdraw Gil: already carrying the most gil a character can.";
            Enter(Phase.Finished, now);
            return;
        }
        if (travel != null)
        {
            travel.Start(now);
            Enter(Phase.Travel, now);
        }
        else
        {
            Enter(Phase.FindBell, now);
        }
    }

    public StepOutcome Tick(DateTime now)
    {
        if (failed) return StepOutcome.Failed;
        if (phase == Phase.Finished) return StepOutcome.Done;
        if (exit.IsActive) return StepOutcome.Running;
        if (phase != Phase.Travel && now < nextAction) return StepOutcome.Running;

        try
        {
            return phase switch
            {
                Phase.Travel => TickTravel(now),
                Phase.FindBell => TickFindBell(now),
                Phase.Walk => TickWalk(now),
                Phase.Interact => TickInteract(now),
                Phase.AtList => TickAtList(now),
                Phase.OpenRetainer => TickOpenRetainer(now),
                Phase.GilWindow => TickGilWindow(now),
                Phase.Withdrawn => TickWithdrawn(now),
                Phase.LeaveRetainer => TickLeaveRetainer(now),
                _ => TickLeaveBell(now),
            };
        }
        catch (Exception ex)
        {
            return Fail($"Withdrawing gil hit an error: {ex.Message}");
        }
    }

    public void Pause()
    {
        if (phase == Phase.Travel) travel?.Pause();
        navigation.StopMoving();
        CancelGilWindow();
        if (screens.AtBell) exit.Begin();
    }

    /// <summary>
    /// Starts over at the bell: the retainers' gil is read again. The character may have been moved while paused, so
    /// the way to the bell is always checked.
    /// </summary>
    public void Resume(DateTime now)
    {
        if (phase == Phase.Finished) return;
        // Only the leaving was left.
        if (phase == Phase.LeaveBell)
        {
            Enter(Phase.LeaveBell, now);
            return;
        }
        if (travel != null)
        {
            travel.Start(now);
            Enter(Phase.Travel, now);
        }
        else
        {
            Enter(Phase.FindBell, now);
        }
    }

    public void Stop()
    {
        if (phase == Phase.Travel) travel?.Stop();
        navigation.StopMoving();
        CancelGilWindow();
        if (screens.AtBell) exit.Begin();
    }

    // ---------------------------------------------------------------- getting to the bell

    private StepOutcome TickTravel(DateTime now)
    {
        var outcome = travel!.Tick(now);
        Status = travel.Status;
        if (outcome == StepOutcome.Running) return outcome;
        if (outcome == StepOutcome.Failed) return Fail(travel.Message ?? "Couldn't get to the retainer location.");
        Enter(Phase.FindBell, now);
        return StepOutcome.Running;
    }

    private StepOutcome TickFindBell(DateTime now)
    {
        Status = "Looking for a summoning bell";
        if (ui.Ready("RetainerList") != null)
        {
            Enter(Phase.AtList, now);
            return StepOutcome.Running;
        }
        var me = objects.LocalPlayer;
        if (me == null) return StepOutcome.Running;
        bell = objects
            .Where(o => o.ObjectKind is ObjectKind.EventObj or ObjectKind.HousingEventObject && o.IsTargetable
                        && string.Equals(o.Name.TextValue, screens.Texts.BellName, StringComparison.OrdinalIgnoreCase))
            .OrderBy(o => Vector3.DistanceSquared(o.Position, me.Position))
            .FirstOrDefault();
        if (bell != null)
        {
            Enter(Phase.Walk, now);
            return StepOutcome.Running;
        }
        return now - phaseSince > TimeSpan.FromSeconds(10)
            ? Fail("No summoning bell near the character. Is there one at the Retainer Location For Buy/Sell?")
            : StepOutcome.Running;
    }

    private StepOutcome TickWalk(DateTime now)
    {
        var me = objects.LocalPlayer;
        if (me == null || bell == null) return StepOutcome.Running;
        var distance = Vector3.Distance(me.Position, bell.Position);
        Status = $"Walking to the summoning bell ({distance:0.0} y)";
        if (distance <= InteractRange)
        {
            navigation.StopMoving();
            Enter(Phase.Interact, now);
            return StepOutcome.Running;
        }
        if (now - phaseSince > WalkTimeout) return Fail("Couldn't reach the summoning bell.");
        if (!navigation.Moving)
        {
            if (!navigation.MoveCloseTo(bell.Position, InteractRange - 0.5f) && now - phaseSince > TimeSpan.FromSeconds(5))
                return Fail($"Couldn't walk to the summoning bell: is MappingTheRealm loaded? ({NavigationRules.Feed})");
            Wait(now, 1500);
        }
        return StepOutcome.Running;
    }

    private StepOutcome TickInteract(DateTime now)
    {
        Status = "Opening the summoning bell";
        if (ui.Ready("RetainerList") != null)
        {
            Enter(Phase.AtList, now);
            return StepOutcome.Running;
        }
        if (now - phaseSince > PhaseTimeout) return Fail("The summoning bell didn't open.");
        if (!screens.AtBell && bell != null)
        {
            TargetSystem.Instance()->InteractWithObject((GameObjectStruct*)bell.Address);
            Wait(now, 2000);
        }
        return StepOutcome.Running;
    }

    // ---------------------------------------------------------------- retainers

    /// <summary>The next retainer holding more than the amount to leave, or the bell is done.</summary>
    private StepOutcome TickAtList(DateTime now)
    {
        var addon = ui.Ready("RetainerList");
        if (addon == null)
        {
            if (now - phaseSince > PhaseTimeout) return Fail("The retainer list didn't open.");
            return StepOutcome.Running;
        }

        var retainers = RetainerGil();
        if (retainers.Count == 0)
            return now - phaseSince > PhaseTimeout ? Fail("No retainers to withdraw gil from.") : StepOutcome.Running;

        var leave = Math.Max(0, keep());
        var room = GilCap - GameState.Gil();
        var next = retainers.FirstOrDefault(r => !done.Contains(r.Name) && r.Gil > leave);
        if (next.Name == null || room <= 0)
        {
            if (room <= 0) log(LogLevel.Info, "Carrying the most gil a character can; leaving the rest with the retainers");
            Enter(Phase.LeaveBell, now);
            return StepOutcome.Running;
        }

        retainerName = next.Name;
        retainerGilBefore = next.Gil;
        amount = Math.Min(next.Gil - leave, room);
        amountSet = false;
        swaps = 0;
        done.Add(next.Name);
        Status = $"Calling {retainerName}";
        GameUi.Fire(addon,
        [
            new AtkValue { Type = AtkValueType.Int, Int = 2 },
            new AtkValue { Type = AtkValueType.UInt, UInt = (uint)next.Index },
            new AtkValue { Type = AtkValueType.Undefined },
            new AtkValue { Type = AtkValueType.Undefined },
        ]);
        Wait(now, 600);
        Enter(Phase.OpenRetainer, now);
        return StepOutcome.Running;
    }

    /// <summary>Through the retainer's greeting to its menu, then "Entrust or withdraw gil.".</summary>
    private StepOutcome TickOpenRetainer(DateTime now)
    {
        Status = $"Opening {retainerName}'s gil";
        if (ui.Ready(GilWindow) != null)
        {
            Enter(Phase.GilWindow, now);
            return StepOutcome.Running;
        }
        if (now - phaseSince > PhaseTimeout) return Fail($"{retainerName}'s gil window didn't open.");

        var talk = ui.Ready("Talk");
        if (talk != null)
        {
            GameUi.ClickThrough(talk);
            Wait(now);
            return StepOutcome.Running;
        }
        var menu = ui.Ready("SelectString");
        if (menu != null)
        {
            var entries = GameUi.SelectStringEntries(menu);
            var index = GameUi.Find(entries, screens.Texts.EntrustGil);
            if (index < 0) return Fail($"{retainerName}'s menu has no \"{screens.Texts.EntrustGil}\" ({string.Join(" | ", entries)}).");
            GameUi.Fire(menu, index);
            Wait(now, 600);
        }
        return StepOutcome.Running;
    }

    /// <summary>Checks it's in withdraw mode, sets the amount, and proceeds.</summary>
    private StepOutcome TickGilWindow(DateTime now)
    {
        var addon = ui.Ready(GilWindow);
        if (addon == null)
        {
            if (now - phaseSince > PhaseTimeout) return Fail($"{retainerName}'s gil window closed.");
            return StepOutcome.Running;
        }
        Status = $"Withdrawing {amount:N0} gil from {retainerName}";
        var input = AmountInput(addon);
        if (input == null) return Fail("Couldn't find the amount box in the gil window.");

        // Withdrawing, the most the box takes is the retainer's gil; depositing, it's the character's.
        var max = (long)input->Data.Max;
        var mine = GameState.Gil();
        if (mine == retainerGilBefore)
        {
            // Both hold the same: the box's limit can't tell withdrawing from entrusting, so don't risk entrusting.
            CancelGilWindow();
            log(LogLevel.Warning, $"Left {retainerName}'s gil alone this time: you both hold {mine:N0} gil, so Automator can't " +
                                  "tell whether the gil window is withdrawing or entrusting");
            Enter(Phase.LeaveRetainer, now);
            return StepOutcome.Running;
        }
        if (max != retainerGilBefore && max == mine)
        {
            if (++swaps > 2) return Fail("The gil window wouldn't switch to withdrawing.");
            GameUi.Fire(addon, [new AtkValue { Type = AtkValueType.Int, Int = 2 }, new AtkValue { Type = AtkValueType.Undefined }]);
            Wait(now, 600);
            return StepOutcome.Running;
        }
        if (max != retainerGilBefore)
        {
            CancelGilWindow();
            log(LogLevel.Warning, $"Left {retainerName}'s gil alone: the gil window shows a different amount ({max:N0}) than the retainer has ({retainerGilBefore:N0})");
            Enter(Phase.LeaveRetainer, now);
            return StepOutcome.Running;
        }

        if (!amountSet)
        {
            GameUi.Fire(addon, [new AtkValue { Type = AtkValueType.Int, Int = 3 }, new AtkValue { Type = AtkValueType.UInt, UInt = (uint)amount }]);
            amountSet = true;
            Wait(now, 500);
            return StepOutcome.Running;
        }
        if (input->Value != amount)
        {
            if (now - phaseSince > TimeSpan.FromSeconds(5))
            {
                CancelGilWindow();
                log(LogLevel.Warning, $"Left {retainerName}'s gil alone: the amount box wouldn't take {amount:N0}");
                Enter(Phase.LeaveRetainer, now);
            }
            return StepOutcome.Running;
        }

        gilBefore = mine;
        if (!GameUi.ClickButton(addon, ProceedButtonNode)) return Fail("Couldn't press Proceed in the gil window.");
        Enter(Phase.Withdrawn, now);
        Wait(now, 500);
        return StepOutcome.Running;
    }

    private StepOutcome TickWithdrawn(DateTime now)
    {
        var gained = GameState.Gil() - gilBefore;
        if (gained > 0)
        {
            withdrawn += gained;
            stats.Withdraw(gained);
            retainersEmptied++;
            log(LogLevel.Success, $"Withdrew {gained:N0} gil from {retainerName} (left {retainerGilBefore - gained:N0}; you have {GameState.Gil():N0})");
            Enter(Phase.LeaveRetainer, now);
            return StepOutcome.Running;
        }
        if (now - phaseSince < TimeSpan.FromSeconds(6)) return StepOutcome.Running;
        CancelGilWindow();
        log(LogLevel.Warning, $"Withdrawing from {retainerName} didn't go through");
        Enter(Phase.LeaveRetainer, now);
        return StepOutcome.Running;
    }

    private StepOutcome TickLeaveRetainer(DateTime now)
    {
        Status = $"Dismissing {retainerName}";
        if (CancelGilWindow())
        {
            Wait(now);
            return StepOutcome.Running;
        }
        if (screens.Leave(now, closeList: false) == null)
        {
            Enter(Phase.AtList, now);
            return StepOutcome.Running;
        }
        return now - phaseSince > PhaseTimeout ? Fail($"Couldn't get back to the retainer list from {retainerName}.") : StepOutcome.Running;
    }

    private StepOutcome TickLeaveBell(DateTime now)
    {
        Status = "Leaving the summoning bell";
        if (screens.Leave(now, closeList: true) != null && now - phaseSince < PhaseTimeout) return StepOutcome.Running;
        Message = withdrawn > 0
            ? $"Withdraw Gil: {withdrawn:N0} gil from {retainersEmptied} retainer{(retainersEmptied == 1 ? "" : "s")} (you have {GameState.Gil():N0})."
            : $"Withdraw Gil: no retainer had more than {Math.Max(0, keep()):N0} gil.";
        Enter(Phase.Finished, now);
        return StepOutcome.Done;
    }

    // ---------------------------------------------------------------- helpers

    /// <summary>Each retainer's gil, in the bell's order.</summary>
    private static List<(int Index, string Name, long Gil)> RetainerGil()
    {
        var result = new List<(int, string, long)>();
        var rm = RetainerManager.Instance();
        if (rm == null) return result;
        var count = rm->GetRetainerCount();
        for (uint i = 0; i < count; i++)
        {
            var r = rm->GetRetainerBySortedIndex(i);
            if (r == null || r->RetainerId == 0) continue;
            fixed (byte* name = r->Name)
                result.Add(((int)i, GameUi.Text(name), r->Gil));
        }
        return result;
    }

    private static AtkComponentNumericInput* AmountInput(AtkUnitBase* addon)
    {
        var node = addon->GetComponentNodeById(AmountInputNode);
        return node == null ? null : node->GetAsAtkComponentNumericInput();
    }

    /// <summary>Closes the gil window without moving anything, if it's open. True when it was.</summary>
    private bool CancelGilWindow()
    {
        var addon = ui.Ready(GilWindow);
        if (addon == null) return false;
        if (!GameUi.ClickButton(addon, CancelButtonNode)) addon->Close(true);
        return true;
    }

    private StepOutcome Fail(string message)
    {
        Message = message;
        failed = true;
        navigation.StopMoving();
        CancelGilWindow();
        if (screens.AtBell) exit.Begin();
        return StepOutcome.Failed;
    }

    private void Enter(Phase next, DateTime now)
    {
        phase = next;
        phaseSince = now;
    }

    private void Wait(DateTime now, int ms = 0) => nextAction = now + (ms > 0 ? TimeSpan.FromMilliseconds(ms) : Throttle);
}

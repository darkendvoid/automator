using System;
using System.Linq;
using System.Numerics;
using Automator.Core.GameData;
using Automator.Integrations.Vnavmesh;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using Lumina.Excel;
using GameObjectStruct = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;

namespace Automator.Core.Sequencing.Run;

/// <summary>
/// From inside the FC house into its workshop, on foot: walks to the "entrance to additional chambers", uses it
/// and picks "Move to the company workshop". Saves a teleport when the character is already in the house (after
/// buying from the house staff, say). Done straight away when already in the workshop; fails when not in the
/// house, or the house has no workshop, so the caller can fall back to Lifestream.
/// </summary>
public sealed unsafe class EnterWorkshopRun : IStepRun
{
    /// <summary>EObj rows of the "entrance to additional chambers", one per house size.</summary>
    private static readonly uint[] ChamberEntrances = [2004353, 2004624, 2004625, 2004626, 2008126, 2011571];

    private const float InteractRange = 3f;
    private static readonly TimeSpan PhaseTimeout = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan WalkTimeout = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan MeshLimit = TimeSpan.FromMinutes(3);
    private static readonly TimeSpan Settle = TimeSpan.FromSeconds(2);

    private enum Phase { Find, Walk, Interact, Entering }

    private readonly IObjectTable objects;
    private readonly VnavmeshIpc vnavmesh;
    private readonly GameUi ui;
    private readonly ICondition condition;
    private readonly IClientState clientState;
    private readonly string moveToWorkshop;

    private Phase phase;
    private DateTime phaseSince;
    private DateTime nextAction;
    private DateTime? meshSince;
    private DateTime? arrivedAt;
    private int tries;
    private bool failed;
    private bool done;

    public EnterWorkshopRun(IObjectTable objects, VnavmeshIpc vnavmesh, GameUi ui, ICondition condition, IClientState clientState, IDataManager data)
    {
        this.objects = objects;
        this.vnavmesh = vnavmesh;
        this.ui = ui;
        this.condition = condition;
        this.clientState = clientState;
        moveToWorkshop = ReadMenuEntry(data);
    }

    public string Status { get; private set; } = "";
    public string? Message { get; private set; }

    public void Start(DateTime now)
    {
        failed = false;
        done = false;
        tries = 0;
        meshSince = null;
        arrivedAt = null;
        if (HouseState.InWorkshop(clientState))
        {
            Message = "In the FC Workshop.";
            done = true;
            return;
        }
        Enter(Phase.Find, now);
    }

    public StepOutcome Tick(DateTime now)
    {
        if (failed) return StepOutcome.Failed;
        if (done) return StepOutcome.Done;
        if (now < nextAction) return StepOutcome.Running;

        switch (phase)
        {
            case Phase.Find:
            {
                Status = "Looking for the way into the workshop";
                if (!HouseState.InFcHouse(clientState)) return Fail("Not in the FC House.");
                if (Entrance() != null)
                {
                    Enter(Phase.Walk, now);
                    return StepOutcome.Running;
                }
                return now - phaseSince > TimeSpan.FromSeconds(10)
                    ? Fail("Couldn't find the entrance to additional chambers in the house.")
                    : StepOutcome.Running;
            }

            case Phase.Walk:
            {
                var me = objects.LocalPlayer;
                var entrance = Entrance();
                if (now - phaseSince > WalkTimeout) return Fail("Couldn't walk to the entrance to additional chambers.");
                if (me == null || entrance == null) return StepOutcome.Running;
                var distance = Vector3.Distance(me.Position, entrance.Position);
                Status = $"Walking to the workshop entrance ({distance:0.0} y)";
                if (distance <= InteractRange)
                {
                    vnavmesh.StopMoving();
                    Enter(Phase.Interact, now);
                    return StepOutcome.Running;
                }
                if (vnavmesh.MeshProgress != null)
                {
                    meshSince ??= now;
                    if (now - meshSince > MeshLimit) return Fail("vnavmesh didn't finish mapping the house.");
                    Status = "Waiting for vnavmesh to map the house";
                    phaseSince = phaseSince.AddMilliseconds(500);
                    Wait(now, 500);
                    return StepOutcome.Running;
                }
                if (!vnavmesh.Moving) vnavmesh.MoveCloseTo(entrance.Position, InteractRange - 1f);
                Wait(now, 1000);
                return StepOutcome.Running;
            }

            case Phase.Interact:
            {
                Status = "Going into the workshop";
                // Anything that asks Yes/No here (buying chambers or a workshop) gets No.
                var yesno = ui.Ready("SelectYesno");
                if (yesno != null)
                {
                    var question = GameUi.YesNoPrompt(yesno);
                    GameUi.Fire(yesno, 1);
                    return Fail($"The entrance asked something unexpected (\"{question}\"), answered No.");
                }
                var menu = ui.Ready("SelectString");
                if (menu != null)
                {
                    var entries = GameUi.SelectStringEntries(menu);
                    var index = entries.FindIndex(e => string.Equals(e.Trim(), moveToWorkshop, StringComparison.OrdinalIgnoreCase));
                    if (index < 0)
                    {
                        menu->Close(true);
                        return Fail($"The entrance doesn't offer \"{moveToWorkshop}\" (this house may have no workshop).");
                    }
                    GameUi.Fire(menu, index);
                    Enter(Phase.Entering, now);
                    Wait(now, 1000);
                    return StepOutcome.Running;
                }
                if (now - phaseSince > PhaseTimeout || tries >= 4) return Fail("The entrance to additional chambers didn't respond.");
                var entrance = Entrance();
                if (entrance != null && !condition[ConditionFlag.OccupiedInEvent])
                {
                    tries++;
                    TargetSystem.Instance()->InteractWithObject((GameObjectStruct*)entrance.Address, false);
                }
                Wait(now, 2000);
                return StepOutcome.Running;
            }

            default: // Entering
            {
                Status = "Going into the FC Workshop";
                var zoning = condition[ConditionFlag.BetweenAreas] || condition[ConditionFlag.BetweenAreas51];
                if (zoning || !HouseState.InWorkshop(clientState))
                {
                    arrivedAt = null;
                    return now - phaseSince > PhaseTimeout ? Fail("Didn't get from the house into the workshop.") : StepOutcome.Running;
                }
                arrivedAt ??= now;
                if (now - arrivedAt < Settle) return StepOutcome.Running;
                Message = "In the FC Workshop (walked in from the house).";
                done = true;
                return StepOutcome.Done;
            }
        }
    }

    public void Pause() => vnavmesh.StopMoving();

    public void Resume(DateTime now) => Start(now);

    public void Stop() => vnavmesh.StopMoving();

    private IGameObject? Entrance()
    {
        var me = objects.LocalPlayer;
        return objects
            .Where(o => o.ObjectKind == ObjectKind.EventObj && ChamberEntrances.Contains(o.BaseId) && o.IsTargetable)
            .OrderBy(o => me == null ? 0 : Vector3.DistanceSquared(o.Position, me.Position))
            .FirstOrDefault();
    }

    private StepOutcome Fail(string message)
    {
        Message = message;
        failed = true;
        vnavmesh.StopMoving();
        return StepOutcome.Failed;
    }

    private void Enter(Phase next, DateTime now)
    {
        phase = next;
        phaseSince = now;
    }

    private void Wait(DateTime now, int ms) => nextAction = now + TimeSpan.FromMilliseconds(ms);

    /// <summary>"Move to the company workshop", in the client's language.</summary>
    private static string ReadMenuEntry(IDataManager data)
    {
        const string fallback = "Move to the company workshop";
        try
        {
            var text = data.GetExcelSheet<RawRow>(name: "custom/001/CmnDefHousingPersonalRoomEntrance_00178").GetRow(11).ReadStringColumn(1).ExtractText();
            return text.Length > 0 ? text.Trim() : fallback;
        }
        catch
        {
            return fallback;
        }
    }
}

/// <summary>
/// Tries one run, and when it fails, reports why and makes and runs the other instead (e.g. walking into the
/// workshop, else Lifestream).
/// </summary>
public sealed class FallbackRun : IStepRun
{
    private readonly IStepRun first;
    private readonly Func<IStepRun> makeOther;
    private readonly Action<string> report;
    private IStepRun current;
    private bool fellBack;

    public FallbackRun(IStepRun first, Func<IStepRun> makeOther, Action<string> report)
    {
        this.first = first;
        this.makeOther = makeOther;
        this.report = report;
        current = first;
    }

    public string Status => current.Status;
    public string? Message => current.Message;

    public void Start(DateTime now) => current.Start(now);

    public StepOutcome Tick(DateTime now)
    {
        var outcome = current.Tick(now);
        if (outcome != StepOutcome.Failed || fellBack) return outcome;
        report(first.Message ?? "It didn't work.");
        fellBack = true;
        current = makeOther();
        current.Start(now);
        return StepOutcome.Running;
    }

    public void Pause() => current.Pause();

    public void Resume(DateTime now) => current.Resume(now);

    public void Stop() => current.Stop();
}

using System;
using System.Linq;
using System.Numerics;
using Automator.Core.GameData;
using Automator.Integrations.Navigation;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using Lumina.Excel;
using GameObjectStruct = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;

namespace Automator.Core.Sequencing.Run;

/// <summary>
/// From the FC workshop into the house itself: walks to the workshop exit (or the stairway to the main hall), uses it and answers "Leave the
/// company workshop?" with Yes. Done straight away when already in the house.
/// </summary>
public sealed unsafe class LeaveWorkshopRun : IStepRun
{
    /// <summary>
    /// EObj rows of the ways out of the workshop into the house, both running the CmnDefHousingWorkshopExit
    /// talk ("Leave the company workshop?"): the "workshop exit" door and the "stairway to main hall".
    /// </summary>
    private static readonly uint[] WorkshopExits = [2002502, 2005124];

    private const float InteractRange = 3f;
    private static readonly TimeSpan PhaseTimeout = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan WalkTimeout = TimeSpan.FromSeconds(60);

    /// <summary>The most to wait for the workshop's navmesh.</summary>
    private static readonly TimeSpan MeshLimit = TimeSpan.FromMinutes(3);

    private DateTime? meshSince;
    private static readonly TimeSpan Settle = TimeSpan.FromSeconds(2);

    private enum Phase { Find, Walk, Interact, Leaving }

    private readonly IObjectTable objects;
    private readonly NavigationIpc navigation;
    private readonly GameUi ui;
    private readonly ICondition condition;
    private readonly IClientState clientState;
    private readonly string prompt;

    private Phase phase;
    private DateTime phaseSince;
    private DateTime nextAction;
    private DateTime? arrivedAt;
    private int tries;
    private bool failed;
    private bool done;

    public LeaveWorkshopRun(IObjectTable objects, NavigationIpc navigation, GameUi ui, ICondition condition, IClientState clientState, IDataManager data)
    {
        this.objects = objects;
        this.navigation = navigation;
        this.ui = ui;
        this.condition = condition;
        this.clientState = clientState;
        prompt = ReadPrompt(data);
    }

    public string Status { get; private set; } = "";
    public string? Message { get; private set; }

    public void Start(DateTime now)
    {
        // Resume starts over too: the earlier attempt's clocks don't carry over.
        failed = false;
        meshSince = null;
        arrivedAt = null;
        if (HouseState.InFcHouse(clientState))
        {
            Message = "In the FC House.";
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
                Status = "Looking for the workshop exit";
                if (!HouseState.InWorkshop(clientState))
                    return Fail("Not in the FC workshop, so there's no way into the house from here.");
                if (Exit() != null)
                {
                    Enter(Phase.Walk, now);
                    return StepOutcome.Running;
                }
                return now - phaseSince > TimeSpan.FromSeconds(10) ? Fail("Couldn't find the workshop exit.") : StepOutcome.Running;
            }

            case Phase.Walk:
            {
                var me = objects.LocalPlayer;
                var exit = Exit();
                if (now - phaseSince > WalkTimeout) return Fail("Couldn't walk to the workshop exit.");
                if (me == null || exit == null) return StepOutcome.Running;
                var distance = Vector3.Distance(me.Position, exit.Position);
                Status = $"Walking to the workshop exit ({distance:0.0} y)";
                if (distance <= InteractRange)
                {
                    navigation.StopMoving();
                    Enter(Phase.Interact, now);
                    return StepOutcome.Running;
                }
                if (navigation.MeshProgress != null)
                {
                    meshSince ??= now;
                    if (now - meshSince > MeshLimit) return Fail($"{navigation.Name} didn't finish mapping the workshop.");
                    Status = $"Waiting for {navigation.Name} to map the workshop";
                    phaseSince = phaseSince.AddMilliseconds(500);
                    Wait(now, 500);
                    return StepOutcome.Running;
                }
                if (now - phaseSince > WalkTimeout) return Fail("Couldn't walk to the workshop exit.");
                if (!navigation.Moving) navigation.MoveCloseTo(exit.Position, InteractRange - 1f);
                Wait(now, 1000);
                return StepOutcome.Running;
            }

            case Phase.Interact:
            {
                Status = "Leaving the workshop";
                var yesno = ui.Ready("SelectYesno");
                if (yesno != null)
                {
                    var question = GameUi.YesNoPrompt(yesno);
                    var ours = GameUi.SameText(question, prompt);
                    GameUi.Fire(yesno, ours ? 0 : 1);
                    if (!ours) return Fail($"Using the workshop exit asked something unexpected (\"{question}\"), answered No.");
                    Enter(Phase.Leaving, now);
                    Wait(now, 1000);
                    return StepOutcome.Running;
                }
                if (now - phaseSince > PhaseTimeout || tries >= 4) return Fail("The workshop exit didn't respond.");
                var exit = Exit();
                if (exit != null && !condition[ConditionFlag.OccupiedInEvent])
                {
                    tries++;
                    TargetSystem.Instance()->InteractWithObject((GameObjectStruct*)exit.Address, false);
                }
                Wait(now, 2000);
                return StepOutcome.Running;
            }

            default: // Leaving
            {
                Status = "Going into the FC House";
                var zoning = condition[ConditionFlag.BetweenAreas] || condition[ConditionFlag.BetweenAreas51];
                if (zoning || !HouseState.InFcHouse(clientState))
                {
                    arrivedAt = null;
                    return now - phaseSince > PhaseTimeout ? Fail("Didn't get from the workshop into the house.") : StepOutcome.Running;
                }
                arrivedAt ??= now;
                if (now - arrivedAt < Settle) return StepOutcome.Running;
                Message = "In the FC House.";
                done = true;
                return StepOutcome.Done;
            }
        }
    }

    public void Pause() => navigation.StopMoving();

    public void Resume(DateTime now)
    {
        tries = 0;
        Start(now);
    }

    public void Stop() => navigation.StopMoving();

    private IGameObject? Exit()
    {
        var me = objects.LocalPlayer;
        return objects
            .Where(o => o.ObjectKind == ObjectKind.EventObj && WorkshopExits.Contains(o.BaseId) && o.IsTargetable)
            .OrderBy(o => me == null ? 0 : Vector3.DistanceSquared(o.Position, me.Position))
            .FirstOrDefault();
    }

    private StepOutcome Fail(string message)
    {
        Message = message;
        failed = true;
        navigation.StopMoving();
        return StepOutcome.Failed;
    }

    private void Enter(Phase next, DateTime now)
    {
        phase = next;
        phaseSince = now;
    }

    private void Wait(DateTime now, int ms) => nextAction = now + TimeSpan.FromMilliseconds(ms);

    /// <summary>"Leave the company workshop?", in the client's language.</summary>
    private static string ReadPrompt(IDataManager data)
    {
        const string fallback = "Leave the company workshop?";
        try
        {
            var text = data.GetExcelSheet<RawRow>(name: "custom/002/CmnDefHousingWorkshopExit_00225").GetRow(0).ReadStringColumn(1).ExtractText();
            return text.Length > 0 ? text : fallback;
        }
        catch
        {
            return fallback;
        }
    }
}

using System;
using System.Linq;
using Automator.Core.GameData;
using Automator.Integrations.Lifestream;
using Automator.Integrations.Vnavmesh;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;

namespace Automator.Core.Sequencing.Run;

/// <summary>Where Automator can send the character with Lifestream (before crafting, to a retainer bell).</summary>
public enum Destination
{
    FcWorkshop,
}

public static class DestinationText
{
    public static string Name(Destination t) => t switch
    {
        Destination.FcWorkshop => "FC Workshop",
        _ => t.ToString(),
    };
}

/// <summary>
/// Sends the character somewhere with Lifestream (for now the FC workshop, <c>/li ws</c>) and waits until it
/// has arrived and Lifestream is done. Before each try it closes crafting and gathering windows and stops
/// any movement; after <see cref="MaxTries"/> failed tries the step fails. Nothing happens when the
/// character is already there.
/// </summary>
public sealed class TravelStepRun : IStepRun
{
    public const int MaxTries = 3;

    private static readonly TimeSpan TryTimeout = TimeSpan.FromMinutes(3);
    private static readonly TimeSpan StartGrace = TimeSpan.FromSeconds(10);

    /// <summary>
    /// How long the trip must have been completely quiet (Lifestream idle, no path, no zone change, the
    /// character standing still and not casting) before it counts as Lifestream having given up. Lifestream
    /// reports itself idle for moments between its own tasks, so idle alone means nothing.
    /// </summary>
    private static readonly TimeSpan QuietToGiveUp = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan PrepareLimit = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan Settle = TimeSpan.FromSeconds(2);

    private enum Phase { Preparing, Travelling, Arriving }

    private readonly LifestreamIpc lifestream;
    private readonly VnavmeshIpc vnavmesh;
    private readonly GameWindows windows;
    private readonly PlayerReadiness readiness;
    private readonly IClientState clientState;
    private readonly ICondition condition;
    private readonly Destination destination;
    private readonly Action<LogLevel, string> log;

    private Phase phase;
    private DateTime phaseSince;
    private int tries;
    private bool seenBusy;
    private DateTime? arrivedAt;
    private DateTime? quietSince;
    private uint lastTerritory;

    public TravelStepRun(LifestreamIpc lifestream, VnavmeshIpc vnavmesh, GameWindows windows, PlayerReadiness readiness,
        IClientState clientState, ICondition condition, Destination destination, Action<LogLevel, string> log)
    {
        this.lifestream = lifestream;
        this.vnavmesh = vnavmesh;
        this.windows = windows;
        this.readiness = readiness;
        this.clientState = clientState;
        this.condition = condition;
        this.destination = destination;
        this.log = log;
    }

    private string Where => DestinationText.Name(destination);

    public string Status { get; private set; } = "";
    public string? Message { get; private set; }

    public void Start(DateTime now)
    {
        Status = $"Going to the {Where}";
        if (IsThere())
        {
            Enter(Phase.Arriving, now);
            return;
        }
        if (lifestream.HasFreeCompanyHouse == false)
        {
            Message = "Teleport Prior To Crafting: this character's Free Company has no house, so there's no workshop to go to.";
            return;
        }
        BeginTry(now);
    }

    public StepOutcome Tick(DateTime now)
    {
        if (Message != null) return StepOutcome.Failed;
        readiness.Track(now);

        var busy = lifestream.Busy;
        if (busy == null)
        {
            Message = "Lifestream stopped answering (unloaded?).";
            return StepOutcome.Failed;
        }

        switch (phase)
        {
            case Phase.Preparing:
            {
                // Clear the way: windows closed, nothing moving, then go (or go anyway after a while).
                var waitingOn = windows.CloseCraftingAndGathering(now) ?? readiness.Blocker(now);
                if (waitingOn != null && now - phaseSince < PrepareLimit)
                {
                    Status = $"Before teleporting to the {Where}: {waitingOn}";
                    return StepOutcome.Running;
                }
                Status = $"Going to the {Where} (try {tries} of {MaxTries})";
                if (!lifestream.Execute(Command))
                {
                    Message = "Lifestream didn't take the travel command (is it enabled?).";
                    return StepOutcome.Failed;
                }
                seenBusy = false;
                quietSince = null;
                lastTerritory = clientState.TerritoryType;
                Enter(Phase.Travelling, now);
                return StepOutcome.Running;
            }

            case Phase.Travelling:
            {
                if (IsThere() && busy == false && !BetweenAreas())
                {
                    Enter(Phase.Arriving, now);
                    return StepOutcome.Running;
                }

                // Anything happening at all (Lifestream tasks, a path, a zone change, the character moving,
                // casting a teleport or in a menu) means the trip is still going.
                var territory = clientState.TerritoryType;
                var active = busy == true || BetweenAreas() || vnavmesh.Moving || territory != lastTerritory
                             || readiness.Blocker(now) != null;
                lastTerritory = territory;
                if (active)
                {
                    seenBusy |= busy == true || BetweenAreas() || vnavmesh.Moving;
                    quietSince = null;
                    Status = $"Going to the {Where} (try {tries} of {MaxTries})";
                }
                else
                {
                    quietSince ??= now;
                }

                var quietFor = quietSince is { } q ? now - q : TimeSpan.Zero;
                var gaveUp = quietFor > QuietToGiveUp && (seenBusy || now - phaseSince > StartGrace);
                var tooLong = now - phaseSince > TryTimeout;
                if (!gaveUp && !tooLong) return StepOutcome.Running;
                return Retry(now, tooLong
                    ? $"took over {TryTimeout.TotalMinutes:0} minutes"
                    : $"Lifestream stopped with the character outside the workshop for {QuietToGiveUp.TotalSeconds:0} seconds");
            }

            default: // Arriving
            {
                if (!IsThere() || busy == true || BetweenAreas())
                {
                    arrivedAt = null;
                    return StepOutcome.Running;
                }
                arrivedAt ??= now;
                if (now - arrivedAt < Settle) return StepOutcome.Running;
                Message = tries == 0 ? $"Already in the {Where}." : $"In the {Where}.";
                return StepOutcome.Done;
            }
        }
    }

    public void Pause()
    {
        if (phase == Phase.Travelling) lifestream.Abort();
    }

    public void Resume(DateTime now)
    {
        // Start the interrupted try over, without counting it as a failure.
        if (phase != Phase.Travelling) return;
        tries--;
        BeginTry(now);
    }

    public void Stop()
    {
        if (phase == Phase.Travelling) lifestream.Abort();
    }

    private StepOutcome Retry(DateTime now, string why)
    {
        if (tries >= MaxTries)
        {
            lifestream.Abort();
            Message = $"Couldn't get to the {Where} after {MaxTries} tries ({why}).";
            return StepOutcome.Failed;
        }
        log(LogLevel.Warning, $"Teleport to the {Where} failed ({why}), try {tries} of {MaxTries}; closing windows, stopping movement and trying again");
        BeginTry(now);
        return StepOutcome.Running;
    }

    private void BeginTry(DateTime now)
    {
        tries++;
        lifestream.Abort();
        vnavmesh.StopMoving();
        arrivedAt = null;
        Enter(Phase.Preparing, now);
    }

    private void Enter(Phase next, DateTime now)
    {
        phase = next;
        phaseSince = now;
    }

    private string Command => destination switch
    {
        _ => "ws",
    };

    private bool IsThere() => destination switch
    {
        _ => LifestreamIpc.WorkshopTerritories.Contains(clientState.TerritoryType),
    };

    private bool BetweenAreas() => condition[ConditionFlag.BetweenAreas] || condition[ConditionFlag.BetweenAreas51];
}

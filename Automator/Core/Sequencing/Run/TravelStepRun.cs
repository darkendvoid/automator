using System;
using System.Linq;
using Automator.Core.GameData;
using Automator.Integrations.Lifestream;
using Automator.Integrations.Navigation;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;

namespace Automator.Core.Sequencing.Run;

/// <summary>Where Automator can send the character with Lifestream (before crafting, to a retainer bell).</summary>
public enum Destination
{
    FcWorkshop,
    FcHouse,

    /// <summary>
    /// A summoning bell in a major city, the one in <see cref="Configuration.RetainerCity"/> (a Retainer Location
    /// only, not for crafting). Saved as 2, which was Limsa Lominsa before the other cities.
    /// </summary>
    City,

    /// <summary>A spot recorded in Settings (<see cref="Configuration.CustomLocation"/>), for crafting only.</summary>
    Custom,
}

public static class DestinationText
{
    public static string Name(Destination t) => t switch
    {
        Destination.FcWorkshop => "FC Workshop",
        Destination.FcHouse => "FC House",
        Destination.City => "a city",
        Destination.Custom => "Custom Location",
        _ => t.ToString(),
    };

    /// <summary>The name with the city filled in: "FC Workshop", "Kugane".</summary>
    public static string Name(Destination t, City city) => t == Destination.City ? Cities.Name(city) : Name(t);

    /// <summary>The destinations Teleport Prior To Crafting offers: the Free Company's, or a recorded spot.</summary>
    public static readonly Destination[] ForCrafting = [Destination.FcWorkshop, Destination.FcHouse, Destination.Custom];

    /// <summary>The Free Company's places, which Retainer Location offers besides the cities.</summary>
    public static readonly Destination[] FreeCompany = [Destination.FcWorkshop, Destination.FcHouse];

}

/// <summary>Where in the Free Company house the character is.</summary>
public static unsafe class HouseState
{
    /// <summary>Out in a housing district's ward (not inside a house or the workshop).</summary>
    public static bool InHousingDistrict(IClientState clientState)
        => LifestreamIpc.HousingDistricts.Contains(clientState.TerritoryType);

    public static bool InWorkshop(IClientState clientState)
    {
        var housing = HousingManager.Instance();
        return LifestreamIpc.WorkshopTerritories.Contains(clientState.TerritoryType)
               || (housing != null && housing->IsInWorkshop());
    }

    /// <summary>Inside a house, out of its workshop: the house's own rooms.</summary>
    public static bool InFcHouse(IClientState clientState)
    {
        var housing = HousingManager.Instance();
        return housing != null && housing->IsInside() && !InWorkshop(clientState);
    }
}

/// <summary>
/// One journey with Lifestream: what it's called, how to set off (true when Lifestream took it), and how to
/// tell the character is there. <paramref name="CantGo"/>, when given, explains why it can't be made at all.
/// <paramref name="CantTry"/>, when given, is asked after <paramref name="Go"/> returns false: a reason retrying
/// can't help (the trip fails at once, without the other tries).
/// </summary>
public sealed record Trip(string Name, Func<bool> Go, Func<bool> IsThere, Func<string?>? CantGo = null, Func<string?>? CantTry = null)
{
    /// <summary>
    /// Out in the FC house's ward, at the estate's aetheryte ("Estate Hall (Free Company)", outside the house):
    /// Lifestream's property shortcut for the Free Company house with house entering switched off.
    /// Already standing in a housing district counts as there: every ward has the same Material Supplier, so
    /// nothing is gained by teleporting to the FC house's own ward, and a character without an FC house can still
    /// use it by standing in any ward first.
    /// </summary>
    public static Trip ToFcWard(LifestreamIpc lifestream, IClientState clientState)
        => new("the FC house's ward", () => lifestream.TeleportToFcWard(), () => HouseState.InHousingDistrict(clientState),
            () => lifestream.HasFreeCompanyHouse == false
                ? "this character's Free Company has no house (stand in any housing ward to use the Material Supplier there)."
                : null,
            () => lifestream.FcWardUnavailable
                ? "Lifestream has no shortcut to the FC house's ward; update Lifestream."
                : null);

    /// <summary>
    /// The Lifestream part of the trip to one of the <see cref="Destination"/>s: <c>/li ws</c> to the workshop.
    /// For the FC House that's the first half (already in the house counts as there too); stepping out of the
    /// workshop into the house is <see cref="LeaveWorkshopRun"/>.
    /// </summary>
    public static Trip To(Destination destination, LifestreamIpc lifestream, IClientState clientState)
    {
        string? NoHouse() => lifestream.HasFreeCompanyHouse == false
            ? "this character's Free Company has no house."
            : null;
        return destination switch
        {
            Destination.FcHouse => new Trip("the FC Workshop (on the way into the FC House)", () => lifestream.Execute("ws"),
                () => HouseState.InWorkshop(clientState) || HouseState.InFcHouse(clientState), NoHouse),
            _ => new Trip("the FC Workshop", () => lifestream.Execute("ws"), () => HouseState.InWorkshop(clientState), NoHouse),
        };
    }
}

/// <summary>
/// Makes a <see cref="Trip"/> and waits until the character has arrived and Lifestream is done. Before each
/// try it closes crafting and gathering windows and stops any movement; after <see cref="MaxTries"/> failed
/// tries the step fails. Nothing happens when the character is already there.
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
    /// <summary>
    /// How long Lifestream may say it's busy while nothing happens (the character standing still, not casting,
    /// loading or in a menu, no path) before the try counts as stuck: Lifestream can wait at a door for its own
    /// timeout, most of a minute, without getting in.
    /// </summary>
    private static readonly TimeSpan StuckToGiveUp = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan PrepareLimit = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan Settle = TimeSpan.FromSeconds(2);

    private enum Phase { Preparing, Travelling, Arriving }

    private readonly LifestreamIpc lifestream;
    private readonly NavigationIpc navigation;
    private readonly GameWindows windows;
    private readonly PlayerReadiness readiness;
    private readonly IClientState clientState;
    private readonly ICondition condition;
    private readonly Trip trip;
    private readonly Action<LogLevel, string> log;

    private Phase phase;
    private DateTime phaseSince;
    private int tries;
    private bool seenBusy;
    private DateTime? arrivedAt;
    private DateTime? quietSince;
    private DateTime? stuckSince;
    private DateTime? queuedSince;
    private uint lastTerritory;

    public TravelStepRun(LifestreamIpc lifestream, NavigationIpc navigation, GameWindows windows, PlayerReadiness readiness,
        IClientState clientState, ICondition condition, Trip trip, Action<LogLevel, string> log)
    {
        this.lifestream = lifestream;
        this.navigation = navigation;
        this.windows = windows;
        this.readiness = readiness;
        this.clientState = clientState;
        this.condition = condition;
        this.trip = trip;
        this.log = log;
    }

    private string Where => trip.Name;

    public string Status { get; private set; } = "";
    public string? Message { get; private set; }

    public void Start(DateTime now)
    {
        Status = $"Going to {Where}";
        if (IsThere())
        {
            Enter(Phase.Arriving, now);
            return;
        }
        if (trip.CantGo?.Invoke() is { } why)
        {
            Message = $"Can't go to {Where}: {why}";
            failed = true;
            return;
        }
        BeginTry(now);
    }

    private bool failed;

    public StepOutcome Tick(DateTime now)
    {
        if (failed) return StepOutcome.Failed;
        readiness.Track(now);

        var busy = lifestream.Busy;
        if (busy == null)
        {
            Message = "Lifestream stopped answering (unloaded?).";
            failed = true;
            return StepOutcome.Failed;
        }

        switch (phase)
        {
            case Phase.Preparing:
            {
                if (now < notBefore)
                {
                    Status = $"Going to {Where}: trying again in a moment (try {tries} of {MaxTries})";
                    return StepOutcome.Running;
                }
                // Clear the way: windows closed, nothing moving, then go (or go anyway after a while).
                var waitingOn = windows.CloseCraftingAndGathering(now) ?? readiness.Blocker(now);
                if (waitingOn != null && now - phaseSince < PrepareLimit)
                {
                    Status = $"Before going to {Where}: {waitingOn}";
                    return StepOutcome.Running;
                }
                Status = $"Going to {Where} (try {tries} of {MaxTries})";
                if (!trip.Go())
                {
                    if (trip.CantTry?.Invoke() is { } fatal)
                    {
                        Message = $"Can't go to {Where}: {fatal}";
                        failed = true;
                        return StepOutcome.Failed;
                    }
                    // Lifestream refuses while it's still busy with something; that's a failed try, not the end.
                    return Retry(now, "Lifestream didn't take the travel request");
                }
                seenBusy = false;
                quietSince = null;
                stuckSince = null;
                queuedSince = null;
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

                // In the World Visit queue: the trip is going, however long the queue (up to a limit); cancelling
                // would only lose the place in it.
                if (WorldTravel.Queued(condition))
                {
                    queuedSince ??= now;
                    seenBusy = true;
                    quietSince = null;
                    stuckSince = null;
                    phaseSince = now; // the try's own time limit starts once out of the queue
                    if (now - queuedSince > WorldTravel.QueueLimit)
                        return Retry(now, $"still in the World Visit queue after {WorldTravel.QueueLimit.TotalMinutes:0} minutes");
                    Status = $"Going to {Where}: in the World Visit queue ({(now - queuedSince.Value).TotalMinutes:0} min)";
                    return StepOutcome.Running;
                }
                queuedSince = null;

                // Anything happening at all (Lifestream tasks, a path, a zone change, the character moving,
                // casting a teleport or in a menu) means the trip is still going.
                var territory = clientState.TerritoryType;
                // Lifestream busy with the character standing idle (still, no cast, load, menu or path): stuck.
                var idle = !BetweenAreas() && !navigation.Moving && territory == lastTerritory && readiness.Blocker(now) == null;
                stuckSince = busy == true && idle ? stuckSince ?? now : null;
                if (stuckSince is { } s && now - s > StuckToGiveUp)
                    return Retry(now, $"Lifestream was busy but the character stood still for {StuckToGiveUp.TotalSeconds:0} seconds");
                var active = busy == true || BetweenAreas() || navigation.Moving || territory != lastTerritory
                             || readiness.Blocker(now) != null;
                lastTerritory = territory;
                if (active)
                {
                    seenBusy |= busy == true || BetweenAreas() || navigation.Moving;
                    quietSince = null;
                    Status = $"Going to {Where} (try {tries} of {MaxTries})";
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
                    : $"Lifestream stopped short of it for {QuietToGiveUp.TotalSeconds:0} seconds");
            }

            default: // Arriving
            {
                if (!IsThere() || busy == true || BetweenAreas())
                {
                    arrivedAt = null;
                    if (now - phaseSince > ArriveLimit)
                    {
                        if (!IsThere()) return Retry(now, $"not there after {ArriveLimit.TotalSeconds:0} seconds");
                        // There, but Lifestream is still busy with something else: stop it and carry on.
                        lifestream.Abort();
                        Message = $"Arrived at {Where} (Lifestream was still busy; stopped it).";
                        return StepOutcome.Done;
                    }
                    return StepOutcome.Running;
                }
                arrivedAt ??= now;
                if (now - arrivedAt < Settle) return StepOutcome.Running;
                Message = tries == 0 ? $"Already at {Where}." : $"Arrived at {Where}.";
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
        if (phase == Phase.Arriving)
        {
            // Arrived, but maybe moved away since: go again (not a failed try) rather than wait to be back.
            if (IsThere())
            {
                arrivedAt = null;
                Enter(Phase.Arriving, now);
                return;
            }
            if (tries <= 1)
            {
                tries = 0;
                Start(now);
                return;
            }
            tries--;
            BeginTry(now);
            return;
        }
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
            Message = $"Couldn't get to {Where} after {MaxTries} tries ({why}).";
            failed = true;
            return StepOutcome.Failed;
        }
        log(LogLevel.Warning, $"Going to {Where} failed ({why}), try {tries} of {MaxTries}; closing windows, stopping movement and trying again");
        BeginTry(now);
        return StepOutcome.Running;
    }

    /// <summary>After a failed try, the next one waits this long: whatever got in the way may clear by then.</summary>
    private static readonly TimeSpan RetryPause = TimeSpan.FromSeconds(3);

    /// <summary>The most the Arriving phase waits to settle (there, Lifestream idle, no loading screen).</summary>
    private static readonly TimeSpan ArriveLimit = TimeSpan.FromSeconds(60);

    private DateTime notBefore;

    private void BeginTry(DateTime now)
    {
        notBefore = tries > 0 ? now + RetryPause : now;
        tries++;
        lifestream.Abort();
        navigation.StopMoving();
        arrivedAt = null;
        Enter(Phase.Preparing, now);
    }

    private void Enter(Phase next, DateTime now)
    {
        phase = next;
        phaseSince = now;
    }

    private bool IsThere() => trip.IsThere();

    private bool BetweenAreas() => condition[ConditionFlag.BetweenAreas] || condition[ConditionFlag.BetweenAreas51];
}

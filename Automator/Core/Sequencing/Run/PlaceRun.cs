using System;

namespace Automator.Core.Sequencing.Run;

/// <summary>
/// Makes sure the character is at one named place for one named step, and travels there only when it isn't. Another
/// plugin (or the user) can move the character while the run is paused, so nothing is assumed from before: every
/// Start and Resume looks again. The decision is made on the first Tick rather than in Start, since the caller may
/// still be closing a retainer window after a pause. A trip that ends somewhere else is made once more, then it fails.
/// </summary>
public sealed class PlaceRun : IStepRun
{
    private const int MaxTrips = 2;

    /// <summary>After a trip, the place gets this long to show (objects and windows load a moment after arriving).</summary>
    private static readonly TimeSpan ArriveGrace = TimeSpan.FromSeconds(5);

    private enum Phase { Checking, Travelling, Arriving, Arrived, Failed }

    private readonly string place;
    private readonly string stepName;
    private readonly Func<bool> isThere;
    private readonly Func<IStepRun> travel;
    private readonly Func<string> whereNow;
    private readonly Func<DateTime, string?> notFree;
    private readonly Action<LogLevel, string> log;

    private Phase phase;
    private IStepRun? trip;
    private int trips;
    private DateTime? arrivingSince;

    public PlaceRun(string place, string stepName, Func<bool> isThere, Func<IStepRun> travel, Func<string> whereNow,
        Func<DateTime, string?> notFree, Action<LogLevel, string> log)
    {
        this.place = place;
        this.stepName = stepName;
        this.isThere = isThere;
        this.travel = travel;
        this.whereNow = whereNow;
        this.notFree = notFree;
        this.log = log;
    }

    public string Status { get; private set; } = "";

    /// <summary>Why it failed. Null on success: it has logged that already.</summary>
    public string? Message { get; private set; }

    public void Start(DateTime now)
    {
        trip?.Stop();
        trip = null;
        trips = 0;
        Message = null;
        phase = Phase.Checking;
        Status = $"Checking the character is at {place}";
    }

    public StepOutcome Tick(DateTime now) => phase switch
    {
        Phase.Checking => Check(now),
        Phase.Travelling => TickTrip(now),
        Phase.Arriving => TickArriving(now),
        Phase.Arrived => StepOutcome.Done,
        _ => StepOutcome.Failed,
    };

    public void Pause()
    {
        if (phase == Phase.Travelling) trip?.Pause();
    }

    public string? Pausing(DateTime now) => phase == Phase.Travelling ? trip?.Pausing(now) : null;

    /// <summary>Starts over with a fresh trip: the character may be anywhere by now.</summary>
    public void Resume(DateTime now) => Start(now);

    public void Stop() => trip?.Stop();

    private StepOutcome Check(DateTime now)
    {
        if (notFree(now) is { } why)
        {
            Status = $"Waiting: {why}";
            return StepOutcome.Running;
        }
        if (isThere())
        {
            log(LogLevel.Info, $"{stepName}: already at {place}");
            phase = Phase.Arrived;
            return StepOutcome.Done;
        }
        log(LogLevel.Info, $"{stepName}: travelling from {whereNow()} to {place}");
        return Travel(now);
    }

    private StepOutcome Travel(DateTime now)
    {
        trips++;
        trip = travel();
        trip.Start(now);
        phase = Phase.Travelling;
        return TickTrip(now);
    }

    private StepOutcome TickTrip(DateTime now)
    {
        var outcome = trip!.Tick(now);
        Status = trip.Status;
        if (outcome == StepOutcome.Running) return outcome;
        // The trips retry by themselves: one that failed has given up.
        if (outcome == StepOutcome.Failed) return Fail(trip.Message ?? "the trip failed.");
        trip = null;
        arrivingSince = null;
        phase = Phase.Arriving;
        return StepOutcome.Running;
    }

    private StepOutcome TickArriving(DateTime now)
    {
        if (notFree(now) is { } why)
        {
            Status = $"Waiting: {why}";
            arrivingSince = null;
            return StepOutcome.Running;
        }
        if (isThere())
        {
            log(LogLevel.Info, $"{stepName}: arrived at {place}");
            phase = Phase.Arrived;
            return StepOutcome.Done;
        }
        arrivingSince ??= now;
        if (now - arrivingSince < ArriveGrace)
        {
            Status = $"Checking the character is at {place}";
            return StepOutcome.Running;
        }
        if (trips >= MaxTrips) return Fail($"still not there after {MaxTrips} trips.");
        log(LogLevel.Warning, $"{stepName}: the trip ended in {whereNow()}, not at {place}; travelling again");
        return Travel(now);
    }

    private StepOutcome Fail(string reason)
    {
        Message = $"{stepName} needs {place}, but the character is in {whereNow()}: {reason}";
        phase = Phase.Failed;
        return StepOutcome.Failed;
    }
}

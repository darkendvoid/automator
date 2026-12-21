using System;
using System.Collections.Generic;
using Automator.Core;
using Automator.Core.Sequencing.Run;

namespace Automator.Tests;

/// <summary>A run that records what was asked of it, and ends when told to.</summary>
internal sealed class FakeRun : IStepRun
{
    public readonly List<string> Calls = new();
    public StepOutcome Outcome = StepOutcome.Running;
    public string? PausingText;
    public Action? OnDone;

    public string Status { get; set; } = "fake";
    public string? Message { get; set; }

    public void Start(DateTime now) => Calls.Add("start");

    public StepOutcome Tick(DateTime now)
    {
        Calls.Add("tick");
        if (Outcome == StepOutcome.Done) OnDone?.Invoke();
        return Outcome;
    }

    public void Pause() => Calls.Add("pause");

    public string? Pausing(DateTime now) => PausingText;

    public void Resume(DateTime now) => Calls.Add("resume");

    public void Stop() => Calls.Add("stop");

    public int Count(string call) => Calls.FindAll(c => c == call).Count;
}

/// <summary>A little world for a <see cref="PlaceRun"/>: where the character is, and what each trip does.</summary>
internal sealed class FakeWorld
{
    public const string Limsa = "Limsa Lominsa";

    public string Where = "Middle La Noscea";
    public string? Busy;

    /// <summary>Where the next trips put the character.</summary>
    public string TripsGoTo = Limsa;

    public StepOutcome TripOutcome = StepOutcome.Done;
    public readonly List<FakeRun> Trips = new();
    public readonly List<(LogLevel Level, string Message)> Log = new();

    public PlaceRun Place(string step = "Sell") => new(Limsa, step, () => Where == Limsa, Trip, () => Where, _ => Busy,
        (l, m) => Log.Add((l, m)));

    private IStepRun Trip()
    {
        var trip = new FakeRun { Outcome = TripOutcome, Status = "travelling" };
        trip.OnDone = () => Where = TripsGoTo;
        if (TripOutcome == StepOutcome.Failed) trip.Message = "Couldn't get there after 3 tries.";
        Trips.Add(trip);
        return trip;
    }
}

internal static class Clock
{
    public static readonly DateTime Start = new(2026, 1, 1, 12, 0, 0);

    public static DateTime At(double seconds) => Start.AddSeconds(seconds);

    /// <summary>Ticks once a second until the run ends (or two minutes pass), from <paramref name="from"/> seconds.</summary>
    public static StepOutcome Run(IStepRun run, int from = 0)
    {
        for (var s = from; s < from + 120; s++)
        {
            var outcome = run.Tick(At(s));
            if (outcome != StepOutcome.Running) return outcome;
        }
        return StepOutcome.Running;
    }
}

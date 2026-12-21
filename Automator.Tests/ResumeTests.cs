using System;
using System.Collections.Generic;
using Automator.Core.Sequencing.Run;
using Xunit;

namespace Automator.Tests;

public class ResumeTests
{
    /// <summary>A step that travels first and, like Sell, Withdraw and Entrust, checks the place again on Resume.</summary>
    private sealed class BellStep(IStepRun travel) : IStepRun
    {
        private bool travelling;
        public int Worked;

        public string Status => "";
        public string? Message => null;

        public void Start(DateTime now)
        {
            travelling = true;
            travel.Start(now);
        }

        public StepOutcome Tick(DateTime now)
        {
            if (travelling)
            {
                var outcome = travel.Tick(now);
                if (outcome == StepOutcome.Done) travelling = false;
                return outcome == StepOutcome.Failed ? outcome : StepOutcome.Running;
            }
            Worked++;
            return StepOutcome.Running;
        }

        public void Pause() { }

        public void Resume(DateTime now) => Start(now);

        public void Stop() { }
    }

    [Fact]
    public void MovedWhilePausedTravelsBackBeforeCarryingOn()
    {
        var world = new FakeWorld();
        var step = new BellStep(world.Place());
        var gate = new GatedStep(step, "Sell", _ => world.Busy, _ => null, (_, _) => { });
        gate.Start(Clock.Start);
        for (var s = 0; s < 5; s++) gate.Tick(Clock.At(s));
        Assert.Single(world.Trips);
        Assert.True(step.Worked > 0);

        gate.Pause();
        world.Where = "Lakeland";
        gate.Resume(Clock.At(60));
        var before = step.Worked;
        gate.Tick(Clock.At(60)); // the trip sets off and ends
        Assert.Equal(2, world.Trips.Count);
        Assert.Equal(before, step.Worked);

        for (var s = 61; s < 65; s++) gate.Tick(Clock.At(s));
        Assert.Equal(FakeWorld.Limsa, world.Where);
        Assert.True(step.Worked > before);
    }

    [Fact]
    public void ChainResumingALaterPartMakesTheTripBackFirst()
    {
        var world = new FakeWorld();
        var craft = new FakeRun();
        var reports = new List<string>();
        var chain = new ChainRun([world.Place("Craft"), craft], (_, m) => reports.Add(m), () => world.Place("Craft"));
        chain.Start(Clock.Start);
        for (var s = 0; s < 5; s++) chain.Tick(Clock.At(s));
        Assert.Contains("start", craft.Calls);

        chain.Pause();
        world.Where = "Lakeland";
        chain.Resume(Clock.At(60));
        Assert.DoesNotContain("resume", craft.Calls);
        for (var s = 60; s < 65; s++) chain.Tick(Clock.At(s));

        Assert.Equal(2, world.Trips.Count);
        Assert.Equal(1, craft.Count("resume"));
        Assert.Empty(reports); // the place check logs for itself: nothing said twice
    }

    [Fact]
    public void ChainTripBackThatFailsStopsThePartAndSaysWhy()
    {
        var world = new FakeWorld();
        var craft = new FakeRun();
        var chain = new ChainRun([world.Place("Craft"), craft], (_, _) => { }, () => world.Place("Craft"));
        chain.Start(Clock.Start);
        for (var s = 0; s < 5; s++) chain.Tick(Clock.At(s));

        chain.Pause();
        world.Where = "Lakeland";
        world.TripOutcome = StepOutcome.Failed;
        chain.Resume(Clock.At(60));

        Assert.Equal(StepOutcome.Failed, chain.Tick(Clock.At(60)));
        Assert.Equal(1, craft.Count("stop"));
        Assert.StartsWith("Craft needs Limsa Lominsa, but the character is in Lakeland: ", chain.Message);
    }
}

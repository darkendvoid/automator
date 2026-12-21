using Automator.Core.Sequencing.Run;
using Xunit;

namespace Automator.Tests;

public class PlaceRunTests
{
    [Fact]
    public void InPlaceMakesNoTrip()
    {
        var world = new FakeWorld { Where = FakeWorld.Limsa };
        var run = world.Place();
        run.Start(Clock.Start);

        Assert.Equal(StepOutcome.Done, Clock.Run(run));
        Assert.Empty(world.Trips);
        Assert.Null(run.Message);
        Assert.Equal("Sell: already at Limsa Lominsa", Assert.Single(world.Log).Message);
    }

    [Fact]
    public void ElsewhereMakesOneTrip()
    {
        var world = new FakeWorld();
        var run = world.Place();
        run.Start(Clock.Start);
        Assert.Empty(world.Trips); // decided on the first tick, not in Start

        Assert.Equal(StepOutcome.Done, Clock.Run(run));
        Assert.Single(world.Trips);
        Assert.Null(run.Message);
        Assert.Contains(world.Log, l => l.Message == "Sell: travelling from Middle La Noscea to Limsa Lominsa");
        Assert.Contains(world.Log, l => l.Message == "Sell: arrived at Limsa Lominsa");
    }

    [Fact]
    public void WaitsWhileLoadingAndOnlyThenDecides()
    {
        var world = new FakeWorld { Busy = "changing areas" };
        var run = world.Place();
        run.Start(Clock.Start);

        Assert.Equal(StepOutcome.Running, Clock.Run(run));
        Assert.Equal("Waiting: changing areas", run.Status);
        Assert.Empty(world.Log);

        // The loading screen ends in the right place: nothing to do.
        world.Busy = null;
        world.Where = FakeWorld.Limsa;
        Assert.Equal(StepOutcome.Done, run.Tick(Clock.At(200)));
        Assert.Empty(world.Trips);
    }

    [Fact]
    public void TripEndingElsewhereIsMadeTwiceThenFails()
    {
        var world = new FakeWorld { TripsGoTo = "Lakeland" };
        var run = world.Place();
        run.Start(Clock.Start);

        Assert.Equal(StepOutcome.Failed, Clock.Run(run));
        Assert.Equal(2, world.Trips.Count);
        Assert.Equal("Sell needs Limsa Lominsa, but the character is in Lakeland: still not there after 2 trips.", run.Message);
    }

    [Fact]
    public void ArrivalGetsAFewSecondsToShow()
    {
        var world = new FakeWorld { TripsGoTo = "Lakeland" };
        var run = world.Place();
        run.Start(Clock.Start);
        run.Tick(Clock.At(0));
        Assert.Equal(StepOutcome.Running, run.Tick(Clock.At(1)));
        Assert.Equal(StepOutcome.Running, run.Tick(Clock.At(4)));

        world.Where = FakeWorld.Limsa;
        Assert.Equal(StepOutcome.Done, run.Tick(Clock.At(5)));
        Assert.Single(world.Trips);
    }

    [Fact]
    public void FailedTripFailsAtOnce()
    {
        var world = new FakeWorld { TripOutcome = StepOutcome.Failed };
        var run = world.Place("Buy");
        run.Start(Clock.Start);

        Assert.Equal(StepOutcome.Failed, run.Tick(Clock.Start));
        Assert.Single(world.Trips);
        Assert.Equal("Buy needs Limsa Lominsa, but the character is in Middle La Noscea: Couldn't get there after 3 tries.", run.Message);
    }

    [Fact]
    public void PauseAndResumeMidTripMakeAFreshTrip()
    {
        var world = new FakeWorld { TripOutcome = StepOutcome.Running };
        var run = world.Place();
        run.Start(Clock.Start);
        run.Tick(Clock.At(0));
        run.Pause();
        Assert.Equal(1, world.Trips[0].Count("pause"));

        world.TripOutcome = StepOutcome.Done;
        run.Resume(Clock.At(60));
        Assert.Equal(1, world.Trips[0].Count("stop"));
        Assert.Equal(0, world.Trips[0].Count("resume"));

        Assert.Equal(StepOutcome.Done, Clock.Run(run, 60));
        Assert.Equal(2, world.Trips.Count);
    }
}

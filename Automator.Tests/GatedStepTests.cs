using System;
using System.Collections.Generic;
using Automator.Core;
using Automator.Core.Sequencing.Run;
using Xunit;

namespace Automator.Tests;

public class GatedStepTests
{
    private string? blocker;
    private string? brief;
    private readonly FakeRun inner = new();
    private readonly List<(LogLevel Level, string Message)> log = new();

    private GatedStep Gate() => new(inner, "Sell", _ => blocker, _ => brief, (l, m) => log.Add((l, m)));

    [Fact]
    public void WithNothingInTheWayStartAndResumeHappenAtOnce()
    {
        var gate = Gate();
        gate.Start(Clock.Start);
        gate.Pause();
        gate.Resume(Clock.At(1));

        Assert.Equal(new[] { "start", "pause", "resume" }, inner.Calls);
        Assert.Empty(log);
    }

    [Fact]
    public void HeldStartWaitsThenStarts()
    {
        blocker = "in a cutscene";
        var gate = Gate();
        gate.Start(Clock.Start);

        Assert.Equal(StepOutcome.Running, gate.Tick(Clock.At(120)));
        Assert.Equal("Waiting: in a cutscene", gate.Status);
        Assert.Empty(inner.Calls);
        Assert.Equal("Sell: waiting for the character to be free (in a cutscene) before starting", Assert.Single(log).Message);

        gate.Tick(Clock.At(301));
        gate.Tick(Clock.At(400));
        Assert.Equal(2, log.Count);
        Assert.Equal(LogLevel.Warning, log[1].Level);

        blocker = null;
        Assert.Equal(StepOutcome.Running, gate.Tick(Clock.At(401)));
        Assert.Equal(new[] { "start" }, inner.Calls);
        gate.Tick(Clock.At(402));
        Assert.Equal(new[] { "start", "tick" }, inner.Calls);
    }

    [Fact]
    public void PausedWhileStartIsPendingStartsLater()
    {
        blocker = "changing areas";
        var gate = Gate();
        gate.Start(Clock.Start);
        inner.PausingText = "closing";
        gate.Pause();
        Assert.Null(gate.Pausing(Clock.At(1)));
        Assert.Empty(inner.Calls);

        blocker = null;
        gate.Resume(Clock.At(2));
        Assert.Equal(new[] { "start" }, inner.Calls);
    }

    [Fact]
    public void StoppedWhileStartIsPendingNeverTouchesTheStep()
    {
        blocker = "changing areas";
        inner.Message = "not yet";
        var gate = Gate();
        gate.Start(Clock.Start);

        Assert.Null(gate.Message);
        gate.Stop();
        Assert.Empty(inner.Calls);
    }

    [Fact]
    public void PausedWhileResumeIsPendingDoesNotPauseAgain()
    {
        var gate = Gate();
        gate.Start(Clock.Start);
        gate.Pause();
        blocker = "in a duty";
        gate.Resume(Clock.At(1));
        inner.PausingText = "closing";
        gate.Pause();
        Assert.Equal("closing", gate.Pausing(Clock.At(2)));
        Assert.Equal(new[] { "start", "pause" }, inner.Calls);

        blocker = null;
        gate.Resume(Clock.At(3));
        Assert.Equal(new[] { "start", "pause", "resume" }, inner.Calls);
    }

    [Fact]
    public void StoppedWhileResumeIsPendingStopsTheStep()
    {
        var gate = Gate();
        gate.Start(Clock.Start);
        gate.Pause();
        blocker = "in a duty";
        gate.Resume(Clock.At(1));
        gate.Stop();

        Assert.Equal(new[] { "start", "pause", "stop" }, inner.Calls);
    }

    [Fact]
    public void BriefBlockerIsWaitedForAMinuteOnly()
    {
        brief = "Lifestream is still travelling";
        var gate = Gate();
        gate.Start(Clock.Start);
        gate.Tick(Clock.At(59));
        Assert.Empty(inner.Calls);

        gate.Tick(Clock.At(60));
        Assert.Equal(new[] { "start" }, inner.Calls);
        Assert.Contains(log, l => l.Level == LogLevel.Warning && l.Message.Contains("carrying on"));
    }

    [Fact]
    public void BriefMinuteStartsOnceTheBlockerHasCleared()
    {
        blocker = "changing areas";
        brief = "Lifestream is still travelling";
        var gate = Gate();
        gate.Start(Clock.Start);
        gate.Tick(Clock.At(600));
        blocker = null;
        gate.Tick(Clock.At(601));
        gate.Tick(Clock.At(660));
        Assert.Empty(inner.Calls);

        gate.Tick(Clock.At(661));
        Assert.Equal(new[] { "start" }, inner.Calls);
    }
}

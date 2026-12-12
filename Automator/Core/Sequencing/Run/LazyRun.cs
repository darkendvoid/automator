using System;

namespace Automator.Core.Sequencing.Run;

/// <summary>
/// A run made when it starts rather than when the step is set up, for one that depends on what's true then
/// (the game data being read, where the character is). Pause, Resume and Stop go to the run it made.
/// </summary>
public sealed class LazyRun : IStepRun
{
    private readonly Func<IStepRun> make;
    private IStepRun? inner;

    public LazyRun(Func<IStepRun> make) => this.make = make;

    public string Status => inner?.Status ?? "";
    public string? Message => inner?.Message;

    public void Start(DateTime now)
    {
        inner = make();
        inner.Start(now);
    }

    public StepOutcome Tick(DateTime now) => inner?.Tick(now) ?? StepOutcome.Running;

    public void Pause() => inner?.Pause();

    public string? Pausing(DateTime now) => inner?.Pausing(now);

    public void Resume(DateTime now) => inner?.Resume(now);

    public void Stop() => inner?.Stop();
}

/// <summary>A run that can't be made: fails straight away with the reason.</summary>
public sealed class FailedRun : IStepRun
{
    public FailedRun(string message) => Message = message;

    public string Status => "";
    public string? Message { get; }

    public void Start(DateTime now) { }

    public StepOutcome Tick(DateTime now) => StepOutcome.Failed;

    public void Pause() { }

    public void Resume(DateTime now) { }

    public void Stop() { }
}

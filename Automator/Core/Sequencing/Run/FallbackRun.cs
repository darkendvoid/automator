using System;

namespace Automator.Core.Sequencing.Run;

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

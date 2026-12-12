using System;
using System.Collections.Generic;

namespace Automator.Core.Sequencing.Run;

/// <summary>
/// Several runs one after another as one step, e.g. travel to the workshop, then craft. Each part's result
/// is reported as it ends; a failed part fails the whole step.
/// </summary>
public sealed class ChainRun : IStepRun
{
    private readonly IReadOnlyList<IStepRun> parts;
    private readonly Action<StepOutcome, string> report;
    private int index;
    private bool warned;

    public ChainRun(IReadOnlyList<IStepRun> parts, Action<StepOutcome, string> report)
    {
        this.parts = parts;
        this.report = report;
    }

    private IStepRun Current => parts[index];

    public string Status => Current.Status;
    public string? Message => Current.Message;

    public void Start(DateTime now) => Current.Start(now);

    public StepOutcome Tick(DateTime now)
    {
        var outcome = Current.Tick(now);
        if (outcome is StepOutcome.Running or StepOutcome.Failed) return outcome;

        warned |= outcome == StepOutcome.DoneWithWarning;
        if (index == parts.Count - 1)
            return warned ? StepOutcome.DoneWithWarning : outcome;

        if (Current.Message is { } m) report(outcome, m);
        index++;
        Current.Start(now);
        return StepOutcome.Running;
    }

    public void Pause() => Current.Pause();

    public string? Pausing(DateTime now) => Current.Pausing(now);

    public void Resume(DateTime now) => Current.Resume(now);

    public void Stop() => Current.Stop();
}

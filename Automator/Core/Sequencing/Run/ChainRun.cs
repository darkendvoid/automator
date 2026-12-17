using System;
using System.Collections.Generic;

namespace Automator.Core.Sequencing.Run;

/// <summary>
/// Several runs one after another as one step, e.g. travel to the workshop, then craft. Each part's result
/// is reported as it ends; a failed part fails the whole step. With <c>tripBack</c>, resuming a later part first
/// makes that trip again (the character may have wandered off while paused); a trip is nothing when already there.
/// </summary>
public sealed class ChainRun : IStepRun
{
    private readonly IReadOnlyList<IStepRun> parts;
    private readonly Action<StepOutcome, string> report;
    private readonly Func<IStepRun>? tripBack;
    private int index;
    private bool warned;

    // The trip back made on Resume, before the paused part is resumed.
    private IStepRun? returning;

    public ChainRun(IReadOnlyList<IStepRun> parts, Action<StepOutcome, string> report, Func<IStepRun>? tripBack = null)
    {
        this.parts = parts;
        this.report = report;
        this.tripBack = tripBack;
    }

    private IStepRun Current => parts[index];

    public string Status => returning?.Status ?? Current.Status;
    public string? Message => returning?.Message ?? Current.Message;

    public void Start(DateTime now) => Current.Start(now);

    public StepOutcome Tick(DateTime now)
    {
        if (returning != null)
        {
            var back = returning.Tick(now);
            if (back == StepOutcome.Running) return back;
            if (back == StepOutcome.Failed)
            {
                Current.Stop();
                return back;
            }
            if (returning.Message is { } said) report(back, said);
            returning = null;
            Current.Resume(now);
            return StepOutcome.Running;
        }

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

    public void Pause()
    {
        // Paused again on the way back: drop the trip; the next Resume makes it again.
        if (returning != null)
        {
            returning.Stop();
            returning = null;
            return;
        }
        Current.Pause();
    }

    public string? Pausing(DateTime now) => Current.Pausing(now);

    public void Resume(DateTime now)
    {
        if (index > 0 && tripBack != null)
        {
            returning = tripBack();
            returning.Start(now);
            return;
        }
        Current.Resume(now);
    }

    public void Stop()
    {
        returning?.Stop();
        returning = null;
        Current.Stop();
    }
}

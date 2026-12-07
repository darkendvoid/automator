using System;
using Automator.Integrations.SomethingNeedDoing;

namespace Automator.Core.Sequencing.Run;

/// <summary>
/// Run SomethingNeedDoing Script: starts one SND macro and waits for it to end, however long that is. The macro
/// decides when it's done (its own exit conditions); Automator only watches. Pause and Stop pause and stop it too.
/// </summary>
public sealed class SndStepRun : IStepRun
{
    /// <summary>How long SND may take to show the macro running before the start counts as refused.</summary>
    private static readonly TimeSpan StartLimit = TimeSpan.FromSeconds(15);

    /// <summary>How long the macro must stay not running before it counts as ended.</summary>
    private static readonly TimeSpan EndSettle = TimeSpan.FromSeconds(1);

    private enum Phase { Starting, Running }

    private readonly SndIpc snd;
    private readonly string macroId;
    private readonly string savedName;

    private Phase phase;
    private DateTime phaseSince;
    private DateTime startedAt;
    private DateTime? idleSince;
    private bool ours;
    private bool pausedByUs;
    private bool restartOnResume;

    public SndStepRun(SndIpc snd, string macroId, string savedName)
    {
        this.snd = snd;
        this.macroId = macroId;
        this.savedName = savedName;
    }

    public string Status { get; private set; } = "";
    public string? Message { get; private set; }

    /// <summary>The macro's name now (it may have been renamed since the step was set up).</summary>
    private string Name => Macro?.Name ?? savedName;

    private SndMacro? Macro => snd.Find(macroId, savedName);

    public void Start(DateTime now)
    {
        phaseSince = now;
        startedAt = now;
        if (Macro == null)
        {
            // Handled in Tick, so the message goes through the usual step end.
            phase = Phase.Starting;
            return;
        }

        // Already going (started by hand or a trigger): wait for it rather than start it twice.
        if (Watch() is SndState.Running or SndState.Paused)
        {
            phase = Phase.Running;
            Status = $"SND: \"{Name}\" was already running; waiting for it to end";
            return;
        }

        phase = Phase.Starting;
        ours = true;
        snd.Run(Name);
        Status = $"SND: starting \"{Name}\"";
    }

    public StepOutcome Tick(DateTime now)
    {
        if (Macro == null && phase == Phase.Starting)
            return End(StepOutcome.Failed, $"The SomethingNeedDoing macro \"{savedName}\" isn't in SND any more; pick another on the Automate tab.");

        var state = Watch();
        switch (phase)
        {
            case Phase.Starting:
                if (state is SndState.Running or SndState.Paused)
                {
                    phase = Phase.Running;
                    phaseSince = now;
                    startedAt = now;
                    return StepOutcome.Running;
                }
                if (now - phaseSince > StartLimit)
                    return End(StepOutcome.DoneWithWarning,
                        $"SND didn't start \"{Name}\" within {StartLimit.TotalSeconds:0} seconds (it says why in chat: a missing " +
                        "plugin it needs, say), or it ended straight away; carrying on");
                Status = $"SND: starting \"{Name}\"";
                return StepOutcome.Running;

            default:
                var elapsed = Elapsed(now - startedAt);
                if (state is SndState.Running or SndState.Paused)
                {
                    idleSince = null;
                    Status = state == SndState.Paused
                        ? $"SND: \"{Name}\" is paused in SomethingNeedDoing ({elapsed}); waiting for it to carry on"
                        : $"SND: running \"{Name}\" ({elapsed})";
                    return StepOutcome.Running;
                }
                idleSince ??= now;
                if (now - idleSince < EndSettle) return StepOutcome.Running;
                ours = false;
                return End(StepOutcome.Done, $"SND: \"{Name}\" finished after {elapsed}");
        }
    }

    public void Pause()
    {
        if (phase == Phase.Starting && ours)
        {
            // SND may not show it running yet: stop it now and start it again on Resume, so it can't run during
            // the pause (or an AutoRetainer hand-over).
            snd.Stop(Name);
            restartOnResume = true;
            return;
        }
        if (phase != Phase.Running || Watch() != SndState.Running) return;
        snd.Pause(Name);
        pausedByUs = true;
    }

    public void Resume(DateTime now)
    {
        idleSince = null;
        if (restartOnResume)
        {
            restartOnResume = false;
            phaseSince = now;
            snd.Run(Name);
            return;
        }
        if (!pausedByUs) return;
        pausedByUs = false;
        snd.Resume(Name);
    }

    public void Stop()
    {
        // The macro this step started, or adopted while it ran: stopping the run stops it too. Sent even when SND
        // doesn't show it running yet (just started); stopping a macro that isn't running does nothing.
        if (ours || phase == Phase.Running) snd.Stop(Name);
    }

    /// <summary>The macro's state; when SND's own can't be read, its "any macro running" IPC stands in.</summary>
    private SndState Watch()
    {
        var state = snd.StateOf(Macro?.Id ?? macroId);
        if (state != SndState.Unknown) return state;
        return snd.AnyRunning == true ? SndState.Running : SndState.Idle;
    }

    private StepOutcome End(StepOutcome outcome, string message)
    {
        Message = message;
        return outcome;
    }

    private static string Elapsed(TimeSpan t)
        => t.TotalHours >= 1 ? $"{(int)t.TotalHours}h {t.Minutes}m" : t.TotalMinutes >= 1 ? $"{(int)t.TotalMinutes}m {t.Seconds}s" : $"{t.Seconds}s";
}

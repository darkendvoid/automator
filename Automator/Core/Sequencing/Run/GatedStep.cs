using System;

namespace Automator.Core.Sequencing.Run;

/// <summary>
/// A step held back until the character is free: it wraps the step's own run and puts off its Start, and every
/// Resume, while something is in the way (a loading screen, a cutscene, a duty), since a step begun then works from
/// the wrong place or has its first actions swallowed. With nothing in the way both happen at once, in the same call.
/// </summary>
public sealed class GatedStep : IStepRun
{
    /// <summary>The longest the brief blocker is waited for before the step goes ahead anyway.</summary>
    private static readonly TimeSpan BriefLimit = TimeSpan.FromSeconds(60);

    /// <summary>Held this long, the log gets a warning (once).</summary>
    private static readonly TimeSpan WarnAfter = TimeSpan.FromMinutes(5);

    private enum Pending { None, Start, Resume }

    private readonly IStepRun inner;
    private readonly string stepName;
    private readonly Func<DateTime, string?> blocker;
    private readonly Func<DateTime, string?> brief;
    private readonly Action<LogLevel, string> log;

    private Pending pending;
    private bool started;
    private string waiting = "";
    private DateTime heldSince;
    private DateTime? briefSince;
    private bool reported;
    private bool warned;

    /// <param name="blocker">Why the step can't go ahead: waited for as long as it takes.</param>
    /// <param name="brief">Why it had better not yet: waited for at most <see cref="BriefLimit"/>.</param>
    public GatedStep(IStepRun inner, string stepName, Func<DateTime, string?> blocker, Func<DateTime, string?> brief,
        Action<LogLevel, string> log)
    {
        this.inner = inner;
        this.stepName = stepName;
        this.blocker = blocker;
        this.brief = brief;
        this.log = log;
    }

    public string Status => pending == Pending.None ? inner.Status : waiting;
    public string? Message => started ? inner.Message : null;

    public void Start(DateTime now) => Hold(Pending.Start, now);

    public void Resume(DateTime now) => Hold(started ? Pending.Resume : Pending.Start, now);

    public StepOutcome Tick(DateTime now)
    {
        if (pending == Pending.None) return inner.Tick(now);
        TryRelease(now);
        return StepOutcome.Running;
    }

    public void Pause()
    {
        // Held: the step was never started, or is still paused from before.
        if (pending != Pending.None) pending = Pending.None;
        else inner.Pause();
    }

    public string? Pausing(DateTime now) => started ? inner.Pausing(now) : null;

    public void Stop()
    {
        pending = Pending.None;
        if (started) inner.Stop();
    }

    private void Hold(Pending what, DateTime now)
    {
        pending = what;
        heldSince = now;
        briefSince = null;
        reported = warned = false;
        TryRelease(now);
    }

    /// <summary>Starts or resumes the step if nothing is in the way any more.</summary>
    private void TryRelease(DateTime now)
    {
        var why = blocker(now);
        if (why != null)
        {
            briefSince = null;
        }
        else if (brief(now) is { } busy)
        {
            briefSince ??= now;
            if (now - briefSince < BriefLimit) why = busy;
            else log(LogLevel.Warning, $"{stepName}: carrying on after waiting {BriefLimit.TotalSeconds:0} seconds ({busy})");
        }

        var doing = pending == Pending.Start ? "starting" : "resuming";
        if (why != null)
        {
            waiting = $"Waiting: {why}";
            if (!reported)
            {
                reported = true;
                log(LogLevel.Info, $"{stepName}: waiting for the character to be free ({why}) before {doing}");
            }
            if (!warned && now - heldSince > WarnAfter)
            {
                warned = true;
                log(LogLevel.Warning, $"{stepName}: still waiting after {WarnAfter.TotalMinutes:0} minutes ({why}) before {doing}");
            }
            return;
        }

        var release = pending;
        pending = Pending.None;
        if (release == Pending.Start)
        {
            started = true;
            inner.Start(now);
        }
        else
        {
            inner.Resume(now);
        }
    }
}

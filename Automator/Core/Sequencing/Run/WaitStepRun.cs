using System;

namespace Automator.Core.Sequencing.Run;

/// <summary>Wait: a set number of seconds, then carry on. Pausing the run pauses the countdown.</summary>
public sealed class WaitStepRun : IStepRun
{
    public const int DefaultSeconds = 60;

    private readonly TimeSpan length;
    private TimeSpan left;
    private DateTime lastTick;

    public WaitStepRun(int seconds)
    {
        length = TimeSpan.FromSeconds(Math.Max(1, seconds));
        left = length;
    }

    /// <summary>A Wait block's seconds (its parameter), or the default when it has none.</summary>
    public static int SecondsOf(SequenceNode node)
        => int.TryParse(node.Parameter, out var s) && s > 0 ? s : DefaultSeconds;

    /// <summary>"45s", "2m 30s", "1h 5m".</summary>
    public static string Describe(int seconds)
    {
        var t = TimeSpan.FromSeconds(seconds);
        if (t.TotalHours >= 1) return t.Minutes > 0 ? $"{(int)t.TotalHours}h {t.Minutes}m" : $"{(int)t.TotalHours}h";
        if (t.TotalMinutes >= 1) return t.Seconds > 0 ? $"{(int)t.TotalMinutes}m {t.Seconds}s" : $"{(int)t.TotalMinutes}m";
        return $"{t.Seconds}s";
    }

    public string Status { get; private set; } = "";
    public string? Message { get; private set; }

    public void Start(DateTime now) => lastTick = now;

    public StepOutcome Tick(DateTime now)
    {
        left -= now - lastTick;
        lastTick = now;
        if (left <= TimeSpan.Zero)
        {
            Message = $"Waited {Describe((int)length.TotalSeconds)}";
            return StepOutcome.Done;
        }
        Status = $"Waiting: {Describe((int)Math.Ceiling(left.TotalSeconds))} left of {Describe((int)length.TotalSeconds)}";
        return StepOutcome.Running;
    }

    public void Pause()
    {
    }

    /// <summary>The time paused doesn't count.</summary>
    public void Resume(DateTime now) => lastTick = now;

    public void Stop()
    {
    }
}

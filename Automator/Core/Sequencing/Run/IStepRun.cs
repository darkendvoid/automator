using System;

namespace Automator.Core.Sequencing.Run;

public enum StepOutcome
{
    Running,

    /// <summary>Finished; carry on with the next block.</summary>
    Done,

    /// <summary>Ended early or partly (see <see cref="IStepRun.Message"/>); carry on with the next block.</summary>
    DoneWithWarning,

    /// <summary>Can't go on (see <see cref="IStepRun.Message"/>); the whole run stops.</summary>
    Failed,
}

/// <summary>One step of a sequence while it runs: hands the character to a plugin and watches it finish.</summary>
public interface IStepRun
{
    /// <summary>What it's doing, shown as the run's status.</summary>
    string Status { get; }

    /// <summary>Why it ended, once it has.</summary>
    string? Message { get; }

    void Start(DateTime now);

    /// <summary>Called every frame while running (never while paused) until it returns something other than Running.</summary>
    StepOutcome Tick(DateTime now);

    void Pause();

    /// <summary>
    /// Called every frame while the run is paused: one step of coming to rest after <see cref="Pause"/> (the gathering
    /// node in hand finished). Returns what it's still doing, or null once at rest; the pause is reported only then.
    /// </summary>
    string? Pausing(DateTime now) => null;

    void Resume(DateTime now);

    /// <summary>The run was stopped: stop the plugin and tidy up.</summary>
    void Stop();
}

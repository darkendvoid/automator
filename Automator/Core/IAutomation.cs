namespace Automator.Core;

/// <summary>
/// One automation the controller can run. The controller calls <see cref="Tick"/> once per frame
/// while it runs (never while paused) and the lifecycle methods on Start / Pause / Resume / Stop.
/// </summary>
public interface IAutomation
{
    /// <summary>Shown in the UI.</summary>
    string Name { get; }

    /// <summary>One line on what it is doing right now, shown under the state.</summary>
    string Status { get; }

    void OnStart(AutomationController controller);

    /// <summary>Called every frame while running. Call <see cref="AutomationController.Stop"/> when done.</summary>
    void Tick(AutomationController controller);

    void OnPause(AutomationController controller) { }

    /// <summary>
    /// Called every frame while paused: one step of coming to rest after <see cref="OnPause"/>. Returns what it's
    /// still doing, or null once at rest.
    /// </summary>
    string? Pausing(AutomationController controller) => null;

    void OnResume(AutomationController controller) { }

    void OnStop(AutomationController controller) { }
}

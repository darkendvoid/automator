namespace Automator.Core;

/// <summary>
/// A part of Automator that hooks into the game or Dalamud. The Enabled switch calls
/// <see cref="Enable"/> / <see cref="Disable"/> on every registered part: Disable must stop whatever it
/// is doing and remove all its event handlers, Enable puts them back. Both may be called repeatedly.
/// </summary>
public interface ISwitchable
{
    bool IsEnabled { get; }

    void Enable();

    void Disable();
}

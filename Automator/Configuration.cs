using System;
using Dalamud.Configuration;

namespace Automator;

[Serializable]
public sealed class Configuration : IPluginConfiguration
{
    public int Version { get; set; } = 1;

    /// <summary>The master switch. Off: nothing runs and no game or Dalamud events are hooked.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Show the floating Start / Pause / Stop window.</summary>
    public bool ShowFloatingWindow { get; set; } = true;

    /// <summary>Keep the floating window where it is: no dragging or resizing.</summary>
    public bool LockFloatingWindow { get; set; }

    /// <summary>Print start, pause and stop messages to chat.</summary>
    public bool ChatNotifications { get; set; } = true;
}

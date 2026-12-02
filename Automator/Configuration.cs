using System;
using Dalamud.Configuration;

namespace Automator;

[Serializable]
public sealed class Configuration : IPluginConfiguration
{
    public int Version { get; set; } = 1;

    /// <summary>Show the floating Start / Pause / Stop window.</summary>
    public bool ShowFloatingWindow { get; set; } = true;

    /// <summary>Keep the floating window where it is: no dragging or resizing.</summary>
    public bool LockFloatingWindow { get; set; }

    /// <summary>Print start, pause and stop messages to chat.</summary>
    public bool ChatNotifications { get; set; } = true;
}

using System;
using System.Collections.Generic;
using Automator.Core.Buying;
using Automator.Core.Selling;
using Automator.Core.Sequencing;
using Automator.Core.Sequencing.Run;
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

    /// <summary>
    /// While an automation runs, pause it when AutoRetainer reports retainers or deployables ready, let
    /// AutoRetainer handle them in single-character multi mode, then resume.
    /// </summary>
    public bool AutoRetainerIntegration { get; set; }

    /// <summary>The sequence being edited on the Automate tab (kept between sessions, saved or not).</summary>
    public Sequence Sequence { get; set; } = new();

    /// <summary>The saved sequence it was loaded from or last saved as; null for a new, unsaved one.</summary>
    public string? SequenceName { get; set; }

    /// <summary>The sequence as it was when last loaded or saved, to tell whether it has unsaved changes.</summary>
    public string? SequenceSnapshot { get; set; }

    /// <summary>Before each Craft step, travel with Lifestream to <see cref="TeleportBeforeCraftingTo"/>.</summary>
    public bool TeleportBeforeCrafting { get; set; }

    public Destination TeleportBeforeCraftingTo { get; set; } = Destination.FcWorkshop;

    /// <summary>Where the Sell step goes to find a summoning bell.</summary>
    public Destination RetainerLocation { get; set; } = Destination.FcWorkshop;

    /// <summary>The Buy tab's list.</summary>
    public List<BuyEntry> BuyList { get; set; } = new();

    /// <summary>The Sell tab's list.</summary>
    public List<SellEntry> SellList { get; set; } = new();

    /// <summary>When a run stops because of an error, log the character out.</summary>
    public bool LogoutOnError { get; set; }

    /// <summary>
    /// Gather: how long to wait for a timed node or fish on the list to come up when nothing else on it can be
    /// gathered. Further off than this, the step moves on.
    /// </summary>
    public int MaxTimedWaitMinutes { get; set; } = 90;

    /// <summary>Print start, pause and stop messages to chat.</summary>
    public bool ChatNotifications { get; set; } = true;
}

using System;
using System.Linq;
using Automator.Integrations.Lifestream;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;

namespace Automator.Core.Sequencing.Run;

/// <summary>Where Automator can send the character before crafting.</summary>
public enum CraftTeleport
{
    FcWorkshop,
}

public static class CraftTeleportText
{
    public static string Name(CraftTeleport t) => t switch
    {
        CraftTeleport.FcWorkshop => "FC Workshop",
        _ => t.ToString(),
    };
}

/// <summary>
/// Sends the character somewhere with Lifestream (for now the FC workshop, <c>/li ws</c>) and waits until it
/// has arrived and Lifestream is done. Nothing happens when the character is already there.
/// </summary>
public sealed class TravelStepRun : IStepRun
{
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(3);
    private static readonly TimeSpan StartGrace = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan Settle = TimeSpan.FromSeconds(2);

    private readonly LifestreamIpc lifestream;
    private readonly IClientState clientState;
    private readonly ICondition condition;
    private readonly CraftTeleport destination;

    private DateTime startedAt;
    private bool seenBusy;
    private DateTime? arrivedAt;
    private bool travelling;

    public TravelStepRun(LifestreamIpc lifestream, IClientState clientState, ICondition condition, CraftTeleport destination)
    {
        this.lifestream = lifestream;
        this.clientState = clientState;
        this.condition = condition;
        this.destination = destination;
    }

    private string Where => CraftTeleportText.Name(destination);

    public string Status { get; private set; } = "";
    public string? Message { get; private set; }

    public void Start(DateTime now)
    {
        Status = $"Going to the {Where}";
        if (IsThere()) return;
        if (lifestream.HasFreeCompanyHouse == false)
        {
            Message = "Teleport Prior To Crafting: this character's Free Company has no house, so there's no workshop to go to.";
            return;
        }
        Go(now);
    }

    public StepOutcome Tick(DateTime now)
    {
        if (Message != null) return StepOutcome.Failed;

        var busy = lifestream.Busy;
        if (busy == null)
        {
            Message = "Lifestream stopped answering (unloaded?).";
            return StepOutcome.Failed;
        }
        if (busy == true) seenBusy = true;

        if (IsThere() && busy == false && !BetweenAreas())
        {
            arrivedAt ??= now;
            if (now - arrivedAt < Settle) return StepOutcome.Running;
            travelling = false;
            Message = $"In the {Where}.";
            return StepOutcome.Done;
        }
        arrivedAt = null;

        // Lifestream gave up (it prints why), or never started.
        if (busy == false && !BetweenAreas() && (seenBusy || now - startedAt > StartGrace))
        {
            travelling = false;
            Message = $"Lifestream couldn't get to the {Where}; crafting where the character is.";
            return StepOutcome.DoneWithWarning;
        }
        if (now - startedAt > Timeout)
        {
            Stop();
            Message = $"Getting to the {Where} took over {Timeout.TotalMinutes:0} minutes; crafting where the character is.";
            return StepOutcome.DoneWithWarning;
        }
        return StepOutcome.Running;
    }

    public void Pause()
    {
        if (travelling) lifestream.Abort();
    }

    public void Resume(DateTime now)
    {
        if (travelling && !IsThere()) Go(now);
    }

    public void Stop()
    {
        if (!travelling) return;
        travelling = false;
        lifestream.Abort();
    }

    private void Go(DateTime now)
    {
        startedAt = now;
        seenBusy = false;
        arrivedAt = null;
        travelling = true;
        if (!lifestream.Execute(Command))
            Message = "Lifestream didn't take the travel command (is it enabled?).";
    }

    private string Command => destination switch
    {
        _ => "ws",
    };

    private bool IsThere() => destination switch
    {
        _ => LifestreamIpc.WorkshopTerritories.Contains(clientState.TerritoryType),
    };

    private bool BetweenAreas() => condition[ConditionFlag.BetweenAreas] || condition[ConditionFlag.BetweenAreas51];
}

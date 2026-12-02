using System;
using System.Collections.Generic;
using System.Linq;
using Automator.Core.GameData;
using Automator.Integrations.GatherBuddy;

namespace Automator.Core.Sequencing.Run;

/// <summary>
/// Gather: switches on only the chosen GatherBuddy Reborn list, turns auto-gather on and waits until the
/// inventory holds every quantity on the list; then turns auto-gather off and puts the lists back.
/// </summary>
public sealed class GatherStepRun : IStepRun
{
    /// <summary>Auto-gather with nothing to gather this long (timed nodes all down, say) ends the step.</summary>
    private static readonly TimeSpan WaitingLimit = TimeSpan.FromMinutes(15);

    /// <summary>After switching auto-gather on, how long before "it's off" means someone turned it off.</summary>
    private static readonly TimeSpan StartGrace = TimeSpan.FromSeconds(5);

    private readonly GatherBuddyIpc gbr;
    private readonly GatherListSource lists;
    private readonly string listName;
    private readonly Action<string> warn;

    private Dictionary<string, bool> previousLists = new();
    private bool listsChanged;
    private DateTime onSince;
    private DateTime? waitingSince;
    private DateTime nextCheck;
    private (int Done, int Total) progress;

    public GatherStepRun(GatherBuddyIpc gbr, GatherListSource lists, string listName, Action<string> warn)
    {
        this.gbr = gbr;
        this.lists = lists;
        this.listName = listName;
        this.warn = warn;
    }

    public string Status { get; private set; } = "";
    public string? Message { get; private set; }

    public void Start(DateTime now)
    {
        Status = $"Gathering {listName}";
        var list = lists.Find(listName);
        if (list == null)
        {
            Message = $"GatherBuddy Reborn has no gather list named \"{listName}\".";
            return;
        }
        if (list.Targets.Count == 0)
        {
            Message = $"The gather list \"{listName}\" has no items switched on.";
            return;
        }
        switch (gbr.SelectOnly(listName, out previousLists))
        {
            case GatherBuddyIpc.SelectResult.Selected:
                listsChanged = true;
                break;
            case GatherBuddyIpc.SelectResult.NotFound:
                Message = $"GatherBuddy Reborn has no gather list named \"{listName}\".";
                return;
            case GatherBuddyIpc.SelectResult.Refused:
                listsChanged = true;
                Message = $"GatherBuddy Reborn wouldn't switch on \"{listName}\" (its chat message says why).";
                return;
            case GatherBuddyIpc.SelectResult.Unsupported:
                warn($"Couldn't pick \"{listName}\" in GatherBuddy Reborn; it will gather whichever lists are switched on there.");
                break;
        }
        if (IsComplete()) return;
        TurnOn(now);
    }

    public StepOutcome Tick(DateTime now)
    {
        if (Message != null) return Finish(StepOutcome.Failed);
        if (now < nextCheck) return StepOutcome.Running;
        nextCheck = now.AddSeconds(1);

        if (IsComplete())
        {
            Message = $"Gathered everything on {listName}.";
            return Finish(StepOutcome.Done);
        }

        var on = gbr.AutoGatherEnabled;
        if (on == null)
        {
            Message = "GatherBuddy Reborn stopped answering (unloaded?).";
            return Finish(StepOutcome.Failed);
        }
        if (on == false && now - onSince > StartGrace)
        {
            Message = $"GatherBuddy Reborn turned auto-gather off before {listName} was complete.";
            return Finish(StepOutcome.DoneWithWarning);
        }

        if (gbr.Waiting == true)
        {
            waitingSince ??= now;
            if (now - waitingSince > WaitingLimit)
            {
                Message = $"GatherBuddy Reborn has had nothing to gather for {WaitingLimit.TotalMinutes:0} minutes; moving on.";
                return Finish(StepOutcome.DoneWithWarning);
            }
        }
        else
        {
            waitingSince = null;
        }

        var what = gbr.Status is { Length: > 0 } s ? s : "Gathering...";
        Status = progress.Total > 0
            ? $"{listName} ({progress.Done}/{progress.Total} done): {what}"
            : $"{listName}: {what}";
        return StepOutcome.Running;
    }

    public void Pause() => gbr.SetAutoGather(false);

    public void Resume(DateTime now) => TurnOn(now);

    public void Stop() => Finish(StepOutcome.Done);

    private void TurnOn(DateTime now)
    {
        onSince = now;
        waitingSince = null;
        gbr.SetAutoGather(true);
    }

    private StepOutcome Finish(StepOutcome outcome)
    {
        gbr.SetAutoGather(false);
        if (listsChanged)
        {
            gbr.Restore(previousLists);
            listsChanged = false;
        }
        return outcome;
    }

    /// <summary>True when the inventory holds every quantity on the list (as GatherBuddy Reborn counts it).</summary>
    private bool IsComplete()
    {
        var list = lists.Find(listName);
        if (list == null) return false;
        // Start refuses empty lists, so an empty one now had its finished items removed by GatherBuddy Reborn.
        if (list.Targets.Count == 0) return true;
        var done = list.Targets.Count(t => GameState.ItemCount(t.ItemId) >= t.Quantity);
        progress = (done, list.Targets.Count);
        return done == list.Targets.Count;
    }
}

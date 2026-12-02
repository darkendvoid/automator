using System;
using System.Collections.Generic;
using System.Linq;
using Automator.Core.GameData;
using Automator.Integrations.GatherBuddy;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;

namespace Automator.Core.Sequencing.Run;

/// <summary>
/// Gather: switches on only the chosen GatherBuddy Reborn list, turns auto-gather on and waits until the
/// inventory holds every quantity on the list. Auto-gather then stays on until the character is out of the
/// gathering window (so the node in hand is finished), and only then goes off and the lists are put back.
/// </summary>
public sealed class GatherStepRun : IStepRun
{
    /// <summary>Auto-gather with nothing to gather this long (timed nodes all down, say) ends the step.</summary>
    private static readonly TimeSpan WaitingLimit = TimeSpan.FromMinutes(15);

    /// <summary>After switching auto-gather on, how long before "it's off" means someone turned it off.</summary>
    private static readonly TimeSpan StartGrace = TimeSpan.FromSeconds(5);

    /// <summary>Once the list is complete, how long to let GatherBuddy Reborn finish the node it's on.</summary>
    private static readonly TimeSpan FinishLimit = TimeSpan.FromSeconds(60);

    /// <summary>Out of the gathering window this long counts as finished.</summary>
    private static readonly TimeSpan FinishSettle = TimeSpan.FromSeconds(1.5);

    private readonly GatherBuddyIpc gbr;
    private readonly GatherListSource lists;
    private readonly string listName;
    private readonly Action<LogLevel, string> log;
    private readonly Func<uint, string> itemName;
    private readonly ICondition condition;
    private DateTime? completeAt;
    private DateTime? outOfWindowSince;

    /// <summary>Items that have reached their quantity, so each is reported once.</summary>
    private readonly HashSet<uint> reached = new();
    private bool firstCheck = true;

    private Dictionary<string, bool> previousLists = new();
    private bool listsChanged;
    private DateTime onSince;
    private DateTime? waitingSince;
    private DateTime nextCheck;
    private (int Done, int Total) progress;

    public GatherStepRun(GatherBuddyIpc gbr, GatherListSource lists, string listName,
        Action<LogLevel, string> log, Func<uint, string> itemName, ICondition condition)
    {
        this.condition = condition;
        this.gbr = gbr;
        this.lists = lists;
        this.listName = listName;
        this.log = log;
        this.itemName = itemName;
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
                log(LogLevel.Warning, $"Couldn't pick \"{listName}\" in GatherBuddy Reborn; it will gather whichever lists are switched on there.");
                break;
        }
        if (IsComplete()) return;
        TurnOn(now);
    }

    public StepOutcome Tick(DateTime now)
    {
        if (Message != null) return Finish(StepOutcome.Failed);
        if (completeAt != null) return FinishNode(now);
        if (now < nextCheck) return StepOutcome.Running;
        nextCheck = now.AddSeconds(1);

        if (IsComplete())
        {
            completeAt = now;
            return FinishNode(now);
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

    /// <summary>
    /// The list is complete: leave auto-gather on while the character is still at the node (gathering,
    /// fishing, or mid-action), so GatherBuddy Reborn finishes what it's doing; then switch it off.
    /// </summary>
    private StepOutcome FinishNode(DateTime now)
    {
        var atNode = condition[ConditionFlag.Gathering] || condition[ConditionFlag.ExecutingGatheringAction]
                     || condition[ConditionFlag.Fishing];
        if (atNode)
        {
            outOfWindowSince = null;
            if (now - completeAt < FinishLimit)
            {
                Status = $"{listName} complete; finishing the current node";
                return StepOutcome.Running;
            }
            Message = $"Gathered everything on {listName} (still at the node after {FinishLimit.TotalSeconds:0} seconds; stopping there).";
            return Finish(StepOutcome.Done);
        }

        outOfWindowSince ??= now;
        if (now - outOfWindowSince < FinishSettle) return StepOutcome.Running;
        Message = $"Gathered everything on {listName}.";
        return Finish(StepOutcome.Done);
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
        var already = new List<string>();
        var done = 0;
        foreach (var t in list.Targets)
        {
            var have = GameState.ItemCount(t.ItemId);
            if (have < t.Quantity) continue;
            done++;
            if (!reached.Add(t.ItemId)) continue;
            if (firstCheck) already.Add(itemName(t.ItemId));
            else log(LogLevel.Success, $"Gathered {itemName(t.ItemId)}: {have:N0}/{t.Quantity:N0}");
        }
        if (firstCheck && already.Count > 0)
            log(LogLevel.Info, $"{listName}: already have enough {string.Join(", ", already)}");
        firstCheck = false;
        progress = (done, list.Targets.Count);
        return done == list.Targets.Count;
    }
}

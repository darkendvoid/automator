using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Automator.Core.GameData;
using Automator.Integrations.Artisan;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;

namespace Automator.Core.Sequencing.Run;

/// <summary>
/// Craft: starts an Artisan crafting list and waits for Artisan to finish it. If Artisan pauses the list
/// on its own for a while (out of materials, usually), the list is cancelled and the sequence moves on. The same
/// when Artisan keeps the list running but crafts nothing for a while (it does that when it won't craft a recipe,
/// for want of food or a potion), except that a list that hasn't crafted anything yet is first reset and started
/// again, up to <see cref="MaxRestarts"/> times: Artisan can sit on a list without a word until it's reset. Before starting, the list isn't started at all when Artisan is set to use food,
/// potions or manuals the character doesn't have. When Artisan finishes, the items the list is for are counted: Artisan
/// also finishes a list whose recipes it skipped for want of materials, so a list that made none of one of them fails
/// the step (the run stops rather than going round again for nothing), and one that made only some is a warning.
/// </summary>
public sealed class CraftStepRun : IStepRun
{
    private static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan SelfPauseLimit = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan IdleToFinish = TimeSpan.FromSeconds(2);

    /// <summary>
    /// How long the list may run with nothing happening (no synthesis, repair or materia window, no crafting
    /// action, the character not moving) before it counts as stuck.
    /// </summary>
    private static readonly TimeSpan StallLimit = TimeSpan.FromSeconds(90);

    /// <summary>Restarts of a list that sat idle without crafting anything, before giving up on it.</summary>
    public const int MaxRestarts = 2;

    /// <summary>After resetting Artisan: at least this long, and at most <see cref="RestartLimit"/>, before starting again.</summary>
    private static readonly TimeSpan RestartSettle = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan RestartLimit = TimeSpan.FromSeconds(20);
    // While paused, how soon after stopping Artisan again it may be stopped again (if it won't stay stopped).
    private static readonly TimeSpan RepauseInterval = TimeSpan.FromSeconds(1);

    private static readonly string[] CraftWindows = ["Synthesis", "SynthesisSimple"];

    private static readonly string[] WorkWindows = ["Synthesis", "SynthesisSimple", "Repair", "Materialize", "MaterializeDialog"];

    private readonly ArtisanIpc artisan;
    private readonly Func<List<string>> missingConsumables;
    private readonly Func<List<ArtisanListProducts.Product>> products;
    private List<ArtisanListProducts.Product> planned = [];
    private readonly GameUi ui;
    private readonly ICondition condition;
    private readonly IObjectTable objects;
    private readonly int listId;
    private readonly string listName;

    private DateTime startedAt;
    private bool seenRunning;
    private bool pausedByUs;
    private DateTime? selfPausedSince;
    private DateTime nextRepause = DateTime.MinValue;
    private DateTime? idleSince;
    private bool active;
    private bool skipped;
    private DateTime lastProgress;
    private Vector3 lastPosition;
    private bool crafted;
    private int restarts;
    private DateTime? restartingSince;
    private readonly GameWindows windows;
    private readonly Action<LogLevel, string> log;

    public CraftStepRun(ArtisanIpc artisan, int listId, string listName, Func<List<string>> missingConsumables,
        Func<List<ArtisanListProducts.Product>> products, GameUi ui, ICondition condition, IObjectTable objects,
        GameWindows windows, Action<LogLevel, string> log)
    {
        this.products = products;
        this.windows = windows;
        this.log = log;
        this.artisan = artisan;
        this.missingConsumables = missingConsumables;
        this.ui = ui;
        this.condition = condition;
        this.objects = objects;
        this.listId = listId;
        this.listName = listName;
    }

    public string Status { get; private set; } = "";
    public string? Message { get; private set; }

    public void Start(DateTime now)
    {
        startedAt = now;
        Status = $"Starting {listName} in Artisan";
        if (artisan.Endurance == true)
        {
            Message = "Artisan's Endurance mode is on; switch it off so Artisan can run a list.";
            return;
        }
        if (artisan.ListRunning == true)
        {
            Message = "Artisan is already running a list.";
            return;
        }
        var missing = missingConsumables();
        if (missing.Count > 0)
        {
            Message = $"Not starting {listName}: Artisan is set to use {string.Join("; ", missing)}, and there's " +
                      "none in the bags (nor the buff up). Artisan wouldn't craft those.";
            skipped = true;
            return;
        }
        try
        {
            planned = products();
        }
        catch (Exception ex)
        {
            planned = [];
            DebugLog.Throttled(ex, "Counting a crafting list's items failed", "Counting a crafting list's items failed");
        }
        Message = artisan.StartList(listId) is { } why ? $"Artisan wouldn't start {listName}: {why}" : null;
        active = Message == null;
    }

    public StepOutcome Tick(DateTime now)
    {
        if (skipped) return StepOutcome.DoneWithWarning;
        if (Message != null && !active) return StepOutcome.Failed;
        if (restartingSince is { } since) return TickRestart(now, since);

        var running = artisan.ListRunning;
        if (running == null)
        {
            Message = "Artisan stopped answering (unloaded?).";
            active = false;
            return StepOutcome.Failed;
        }

        if (!seenRunning)
        {
            if (running == true)
            {
                seenRunning = true;
                lastProgress = now;
            }
            else if (now - startedAt > StartTimeout)
            {
                active = false;
                Message = $"Artisan didn't start {listName}; nothing to craft?";
                return StepOutcome.DoneWithWarning;
            }
            return StepOutcome.Running;
        }

        if (running == false)
        {
            // Finished: wait for Artisan to leave the crafting log and settle.
            if (artisan.Busy == true)
            {
                idleSince = null;
                Status = $"Finishing {listName}";
                return StepOutcome.Running;
            }
            idleSince ??= now;
            if (now - idleSince < IdleToFinish) return StepOutcome.Running;
            active = false;
            return Finished();
        }

        if (artisan.ListPaused == true && !pausedByUs)
        {
            lastProgress = now;
            selfPausedSince ??= now;
            Status = $"{listName}: Artisan paused the list";
            if (now - selfPausedSince > SelfPauseLimit)
            {
                var couldnt = StopAndReport();
                Message = couldnt ?? $"Artisan paused {listName} on its own (out of materials?); cancelled it and moving on.";
                return StepOutcome.DoneWithWarning;
            }
            return StepOutcome.Running;
        }

        selfPausedSince = null;
        if (Working()) lastProgress = now;
        if (now - lastProgress > StallLimit)
        {
            if (!crafted && restarts < MaxRestarts)
            {
                restarts++;
                log(LogLevel.Warning, $"Artisan sat on {listName} for {StallLimit.TotalSeconds:0} seconds without crafting; " +
                                      $"resetting Artisan and starting the list again (restart {restarts} of {MaxRestarts})");
                artisan.ResetList();
                restartingSince = now;
                return StepOutcome.Running;
            }
            var notCancelled = StopAndReport();
            Message = $"Artisan kept {listName} running but crafted nothing for {StallLimit.TotalSeconds:0} seconds" +
                      (restarts > 0 ? $", after {restarts} restart{(restarts == 1 ? "" : "s")}" : "") +
                      " (missing food or a potion? Artisan's log says why); " +
                      (notCancelled ?? "cancelled it and moving on.");
            return StepOutcome.DoneWithWarning;
        }
        Status = now - lastProgress > TimeSpan.FromSeconds(15)
            ? $"{listName}: Artisan isn't crafting ({(now - lastProgress).TotalSeconds:0}s)"
            : $"Crafting {listName}";
        return StepOutcome.Running;
    }

    /// <summary>
    /// Artisan finished the list: done when it made everything the list is for, a warning when it made only some of
    /// an item, a failure when it made none of one (it skipped that recipe, out of materials).
    /// </summary>
    private StepOutcome Finished()
    {
        var shortfalls = planned
            .Select(p => (Product: p, Made: Math.Max(0, p.Made(GameState.ItemCount(p.ItemId)))))
            .Where(x => x.Made < x.Product.Planned)
            .ToList();
        if (shortfalls.Count == 0)
        {
            Message = $"Crafted {listName}.";
            return StepOutcome.Done;
        }
        var what = string.Join(", ", shortfalls.Select(x => x.Product.SkipIfEnough
            ? $"{x.Product.Name} (have {x.Made:N0} of {x.Product.Planned:N0})"
            : $"{x.Product.Name} ({x.Made:N0} of {x.Product.Planned:N0})"));
        const string why = "Artisan skips a recipe it runs out of materials for (its log says \"Insufficient materials\"); " +
                           "were materials used up elsewhere or moved out of the bags, say entrusted to a retainer?";
        if (shortfalls.Any(x => x.Made == 0))
        {
            Message = $"Artisan finished {listName} without making {what}. {why}";
            return StepOutcome.Failed;
        }
        Message = $"Artisan finished {listName} but made only {what}. {why}";
        return StepOutcome.DoneWithWarning;
    }

    /// <summary>
    /// After <see cref="ArtisanIpc.ResetList"/>: the crafting log closed and Artisan settled (or a while passed),
    /// then the list starts again from the top, as at the step's start.
    /// </summary>
    private StepOutcome TickRestart(DateTime now, DateTime since)
    {
        Status = $"Restarting {listName} in Artisan (restart {restarts} of {MaxRestarts})";
        var closing = windows.CloseCraftingAndGathering(now);
        var settling = closing != null || artisan.Busy == true || artisan.ListRunning == true || now - since < RestartSettle;
        if (settling && now - since < RestartLimit) return StepOutcome.Running;
        restartingSince = null;
        if (artisan.ListRunning == true) artisan.ResetList();
        if (artisan.StartList(listId) is { } why)
        {
            active = false;
            Message = $"Couldn't restart {listName} in Artisan: {why}; moving on.";
            return StepOutcome.DoneWithWarning;
        }
        startedAt = now;
        lastProgress = now;
        seenRunning = false;
        selfPausedSince = null;
        idleSince = null;
        return StepOutcome.Running;
    }

    /// <summary>Something is happening: a synthesis, repair or materia window, a crafting action, a load, a step taken.</summary>
    private bool Working()
    {
        if (condition[ConditionFlag.ExecutingCraftingAction]) crafted = true;
        foreach (var w in CraftWindows)
            if (ui.IsVisible(w)) crafted = true;
        var moved = false;
        if (objects.LocalPlayer is { } me)
        {
            moved = Vector3.DistanceSquared(me.Position, lastPosition) > 0.09f;
            lastPosition = me.Position;
        }
        if (moved || condition[ConditionFlag.ExecutingCraftingAction] || condition[ConditionFlag.BetweenAreas]
            || condition[ConditionFlag.BetweenAreas51])
            return true;
        foreach (var w in WorkWindows)
            if (ui.IsVisible(w)) return true;
        return false;
    }

    public void Pause()
    {
        if (!active) return;
        pausedByUs = true;
        artisan.RequestStop(true);
    }

    /// <summary>
    /// Every frame while paused: keeps Artisan's list paused. Artisan has one stop request shared by every plugin, so
    /// another plugin clearing it restarts the list under a paused run. AutoRetainer's own Artisan integration does
    /// that: it stops Artisan to do the retainers at a bell in reach, then clears the request when it's done.
    /// </summary>
    public string? Pausing(DateTime now)
    {
        if (!active || !pausedByUs || now < nextRepause) return null;
        if (artisan.ListRunning != true || artisan.ListPaused != false) return null;
        nextRepause = now + RepauseInterval;
        artisan.RequestStop(true);
        log(LogLevel.Warning, $"Another plugin (AutoRetainer's Artisan integration?) restarted {listName} in Artisan while " +
                              "the run is paused; paused it again.");
        return null;
    }

    public void Resume(DateTime now)
    {
        if (!active) return;
        if (!seenRunning) startedAt = now; // the time paused doesn't count towards Artisan starting the list
        artisan.RequestStop(false);
        pausedByUs = false;
        selfPausedSince = null;
        lastProgress = now;
    }

    /// <summary>Stops the list; returns the "couldn't cancel" message when Artisan's list couldn't be cancelled.</summary>
    private string? StopAndReport()
    {
        Message = null;
        Stop();
        return Message;
    }

    public void Stop()
    {
        if (!active) return;
        active = false;
        if (artisan.ListRunning == true && !artisan.CancelList())
            Message = $"Couldn't cancel {listName} in Artisan; it's paused there, cancel it in Artisan's list window.";
    }
}

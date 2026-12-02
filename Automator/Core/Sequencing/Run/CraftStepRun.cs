using System;
using Automator.Integrations.Artisan;

namespace Automator.Core.Sequencing.Run;

/// <summary>
/// Craft: starts an Artisan crafting list and waits for Artisan to finish it. If Artisan pauses the list
/// on its own for a while (out of materials, usually), the list is cancelled and the sequence moves on.
/// </summary>
public sealed class CraftStepRun : IStepRun
{
    private static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan SelfPauseLimit = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan IdleToFinish = TimeSpan.FromSeconds(2);

    private readonly ArtisanIpc artisan;
    private readonly int listId;
    private readonly string listName;

    private DateTime startedAt;
    private bool seenRunning;
    private bool pausedByUs;
    private DateTime? selfPausedSince;
    private DateTime? idleSince;
    private bool active;

    public CraftStepRun(ArtisanIpc artisan, int listId, string listName)
    {
        this.artisan = artisan;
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
        Message = artisan.StartList(listId) is { } why ? $"Artisan wouldn't start {listName}: {why}" : null;
        active = Message == null;
    }

    public StepOutcome Tick(DateTime now)
    {
        if (Message != null && !active) return StepOutcome.Failed;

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
            Message = $"Crafted {listName}.";
            return StepOutcome.Done;
        }

        if (artisan.ListPaused == true && !pausedByUs)
        {
            selfPausedSince ??= now;
            Status = $"{listName}: Artisan paused the list";
            if (now - selfPausedSince > SelfPauseLimit)
            {
                Stop();
                Message = $"Artisan paused {listName} on its own (out of materials?); cancelled it and moving on.";
                return StepOutcome.DoneWithWarning;
            }
            return StepOutcome.Running;
        }

        selfPausedSince = null;
        Status = $"Crafting {listName}";
        return StepOutcome.Running;
    }

    public void Pause()
    {
        if (!active) return;
        pausedByUs = true;
        artisan.RequestStop(true);
    }

    public void Resume(DateTime now)
    {
        if (!active) return;
        artisan.RequestStop(false);
        pausedByUs = false;
        selfPausedSince = null;
    }

    public void Stop()
    {
        if (!active) return;
        active = false;
        if (artisan.ListRunning == true && !artisan.CancelList())
            Message = $"Couldn't cancel {listName} in Artisan; it's paused there, cancel it in Artisan's list window.";
    }
}

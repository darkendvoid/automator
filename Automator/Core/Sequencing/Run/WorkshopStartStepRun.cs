using System;
using System.Linq;
using Automator.Core.GameData;
using Automator.Core.Workshop;
using Automator.Integrations.Navigation;
using Dalamud.Plugin.Services;

namespace Automator.Core.Sequencing.Run;

/// <summary>
/// Start Workshop Project: at the fabrication station, begins the chosen project from the company crafting log.
/// Never touches a project that's already in progress (no aborting, discontinuing or replacing: the station menu
/// is read first and the step ends there), and a finished one is collected first. Fails with a clear message when
/// the project isn't in the log (its draft isn't registered) or the game doesn't start it.
/// </summary>
public sealed unsafe class WorkshopStartStepRun : WorkshopStationRun
{
    private enum S { ReadMenu, ReadMaterial, WaitCollect, WaitCollected, WaitLog, WaitList, WaitCraftPrompt, AfterStart }

    private static readonly TimeSpan StepTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan ClickDelay = TimeSpan.FromMilliseconds(300);

    private readonly WorkshopProject project;

    private S s;
    private DateTime continueAt;
    private DateTime deadline = DateTime.MaxValue;
    private string? timeoutMessage;
    private bool collectedFirst;
    /// <summary>Set once "Craft X?" has been answered Yes (or must have been, by another plugin): from then on a project in progress is ours.</summary>
    private bool startConfirmed;
    private bool retriedType;
    private int collectRechecks;
    private int verifyRechecks;
    private DateTime listSince;
    private DateTime listPickedAt;

    public WorkshopStartStepRun(WorkshopProject project, IStepRun travel, WorkshopScreens screens, GameUi ui, NavigationIpc navigation,
        IObjectTable objects, ICondition condition, Func<uint, string> itemName, Action<LogLevel, string> log)
        : base(travel, screens, ui, navigation, objects, condition, itemName, log)
    {
        this.project = project;
    }

    protected override void OnStationOpen(bool materialWindowOpen, DateTime now)
    {
        // The material window up means a project is running.
        if (materialWindowOpen) Go(S.ReadMaterial, "Reading the project in progress", now);
        else Go(S.ReadMenu, "Reading the station menu", now, TimeSpan.Zero);
    }

    private void Go(S next, string status, DateTime now, TimeSpan? delay = null, TimeSpan? timeout = null, string? onTimeout = null)
    {
        s = next;
        Status = status;
        continueAt = now + (delay ?? ClickDelay);
        deadline = continueAt + (timeout ?? StepTimeout);
        timeoutMessage = onTimeout;
    }

    protected override StepOutcome TickStation(DateTime now)
    {
        if (now < continueAt) return StepOutcome.Running;
        if (now > deadline)
        {
            // The material window never filled in, yet it's up: a project is running, whatever it is.
            if (s == S.ReadMaterial) return startConfirmed ? Finish($"Started {project.Name}.") : InProgress("");
            return Fail(timeoutMessage ?? $"Timed out ({Status}).");
        }
        return s switch
        {
            S.ReadMenu => TickMenu(now),
            S.ReadMaterial => TickReadMaterial(),
            S.WaitCollect => TickWaitCollect(now),
            S.WaitCollected => TickWaitCollected(now),
            S.WaitLog => TickWaitLog(now),
            S.WaitList => TickWaitList(now),
            S.WaitCraftPrompt => TickWaitCraftPrompt(now),
            _ => TickAfterStart(now),
        };
    }

    // ---- Station menu ----------------------------------------------------------------------------------------

    private StepOutcome TickMenu(DateTime now)
    {
        var entries = Screens.StationMenu();
        if (entries == null)
        {
            if (Screens.MaterialWindow() != null) Go(S.ReadMaterial, "Reading the project in progress", now);
            else if (now > deadline - TimeSpan.FromSeconds(1)) Reopen(now, TimeSpan.Zero);
            return StepOutcome.Running;
        }

        int Find(System.Text.RegularExpressions.Regex regex) => entries.FindIndex(regex.IsMatch);
        var contribute = Find(Strings.MenuContribute);
        var advance = Find(Strings.MenuAdvancePhase);
        var complete = Find(Strings.MenuCompleteConstruction);
        var collect = Find(Strings.MenuCollect);
        var log = Find(Strings.MenuCraftingLog);
        var discontinue = Find(Strings.MenuDiscontinue);

        // A project in progress (any phase): leave it alone, whatever the chosen one is. "Discontinue project" being
        // offered says the same (a finished one that's waiting to be collected is dealt with below).
        if (contribute >= 0 || advance >= 0 || complete >= 0 || (discontinue >= 0 && collect < 0))
        {
            // Finish/InProgress close the menu themselves, once.
            if (startConfirmed) return Finish($"Started {project.Name}.");
            if (complete >= 0)
            {
                var name = Strings.MenuCompleteConstruction.Match(entries[complete]).Groups is { Count: > 1 } g
                    ? g[1].Value.TrimEnd('.', ' ') : "";
                return InProgress(name);
            }
            if (contribute >= 0 && PickMenuEntry(entries, contribute))
            {
                Go(S.ReadMaterial, "Reading the project in progress", now);
                return StepOutcome.Running;
            }
            return InProgress("");
        }

        if (startConfirmed)
        {
            // The station may not show the new project at once: look once more before saying it didn't start.
            if (verifyRechecks++ < 1)
            {
                Go(S.ReadMenu, "Checking that the project started", now, TimeSpan.FromSeconds(3));
                return StepOutcome.Running;
            }
            return Fail($"The game didn't start {project.Name}: the station still shows no project in progress.");
        }

        if (collect >= 0)
        {
            if (collectedFirst)
            {
                // The product may take a moment to leave the station; after that, bags that are full are the usual reason.
                if (collectRechecks++ < 1)
                {
                    Go(S.ReadMenu, "Checking that the finished product was collected", now, TimeSpan.FromSeconds(3));
                    return StepOutcome.Running;
                }
                return Fail("The station still offers the finished product after collecting it. Are the bags full?");
            }
            if (!PickMenuEntry(entries, collect)) return Fail("Couldn't pick \"Collect finished product\" at the station.");
            collectedFirst = true;
            Go(S.WaitCollect, "Collecting the finished product first", now);
            return StepOutcome.Running;
        }

        if (log >= 0)
        {
            if (!PickMenuEntry(entries, log)) return Fail("Couldn't open the company crafting log at the station.");
            retriedType = false;
            Go(S.WaitLog, "Opening the company crafting log", now, TimeSpan.FromMilliseconds(500), TimeSpan.FromSeconds(8),
                "The company crafting log didn't open.");
            return StepOutcome.Running;
        }

        return Fail("The station menu offers no way to start a project.");
    }

    /// <summary>Ends without starting anything: a project is running at the station, and it's left exactly as it is. A warning, as nothing was started.</summary>
    private StepOutcome InProgress(string name)
        => Finish(name.Length > 0
            ? $"Not started: {name} is already in progress at the fabrication station, so it's left as it is."
            : "Not started: a project is already in progress at the fabrication station, so it's left as it is.", true);

    private StepOutcome TickReadMaterial()
    {
        var material = Screens.MaterialWindow();
        if (material == null) return StepOutcome.Running;
        // The project we just started shows here too (the menu came back as the material window).
        if (startConfirmed) return Finish($"Started {project.Name}.");
        var state = WorkshopScreens.ReadState(material);
        if (state == null || state.ResultItemId == 0) return StepOutcome.Running; // the timeout ends it as "in progress"
        var name = ItemName(state.ResultItemId);
        return InProgress(name);
    }

    // ---- Collecting a finished product -----------------------------------------------------------------------

    private StepOutcome TickWaitCollect(DateTime now)
    {
        var prompt = Screens.YesNoPrompt();
        if (prompt == null) return StepOutcome.Running;
        if (Strings.ConfirmCollect.IsMatch(prompt))
        {
            Answer(true);
            Log(LogLevel.Info, $"Collecting: {prompt}");
            Go(S.WaitCollected, "Collecting the finished product first", now, TimeSpan.FromMilliseconds(500));
            return StepOutcome.Running;
        }
        return Unexpected(prompt);
    }

    private StepOutcome TickWaitCollected(DateTime now)
    {
        if (Screens.YesNoPrompt() != null) return StepOutcome.Running;
        // The station's menu may come back by itself (the character stays "busy" while it's up): read it as it is.
        if (Screens.StationMenu() is { } menu && Strings.IsStationMenu(menu))
        {
            Go(S.ReadMenu, "Reading the station menu", now, TimeSpan.FromSeconds(1));
            return StepOutcome.Running;
        }
        if (IsBusy()) return StepOutcome.Running;
        Reopen(now, TimeSpan.FromSeconds(2));
        return StepOutcome.Running;
    }

    // ---- The company crafting log ----------------------------------------------------------------------------

    private StepOutcome TickWaitLog(DateTime now)
    {
        var log = Screens.CraftingLog();
        if (log == null) return StepOutcome.Running;
        Log(LogLevel.Info, $"Looking for {project.Name} in the company crafting log");
        WorkshopScreens.LogSelectType(log, project.CategoryId, project.TypeId);
        listSince = now;
        Go(S.WaitList, "Finding the project in the crafting log", now, TimeSpan.FromMilliseconds(400), TimeSpan.FromSeconds(6),
            NotInLog());
        return StepOutcome.Running;
    }

    private string NotInLog()
        => $"{project.Name} isn't in the company crafting log (its draft may not be registered yet), so it couldn't be started.";

    private StepOutcome TickWaitList(DateTime now)
    {
        var log = Screens.CraftingLog();
        if (log == null) return StepOutcome.Running;
        var list = WorkshopScreens.ReadLogList(log);
        if (list.Exists(p => p.Id == project.Id))
        {
            WorkshopScreens.LogSelectProject(log, project.Id);
            listPickedAt = now;
            Go(S.WaitCraftPrompt, "Starting the project", now, TimeSpan.FromMilliseconds(300), TimeSpan.FromSeconds(6),
                $"The game didn't ask to start {project.Name} (is something else in the way, or its draft not registered?).");
            return StepOutcome.Running;
        }
        // The list may not have switched to the type yet: ask once more before giving up.
        if (!retriedType && now - listSince > TimeSpan.FromSeconds(2.5))
        {
            retriedType = true;
            WorkshopScreens.LogSelectType(log, project.CategoryId, project.TypeId);
        }
        return StepOutcome.Running;
    }

    private StepOutcome TickWaitCraftPrompt(DateTime now)
    {
        var prompt = Screens.YesNoPrompt();
        if (prompt == null)
        {
            // Another plugin (YesAlready) may have answered the prompt before it was seen: with the log gone, or the
            // station menu back, look at the menu to see whether the project started.
            var gone = !Screens.IsOpen(WorkshopScreens.CraftingLogWindow)
                       || (Screens.StationMenu() is { } menu && Strings.IsStationMenu(menu));
            if (gone && now - listPickedAt > TimeSpan.FromMilliseconds(800))
            {
                Log(LogLevel.Info, $"The \"Craft?\" prompt was already answered; checking whether {project.Name} started");
                startConfirmed = true;
                Go(S.AfterStart, "Starting the project", now, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(10),
                    $"The game didn't finish starting {project.Name}.");
            }
            return StepOutcome.Running;
        }
        if (Strings.ConfirmCraft.IsMatch(prompt))
        {
            if (!prompt.Contains(project.Name, StringComparison.OrdinalIgnoreCase))
                Log(LogLevel.Warning, $"The game asks \"{prompt}\" for {project.Name}; going ahead (it picked the project by its id).");
            Answer(true);
            startConfirmed = true;
            Log(LogLevel.Info, $"Starting {project.Name}");
            Go(S.AfterStart, "Starting the project", now, TimeSpan.FromSeconds(1.5), TimeSpan.FromSeconds(10),
                $"The game didn't finish starting {project.Name}.");
            return StepOutcome.Running;
        }
        return Unexpected(prompt);
    }

    private StepOutcome TickAfterStart(DateTime now)
    {
        if (Screens.YesNoPrompt() != null) return StepOutcome.Running;
        // The station's menu came back by itself (the character stays "busy" while it's up): read it, no need to reopen.
        if (Screens.StationMenu() is { } menu && Strings.IsStationMenu(menu))
        {
            Go(S.ReadMenu, "Checking that the project started", now, TimeSpan.FromMilliseconds(500));
            return StepOutcome.Running;
        }
        // The log may stay up: clear it and look at the menu afresh.
        if (Screens.OpenWindow() != null)
        {
            Screens.CloseAllNow();
            continueAt = now + TimeSpan.FromMilliseconds(500);
            return StepOutcome.Running;
        }
        if (IsBusy()) return StepOutcome.Running;
        Reopen(now, TimeSpan.FromSeconds(1));
        return StepOutcome.Running;
    }

    private StepOutcome Unexpected(string prompt)
    {
        Answer(false);
        return Fail($"The station asked something unexpected (\"{prompt}\"); answered No and stopped.");
    }
}

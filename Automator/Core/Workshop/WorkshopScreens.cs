using System;
using System.Collections.Generic;
using System.Linq;
using Automator.Core.GameData;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Game.Chat;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace Automator.Core.Workshop;

/// <summary>What the material window shows for one material of the current phase.</summary>
public sealed class WorkshopMaterial
{
    public required int Index { get; init; }
    public required uint ItemId { get; init; }
    public required string Name { get; init; }

    /// <summary>How many have to be handed in at once (one "step").</summary>
    public required uint CountPerStep { get; init; }

    public required uint StepsComplete { get; init; }
    public required uint StepsTotal { get; init; }
    public required bool Finished { get; init; }

    public bool Done => Finished || StepsComplete >= StepsTotal;
}

/// <summary>What the material window shows for the running project.</summary>
public sealed class WorkshopState
{
    public required uint ResultItemId { get; init; }
    public required uint PhasesComplete { get; init; }
    public required uint PhasesTotal { get; init; }
    public required IReadOnlyList<WorkshopMaterial> Materials { get; init; }

    public bool PhaseComplete => Materials.All(m => m.Done);
}

/// <summary>
/// Reads and clicks the windows of the fabrication station (material window, Request hand-over, item picker,
/// company crafting log), and closes them all again. Also counts the game's own signals the station loop waits
/// on: the Request window refreshing, and "project is being progressed". Game thread only.
/// </summary>
public sealed unsafe class WorkshopScreens : IDisposable
{
    /// <summary>Workshop zones: the three original districts, Shirogane and Empyreum.</summary>
    public static readonly HashSet<uint> WorkshopTerritories = [423, 424, 425, 653, 984];

    /// <summary>EventObj base ids of the fabrication station in each workshop.</summary>
    public static readonly HashSet<uint> StationIds = [2005236, 2005238, 2005240, 2007821, 2011588];

    public const string RequestWindow = "Request";
    public const string ItemPickerWindow = "ContextIconMenu";
    public const string CraftingLogWindow = "CompanyCraftRecipeNoteBook";

    private static readonly TimeSpan CloseThrottle = TimeSpan.FromMilliseconds(400);
    private static readonly TimeSpan ExitLimit = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan ExitClear = TimeSpan.FromMilliseconds(500);

    private readonly GameUi ui;
    private readonly IClientState clientState;
    private readonly IAddonLifecycle lifecycle;
    private readonly IChatGui chat;
    private readonly IToastGui toast;
    private readonly IFramework framework;
    private readonly WorkshopStrings? strings;
    private DateTime lastClose = DateTime.MinValue;
    private bool exiting;
    private DateTime exitStarted;
    private DateTime? exitClearSince;
    private Func<DateTime, string?>? exitExtra;

    /// <summary>
    /// <paramref name="strings"/> is null when the game's menu and prompt texts couldn't be read (<paramref name="stringsError"/>
    /// says why): the plugin still loads, and the two workshop steps fail their check with that message.
    /// </summary>
    public WorkshopScreens(GameUi ui, IClientState clientState, IAddonLifecycle lifecycle, IChatGui chat, IToastGui toast,
        IFramework framework, WorkshopStrings? strings, string? stringsError)
    {
        this.framework = framework;
        StringsError = stringsError;
        this.ui = ui;
        this.clientState = clientState;
        this.lifecycle = lifecycle;
        this.chat = chat;
        this.toast = toast;
        this.strings = strings;
        lifecycle.RegisterListener(AddonEvent.PostRefresh, RequestWindow, OnRequestRefresh);
        chat.LogMessage += OnLogMessage;
        toast.ErrorToast += OnErrorToast;
    }

    public WorkshopStrings Strings => strings ?? throw new InvalidOperationException("The workshop texts weren't read.");

    /// <summary>Whether the workshop texts were read, so the workshop steps can run.</summary>
    public bool Ready => strings != null;

    /// <summary>Why the workshop texts couldn't be read, or null when they were.</summary>
    public string? StringsError { get; }

    /// <summary>How many times the Request window has refreshed (it does once the picked item is in its slot).</summary>
    public int RequestRefreshes { get; private set; }

    /// <summary>How many times the game said the project is still being progressed.</summary>
    public int ProjectBusySignals { get; private set; }

    private void OnRequestRefresh(AddonEvent type, AddonArgs args) => RequestRefreshes++;

    private void OnLogMessage(ILogMessage message)
    {
        if (message.LogMessageId == WorkshopStrings.ProjectBusyLogMessage) ProjectBusySignals++;
    }

    private void OnErrorToast(ref SeString message, ref bool isHandled)
    {
        if (strings != null && strings.ProjectBusy.IsMatch(WorkshopStrings.Normalize(message.TextValue))) ProjectBusySignals++;
    }

    public void Dispose()
    {
        CancelExit();
        lifecycle.UnregisterListener(AddonEvent.PostRefresh, RequestWindow, OnRequestRefresh);
        chat.LogMessage -= OnLogMessage;
        toast.ErrorToast -= OnErrorToast;
    }

    public bool InWorkshop => clientState.IsLoggedIn && WorkshopTerritories.Contains(clientState.TerritoryType);

    // ---- Reading ---------------------------------------------------------------------------------------------

    /// <summary>
    /// The material window. Its addon depends on the project (SubmarinePartsMenu for submersible and airship parts,
    /// others for housing items), so it's found through the agent that owns it.
    /// </summary>
    public AtkUnitBase* MaterialWindow()
    {
        var agent = AgentModule.Instance()->GetAgentByInternalId(AgentId.CompanyCraftMaterial);
        if (agent == null || !agent->IsAgentActive()) return null;
        var addonId = agent->GetAddonId();
        if (addonId == 0) return null;
        var addon = RaptureAtkUnitManager.Instance()->GetAddonById((ushort)addonId);
        return addon != null && addon->IsVisible && addon->IsReady ? addon : null;
    }

    /// <summary>
    /// Reads the project from the material window's values. The layout has 12 slots per column: item ids from 12,
    /// names from 36, count per step from 60, steps done from 108, steps total from 120, finished flags from 132.
    /// </summary>
    public static WorkshopState? ReadState(AtkUnitBase* addon)
    {
        if (addon == null || addon->AtkValues == null || addon->AtkValuesCount < 156) return null;
        var v = addon->AtkValues;
        var count = (int)Math.Min(v[11].UInt, 12);
        var materials = new List<WorkshopMaterial>(count);
        for (var i = 0; i < count; i++)
        {
            materials.Add(new WorkshopMaterial
            {
                Index = i,
                ItemId = v[12 + i].UInt,
                Name = Text(v[36 + i]),
                CountPerStep = v[60 + i].UInt,
                StepsComplete = v[108 + i].UInt,
                StepsTotal = v[120 + i].UInt,
                Finished = v[132 + i].UInt > 0,
            });
        }
        return new WorkshopState
        {
            ResultItemId = v[0].UInt,
            PhasesComplete = v[6].UInt,
            PhasesTotal = v[7].UInt,
            Materials = materials,
        };
    }

    private static string Text(AtkValue value)
        => value.Type is AtkValueType.String or AtkValueType.ManagedString or AtkValueType.ConstString && value.String.Value != null
            ? GameUi.Text(value.String.Value)
            : "";

    /// <summary>The Request (hand-over) window, when it's up and set up.</summary>
    public AtkUnitBase* RequestReady() => ui.Ready(RequestWindow);

    /// <summary>The item picker, when it's up and set up.</summary>
    public AtkUnitBase* PickerReady() => ui.Ready(ItemPickerWindow);

    public bool IsOpen(string window) => ui.IsVisible(window);

    /// <summary>The company crafting log, when it's up and set up.</summary>
    public AtkUnitBase* CraftingLog() => ui.Ready(CraftingLogWindow);

    /// <summary>The projects the crafting log's current list shows (row id and name), read from its values.</summary>
    public static List<(uint Id, string Name)> ReadLogList(AtkUnitBase* log)
    {
        var list = new List<(uint, string)>();
        if (log == null || log->AtkValues == null || log->AtkValuesCount < 14) return list;
        var v = log->AtkValues;
        var shown = (int)v[13].UInt;
        for (var i = 0; i < shown && 17 + 4 * i < log->AtkValuesCount; i++)
            list.Add((v[14 + 4 * i].UInt, Text(v[17 + 4 * i])));
        return list;
    }

    /// <summary>The prompt of the open Yes/No window, or null when none is up.</summary>
    public string? YesNoPrompt()
    {
        var yesno = ui.Ready("SelectYesno");
        return yesno == null ? null : WorkshopStrings.Normalize(GameUi.YesNoPrompt(yesno));
    }

    /// <summary>The station menu's entries when its menu is up, else null.</summary>
    public List<string>? StationMenu()
    {
        var menu = ui.Ready("SelectString");
        return menu == null ? null : GameUi.SelectStringEntries(menu).Select(WorkshopStrings.Normalize).ToList();
    }

    // ---- Clicking --------------------------------------------------------------------------------------------

    /// <summary>Asks the material window to hand in a step of material <paramref name="index"/>; opens Request.</summary>
    public static void Contribute(AtkUnitBase* material, int index, uint count)
    {
        var values = stackalloc AtkValue[4];
        values[0].SetInt(0);
        values[1].SetUInt((uint)index);
        values[2].SetUInt(count);
        values[3].Type = AtkValueType.Undefined;
        material->FireCallback(4, values, false);
    }

    /// <summary>In the Request window: click the empty item slot, which opens the item picker.</summary>
    public static void OpenItemPicker(AtkUnitBase* request)
    {
        var values = stackalloc AtkValue[4];
        values[0].SetInt(2);
        values[1].SetUInt(0);
        values[2].SetUInt(44);
        values[3].SetUInt(0);
        request->FireCallback(4, values, false);
    }

    /// <summary>In the item picker: pick the first matching stack.</summary>
    public static void PickFirstStack(AtkUnitBase* picker)
    {
        var values = stackalloc AtkValue[5];
        values[0].SetInt(0);
        values[1].SetInt(0);
        values[2].SetUInt(20802);
        values[3].SetUInt(0);
        values[4].Type = AtkValueType.Undefined;
        picker->FireCallback(5, values, false);
    }

    /// <summary>In the Request window: press "Hand Over".</summary>
    public static void HandOver(AtkUnitBase* request)
    {
        var values = stackalloc AtkValue[4];
        values[0].SetInt(0);
        values[1].SetUInt(0);
        values[2].SetUInt(0);
        values[3].SetUInt(0);
        request->FireCallback(4, values, false);
        request->Close(false);
    }

    /// <summary>In the crafting log: show the list of one category's type ("Airship Hull" under Airships &amp; Submersibles).</summary>
    public static void LogSelectType(AtkUnitBase* log, uint category, uint type)
    {
        var values = stackalloc AtkValue[8];
        values[0].SetInt(2);
        values[1].Type = AtkValueType.Undefined;
        values[2].SetUInt(category);
        values[3].SetUInt(type);
        values[4].SetUInt(0);
        values[5].SetUInt(0);
        values[6].SetUInt(0);
        values[7].Type = AtkValueType.Undefined;
        log->FireCallback(8, values, false);
    }

    /// <summary>In the crafting log: select the project (its CompanyCraftSequence row) in the list; the game asks "Craft ...?".</summary>
    public static void LogSelectProject(AtkUnitBase* log, uint projectId)
    {
        var values = stackalloc AtkValue[8];
        values[0].SetInt(1);
        values[1].Type = AtkValueType.Undefined;
        values[2].Type = AtkValueType.Undefined;
        values[3].Type = AtkValueType.Undefined;
        values[4].SetUInt(projectId);
        values[5].Type = AtkValueType.Undefined;
        values[6].Type = AtkValueType.Undefined;
        values[7].Type = AtkValueType.Undefined;
        log->FireCallback(8, values, false);
    }

    /// <summary>
    /// Skips the cutscene that's playing, as if you had pressed Escape and confirmed "Skip cutscene?".
    /// <c>UIInputModule</c> keeps the running cutscene's skip handler at +0x38 (null when it can't be skipped);
    /// sending it event 11 with value 0 is what the confirmation's "Yes" does.
    /// </summary>
    public static bool TrySkipCutscene()
    {
        var uiModule = UIModule.Instance();
        if (uiModule == null) return false;
        var input = (byte*)uiModule->GetUIInputModule();
        if (input == null) return false;
        var skipHandler = *(AtkModuleInterface.AtkEventInterface**)(input + 0x38);
        if (skipHandler == null) return false;
        var result = new AtkValue();
        var option = new AtkValue();
        option.SetInt(0);
        skipHandler->ReceiveEvent(&result, &option, 1, 11);
        return true;
    }

    // ---- Closing ---------------------------------------------------------------------------------------------

    /// <summary>
    /// The windows the station opens that are still up, as text for a status line, or null when none is. The
    /// station menu counts only when it's the station's own.
    /// </summary>
    public string? OpenWindow()
    {
        if (ui.IsVisible(CraftingLogWindow)) return "the company crafting log";
        if (MaterialWindow() != null) return "the material window";
        if (!InWorkshop) return null;
        if (ui.IsVisible(RequestWindow)) return "the hand-over window";
        if (ui.IsVisible(ItemPickerWindow)) return "the item picker";
        if (strings != null && StationMenu() is { } entries && strings.IsStationMenu(entries)) return "the fabrication station menu";
        if (YesNoPrompt() is { } prompt && IsWorkshopPrompt(prompt)) return "the confirmation window";
        return null;
    }

    private bool IsWorkshopPrompt(string prompt)
        => strings != null && (strings.ConfirmContribute.IsMatch(prompt) || strings.ConfirmHighQuality.IsMatch(prompt) || strings.ConfirmCraft.IsMatch(prompt)
           || strings.ConfirmCollect.IsMatch(prompt) || strings.ConfirmDiscontinue.IsMatch(prompt));

    /// <summary>
    /// One step towards no workshop window being open: what it's waiting on, or null once none is. Safe to call every
    /// frame (it acts at most every 400 ms). Menus are closed with "Nothing", prompts answered No; never anything
    /// else, and never "Discontinue project".
    /// </summary>
    public string? Close(DateTime now)
    {
        if (OpenWindow() is not { } open) return null;
        if (now - lastClose < CloseThrottle) return $"closing {open}";
        lastClose = now;
        CloseAllNow();
        return $"closing {open}";
    }

    /// <summary>
    /// Closes the workshop windows over the next frames, until none has been up for half a second (or five seconds
    /// have passed): a Request or material window that reappears a frame after the first close doesn't stay open.
    /// <paramref name="extra"/> is asked each frame for anything else of the step's still closing (null when nothing).
    /// </summary>
    public void BeginExit(Func<DateTime, string?>? extra = null)
    {
        CloseAllNow();
        exitStarted = DateTime.Now;
        exitClearSince = null;
        exitExtra = extra;
        if (exiting) return;
        exiting = true;
        framework.Update += OnExitUpdate;
    }

    /// <summary>Stops an exit in progress (a new workshop step is starting and mustn't have its windows closed).</summary>
    public void CancelExit()
    {
        if (!exiting) return;
        exiting = false;
        exitExtra = null;
        framework.Update -= OnExitUpdate;
    }

    private void OnExitUpdate(IFramework _)
    {
        var now = DateTime.Now;
        var open = Close(now);
        var extra = exitExtra?.Invoke(now);
        if (open != null || extra != null) exitClearSince = null;
        else exitClearSince ??= now;
        if (now - exitStarted > ExitLimit || (exitClearSince is { } since && now - since >= ExitClear)) CancelExit();
    }

    /// <summary>Closes every workshop window that's up, right now (once through).</summary>
    public void CloseAllNow()
    {
        lastClose = DateTime.Now; // the windows take a frame to go: the throttled Close shouldn't fire a second time at once
        // The prompt first: it sits on top of the others.
        var yesno = ui.Ready("SelectYesno");
        if (yesno != null && IsWorkshopPrompt(WorkshopStrings.Normalize(GameUi.YesNoPrompt(yesno))))
            GameUi.Fire(yesno, 1);

        var menu = ui.Ready("SelectString");
        if (menu != null)
        {
            var entries = GameUi.SelectStringEntries(menu).Select(WorkshopStrings.Normalize).ToList();
            if (strings != null && strings.IsStationMenu(entries))
            {
                var nothing = entries.FindIndex(strings.MenuNothing.IsMatch);
                GameUi.Fire(menu, nothing >= 0 ? nothing : -1);
            }
        }

        var log = ui.Visible(CraftingLogWindow);
        if (log != null) log->Close(true);
        var material = MaterialWindow();
        if (material != null) material->Close(true);
        if (InWorkshop)
        {
            var picker = ui.Visible(ItemPickerWindow);
            if (picker != null) picker->Close(true);
            var request = ui.Visible(RequestWindow);
            if (request != null) request->Close(true);
        }
    }
}

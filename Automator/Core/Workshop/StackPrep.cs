using System;
using System.Collections.Generic;
using System.Linq;
using Automator.Core.GameData;
using Automator.Core.Lists;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using Lumina.Excel.Sheets;

namespace Automator.Core.Workshop;

public enum StackPrepOutcome { Running, Done, Failed }

/// <summary>
/// Makes one stack in the main bags (InventoryType.Inventory1-4) holding at least <c>needed</c> of an item, from its
/// NQ and HQ stacks: merges stacks of the same quality, and lowers the quality of HQ stacks only when that's what it
/// takes (no stack, NQ or HQ, already holds <c>needed</c>).
/// </summary>
/// <remarks>
/// The plan is re-made from the bags on every step, so it never depends on what an earlier step was expected to do:
/// whatever the game actually did (a lowered stack that merged by itself, a merge that only partly fitted) the next
/// step starts from the real picture. One action per step, and the next waits until the bags show the change.
///
/// Lowering quality uses the item's right-click menu, as a player would: "Lower Quality" is Addon row 154 and the
/// confirmation, if the game asks one, starts like Addon row 155 ("Lower the quality of ... resulting in the
/// following:"). Both are read from game data. The game lowers the whole stack at once.
/// </remarks>
public sealed unsafe class StackPrep
{
    private static readonly InventoryType[] Bags =
        [InventoryType.Inventory1, InventoryType.Inventory2, InventoryType.Inventory3, InventoryType.Inventory4];

    private static readonly TimeSpan ChangeTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan MenuTimeout = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan Settle = TimeSpan.FromMilliseconds(250);

    private const uint LowerQualityRow = 154;
    private static readonly uint[] LowerPromptRows = [155, 156, 158];

    private readonly IPluginLog log;
    private readonly GameUi ui;
    private readonly Action<LogLevel, string> activity;

    private enum Phase { Idle, AwaitChange, OpenMenu, AwaitPrompt }

    private readonly record struct Stack(InventoryType Bag, int Slot, int Quantity, bool High);

    private Phase phase = Phase.Idle;
    private uint itemId;
    private int needed;
    private int stackSize;
    private string itemName = "";
    private bool begun;
    private DateTime since;
    private DateTime notBefore;
    private string signature = "";
    private bool menuOpened;
    private bool promptAnswered;
    private int lowered;
    private int merges;
    private string? lowerText;
    private string[] lowerPromptStarts = [];

    public StackPrep(IPluginLog log, GameUi ui, Action<LogLevel, string> activity)
    {
        this.log = log;
        this.ui = ui;
        this.activity = activity;
    }

    public string Status { get; private set; } = "";
    public string? Message { get; private set; }

    // ---------------------------------------------------------------- reading the bags

    private static List<Stack> Stacks(uint itemId)
    {
        var result = new List<Stack>();
        var inv = InventoryManager.Instance();
        if (inv == null) return result;
        foreach (var bag in Bags)
        {
            var container = inv->GetInventoryContainer(bag);
            if (container == null) continue;
            for (var i = 0; i < container->Size; i++)
            {
                var item = container->GetInventorySlot(i);
                if (item == null || item->GetBaseItemId() != itemId || item->IsCollectable()) continue;
                result.Add(new Stack(bag, i, (int)item->GetQuantity(), item->IsHighQuality()));
            }
        }
        return result;
    }

    /// <summary>True when some single stack (NQ or HQ) in the main bags already holds <paramref name="needed"/>.</summary>
    public static bool HasStack(uint itemId, int needed) => Stacks(itemId).Any(s => s.Quantity >= needed);

    /// <summary>Total of the item in the main bags, NQ + HQ.</summary>
    public static int Total(uint itemId) => Stacks(itemId).Sum(s => s.Quantity);

    private static string Signature(List<Stack> stacks)
        => string.Join(';', stacks.Select(s => $"{(int)s.Bag}.{s.Slot}.{s.Quantity}.{(s.High ? 'h' : 'n')}"));

    // ---------------------------------------------------------------- starting

    /// <summary>Starts preparing; call Tick every frame until it's no longer Running.</summary>
    public void Begin(uint itemId, int needed)
    {
        this.itemId = itemId;
        this.needed = needed;
        phase = Phase.Idle;
        begun = true;
        Message = null;
        lowered = 0;
        merges = 0;
        menuOpened = false;
        promptAnswered = false;
        notBefore = DateTime.MinValue;
        Status = "Checking the stacks";
        stackSize = 0;
        itemName = $"item {itemId}";
        try
        {
            var data = Plugin.DataManager;
            if (data.GetExcelSheet<Item>().GetRowOrDefault(itemId) is { } item)
            {
                stackSize = (int)item.StackSize;
                var name = item.Name.ExtractText();
                if (name.Length > 0) itemName = name;
            }
            var addon = data.GetExcelSheet<Addon>();
            lowerText = addon.GetRowOrDefault(LowerQualityRow)?.Text.ExtractText();
            // The prompt carries the item's name inside; what's before it is fixed text to recognise it by.
            lowerPromptStarts = LowerPromptRows
                .Select(r => addon.GetRowOrDefault(r)?.Text.ExtractText() ?? "")
                .Select(t => { var cut = t.IndexOf("  ", StringComparison.Ordinal); return (cut > 0 ? t[..cut] : t).Trim(); })
                .Where(t => t.Length >= 8)
                .ToArray();
        }
        catch (Exception ex)
        {
            log.Warning(ex, "StackPrep: couldn't read game data");
        }
    }

    // ---------------------------------------------------------------- ticking

    public StackPrepOutcome Tick(DateTime now)
    {
        if (!begun) return Fail("Nothing to prepare.");
        var stacks = Stacks(itemId);

        if (phase == Phase.OpenMenu) return TickOpenMenu(now, stacks);
        if (phase == Phase.AwaitPrompt) return TickAwaitPrompt(now, stacks);

        if (phase == Phase.AwaitChange)
        {
            if (Signature(stacks) == signature)
                return now - since > ChangeTimeout ? Fail($"The bags didn't update after moving {itemName}.") : StepOutcome();
            phase = Phase.Idle;
            notBefore = now + Settle;
        }

        // Done is checked before waiting out the settle time: the bags already say so.
        if (stacks.Any(s => s.Quantity >= needed)) return Finish(stacks);
        if (now < notBefore) return StepOutcome();

        if (stackSize > 0 && needed > stackSize)
            return Fail($"{needed} {itemName} can't fit in one stack (a stack holds {stackSize}).");
        var total = stacks.Sum(s => s.Quantity);
        if (total < needed)
            return Fail($"Only {total} {itemName} in the bags, {needed} needed.");

        var nq = stacks.Where(s => !s.High).OrderByDescending(s => s.Quantity).ToList();
        var hq = stacks.Where(s => s.High).OrderByDescending(s => s.Quantity).ToList();
        var nqSum = nq.Sum(s => s.Quantity);
        var hqSum = hq.Sum(s => s.Quantity);

        // 1. One quality alone is enough: merge within it, nothing is lowered. If both are, take the one that needs
        //    fewer moves (largest stacks first), NQ on a tie.
        var nqMoves = nqSum >= needed ? MovesToReach(nq) : int.MaxValue;
        var hqMoves = hqSum >= needed ? MovesToReach(hq) : int.MaxValue;
        if (nqMoves != int.MaxValue || hqMoves != int.MaxValue)
            return Merge(now, nqMoves <= hqMoves ? nq : hq);

        // 2. Neither is: lower HQ stacks, picking the set that loses the fewest HQ items (then the fewest stacks)
        //    while still covering what the NQ stacks lack.
        var pick = PickToLower(hq, needed - nqSum);
        return Lower(now, pick);
    }

    private StackPrepOutcome StepOutcome() => StackPrepOutcome.Running;

    /// <summary>How many merges it takes for the stacks (largest first) to hold <c>needed</c> in one.</summary>
    private int MovesToReach(List<Stack> stacks)
    {
        var sum = 0;
        for (var i = 0; i < stacks.Count; i++)
        {
            sum += stacks[i].Quantity;
            if (sum >= needed) return i;
        }
        return int.MaxValue;
    }

    /// <summary>
    /// The HQ stacks to lower: the combination whose total is the smallest that still reaches <paramref name="deficit"/>
    /// (so the fewest HQ items lose their quality), fewest stacks among equals.
    /// </summary>
    private static List<Stack> PickToLower(List<Stack> hq, int deficit)
    {
        var limit = deficit + (hq.Count == 0 ? 0 : hq.Max(s => s.Quantity));
        var best = new Dictionary<int, List<Stack>> { [0] = [] };
        foreach (var s in hq)
        {
            foreach (var (sum, list) in best.ToList())
            {
                var next = sum + s.Quantity;
                if (next > limit) continue;
                if (!best.TryGetValue(next, out var have) || have.Count > list.Count + 1)
                    best[next] = [.. list, s];
            }
        }
        var sums = best.Keys.Where(k => k >= deficit).ToList();
        if (sums.Count == 0) return hq.ToList();
        var target = sums.Min();
        return best[target];
    }

    // ---------------------------------------------------------------- merging

    private StackPrepOutcome Merge(DateTime now, List<Stack> sameQuality)
    {
        // The largest stack takes the next largest. A merge that doesn't all fit leaves the rest behind, which the
        // next step simply sees; since needed fits in one stack, the biggest stack reaches it before running out.
        var dest = sameQuality[0];
        var src = sameQuality[1];
        Status = $"Merging {itemName} stacks";
        var inv = InventoryManager.Instance();
        if (inv == null) return Fail("The inventory isn't available.");
        signature = Signature(Stacks(itemId));
        var result = inv->MoveItemSlot(src.Bag, (ushort)src.Slot, dest.Bag, (ushort)dest.Slot, true);
        log.Debug("StackPrep: MoveItemSlot {A}:{B} -> {C}:{D} returned {R}", src.Bag, src.Slot, dest.Bag, dest.Slot, result);
        merges++;
        phase = Phase.AwaitChange;
        since = now;
        return StackPrepOutcome.Running;
    }

    // ---------------------------------------------------------------- lowering quality

    private StackPrepOutcome Lower(DateTime now, List<Stack> pick)
    {
        if (pick.Count == 0) return Fail($"Couldn't work out which {itemName} to lower.");
        if (string.IsNullOrEmpty(lowerText)) return Fail("Couldn't read the game's \"Lower Quality\" text.");
        var target = pick[0];
        Status = $"Lowering {target.Quantity} HQ {itemName} to normal quality";
        signature = Signature(Stacks(itemId));
        var agent = AgentModule.Instance()->GetAgentByInternalId(AgentId.Inventory);
        ItemContextMenu.OpeningOwnMenu();
        AgentInventoryContext.Instance()->OpenForItemSlot(target.Bag, target.Slot, 0, agent->GetAddonId());
        pending = target;
        menuOpened = true;
        promptAnswered = false;
        phase = Phase.OpenMenu;
        since = now;
        return StackPrepOutcome.Running;
    }

    private Stack pending;

    private StackPrepOutcome TickOpenMenu(DateTime now, List<Stack> stacks)
    {
        var menu = ui.Ready("ContextMenu");
        if (menu == null)
            return now - since > MenuTimeout ? Fail($"The menu for {itemName} didn't open.") : StepOutcome();
        var entries = GameUi.ContextMenuEntries(menu);
        var index = GameUi.Find(entries, lowerText!);
        if (index < 0)
            return Fail($"The {itemName} menu has no \"{lowerText}\" (it offers: {string.Join(" | ", entries)}).");
        GameUi.Fire(menu, 0, index, 0);
        phase = Phase.AwaitPrompt;
        since = now;
        return StackPrepOutcome.Running;
    }

    private StackPrepOutcome TickAwaitPrompt(DateTime now, List<Stack> stacks)
    {
        // The game may ask "Lower the quality of ...?" first. It's answered Yes only if it's that question.
        var yesno = ui.Ready("SelectYesno");
        if (yesno != null && !promptAnswered)
        {
            var prompt = GameUi.YesNoPrompt(yesno);
            var flat = string.Join(' ', prompt.Split((char[])[' ', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries));
            if (lowerPromptStarts.Any(p => flat.StartsWith(p, StringComparison.OrdinalIgnoreCase)))
            {
                GameUi.Fire(yesno, 0);
                promptAnswered = true;
                since = now;
                return StackPrepOutcome.Running;
            }
            GameUi.Fire(yesno, 1);
            menuOpened = false;
            return Fail($"The game asked something unexpected (\"{prompt}\"), answered No.");
        }

        if (Signature(stacks) != signature)
        {
            menuOpened = false;
            lowered += pending.Quantity;
            log.Debug("StackPrep: lowered {N} HQ {Item}", pending.Quantity, itemName);
            activity(LogLevel.Info, $"Lowered {pending.Quantity:N0} HQ {itemName} to normal quality");
            phase = Phase.Idle;
            notBefore = now + Settle;
            return StackPrepOutcome.Running;
        }
        if (now - since > ChangeTimeout)
            return Fail($"The game didn't lower the quality of {itemName}.");
        return StackPrepOutcome.Running;
    }

    // ---------------------------------------------------------------- finishing

    private StackPrepOutcome Finish(List<Stack> stacks)
    {
        var biggest = stacks.Max(s => s.Quantity);
        if (lowered > 0)
            activity(LogLevel.Success, $"Lowered {lowered:N0} HQ {itemName} to normal quality and merged it into one stack of {biggest:N0} for the hand-in");
        else if (merges > 0)
            activity(LogLevel.Success, $"Merged {itemName} into one stack of {biggest:N0} for the hand-in");
        Status = "Stacks ready";
        begun = false;
        return StackPrepOutcome.Done;
    }

    private StackPrepOutcome Fail(string message)
    {
        Message = message;
        Status = message;
        begun = false;
        Abort();
        return StackPrepOutcome.Failed;
    }

    /// <summary>TEMPORARY no-op stub: the merge takes FIX-STACKPREP's real Closing.</summary>
    public string? Closing(DateTime now) => null;

    /// <summary>Closes any window it opened (inventory context menu, yes/no prompt). Safe to call any time.</summary>
    public void Abort()
    {
        if (menuOpened)
        {
            var yesno = ui.Visible("SelectYesno");
            if (yesno != null) GameUi.Fire(yesno, 1);
            var menu = ui.Visible("ContextMenu");
            if (menu != null) menu->Close(true);
            menuOpened = false;
        }
        if (phase is Phase.OpenMenu or Phase.AwaitPrompt) phase = Phase.Idle;
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using Automator.Core.GameData;
using Dalamud.Game.ClientState.Conditions;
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
/// Lowering quality calls the game's own LowerItemQuality (AgentInventoryContext, the same call the right-click
/// "Lower Quality" entry makes; clib and ICE use it the same way) rather than driving the context menu, so there's
/// no menu timing. The game lowers the whole stack at once, so when only part of an HQ stack is needed and a bag
/// slot is free, that part is split off first (InventoryManager.SplitItem). Moving and lowering are only attempted
/// while the game permits them (Conditions permission 134 for moving, 135 for lowering, the ids clib checks) and
/// the character isn't busy. If the game asks to confirm, the prompt (Addon row 155, read from game data and
/// matched on its longest fixed fragment so it works in every client language) is answered Yes.
/// </remarks>
public sealed unsafe class StackPrep
{
    private static readonly InventoryType[] Bags =
        [InventoryType.Inventory1, InventoryType.Inventory2, InventoryType.Inventory3, InventoryType.Inventory4];

    private static readonly TimeSpan ChangeTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan SplitTimeout = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan PermissionTimeout = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan CloseFor = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan Settle = TimeSpan.FromMilliseconds(250);

    private const uint LowerPromptRow = 155;
    private const uint MovePermission = 134;
    private const uint LowerPermission = 135;
    private const int MaxRepeats = 3;

    private readonly IPluginLog log;
    private readonly GameUi ui;
    private readonly Action<LogLevel, string> activity;

    private enum Phase { Idle, AwaitChange, AwaitPrompt }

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
    private bool lowering;
    private bool promptAnswered;
    private bool splitting;
    private bool splitFailed;
    private int splits;
    private int lowered;
    private int merges;
    private string[] promptFragments = [];
    private DateTime gateSince;
    private string lastPlan = "";
    private int planRepeats;
    private bool closePending;
    private DateTime closeUntil;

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
        lowering = false;
        promptAnswered = false;
        splitting = false;
        splitFailed = false;
        splits = 0;
        gateSince = DateTime.MinValue;
        lastPlan = "";
        planRepeats = 0;
        closePending = false;
        closeUntil = DateTime.MinValue;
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
            // The prompt has the item's name in the middle (or at the start, in Japanese). Cut the text where the
            // name goes (a gap in the extracted text) and recognise the prompt by its longest fixed fragment.
            var text = data.GetExcelSheet<Addon>().GetRowOrDefault(LowerPromptRow)?.Text.ExtractText() ?? "";
            promptFragments = text.Split(["  ", "\n"], StringSplitOptions.RemoveEmptyEntries)
                .Select(f => Flatten(f))
                .Where(f => f.Length >= 4)
                .OrderByDescending(f => f.Length)
                .Take(1)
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

        if (phase == Phase.AwaitPrompt) return TickAwaitPrompt(now, stacks);

        if (phase == Phase.AwaitChange)
        {
            if (Signature(stacks) == signature)
            {
                if (now - since <= (splitting ? SplitTimeout : ChangeTimeout)) return StepOutcome();
                if (!splitting) return Fail($"The bags didn't update after moving {itemName}.");
                // The game didn't split (no usable free slot after all): lower the whole stack instead.
                splitting = false;
                splitFailed = true;
                log.Debug("StackPrep: the split of {Item} didn't happen, lowering the whole stack", itemName);
            }
            else if (splitting)
            {
                splits++;
            }
            splitting = false;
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
        var deficit = needed - nqSum;
        var pick = PickToLower(hq, deficit);
        return Lower(now, pick, deficit);
    }

    /// <summary>
    /// Waits (up to a timeout) until the game permits the action and the character isn't busy. Null means go ahead;
    /// otherwise the outcome to return (still waiting, or failed because the game never allowed it).
    /// </summary>
    private StackPrepOutcome? Gate(DateTime now, uint permission, string what)
    {
        var conditions = Conditions.Instance();
        var busy = Plugin.Condition[ConditionFlag.BetweenAreas] || Plugin.Condition[ConditionFlag.BetweenAreas51]
                   || Plugin.Condition[ConditionFlag.Crafting] || Plugin.Condition[ConditionFlag.PreparingToCraft]
                   || Plugin.Condition[ConditionFlag.OccupiedInCutSceneEvent] || Plugin.Condition[ConditionFlag.WatchingCutscene]
                   || Plugin.Condition[ConditionFlag.Unconscious];
        if (conditions != null && conditions->HasPermission(permission) && !busy)
        {
            gateSince = DateTime.MinValue;
            return null;
        }
        if (gateSince == DateTime.MinValue) gateSince = now;
        Status = $"Waiting for the game to allow {what}";
        if (now - gateSince > PermissionTimeout)
            return Fail($"The game didn't allow {what} (the game wouldn't allow it right now), so the {itemName} stacks couldn't be prepared.");
        return StackPrepOutcome.Running;
    }

    /// <summary>
    /// Counts how often the very same action is started from the very same bags: the game can show a move and then
    /// revert it, which would otherwise repeat until the caller's own time cap. Returns a failure when it's the
    /// third time.
    /// </summary>
    private StackPrepOutcome? Repeat(string plan, string what)
    {
        var key = $"{plan}@{Signature(Stacks(itemId))}";
        if (key == lastPlan) planRepeats++;
        else { lastPlan = key; planRepeats = 1; }
        if (planRepeats >= MaxRepeats)
            return Fail($"The game refused to {what} {itemName}.");
        return null;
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
        if (Gate(now, MovePermission, "moving items") is { } wait) return wait;
        if (Repeat($"merge {src.Bag}.{src.Slot}>{dest.Bag}.{dest.Slot}", "move") is { } refused) return refused;
        signature = Signature(Stacks(itemId));
        var result = inv->MoveItemSlot(src.Bag, (ushort)src.Slot, dest.Bag, (ushort)dest.Slot, true);
        log.Debug("StackPrep: MoveItemSlot {A}:{B} -> {C}:{D} returned {R}", src.Bag, src.Slot, dest.Bag, dest.Slot, result);
        merges++;
        phase = Phase.AwaitChange;
        since = now;
        return StackPrepOutcome.Running;
    }

    // ---------------------------------------------------------------- lowering quality

    private StackPrepOutcome Lower(DateTime now, List<Stack> pick, int deficit)
    {
        if (pick.Count == 0) return Fail($"Couldn't work out which {itemName} to lower.");
        var inv = InventoryManager.Instance();
        var agent = AgentInventoryContext.Instance();
        if (inv == null || agent == null) return Fail("The inventory isn't available.");

        // The game lowers a whole stack. If the picked stacks hold more than the shortfall, split the surplus off the
        // one it fits in, so only what's needed loses its quality; a split needs a free slot in the main bags.
        var over = pick.Sum(s => s.Quantity) - deficit;
        var surplus = pick.Where(s => s.Quantity > over).OrderByDescending(s => s.Quantity).FirstOrDefault();
        if (over > 0 && surplus.Quantity > over && !splitFailed && splits < 2)
        {
            if (inv->GetEmptySlotsInBag() > 0)
            {
                var part = surplus.Quantity - over;
                Status = $"Splitting {part} {itemName} off to lower";
                if (Gate(now, MovePermission, "moving items") is { } waitSplit) return waitSplit;
                if (Repeat($"split {surplus.Bag}.{surplus.Slot}x{part}", "split") is { } refusedSplit) return refusedSplit;
                signature = Signature(Stacks(itemId));
                var r = inv->SplitItem(surplus.Bag, (ushort)surplus.Slot, part);
                log.Debug("StackPrep: SplitItem {A}:{B} x{N} returned {R}", surplus.Bag, surplus.Slot, part, r);
                splitting = true;
                phase = Phase.AwaitChange;
                since = now;
                return StackPrepOutcome.Running;
            }
            splitFailed = true;
            activity(LogLevel.Info, $"No free bag slot to split {itemName}, so the whole stack of {surplus.Quantity:N0} HQ is lowered");
        }

        var target = pick[0];
        Status = $"Lowering {target.Quantity} HQ {itemName} to normal quality";
        if (Gate(now, LowerPermission, "lowering item quality") is { } wait) return wait;
        var item = inv->GetInventorySlot(target.Bag, target.Slot);
        if (item == null || item->GetBaseItemId() != itemId || !item->IsHighQuality())
        {
            // The bags moved on since the plan was made; plan again from what's there.
            phase = Phase.Idle;
            notBefore = now + Settle;
            return StackPrepOutcome.Running;
        }
        if (Repeat($"lower {target.Bag}.{target.Slot}", "lower the quality of") is { } refused) return refused;
        signature = Signature(Stacks(itemId));
        agent->LowerItemQuality(item, target.Bag, target.Slot, 0);
        pending = target;
        lowering = true;
        promptAnswered = false;
        phase = Phase.AwaitPrompt;
        since = now;
        return StackPrepOutcome.Running;
    }

    private Stack pending;

    private StackPrepOutcome TickAwaitPrompt(DateTime now, List<Stack> stacks)
    {
        // The game may ask "Lower the quality of ...?" first. It's answered Yes only if it's that question.
        var yesno = ui.Ready("SelectYesno");
        if (yesno != null && !promptAnswered)
        {
            var prompt = GameUi.YesNoPrompt(yesno);
            if (IsLowerPrompt(prompt))
            {
                GameUi.Fire(yesno, 0);
                promptAnswered = true;
                since = now;
                return StackPrepOutcome.Running;
            }
            GameUi.Fire(yesno, 1);
            lowering = false;
            return Fail($"The game asked something unexpected (\"{prompt}\"), answered No.");
        }

        if (Signature(stacks) != signature)
        {
            lowering = false;
            lowered += pending.Quantity;
            log.Debug("StackPrep: lowered {N} HQ {Item}", pending.Quantity, itemName);
            phase = Phase.Idle;
            notBefore = now + Settle;
            return StackPrepOutcome.Running;
        }
        if (now - since > ChangeTimeout)
            return Fail($"The game didn't lower the quality of {itemName}.");
        return StackPrepOutcome.Running;
    }

    private static string Flatten(string s) => string.Join(' ', s.Split((char[])[' ', '\n', '\r', '\u3000'], StringSplitOptions.RemoveEmptyEntries));

    /// <summary>
    /// True when the prompt is the game's "lower the quality of the item" question: it holds the longest fixed
    /// fragment of that text (the name sits in the middle, or first in Japanese, so the start can't be compared), or
    /// it names the item being lowered.
    /// </summary>
    private bool IsLowerPrompt(string prompt)
    {
        var flat = Flatten(prompt);
        if (promptFragments.Any(f => flat.Contains(f, StringComparison.OrdinalIgnoreCase))) return true;
        return itemName.Length >= 3 && !itemName.StartsWith("item ", StringComparison.Ordinal)
               && flat.Contains(Flatten(itemName), StringComparison.OrdinalIgnoreCase);
    }

    // ---------------------------------------------------------------- finishing

    private StackPrepOutcome Finish(List<Stack> stacks)
    {
        // The stack that actually reached the count (not just the biggest of whatever is lying around).
        var reached = stacks.Where(s => s.Quantity >= needed).Max(s => s.Quantity);
        if (lowered > 0)
            activity(LogLevel.Success, $"Lowered {lowered:N0} HQ {itemName} to normal quality and merged into one stack of {reached:N0} for the hand-in");
        else if (merges > 0)
            activity(LogLevel.Success, $"Merged {itemName} into one stack of {reached:N0} for the hand-in");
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

    /// <summary>
    /// Closes any window it opened (the lowering prompt). Safe to call any time. It only asks once; because a
    /// prompt can show up a frame later, <see cref="Closing"/> keeps closing for about a second afterwards.
    /// </summary>
    public void Abort()
    {
        if (lowering) closePending = true;
        lowering = false;
        CloseOwnPrompt();
        if (phase is Phase.AwaitPrompt) phase = Phase.Idle;
    }

    /// <summary>
    /// For pausing and stopping: keeps closing its own lowering prompt for about a second after <see cref="Abort"/>
    /// and returns a status line while it does; null when nothing of its is open (or the second is over).
    /// </summary>
    public string? Closing(DateTime now)
    {
        if (lowering) Abort();
        if (!closePending) return null;
        if (closeUntil == DateTime.MinValue) closeUntil = now + CloseFor;
        if (now > closeUntil)
        {
            closePending = false;
            closeUntil = DateTime.MinValue;
            return null;
        }
        return CloseOwnPrompt() ? "Closing the quality prompt" : null;
    }

    /// <summary>Answers No to the lowering prompt if it's up (never to anything else). True if one was closed.</summary>
    private bool CloseOwnPrompt()
    {
        var yesno = ui.Visible("SelectYesno");
        if (yesno == null || !IsLowerPrompt(GameUi.YesNoPrompt(yesno))) return false;
        GameUi.Fire(yesno, 1);
        return true;
    }
}

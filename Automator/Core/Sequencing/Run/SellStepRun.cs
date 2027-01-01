using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Automator.Core.GameData;
using Automator.Core.Lists;
using Automator.Core.Selling;
using Automator.Integrations.Navigation;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using GameObjectStruct = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;

namespace Automator.Core.Sequencing.Run;

/// <summary>
/// Sell: the Sell tab's list, through retainers at a summoning bell. Travels to the Retainer Location For Buy/Sell,
/// walks to the nearest bell, then sells every NPC item to a vendor through the first retainer ("Have
/// Retainer Sell Items", every stack), then puts each Market item up for sale once (Amount at Price each)
/// on the first retainer with a free market slot, moving on to the next retainer when one is full. A
/// Market item without a stack of at least Amount isn't listed. Finally leaves the bell.
/// </summary>
public sealed unsafe class SellStepRun : IStepRun
{
    private static readonly TimeSpan Throttle = TimeSpan.FromMilliseconds(450);
    private static readonly TimeSpan PhaseTimeout = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan WalkTimeout = TimeSpan.FromSeconds(90);
    private static readonly TimeSpan ItemTimeout = TimeSpan.FromSeconds(10);
    private const float InteractRange = 3f;

    private enum Phase { Travel, FindBell, Walk, Interact, AtList, OpenRetainer, Selling, LeaveRetainer, LeaveBell }

    private enum ItemPhase { Idle, MenuOpening, NpcSelling, SellWindowOpening, Confirming, Listing }

    private readonly IReadOnlyList<SellEntry> list;
    private readonly IStepRun? travel;
    private readonly RetainerScreens screens;
    private readonly RetainerExit exit;
    private readonly GameUi ui;
    private readonly NavigationIpc navigation;
    private readonly IObjectTable objects;
    private readonly Func<uint, string> itemName;
    private readonly Action<LogLevel, string> log;
    private readonly RunStats stats;

    private readonly List<SellEntry> npcQueue = new();
    private readonly List<SellEntry> marketQueue = new();
    private readonly HashSet<int> fullRetainers = new();

    // Unique items (one per inventory): the retainers that already hold one and so can't list this entry.
    private readonly Dictionary<SellEntry, HashSet<int>> heldBy = new();
    private readonly Func<uint, bool> isUnique;
    private int currentRetainer = -1;

    private Phase phase;
    private DateTime phaseSince;
    private DateTime nextAction;
    private IGameObject? bell;
    private string? retainerName;
    private int npcSold;
    private long npcGil;
    private int listed;

    // The character's gil when last counted while a retainer is open: vendor sales pay the character.
    private long? saleGilMark;

    private ItemPhase itemPhase;
    private DateTime itemSince;
    private int countBefore;
    private int setTries;

    public SellStepRun(IReadOnlyList<SellEntry> list, IStepRun? travel, RetainerScreens screens, RetainerExit exit, GameUi ui,
        NavigationIpc navigation, IObjectTable objects, Func<uint, string> itemName, Func<uint, bool> isUnique, RunStats stats, Action<LogLevel, string> log)
    {
        this.list = list;
        this.travel = travel;
        this.screens = screens;
        this.exit = exit;
        this.ui = ui;
        this.navigation = navigation;
        this.objects = objects;
        this.itemName = itemName;
        this.isUnique = isUnique;
        this.log = log;
        this.stats = stats;
    }

    public string Status { get; private set; } = "";
    public string? Message { get; private set; }

    private bool Failed => Message != null && failed;
    private bool failed;

    // ---------------------------------------------------------------- lifecycle

    public void Start(DateTime now)
    {
        Plan();
        if (npcQueue.Count == 0 && marketQueue.Count == 0)
        {
            Message = "Nothing on the Sell list to sell right now.";
            return;
        }
        if (travel != null)
        {
            travel.Start(now);
            Enter(Phase.Travel, now);
        }
        else
        {
            Enter(Phase.FindBell, now);
        }
    }

    public StepOutcome Tick(DateTime now)
    {
        if (Failed) return StepOutcome.Failed;
        if (Message != null && phase != Phase.LeaveBell) return StepOutcome.Done;
        if (exit.IsActive) return StepOutcome.Running; // still leaving after a pause
        if (phase != Phase.Travel && now < nextAction) return StepOutcome.Running;

        try
        {
            return phase switch
            {
                Phase.Travel => TickTravel(now),
                Phase.FindBell => TickFindBell(now),
                Phase.Walk => TickWalk(now),
                Phase.Interact => TickInteract(now),
                Phase.AtList => TickAtList(now),
                Phase.OpenRetainer => TickOpenRetainer(now),
                Phase.Selling => TickSelling(now),
                Phase.LeaveRetainer => TickLeaveRetainer(now),
                _ => TickLeaveBell(now),
            };
        }
        catch (Exception ex)
        {
            return Fail($"Selling hit an error: {ex.Message}");
        }
    }

    public void Pause()
    {
        if (phase == Phase.Selling) CountSaleGil();
        if (phase == Phase.Travel) travel?.Pause();
        navigation.StopMoving();
        if (screens.AtBell) exit.Begin();
    }

    /// <summary>
    /// Starts over (the bags may have changed): plan again, then travel and walk as needed. The character may have
    /// been moved while paused, so the way to the bell is always checked.
    /// </summary>
    public void Resume(DateTime now)
    {
        // Only the leaving was left.
        if (phase == Phase.LeaveBell)
        {
            Enter(Phase.LeaveBell, now);
            return;
        }
        Plan();
        heldBy.Clear(); // things may have moved while paused; the open retainer's inventory is checked again
        itemPhase = ItemPhase.Idle;
        if (npcQueue.Count == 0 && marketQueue.Count == 0)
        {
            Message ??= "Nothing left on the Sell list to sell.";
            return;
        }
        if (travel != null)
        {
            travel.Start(now);
            Enter(Phase.Travel, now);
        }
        else
        {
            Enter(Phase.FindBell, now);
        }
    }

    public void Stop()
    {
        if (phase == Phase.Selling) CountSaleGil();
        if (phase == Phase.Travel) travel?.Stop();
        navigation.StopMoving();
        if (screens.AtBell) exit.Begin();
    }

    // ---------------------------------------------------------------- phases

    /// <summary>What to sell now: NPC items there are any of; Market items with a stack big enough.</summary>
    private void Plan()
    {
        npcQueue.Clear();
        marketQueue.Clear();
        foreach (var e in list.Where(e => e.ItemId != 0))
        {
            var slots = RetainerScreens.SlotsOf(e.ItemId);
            if (e.Target == SellTarget.Npc)
            {
                if (slots.Count > 0) npcQueue.Add(e);
                continue;
            }
            var total = slots.Sum(s => s.Quantity);
            var biggest = slots.Count == 0 ? 0 : slots.Max(s => s.Quantity);
            if (biggest >= e.Amount)
                marketQueue.Add(e);
            else if (total > 0)
                log(LogLevel.Warning, total >= e.Amount
                    ? $"Not listing {Name(e)}: have {total:N0} but in stacks smaller than {e.Amount:N0}"
                    : $"Not listing {Name(e)}: have {total:N0}, the listing needs {e.Amount:N0}");
        }
    }

    private StepOutcome TickTravel(DateTime now)
    {
        var outcome = travel!.Tick(now);
        Status = travel.Status;
        if (outcome == StepOutcome.Running) return outcome;
        if (outcome == StepOutcome.Failed) return Fail(travel.Message ?? "Couldn't get to the retainer location.");
        Enter(Phase.FindBell, now);
        return StepOutcome.Running;
    }

    private StepOutcome TickFindBell(DateTime now)
    {
        Status = "Looking for a summoning bell";
        if (ui.Ready("RetainerList") != null)
        {
            // Already at a bell with the retainer list open (the trip to a city bell opens it).
            Enter(Phase.AtList, now);
            return StepOutcome.Running;
        }
        var me = objects.LocalPlayer;
        if (me == null) return StepOutcome.Running;
        bell = objects
            .Where(o => o.ObjectKind is ObjectKind.EventObj or ObjectKind.HousingEventObject && o.IsTargetable
                        && string.Equals(o.Name.TextValue, screens.Texts.BellName, StringComparison.OrdinalIgnoreCase))
            .OrderBy(o => Vector3.DistanceSquared(o.Position, me.Position))
            .FirstOrDefault();
        if (bell != null)
        {
            Enter(Phase.Walk, now);
            return StepOutcome.Running;
        }
        // Objects load a moment after arriving.
        return now - phaseSince > TimeSpan.FromSeconds(10)
            ? Fail("No summoning bell near the character. Is there one at the Retainer Location For Buy/Sell?")
            : StepOutcome.Running;
    }

    private StepOutcome TickWalk(DateTime now)
    {
        var me = objects.LocalPlayer;
        if (me == null || bell == null) return StepOutcome.Running;
        var distance = Vector3.Distance(me.Position, bell.Position);
        Status = $"Walking to the summoning bell ({distance:0.0} y)";
        if (distance <= InteractRange)
        {
            navigation.StopMoving();
            Enter(Phase.Interact, now);
            return StepOutcome.Running;
        }
        if (now - phaseSince > WalkTimeout) return Fail("Couldn't reach the summoning bell.");
        if (!navigation.Moving)
        {
            if (!navigation.MoveCloseTo(bell.Position, InteractRange - 0.5f) && now - phaseSince > TimeSpan.FromSeconds(5))
                return Fail($"Couldn't walk to the summoning bell: is MappingTheRealm loaded? ({NavigationRules.Feed})");
            Wait(now, 1500);
        }
        return StepOutcome.Running;
    }

    private StepOutcome TickInteract(DateTime now)
    {
        Status = "Opening the summoning bell";
        if (ui.Ready("RetainerList") != null)
        {
            Enter(Phase.AtList, now);
            return StepOutcome.Running;
        }
        if (now - phaseSince > PhaseTimeout) return Fail("The summoning bell didn't open.");
        if (!screens.AtBell && bell != null)
        {
            TargetSystem.Instance()->InteractWithObject((GameObjectStruct*)bell.Address);
            Wait(now, 2000);
        }
        return StepOutcome.Running;
    }

    private StepOutcome TickAtList(DateTime now)
    {
        var addon = ui.Ready("RetainerList");
        if (addon == null)
        {
            if (now - phaseSince > PhaseTimeout) return Fail("The retainer list didn't open.");
            return StepOutcome.Running;
        }

        if (npcQueue.Count == 0 && marketQueue.Count == 0)
        {
            Enter(Phase.LeaveBell, now);
            return StepOutcome.Running;
        }

        // The retainer data arrives a moment after the list opens.
        var all = RetainerScreens.Retainers();
        if (all.Count == 0)
            return now - phaseSince > PhaseTimeout ? Fail("No retainers to sell through.") : StepOutcome.Running;
        var retainers = all.Where(r => r.Usable).ToList();
        if (retainers.Count == 0) retainers = all;
        var withRoom = retainers.Where(r => r.Listings < RetainerScreens.MarketSlots && !fullRetainers.Contains(r.Index)).ToList();
        var pick = npcQueue.Count > 0
            ? retainers.FirstOrDefault()
            : withRoom.FirstOrDefault(r => marketQueue.Any(e => !HeldBy(e, r.Index)));
        if (pick is not { Name.Length: > 0 } chosen)
        {
            if (withRoom.Count == 0)
                log(LogLevel.Warning, $"Every retainer's {RetainerScreens.MarketSlots} market slots are full; not listing " +
                                      string.Join(", ", marketQueue.Select(Name)));
            else
                foreach (var e in marketQueue)
                    log(LogLevel.Warning, $"Not listing {Name(e)}: it's unique (one per inventory) and every retainer with a " +
                                          "free market slot already has one, in its inventory or on the market");
            marketQueue.Clear();
            Enter(Phase.LeaveBell, now);
            return StepOutcome.Running;
        }

        retainerName = chosen.Name;
        currentRetainer = chosen.Index;
        Status = $"Calling {retainerName}";
        GameUi.Fire(addon,
        [
            new AtkValue { Type = AtkValueType.Int, Int = 2 },
            new AtkValue { Type = AtkValueType.UInt, UInt = (uint)chosen.Index },
            new AtkValue { Type = AtkValueType.Undefined },
            new AtkValue { Type = AtkValueType.Undefined },
        ]);
        Wait(now, 600);
        Enter(Phase.OpenRetainer, now);
        return StepOutcome.Running;
    }

    private StepOutcome TickOpenRetainer(DateTime now)
    {
        Status = $"Opening {retainerName}'s market list";
        if (ui.Ready("RetainerSellList") != null)
        {
            itemPhase = ItemPhase.Idle;
            saleGilMark = GameState.Gil();
            Enter(Phase.Selling, now);
            return StepOutcome.Running;
        }
        if (now - phaseSince > PhaseTimeout) return Fail($"{retainerName}'s market list didn't open.");

        var talk = ui.Ready("Talk");
        if (talk != null)
        {
            GameUi.ClickThrough(talk);
            Wait(now);
            return StepOutcome.Running;
        }
        var menu = ui.Ready("SelectString");
        if (menu != null)
        {
            var entries = GameUi.SelectStringEntries(menu);
            var index = GameUi.Find(entries, screens.Texts.SellFromInventory);
            if (index < 0)
                return Fail($"{retainerName}'s menu has no \"{screens.Texts.SellFromInventory}\" (it offers: {string.Join(" | ", entries)}).");
            GameUi.Fire(menu, index);
            Wait(now, 800);
        }
        return StepOutcome.Running;
    }

    private StepOutcome TickSelling(DateTime now)
    {
        if (ui.Ready("RetainerSellList") == null && itemPhase == ItemPhase.Idle)
        {
            if (now - phaseSince > PhaseTimeout) return Fail("The retainer's market list closed unexpectedly.");
            return StepOutcome.Running;
        }

        var npc = npcQueue.Count > 0;
        if (!npc && marketQueue.Count == 0)
        {
            Enter(Phase.LeaveRetainer, now);
            return StepOutcome.Running;
        }
        if (!npc && itemPhase == ItemPhase.Idle)
        {
            // A unique item this retainer already holds can't be listed through it: list what it can take, and leave the
            // rest for the next retainer.
            foreach (var e in marketQueue)
                if (isUnique(e.ItemId) && RetainerScreens.ActiveRetainerHolds(e.ItemId) == true && MarkHeld(e))
                    log(LogLevel.Info, $"{retainerName} already has {Name(e)} (unique: one per inventory); trying another retainer for it");
            var next = marketQueue.FindIndex(e => !HeldBy(e, currentRetainer));
            if (next < 0)
            {
                Enter(Phase.LeaveRetainer, now);
                return StepOutcome.Running;
            }
            if (next > 0) (marketQueue[0], marketQueue[next]) = (marketQueue[next], marketQueue[0]);
        }
        var entry = npc ? npcQueue[0] : marketQueue[0];

        switch (itemPhase)
        {
            case ItemPhase.Idle:
                return StartItem(now, entry, npc);
            case ItemPhase.MenuOpening:
                return PickMenuEntry(now, entry, npc);
            case ItemPhase.NpcSelling:
                return AwaitNpcSale(now, entry);
            case ItemPhase.SellWindowOpening:
                return SetListing(now, entry);
            case ItemPhase.Confirming:
                return ConfirmListing(now, entry);
            default:
                return AwaitListing(now, entry);
        }
    }

    private StepOutcome StartItem(DateTime now, SellEntry entry, bool npc)
    {
        var slots = RetainerScreens.SlotsOf(entry.ItemId);
        if (npc)
        {
            CountSaleGil();
            if (slots.Count == 0)
            {
                stats.SellToVendor(Name(entry));
                log(LogLevel.Success, $"Sold {Name(entry)} to a vendor through {retainerName}");
                npcQueue.RemoveAt(0);
                return StepOutcome.Running;
            }
            Status = $"Selling {Name(entry)} to a vendor";
            OpenItemMenu(slots[0]);
        }
        else
        {
            if (RetainerScreens.ActiveListings() >= RetainerScreens.MarketSlots)
            {
                log(LogLevel.Info, $"{retainerName}'s market slots are full; switching retainer");
                fullRetainers.Add(RetainerIndex());
                Enter(Phase.LeaveRetainer, now);
                return StepOutcome.Running;
            }
            // Normal quality first: the list has one price, and an HQ stack listed at it would sell cheap.
            var stack = slots.Where(s => s.Quantity >= entry.Amount).OrderBy(s => s.HighQuality).ThenBy(s => s.Quantity).FirstOrDefault();
            if (stack.Quantity < entry.Amount)
            {
                log(LogLevel.Warning, $"Not listing {Name(entry)}: no stack of {entry.Amount:N0} left");
                marketQueue.RemoveAt(0);
                return StepOutcome.Running;
            }
            Status = $"Listing {entry.Amount:N0}× {Name(entry)} at {entry.Price:N0} gil";
            OpenItemMenu(stack);
        }
        countBefore = RetainerScreens.BagCount(entry.ItemId);
        SetItemPhase(ItemPhase.MenuOpening, now);
        Wait(now);
        return StepOutcome.Running;
    }

    private StepOutcome PickMenuEntry(DateTime now, SellEntry entry, bool npc)
    {
        var menu = ui.Ready("ContextMenu");
        if (menu == null) return ItemTimedOut(now, entry, npc, "the item menu didn't open");

        var entries = GameUi.ContextMenuEntries(menu);
        var wanted = npc ? screens.Texts.HaveRetainerSell : screens.Texts.PutUpForSale;
        var index = GameUi.Find(entries, wanted);
        if (index < 0)
        {
            menu->Close(true);
            log(LogLevel.Warning, $"Skipped {Name(entry)}: its menu has no \"{wanted}\" (can't be {(npc ? "sold to a vendor" : "sold on the market")})");
            Drop(npc);
            Wait(now);
            return StepOutcome.Running;
        }
        GameUi.Fire(menu, 0, index, 0);
        SetItemPhase(npc ? ItemPhase.NpcSelling : ItemPhase.SellWindowOpening, now);
        Wait(now);
        return StepOutcome.Running;
    }

    private StepOutcome AwaitNpcSale(DateTime now, SellEntry entry)
    {
        // Some items ask "are you sure?" first: 100% spiritbond, unique and untradable. Anything else (materia
        // melded, a prompt we don't know) gets No, and the item is left in the bags.
        var yesno = ui.Ready("SelectYesno");
        if (yesno != null)
        {
            var prompt = GameUi.YesNoPrompt(yesno);
            if (GamePrompts.IsOneOf(prompt, screens.Prompts.SellAnyway))
            {
                GameUi.Fire(yesno, 0);
                Wait(now);
                return StepOutcome.Running;
            }
            GameUi.Fire(yesno, 1);
            log(LogLevel.Warning, GameUi.SameText(prompt, screens.Prompts.SellWithMateria)
                ? $"Skipped {Name(entry)}: it has materia attached"
                : $"Skipped {Name(entry)}: the game asked \"{prompt}\", answered No");
            Drop(true);
            Wait(now);
            return StepOutcome.Running;
        }
        var count = RetainerScreens.BagCount(entry.ItemId);
        if (count < countBefore)
        {
            npcSold += countBefore - count;
            SetItemPhase(ItemPhase.Idle, now); // next stack, if any
            return StepOutcome.Running;
        }
        return ItemTimedOut(now, entry, true, "it didn't sell");
    }

    private StepOutcome SetListing(DateTime now, SellEntry entry)
    {
        var sell = ui.Ready("RetainerSell");
        if (sell == null) return ItemTimedOut(now, entry, false, "the listing window didn't open");
        GameUi.Fire(sell, 2, entry.Price);
        GameUi.Fire(sell, 3, entry.Amount);
        SetItemPhase(ItemPhase.Confirming, now);
        Wait(now);
        return StepOutcome.Running;
    }

    private StepOutcome ConfirmListing(DateTime now, SellEntry entry)
    {
        var sell = ui.Ready("RetainerSell");
        if (sell == null) return ItemTimedOut(now, entry, false, "the listing window closed");

        // The window keeps the asking price in value 5 and the quantity in value 8.
        var price = sell->AtkValuesCount > 8 ? sell->AtkValues[5].Int : entry.Price;
        var quantity = sell->AtkValuesCount > 8 ? sell->AtkValues[8].Int : entry.Amount;
        if (price != entry.Price || quantity != entry.Amount)
        {
            if (++setTries <= 3)
            {
                SetItemPhase(ItemPhase.SellWindowOpening, now);
                return StepOutcome.Running;
            }
            GameUi.ClickButton(sell, 22);
            log(LogLevel.Warning, $"Skipped {Name(entry)}: the listing window wouldn't take {entry.Amount:N0} at {entry.Price:N0} (shows {quantity:N0} at {price:N0})");
            Drop(false);
            Wait(now);
            return StepOutcome.Running;
        }
        if (!GameUi.ClickButton(sell, 21))
            return ItemTimedOut(now, entry, false, "the Confirm button is disabled");
        SetItemPhase(ItemPhase.Listing, now);
        Wait(now);
        return StepOutcome.Running;
    }

    private StepOutcome AwaitListing(DateTime now, SellEntry entry)
    {
        var count = RetainerScreens.BagCount(entry.ItemId);
        if (ui.Visible("RetainerSell") == null && count <= countBefore - entry.Amount)
        {
            listed++;
            stats.List(Name(entry), entry.Amount, entry.Price);
            log(LogLevel.Success, $"Listed {entry.Amount:N0}× {Name(entry)} at {entry.Price:N0} gil each on {retainerName}");
            Drop(false);
            return StepOutcome.Running;
        }
        return ItemTimedOut(now, entry, false, "the listing didn't appear");
    }

    private StepOutcome TickLeaveRetainer(DateTime now)
    {
        Status = $"Dismissing {retainerName}";
        if (screens.Leave(now, closeList: false) == null)
        {
            Enter(Phase.AtList, now);
            return StepOutcome.Running;
        }
        return now - phaseSince > PhaseTimeout ? Fail("Couldn't get back to the retainer list.") : StepOutcome.Running;
    }

    private StepOutcome TickLeaveBell(DateTime now)
    {
        Status = "Leaving the summoning bell";
        if (screens.Leave(now, closeList: true) != null && now - phaseSince < PhaseTimeout) return StepOutcome.Running;
        if (failed) return StepOutcome.Failed;
        Message ??= Summary();
        return StepOutcome.Done;
    }

    // ---------------------------------------------------------------- helpers

    private static void OpenItemMenu(BagSlot slot)
    {
        var inventory = AgentModule.Instance()->GetAgentByInternalId(AgentId.Inventory);
        ItemContextMenu.OpeningOwnMenu();
        AgentInventoryContext.Instance()->OpenForItemSlot(slot.Container, slot.Slot, 0, inventory->GetAddonId());
    }

    /// <summary>An item step that hasn't happened in time: skip the item and carry on with the next.</summary>
    private StepOutcome ItemTimedOut(DateTime now, SellEntry entry, bool npc, string what)
    {
        if (now - itemSince < ItemTimeout) return StepOutcome.Running;
        if (!npc && isUnique(entry.ItemId) && MarkHeld(entry))
        {
            // The game refuses a unique item the retainer already has, without a word to us: try it on another one.
            log(LogLevel.Info, $"Couldn't list {Name(entry)} on {retainerName} ({what}); it's unique (one per inventory), " +
                               "so trying another retainer");
            itemPhase = ItemPhase.Idle;
            setTries = 0;
        }
        else
        {
            log(LogLevel.Warning, $"Skipped {Name(entry)}: {what}");
            Drop(npc);
        }
        var menu = ui.Visible("ContextMenu");
        if (menu != null) menu->Close(true);
        var sell = ui.Ready("RetainerSell");
        if (sell != null) GameUi.ClickButton(sell, 22);
        Wait(now);
        return StepOutcome.Running;
    }

    private void Drop(bool npc)
    {
        if (npc && npcQueue.Count > 0) npcQueue.RemoveAt(0);
        if (!npc && marketQueue.Count > 0) marketQueue.RemoveAt(0);
        itemPhase = ItemPhase.Idle;
        setTries = 0;
    }

    /// <summary>Whether a retainer is known to hold this entry's unique item already.</summary>
    private bool HeldBy(SellEntry e, int retainer) => heldBy.TryGetValue(e, out var held) && held.Contains(retainer);

    /// <summary>Notes that the retainer open now can't take this entry's unique item. False when it was noted already.</summary>
    private bool MarkHeld(SellEntry e)
    {
        if (!heldBy.TryGetValue(e, out var held)) heldBy[e] = held = new HashSet<int>();
        return held.Add(currentRetainer);
    }

    private int RetainerIndex()
        => RetainerScreens.Retainers().FirstOrDefault(r => r.Name == retainerName).Index;

    private string Summary()
    {
        var parts = new List<string>();
        if (npcSold > 0)
            parts.Add($"sold {npcSold:N0} item{(npcSold == 1 ? "" : "s")} to a vendor" + (npcGil > 0 ? $" for {npcGil:N0} gil" : ""));
        if (listed > 0) parts.Add($"made {listed} market listing{(listed == 1 ? "" : "s")}");
        return parts.Count == 0 ? "Sell: nothing was sold." : $"Sell: {string.Join(", ", parts)}.";
    }

    private StepOutcome Fail(string message)
    {
        if (phase == Phase.Selling) CountSaleGil();
        Message = message;
        failed = true;
        navigation.StopMoving();
        if (screens.AtBell) exit.Begin();
        return StepOutcome.Failed;
    }

    /// <summary>Adds what the character's gil has grown by since last counted (at a retainer) to the run's NPC sales.</summary>
    private void CountSaleGil()
    {
        if (saleGilMark is not { } mark) return;
        var gil = GameState.Gil();
        if (gil > mark)
        {
            npcGil += gil - mark;
            stats.NpcSaleGil(gil - mark);
        }
        saleGilMark = gil;
    }

    private string Name(SellEntry e) => e.ItemName ?? itemName(e.ItemId);

    private void SetItemPhase(ItemPhase next, DateTime now)
    {
        itemPhase = next;
        itemSince = now;
    }

    private void Enter(Phase next, DateTime now)
    {
        if (phase == Phase.Selling && next != Phase.Selling)
        {
            CountSaleGil();
            saleGilMark = null;
        }
        phase = next;
        phaseSince = now;
    }

    private void Wait(DateTime now, int ms = 0) => nextAction = now + (ms > 0 ? TimeSpan.FromMilliseconds(ms) : Throttle);
}

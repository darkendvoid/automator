using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Automator.Core.Buying;
using Automator.Core.Collectables;
using Automator.Core.GameData;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;

namespace Automator.Core.Sequencing.Run;

/// <summary>Which collectables a Collectable Turn-in step hands in.</summary>
public enum CollectableKind { Gathered, Crafted }

/// <summary>
/// Collectable Turn-in: hands the collectables in the bags (gathered: Miner, Botanist, Fisher; or crafted: the
/// eight crafters) to the nearest collectable appraiser the character can trade with, one at a time, logging
/// what each earned. Before a hand-in that would take a scrip over its cap, it leaves, runs the Buy rows priced
/// in that scrip at a scrip exchange, and comes back; if that doesn't make room, it stops with an error rather
/// than throw the scrips away. Collectables below the appraiser's lowest collectability stay in the bags.
/// </summary>
public sealed unsafe class CollectableTurnInStepRun : IStepRun
{
    private static readonly TimeSpan TradeTimeout = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan LeaveTimeout = TimeSpan.FromSeconds(15);

    private enum Phase { Visit, Work, Traded, LeaveToSpend, Spend, Leave, Finished }

    private readonly CollectableKind kind;
    private readonly VendorCatalog catalog;
    private readonly Deals deals;
    private readonly IReadOnlyList<BuyEntry> buyList;
    private readonly CollectableScreens screens;
    private readonly ShopScreens shops;
    private readonly ShopExit exit;
    private readonly Func<VendorSpot, Func<bool>, IStepRun> visitNpc;
    private readonly Func<IReadOnlyList<BuyEntry>, IStepRun> buy;
    private readonly Func<bool> skipAtCap;

    /// <summary>The appraiser picked in Settings (its <see cref="VendorSpot.Key"/>), or "" for the nearest.</summary>
    private readonly Func<string> preferred;
    private readonly Action<LogLevel, string> log;
    private readonly RunStats stats;

    private Phase phase;
    private DateTime phaseSince;
    private DateTime nextAction;
    private IStepRun? sub;
    private Appraiser? appraiser;

    // The window: the tab shown and the item picked (0 none), how often the item was looked for in the list.
    private int tab = -1;
    private uint selected;
    private int lookTries;
    private int reopens;

    // The hand-in under way.
    private CollectableInfo? trading;
    private int copiesBefore;
    private long scripsBefore;
    private int expected;

    private readonly HashSet<uint> skipped = new();
    private readonly HashSet<byte> spentFor = new();
    private (CollectableInfo Info, int Reward)? capped;
    private readonly Dictionary<uint, long> earned = new();
    private int turnedIn;
    private bool failed;

    // Collectables kept because their scrip is at its cap (Settings: skip and carry on): item -> scrip name.
    private readonly Dictionary<uint, string> keptAtCap = new();

    public CollectableTurnInStepRun(CollectableKind kind, VendorCatalog catalog, Deals deals, IReadOnlyList<BuyEntry> buyList,
        CollectableScreens screens, ShopScreens shops, ShopExit exit, Func<VendorSpot, Func<bool>, IStepRun> visitNpc,
        Func<IReadOnlyList<BuyEntry>, IStepRun> buy, Func<bool> skipAtCap, Func<string> preferred, RunStats stats, Action<LogLevel, string> log)
    {
        this.kind = kind;
        this.catalog = catalog;
        this.deals = deals;
        this.buyList = buyList;
        this.screens = screens;
        this.shops = shops;
        this.exit = exit;
        this.visitNpc = visitNpc;
        this.buy = buy;
        this.skipAtCap = skipAtCap;
        this.preferred = preferred;
        this.log = log;
        this.stats = stats;
    }

    public string Status { get; private set; } = "";
    public string? Message { get; private set; }

    private string What => kind == CollectableKind.Crafted ? "crafted" : "gathered";

    // ---------------------------------------------------------------- lifecycle

    public void Start(DateTime now)
    {
        failed = false;
        if (!catalog.IsReady)
        {
            Fail("The game data is still being read; try again in a moment.");
            return;
        }

        if (appraiser == null) ReportKept();
        if (Eligible().Count == 0)
        {
            Finish(now);
            return;
        }

        appraiser ??= ChooseAppraiser();
        if (appraiser == null)
        {
            Fail("No collectable appraiser this character can trade with is near an attuned aetheryte " +
                 "(the appraisers need \"Inscrutable Tastes\" and, further afield, later quests).");
            return;
        }
        BeginVisit(now);
    }

    public StepOutcome Tick(DateTime now)
    {
        if (failed) return StepOutcome.Failed;
        if (phase == Phase.Finished) return Finished;
        if (exit.IsActive) return StepOutcome.Running;
        if (phase is not (Phase.Visit or Phase.Spend) && now < nextAction) return StepOutcome.Running;

        try
        {
            return phase switch
            {
                Phase.Visit => TickVisit(now),
                Phase.Work => TickWork(now),
                Phase.Traded => TickTraded(now),
                Phase.LeaveToSpend => TickLeaveToSpend(now),
                Phase.Spend => TickSpend(now),
                _ => TickLeave(now),
            };
        }
        catch (Exception ex)
        {
            return Fail($"Turning in collectables hit an error: {ex.Message}");
        }
    }

    public void Pause()
    {
        sub?.Pause();
        if (shops.InEvent) exit.Begin();
    }

    /// <summary>Starts over from the bags: plans again and goes back to the appraiser.</summary>
    public void Resume(DateTime now)
    {
        if (phase == Phase.Spend && sub != null)
        {
            sub.Resume(now);
            return;
        }
        sub = null;
        Start(now);
    }

    public void Stop()
    {
        sub?.Stop();
        if (shops.InEvent) exit.Begin();
    }

    // ---------------------------------------------------------------- phases

    private void BeginVisit(DateTime now)
    {
        tab = -1;
        selected = 0;
        lookTries = 0;
        log(LogLevel.Info, $"Turning in {What} collectables at {appraiser!.Spot.Label}: " +
                           string.Join(", ", Eligible().GroupBy(c => c.Info.Name).Select(g => $"{g.Count()}× {g.Key}")));
        sub = visitNpc(appraiser.Spot, () => screens.Shop() != null);
        sub.Start(now);
        Enter(Phase.Visit, now);
    }

    private StepOutcome TickVisit(DateTime now)
    {
        var outcome = sub!.Tick(now);
        Status = sub.Status;
        if (outcome == StepOutcome.Failed) return Fail(sub.Message ?? "Couldn't get to the collectable appraiser.");
        if (outcome == StepOutcome.Done)
        {
            sub = null;
            Enter(Phase.Work, now);
        }
        return StepOutcome.Running;
    }

    /// <summary>One move towards the next hand-in: its tab, the item, the cap check, Trade.</summary>
    private StepOutcome TickWork(DateTime now)
    {
        var addon = screens.Shop();
        if (addon == null)
        {
            if (shops.InEvent) return Wait(now, 300);
            // The window closed on us (it can after a trade): talk to the appraiser again.
            if (++reopens > 3) return Fail("The collectable appraiser's window keeps closing.");
            BeginVisit(now);
            return StepOutcome.Running;
        }

        var eligible = Eligible();
        if (eligible.Count == 0)
        {
            Enter(Phase.Leave, now);
            return StepOutcome.Running;
        }
        var next = eligible[0];
        var info = next.Info;
        Status = $"Turning in {info.Name}";

        if (tab != info.Tab)
        {
            CollectableScreens.SelectTab(addon, info.Tab);
            tab = info.Tab;
            selected = 0;
            return Wait(now, 800);
        }
        if (selected != info.ItemId)
        {
            var index = CollectableScreens.IndexOf(CollectableScreens.ListedItems(addon), info.Name);
            if (index < 0)
            {
                if (++lookTries < 4) return Wait(now, 600);
                log(LogLevel.Warning, $"Kept {info.Name}: it isn't in the appraiser's list");
                skipped.Add(info.ItemId);
                lookTries = 0;
                return StepOutcome.Running;
            }
            lookTries = 0;
            CollectableScreens.SelectItem(addon, index);
            selected = info.ItemId;
            return Wait(now, 450);
        }

        // Would the best of these take the scrip over its cap? Then spend first.
        var best = eligible.Where(c => c.Info.ItemId == info.ItemId).Max(c => c.Collectability);
        var reward = info.Reward(best);
        var scrip = Currencies.ScripItem(info.Currency);
        var have = Currencies.Count(scrip);
        var max = Currencies.Max(scrip);
        if (max > 0 && have + reward > max) return BeginSpend(now, info, reward);

        trading = info;
        // Every copy, as counted after the trade: copies below the lowest collectability stay in the bags either way.
        copiesBefore = CollectableScreens.InBags().Count(c => c.ItemId == info.ItemId);
        scripsBefore = have;
        expected = reward;
        CollectableScreens.Trade(addon);
        Enter(Phase.Traded, now);
        return Wait(now, 250);
    }

    private StepOutcome TickTraded(DateTime now)
    {
        var info = trading!;
        var prompt = shops.YesNo(out var yesno);
        if (prompt != null)
        {
            // The appraiser warns before scrips over the cap would be lost: never accept that.
            GameUi.Fire(yesno.Value, 1);
            log(LogLevel.Info, $"The appraiser asked \"{prompt}\"; answered No");
            return BeginSpend(now, info, expected);
        }

        var scrip = Currencies.ScripItem(info.Currency);
        var copies = CollectableScreens.InBags().Count(c => c.ItemId == info.ItemId);
        var gained = Currencies.Count(scrip) - scripsBefore;
        // Done once the copy has left the bags and the scrips arrived (or, should the count not move, a moment later).
        if (copies < copiesBefore && (gained > 0 || now - phaseSince > TimeSpan.FromSeconds(1.5)))
        {
            turnedIn++;
            earned[scrip] = earned.GetValueOrDefault(scrip) + gained;
            stats.Earn(deals.ScripName(scrip), gained);
            stats.TurnIn(1);
            spentFor.Remove(info.Currency);
            reopens = 0;
            log(LogLevel.Success, $"Turned in {info.Name}: +{gained:N0} {deals.ScripName(scrip)} (now {Currencies.Count(scrip):N0})");
            selected = 0; // the window may move its selection after a trade: pick again
            Enter(Phase.Work, now);
            return Wait(now, 300);
        }
        if (now - phaseSince < TradeTimeout) return StepOutcome.Running;

        log(LogLevel.Warning, $"Kept {info.Name}: the appraiser didn't take it");
        skipped.Add(info.ItemId);
        selected = 0;
        Enter(Phase.Work, now);
        return StepOutcome.Running;
    }

    /// <summary>The scrip would go over its cap: leave, buy the Buy rows priced in it, come back.</summary>
    private StepOutcome BeginSpend(DateTime now, CollectableInfo info, int reward)
    {
        var scrip = Currencies.ScripItem(info.Currency);
        var name = deals.ScripName(scrip);
        var have = Currencies.Count(scrip);
        var max = Currencies.Max(scrip);
        if (spentFor.Contains(info.Currency))
            return skipAtCap() ? KeepAtCap(now, info, name, "buying the Buy rows priced in it didn't make room") : Fail($"{info.Name} would take {name} over the cap ({have:N0} + {reward:N0} of {max:N0}), and buying the Buy rows " +
                        $"priced in {name} didn't make room. Raise their amounts, add another, or spend some by hand.");

        var rows = ScripRows(info.Currency);
        if (rows.Count == 0)
            return skipAtCap() ? KeepAtCap(now, info, name, "no Buy row is priced in it") : Fail($"{info.Name} would take {name} over the cap ({have:N0} + {reward:N0} of {max:N0}), and no Buy row is priced " +
                        $"in {name}. Add one on the Buy tab (with a scrip exchange as its vendor, or Auto), or spend some by hand.");

        log(LogLevel.Info, $"{name} is near its cap ({have:N0} of {max:N0}): buying {string.Join(", ", rows.Select(r => r.ItemName))} first");
        spentFor.Add(info.Currency);
        capped = (info, reward);
        rowsToBuy = rows;
        Enter(Phase.LeaveToSpend, now);
        return StepOutcome.Running;
    }

    private IReadOnlyList<BuyEntry> rowsToBuy = [];

    private StepOutcome TickLeaveToSpend(DateTime now)
    {
        Status = "Leaving the appraiser to spend scrips";
        if (shops.Leave(now) != null && now - phaseSince < LeaveTimeout) return StepOutcome.Running;
        sub = buy(rowsToBuy);
        sub.Start(now);
        Enter(Phase.Spend, now);
        return StepOutcome.Running;
    }

    private StepOutcome TickSpend(DateTime now)
    {
        var outcome = sub!.Tick(now);
        Status = sub.Status;
        if (outcome == StepOutcome.Running) return outcome;
        if (sub.Message != null) log(outcome == StepOutcome.Failed ? LogLevel.Warning : LogLevel.Info, sub.Message);
        sub = null;
        if (outcome == StepOutcome.Failed) return Fail("Spending scrips before the cap failed, so turning in stopped.");

        var (info, reward) = capped!.Value;
        var scrip = Currencies.ScripItem(info.Currency);
        var have = Currencies.Count(scrip);
        var max = Currencies.Max(scrip);
        if (max > 0 && have + reward > max) return BeginSpend(now, info, reward); // fails: already tried

        BeginVisit(now);
        return StepOutcome.Running;
    }

    private StepOutcome TickLeave(DateTime now)
    {
        Status = "Leaving the appraiser";
        if (shops.Leave(now) != null && now - phaseSince < LeaveTimeout) return StepOutcome.Running;
        Finish(now);
        return Finished;
    }

    private StepOutcome Finished => keptAtCap.Count > 0 ? StepOutcome.DoneWithWarning : StepOutcome.Done;

    /// <summary>
    /// The scrip is at its cap and nothing can be bought to make room: keep this collectable (and others whose
    /// reward wouldn't fit) and go on with the rest. Collectables paying other scrips are still turned in.
    /// </summary>
    private StepOutcome KeepAtCap(DateTime now, CollectableInfo info, string scripName, string why)
    {
        skipped.Add(info.ItemId);
        if (keptAtCap.TryAdd(info.ItemId, scripName))
            log(LogLevel.Warning, $"Kept {info.Name}: {scripName} is at its cap and {why}");
        selected = 0;

        // Still at the appraiser: carry on there. Back from spending: go again if anything's left, else finish.
        if (screens.Shop() != null)
        {
            Enter(Phase.Work, now);
            return StepOutcome.Running;
        }
        if (Eligible().Count > 0) BeginVisit(now);
        else Finish(now);
        return StepOutcome.Running;
    }

    // ---------------------------------------------------------------- helpers

    /// <summary>Collectables of this step's kind in the bags that the appraiser will take, next one first.</summary>
    private List<(CollectableInfo Info, int Collectability)> Eligible()
        => CollectableScreens.InBags()
            .Select(c => (Info: catalog.Collectable(c.ItemId), c.Collectability))
            .Where(c => c.Info != null && c.Info.Crafted == (kind == CollectableKind.Crafted) && !skipped.Contains(c.Info.ItemId)
                        && c.Collectability >= c.Info.Low && QuestDone(c.Info.RequiredQuest))
            .Select(c => (c.Info!, c.Collectability))
            .OrderBy(c => c.Item1.Tab).ThenBy(c => c.Item1.ItemId)
            .ToList();

    /// <summary>Logs the collectables of this kind the appraiser won't take as they are.</summary>
    private void ReportKept()
    {
        foreach (var g in CollectableScreens.InBags()
                     .Select(c => (Info: catalog.Collectable(c.ItemId), c.Collectability))
                     .Where(c => c.Info != null && c.Info.Crafted == (kind == CollectableKind.Crafted) && c.Collectability < c.Info.Low)
                     .GroupBy(c => c.Info!.ItemId))
        {
            var info = g.First().Info!;
            log(LogLevel.Info, $"Keeping {g.Count()}× {info.Name}: collectability {g.Max(c => c.Collectability)}, the appraiser wants {info.Low}+");
        }
    }

    /// <summary>The appraiser picked in Settings, or else the nearest this character has unlocked and can reach.</summary>
    private Appraiser? ChooseAppraiser()
    {
        var key = preferred();
        if (key.Length > 0)
        {
            var picked = catalog.Appraisers.FirstOrDefault(a => a.Spot.Key == key);
            var why = picked == null ? "it isn't in the game data any more"
                : !QuestDone(picked.Quest) ? "this character hasn't unlocked it"
                : VendorRoutes.Best(picked.Spot, out _) == null && Plugin.ClientState.TerritoryType != picked.Spot.Territory
                    ? "no aetheryte near it is attuned"
                    : null;
            if (why == null) return picked;
            log(LogLevel.Warning, $"Not using the collectable appraiser picked in Settings ({picked?.Spot.Label ?? key}): {why}; going to the nearest");
        }

        Appraiser? best = null;
        var bestD = float.MaxValue;
        foreach (var a in catalog.Appraisers)
        {
            if (!QuestDone(a.Quest)) continue;
            if (VendorRoutes.Best(a.Spot, out var d) == null) continue;
            if (Plugin.ClientState.TerritoryType == a.Spot.Territory) d = 0; // already in the zone
            if (d >= bestD) continue;
            best = a;
            bestD = d;
        }
        return best;
    }

    /// <summary>The Buy tab's rows that are bought with this scrip.</summary>
    private List<BuyEntry> ScripRows(byte currency)
        => buyList.Where(e =>
        {
            var item = e.ItemId == 0 ? null : catalog.Get(e.ItemId);
            return item?.Scrip != null && item.Scrip.Currency == currency && deals.For(e, item, out _)?.Kind == VendorKind.Scrip;
        }).ToList();

    private static bool QuestDone(uint quest) => quest == 0 || QuestManager.IsQuestComplete(quest);

    private void Finish(DateTime now)
    {
        var parts = earned.Where(e => e.Value > 0).Select(e => $"+{e.Value:N0} {deals.ScripName(e.Key)}");
        Message = turnedIn == 0
            ? $"Collectable Turn-in ({What}): nothing to turn in."
            : $"Collectable Turn-in ({What}): turned in {turnedIn}: {string.Join(", ", parts)}.";
        if (keptAtCap.Count > 0)
            Message += $" Kept {string.Join(", ", keptAtCap.GroupBy(k => k.Value).Select(g => $"{g.Count()} kind{(g.Count() == 1 ? "" : "s")} paying {g.Key}"))} (at the cap).";
        Enter(Phase.Finished, now);
    }

    private StepOutcome Fail(string message)
    {
        Message = message;
        failed = true;
        sub?.Stop();
        if (shops.InEvent) exit.Begin();
        return StepOutcome.Failed;
    }

    private void Enter(Phase next, DateTime now)
    {
        phase = next;
        phaseSince = now;
    }

    private StepOutcome Wait(DateTime now, int ms)
    {
        nextAction = now + TimeSpan.FromMilliseconds(ms);
        return StepOutcome.Running;
    }
}

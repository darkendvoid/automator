using System;
using System.Linq;
using System.Numerics;
using Automator.Core.Buying;
using Automator.Integrations.Lifestream;
using Automator.Integrations.Navigation;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using GameObjectStruct = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;

namespace Automator.Core.Sequencing.Run;

/// <summary>
/// Goes to an NPC at a known spot and opens their window: teleports to the attuned aetheryte nearest them (and
/// the aethernet shard nearest them, when closer), unless already in their zone and not much further away; walks
/// to them (see NavigationIpc); talks to them, clicking through their dialogue, until <c>opened</c> says the window is
/// up. Done then, with the window left open.
/// </summary>
public sealed unsafe class VisitNpcRun : IStepRun
{
    private static readonly TimeSpan WalkTimeout = TimeSpan.FromMinutes(5);

    /// <summary>The most to wait for a zone's navmesh (a big one can take a minute or two).</summary>
    private static readonly TimeSpan MeshLimit = TimeSpan.FromMinutes(5);

    private DateTime? meshSince;
    private static readonly TimeSpan OpenTimeout = TimeSpan.FromSeconds(20);
    private const float InteractRange = 4f;
    private const float WalkRatherThanTeleport = 100f;

    private enum Phase { Travel, Locate, Approach, Interact }

    private readonly VendorSpot spot;
    private readonly Func<bool> opened;
    private readonly VendorCatalog catalog;
    private readonly ShopScreens shops;
    private readonly LifestreamIpc lifestream;
    private readonly NavigationIpc navigation;
    private readonly IObjectTable objects;
    private readonly IClientState clientState;
    private readonly Func<Trip, IStepRun> travelTo;
    private readonly Action<string> info;
    private readonly Func<string> whereNow;
    private readonly bool logTrip;

    private Phase phase;
    private DateTime phaseSince;
    private DateTime nextAction;
    private DateTime lastProgress;
    private IStepRun? travel;
    private IGameObject? npc;
    private int tries;
    private bool failed;
    private bool done;

    /// <param name="logTrip">
    /// Whether to log the decision to travel, and say where the character is when it fails. Off inside a
    /// <see cref="PlaceRun"/>, which does both.
    /// </param>
    public VisitNpcRun(VendorSpot spot, Func<bool> opened, VendorCatalog catalog, ShopScreens shops, LifestreamIpc lifestream,
        NavigationIpc navigation, IObjectTable objects, IClientState clientState, Func<Trip, IStepRun> travelTo, Action<string> info,
        Func<string> whereNow, bool logTrip = true)
    {
        this.spot = spot;
        this.opened = opened;
        this.catalog = catalog;
        this.shops = shops;
        this.lifestream = lifestream;
        this.navigation = navigation;
        this.objects = objects;
        this.clientState = clientState;
        this.travelTo = travelTo;
        this.info = info;
        this.whereNow = whereNow;
        this.logTrip = logTrip;
    }

    public string Status { get; private set; } = "";
    public string? Message { get; private set; }

    public void Start(DateTime now)
    {
        failed = done = false;
        travel = null;
        npc = null;
        tries = 0;
        meshSince = null;
        if (opened())
        {
            done = true;
            return;
        }

        var point = VendorRoutes.Best(spot, out var bestDistance);
        var me = objects.LocalPlayer;
        var here = me != null && clientState.TerritoryType == spot.Territory;
        var myDistance = me == null ? float.MaxValue
            : Vector2.Distance(new Vector2(me.Position.X, me.Position.Z), new Vector2(spot.Position.X, spot.Position.Z));
        if (point == null && !here)
        {
            Fail($"No attuned aetheryte in {spot.Zone}, so {spot.NpcName} can't be reached.{WhereSuffix()}");
            return;
        }
        if (point != null && !(here && myDistance <= bestDistance + WalkRatherThanTeleport))
        {
            var legs = VendorRoutes.Legs(point, catalog, lifestream, clientState, objects).Select(travelTo).ToList();
            travel = legs.Count == 1 ? legs[0] : new ChainRun(legs, (_, m) => info(m));
            if (logTrip) info($"Travelling from {whereNow()} to {spot.Zone} for {spot.NpcName}");
            travel.Start(now);
            Enter(Phase.Travel, now);
            return;
        }
        if (logTrip) info($"Already in {spot.Zone}, no teleport needed for {spot.NpcName}");
        Enter(Phase.Locate, now);
    }

    public StepOutcome Tick(DateTime now)
    {
        if (failed) return StepOutcome.Failed;
        if (done) return StepOutcome.Done;
        if (phase != Phase.Travel && now < nextAction) return StepOutcome.Running;

        switch (phase)
        {
            case Phase.Travel:
            {
                var outcome = travel!.Tick(now);
                Status = travel.Status;
                if (outcome == StepOutcome.Failed) return Fail((travel.Message ?? $"Couldn't get to {spot.Zone}.") + WhereSuffix());
                if (outcome == StepOutcome.Done) Enter(Phase.Locate, now);
                return StepOutcome.Running;
            }

            case Phase.Locate:
            {
                var me = objects.LocalPlayer;
                if (me == null) return StepOutcome.Running;
                npc = FindNpc(me.Position);
                if (npc != null)
                {
                    Enter(Phase.Approach, now);
                    return StepOutcome.Running;
                }
                var distance = Vector3.Distance(me.Position, spot.Position);
                Status = $"Walking to {spot.NpcName} ({distance:0} y)";
                if (distance < 8 && now - phaseSince > TimeSpan.FromSeconds(5))
                    return Fail($"{spot.NpcName} isn't where the game data puts them.");
                return Walk(now, spot.Position, 3f);
            }

            case Phase.Approach:
            {
                var me = objects.LocalPlayer;
                if (me == null) return StepOutcome.Running;
                npc = FindNpc(me.Position) ?? npc;
                if (npc == null)
                {
                    Enter(Phase.Locate, now);
                    return StepOutcome.Running;
                }
                var distance = Vector3.Distance(me.Position, npc.Position);
                Status = $"Walking to {npc.Name} ({distance:0.0} y)";
                if (distance <= InteractRange)
                {
                    navigation.StopMoving();
                    tries = 0;
                    Enter(Phase.Interact, now);
                    Wait(now, 500);
                    return StepOutcome.Running;
                }
                return Walk(now, npc.Position, InteractRange - 1.5f);
            }

            default: // Interact
            {
                Status = $"Talking to {spot.NpcName}";
                if (opened())
                {
                    done = true;
                    return StepOutcome.Done;
                }
                if (now - phaseSince > OpenTimeout) return Fail($"{spot.NpcName}'s window didn't open.");
                if (shops.AdvanceTalk(now)) return StepOutcome.Running;
                if (shops.InEvent)
                {
                    Wait(now, 300);
                    return StepOutcome.Running;
                }
                if (npc == null || tries >= 4) return Fail($"{spot.NpcName} didn't answer.");
                tries++;
                TargetSystem.Instance()->InteractWithObject((GameObjectStruct*)npc.Address, false);
                Wait(now, 2000);
                return StepOutcome.Running;
            }
        }
    }

    public void Pause()
    {
        if (phase == Phase.Travel) travel?.Pause();
        navigation.StopMoving();
    }

    public void Resume(DateTime now) => Start(now);

    public void Stop()
    {
        if (phase == Phase.Travel) travel?.Stop();
        navigation.StopMoving();
    }

    private IGameObject? FindNpc(Vector3 from)
        => objects.Where(o => o.ObjectKind == (spot.Kind is VendorKind.Market or VendorKind.Bell ? ObjectKind.EventObj : ObjectKind.EventNpc)
                              && o.IsTargetable && o.BaseId == spot.NpcId)
            .OrderBy(o => Vector3.DistanceSquared(o.Position, from))
            .FirstOrDefault();

    private StepOutcome Walk(DateTime now, Vector3 to, float range)
    {
        if (now - phaseSince > WalkTimeout) return Fail($"Couldn't walk to {spot.NpcName} in time.");
        if (navigation.Moving)
        {
            lastProgress = now;
            return StepOutcome.Running;
        }
        if (navigation.MeshProgress is { } progress)
        {
            meshSince ??= now;
            if (now - meshSince > MeshLimit) return Fail($"{navigation.Name} didn't finish mapping {spot.Zone}.");
            Status = progress >= 0 ? $"{navigation.Name} is mapping this zone ({progress:P0})" : $"Waiting for {navigation.Name} to map this zone";
            lastProgress = now;
            phaseSince = phaseSince.AddMilliseconds(400);
            Wait(now, 400);
            return StepOutcome.Running;
        }
        meshSince = null;
        if (navigation.MoveCloseTo(to, range)) lastProgress = now;
        else if (now - lastProgress > TimeSpan.FromSeconds(15)) return Fail($"{navigation.Name} couldn't find a path to {spot.NpcName}.");
        Wait(now, 1500);
        return StepOutcome.Running;
    }

    private string WhereSuffix() => logTrip ? $" (the character is in {whereNow()})" : "";

    private StepOutcome Fail(string message)
    {
        Message = message;
        failed = true;
        navigation.StopMoving();
        return StepOutcome.Failed;
    }

    private void Enter(Phase next, DateTime now)
    {
        phase = next;
        phaseSince = now;
        lastProgress = now;
    }

    private void Wait(DateTime now, int ms) => nextAction = now + TimeSpan.FromMilliseconds(ms);
}

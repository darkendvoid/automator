using System;
using System.Linq;
using System.Numerics;
using Automator.Core.Buying;
using Automator.Core.GameData;
using Automator.Integrations.Lifestream;
using Automator.Integrations.Navigation;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;

namespace Automator.Core.Sequencing.Run;

/// <summary>
/// To the Custom Location recorded in Settings: teleports to the attuned aetheryte (or aethernet shard) nearest
/// it, unless already in its zone and not much further away; gets on the chosen mount when it's a fair way and
/// the zone allows mounts; flies there when the character can fly in the zone, else rides or walks;
/// then gets off. Done when the character stands within a few yalms of the spot.
/// </summary>
public sealed class CustomLocationRun : IStepRun
{
    public const float ArriveRange = 3f;
    private const float MountBeyond = 30f;
    private const float WalkRatherThanTeleport = 100f;
    private static readonly TimeSpan LoadLimit = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan MountLimit = TimeSpan.FromSeconds(12);
    private static readonly TimeSpan TakeOffLimit = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan MoveTimeout = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan MeshLimit = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan NoPathLimit = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan GetOffLimit = TimeSpan.FromSeconds(20);

    private enum Phase { Loading, Travel, Mount, TakeOff, Move, GetOff }

    private readonly CustomLocation? location;
    private readonly uint mount;
    private readonly VendorCatalog catalog;
    private readonly LifestreamIpc lifestream;
    private readonly NavigationIpc navigation;
    private readonly IObjectTable objects;
    private readonly IClientState clientState;
    private readonly ICondition condition;
    private readonly IDataManager data;
    private readonly Func<Trip, IStepRun> travelTo;
    private readonly Action<string> info;

    private Phase phase;
    private DateTime phaseSince;
    private DateTime nextAction;
    private DateTime lastProgress;
    private DateTime? meshSince;
    private IStepRun? travel;
    private bool fly;
    private bool failed;
    private bool done;

    public CustomLocationRun(CustomLocation? location, uint mount, VendorCatalog catalog, LifestreamIpc lifestream, NavigationIpc navigation,
        IObjectTable objects, IClientState clientState, ICondition condition, IDataManager data, Func<Trip, IStepRun> travelTo, Action<string> info)
    {
        this.location = location;
        this.mount = mount;
        this.catalog = catalog;
        this.lifestream = lifestream;
        this.navigation = navigation;
        this.objects = objects;
        this.clientState = clientState;
        this.condition = condition;
        this.data = data;
        this.travelTo = travelTo;
        this.info = info;
    }

    public string Status { get; private set; } = "";
    public string? Message { get; private set; }

    private string Where => location?.Describe(data) ?? "the Custom Location";

    public void Start(DateTime now)
    {
        failed = done = false;
        travel = null;
        fly = false;
        meshSince = null;
        if (location == null)
        {
            Fail("No Custom Location recorded: record one in Settings, under Teleport Prior To Crafting.");
            return;
        }
        Enter(Phase.Loading, now);
    }

    public StepOutcome Tick(DateTime now)
    {
        if (failed) return StepOutcome.Failed;
        if (done) return StepOutcome.Done;
        if (phase != Phase.Travel && now < nextAction) return StepOutcome.Running;
        var loc = location!;

        switch (phase)
        {
            case Phase.Loading:
            {
                Status = "Reading the game data";
                if (!catalog.IsReady)
                    return now - phaseSince > LoadLimit ? Fail("The game data didn't finish loading.") : StepOutcome.Running;
                return Plan(now, loc);
            }

            case Phase.Travel:
            {
                var outcome = travel!.Tick(now);
                Status = travel.Status;
                if (outcome == StepOutcome.Failed) return Fail(travel.Message ?? $"Couldn't get to {loc.Zone}.");
                if (outcome == StepOutcome.Done) BeginMoving(now, loc);
                return StepOutcome.Running;
            }

            case Phase.Mount:
            {
                Status = $"Getting on {Riding.Name(data, mount)}";
                if (Riding.Mounted(condition))
                {
                    AfterMounting(now, loc);
                    return StepOutcome.Running;
                }
                if (now - phaseSince > MountLimit)
                {
                    info($"Couldn't get on {Riding.Name(data, mount)}; walking to {Where} instead.");
                    Enter(Phase.Move, now);
                    return StepOutcome.Running;
                }
                if (!condition[ConditionFlag.Casting]) Riding.Summon(mount);
                Wait(now, 1500);
                return StepOutcome.Running;
            }

            case Phase.TakeOff:
            {
                Status = "Taking off";
                if (Riding.Flying(condition))
                {
                    fly = true;
                    Enter(Phase.Move, now);
                    return StepOutcome.Running;
                }
                if (now - phaseSince > TakeOffLimit)
                {
                    fly = false; // ride there instead
                    Enter(Phase.Move, now);
                    return StepOutcome.Running;
                }
                Riding.TakeOff();
                Wait(now, 700);
                return StepOutcome.Running;
            }

            case Phase.Move:
                return Move(now, loc);

            default: // GetOff
            {
                Status = "Getting off the mount";
                if (!Riding.Mounted(condition))
                    return Arrived(loc);
                if (now - phaseSince > GetOffLimit) return Fail("Couldn't get off the mount.");
                Riding.GetOff();
                Wait(now, 1000);
                return StepOutcome.Running;
            }
        }
    }

    /// <summary>Already there, or teleport first, or set off from here.</summary>
    private StepOutcome Plan(DateTime now, CustomLocation loc)
    {
        var here = clientState.TerritoryType == loc.Territory;
        var distance = Distance(loc);
        if (here && distance <= ArriveRange && !Riding.Mounted(condition)) return Arrived(loc);

        var point = VendorRoutes.Best(catalog.PointsIn(loc.Territory), loc.Position, out var bestDistance);
        if (point == null && !here) return Fail($"No attuned aetheryte in {loc.Zone}, so {Where} can't be reached.");
        if (point != null && !(here && distance <= bestDistance + WalkRatherThanTeleport))
        {
            var legs = VendorRoutes.Legs(point, catalog, lifestream, clientState, objects).Select(travelTo).ToList();
            travel = legs.Count == 1 ? legs[0] : new ChainRun(legs, (_, m) => info(m));
            travel.Start(now);
            Enter(Phase.Travel, now);
            return StepOutcome.Running;
        }
        BeginMoving(now, loc);
        return StepOutcome.Running;
    }

    /// <summary>In the zone: mount up when it's a fair way, else walk.</summary>
    private void BeginMoving(DateTime now, CustomLocation loc)
    {
        fly = false;
        if (Riding.Mounted(condition))
        {
            AfterMounting(now, loc);
            return;
        }
        Enter(Distance(loc) > MountBeyond && Riding.CanMountIn(data, loc.Territory) ? Phase.Mount : Phase.Move, now);
    }

    private void AfterMounting(DateTime now, CustomLocation loc)
    {
        if (Riding.Flying(condition))
        {
            fly = true;
            Enter(Phase.Move, now);
        }
        else
        {
            Enter(Riding.CanFlyIn(data, loc.Territory) ? Phase.TakeOff : Phase.Move, now);
        }
    }

    private StepOutcome Move(DateTime now, CustomLocation loc)
    {
        var distance = Distance(loc);
        Status = $"{(fly ? "Flying" : Riding.Mounted(condition) ? "Riding" : "Walking")} to {Where} ({distance:0} y)";
        if (distance <= ArriveRange)
        {
            navigation.StopMoving();
            if (Riding.Mounted(condition))
            {
                Enter(Phase.GetOff, now);
                return StepOutcome.Running;
            }
            return Arrived(loc);
        }
        if (now - phaseSince > MoveTimeout) return Fail($"Couldn't get to {Where} in time.");
        if (navigation.Moving)
        {
            lastProgress = now;
            return StepOutcome.Running;
        }
        if (navigation.MeshProgress is { } progress)
        {
            meshSince ??= now;
            if (now - meshSince > MeshLimit) return Fail($"{navigation.Name} didn't finish mapping {loc.Zone}.");
            Status = progress >= 0 ? $"{navigation.Name} is mapping this zone ({progress:P0})" : $"Waiting for {navigation.Name} to map this zone";
            lastProgress = now;
            phaseSince = phaseSince.AddMilliseconds(400);
            Wait(now, 400);
            return StepOutcome.Running;
        }
        meshSince = null;
        if (navigation.MoveCloseTo(loc.Position, ArriveRange - 1f, fly))
        {
            lastProgress = now;
        }
        else if (now - lastProgress > NoPathLimit)
        {
            if (!fly) return Fail($"{navigation.Name} couldn't find a path to {Where}.");
            fly = false; // no flight path: try on the ground
            lastProgress = now;
        }
        Wait(now, 1500);
        return StepOutcome.Running;
    }

    private StepOutcome Arrived(CustomLocation loc)
    {
        Message = $"At the Custom Location, {loc.Describe(data)}.";
        done = true;
        return StepOutcome.Done;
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

    /// <summary>How far the character is from the spot, or a long way when not in its zone.</summary>
    private float Distance(CustomLocation loc)
    {
        var me = objects.LocalPlayer;
        return me == null || clientState.TerritoryType != loc.Territory ? float.MaxValue : Vector3.Distance(me.Position, loc.Position);
    }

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

using Automator.Core;
using System;
using System.Numerics;
using System.Threading.Tasks;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Services;

namespace Automator.Integrations.Navigation;

/// <summary>
/// The navigation plugin's IPC: MappingTheRealm when it's loaded, else the obsolete vnavmesh. Which one is asked at
/// every call, as plugins load and unload while the game runs.
/// </summary>
public sealed class NavigationIpc
{
    private readonly ICallGateSubscriber<int> apiVersion;
    private readonly ICallGateSubscriber<(uint TerritoryId, bool GroundReady, bool FlightReady, bool JumpsReady, bool IsBuilding, float Progress)> meshStatus;
    private readonly ICallGateSubscriber<bool> moving;
    private readonly ICallGateSubscriber<bool> searching;
    private readonly ICallGateSubscriber<bool> pathing;
    private readonly ICallGateSubscriber<bool> pathingForUs;
    private readonly ICallGateSubscriber<Vector3, float, float, Vector3?> nearestPoint;
    private readonly ICallGateSubscriber<Vector3, bool, float, Vector3?> floor;
    private readonly ICallGateSubscriber<Vector3, bool, Task> moveTo;
    private readonly ICallGateSubscriber<Task> stopAsync;
    private readonly ICallGateSubscriber<object> stop;

    private readonly ICallGateSubscriber<object> vnavPathStop;
    private readonly ICallGateSubscriber<object> vnavCancelPathfinds;
    private readonly ICallGateSubscriber<bool> vnavPathRunning;
    private readonly ICallGateSubscriber<bool> vnavPathfinding;
    private readonly ICallGateSubscriber<bool> vnavSimplePathfinding;
    private readonly ICallGateSubscriber<Vector3, bool, float, bool> vnavMoveCloseTo;
    private readonly ICallGateSubscriber<bool> vnavReady;
    private readonly ICallGateSubscriber<float> vnavBuildProgress;
    private readonly ICallGateSubscriber<Vector3, bool, float, Vector3?> vnavPointOnFloor;

    private readonly IClientState clientState;
    private readonly ICommandManager commands;
    private readonly IPluginLog log;
    private readonly OwnRoute route;

    public NavigationIpc(IDalamudPluginInterface pi, IClientState clientState, ICommandManager commands, IFramework framework,
        IPluginLog log)
    {
        this.clientState = clientState;
        this.commands = commands;
        this.log = log;

        apiVersion = pi.GetIpcSubscriber<int>("MappingTheRealm.ApiVersion");
        meshStatus = pi.GetIpcSubscriber<(uint, bool, bool, bool, bool, float)>("MappingTheRealm.GetMeshStatus");
        moving = pi.GetIpcSubscriber<bool>("MappingTheRealm.IsMoving");
        searching = pi.GetIpcSubscriber<bool>("MappingTheRealm.IsPathfinding");
        pathing = pi.GetIpcSubscriber<bool>("MappingTheRealm.IsPathing");
        pathingForUs = pi.GetIpcSubscriber<bool>("MappingTheRealm.IsPathingForCaller");
        nearestPoint = pi.GetIpcSubscriber<Vector3, float, float, Vector3?>("MappingTheRealm.GetNearestPointOnMesh");
        floor = pi.GetIpcSubscriber<Vector3, bool, float, Vector3?>("MappingTheRealm.GetFloor");
        moveTo = pi.GetIpcSubscriber<Vector3, bool, Task>("MappingTheRealm.MoveTo");
        stopAsync = pi.GetIpcSubscriber<Task>("MappingTheRealm.StopAsync");
        stop = pi.GetIpcSubscriber<object>("MappingTheRealm.Stop");

        vnavPathStop = pi.GetIpcSubscriber<object>("vnavmesh.Path.Stop");
        vnavCancelPathfinds = pi.GetIpcSubscriber<object>("vnavmesh.Nav.PathfindCancelAll");
        vnavPathRunning = pi.GetIpcSubscriber<bool>("vnavmesh.Path.IsRunning");
        vnavPathfinding = pi.GetIpcSubscriber<bool>("vnavmesh.Nav.PathfindInProgress");
        vnavSimplePathfinding = pi.GetIpcSubscriber<bool>("vnavmesh.SimpleMove.PathfindInProgress");
        vnavMoveCloseTo = pi.GetIpcSubscriber<Vector3, bool, float, bool>("vnavmesh.SimpleMove.PathfindAndMoveCloseTo");
        vnavReady = pi.GetIpcSubscriber<bool>("vnavmesh.Nav.IsReady");
        vnavBuildProgress = pi.GetIpcSubscriber<float>("vnavmesh.Nav.BuildProgress");
        vnavPointOnFloor = pi.GetIpcSubscriber<Vector3, bool, float, Vector3?>("vnavmesh.Query.Mesh.PointOnFloor");

        route = new OwnRoute(() => stopAsync.InvokeFunc(),
            begin => framework.IsInFrameworkUpdateThread ? begin() : framework.RunOnTick(begin),
            message => log.Warning("MappingTheRealm.MoveTo failed: {Message}", message));
    }

    /// <summary>The navigation plugin in use, for messages. MappingTheRealm when neither is loaded.</summary>
    public string Name => !HasMtr && vnavReady.HasFunction ? "vnavmesh" : "MappingTheRealm";

    private bool HasMtr
    {
        get
        {
            try
            {
                return apiVersion.HasFunction && apiVersion.InvokeFunc() >= 1;
            }
            catch (Exception ex)
            {
                Quiet("MappingTheRealm.ApiVersion", ex);
                return false;
            }
        }
    }

    /// <summary>
    /// Walks (or, with <paramref name="fly"/>, flies) to within <paramref name="range"/> of a point. False when the
    /// navigation plugin didn't take it (not loaded, no mesh).
    /// </summary>
    public bool MoveCloseTo(Vector3 destination, float range, bool fly = false)
    {
        var mtr = HasMtr;
        try
        {
            if (!mtr) return vnavMoveCloseTo.InvokeFunc(destination, fly, range);

            // MappingTheRealm's move takes no range, and fails later (not here) when it can't find a path.
            route.Start(() => moveTo.InvokeFunc(fly ? destination : WalkTarget(destination, range), fly));
            return true;
        }
        catch (Exception ex)
        {
            log.Warning("{Call} failed: {Message}", mtr ? "MappingTheRealm.MoveTo" : "vnavmesh.SimpleMove.PathfindAndMoveCloseTo", ex.Message);
            return false;
        }
    }

    private Vector3 WalkTarget(Vector3 destination, float range)
    {
        try
        {
            return NavigationRules.WalkTarget(destination, range,
                (point, radius) => floor.InvokeFunc(point, false, radius),
                (point, xz, y) => nearestPoint.InvokeFunc(point, xz, y));
        }
        catch (Exception ex)
        {
            Quiet("MappingTheRealm.GetFloor", ex);
            return destination;
        }
    }

    /// <summary>
    /// The nearest ground a mount can land on, within <paramref name="halfExtentXZ"/> sideways of a point; null
    /// when there's none, or no navigation plugin is loaded or it has no mesh.
    /// </summary>
    public Vector3? LandableGround(Vector3 near, float halfExtentXZ)
    {
        var mtr = HasMtr;
        try
        {
            return mtr ? floor.InvokeFunc(near, false, halfExtentXZ) : vnavPointOnFloor.InvokeFunc(near, false, halfExtentXZ);
        }
        catch (Exception ex)
        {
            Quiet(mtr ? "MappingTheRealm.GetFloor" : "vnavmesh.Query.Mesh.PointOnFloor", ex);
            return null;
        }
    }

    /// <summary>
    /// Null when the zone's navmesh is ready to path on; otherwise how far along building it is (0-1, or
    /// below 0 when it hasn't started). A zone's navmesh is built the first time it's needed.
    /// </summary>
    public float? MeshProgress
    {
        get
        {
            var mtr = HasMtr;
            try
            {
                if (mtr) return NavigationRules.MeshProgress(clientState.TerritoryType, meshStatus.InvokeFunc());
                return vnavReady.InvokeFunc() ? null : vnavBuildProgress.InvokeFunc();
            }
            catch (Exception ex)
            {
                Quiet(mtr ? "MappingTheRealm.GetMeshStatus" : "vnavmesh.Nav.IsReady", ex);
                return null;
            }
        }
    }

    /// <summary>Walking a path or working one out (for any plugin). False when no navigation plugin is loaded.</summary>
    public bool Moving
        => route.Unfinished
           || (HasMtr && (Ask(moving, "MappingTheRealm.IsMoving") || Ask(searching, "MappingTheRealm.IsPathfinding")
                          || Ask(pathing, "MappingTheRealm.IsPathing")))
           || Ask(vnavPathRunning, "vnavmesh.Path.IsRunning") || Ask(vnavPathfinding, "vnavmesh.Nav.PathfindInProgress")
           || Ask(vnavSimplePathfinding, "vnavmesh.SimpleMove.PathfindInProgress");

    /// <summary>
    /// Stops whatever movement any plugin left running: the current path and any pathfinding in progress. Does
    /// nothing when no navigation plugin is loaded.
    /// </summary>
    public void StopMoving()
    {
        route.Drop();

        // Each on its own: MappingTheRealm's stand-in for vnavmesh's IPC has Path.Stop but no PathfindCancelAll.
        // Only with a search under way: vnavmesh's cancel also reloads the zone's mesh.
        if (Ask(vnavPathfinding, "vnavmesh.Nav.PathfindInProgress")
            || Ask(vnavSimplePathfinding, "vnavmesh.SimpleMove.PathfindInProgress"))
            Tell(vnavCancelPathfinds, "vnavmesh.Nav.PathfindCancelAll");
        Tell(vnavPathStop, "vnavmesh.Path.Stop");

        if (!HasMtr) return;
        try
        {
            if (pathingForUs.InvokeFunc())
                stop.InvokeAction();
            // Its Stop only ends our own route; another plugin's takes the command.
            else if (moving.InvokeFunc() || searching.InvokeFunc() || pathing.InvokeFunc())
                commands.ProcessCommand("/mtr stop");
        }
        catch (Exception ex)
        {
            Quiet("MappingTheRealm.Stop", ex);
        }
    }

    private bool Ask(ICallGateSubscriber<bool> gate, string name)
    {
        try
        {
            return gate.HasFunction && gate.InvokeFunc();
        }
        catch (Exception ex)
        {
            Quiet(name, ex);
            return false;
        }
    }

    private void Tell(ICallGateSubscriber<object> gate, string name)
    {
        try
        {
            if (gate.HasAction) gate.InvokeAction();
        }
        catch (Exception ex)
        {
            Quiet(name, ex);
        }
    }

    private void Quiet(string call, Exception ex)
    {
        log.Verbose("{Call} failed: {Message}", call, ex.Message);
        DebugLog.Throttled($"{call} failed: {{Message}}", $"{call} failed: {{Message}}", ex.Message);
    }
}

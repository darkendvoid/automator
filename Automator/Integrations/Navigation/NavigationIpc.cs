using Automator.Core;
using System;
using System.Numerics;
using System.Threading.Tasks;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Services;

namespace Automator.Integrations.Navigation;

/// <summary>
/// MappingTheRealm's IPC. Whether it's there is asked at every call, as plugins load and unload while the game runs:
/// without it nothing moves and the mesh is never ready.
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

        route = new OwnRoute(() => stopAsync.InvokeFunc(),
            begin => framework.IsInFrameworkUpdateThread ? begin() : framework.RunOnTick(begin),
            message => log.Warning("MappingTheRealm.MoveTo failed: {Message}", message));
    }

    /// <summary>MappingTheRealm is loaded and its IPC is up.</summary>
    public bool Available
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

    /// <summary>What to show while <see cref="MeshProgress"/> isn't null.</summary>
    public string MeshWaitText(string what, float progress) => NavigationRules.MeshWaitText(Available, what, progress);

    /// <summary>Why the wait for <paramref name="what"/> to be mapped was given up.</summary>
    public string MeshFailText(string what) => NavigationRules.MeshFailText(Available, what);

    /// <summary>
    /// Walks (or, with <paramref name="fly"/>, flies) to within <paramref name="range"/> of a point. False when
    /// MappingTheRealm isn't available; a path it can't find fails later (logged).
    /// </summary>
    public bool MoveCloseTo(Vector3 destination, float range, bool fly = false)
    {
        if (!Available) return false;
        // Its move takes no range, so a walk is aimed at a reachable point within it.
        route.Start(() => moveTo.InvokeFunc(fly ? destination : WalkTarget(destination, range), fly));
        return true;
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
    /// when there's none, or MappingTheRealm isn't available or has no mesh.
    /// </summary>
    public Vector3? LandableGround(Vector3 near, float halfExtentXZ)
    {
        if (!Available) return null;
        try
        {
            return floor.InvokeFunc(near, false, halfExtentXZ);
        }
        catch (Exception ex)
        {
            Quiet("MappingTheRealm.GetFloor", ex);
            return null;
        }
    }

    /// <summary>
    /// Null when the zone's navmesh is ready to path on; otherwise how far along building it is (0-1, or below 0
    /// when it hasn't started, or MappingTheRealm isn't available). A zone's navmesh is built when first needed.
    /// </summary>
    public float? MeshProgress
    {
        get
        {
            if (!Available) return -1;
            try
            {
                return NavigationRules.MeshProgress(clientState.TerritoryType, meshStatus.InvokeFunc());
            }
            catch (Exception ex)
            {
                Quiet("MappingTheRealm.GetMeshStatus", ex);
                return -1;
            }
        }
    }

    /// <summary>Walking a path or working one out (for any plugin). False when MappingTheRealm isn't available.</summary>
    public bool Moving
        => Available && (route.Unfinished || Ask(moving, "MappingTheRealm.IsMoving")
                         || Ask(searching, "MappingTheRealm.IsPathfinding") || Ask(pathing, "MappingTheRealm.IsPathing"));

    /// <summary>
    /// Stops whatever movement is going on, ours or another plugin's. Does nothing when MappingTheRealm isn't
    /// available.
    /// </summary>
    public void StopMoving()
    {
        route.Drop();
        if (!Available) return;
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

    private void Quiet(string call, Exception ex)
    {
        log.Verbose("{Call} failed: {Message}", call, ex.Message);
        DebugLog.Throttled($"{call} failed: {{Message}}", $"{call} failed: {{Message}}", ex.Message);
    }
}

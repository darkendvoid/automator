using System;
using System.Numerics;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Services;

namespace Automator.Integrations.Vnavmesh;

/// <summary>vnavmesh's IPC, for stopping whatever movement another plugin left running.</summary>
public sealed class VnavmeshIpc
{
    private readonly ICallGateSubscriber<object> pathStop;
    private readonly ICallGateSubscriber<object> cancelPathfinds;
    private readonly ICallGateSubscriber<bool> pathRunning;
    private readonly ICallGateSubscriber<bool> pathfinding;
    private readonly ICallGateSubscriber<bool> simplePathfinding;
    private readonly ICallGateSubscriber<Vector3, bool, float, bool> moveCloseTo;
    private readonly ICallGateSubscriber<bool> navReady;
    private readonly ICallGateSubscriber<float> buildProgress;
    private readonly IPluginLog log;

    public VnavmeshIpc(IDalamudPluginInterface pi, IPluginLog log)
    {
        this.log = log;
        pathStop = pi.GetIpcSubscriber<object>("vnavmesh.Path.Stop");
        cancelPathfinds = pi.GetIpcSubscriber<object>("vnavmesh.Nav.PathfindCancelAll");
        pathRunning = pi.GetIpcSubscriber<bool>("vnavmesh.Path.IsRunning");
        pathfinding = pi.GetIpcSubscriber<bool>("vnavmesh.Nav.PathfindInProgress");
        simplePathfinding = pi.GetIpcSubscriber<bool>("vnavmesh.SimpleMove.PathfindInProgress");
        moveCloseTo = pi.GetIpcSubscriber<Vector3, bool, float, bool>("vnavmesh.SimpleMove.PathfindAndMoveCloseTo");
        navReady = pi.GetIpcSubscriber<bool>("vnavmesh.Nav.IsReady");
        buildProgress = pi.GetIpcSubscriber<float>("vnavmesh.Nav.BuildProgress");
    }

    /// <summary>
    /// Walks (or, with <paramref name="fly"/>, flies) to within <paramref name="range"/> of a point. False when
    /// vnavmesh didn't take it (not loaded, no mesh).
    /// </summary>
    public bool MoveCloseTo(Vector3 destination, float range, bool fly = false)
    {
        try
        {
            return moveCloseTo.InvokeFunc(destination, fly, range);
        }
        catch (Exception ex)
        {
            log.Warning("vnavmesh.SimpleMove.PathfindAndMoveCloseTo failed: {Message}", ex.Message);
            return false;
        }
    }

    /// <summary>
    /// Null when the zone's navmesh is ready to path on; otherwise how far along building it is (0-1, or
    /// below 0 when it hasn't started). vnavmesh builds a zone's navmesh the first time it's needed.
    /// </summary>
    public float? MeshProgress
    {
        get
        {
            try
            {
                return navReady.InvokeFunc() ? null : buildProgress.InvokeFunc();
            }
            catch (Exception ex)
            {
                log.Verbose("vnavmesh.Nav.IsReady failed: {Message}", ex.Message);
                return null;
            }
        }
    }

    /// <summary>Walking a path or working one out (for any plugin). False when vnavmesh isn't loaded.</summary>
    public bool Moving
    {
        get
        {
            try
            {
                return pathRunning.InvokeFunc() || pathfinding.InvokeFunc() || simplePathfinding.InvokeFunc();
            }
            catch (Exception ex)
            {
                log.Verbose("vnavmesh state failed: {Message}", ex.Message);
                return false;
            }
        }
    }

    /// <summary>Stops the current path and any pathfinding in progress. Does nothing when vnavmesh isn't loaded.</summary>
    public void StopMoving()
    {
        try
        {
            cancelPathfinds.InvokeAction();
            pathStop.InvokeAction();
        }
        catch (Exception ex)
        {
            log.Verbose("vnavmesh stop failed: {Message}", ex.Message);
        }
    }
}

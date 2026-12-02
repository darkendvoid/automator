using System;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Services;

namespace Automator.Integrations.Vnavmesh;

/// <summary>vnavmesh's IPC, for stopping whatever movement another plugin left running.</summary>
public sealed class VnavmeshIpc
{
    private readonly ICallGateSubscriber<object> pathStop;
    private readonly ICallGateSubscriber<object> cancelPathfinds;
    private readonly IPluginLog log;

    public VnavmeshIpc(IDalamudPluginInterface pi, IPluginLog log)
    {
        this.log = log;
        pathStop = pi.GetIpcSubscriber<object>("vnavmesh.Path.Stop");
        cancelPathfinds = pi.GetIpcSubscriber<object>("vnavmesh.Nav.PathfindCancelAll");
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

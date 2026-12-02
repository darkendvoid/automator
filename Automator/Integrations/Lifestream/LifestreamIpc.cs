using System;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Services;

namespace Automator.Integrations.Lifestream;

/// <summary>Lifestream's IPC: run one of its travel commands and watch it finish.</summary>
public sealed class LifestreamIpc
{
    public const string InternalName = "Lifestream";

    /// <summary>The Free Company workshop, in each housing district.</summary>
    public static readonly uint[] WorkshopTerritories = [423, 424, 425, 653, 984];

    private readonly ICallGateSubscriber<string, object> executeCommand;
    private readonly ICallGateSubscriber<bool> isBusy;
    private readonly ICallGateSubscriber<object> abort;
    private readonly ICallGateSubscriber<bool?> hasFcHouse;
    private readonly ICallGateSubscriber<uint, byte, bool> teleport;
    private readonly ICallGateSubscriber<uint, bool> aethernetByPlaceName;
    private readonly ICallGateSubscriber<int, int?, object> propertyShortcut;
    private readonly IPluginLog log;

    public LifestreamIpc(IDalamudPluginInterface pi, IPluginLog log)
    {
        this.log = log;
        executeCommand = pi.GetIpcSubscriber<string, object>("Lifestream.ExecuteCommand");
        isBusy = pi.GetIpcSubscriber<bool>("Lifestream.IsBusy");
        abort = pi.GetIpcSubscriber<object>("Lifestream.Abort");
        hasFcHouse = pi.GetIpcSubscriber<bool?>("Lifestream.HasFreeCompanyHouse");
        teleport = pi.GetIpcSubscriber<uint, byte, bool>("Lifestream.Teleport");
        aethernetByPlaceName = pi.GetIpcSubscriber<uint, bool>("Lifestream.AethernetTeleportByPlaceNameId");
        propertyShortcut = pi.GetIpcSubscriber<int, int?, object>("Lifestream.EnqueuePropertyShortcut");
    }

    /// <summary>Runs a <c>/li</c> command, e.g. "ws" for the FC workshop. Returns false when Lifestream didn't take it.</summary>
    public bool Execute(string arguments)
    {
        try
        {
            executeCommand.InvokeAction(arguments);
            return true;
        }
        catch (Exception ex)
        {
            log.Warning("Lifestream.ExecuteCommand failed: {Message}", ex.Message);
            return false;
        }
    }

    /// <summary>Teleports to an attuned aetheryte (Aetheryte sheet row). False when it couldn't.</summary>
    public bool Teleport(uint aetheryteId)
    {
        try
        {
            return teleport.InvokeFunc(aetheryteId, 0);
        }
        catch (Exception ex)
        {
            log.Warning("Lifestream.Teleport failed: {Message}", ex.Message);
            return false;
        }
    }

    /// <summary>
    /// Takes the aethernet to the shard named by <paramref name="placeNameId"/> (PlaceName sheet). Only works
    /// standing at an aetheryte of the same city. False when Lifestream didn't take it.
    /// </summary>
    public bool AethernetTo(uint placeNameId)
    {
        try
        {
            return aethernetByPlaceName.InvokeFunc(placeNameId);
        }
        catch (Exception ex)
        {
            log.Warning("Lifestream.AethernetTeleportByPlaceNameId failed: {Message}", ex.Message);
            return false;
        }
    }

    /// <summary>
    /// Goes into the Free Company house (not the workshop), using the path to its door set up in Lifestream.
    /// Falls back on <c>/li fc</c>, which goes as far as the house's own setting says.
    /// </summary>
    public bool EnterFcHouse()
    {
        try
        {
            // Lifestream's own enums, which IPC converts from numbers: PropertyType.FC = 2, HouseEnterMode.Enter_house = 2.
            propertyShortcut.InvokeAction(2, 2);
            return true;
        }
        catch (Exception ex)
        {
            log.Warning("Lifestream.EnqueuePropertyShortcut failed ({Message}); using /li fc", ex.Message);
            return Execute("fc");
        }
    }

    /// <summary>Travelling, or with tasks queued; null when Lifestream doesn't answer.</summary>
    public bool? Busy
    {
        get
        {
            try
            {
                return isBusy.InvokeFunc();
            }
            catch (Exception ex)
            {
                log.Verbose("Lifestream.IsBusy failed: {Message}", ex.Message);
                return null;
            }
        }
    }

    /// <summary>
    /// Whether the character's Free Company has a house; null when Lifestream can't tell (away from the
    /// home world) or doesn't answer.
    /// </summary>
    public bool? HasFreeCompanyHouse
    {
        get
        {
            try
            {
                return hasFcHouse.InvokeFunc();
            }
            catch (Exception ex)
            {
                log.Verbose("Lifestream.HasFreeCompanyHouse failed: {Message}", ex.Message);
                return null;
            }
        }
    }

    public void Abort()
    {
        try
        {
            abort.InvokeAction();
        }
        catch (Exception ex)
        {
            log.Verbose("Lifestream.Abort failed: {Message}", ex.Message);
        }
    }
}

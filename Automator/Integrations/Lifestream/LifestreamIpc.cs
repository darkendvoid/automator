using Automator.Core;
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

    /// <summary>The housing districts' outdoor wards: Mist, the Lavender Beds, the Goblet, Shirogane, Empyreum.</summary>
    public static readonly uint[] HousingDistricts = [339, 340, 341, 641, 979];

    private readonly ICallGateSubscriber<string, object> executeCommand;
    private readonly ICallGateSubscriber<bool> isBusy;
    private readonly ICallGateSubscriber<object> abort;
    private readonly ICallGateSubscriber<bool?> hasFcHouse;
    private readonly ICallGateSubscriber<int, int?, object> propertyShortcut;
    private readonly ICallGateSubscriber<uint, byte, bool> teleport;
    private readonly ICallGateSubscriber<uint, bool> aethernetByPlaceName;
    private readonly ICallGateSubscriber<string, bool, string?, bool, int?, bool?, bool?, object> tpAndChangeWorld;
    private readonly ICallGateSubscriber<string, bool> canVisitSameDc;
    private readonly IPluginLog log;

    public LifestreamIpc(IDalamudPluginInterface pi, IPluginLog log)
    {
        this.log = log;
        executeCommand = pi.GetIpcSubscriber<string, object>("Lifestream.ExecuteCommand");
        isBusy = pi.GetIpcSubscriber<bool>("Lifestream.IsBusy");
        abort = pi.GetIpcSubscriber<object>("Lifestream.Abort");
        hasFcHouse = pi.GetIpcSubscriber<bool?>("Lifestream.HasFreeCompanyHouse");
        propertyShortcut = pi.GetIpcSubscriber<int, int?, object>("Lifestream.EnqueuePropertyShortcut");
        teleport = pi.GetIpcSubscriber<uint, byte, bool>("Lifestream.Teleport");
        aethernetByPlaceName = pi.GetIpcSubscriber<uint, bool>("Lifestream.AethernetTeleportByPlaceNameId");
        tpAndChangeWorld = pi.GetIpcSubscriber<string, bool, string?, bool, int?, bool?, bool?, object>("Lifestream.TPAndChangeWorld");
        canVisitSameDc = pi.GetIpcSubscriber<string, bool>("Lifestream.CanVisitSameDC");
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

    /// <summary>
    /// Set when the last <see cref="TeleportToFcWard"/> threw: this Lifestream has no property shortcut IPC (too old),
    /// or isn't answering.
    /// </summary>
    public bool FcWardUnavailable { get; private set; }

    /// <summary>
    /// Teleports to the FC estate's aetheryte ("Estate Hall (Free Company)", in the house's ward, outside the house):
    /// Lifestream's property shortcut for the Free Company house (type 2) with the house-entering mode set to none (0),
    /// which teleports and stops there without walking to the door or going in. The plain FC shortcuts (<c>/li fc</c>,
    /// <c>TeleportToFC</c>) follow the house's saved path setting instead, which may enter the house, so they aren't
    /// used. False when Lifestream didn't take it; <see cref="FcWardUnavailable"/> says when it can't at all.
    /// </summary>
    public bool TeleportToFcWard()
    {
        FcWardUnavailable = false;
        try
        {
            propertyShortcut.InvokeAction(2, 0);
            return true;
        }
        catch (Exception ex)
        {
            FcWardUnavailable = true;
            log.Warning("Lifestream.EnqueuePropertyShortcut failed: {Message}", ex.Message);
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
    /// Changes to another world of the same data center, at the given city's main aetheryte (Lifestream's gateway:
    /// 8 Limsa, 2 Gridania, 9 Ul'dah), teleporting there first. The character ends at that aetheryte. With no
    /// gateway, Lifestream uses its own (its settings, or where the character is).
    /// </summary>
    public bool ChangeWorld(string world, uint? gateway)
    {
        try
        {
            tpAndChangeWorld.InvokeAction(world, false, null, true, (int?)gateway, false, false);
            return true;
        }
        catch (Exception ex)
        {
            log.Warning("Lifestream.TPAndChangeWorld failed: {Message}", ex.Message);
            return false;
        }
    }

    /// <summary>Whether Lifestream can visit this world from here (same data center); null when it doesn't answer.</summary>
    public bool? CanVisit(string world)
    {
        try
        {
            return canVisitSameDc.InvokeFunc(world);
        }
        catch (Exception ex)
        {
            log.Verbose("Lifestream.CanVisitSameDC failed: {Message}", ex.Message);
            DebugLog.Throttled("Lifestream.CanVisitSameDC failed: {Message}", "Lifestream.CanVisitSameDC failed: {Message}", ex.Message);
            return null;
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
                DebugLog.Throttled("Lifestream.IsBusy failed: {Message}", "Lifestream.IsBusy failed: {Message}", ex.Message);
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
                DebugLog.Throttled("Lifestream.HasFreeCompanyHouse failed: {Message}", "Lifestream.HasFreeCompanyHouse failed: {Message}", ex.Message);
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
            DebugLog.Throttled("Lifestream.Abort failed: {Message}", "Lifestream.Abort failed: {Message}", ex.Message);
        }
    }
}

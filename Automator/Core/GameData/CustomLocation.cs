using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using Dalamud.Utility;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using Lumina.Excel.Sheets;

namespace Automator.Core.GameData;

/// <summary>A spot recorded in Settings to travel to: the zone and the position in it.</summary>
[Serializable]
public sealed class CustomLocation
{
    public uint Territory { get; set; }
    public float X { get; set; }
    public float Y { get; set; }
    public float Z { get; set; }

    /// <summary>The zone's name when it was recorded, for showing it.</summary>
    public string Zone { get; set; } = "";

    public Vector3 Position => new(X, Y, Z);

    /// <summary>The zone and map coordinates, as the game's map shows them: "Lakeland (X 21.3, Y 18.9)".</summary>
    public string Describe(IDataManager data)
    {
        if (!data.GetExcelSheet<TerritoryType>().TryGetRow(Territory, out var tt) || tt.Map.ValueNullable is not { } map)
            return Zone;
        var at = MapUtil.WorldToMap(new Vector2(X, Z), map);
        return $"{Zone} (X {at.X:0.0}, Y {at.Y:0.0})";
    }
}

/// <summary>Mounting, flying and getting off: the game's own actions, and whether they're possible here.</summary>
public static unsafe class Riding
{
    private const uint MountRoulette = 9;
    private const uint Jump = 2;
    private const uint Dismount = 23;

    public static bool Mounted(ICondition condition) => condition[ConditionFlag.Mounted];

    public static bool Flying(ICondition condition) => condition[ConditionFlag.InFlight] || condition[ConditionFlag.Diving];

    /// <summary>Whether the zone allows mounts at all.</summary>
    public static bool CanMountIn(IDataManager data, uint territory)
        => data.GetExcelSheet<TerritoryType>().TryGetRow(territory, out var tt) && tt.Mount;

    /// <summary>Whether this character can fly in the zone: it allows flying and all its aether currents are attuned.</summary>
    public static bool CanFlyIn(IDataManager data, uint territory)
    {
        if (!data.GetExcelSheet<TerritoryType>().TryGetRow(territory, out var tt)) return false;
        var set = tt.AetherCurrentCompFlgSet.RowId;
        var ps = PlayerState.Instance();
        return set != 0 && ps != null && ps->IsAetherCurrentZoneComplete(set);
    }

    /// <summary>Summons the mount (a Mount row, or 0 for Mount Roulette). False when the game won't do it right now.</summary>
    public static bool Summon(uint mount)
    {
        var am = ActionManager.Instance();
        if (am == null) return false;
        var (type, id) = mount == 0 ? (ActionType.GeneralAction, MountRoulette) : (ActionType.Mount, mount);
        return am->GetActionStatus(type, id) == 0 && am->UseAction(type, id);
    }

    /// <summary>Jumps, which takes a mount that can fly up into the air.</summary>
    public static bool TakeOff()
    {
        var am = ActionManager.Instance();
        return am != null && am->UseAction(ActionType.GeneralAction, Jump);
    }

    /// <summary>Gets off the mount (landing first, when flying low enough).</summary>
    public static bool GetOff()
    {
        var am = ActionManager.Instance();
        return am != null && am->UseAction(ActionType.GeneralAction, Dismount);
    }

    /// <summary>The mounts this character has, by name: (Mount row, name).</summary>
    public static List<(uint Id, string Name)> Owned(IDataManager data)
    {
        var ps = PlayerState.Instance();
        if (ps == null) return [];
        return data.GetExcelSheet<Mount>()
            .Where(m => m.RowId != 0 && !m.Singular.IsEmpty && ps->IsMountUnlocked(m.RowId))
            .Select(m => (m.RowId, Capitalised(m.Singular.ExtractText())))
            .OrderBy(m => m.Item2, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>A mount's name, or "Mount Roulette" for 0.</summary>
    public static string Name(IDataManager data, uint mount)
        => mount != 0 && data.GetExcelSheet<Mount>().TryGetRow(mount, out var m) && !m.Singular.IsEmpty
            ? Capitalised(m.Singular.ExtractText())
            : "Mount Roulette";

    private static string Capitalised(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];
}

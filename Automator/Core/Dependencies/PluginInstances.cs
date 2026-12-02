using System;
using System.Collections;
using System.Reflection;
using Dalamud.Plugin;

namespace Automator.Core.Dependencies;

/// <summary>
/// Finds another loaded plugin's main object (its <c>IDalamudPlugin</c>), for the few things a plugin
/// offers no IPC for. Reaches Dalamud's internal plugin manager by reflection; returns null whenever
/// anything it looks for isn't there.
/// </summary>
public static class PluginInstances
{
    public static object? Find(string internalName)
    {
        try
        {
            var dalamud = typeof(IDalamudPluginInterface).Assembly;
            var serviceType = dalamud.GetType("Dalamud.Service`1");
            var pmType = dalamud.GetType("Dalamud.Plugin.Internal.PluginManager");
            if (serviceType == null || pmType == null) return null;
            var manager = serviceType.MakeGenericType(pmType).GetMethod("Get", BindingFlags.Public | BindingFlags.Static)?.Invoke(null, null);
            if (pmType.GetProperty("InstalledPlugins")?.GetValue(manager) is not IEnumerable plugins) return null;

            foreach (var local in plugins)
            {
                var type = local.GetType();
                if (type.GetProperty("InternalName")?.GetValue(local) as string != internalName) continue;
                if (type.GetProperty("IsLoaded")?.GetValue(local) is not true) return null;
                return FindField(type, "instance")?.GetValue(local);
            }
        }
        catch
        {
            // Dalamud changed shape: callers treat null as "can't do this".
        }
        return null;
    }

    private static FieldInfo? FindField(Type? type, string name)
    {
        for (; type != null; type = type.BaseType)
        {
            var f = type.GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            if (f != null) return f;
        }
        return null;
    }
}

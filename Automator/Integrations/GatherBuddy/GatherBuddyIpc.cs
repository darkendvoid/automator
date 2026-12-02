using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Automator.Core.Dependencies;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Services;

namespace Automator.Integrations.GatherBuddy;

/// <summary>
/// GatherBuddy Reborn: its auto-gather IPC (on / off / waiting / status), plus switching its auto-gather
/// lists on and off, which it has no IPC for. Auto-gather gathers every list that is switched on, so to
/// run one list Automator switches the others off for the duration and puts them back afterwards.
/// </summary>
public sealed class GatherBuddyIpc
{
    public const string InternalName = "GatherBuddyReborn";

    private readonly ICallGateSubscriber<bool> isEnabled;
    private readonly ICallGateSubscriber<bool, object> setEnabled;
    private readonly ICallGateSubscriber<bool> isWaiting;
    private readonly ICallGateSubscriber<string> statusText;
    private readonly IPluginLog log;

    public GatherBuddyIpc(IDalamudPluginInterface pi, IPluginLog log)
    {
        this.log = log;
        isEnabled = pi.GetIpcSubscriber<bool>("GatherBuddyReborn.IsAutoGatherEnabled");
        setEnabled = pi.GetIpcSubscriber<bool, object>("GatherBuddyReborn.SetAutoGatherEnabled");
        isWaiting = pi.GetIpcSubscriber<bool>("GatherBuddyReborn.IsAutoGatherWaiting");
        statusText = pi.GetIpcSubscriber<string>("GatherBuddyReborn.GetAutoGatherStatusText");
    }

    public bool? AutoGatherEnabled => Try<bool?>(() => isEnabled.InvokeFunc(), null);

    /// <summary>True when auto-gather is on but has nothing it can gather right now.</summary>
    public bool? Waiting => Try<bool?>(() => isWaiting.InvokeFunc(), null);

    public string? Status => Try<string?>(() => statusText.InvokeFunc(), null);

    public bool SetAutoGather(bool on)
    {
        try
        {
            setEnabled.InvokeAction(on);
            return true;
        }
        catch (Exception ex)
        {
            log.Warning("GatherBuddyReborn.SetAutoGatherEnabled failed: {Message}", ex.Message);
            return false;
        }
    }

    // ---------------------------------------------------------------- lists

    public enum SelectResult
    {
        Selected,

        /// <summary>GatherBuddy Reborn has no list by that name.</summary>
        NotFound,

        /// <summary>It wouldn't switch the list on (it says why in chat, e.g. bait or perception).</summary>
        Refused,

        /// <summary>Its lists couldn't be reached (an update changed them); nothing was changed.</summary>
        Unsupported,
    }

    /// <summary>
    /// Switches on the list named <paramref name="name"/> and every other list off. <paramref name="previous"/>
    /// gets each list's earlier state, for <see cref="Restore"/>. Game thread only.
    /// </summary>
    public SelectResult SelectOnly(string name, out Dictionary<string, bool> previous)
    {
        previous = new();
        if (Lists() is not var (manager, lists, toggle)) return SelectResult.Unsupported;
        try
        {
            if (!lists.Any(l => l.Name == name)) return SelectResult.NotFound;
            foreach (var l in lists) previous[l.Name] = l.Enabled;

            // Off first, then on, so it never gathers from two lists at once.
            foreach (var l in lists.Where(l => l.Name != name && l.Enabled))
                toggle.Invoke(manager, [l.Source]);
            var target = lists.First(l => l.Name == name);
            if (!target.Enabled)
                toggle.Invoke(manager, [target.Source]);
            return target.Enabled ? SelectResult.Selected : SelectResult.Refused;
        }
        catch (Exception ex)
        {
            log.Warning(ex, "Switching GatherBuddy Reborn lists failed");
            return SelectResult.Unsupported;
        }
    }

    /// <summary>Puts every list back on or off as it was before <see cref="SelectOnly"/>.</summary>
    public void Restore(IReadOnlyDictionary<string, bool> previous)
    {
        if (previous.Count == 0 || Lists() is not var (manager, lists, toggle)) return;
        try
        {
            // Off first again, then on.
            foreach (var l in lists.Where(l => l.Enabled && previous.TryGetValue(l.Name, out var was) && !was))
                toggle.Invoke(manager, [l.Source]);
            foreach (var l in lists.Where(l => !l.Enabled && previous.TryGetValue(l.Name, out var was) && was))
                toggle.Invoke(manager, [l.Source]);
        }
        catch (Exception ex)
        {
            log.Warning(ex, "Restoring GatherBuddy Reborn lists failed");
        }
    }

    /// <summary>One of GatherBuddy Reborn's list objects, read live through reflection.</summary>
    private sealed class ListRef(object source, PropertyInfo name, PropertyInfo enabled)
    {
        public object Source => source;
        public string Name => name.GetValue(source) as string ?? "";
        public bool Enabled => enabled.GetValue(source) is true;
    }

    /// <summary>
    /// The plugin's <c>AutoGatherListsManager</c>, its lists and its <c>ToggleList</c> (which validates,
    /// saves and refreshes what auto-gather is after), or null when any of it isn't there.
    /// </summary>
    private (object Manager, List<ListRef> Lists, MethodInfo Toggle)? Lists()
    {
        const BindingFlags all = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        var plugin = PluginInstances.Find(InternalName);
        var manager = plugin?.GetType().GetField("AutoGatherListsManager", all)?.GetValue(plugin);
        if (manager == null) return null;
        var managerType = manager.GetType();
        var toggle = managerType.GetMethod("ToggleList", all);
        if (toggle == null || managerType.GetProperty("Lists", all)?.GetValue(manager) is not System.Collections.IEnumerable raw)
            return null;

        var lists = new List<ListRef>();
        foreach (var l in raw)
        {
            var t = l.GetType();
            var name = t.GetProperty("Name", all);
            var enabled = t.GetProperty("Enabled", all);
            if (name == null || enabled == null) return null;
            lists.Add(new ListRef(l, name, enabled));
        }
        return (manager, lists, toggle);
    }

    private T Try<T>(Func<T> call, T fallback)
    {
        try
        {
            return call();
        }
        catch (Exception ex)
        {
            log.Verbose("GatherBuddy Reborn IPC failed: {Message}", ex.Message);
            return fallback;
        }
    }
}

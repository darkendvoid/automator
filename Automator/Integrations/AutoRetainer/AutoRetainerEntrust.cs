using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Automator.Core;
using Automator.Core.Dependencies;
using Dalamud.Plugin.Services;

namespace Automator.Integrations.AutoRetainer;

/// <summary>
/// AutoRetainer's entrust plans: which plan each of this character's retainers has (set on AutoRetainer's retainer
/// settings), whether the bags hold anything a plan would entrust, and starting AutoRetainer's own entrust task for one
/// retainer whose menu is open. AutoRetainer has no IPC for any of this (its Quick Entrust is a button on the retainer
/// list), so its loaded plugin is read through reflection; everything returns null or false when that fails, and the
/// Entrust step says so rather than guessing. Game thread only.
/// </summary>
public sealed class AutoRetainerEntrust
{
    private const BindingFlags Statics = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    private const BindingFlags Members = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    /// <summary>
    /// One retainer and the entrust plan AutoRetainer has for it (null: none set, or it was deleted). HasItems is
    /// AutoRetainer's own answer, which is always yes for a plan that entrusts duplicates (what counts as one depends
    /// on the retainer's inventory, read only at the bell).
    /// </summary>
    public sealed record RetainerPlan(string Retainer, string? Plan, bool HasItems, bool Duplicates);

    private readonly IPluginLog log;
    private Api? api;
    private object? apiPlugin;
    private bool warned;

    public AutoRetainerEntrust(IPluginLog log) => this.log = log;

    /// <summary>
    /// Each of the logged-in character's retainers, as AutoRetainer knows them, with its plan and whether the bags hold
    /// anything that plan would entrust now. Null when AutoRetainer isn't loaded or can't be read.
    /// </summary>
    public IReadOnlyList<RetainerPlan>? Plans()
    {
        if (Reach() is not { } a) return null;
        try
        {
            var character = a.Data.GetValue(null);
            if (character == null) return null;
            var cid = character.GetType().GetField("CID")?.GetValue(character) is ulong id ? id : 0;
            if (cid == 0 || character.GetType().GetField("RetainerData")?.GetValue(character) is not IEnumerable retainers) return null;

            var result = new List<RetainerPlan>();
            foreach (var r in retainers)
            {
                if (r?.GetType().GetField("Name")?.GetValue(r) is not string name || name.Length == 0) continue;
                var plan = PlanFor(a, cid, name);
                var planName = plan == null ? null : plan.GetType().GetField("Name")?.GetValue(plan) as string ?? "?";
                var hasItems = plan != null && a.HasItems.Invoke(null, [plan]) is true;
                var duplicates = plan?.GetType().GetField("Duplicates")?.GetValue(plan) is true;
                result.Add(new RetainerPlan(name, planName, hasItems, duplicates));
            }
            return result;
        }
        catch (Exception ex)
        {
            Warn(ex, "Reading AutoRetainer's entrust plans failed");
            return null;
        }
    }

    /// <summary>
    /// Starts AutoRetainer's entrust task for <paramref name="retainer"/> with its plan. The retainer's menu must be
    /// open; AutoRetainer opens the inventories, moves the items and closes them again, leaving the menu up. False when
    /// it couldn't be started.
    /// </summary>
    public bool Start(string retainer)
    {
        if (Reach() is not { } a) return false;
        try
        {
            var character = a.Data.GetValue(null);
            var cid = character?.GetType().GetField("CID")?.GetValue(character) is ulong id ? id : 0;
            if (cid == 0 || PlanFor(a, cid, retainer) is not { } plan) return false;
            a.Enqueue.Invoke(null, [plan]);
            return true;
        }
        catch (Exception ex)
        {
            Warn(ex, "Starting AutoRetainer's entrust task failed");
            return false;
        }
    }

    /// <summary>Whether AutoRetainer's task manager has work queued or running; null when it can't be read.</summary>
    public bool? Busy()
    {
        if (Reach() is not { } a) return null;
        try
        {
            var plugin = a.Instance.GetValue(null);
            var tasks = plugin == null ? null : a.TaskManager.GetValue(plugin);
            return tasks?.GetType().GetProperty("IsBusy", Members)?.GetValue(tasks) as bool?;
        }
        catch (Exception ex)
        {
            Warn(ex, "Reading whether AutoRetainer is busy failed");
            return null;
        }
    }

    /// <summary>The plan object set for the retainer, or null when none is set (or it no longer exists).</summary>
    private static object? PlanFor(Api a, ulong cid, string retainer)
    {
        // Read-only: AutoRetainer's own lookup adds an empty entry for a retainer it has none for.
        var config = a.Config.GetValue(null);
        if (config == null || a.DataKey.Invoke(null, [cid, retainer, false]) is not string key) return null;
        if (config.GetType().GetField("AdditionalData")?.GetValue(config) is not IDictionary extras || !extras.Contains(key)) return null;
        var extra = extras[key];
        if (extra?.GetType().GetField("EntrustPlan")?.GetValue(extra) is not Guid wanted || wanted == Guid.Empty) return null;
        if (config.GetType().GetField("EntrustPlans")?.GetValue(config) is not IEnumerable plans) return null;
        foreach (var p in plans)
            if (p?.GetType().GetField("Guid")?.GetValue(p) is Guid g && g == wanted) return p;
        return null;
    }

    private sealed record Api(
        PropertyInfo Data, PropertyInfo Config, FieldInfo Instance, FieldInfo TaskManager,
        MethodInfo DataKey, MethodInfo HasItems, MethodInfo Enqueue);

    /// <summary>AutoRetainer's members used here, looked up again when it was reloaded; null when any is missing.</summary>
    private Api? Reach()
    {
        var plugin = PluginInstances.Find(AutoRetainerIntegration.PluginName);
        if (plugin == null) return null;
        if (api != null && ReferenceEquals(plugin, apiPlugin)) return api;
        api = null;
        apiPlugin = plugin;

        var asm = plugin.GetType().Assembly;
        var main = asm.GetType("AutoRetainer.AutoRetainer");
        var utils = asm.GetType("AutoRetainer.Helpers.Utils");
        var task = asm.GetType("AutoRetainer.Scheduler.Tasks.TaskEntrustDuplicates");
        var data = main?.GetProperty("Data", Statics);
        var config = main?.GetProperty("C", Statics);
        var instance = main?.GetField("P", Statics);
        var taskManager = main?.GetField("TaskManager", Members);
        var dataKey = utils?.GetMethods(Statics).FirstOrDefault(m => m.Name == "GetAdditionalDataKey" && m.GetParameters().Length == 3);
        // By the parameter's type too: AutoRetainer has a second one-parameter EnqueueNew (for a single operation), and
        // going by the count alone would take whichever is declared first.
        var hasItems = utils?.GetMethods(Statics).FirstOrDefault(m => m.Name == "DoesInventoryHaveMatchingItems" && m.GetParameters() is [{ ParameterType.Name: "EntrustPlan" }]);
        var enqueue = task?.GetMethods(Statics).FirstOrDefault(m => m.Name == "EnqueueNew" && m.GetParameters() is [{ ParameterType.Name: "EntrustPlan" }]);
        if (data == null || config == null || instance == null || taskManager == null || dataKey == null || hasItems == null || enqueue == null)
        {
            Warn(null, "Couldn't find AutoRetainer's entrust plans (an AutoRetainer update may have changed them)");
            return null;
        }
        api = new Api(data, config, instance, taskManager, dataKey, hasItems, enqueue);
        return api;
    }

    private void Warn(Exception? ex, string message)
    {
        DebugLog.Throttled(ex, message, message);
        if (warned) return;
        warned = true;
        if (ex == null) log.Warning(message);
        else log.Warning(ex, message);
    }
}

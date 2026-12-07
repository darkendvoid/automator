using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Dalamud.Plugin.Services;

namespace Automator.Core.Sequencing;

/// <summary>
/// Saved sequences: one JSON file each in Automator's config folder (<c>pluginConfigs/Automator/sequences</c>),
/// named after the sequence.
/// </summary>
public sealed class SequenceLibrary
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
        TypeInfoResolver = new DefaultJsonTypeInfoResolver { Modifiers = { LeaveOutEmptyElse } },
    };

    /// <summary>
    /// A block with no Else is written as it was before Else existed, so saved files and the unsaved-changes
    /// snapshot (<see cref="Snapshot"/>) don't change for sequences that don't use one.
    /// </summary>
    private static void LeaveOutEmptyElse(JsonTypeInfo info)
    {
        if (info.Type != typeof(SequenceNode)) return;
        foreach (var p in info.Properties)
        {
            if (p.Name == nameof(SequenceNode.HasElse))
                p.ShouldSerialize = (o, _) => ((SequenceNode)o).HasElse;
            else if (p.Name == nameof(SequenceNode.ElseChildren))
                p.ShouldSerialize = (o, _) => ((SequenceNode)o).ElseChildren.Count > 0;
        }
    }

    private readonly DirectoryInfo folder;
    private readonly IPluginLog log;
    private DateTime listedAt = DateTime.MinValue;
    private IReadOnlyList<string> names = [];

    public SequenceLibrary(DirectoryInfo configDirectory, IPluginLog log)
    {
        folder = new DirectoryInfo(Path.Combine(configDirectory.FullName, "sequences"));
        this.log = log;
    }

    public string FolderPath => folder.FullName;

    /// <summary>Saved sequence names, sorted. Re-reads the folder at most once a second.</summary>
    public IReadOnlyList<string> Names
    {
        get
        {
            if (DateTime.UtcNow - listedAt < TimeSpan.FromSeconds(1)) return names;
            listedAt = DateTime.UtcNow;
            folder.Refresh();
            names = folder.Exists
                ? folder.GetFiles("*.json").Select(f => Path.GetFileNameWithoutExtension(f.Name))
                    .OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase).ToList()
                : [];
            return names;
        }
    }

    public bool Exists(string name) => File.Exists(PathFor(name));

    /// <summary>Loads a saved sequence, or returns null and logs why it couldn't.</summary>
    public Sequence? Load(string name)
    {
        try
        {
            // 0.6.x had a "Forever" loop, replaced by While; read old files as While loops.
            var text = File.ReadAllText(PathFor(name)).Replace("\"Loop\": \"Forever\"", "\"Loop\": \"While\"");
            var file = JsonSerializer.Deserialize<SequenceFile>(text, Json);
            if (file == null) return null;
            var sequence = new Sequence { Nodes = file.Nodes ?? [] };
            sequence.MigrateStepTypes();
            return sequence;
        }
        catch (Exception ex)
        {
            log.Error(ex, "Loading sequence {Name} failed", name);
            return null;
        }
    }

    public void Save(string name, Sequence sequence)
    {
        folder.Create();
        // Written beside it and moved into place, so a crash mid-write can't leave a half-written sequence.
        var path = PathFor(name);
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(new SequenceFile(1, name, sequence.Nodes), Json));
        File.Move(temp, path, overwrite: true);
        listedAt = DateTime.MinValue;
    }

    public void Delete(string name)
    {
        var path = PathFor(name);
        if (File.Exists(path)) File.Delete(path);
        listedAt = DateTime.MinValue;
    }

    /// <summary>The sequence as text, for telling whether it differs from what was saved.</summary>
    public static string Snapshot(Sequence sequence) => JsonSerializer.Serialize(sequence.Nodes, Json);

    /// <summary>A name made safe to use as a file name, or empty when nothing usable is left.</summary>
    public static string CleanName(string name)
    {
        var bad = Path.GetInvalidFileNameChars().Concat(['/', '\\', ':', '*', '?', '"', '<', '>', '|']).ToHashSet();
        var clean = new string(name.Where(c => !bad.Contains(c) && !char.IsControl(c)).ToArray()).Trim().TrimEnd('.');
        return clean.Length > 60 ? clean[..60].Trim() : clean;
    }

    private string PathFor(string name) => Path.Combine(folder.FullName, CleanName(name) + ".json");

    private sealed record SequenceFile(int Version, string Name, List<SequenceNode>? Nodes);
}

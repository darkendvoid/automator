using Automator.Core.Sequencing.Run;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Automator.Core.Lists;
using Automator.Core.Sequencing;
using Automator.UI;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;

namespace Automator.Windows.Automate;

/// <summary>
/// The middle column of the Automate tab: the sequence as nested blocks. Loops (green) hold blocks and end
/// with their repeat setting; steps (blue) are one action each. Blocks are dragged in from the side
/// columns, moved by dragging their header, and dropped into the gaps between blocks.
/// </summary>
public sealed class SequenceEditor
{
    public static readonly Vector4 RootColor = new(0.98f, 0.78f, 0.26f, 1f);
    public static readonly Vector4 LoopColor = new(0.36f, 0.84f, 0.48f, 1f);
    public static readonly Vector4 StepColor = new(0.42f, 0.62f, 1.00f, 1f);
    public const FontAwesomeIcon RepeatIcon = FontAwesomeIcon.Redo;
    public const FontAwesomeIcon WhileIcon = FontAwesomeIcon.SyncAlt;
    public const FontAwesomeIcon IfIcon = FontAwesomeIcon.CodeBranch;

    /// <summary>If blocks aren't loops: their own colour, so they don't read as one.</summary>
    public static readonly Vector4 IfColor = new(0.95f, 0.52f, 0.80f, 1f);

    /// <summary>The colour of a loop or If block of this kind.</summary>
    public static Vector4 ColorOf(LoopKind kind) => kind == LoopKind.If ? IfColor : LoopColor;

    private static readonly Guid RootId = Guid.Empty;

    private readonly Plugin plugin;
    private readonly Dictionary<Guid, float> heights = new();

    /// <summary>Where each If block's Else section began last frame (screen Y), so a drop below it goes into the Else.</summary>
    private readonly Dictionary<Guid, float> elseTops = new();
    private Action? pending;

    public SequenceEditor(Plugin plugin) => this.plugin = plugin;

    private Sequence Sequence => plugin.Configuration.Sequence;

    /// <summary>Adds a block at the end of the sequence (palette click).</summary>
    public void Append(DragItem item) => Queue(() => Insert(item, Sequence.Nodes, Sequence.Nodes.Count));

    /// <summary>Removes a block (dropped back on the palette).</summary>
    public void Remove(Guid id) => Queue(() => Sequence.Remove(id));

    /// <summary>Draws the sequence into a region <paramref name="width"/> wide, then applies any change.</summary>
    public void Draw(float width)
    {
        using (ImRaii.PushStyle(ImGuiStyleVar.ItemSpacing, new Vector2(ImGui.GetStyle().ItemSpacing.X, 4f * ImGuiHelpers.GlobalScale)))
        {
            Frame(RootId, width, RootColor, inner =>
            {
                DrawRootHeader(inner);
                DrawChildren(Sequence.Nodes, null, inner);
            });

            // The rest of the column also takes drops, appending to the end.
            var rest = ImGui.GetContentRegionAvail();
            if (rest.Y > 4f)
            {
                ImGui.InvisibleButton("##appendArea", new Vector2(width, rest.Y));
                if (BlockDrag.Target(_ => true, out _) is { } item)
                    Queue(() => Insert(item, Sequence.Nodes, Sequence.Nodes.Count));
            }
        }

        if (pending == null) return;
        pending();
        pending = null;
        plugin.SaveConfig();
    }

    private void DrawRootHeader(float width)
    {
        var rowStart = ImGui.GetCursorScreenPos();
        ImGui.AlignTextToFramePadding();
        using (ImRaii.PushFont(UiBuilder.IconFont))
            ImGui.TextColored(RootColor, FontAwesomeIcon.Infinity.ToIconString());
        ImGui.SameLine();
        ImGui.TextUnformatted("Sequence");
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("The whole sequence runs top to bottom, then starts again, until you press Stop.");
        ImGui.SameLine();
        var count = Sequence.Count;
        ImGui.TextDisabled(count == 0 ? "· empty" : $"· {count} block{(count == 1 ? "" : "s")} · repeats forever");

        if (count == 0) return;
        // Placed in screen space: SameLine(x) inside a group counts from the group's edge, not the window's.
        var w = 60f * ImGuiHelpers.GlobalScale;
        ImGui.SameLine();
        ImGui.SetCursorScreenPos(new Vector2(Math.Max(ImGui.GetCursorScreenPos().X, rowStart.X + width - w), rowStart.Y));
        using (ImRaii.Disabled(!ImGui.GetIO().KeyCtrl))
        {
            if (ImGui.Button("Clear", new Vector2(w, 0)))
                Queue(() => Sequence.Nodes.Clear());
        }
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip("Hold Ctrl and click to remove every block.");
    }

    private void DrawChildren(List<SequenceNode> list, SequenceNode? owner, float width)
    {
        if (list.Count == 0)
        {
            EmptyArea(list, owner, width);
            return;
        }

        for (var i = 0; i < list.Count; i++)
        {
            Gap(list, i, owner, width);
            var node = list[i];
            using var id = ImRaii.PushId(node.Id.ToString());
            var top = ImGui.GetCursorScreenPos();
            if (node.Kind == NodeKind.Loop) DrawLoop(list, i, node, width);
            else DrawStep(list, i, node, width);
            BlockTarget(list, i, node, owner, top, width);
        }
        Gap(list, list.Count, owner, width);
    }

    // ---------------------------------------------------------------- loops

    private void DrawLoop(List<SequenceNode> list, int index, SequenceNode node, float width)
    {
        var color = ColorOf(node.Loop);
        Frame(node.Id, width, color, inner =>
        {
            var pass = plugin.Runner.PassOf(node.Id);
            var badge = (node.Loop, pass) switch
            {
                (LoopKind.If, { }) when plugin.Runner.InElse(node.Id) => $"running Else · {ConditionText.Describe(node)}",
                (LoopKind.If, { }) => $"running · {ConditionText.Describe(node)}",
                (LoopKind.If, null) => ConditionText.Describe(node),
                (LoopKind.While, { } p) => $"pass {p} · {ConditionText.Describe(node)}",
                (LoopKind.While, null) => ConditionText.Describe(node),
                (_, { } p) => $"pass {p} of {node.Count}",
                _ => $"{node.Count}×",
            };
            var (icon, title) = node.Loop switch
            {
                LoopKind.If => (IfIcon, "If"),
                LoopKind.While => (WhileIcon, "While"),
                _ => (RepeatIcon, "Repeat"),
            };
            Header(list, index, node, inner, icon, color, title, badge);
            DrawChildren(node.Children, node, inner);
            DrawLoopFooter(node, inner);
            if (node.Loop == LoopKind.If) DrawElse(node, inner);
            else elseTops.Remove(node.Id);
        });
    }

    /// <summary>
    /// Under an If block's condition: an "Add Else" button, or its Else section (blocks run instead when the
    /// condition is false) with a button to take it away.
    /// </summary>
    private void DrawElse(SequenceNode node, float width)
    {
        var scale = ImGuiHelpers.GlobalScale;
        if (!node.HasElse)
        {
            elseTops.Remove(node.Id);
            if (ImGui.SmallButton("+ Else"))
                Queue(() => node.HasElse = true);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Add an Else: blocks that run instead when the condition is false.");
            return;
        }

        var lineAt = ImGui.GetCursorScreenPos();
        elseTops[node.Id] = lineAt.Y;
        ImGui.GetWindowDrawList().AddLine(lineAt, lineAt + new Vector2(width, 0),
            ImGui.GetColorU32(Theme.WithAlpha(IfColor, 0.45f)), 1f * scale);
        ImGui.Dummy(new Vector2(0, 2f * scale));

        var rowStart = ImGui.GetCursorScreenPos();
        ImGui.AlignTextToFramePadding();
        using (ImRaii.PushFont(UiBuilder.IconFont))
            ImGui.TextColored(IfColor, FontAwesomeIcon.LevelDownAlt.ToIconString());
        ImGui.SameLine();
        ImGui.TextColored(IfColor, "Else");
        ImGui.SameLine();
        ImGui.TextDisabled("· runs when the condition is false");

        var w = 96f * scale;
        ImGui.SameLine();
        ImGui.SetCursorScreenPos(new Vector2(Math.Max(ImGui.GetCursorScreenPos().X, rowStart.X + width - w), rowStart.Y));
        var empty = node.ElseChildren.Count == 0;
        using (ImRaii.Disabled(!empty && !ImGui.GetIO().KeyCtrl))
        {
            if (ImGui.Button("Remove Else", new Vector2(w, 0)))
                Queue(() =>
                {
                    node.HasElse = false;
                    node.ElseChildren.Clear();
                });
        }
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(empty ? "Take the Else away." : "Hold Ctrl and click to take the Else away, with everything in it.");

        using (ImRaii.PushId("else"))
            DrawChildren(node.ElseChildren, node, width);
    }

    /// <summary>
    /// The line at the bottom of a loop that says how long it goes on: "Repeat [3] times", or
    /// "While [Gil] [&lt;] [100,000]" (with an item picker under it for Item Count).
    /// </summary>
    private void DrawLoopFooter(SequenceNode node, float width)
    {
        var scale = ImGuiHelpers.GlobalScale;
        var right = ImGui.GetCursorScreenPos().X + width;

        ImGui.AlignTextToFramePadding();
        if (node.Loop == LoopKind.Times)
        {
            ImGui.TextColored(LoopColor, "Repeat");
            ImGui.SameLine();
            ImGui.SetNextItemWidth(110f * scale);
            var count = node.Count;
            if (ImGui.InputInt("##loopCount", ref count, 1, 10))
            {
                node.Count = Math.Clamp(count, 1, 9999);
                plugin.SaveConfigSoon();
            }
            ImGui.SameLine();
            ImGui.TextDisabled("times");
            return;
        }

        ImGui.TextColored(ColorOf(node.Loop), node.Loop == LoopKind.If ? "If" : "While");

        var metricW = 126f * scale;
        NextOnRow(metricW, right);
        ImGui.SetNextItemWidth(metricW);
        using (var combo = ImRaii.Combo("##metric", ConditionText.Name(node.Metric)))
        {
            if (combo)
            {
                foreach (var m in Enum.GetValues<WhileMetric>())
                {
                    if (!ImGui.Selectable(ConditionText.Name(m), node.Metric == m) || node.Metric == m) continue;
                    if (m == WhileMetric.Scrips || node.Metric == WhileMetric.Scrips)
                    {
                        // An item and a scrip aren't interchangeable: start the new choice empty (Scrips picks the first).
                        node.ItemId = 0;
                        node.ItemName = null;
                    }
                    if (node.Metric == WhileMetric.GatherableNow)
                    {
                        node.Parameter = null;
                        node.ParameterLabel = null;
                        node.Comparison = Comparison.Less;
                    }
                    node.Metric = m;
                    node.Value = m switch { WhileMetric.Gil => 100_000, WhileMetric.CompanySeals => 10_000, WhileMetric.Scrips => 3_000, WhileMetric.GatherableNow => 0, WhileMetric.Ventures => 100, _ => 100 };
                    // "Anything on the list can be gathered now": more than none.
                    if (m == WhileMetric.GatherableNow) node.Comparison = Comparison.Greater;
                    if (m == WhileMetric.Scrips && ScripChoices().FirstOrDefault() is { Id: > 0 } first)
                    {
                        node.ItemId = first.Id;
                        node.ItemName = first.Name;
                    }
                    plugin.SaveConfig();
                }
            }
        }

        var opW = 56f * scale;
        NextOnRow(opW, right);
        ImGui.SetNextItemWidth(opW);
        using (var combo = ImRaii.Combo("##comparison", ConditionText.Symbol(node.Comparison)))
        {
            if (combo)
            {
                foreach (var c in Enum.GetValues<Comparison>())
                {
                    if (!ImGui.Selectable(ConditionText.Symbol(c), node.Comparison == c)) continue;
                    node.Comparison = c;
                    plugin.SaveConfig();
                }
            }
        }

        // +/- steps that make sense for the amount.
        var (step, stepFast) = node.Metric switch
        {
            WhileMetric.Gil => (1_000, 100_000),
            WhileMetric.CompanySeals => (100, 1_000),
            WhileMetric.Scrips => (50, 500),
            WhileMetric.GatherableNow => (1, 5),
            WhileMetric.Ventures => (10, 100),
            _ => (1, 10),
        };
        var valueW = 140f * scale;
        NextOnRow(valueW, right);
        ImGui.SetNextItemWidth(valueW);
        var value = node.Value;
        if (ImGui.InputInt("##value", ref value, step, stepFast))
        {
            node.Value = Math.Clamp(value, 0, 999_999_999);
            plugin.SaveConfigSoon();
        }

        if (node.Metric == WhileMetric.ItemCount)
            ItemPicker(node, width);
        if (node.Metric == WhileMetric.Scrips)
            ScripPicker(node, right);
        if (node.Metric == WhileMetric.GatherableNow)
        {
            GatherListPicker(node, width);
            ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + width);
            ImGui.TextDisabled("Items still needed on the list that can be gathered right now; timed nodes and fish that are down don't count.");
            ImGui.PopTextWrapPos();
            if (plugin.Dependencies.NotLoaded(["GatherBuddyReborn"]) is { Count: > 0 } missing)
                ImGui.TextColored(Theme.Orange, $"{Core.Dependencies.PluginDependency.MissingText(missing)} (Plugins tab)");
        }
    }

    private List<(uint Id, string Name)>? scripChoices;

    /// <summary>
    /// The scrips collectables are traded for now (purple and orange, crafters' and gatherers'), from game data.
    /// The game turns its currency numbers into the scrip items once a character is logged in.
    /// </summary>
    private List<(uint Id, string Name)> ScripChoices()
    {
        if (scripChoices != null) return scripChoices;
        var currencies = Plugin.DataManager.GetExcelSheet<Lumina.Excel.Sheets.CollectablesShopRewardScrip>()
            .Select(r => (byte)r.Currency).Where(c => c != 0).Distinct().OrderBy(c => c).ToList();
        var items = currencies.Select(Automator.Core.Buying.Currencies.ScripItem).ToList();
        var result = items.Where(i => i != 0).Distinct().Select(i => (i, plugin.Items.NameOf(i))).ToList();
        // Kept once every scrip's item is known (two currencies can share one); until then, tried again next time.
        if (result.Count > 0 && items.All(i => i != 0)) scripChoices = result;
        return result;
    }

    private void ScripPicker(SequenceNode node, float right)
    {
        var w = 200f * ImGuiHelpers.GlobalScale;
        NextOnRow(w, right);
        ImGui.SetNextItemWidth(w);
        using var combo = ImRaii.Combo("##scrip", node.ItemId == 0 ? "Pick a scrip" : node.ItemName ?? plugin.Items.NameOf(node.ItemId));
        if (!combo) return;
        var choices = ScripChoices();
        if (choices.Count == 0) ImGui.TextDisabled("Log in to list the scrips");
        foreach (var (id, name) in choices)
        {
            if (!ImGui.Selectable(name, node.ItemId == id) || node.ItemId == id) continue;
            node.ItemId = id;
            node.ItemName = name;
            plugin.SaveConfig();
        }
    }

    /// <summary>SameLine, or a new line when an item <paramref name="w"/> wide wouldn't fit before <paramref name="right"/>.</summary>
    private static void NextOnRow(float w, float right)
    {
        ImGui.SameLine();
        if (ImGui.GetCursorScreenPos().X + w > right)
            ImGui.NewLine();
    }

    /// <summary>Searchable list of every item in the game, for Item Count.</summary>
    private void ItemPicker(SequenceNode node, float width)
    {
        if (!UI.ItemPicker.Draw("##item", plugin.Items, node.ItemId, node.ItemName, width, out var item)) return;
        node.ItemId = item.Id;
        node.ItemName = item.Name;
        plugin.SaveConfig();
    }

    // ---------------------------------------------------------------- steps

    private void DrawStep(List<SequenceNode> list, int index, SequenceNode node, float width)
    {
        var def = StepCatalog.Get(node.StepType);
        Frame(node.Id, width, StepColor, inner =>
        {
            if (def == null)
            {
                Header(list, index, node, inner, FontAwesomeIcon.QuestionCircle, Theme.Danger, $"Unknown step \"{node.StepType}\"", null);
                return;
            }

            Header(list, index, node, inner, def.Icon, def.Color, def.Name, null);
            switch (def.Parameter)
            {
                case StepParameter.GatherList:
                    GatherListPicker(node, inner);
                    break;
                case StepParameter.CraftList:
                    CraftListPicker(node, inner);
                    break;
                case StepParameter.SellList:
                    OwnListPicker(node, inner, plugin.SellLists, "Sell");
                    break;
                case StepParameter.Sequence:
                    SequencePicker(node, inner);
                    break;
                case StepParameter.SndMacro:
                    SndMacroPicker(node, inner);
                    break;
                case StepParameter.Seconds:
                    WaitPicker(node);
                    break;
                case StepParameter.WorkshopProject:
                    WorkshopProjectPicker(node, inner);
                    break;
                case StepParameter.BuyList:
                    if (node.StepType != "buy")
                    {
                        ImGui.AlignTextToFramePadding();
                        ImGui.TextDisabled("Near the scrip cap, buy from");
                    }
                    OwnListPicker(node, inner, plugin.BuyLists, "Buy");
                    break;
                default:
                    ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + inner);
                    ImGui.TextDisabled(def.Description);
                    ImGui.PopTextWrapPos();
                    break;
            }

            if (plugin.Dependencies.NotLoaded(def.RequiresPlugins) is { Count: > 0 } missing)
                ImGui.TextColored(Theme.Orange, $"{Core.Dependencies.PluginDependency.MissingText(missing)} (Plugins tab)");
        }, accentBar: def?.Color, highlight: plugin.Runner.CurrentStep == node.Id);
    }

    /// <summary>Wait [N −+] seconds, with the length spelled out when it's over a minute.</summary>
    private void WaitPicker(SequenceNode node)
    {
        var seconds = WaitStepRun.SecondsOf(node);
        ImGui.AlignTextToFramePadding();
        ImGui.TextDisabled("Wait");
        ImGui.SameLine();
        ImGui.SetNextItemWidth(130f * ImGuiHelpers.GlobalScale);
        if (ImGui.InputInt("##waitSeconds", ref seconds, 5, 60))
        {
            node.Parameter = System.Math.Clamp(seconds, 1, 86_400).ToString();
            plugin.SaveConfigSoon();
        }
        ImGui.SameLine();
        ImGui.TextDisabled(seconds >= 60 ? $"seconds ({WaitStepRun.Describe(WaitStepRun.SecondsOf(node))})" : "seconds");
    }

    /// <summary>
    /// A SomethingNeedDoing macro for Run SomethingNeedDoing Script, kept by id so a rename follows it while the game
    /// runs, and by name so it's found again after a restart (SND gives macros new ids each time it loads).
    /// </summary>
    private void SndMacroPicker(SequenceNode node, float width)
    {
        var macros = plugin.Snd.Macros;
        var current = node.Parameter is { } id ? plugin.Snd.Find(id, node.ParameterLabel) : null;
        ImGui.SetNextItemWidth(width);
        using (var combo = ImRaii.Combo("##sndMacro", current?.Label ?? node.ParameterLabel ?? "Choose a macro..."))
        {
            if (combo)
            {
                if (macros.Count == 0) ImGui.TextDisabled("SomethingNeedDoing has no macros.");
                foreach (var m in macros)
                {
                    if (ImGui.Selectable($"{m.Label}##{m.Id}", current?.Id == m.Id))
                    {
                        node.Parameter = m.Id;
                        node.ParameterLabel = m.Name;
                        plugin.SaveConfig();
                    }
                    if (m.Description.Length > 0 && ImGui.IsItemHovered())
                        ImGui.SetTooltip(m.Description);
                }
            }
        }
        if (current != null && current.Name != node.ParameterLabel)
        {
            node.ParameterLabel = current.Name; // renamed in SND
            plugin.SaveConfig();
        }
        if (node.Parameter != null && current == null && macros.Count > 0)
            ImGui.TextColored(Theme.Orange, "That macro isn't in SomethingNeedDoing any more.");
        else
        {
            ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + width);
            ImGui.TextDisabled("Waits for the macro to end: it needs its own way to finish.");
            ImGui.PopTextWrapPos();
        }
    }

    private string projectFilter = "";

    /// <summary>
    /// A company crafting project for Start Workshop Project: searchable, grouped by project type (Airship Hull,
    /// Submersible Bow...) and shown as the finished item's name. Kept by CompanyCraftSequence row id.
    /// </summary>
    private void WorkshopProjectPicker(SequenceNode node, float width)
    {
        var projects = plugin.WorkshopProjects.All;
        var current = plugin.WorkshopProjects.Get(node.Parameter);
        ImGui.SetNextItemWidth(width);
        using (var combo = ImRaii.Combo("##workshopProject", current?.Name ?? node.ParameterLabel ?? "Choose a project...", ImGuiComboFlags.HeightLarge))
        {
            if (combo)
            {
                if (ImGui.IsWindowAppearing())
                {
                    projectFilter = "";
                    ImGui.SetKeyboardFocusHere();
                }
                ImGui.SetNextItemWidth(-1);
                ImGui.InputTextWithHint("##projectFilter", "Search projects or types...", ref projectFilter, 64);
                var words = projectFilter.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                var shown = 0;
                string? lastType = null;
                foreach (var p in projects)
                {
                    if (!words.All(w => p.Name.Contains(w, StringComparison.OrdinalIgnoreCase) || p.TypeName.Contains(w, StringComparison.OrdinalIgnoreCase)))
                        continue;
                    if (p.TypeName != lastType)
                    {
                        lastType = p.TypeName;
                        ImGui.TextColored(Theme.Accent, p.TypeName.Length > 0 ? p.TypeName : "Other");
                    }
                    shown++;
                    if (!ImGui.Selectable($"  {p.Name}##{p.Id}", current?.Id == p.Id)) continue;
                    node.Parameter = p.Id.ToString();
                    node.ParameterLabel = p.Name;
                    plugin.SaveConfig();
                }
                if (projects.Count == 0) ImGui.TextDisabled("The game's project list couldn't be read (see /xllog).");
                else if (shown == 0) ImGui.TextDisabled("No projects match.");
            }
        }
        if (node.Parameter != null && current == null && projects.Count > 0)
            ImGui.TextColored(Theme.Orange, "That project isn't in the game data any more.");
        else
        {
            if (current != null && node.ParameterLabel != current.Name)
            {
                node.ParameterLabel = current.Name;
                plugin.SaveConfig();
            }
            ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + width);
            ImGui.TextDisabled(current == null
                ? "Starts it at the fabrication station; a project already running is never touched."
                : $"{current.TypeName}. Needs its draft registered; a project already running is never touched.");
            ImGui.PopTextWrapPos();
        }
    }

    /// <summary>A saved sequence for Run Sequence to load and run.</summary>
    private void SequencePicker(SequenceNode node, float width)
    {
        var names = plugin.Sequences.Names;
        ImGui.SetNextItemWidth(width);
        using (var combo = ImRaii.Combo("##sequence", node.Parameter ?? "Choose a sequence..."))
        {
            if (combo)
            {
                if (names.Count == 0) ImGui.TextDisabled("No saved sequences yet: Save one first.");
                foreach (var n in names)
                {
                    var self = n == plugin.Configuration.SequenceName;
                    if (ImGui.Selectable(self ? $"{n} (this one: start it over)##{n}" : n, node.Parameter == n))
                    {
                        node.Parameter = n;
                        node.ParameterLabel = n;
                        plugin.SaveConfig();
                    }
                }
            }
        }
        if (node.Parameter != null && !plugin.Sequences.Names.Contains(node.Parameter, StringComparer.OrdinalIgnoreCase))
            ImGui.TextColored(Theme.Orange, "That sequence isn't saved any more.");
        else
        {
            ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + width);
            ImGui.TextDisabled("Loads it and runs it from the top, in place of this sequence.");
            ImGui.PopTextWrapPos();
        }
    }

    private void GatherListPicker(SequenceNode node, float width)
    {
        var source = plugin.GatherLists;
        var lists = source.Lists;
        ImGui.SetNextItemWidth(width);
        using (var combo = ImRaii.Combo("##gatherList", node.Parameter ?? "Choose a gather list..."))
        {
            if (combo)
            {
                if (lists.Count == 0)
                    ImGui.TextDisabled(source.Problem ?? "GatherBuddy Reborn has no gather lists.");
                foreach (var l in lists)
                {
                    var label = l.Folder.Length > 0 ? $"{l.Folder}/{l.Name}" : l.Name;
                    if (ImGui.Selectable($"{label}##{l.Order}", node.Parameter == l.Name))
                    {
                        node.Parameter = l.Name;
                        node.ParameterLabel = l.Name;
                        plugin.SaveConfig();
                    }
                    if (l.Description.Length > 0 && ImGui.IsItemHovered())
                        ImGui.SetTooltip(l.Description);
                }
            }
        }
        if (source.Problem is { } problem)
        {
            ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + width);
            ImGui.TextColored(Theme.Orange, problem);
            ImGui.PopTextWrapPos();
        }
        else if (node.Parameter != null && lists.Count > 0 && lists.All(l => l.Name != node.Parameter))
            ImGui.TextColored(Theme.Orange, "That list isn't in GatherBuddy Reborn any more.");
    }

    private void CraftListPicker(SequenceNode node, float width)
    {
        var artisan = plugin.Artisan;
        var lists = artisan.Lists;
        var current = int.TryParse(node.Parameter, out var id) ? artisan.AllLists.FirstOrDefault(l => l.Id == id) : null;
        var preview = current?.Name ?? node.ParameterLabel ?? "Choose a crafting list...";
        ImGui.SetNextItemWidth(width);
        using (var combo = ImRaii.Combo("##craftList", preview))
        {
            if (combo)
            {
                if (lists.Count == 0)
                    ImGui.TextDisabled(artisan.Problem ?? "Artisan has no crafting lists.");
                foreach (var l in lists)
                {
                    if (ImGui.Selectable($"{l.Name}##{l.Id}", current?.Id == l.Id))
                    {
                        node.Parameter = l.Id.ToString();
                        node.ParameterLabel = l.Name;
                        plugin.SaveConfig();
                    }
                }
            }
        }
        if (node.Parameter != null && current == null && artisan.AllLists.Count > 0)
            ImGui.TextColored(Theme.Orange, "That list isn't in Artisan any more.");
    }

    /// <summary>
    /// A Sell or Buy list for the step: one of Automator's own lists, or none for whichever the tab is on when the
    /// step runs.
    /// </summary>
    private void OwnListPicker<T>(SequenceNode node, float width, ListBook<T> book, string kind) where T : class, INamedList
    {
        var current = book.For(node.Parameter);
        var preview = node.Parameter == null
            ? $"The {kind} tab's list ({book.Active.Name})"
            : current?.Name ?? $"{node.ParameterLabel} (deleted)";
        ImGui.SetNextItemWidth(width);
        using (var combo = ImRaii.Combo($"##{kind}List", preview))
        {
            if (combo)
            {
                if (ImGui.Selectable($"The {kind} tab's list ({book.Active.Name})##tab", node.Parameter == null))
                {
                    node.Parameter = null;
                    node.ParameterLabel = null;
                    plugin.SaveConfig();
                }
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip($"Whichever list the {kind} tab is on when the step runs.");
                ImGui.Separator();
                foreach (var l in book.All)
                {
                    var n = l.ItemCount();
                    if (!ImGui.Selectable($"{l.Name}  ({n} item{(n == 1 ? "" : "s")})##{l.Id}", node.Parameter == l.Id.ToString())) continue;
                    node.Parameter = l.Id.ToString();
                    node.ParameterLabel = l.Name;
                    plugin.SaveConfig();
                }
            }
        }
        if (node.Parameter != null && current == null)
            ImGui.TextColored(Theme.Orange, $"That {kind} list was deleted.");
        else if (current != null && node.Parameter != null && node.ParameterLabel != current.Name)
        {
            node.ParameterLabel = current.Name; // renamed on its tab
            plugin.SaveConfig();
        }
    }

    // ---------------------------------------------------------------- shared pieces

    /// <summary>
    /// A block's top row: a drag handle (icon and title) filling the row, then duplicate and delete buttons.
    /// </summary>
    private void Header(List<SequenceNode> list, int index, SequenceNode node, float width,
        FontAwesomeIcon icon, Vector4 iconColor, string title, string? badge)
    {
        var style = ImGui.GetStyle();
        var rowH = ImGui.GetFrameHeight();
        var gap = 4f * ImGuiHelpers.GlobalScale;
        var buttonsW = 2 * rowH + gap;
        var handleW = Math.Max(rowH, width - buttonsW - gap);
        var pos = ImGui.GetCursorScreenPos();

        ImGui.InvisibleButton("##handle", new Vector2(handleW, rowH));
        var hovered = ImGui.IsItemHovered();
        if (hovered) ImGui.SetMouseCursor(ImGuiMouseCursor.ResizeAll);
        if (hovered && !ImGui.IsMouseDown(ImGuiMouseButton.Left))
            ImGui.SetTooltip("Drag to move");
        BlockDrag.Source(new DragItem(title, icon, Existing: node.Id));

        var dl = ImGui.GetWindowDrawList();
        if (hovered)
            dl.AddRectFilled(pos, pos + new Vector2(handleW, rowH), ImGui.GetColorU32(new Vector4(1, 1, 1, 0.04f)), 4f);
        var textY = pos.Y + (rowH - ImGui.GetTextLineHeight()) / 2f;
        var x = pos.X + 4f * ImGuiHelpers.GlobalScale;
        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            dl.AddText(new Vector2(x, textY), ImGui.GetColorU32(Theme.TextDim), FontAwesomeIcon.GripVertical.ToIconString());
            x += ImGui.CalcTextSize(FontAwesomeIcon.GripVertical.ToIconString()).X + 8f * ImGuiHelpers.GlobalScale;
            dl.AddText(new Vector2(x, textY), ImGui.GetColorU32(iconColor), icon.ToIconString());
            x += ImGui.CalcTextSize(icon.ToIconString()).X + 7f * ImGuiHelpers.GlobalScale;
        }
        dl.AddText(new Vector2(x, textY), ImGui.GetColorU32(Theme.Text), title);
        if (badge != null)
        {
            x += ImGui.CalcTextSize(title).X + 7f * ImGuiHelpers.GlobalScale;
            badge = Widgets.Ellipsize(badge, pos.X + handleW - x - 4f * ImGuiHelpers.GlobalScale);
            dl.AddText(new Vector2(x, textY), ImGui.GetColorU32(Theme.TextDim), badge);
        }

        // Duplicate and remove: square buttons the height of the row, flush with the block's right edge.
        var buttonsX = pos.X + width - buttonsW;
        ImGui.SameLine();
        ImGui.SetCursorScreenPos(new Vector2(buttonsX, pos.Y));
        if (SquareIconButton("##dup", FontAwesomeIcon.Clone, rowH, Theme.Text))
            Queue(() =>
            {
                if (Sequence.Locate(node.Id) is var (l, i)) l.Insert(i + 1, node.Clone());
            });
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Duplicate");
        ImGui.SameLine();
        ImGui.SetCursorScreenPos(new Vector2(buttonsX + rowH + gap, pos.Y));
        if (SquareIconButton("##del", FontAwesomeIcon.Times, rowH, Theme.Danger))
            Queue(() => Sequence.Remove(node.Id));
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(node.Kind == NodeKind.Loop && node.Inner().Any()
            ? node.Loop == LoopKind.If ? "Remove this If block and everything in it" : "Remove this loop and everything in it"
            : "Remove");
    }

    /// <summary>A size × size button with the icon centred; the icon takes <paramref name="hoverColor"/> on hover.</summary>
    private static bool SquareIconButton(string id, FontAwesomeIcon icon, float size, Vector4 hoverColor)
    {
        var pos = ImGui.GetCursorScreenPos();
        var clicked = ImGui.InvisibleButton(id, new Vector2(size, size));
        var hovered = ImGui.IsItemHovered();
        var active = ImGui.IsItemActive();
        var dl = ImGui.GetWindowDrawList();
        var bg = active ? new Vector4(1, 1, 1, 0.16f) : hovered ? new Vector4(1, 1, 1, 0.10f) : new Vector4(1, 1, 1, 0.04f);
        dl.AddRectFilled(pos, pos + new Vector2(size, size), ImGui.GetColorU32(bg), 4f * ImGuiHelpers.GlobalScale);
        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            var text = icon.ToIconString();
            var ts = ImGui.CalcTextSize(text);
            dl.AddText(pos + (new Vector2(size, size) - ts) / 2f, ImGui.GetColorU32(hovered ? hoverColor : Theme.TextDim), text);
        }
        return clicked;
    }

    /// <summary>
    /// A rounded, bordered block. The background is drawn first using the height measured last frame, so
    /// blocks nest without draw-list channel tricks.
    /// </summary>
    private void Frame(Guid id, float width, Vector4 border, Action<float> body, Vector4? accentBar = null, bool highlight = false)
    {
        var scale = ImGuiHelpers.GlobalScale;
        var pad = 7f * scale;
        var rounding = 6f * scale;
        var dl = ImGui.GetWindowDrawList();
        var start = ImGui.GetCursorScreenPos();
        var height = heights.TryGetValue(id, out var h) ? h : ImGui.GetFrameHeight() + 2 * pad;
        var max = start + new Vector2(width, height);

        dl.AddRectFilled(start, max, ImGui.GetColorU32(Theme.WithAlpha(border, 0.06f)), rounding);
        if (accentBar is { } bar)
            dl.AddRectFilled(start, new Vector2(start.X + 3f * scale, max.Y), ImGui.GetColorU32(bar), rounding, ImDrawFlags.RoundCornersLeft);
        dl.AddRect(start, max, ImGui.GetColorU32(Theme.WithAlpha(border, 0.85f)), rounding, ImDrawFlags.None, 1.5f * scale);

        ImGui.SetCursorScreenPos(start + new Vector2(pad, pad));
        ImGui.BeginGroup();
        body(width - 2 * pad);
        ImGui.EndGroup();

        var end = ImGui.GetItemRectMax().Y + pad;
        heights[id] = end - start.Y;
        if (highlight)
        {
            // The step running now: a bright outline, not dimmed by the editor being locked.
            var grow = new Vector2(2f * scale);
            dl.AddRect(start - grow, new Vector2(start.X + width, end) + grow,
                ImGui.ColorConvertFloat4ToU32(Theme.Accent), rounding + 2f * scale, ImDrawFlags.None, 2.5f * scale);
        }
        ImGui.SetCursorScreenPos(new Vector2(start.X, end));
        ImGui.Dummy(new Vector2(width, 0));
    }

    /// <summary>A drop slot between blocks. Thin normally, taller while something is being dragged.</summary>
    private void Gap(List<SequenceNode> list, int index, SequenceNode? owner, float width)
    {
        var scale = ImGuiHelpers.GlobalScale;
        var height = (BlockDrag.Active ? 14f : 3f) * scale;
        var pos = ImGui.GetCursorScreenPos();
        ImGui.InvisibleButton($"##gap{index}", new Vector2(width, height));
        if (BlockDrag.Target(item => CanDrop(item, owner), out var hovering) is { } item)
            Queue(() => Insert(item, list, index));
        if (hovering)
        {
            var y = pos.Y + height / 2f;
            ImGui.GetWindowDrawList().AddLine(new Vector2(pos.X, y), new Vector2(pos.X + width, y), ImGui.GetColorU32(Theme.Accent), 3f * scale);
        }
    }

    /// <summary>
    /// The whole block takes drops too, not just the gaps around it. On a step: before it over its top half,
    /// after it over its bottom half. On a loop: before it over its header row, otherwise into it, at the end.
    /// Blocks inside the loop and the gaps between them are smaller targets, so they win where they are.
    /// </summary>
    private void BlockTarget(List<SequenceNode> list, int index, SequenceNode node, SequenceNode? owner, Vector2 top, float width)
    {
        if (!BlockDrag.Active) return;
        var scale = ImGuiHelpers.GlobalScale;
        var bottom = ImGui.GetCursorScreenPos().Y;
        var mouse = ImGui.GetMousePos().Y;
        var loop = node.Kind == NodeKind.Loop;
        var headerEnd = top.Y + ImGui.GetFrameHeight() + 2 * 7f * scale;
        var into = loop && mouse > headerEnd;
        var intoElse = into && node.HasElse && elseTops.TryGetValue(node.Id, out var elseTop) && mouse > elseTop;
        var before = loop ? !into : mouse < (top.Y + bottom) / 2f;

        var dropped = BlockDrag.TargetRect(top, new Vector2(top.X + width, bottom), ImGui.GetID("##blockDrop"),
            item => into ? CanDrop(item, node) : CanDrop(item, owner), out var hovering);
        if (dropped != null)
        {
            if (into)
            {
                var target = intoElse ? node.ElseChildren : node.Children;
                Queue(() => Insert(dropped, target, target.Count));
            }
            else Queue(() => Insert(dropped, list, before ? index : index + 1));
        }
        if (!hovering) return;

        var dl = ImGui.GetWindowDrawList();
        var accent = ImGui.GetColorU32(Theme.Accent);
        if (into)
        {
            var grow = new Vector2(2f * scale);
            dl.AddRect(top - grow, new Vector2(top.X + width, bottom) + grow, accent, 8f * scale, ImDrawFlags.None, 2f * scale);
            // The whole loop outlined: it goes in, at the end. (No tooltip: the drag preview is one already.)
        }
        else
        {
            var y = before ? top.Y - 2f * scale : bottom + 2f * scale;
            dl.AddLine(new Vector2(top.X, y), new Vector2(top.X + width, y), accent, 3f * scale);
        }
    }

    /// <summary>The drop area shown in an empty loop or an empty sequence.</summary>
    private void EmptyArea(List<SequenceNode> list, SequenceNode? owner, float width)
    {
        var scale = ImGuiHelpers.GlobalScale;
        var text = owner == null
            ? "Drag a block from the left or an action from the right"
            : "Drop steps or loops here";
        var height = (owner == null ? 70f : 34f) * scale;
        var pos = ImGui.GetCursorScreenPos();
        ImGui.InvisibleButton("##empty", new Vector2(width, height));
        var dropped = BlockDrag.Target(item => CanDrop(item, owner), out var hovering);
        if (dropped != null)
            Queue(() => Insert(dropped, list, 0));

        var dl = ImGui.GetWindowDrawList();
        var color = hovering ? Theme.Accent : Theme.WithAlpha(Theme.TextDim, 0.5f);
        dl.AddRect(pos, pos + new Vector2(width, height), ImGui.GetColorU32(color), 5f * scale, ImDrawFlags.None, (hovering ? 2f : 1f) * scale);
        var size = ImGui.CalcTextSize(text);
        if (size.X > width - 8 * scale) text = Widgets.Ellipsize(text, width - 8 * scale);
        size = ImGui.CalcTextSize(text);
        dl.AddText(pos + new Vector2((width - size.X) / 2f, (height - size.Y) / 2f), ImGui.GetColorU32(hovering ? Theme.Accent : Theme.TextDim), text);
    }

    /// <summary>A block can't be dropped into itself or anything inside it.</summary>
    private bool CanDrop(DragItem item, SequenceNode? owner)
    {
        if (item.Existing is not { } moving || owner == null) return true;
        if (Sequence.Locate(moving) is not var (list, index)) return false;
        return !list[index].Contains(owner.Id);
    }

    private void Insert(DragItem item, List<SequenceNode> list, int index)
    {
        SequenceNode? node = null;
        if (item.NewLoop is { } kind) node = SequenceNode.NewLoop(kind);
        else if (item.NewStep is { } step)
        {
            node = SequenceNode.NewStep(step);
            if (step == "wait") node.Parameter = WaitStepRun.DefaultSeconds.ToString();
            // A new Sell or Buy block starts on the list its tab is on now, so switching that tab later doesn't change it.
            INamedList? start = StepCatalog.Get(step)?.Parameter switch
            {
                StepParameter.SellList => plugin.SellLists.Active,
                StepParameter.BuyList => plugin.BuyLists.Active,
                _ => null,
            };
            if (start != null)
            {
                node.Parameter = start.Id.ToString();
                node.ParameterLabel = start.Name;
            }
        }
        else if (item.Existing is { } id && Sequence.Locate(id) is var (from, fromIndex))
        {
            node = from[fromIndex];
            from.RemoveAt(fromIndex);
            if (ReferenceEquals(from, list) && fromIndex < index) index--;
        }
        if (node == null) return;
        list.Insert(Math.Clamp(index, 0, list.Count), node);
    }

    private void Queue(Action change) => pending ??= change;

}

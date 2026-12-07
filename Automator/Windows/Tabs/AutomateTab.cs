using Automator.Core.Dependencies;
using System;
using System.Linq;
using System.Numerics;
using Automator.Core.Sequencing;
using Automator.UI;
using Automator.Windows.Automate;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;

namespace Automator.Windows.Tabs;

/// <summary>
/// Build a sequence: loop types on the left, the sequence in the middle, automations on the right.
/// Drag from either side into the sequence; drag a block back onto the automations to remove it.
/// A toolbar on top saves and loads sequences.
/// </summary>
public sealed class AutomateTab : ITab
{
    private const string ConfirmPopup = "Unsaved changes##automatorConfirm";
    private const string NamePopup = "Save sequence##automatorName";

    private static readonly (LoopKind Kind, FontAwesomeIcon Icon, string Caption, string Name, string Tooltip)[] LoopTypes =
    [
        (LoopKind.Times, SequenceEditor.RepeatIcon, "repeat", "Repeat",
            "Repeat what's inside a number of times.\nDrag into the sequence, or click to add it at the end."),
        (LoopKind.While, SequenceEditor.WhileIcon, "while", "While",
            "Repeat what's inside while a condition holds: gil, company seals, scrips, an item count\nor what's gatherable now on a gather list, compared with a value. Checked before each pass.\nDrag into the sequence, or click to add it at the end."),
        (LoopKind.If, SequenceEditor.IfIcon, "if", "If",
            "Run what's inside once, if a condition holds when the sequence gets to it (gil, company\nseals, scrips, an item count or what's gatherable now, compared with a value); otherwise skip it,\nor run its Else (\"+ Else\" adds blocks that run instead). Not a loop.\nDrag into the sequence, or click to add it at the end."),
    ];

    private readonly Plugin plugin;
    private readonly SequenceEditor editor;

    // Confirmation for a change that would lose unsaved work.
    private string? confirmText;
    private Action? confirmAction;

    // Name prompt for Save (first time) and Save As.
    private bool namePromptRequested;
    private string nameInput = "";

    public AutomateTab(Plugin plugin)
    {
        this.plugin = plugin;
        editor = new SequenceEditor(plugin);
    }

    public string Title => "Automate";

    private Configuration Config => plugin.Configuration;
    private SequenceLibrary Library => plugin.Sequences;

    /// <summary>True when the sequence differs from what was last saved or loaded.</summary>
    private bool Dirty => plugin.SequenceDirty;

    public void Draw()
    {
        BlockDrag.BeginFrame();
        var running = plugin.Controller.IsActive;
        using (ImRaii.Disabled(running))
            DrawToolbar();
        if (running)
        {
            using (ImRaii.PushFont(UiBuilder.IconFont))
                ImGui.TextColored(Theme.Accent, FontAwesomeIcon.Play.ToIconString());
            ImGui.SameLine();
            ImGui.TextColored(Theme.Accent, "Running. Stop to change the sequence.");
        }
        ImGui.Spacing();
        using (ImRaii.Disabled(running))
            DrawColumns();
        DrawConfirmPopup();
        DrawNamePopup();
    }

    // ---------------------------------------------------------------- toolbar

    private void DrawToolbar()
    {
        var scale = ImGuiHelpers.GlobalScale;
        var dirty = Dirty;
        var name = Config.SequenceName;

        ImGui.AlignTextToFramePadding();
        ImGui.TextDisabled("Sequence");
        ImGui.SameLine();

        // Saved sequences.
        ImGui.SetNextItemWidth(Math.Clamp(ImGui.GetContentRegionAvail().X * 0.35f, 140f * scale, 280f * scale));
        using (var combo = ImRaii.Combo("##sequences", name ?? "New sequence (not saved)"))
        {
            if (combo)
            {
                var names = Library.Names;
                if (names.Count == 0)
                    ImGui.TextDisabled("Nothing saved yet.");
                foreach (var n in names)
                {
                    if (!ImGui.Selectable(n, n == name) || n == name && !dirty) continue;
                    var target = n;
                    Guard($"Load \"{target}\"? Your unsaved changes{Describe()} will be lost.", () => Load(target));
                }
            }
        }

        ImGui.SameLine();
        if (Widgets.IconLabelButton(FontAwesomeIcon.File, "New##seqNew", new Vector2(70f * scale, 0)))
            Guard($"Start a new sequence? Your unsaved changes{Describe()} will be lost.", NewSequence);
        Tip("Start an empty sequence.");

        ImGui.SameLine();
        using (ImRaii.Disabled(name != null && !dirty))
        {
            if (Widgets.IconLabelButton(FontAwesomeIcon.Save, "Save##seqSave", new Vector2(70f * scale, 0), dirty ? ButtonKind.Accent : ButtonKind.Normal))
            {
                if (name == null) PromptForName("");
                else Save(name);
            }
        }
        Tip(name == null ? "Save this sequence under a name." : dirty ? $"Save the changes to \"{name}\"." : "No changes to save.");

        ImGui.SameLine();
        if (Widgets.IconLabelButton(FontAwesomeIcon.Copy, "Save As##seqSaveAs", new Vector2(90f * scale, 0)))
            PromptForName(name ?? "");
        Tip("Save under a new name.");

        ImGui.SameLine();
        if (Widgets.IconLabelButton(FontAwesomeIcon.Clone, "Duplicate##seqDup", new Vector2(100f * scale, 0)))
            PromptForName(UniqueCopyName(name ?? "New sequence"));
        Tip(name == null
            ? "Save what's on screen as a new sequence."
            : dirty
                ? $"Save what's on screen (with its unsaved changes) as a new sequence and switch to it.\n\"{name}\" keeps what was last saved."
                : $"Copy \"{name}\" to a new sequence and switch to it.");

        ImGui.SameLine();
        using (ImRaii.Disabled(name == null || !ImGui.GetIO().KeyCtrl))
        {
            if (Widgets.IconLabelButton(FontAwesomeIcon.Trash, "Delete##seqDelete", new Vector2(80f * scale, 0), ButtonKind.Danger) && name != null)
            {
                try
                {
                    Library.Delete(name);
                }
                catch (Exception ex)
                {
                    Plugin.Log.Error(ex, "Deleting sequence {Name} failed", name);
                    return;
                }
                Config.SequenceName = null;
                Config.SequenceSnapshot = null;
                plugin.SaveConfig();
                plugin.Controller.Activity.Add(Core.LogLevel.Info, $"Deleted sequence \"{name}\"");
            }
        }
        Tip(name == null ? "Only a saved sequence can be deleted." : $"Hold Ctrl and click to delete the saved \"{name}\".\nWhat's on screen stays, as a new unsaved sequence.");

        if (dirty)
        {
            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            using (ImRaii.PushFont(UiBuilder.IconFont))
                ImGui.TextColored(Theme.Orange, FontAwesomeIcon.Circle.ToIconString());
            ImGui.SameLine();
            ImGui.TextColored(Theme.Orange, "unsaved changes");
        }
    }

    /// <summary>"Name (copy)", or "Name (copy 2)"... when that's saved already.</summary>
    private string UniqueCopyName(string name)
    {
        var copy = SequenceLibrary.CleanName($"{name} (copy)");
        for (var n = 2; Library.Exists(copy); n++)
            copy = SequenceLibrary.CleanName($"{name} (copy {n})");
        return copy;
    }

    private string Describe() => Config.SequenceName is { } n ? $" to \"{n}\"" : " to the new sequence";

    /// <summary>Runs <paramref name="action"/> now, or after a confirmation when there's unsaved work.</summary>
    private void Guard(string question, Action action)
    {
        if (!Dirty)
        {
            action();
            return;
        }
        confirmText = question;
        confirmAction = action;
    }

    private void Load(string name) => plugin.LoadSequence(name);

    private void NewSequence()
    {
        Config.Sequence = new Sequence();
        Config.SequenceName = null;
        Config.SequenceSnapshot = null;
        plugin.SaveConfig();
    }

    private void Save(string name)
    {
        try
        {
            Library.Save(name, Config.Sequence);
            Config.SequenceName = SequenceLibrary.CleanName(name);
            Config.SequenceSnapshot = SequenceLibrary.Snapshot(Config.Sequence);
            plugin.SaveConfig();
            plugin.Controller.Activity.Add(Core.LogLevel.Success, $"Saved sequence \"{Config.SequenceName}\"");
        }
        catch (Exception ex)
        {
            Plugin.Log.Error(ex, "Saving sequence {Name} failed", name);
            plugin.Controller.Activity.Add(Core.LogLevel.Error, $"Couldn't save \"{name}\": {ex.Message}");
        }
    }

    private void PromptForName(string initial)
    {
        nameInput = initial;
        namePromptRequested = true;
    }

    // ---------------------------------------------------------------- columns

    private void DrawColumns()
    {
        var scale = ImGuiHelpers.GlobalScale;
        var spacing = ImGui.GetStyle().ItemSpacing.X;
        var avail = ImGui.GetContentRegionAvail();
        var loopW = 72f * scale;
        var colW = MathF.Floor((avail.X - loopW - 2 * spacing) / 2f);
        var height = Math.Max(avail.Y, 200f * scale);

        using (var loops = ImRaii.Child("##loopTypes", new Vector2(loopW, height), true))
        {
            if (loops) DrawLoopPalette();
        }

        ImGui.SameLine();
        using (var seq = ImRaii.Child("##sequence", new Vector2(colW, height), true))
        {
            if (seq) editor.Draw(ImGui.GetContentRegionAvail().X);
        }

        ImGui.SameLine();
        using (var steps = ImRaii.Child("##automations", new Vector2(0, height), true))
        {
            if (steps) DrawStepPalette();
        }
        RemoveTarget();
    }

    /// <summary>Dropping a block from the sequence onto the automations column removes it.</summary>
    private void RemoveTarget()
    {
        var min = ImGui.GetItemRectMin();
        var max = ImGui.GetItemRectMax();
        if (BlockDrag.Target(item => item.Existing != null, out var hovering) is { Existing: { } id })
            editor.Remove(id);
        if (!hovering) return;

        var dl = ImGui.GetWindowDrawList();
        var scale = ImGuiHelpers.GlobalScale;
        dl.AddRectFilled(min, max, ImGui.GetColorU32(Theme.WithAlpha(Theme.Danger, 0.12f)), 6f * scale);
        dl.AddRect(min, max, ImGui.GetColorU32(Theme.Danger), 6f * scale, ImDrawFlags.None, 2f * scale);
        const string text = "Drop here to remove";
        var size = ImGui.CalcTextSize(text);
        dl.AddText(new Vector2((min.X + max.X - size.X) / 2f, (min.Y + max.Y - size.Y) / 2f), ImGui.GetColorU32(Theme.Danger), text);
    }

    // ---------------------------------------------------------------- loop palette (left)

    private void DrawLoopPalette()
    {
        var scale = ImGuiHelpers.GlobalScale;
        var w = ImGui.GetContentRegionAvail().X;
        var dl = ImGui.GetWindowDrawList();

        foreach (var (kind, icon, caption, name, tooltip) in LoopTypes)
        {
            var size = new Vector2(w, w + 6f * scale);
            var pos = ImGui.GetCursorScreenPos();
            var clicked = ImGui.InvisibleButton($"##loop{kind}", size);
            var hovered = ImGui.IsItemHovered();
            BlockDrag.Source(new DragItem(name, icon, NewLoop: kind));
            if (clicked) editor.Append(new DragItem(name, icon, NewLoop: kind));
            if (hovered)
            {
                ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
                ImGui.SetTooltip(tooltip);
            }

            var color = SequenceEditor.ColorOf(kind);
            dl.AddRectFilled(pos, pos + size, ImGui.GetColorU32(Theme.WithAlpha(color, hovered ? 0.18f : 0.08f)), 6f * scale);
            dl.AddRect(pos, pos + size, ImGui.GetColorU32(Theme.WithAlpha(color, hovered ? 1f : 0.7f)), 6f * scale, ImDrawFlags.None, 1.5f * scale);

            Vector2 iconSize;
            using (ImRaii.PushFont(UiBuilder.IconFont))
            {
                iconSize = ImGui.CalcTextSize(icon.ToIconString());
                dl.AddText(new Vector2(pos.X + (w - iconSize.X) / 2f, pos.Y + size.Y * 0.28f), ImGui.GetColorU32(color), icon.ToIconString());
            }
            // Caption a little smaller than body text so "forever" fits the tile.
            var capFont = ImGui.GetFont();
            var capPx = ImGui.GetFontSize() * 0.85f;
            var capSize = ImGui.CalcTextSize(caption) * 0.85f;
            dl.AddText(capFont, capPx, new Vector2(pos.X + (w - capSize.X) / 2f, pos.Y + size.Y * 0.28f + iconSize.Y + 4f * scale),
                ImGui.GetColorU32(Theme.TextDim), caption);

            ImGui.Dummy(new Vector2(0, 2f * scale));
        }
    }

    // ---------------------------------------------------------------- automation palette (right)

    private void DrawStepPalette()
    {
        Widgets.SectionHeader("Actions");
        ImGui.PushTextWrapPos(0);
        ImGui.TextDisabled("Drag into the sequence, or double-click to add at the end.");
        ImGui.PopTextWrapPos();
        ImGui.Spacing();

        foreach (var group in StepCatalog.All.GroupBy(s => s.Category))
        {
            ImGui.TextDisabled(group.Key.ToUpperInvariant());
            foreach (var step in group)
                StepCard(step);
            ImGui.Spacing();
        }
    }

    private readonly System.Collections.Generic.Dictionary<string, float> cardHeights = new();

    private void StepCard(StepDefinition step)
    {
        var scale = ImGuiHelpers.GlobalScale;
        var pad = 8f * scale;
        var w = ImGui.GetContentRegionAvail().X;
        var dl = ImGui.GetWindowDrawList();
        var start = ImGui.GetCursorScreenPos();
        var h = cardHeights.TryGetValue(step.Id, out var measured) ? measured : ImGui.GetFrameHeight() * 2;
        var missing = plugin.Dependencies.NotLoaded(step.RequiresPlugins);
        var usable = missing.Count == 0;
        // A card whose plugins are missing is drawn faded and can't be added.
        using var fade = ImRaii.PushStyle(ImGuiStyleVar.Alpha, ImGui.GetStyle().Alpha * 0.45f, !usable);

        // Hover state comes from last frame's rect, since the button is submitted after the content.
        var hovered = usable && ImGui.IsMouseHoveringRect(start, start + new Vector2(w, h)) && ImGui.IsWindowHovered();
        const float fadeAlpha = 1f; // the pushed style alpha already fades an unusable card
        dl.AddRectFilled(start, start + new Vector2(w, h), ImGui.GetColorU32(Theme.WithAlpha(SequenceEditor.StepColor, (hovered ? 0.14f : 0.06f) * fadeAlpha)), 6f * scale);
        dl.AddRectFilled(start, new Vector2(start.X + 3f * scale, start.Y + h), ImGui.GetColorU32(Theme.WithAlpha(step.Color, fadeAlpha)), 6f * scale, ImDrawFlags.RoundCornersLeft);
        dl.AddRect(start, start + new Vector2(w, h), ImGui.GetColorU32(Theme.WithAlpha(SequenceEditor.StepColor, (hovered ? 1f : 0.6f) * fadeAlpha)), 6f * scale, ImDrawFlags.None, 1.5f * scale);

        ImGui.SetCursorScreenPos(start + new Vector2(pad + 3f * scale, pad));
        ImGui.BeginGroup();
        using (ImRaii.PushFont(UiBuilder.IconFont))
            ImGui.TextColored(step.Color, step.Icon.ToIconString());
        ImGui.SameLine();
        ImGui.TextUnformatted(step.Name);
        if (!usable)
        {
            ImGui.SameLine();
            ImGui.TextColored(Theme.Orange, "· missing plugin");
        }
        ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + w - 2 * pad - 3f * scale);
        ImGui.TextDisabled(step.Description);
        ImGui.PopTextWrapPos();
        ImGui.EndGroup();
        var end = ImGui.GetItemRectMax().Y + pad;
        cardHeights[step.Id] = end - start.Y;

        // The whole card is the drag handle.
        ImGui.SetCursorScreenPos(start);
        ImGui.InvisibleButton($"##card{step.Id}", new Vector2(w, end - start.Y));
        var item = new DragItem(step.Name, step.Icon, NewStep: step.Id);
        if (!usable)
        {
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip($"{PluginDependency.MissingText(missing)}\nInstall it on the Plugins tab to use this action.");
        }
        else
        {
            BlockDrag.Source(item);
        }
        if (usable && ImGui.IsItemHovered())
        {
            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            if (ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left)) editor.Append(item);
        }
        ImGui.SetCursorScreenPos(new Vector2(start.X, end + 5f * scale));
        ImGui.Dummy(Vector2.Zero);
    }

    // ---------------------------------------------------------------- popups

    private void DrawConfirmPopup()
    {
        if (confirmAction != null && !ImGui.IsPopupOpen(ConfirmPopup))
            ImGui.OpenPopup(ConfirmPopup);

        ImGui.SetNextWindowSize(new Vector2(400 * ImGuiHelpers.GlobalScale, 0));
        using var popup = ImRaii.PopupModal(ConfirmPopup, ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoMove);
        if (!popup) return;
        // Modals inherit the disabled state they were opened in; a run starting (or a plugin unloading) while one
        // is open would leave its buttons greyed out and the modal stuck.
        using var enabled = ImRaii.Enabled();

        ImGui.PushTextWrapPos(0);
        ImGui.TextUnformatted(confirmText ?? "");
        ImGui.PopTextWrapPos();
        ImGui.Spacing();

        var w = (ImGui.GetContentRegionAvail().X - ImGui.GetStyle().ItemSpacing.X) / 2f;
        if (Widgets.DangerButton("Discard changes", new Vector2(w, 0)))
        {
            var action = confirmAction;
            Close();
            // A run may have started while this was open: it's running this sequence, so leave it be.
            if (!plugin.Controller.IsActive) action?.Invoke();
        }
        ImGui.SameLine();
        if (ImGui.Button("Cancel", new Vector2(w, 0)))
            Close();

        void Close()
        {
            confirmAction = null;
            confirmText = null;
            ImGui.CloseCurrentPopup();
        }
    }

    private void DrawNamePopup()
    {
        if (namePromptRequested)
        {
            namePromptRequested = false;
            ImGui.OpenPopup(NamePopup);
        }

        ImGui.SetNextWindowSize(new Vector2(360 * ImGuiHelpers.GlobalScale, 0));
        using var popup = ImRaii.PopupModal(NamePopup, ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoMove);
        if (!popup) return;
        // Modals inherit the disabled state they were opened in; a run starting (or a plugin unloading) while one
        // is open would leave its buttons greyed out and the modal stuck.
        using var enabled = ImRaii.Enabled();

        ImGui.TextUnformatted("Name");
        ImGui.SetNextItemWidth(-1);
        if (ImGui.IsWindowAppearing()) ImGui.SetKeyboardFocusHere();
        var enter = ImGui.InputText("##seqName", ref nameInput, 60, ImGuiInputTextFlags.EnterReturnsTrue);

        var clean = SequenceLibrary.CleanName(nameInput);
        var replaces = clean.Length > 0 && clean != Config.SequenceName && Library.Exists(clean);
        if (clean.Length == 0)
            ImGui.TextDisabled("Type a name.");
        else if (replaces)
            ImGui.TextColored(Theme.Orange, $"Replaces the saved \"{clean}\".");
        ImGui.Spacing();

        var w = (ImGui.GetContentRegionAvail().X - ImGui.GetStyle().ItemSpacing.X) / 2f;
        // A run may have started (another plugin, over IPC) with this open, and may load another sequence.
        var running = plugin.Controller.IsActive;
        if (running) ImGui.TextColored(Theme.Orange, "Can't save while a run is going.");
        using (ImRaii.Disabled(clean.Length == 0 || running))
        {
            if ((Widgets.AccentButton(replaces ? "Replace" : "Save", new Vector2(w, 0)) || enter) && clean.Length > 0 && !running)
            {
                Save(clean);
                ImGui.CloseCurrentPopup();
            }
        }
        ImGui.SameLine();
        if (ImGui.Button("Cancel", new Vector2(w, 0)))
            ImGui.CloseCurrentPopup();
    }

    private static void Tip(string text)
    {
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(text);
    }
}

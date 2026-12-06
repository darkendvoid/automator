using System;
using System.Numerics;
using Automator.Core.Lists;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;

namespace Automator.UI;

/// <summary>
/// Above a Buy or Sell list: which list is in use (a picker), and New, Duplicate, Rename and Delete (Ctrl+click; not
/// while a run is going).
/// </summary>
public sealed class ListBar<T> where T : class, INamedList
{
    private enum Prompt { None, New, Duplicate, Rename }

    private readonly ListBook<T> book;
    private readonly string id;
    private readonly Action<string> info;
    private readonly Func<bool> running;
    private Prompt prompt;
    private bool promptRequested;
    private string nameInput = "";

    public ListBar(ListBook<T> book, string id, Action<string> info, Func<bool> running)
    {
        this.running = running;
        this.book = book;
        this.id = id;
        this.info = info;
    }

    private string PopupId => $"{book.Kind} name##{id}Name";

    public void Draw()
    {
        var scale = ImGuiHelpers.GlobalScale;
        var active = book.Active;

        ImGui.AlignTextToFramePadding();
        ImGui.TextDisabled(book.Kind);
        ImGui.SameLine();
        ImGui.SetNextItemWidth(Math.Clamp(ImGui.GetContentRegionAvail().X * 0.35f, 140f * scale, 280f * scale));
        Combo(book, $"##{id}Lists");

        ImGui.SameLine();
        if (Widgets.IconLabelButton(FontAwesomeIcon.File, $"New##{id}New", new Vector2(70f * scale, 0)))
            Ask(Prompt.New, book.Kind);
        Tip($"Start a new, empty {book.Kind}.");

        ImGui.SameLine();
        if (Widgets.IconLabelButton(FontAwesomeIcon.Copy, $"Duplicate##{id}Dup", new Vector2(100f * scale, 0)))
            Ask(Prompt.Duplicate, $"{active.Name} (copy)");
        Tip($"Copy \"{active.Name}\" into a new list, and switch to the copy.");

        ImGui.SameLine();
        if (Widgets.IconLabelButton(FontAwesomeIcon.Pen, $"Rename##{id}Rename", new Vector2(90f * scale, 0)))
            Ask(Prompt.Rename, active.Name);
        Tip($"Rename \"{active.Name}\".");

        ImGui.SameLine();
        var last = book.All.Count <= 1;
        // A running sequence (or one it switches to) names its lists by id: deleting one mid-run would leave its step skipped.
        var busy = running();
        using (ImRaii.Disabled(last || busy || !ImGui.GetIO().KeyCtrl))
        {
            if (Widgets.IconLabelButton(FontAwesomeIcon.Trash, $"Delete##{id}Delete", new Vector2(80f * scale, 0), ButtonKind.Danger))
            {
                var name = active.Name;
                if (book.Delete()) info($"Deleted {book.Kind} \"{name}\"");
            }
        }
        Tip(last ? $"The last {book.Kind} can't be deleted."
            : busy ? $"Lists can't be deleted while a run is going: a step may still use \"{active.Name}\"."
            : $"Hold Ctrl and click to delete \"{active.Name}\".");

        DrawPrompt();
    }

    /// <summary>The picker on its own (the Dashboard's): choosing a list makes it the one in use.</summary>
    public static void Combo(ListBook<T> book, string label)
    {
        var active = book.Active;
        using var combo = ImRaii.Combo(label, Describe(active));
        if (!combo) return;
        foreach (var l in book.All)
        {
            using var pid = ImRaii.PushId(l.Id.ToString());
            if (ImGui.Selectable(Describe(l), l.Id == active.Id)) book.Select(l.Id);
        }
    }

    private static string Describe(T list)
    {
        var n = list.ItemCount();
        return $"{list.Name}  ({n} item{(n == 1 ? "" : "s")})";
    }

    private void Ask(Prompt kind, string initial)
    {
        prompt = kind;
        nameInput = initial;
        promptRequested = true;
    }

    private void DrawPrompt()
    {
        if (promptRequested)
        {
            promptRequested = false;
            ImGui.OpenPopup(PopupId);
        }

        ImGui.SetNextWindowSize(new Vector2(360 * ImGuiHelpers.GlobalScale, 0));
        using var popup = ImRaii.PopupModal(PopupId, ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoMove);
        if (!popup) return;
        // Modals inherit the disabled state they were opened in; a run starting (or a plugin unloading) while one
        // is open would leave its buttons greyed out and the modal stuck.
        using var enabled = ImRaii.Enabled();

        ImGui.TextUnformatted(prompt switch
        {
            Prompt.New => $"Name for the new {book.Kind}",
            Prompt.Duplicate => $"Name for the copy of \"{book.Active.Name}\"",
            _ => $"New name for \"{book.Active.Name}\"",
        });
        ImGui.SetNextItemWidth(-1);
        if (ImGui.IsWindowAppearing()) ImGui.SetKeyboardFocusHere();
        var enter = ImGui.InputText($"##{id}NameInput", ref nameInput, 60, ImGuiInputTextFlags.EnterReturnsTrue);

        var name = nameInput.Trim();
        var unique = name.Length == 0 ? "" : prompt == Prompt.Rename && !book.NameTaken(name) ? name : book.UniqueName(name);
        if (name.Length == 0)
            ImGui.TextDisabled("Type a name.");
        else if (!string.Equals(unique, name, StringComparison.CurrentCulture) && (prompt != Prompt.Rename || book.NameTaken(name)))
            ImGui.TextColored(Theme.Orange, $"That name is taken; it will be \"{unique}\".");
        ImGui.Spacing();

        var w = (ImGui.GetContentRegionAvail().X - ImGui.GetStyle().ItemSpacing.X) / 2f;
        using (ImRaii.Disabled(name.Length == 0))
        {
            var ok = prompt switch { Prompt.New => "Create", Prompt.Duplicate => "Duplicate", _ => "Rename" };
            if ((Widgets.AccentButton(ok, new Vector2(w, 0)) || enter) && name.Length > 0)
            {
                var from = book.Active.Name;
                switch (prompt)
                {
                    case Prompt.New:
                        book.New(name);
                        info($"New {book.Kind} \"{book.Active.Name}\"");
                        break;
                    case Prompt.Duplicate:
                        book.Duplicate(name);
                        info($"Copied \"{from}\" to \"{book.Active.Name}\"");
                        break;
                    case Prompt.Rename:
                        book.Rename(name);
                        info($"Renamed \"{from}\" to \"{book.Active.Name}\"");
                        break;
                }
                prompt = Prompt.None;
                ImGui.CloseCurrentPopup();
            }
        }
        ImGui.SameLine();
        if (ImGui.Button("Cancel", new Vector2(w, 0)))
        {
            prompt = Prompt.None;
            ImGui.CloseCurrentPopup();
        }
    }

    private static void Tip(string text)
    {
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(text);
    }
}

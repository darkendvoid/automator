using System;
using System.Collections.Generic;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Text.ReadOnly;

namespace Automator.Core.GameData;

/// <summary>
/// Low-level helpers for driving the game's own windows (addons): finding a visible one, firing its
/// callback, clicking a button, advancing a dialogue box, and reading and picking menu entries.
/// Game thread only.
/// </summary>
public sealed unsafe class GameUi
{
    private readonly IGameGui gui;

    public GameUi(IGameGui gui) => this.gui = gui;

    /// <summary>The addon if it's loaded and shown, else null.</summary>
    public AtkUnitBase* Visible(string name)
    {
        var ptr = gui.GetAddonByName(name);
        if (ptr.IsNull || !ptr.IsVisible) return null;
        return (AtkUnitBase*)ptr.Address;
    }

    /// <summary>Shown and fully set up (safe to read and click).</summary>
    public AtkUnitBase* Ready(string name)
    {
        var addon = Visible(name);
        return addon != null && addon->IsReady ? addon : null;
    }

    public bool IsVisible(string name) => Visible(name) != null;

    /// <summary>Whether the window is up and ready to be used.</summary>
    public bool IsReady(string name) => Ready(name) != null;

    /// <summary>Fires the addon's callback with integer values, like clicking one of its options.</summary>
    public static void Fire(AtkUnitBase* addon, params int[] values)
    {
        var atk = stackalloc AtkValue[values.Length];
        for (var i = 0; i < values.Length; i++)
            atk[i] = new AtkValue { Type = AtkValueType.Int, Int = values[i] };
        addon->FireCallback((uint)values.Length, atk, true);
    }

    /// <summary>Fires a callback made of exact values (some windows want unsigned or empty ones).</summary>
    public static void Fire(AtkUnitBase* addon, ReadOnlySpan<AtkValue> values)
    {
        fixed (AtkValue* atk = values)
            addon->FireCallback((uint)values.Length, atk, true);
    }

    /// <summary>Clicks a button component of the addon by its node id, if it's enabled.</summary>
    public static bool ClickButton(AtkUnitBase* addon, uint nodeId)
    {
        var button = addon->GetComponentButtonById(nodeId);
        if (button == null || !button->IsEnabled) return false;
        var node = button->AtkComponentBase.OwnerNode;
        if (node == null) return false;
        var evt = node->AtkResNode.AtkEventManager.Event;
        if (evt == null) return false;
        // The game reads the event data (mouse button, modifiers) while handling the click: it must be a real,
        // zeroed block (a plain left click), never null. Passing null crashed the game on RetainerSell's Confirm.
        var data = new AtkEventData();
        // A mouse click on a button is a press, then the click. Some windows note their state on the press and
        // check it on the click (RetainerSell's Confirm compares the asking price with the one at press time,
        // and without the press it reports "Asking price was adjusted..." on every listing).
        if (evt->State.EventType == AtkEventType.ButtonClick)
            addon->ReceiveEvent(AtkEventType.ButtonPress, (int)evt->Param, evt, &data);
        addon->ReceiveEvent(evt->State.EventType, (int)evt->Param, evt, &data);
        return true;
    }

    /// <summary>Advances a dialogue box ("Talk"), as clicking it does.</summary>
    public static void ClickThrough(AtkUnitBase* addon)
    {
        var evt = new AtkEvent
        {
            Listener = (AtkEventListener*)addon,
            Target = &AtkStage.Instance()->AtkEventTarget,
            State = new AtkEventState { StateFlags = (AtkEventStateFlags)132 },
        };
        var data = new AtkEventData();
        addon->ReceiveEvent(AtkEventType.MouseDown, 0, &evt, &data);
        addon->ReceiveEvent(AtkEventType.MouseClick, 0, &evt, &data);
        addon->ReceiveEvent(AtkEventType.MouseUp, 0, &evt, &data);
    }

    /// <summary>The entries of a "SelectString" menu, as text.</summary>
    public static List<string> SelectStringEntries(AtkUnitBase* addon)
    {
        var menu = &((AddonSelectString*)addon)->PopupMenu.PopupMenu;
        var list = new List<string>(menu->EntryCount);
        for (var i = 0; i < menu->EntryCount; i++)
            list.Add(Text(menu->EntryNames[i].Value));
        return list;
    }

    /// <summary>The entries of a right-click "ContextMenu", as text.</summary>
    public static List<string> ContextMenuEntries(AtkUnitBase* addon)
    {
        var list = new List<string>();
        if (addon->AtkValuesCount == 0) return list;
        var count = (int)addon->AtkValues[0].UInt;
        for (var i = 0; i < count && 8 + i < addon->AtkValuesCount; i++)
        {
            var v = addon->AtkValues[8 + i];
            list.Add(v.Type is AtkValueType.String or AtkValueType.ManagedString or AtkValueType.ConstString ? Text(v.String.Value) : "");
        }
        return list;
    }

    /// <summary>The question a "SelectYesno" prompt asks (its first value).</summary>
    public static string YesNoPrompt(AtkUnitBase* addon)
    {
        if (addon->AtkValuesCount == 0) return "";
        var v = addon->AtkValues[0];
        return v.Type is AtkValueType.String or AtkValueType.ManagedString or AtkValueType.ConstString ? Text(v.String.Value) : "";
    }

    /// <summary>
    /// Same text, ignoring case, spacing and line breaks; or, for long texts, the same opening (the game can
    /// break lines or add formatting inside a prompt).
    /// </summary>
    public static bool SameText(string a, string b)
    {
        var fa = Flatten(a);
        var fb = Flatten(b);
        if (string.Equals(fa, fb, StringComparison.OrdinalIgnoreCase)) return true;
        var head = Math.Min(24, fb.Length);
        return head >= 12 && fa.StartsWith(fb[..head], StringComparison.OrdinalIgnoreCase);
    }

    private static string Flatten(string s) => string.Join(' ', s.Split((char[])[' ', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries));

    /// <summary>Index of the entry equal to <paramref name="text"/> (case and surrounding spaces ignored), or -1.</summary>
    /// <summary>
    /// The menu entry with this text, or else the first that starts with it: some entries carry a live figure
    /// after the text ("Entrust or withdraw gil. (Gil entrusted: 3,300,960)").
    /// </summary>
    public static int Find(List<string> entries, string text)
    {
        var want = text.Trim();
        var exact = entries.FindIndex(e => string.Equals(e.Trim(), want, StringComparison.OrdinalIgnoreCase));
        return exact >= 0 || want.Length == 0
            ? exact
            : entries.FindIndex(e => e.TrimStart().StartsWith(want, StringComparison.OrdinalIgnoreCase));
    }

    public static string Text(byte* s)
    {
        if (s == null) return "";
        return new ReadOnlySeStringSpan(s).ExtractText();
    }
}

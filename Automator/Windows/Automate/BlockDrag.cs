using System;
using System.Numerics;
using Automator.Core.Sequencing;
using Automator.UI;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;

namespace Automator.Windows.Automate;

/// <summary>What is being dragged: a new loop, a new step from the palette, or a block already in the sequence.</summary>
public sealed record DragItem(string Label, FontAwesomeIcon Icon, LoopKind? NewLoop = null, string? NewStep = null, Guid? Existing = null);

/// <summary>
/// Drag and drop for the Automate tab on top of ImGui's own. The ImGui payload is only a marker; what is
/// dragged lives in <see cref="Current"/>.
/// </summary>
public static class BlockDrag
{
    private const string PayloadType = "AutomatorBlock";
    private static readonly byte[] Marker = [1];

    public static DragItem? Current { get; private set; }

    /// <summary>One of ours is being dragged right now.</summary>
    public static bool Active => Current != null;

    /// <summary>Call once per frame before drawing: forgets a drag that ended without a drop.</summary>
    public static void BeginFrame()
    {
        if (ImGui.GetDragDropPayload().IsNull) Current = null;
    }

    /// <summary>Makes the last item draggable as <paramref name="item"/>.</summary>
    public static void Source(DragItem item)
    {
        if (!ImGui.BeginDragDropSource(ImGuiDragDropFlags.None)) return;
        Current = item;
        ImGui.SetDragDropPayload(PayloadType, Marker);
        using (ImRaii.PushFont(UiBuilder.IconFont))
            ImGui.TextColored(Theme.Accent, item.Icon.ToIconString());
        ImGui.SameLine();
        ImGui.TextUnformatted(item.Label);
        ImGui.EndDragDropSource();
    }

    /// <summary>
    /// A drop target over a rectangle (a whole block), not an item. Where targets overlap, ImGui hands the drop to
    /// the smallest one under the mouse, so blocks inside a loop, and the gaps between them, win over the loop.
    /// </summary>
    public static DragItem? TargetRect(Vector2 min, Vector2 max, uint id, Func<DragItem, bool> accepts, out bool hovering)
    {
        hovering = false;
        if (Current is not { } item || !ImGuiP.BeginDragDropTargetCustom(new ImRect { Min = min, Max = max }, id)) return null;
        return Accept(item, accepts, out hovering);
    }

    /// <summary>
    /// Makes the last item a drop target for items <paramref name="accepts"/> allows. <paramref name="hovering"/>
    /// is true while an acceptable item is held over it; returns the item on the frame it is dropped.
    /// </summary>
    public static DragItem? Target(Func<DragItem, bool> accepts, out bool hovering)
    {
        hovering = false;
        if (Current is not { } item || !ImGui.BeginDragDropTarget()) return null;
        return Accept(item, accepts, out hovering);
    }

    private static DragItem? Accept(DragItem item, Func<DragItem, bool> accepts, out bool hovering)
    {
        hovering = false;
        DragItem? dropped = null;
        if (accepts(item))
        {
            var payload = ImGui.AcceptDragDropPayload(PayloadType,
                ImGuiDragDropFlags.AcceptBeforeDelivery | ImGuiDragDropFlags.AcceptNoDrawDefaultRect);
            if (!payload.IsNull)
            {
                // Every target under the mouse gets the payload (a gap inside a loop, and the loop around it); Preview
                // marks the one ImGui picked, the smallest, so only that one shows where the block would go.
                hovering = payload.Preview;
                if (payload.Delivery)
                {
                    dropped = item;
                    Current = null;
                }
            }
        }
        ImGui.EndDragDropTarget();
        return dropped;
    }
}

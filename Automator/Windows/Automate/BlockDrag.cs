using System;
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
    /// Makes the last item a drop target for items <paramref name="accepts"/> allows. <paramref name="hovering"/>
    /// is true while an acceptable item is held over it; returns the item on the frame it is dropped.
    /// </summary>
    public static DragItem? Target(Func<DragItem, bool> accepts, out bool hovering)
    {
        hovering = false;
        if (Current is not { } item || !ImGui.BeginDragDropTarget()) return null;

        DragItem? dropped = null;
        if (accepts(item))
        {
            var payload = ImGui.AcceptDragDropPayload(PayloadType,
                ImGuiDragDropFlags.AcceptBeforeDelivery | ImGuiDragDropFlags.AcceptNoDrawDefaultRect);
            if (!payload.IsNull)
            {
                hovering = true;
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

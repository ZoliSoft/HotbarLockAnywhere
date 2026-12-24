using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;

namespace HotbarLockAnywhere;

// Invisible ImGui windows that receive the mouse for relocated padlocks. The game keeps
// drawing the padlock itself; these only turn clicks and drags into requests that the
// framework thread applies. Everything below Draw runs with the gate held.
public sealed unsafe partial class Plugin
{
    private const float ProxyWakeMargin = 20f;
    private const float MinDragHandleSize = 24f;
    private const float DragHandlePadding = 8f;
    private const uint IdleOutlineColor = 0xff50dca0u;
    private const uint DragOutlineColor = 0xff75e8ffu;
    private const ImGuiWindowFlags OverlayFlags = ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoMove |
        ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.NoScrollWithMouse |
        ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoNav | ImGuiWindowFlags.NoDocking;

    // The single padlock being dragged, and where the drag began. The outline follows the
    // requested position, not native snapshots, which are one framework tick behind.
    private PadlockTarget? dragTarget;
    private Vector2 dragStartMouse, dragStartOffset, dragStartPosition, dragStartScale;

    private void Draw()
    {
        lock (gate) { if (disposed) return; }
        DrawSettingsWindow();
        lock (gate)
        {
            if (!menuOpen) CancelCapture();
            SampleHotkeys();
            bool hovered = false;
            foreach (var target in targets)
            {
                DrawOverlay(target);
                hovered |= target.Hovered;
            }
            // One shared cursor: decide only after every padlock has been drawn.
            cursor.Update(hovered);
        }
    }

    private void DrawOverlay(PadlockTarget target)
    {
        var view = target.Snapshot;
        bool wasProxyActive = target.ProxyActive;
        target.Hovered = target.ProxyActive = false;
        if (disposed || faulted || config.PadlockHidden || !view.Available || GameGui.GameUiHidden) EndDrag(target);
        else if (editing) DrawDragHandle(target, view);
        else if (view.CanClick) DrawClickProxy(target, view, wasProxyActive);
    }

    private static void DrawClickProxy(PadlockTarget target, Snapshot view, bool wasActive)
    {
        // Exact intersection with the viewport: no invisible hit target at a clamped
        // position when the actual native icon is off-screen.
        var viewport = ImGuiHelpers.MainViewport;
        var min = Vector2.Max(viewport.Pos, viewport.Pos + view.Screen);
        var max = Vector2.Min(viewport.Pos + viewport.Size, viewport.Pos + view.Screen + view.Size);
        var size = max - min;
        if (size.X < 1 || size.Y < 1) return;
        // Create the window just before the mouse reaches it, because ImGui hover uses last
        // frame's windows. Keep an active press alive through release, even outside it.
        if (!wasActive && !IsMouseNear(min, max)) return;
        if (BeginOverlay(target.ClickWindowId, min, size, ImGuiWindowFlags.NoBringToFrontOnFocus))
        {
            var mouse = ImGui.GetMousePos();
            bool inside = Geometry.Contains(mouse, min, max);
            bool clicked = ImGui.InvisibleButton("###HLAToggle", size);
            target.ProxyActive = ImGui.IsItemActive();
            // Hover is the actual ImGui item, not just its screen rectangle: a
            // window covering the icon should not trigger our game cursor.
            target.Hovered = ImGui.IsItemHovered() && inside;
            if (clicked && inside && !target.ExpectedLock.HasValue)
            {
                target.ClickPoint = mouse - viewport.Pos;
                target.ClickPending = true;
            }
        }
        EndOverlay();
    }

    private void DrawDragHandle(PadlockTarget target, Snapshot view)
    {
        // Game screen coordinates are viewport-relative; ImGui's are desktop-relative.
        var viewport = ImGuiHelpers.MainViewport;
        var size = Vector2.Max(view.Size + new Vector2(DragHandlePadding), new Vector2(MinDragHandleSize));
        var position = viewport.Pos + view.Screen + (view.Size - size) / 2f;
        if (IsDragging(target)) position = RequestedDragPosition();
        else
        {
            // Do not create a ghost drag handle at a clamped off-screen position.
            if (!Geometry.Contains(position + size / 2f, viewport.Pos, viewport.Pos + viewport.Size)) return;
            if (!IsMouseNear(position, position + size)) { DrawOutline(position, size, IdleOutlineColor); return; }
        }
        if (BeginOverlay(target.DragWindowId, position, size))
        {
            ImGui.InvisibleButton("###HLADragButton", size);
            var mouse = ImGui.GetMousePos();
            bool held = ImGui.IsItemActive() && ImGui.IsMouseDown(ImGuiMouseButton.Left);
            if (held && !IsDragging(target)) StartDrag(target, view, position, mouse);
            else if (IsDragging(target))
            {
                if (held || ImGui.IsMouseReleased(ImGuiMouseButton.Left)) UpdateDrag(mouse);
                // Draw at the new requested position in this very frame, even before
                // the framework applies it to the native padlock on its next tick.
                position = RequestedDragPosition();
                if (!held) EndDrag(target);
            }
            DrawOutline(position, size, IsDragging(target) ? DragOutlineColor : IdleOutlineColor);
            target.Hovered = ImGui.IsItemHovered() || IsDragging(target);
        }
        else EndDrag(target);
        EndOverlay();
    }

    // Always pair with EndOverlay, whatever this returns.
    private static bool BeginOverlay(string id, Vector2 position, Vector2 size, ImGuiWindowFlags extraFlags = ImGuiWindowFlags.None)
    {
        ImGui.SetNextWindowPos(position, ImGuiCond.Always);
        ImGui.SetNextWindowSize(size, ImGuiCond.Always);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowMinSize, Vector2.One);
        return ImGui.Begin(id, OverlayFlags | extraFlags);
    }

    private static void EndOverlay()
    {
        ImGui.End();
        ImGui.PopStyleVar(2);
    }

    private static bool IsMouseNear(Vector2 min, Vector2 max)
    {
        var margin = new Vector2(ProxyWakeMargin);
        return Geometry.Contains(ImGui.GetMousePos(), min - margin, max + margin);
    }

    // The foreground list avoids clipping the outline to the previous frame's handle window.
    private static void DrawOutline(Vector2 position, Vector2 size, uint color) =>
        ImGui.GetForegroundDrawList().AddRect(position, position + size, color);

    private bool IsDragging(PadlockTarget target) => dragTarget == target;

    private void StartDrag(PadlockTarget target, Snapshot view, Vector2 position, Vector2 mouse)
    {
        dragTarget = target;
        dragStartMouse = mouse;
        dragStartOffset = config.GetOffset(target.Kind);
        dragStartPosition = position;
        dragStartScale = view.ParentScale;
    }

    private void UpdateDrag(Vector2 mouse)
    {
        // ImGui reports -float.MaxValue when it has no mouse position.
        if (dragTarget == null || !Geometry.IsFinite(mouse) ||
            mouse.X == -float.MaxValue || mouse.Y == -float.MaxValue) return;
        var next = Geometry.ClampOffset(dragStartOffset + (mouse - dragStartMouse) / dragStartScale);
        if (next == config.GetOffset(dragTarget.Kind)) return;
        config.SetOffset(dragTarget.Kind, next);
        // Coalesce any number of draw samples into one native update per framework tick.
        nextPoll = 0;
    }

    private void EndDrag(PadlockTarget target)
    {
        if (!IsDragging(target)) return;
        dragTarget = null;
        urgent = true;
        Save();
    }

    private Vector2 RequestedDragPosition() => dragTarget == null ? dragStartPosition :
        dragStartPosition + (config.GetOffset(dragTarget.Kind) - dragStartOffset) * dragStartScale;

    // Ends any drag or hover on one padlock without disturbing the other one's cursor.
    private void CancelPointer(PadlockTarget target)
    {
        target.ProxyActive = false;
        EndDrag(target);
        if (!target.Hovered) return;
        target.Hovered = false;
        cursor.Release();
    }

    private void CancelPointers()
    {
        foreach (var target in targets) CancelPointer(target);
        cursor.Release();
    }
}

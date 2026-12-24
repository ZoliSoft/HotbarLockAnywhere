using System;
using System.Numerics;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace HotbarLockAnywhere;

// Reads and changes the game's padlock nodes. Everything here runs on the framework
// thread with the gate held; native pointers never leave a single call.
public sealed unsafe partial class Plugin
{
    // Minimum time between repeated changes when the game keeps undoing them.
    private const int CorrectionMs = 250;
    private const int VerifyTimeoutMs = 1500;
    private const int MaxNodeDepth = 64;
    private const float MinScale = 0.01f;

    private void UpdateNative(PadlockTarget target, long now, bool immediate)
    {
        if (!target.TryResolve(out var native)) { ForgetNative(target); return; }
        var current = native.Position;
        if (!Geometry.IsFinite(current)) { target.ClearOverlay(); return; }

        TrackNativePosition(target, native, current);
        var offset = config.GetOffset(target.Kind);
        ApplyOffset(target, native, current, offset, now);
        ApplyVisibility(target, native, now, immediate);
        RefreshCollision(target, native, now, immediate);
        UpdateSnapshot(target, native, offset);
        VerifyLockState(target, native);
        ProcessClick(target, native);
    }

    // Capture the original position anew whenever the addon or node is recreated.
    // If the game recalculates layout, its new coordinates become the baseline.
    private void TrackNativePosition(PadlockTarget target, in NativePadlock native, Vector2 current)
    {
        if (!target.IsTracking(native))
        {
            ForgetNative(target);
            target.StartTracking(native);
        }
        else if (!target.WrotePosition || !Geometry.Near(current, target.LastWritten))
            target.NativePosition = current;
    }

    private void ApplyOffset(PadlockTarget target, in NativePadlock native, Vector2 current, Vector2 offset, long now)
    {
        if (offset == Vector2.Zero)
        {
            RestorePosition(target, native);
            target.WrotePosition = false;
            return;
        }
        var desired = target.NativePosition + offset;
        if (Geometry.Near(current, desired)) return;
        native.Node->SetPositionFloat(desired.X, desired.Y);
        target.LastWritten = desired;
        target.WrotePosition = true;
        target.CollisionDirty = true;
        // The game computes screen coordinates from this during its next update, so
        // look again soon or the click area would lag behind until the next idle poll.
        ScheduleFollowUp(now);
    }

    // The game replays Hotbar 1's layout animation whenever its HUD layout is loaded, such as
    // when switching between gamepad and keyboard/mouse. That puts the padlock back at its
    // stock position, so check before every draw instead of waiting for the idle poll.
    private void OnPreDraw(AddonEvent type, AddonArgs args)
    {
        lock (gate)
        {
            if (disposed || faulted) return;
            foreach (var target in targets)
            {
                // Only maintain a position we already own; the framework tick handles everything else.
                if (!target.WrotePosition || target.AddonName != args.AddonName) continue;
                var offset = config.GetOffset(target.Kind);
                if (offset == Vector2.Zero || !target.TryResolve(args.Addon.Address, out var native) || !target.IsTracking(native)) continue;
                var current = native.Position;
                if (!Geometry.IsFinite(current) || Geometry.Near(current, target.LastWritten)) continue;
                target.NativePosition = current;
                ApplyOffset(target, native, current, offset, Environment.TickCount64);
            }
        }
    }

    // Hide only the native padlock node, never its hotbar or game lock state.
    // Restore only visibility we actually changed. Do not force a game-hidden node on.
    private void ApplyVisibility(PadlockTarget target, in NativePadlock native, long now, bool immediate)
    {
        if (!config.PadlockHidden) { RestoreVisibility(target, native); return; }
        if (!native.Addon->IsVisible || !native.Node->IsVisible()) return;
        if (!immediate && now < target.NextVisibility) return;
        native.Node->ToggleVisibility(false);
        target.HidNode = true;
        target.CollisionDirty = true;
        target.NextVisibility = now + CorrectionMs;
    }

    // A collision refresh is expensive relative to moving a single node. Defer it during
    // drag and flush once when editing finishes. Otherwise it is capped at four per second
    // even if the game repeatedly resets the layout.
    private void RefreshCollision(PadlockTarget target, in NativePadlock native, long now, bool immediate)
    {
        if (!target.CollisionDirty || editing || (!immediate && now < target.NextCollision)) return;
        native.Addon->UpdateCollisionNodeList(false);
        target.CollisionDirty = false;
        target.NextCollision = now + CorrectionMs;
    }

    // Publishes what the overlay may draw, or nothing when the padlock cannot be used.
    private void UpdateSnapshot(PadlockTarget target, in NativePadlock native, Vector2 offset)
    {
        bool onScreen = !config.PadlockHidden && native.Addon->IsVisible && native.Node->IsVisible();
        bool relocated = target.WrotePosition && offset != Vector2.Zero;
        bool needed = editing || menuOpen || relocated || target.HasPendingInteraction;
        if (!onScreen || !needed || !TryMeasure(native.Node, out var screen, out var size, out var parentScale))
        {
            target.ClearOverlay();
            return;
        }
        bool canClick = relocated && native.Checkbox->IsEnabled && !native.Addon->ShouldIgnoreInputs();
        target.Snapshot = new Snapshot(true, screen, size, parentScale, relocated, canClick);
    }

    // False when an ancestor is hidden or the resulting transform is unusable.
    private static bool TryMeasure(AtkResNode* node, out Vector2 screen, out Vector2 size, out Vector2 parentScale)
    {
        screen = new Vector2(node->ScreenX, node->ScreenY);
        size = default;
        parentScale = Vector2.One;
        int depth = 0;
        for (var ancestor = node->ParentNode; ancestor != null; ancestor = ancestor->ParentNode)
        {
            if (depth++ >= MaxNodeDepth || !ancestor->IsVisible()) return false;
            parentScale *= new Vector2(ancestor->ScaleX, ancestor->ScaleY);
        }
        if (!Geometry.IsFinite(parentScale) || parentScale.X <= MinScale || parentScale.Y <= MinScale) return false;
        size = new Vector2(node->Width * MathF.Abs(node->ScaleX), node->Height * MathF.Abs(node->ScaleY)) * parentScale;
        return Geometry.IsFinite(screen) && Geometry.IsFinite(size) && size.X > 0 && size.Y > 0;
    }

    // Check the real game state once the config change has had time to propagate.
    private static void VerifyLockState(PadlockTarget target, in NativePadlock native)
    {
        if (!target.Snapshot.Available || target.ExpectedLock is not bool expected) return;
        bool matches = native.Addon->IsLocked == expected;
        if (!matches && Environment.TickCount64 < target.VerifyUntil) return;
        if (!matches) Log.Warning($"Relocated click: {target.LockOption} changed but the {target.Label} lock state did not match.");
        target.ExpectedLock = null;
    }

    private void ProcessClick(PadlockTarget target, in NativePadlock native)
    {
        if (!target.ClickPending) return;
        target.ClickPending = false;
        var view = target.Snapshot;
        if (!view.CanClick || editing || target.ExpectedLock.HasValue ||
            !Geometry.Contains(target.ClickPoint, view.Screen, view.Screen + view.Size)) return;
        try
        {
            if (!GameConfig.TryGet(target.LockOption, out uint oldValue) || oldValue > 1)
            {
                Log.Warning($"Could not read the game's {target.LockOption} setting.");
                return;
            }
            // Use actual live state, not an earlier setting if the two diverged.
            bool targetLock = !native.Addon->IsLocked;
            GameConfig.Set(target.LockOption, targetLock ? 1u : 0u);
            target.ExpectedLock = targetLock;
            target.VerifyUntil = Environment.TickCount64 + VerifyTimeoutMs;
        }
        catch (Exception ex)
        {
            target.ExpectedLock = null;
            Log.Error(ex, "Relocated padlock click failed.");
        }
    }

    // The cross hotbar shows its padlock again on every data refresh, which would make a
    // hidden padlock flicker until the next watchdog pass. Undo it before it is drawn.
    // Hotbar 1 does not do this. No collision refresh: hit testing skips hidden nodes.
    private void OnCrossRefresh(AddonEvent type, AddonArgs args)
    {
        lock (gate)
        {
            if (disposed || faulted || !config.PadlockHidden || !crossTarget.TryResolve(out var native)) return;
            if (!native.Addon->IsVisible || !native.Node->IsVisible()) return;
            if (crossTarget.HidNode && crossTarget.IsTracking(native)) native.Node->ToggleVisibility(false);
            else nextPoll = 0; // Newly shown bar: let the next framework tick hide it and take ownership.
        }
    }

    private void ForgetNative(PadlockTarget target)
    {
        CancelPointer(target);
        target.StopTracking();
    }

    private void RestoreNative()
    {
        foreach (var target in targets)
        {
            if (!target.OwnsNativeChange) continue;
            if (target.TryResolve(out var native) && target.IsTracking(native))
            {
                RestorePosition(target, native);
                RestoreVisibility(target, native);
                if (target.CollisionDirty) native.Addon->UpdateCollisionNodeList(false);
            }
            ForgetNative(target);
        }
    }

    // Only undo a position that we still own. Never overwrite a later native or third-party change.
    private static void RestorePosition(PadlockTarget target, in NativePadlock native)
    {
        if (!target.WrotePosition || !Geometry.Near(native.Position, target.LastWritten)) return;
        native.Node->SetPositionFloat(target.NativePosition.X, target.NativePosition.Y);
        target.CollisionDirty = true;
    }

    private static void RestoreVisibility(PadlockTarget target, in NativePadlock native)
    {
        if (!target.HidNode) return;
        target.HidNode = false;
        if (native.Node->IsVisible()) return;
        native.Node->ToggleVisibility(true);
        target.CollisionDirty = true;
    }
}

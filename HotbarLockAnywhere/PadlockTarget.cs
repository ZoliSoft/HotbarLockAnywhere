using System.Numerics;
using Dalamud.Game.Config;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace HotbarLockAnywhere;

// Hotbar 1 and the cross hotbar are separate addons, each with its own native
// padlock and its own game lock setting. Both can be on screen at once in either
// input mode, so each is tracked by its actual visibility, not by gamepad mode.
internal enum PadlockKind { Hotbar, Cross }

/// <summary>What the overlay needs to know about a padlock that is on screen.</summary>
internal readonly record struct Snapshot(
    bool Available, Vector2 Screen, Vector2 Size, Vector2 ParentScale, bool Relocated, bool CanClick);

/// <summary>Live native pointers. Resolved and used within one framework-thread call; never stored.</summary>
internal unsafe ref struct NativePadlock
{
    public AddonActionBarBase* Addon;
    public AtkResNode* Node;
    public AtkComponentCheckBox* Checkbox;

    public readonly Vector2 Position => new(Node->X, Node->Y);
}

/// <summary>Everything tracked for one native padlock.</summary>
internal sealed unsafe class PadlockTarget(PadlockKind kind, string label, string addonName, UiConfigOption lockOption)
{
    public readonly PadlockKind Kind = kind;
    public readonly string Label = label;
    public readonly string AddonName = addonName;
    public readonly UiConfigOption LockOption = lockOption;
    // Both overlays can exist in one frame, so each needs its own ImGui ID.
    public readonly string ClickWindowId = $"###HLARelocatedClick{addonName}";
    public readonly string DragWindowId = $"###HLADragHandle{addonName}";

    // Cached addresses are identity tokens, never dereferenced.
    private nint addonIdentity, nodeIdentity;

    // Native changes this plugin made and must be able to undo.
    public Vector2 NativePosition, LastWritten;
    public bool WrotePosition, HidNode, CollisionDirty;
    public long NextVisibility, NextCollision;

    public Snapshot Snapshot;

    // The overlay queues a click; the framework thread validates and executes it.
    public bool ClickPending;
    public Vector2 ClickPoint;
    public bool? ExpectedLock;
    public long VerifyUntil;

    // An active press on the click proxy, and whether this padlock wants the hand cursor.
    public bool ProxyActive, Hovered;

    public bool IsTracked => addonIdentity != 0;
    public bool OwnsNativeChange => WrotePosition || HidNode || CollisionDirty;
    public bool HasPendingInteraction => ClickPending || ExpectedLock.HasValue;

    public bool IsTracking(in NativePadlock native) =>
        addonIdentity == (nint)native.Addon && nodeIdentity == (nint)native.Node;

    public void StartTracking(in NativePadlock native)
    {
        addonIdentity = (nint)native.Addon;
        nodeIdentity = (nint)native.Node;
        NativePosition = native.Position;
    }

    /// <summary>Drops all native state without touching the game, e.g. because the addon is gone.</summary>
    public void StopTracking()
    {
        ClearInteraction();
        addonIdentity = nodeIdentity = 0;
        WrotePosition = HidNode = CollisionDirty = false;
        NextVisibility = NextCollision = 0;
    }

    /// <summary>Nothing to draw or click. A click already sent to the game is still verified.</summary>
    public void ClearOverlay()
    {
        Snapshot = default;
        ClickPending = false;
    }

    /// <summary>Drops queued clicks and the last drawn state, but not ownership of native changes.</summary>
    public void ClearInteraction()
    {
        ClearOverlay();
        ExpectedLock = null;
    }

    /// <summary>Framework thread only. False when the bar is absent, still loading, or incomplete.</summary>
    public bool TryResolve(out NativePadlock native) =>
        TryResolve(Plugin.GameGui.GetAddonByName(AddonName, 1).Address, out native);

    /// <summary>For addon events, which already provide the address of this padlock's addon.</summary>
    public bool TryResolve(nint address, out NativePadlock native)
    {
        native = default;
        if (address == 0 || !((AtkUnitBase*)address)->IsReady) return false;
        native.Addon = (AddonActionBarBase*)address;
        if (Kind == PadlockKind.Cross)
        {
            var cross = (AddonActionCross*)address;
            native.Node = (AtkResNode*)cross->PadlockNode;
            native.Checkbox = cross->PadlockCheckbox;
        }
        else
        {
            var bar = (AddonActionBar*)address;
            native.Node = bar->PadlockNode;
            native.Checkbox = bar->PadlockCheckbox;
        }
        return native.Node != null && native.Checkbox != null;
    }
}

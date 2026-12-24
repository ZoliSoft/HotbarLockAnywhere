using System;
using System.Numerics;
using Dalamud.Configuration;
using Dalamud.Game.ClientState.Keys;

namespace HotbarLockAnywhere;

[Serializable]
public sealed class Configuration : IPluginConfiguration
{
    public int Version { get; set; } = 1;
    // Hotbar 1 padlock. Names predate cross hotbar support; kept so existing placements carry over.
    public float OffsetX { get; set; }
    public float OffsetY { get; set; }
    public float CrossOffsetX { get; set; }
    public float CrossOffsetY { get; set; }
    // Applies to both padlocks.
    public bool PadlockHidden { get; set; }
    // Virtual key codes and HotkeyModifiers bits. Zero means unbound, which is the default.
    public int PlacementKey { get; set; }
    public int PlacementModifiers { get; set; }
    public int VisibilityKey { get; set; }
    public int VisibilityModifiers { get; set; }

    // The members below are not serialized. They keep the flat saved layout above
    // out of the rest of the code.

    /// <summary>True when any saved setting requires changing the native HUD.</summary>
    internal bool ChangesHud => PadlockHidden ||
        GetOffset(PadlockKind.Hotbar) != Vector2.Zero || GetOffset(PadlockKind.Cross) != Vector2.Zero;

    internal Vector2 GetOffset(PadlockKind kind) => kind == PadlockKind.Cross
        ? new Vector2(CrossOffsetX, CrossOffsetY)
        : new Vector2(OffsetX, OffsetY);

    internal void SetOffset(PadlockKind kind, Vector2 offset)
    {
        if (kind == PadlockKind.Cross) (CrossOffsetX, CrossOffsetY) = (offset.X, offset.Y);
        else (OffsetX, OffsetY) = (offset.X, offset.Y);
    }

    internal HotkeyBinding GetBinding(HotkeyAction action) => action switch
    {
        HotkeyAction.Placement => new((VirtualKey)PlacementKey, (HotkeyModifiers)PlacementModifiers),
        HotkeyAction.Visibility => new((VirtualKey)VisibilityKey, (HotkeyModifiers)VisibilityModifiers),
        _ => default,
    };

    internal void SetBinding(HotkeyAction action, HotkeyBinding binding)
    {
        var (key, modifiers) = ((int)binding.Key, (int)binding.Modifiers);
        if (action == HotkeyAction.Placement) (PlacementKey, PlacementModifiers) = (key, modifiers);
        else if (action == HotkeyAction.Visibility) (VisibilityKey, VisibilityModifiers) = (key, modifiers);
    }

    /// <summary>Repairs values from a damaged or hand-edited configuration file.</summary>
    internal void Normalize()
    {
        SetOffset(PadlockKind.Hotbar, Geometry.ClampOffset(GetOffset(PadlockKind.Hotbar)));
        SetOffset(PadlockKind.Cross, Geometry.ClampOffset(GetOffset(PadlockKind.Cross)));
        SetBinding(HotkeyAction.Placement, GetBinding(HotkeyAction.Placement).Normalized());
        SetBinding(HotkeyAction.Visibility, GetBinding(HotkeyAction.Visibility).Normalized());
        if (GetBinding(HotkeyAction.Placement) == GetBinding(HotkeyAction.Visibility))
            SetBinding(HotkeyAction.Visibility, default);
    }
}

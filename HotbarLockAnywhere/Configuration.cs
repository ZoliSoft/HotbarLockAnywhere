using System;
using Dalamud.Configuration;

namespace HotbarLockAnywhere;

[Serializable]
public sealed class Configuration : IPluginConfiguration
{
    public int Version { get; set; } = 1;
    public float OffsetX { get; set; }
    public float OffsetY { get; set; }
    public bool PadlockHidden { get; set; }
    // Virtual key codes + modifier bitmask (Ctrl=1, Shift=2, Alt=4).
    // Zero means unbound. Existing configurations start with both unbound.
    public int PlacementKey { get; set; }
    public int PlacementModifiers { get; set; }
    public int VisibilityKey { get; set; }
    public int VisibilityModifiers { get; set; }
}

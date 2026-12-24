using System;
using System.Linq;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Keys;
using Dalamud.Interface.Utility;

namespace HotbarLockAnywhere;

internal enum HotkeyAction { None, Placement, Visibility }

/// <summary>Values are saved in the configuration; do not renumber.</summary>
[Flags]
internal enum HotkeyModifiers { None = 0, Ctrl = 1, Shift = 2, Alt = 4, All = Ctrl | Shift | Alt }

/// <summary>A key plus its exact modifiers. The default value means unbound.</summary>
internal readonly record struct HotkeyBinding(VirtualKey Key, HotkeyModifiers Modifiers)
{
    /// <summary>Supported keyboard keys only; never mouse buttons, gamepad or modifiers alone.</summary>
    public static readonly VirtualKey[] BindableKeys =
    [
        .. KeyRange(VirtualKey.A, VirtualKey.Z),
        .. KeyRange(VirtualKey.KEY_0, VirtualKey.KEY_9),
        .. KeyRange(VirtualKey.F1, VirtualKey.F12),
        VirtualKey.SPACE, VirtualKey.PRIOR, VirtualKey.NEXT, VirtualKey.END, VirtualKey.HOME,
        VirtualKey.LEFT, VirtualKey.UP, VirtualKey.RIGHT, VirtualKey.DOWN,
        VirtualKey.INSERT, VirtualKey.DELETE,
    ];

    public bool IsBound => Key != VirtualKey.NO_KEY;

    /// <summary>Drops unsupported keys and unknown modifier bits from a saved binding.</summary>
    public HotkeyBinding Normalized() =>
        BindableKeys.Contains(Key) && ToImGuiKey(Key) != ImGuiKey.None
            ? this with { Modifiers = Modifiers & HotkeyModifiers.All }
            : default;

    public static ImGuiKey ToImGuiKey(VirtualKey key) =>
        key == VirtualKey.NO_KEY ? ImGuiKey.None : ImGuiHelpers.VirtualKeyToImGuiKey(key);

    public override string ToString()
    {
        if (!IsBound) return "Unbound";
        return (Modifiers.HasFlag(HotkeyModifiers.Ctrl) ? "Ctrl+" : "") +
            (Modifiers.HasFlag(HotkeyModifiers.Shift) ? "Shift+" : "") +
            (Modifiers.HasFlag(HotkeyModifiers.Alt) ? "Alt+" : "") + KeyName(Key);
    }

    private static string KeyName(VirtualKey key) => key switch
    {
        // Virtual key codes for letters and digits are their ASCII characters.
        >= VirtualKey.A and <= VirtualKey.Z or >= VirtualKey.KEY_0 and <= VirtualKey.KEY_9 => ((char)key).ToString(),
        >= VirtualKey.F1 and <= VirtualKey.F12 => $"F{key - VirtualKey.F1 + 1}",
        VirtualKey.SPACE => "Space",
        VirtualKey.PRIOR => "Page Up",
        VirtualKey.NEXT => "Page Down",
        VirtualKey.END => "End",
        VirtualKey.HOME => "Home",
        VirtualKey.LEFT => "Left",
        VirtualKey.UP => "Up",
        VirtualKey.RIGHT => "Right",
        VirtualKey.DOWN => "Down",
        VirtualKey.INSERT => "Insert",
        VirtualKey.DELETE => "Delete",
        _ => "Unknown",
    };

    private static VirtualKey[] KeyRange(VirtualKey first, VirtualKey last) =>
        Enumerable.Range((int)first, last - first + 1).Select(code => (VirtualKey)code).ToArray();
}

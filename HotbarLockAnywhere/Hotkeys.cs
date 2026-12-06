using System;
using System.Linq;
using System.Runtime.InteropServices;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Keys;
using Dalamud.Interface.Utility;
using FFXIVClientStructs.FFXIV.Client.UI;

namespace HotbarLockAnywhere;

public sealed unsafe partial class Plugin
{
    private enum HotkeyAction { None, Placement, Visibility }
    private const int Ctrl = 1, Shift = 2, Alt = 4;
    // Record only supported keyboard keys; never mouse buttons, gamepad or modifiers alone.
    private static readonly int[] BindableKeys =
        Enumerable.Range(0x41, 26).Concat(Enumerable.Range(0x30, 10))
        .Concat(Enumerable.Range(0x70, 12))
        .Concat(new[] { 0x20, 0x21, 0x22, 0x23, 0x24, 0x25, 0x26, 0x27, 0x28, 0x2D, 0x2E }).ToArray();
    private HotkeyAction pendingHotkey, captureAction;
    private long pendingHotkeyUntil;
    private bool hotkeysArmed, previousPlacementDown, previousVisibilityDown, captureArmed, captureGameArmed;
    private bool hotkeyFault, gameKeyFault;
    private bool suppressEscapeCloseUntilRelease, escapeConsumeFault;
    private volatile bool hotkeyTextInput;
    private string bindingNotice = "";

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint hwnd, out uint processId);

    // FFXIV is a Windows process even under Proton/Wine. No X11/Wayland-specific
    // libraries, global hooks, shortcut registration or key injection.
    private static bool IsGameForeground()
    {
        var foreground = GetForegroundWindow();
        if (foreground == 0) return false;
        var gameWindow = Pi.UiBuilder.WindowHandlePtr;
        if (gameWindow != 0 && foreground == gameWindow) return true;
        return GetWindowThreadProcessId(foreground, out uint pid) != 0 && pid == (uint)Environment.ProcessId;
    }

    private void NormalizeHotkeys()
    {
        if (!ValidKey(config.PlacementKey)) config.PlacementKey = 0;
        if (!ValidKey(config.VisibilityKey)) config.VisibilityKey = 0;
        config.PlacementModifiers &= 7;
        config.VisibilityModifiers &= 7;
        if (config.PlacementKey == 0) config.PlacementModifiers = 0;
        if (config.VisibilityKey == 0) config.VisibilityModifiers = 0;
        if (config.PlacementKey == config.VisibilityKey && config.PlacementModifiers == config.VisibilityModifiers)
        { config.VisibilityKey = 0; config.VisibilityModifiers = 0; }
    }

    private static ImGuiKey MapKey(int key) => key == 0 ? ImGuiKey.None : ImGuiHelpers.VirtualKeyToImGuiKey((VirtualKey)key);
    private static bool ValidKey(int key) => key != 0 && BindableKeys.Contains(key) && MapKey(key) != ImGuiKey.None;

    // Optional automatic fallback to the existing game key buffer. An unavailable
    // buffer never disables the primary ImGui backend. No OS keyboard polling.
    private bool GameDown(int key)
    {
        if (gameKeyFault || key == 0) return false;
        try { return KeyState.IsVirtualKeyValid(key) && KeyState[key]; }
        catch (Exception ex)
        {
            gameKeyFault = true;
            Log.Warning($"Game key-state fallback unavailable: {ex.Message}");
            return false;
        }
    }

    private static bool ImDown(ImGuiKey key) => key != ImGuiKey.None && ImGui.IsKeyDown(key);
    private static bool ImPressed(ImGuiKey key) => key != ImGuiKey.None && ImGui.IsKeyPressed(key, false);

    private int ReadModifiers(bool gameFallback)
    {
        var io = ImGui.GetIO();
        return ((io.KeyCtrl || (gameFallback && GameDown(0x11))) ? Ctrl : 0) |
               ((io.KeyShift || (gameFallback && GameDown(0x10))) ? Shift : 0) |
               ((io.KeyAlt || (gameFallback && GameDown(0x12))) ? Alt : 0);
    }

    private bool AllowGameFallback()
    {
        if (gameKeyFault) return false;
        try { return IsGameForeground(); }
        catch (Exception ex)
        {
            gameKeyFault = true;
            Log.Warning($"Game key-state focus check unavailable: {ex.Message}");
            return false;
        }
    }

    private static string FormatBinding(int key, int modifiers)
    {
        if (key == 0) return "Unbound";
        string name = key switch
        {
            >= 0x41 and <= 0x5A or >= 0x30 and <= 0x39 => ((char)key).ToString(),
            >= 0x70 and <= 0x7B => $"F{key - 0x6F}",
            0x20 => "Space", 0x21 => "Page Up", 0x22 => "Page Down",
            0x23 => "End", 0x24 => "Home", 0x25 => "Left", 0x26 => "Up",
            0x27 => "Right", 0x28 => "Down", 0x2D => "Insert", 0x2E => "Delete",
            _ => "Unknown"
        };
        return ((modifiers & Ctrl) != 0 ? "Ctrl+" : "") +
            ((modifiers & Shift) != 0 ? "Shift+" : "") +
            ((modifiers & Alt) != 0 ? "Alt+" : "") + name;
    }

    // The same mapped keys and modifier rules drive capture and execution.
    // Only the two assigned keys are sampled during ordinary play.
    private void SampleHotkeys()
    {
        if (captureAction != HotkeyAction.None)
        {
            SampleCapture();
            return; // Never execute a shortcut on the frame that records it.
        }
        int p = config.PlacementKey, v = config.VisibilityKey;
        if (hotkeyFault || (p == 0 && v == 0)) return;
        if (hotkeyTextInput)
        { hotkeysArmed = false; return; }
        try
        {
            var pk = MapKey(p); var vk = MapKey(v);
            bool ip = ImDown(pk), iv = ImDown(vk);
            bool pp = ImPressed(pk), vp = ImPressed(vk);
            bool gp = GameDown(p), gv = GameDown(v);
            // Merge the held state before edge detection, so one physical press
            // cannot fire twice when both sources report it.
            bool pd = ip || gp, vd = iv || gv;
            bool pe = !previousPlacementDown && (pd || pp);
            bool ve = !previousVisibilityDown && (vd || vp);
            previousPlacementDown = pd || pp; previousVisibilityDown = vd || vp;
            if (!hotkeysArmed)
            {
                if (!pd && !vd && !pp && !vp) hotkeysArmed = true;
                return;
            }
            if (!pe && !ve) return;
            if (ImGui.GetIO().KeySuper) return;
            bool gameOnlyP = pe && !ip && !pp;
            bool gameOnlyV = ve && !iv && !vp;
            bool allowGame = (!gameOnlyP && !gameOnlyV) || AllowGameFallback();
            int imMods = ReadModifiers(false);
            int gameMods = (gameOnlyP || gameOnlyV) && allowGame ? ReadModifiers(true) : imMods;
            var action = pe && (!gameOnlyP || allowGame) && (gameOnlyP ? gameMods : imMods) == config.PlacementModifiers
                ? HotkeyAction.Placement :
                ve && (!gameOnlyV || allowGame) && (gameOnlyV ? gameMods : imMods) == config.VisibilityModifiers
                ? HotkeyAction.Visibility : HotkeyAction.None;
            if (action == HotkeyAction.None) return;
            pendingHotkey = action;
            pendingHotkeyUntil = Environment.TickCount64 + 1000;
        }
        catch (Exception ex)
        {
            hotkeyFault = true;
            Log.Error(ex, "Shortcut input failed; reload the plugin to retry.");
        }
    }

    // Caller holds gate, runs on framework thread. Check the game text field
    // only for an actual shortcut, not for every keyboard sample.
    private void ProcessHotkey(long now)
    {
        var action = pendingHotkey;
        if (action == HotkeyAction.None) return;
        pendingHotkey = HotkeyAction.None;
        if (now > pendingHotkeyUntil || captureAction != HotkeyAction.None || hotkeyTextInput || hotkeyFault) return;
        try
        {
            var module = RaptureAtkModule.Instance();
            if (module == null || module->IsTextInputActive() || GameGui.GameUiHidden) return;
            if (action == HotkeyAction.Placement) TogglePlacement();
            else ToggleVisibility();
        }
        catch (Exception ex)
        {
            hotkeyFault = true;
            Log.Error(ex, "Shortcut execution failed; menu and commands remain available.");
        }
    }

    private void TogglePlacement()
    {
        lock (gate)
        {
            if (disposed || faulted) return;
            if (editing) { FinishEditing(); return; }
            if (config.PadlockHidden)
            {
                config.PadlockHidden = false;
                snapshot = default;
                Save();
            }
            editing = true;
            dragging = false;
            CancelPointer();
            clickPending = false;
            urgent = true;
        }
    }

    private void ToggleVisibility()
    {
        lock (gate) SetHidden(!config.PadlockHidden);
    }

    private void SetHidden(bool hidden)
    {
        lock (gate)
        {
            if (disposed || faulted || config.PadlockHidden == hidden) return;
            if (hidden) editing = dragging = false;
            config.PadlockHidden = hidden;
            CancelPointer();
            clickPending = false;
            expectedLock = null;
            snapshot = default;
            urgent = true;
            Save();
        }
    }

    private void DrawHotkeySettings()
    {
        lock (gate)
        {
            DrawBindingRow(HotkeyAction.Placement, "Toggle placement");
            DrawBindingRow(HotkeyAction.Visibility, "Toggle visibility");
            if (captureAction != HotkeyAction.None)
                ImGui.TextWrapped("Press a key or key combination. Esc or clicking the binding again cancels.");
            if (!string.IsNullOrEmpty(bindingNotice)) ImGui.TextWrapped(bindingNotice);
            ImGui.TextDisabled("Choose shortcuts not already used by the game.");
        }
    }

    private void DrawBindingRow(HotkeyAction action, string label)
    {
        int key = action == HotkeyAction.Placement ? config.PlacementKey : config.VisibilityKey;
        int mods = action == HotkeyAction.Placement ? config.PlacementModifiers : config.VisibilityModifiers;
        ImGui.PushID((int)action);
        ImGui.TextUnformatted(label);
        ImGui.SameLine(145 * ImGuiHelpers.GlobalScale);
        bool recording = captureAction == action;
        if (ImGui.Button((recording ? "Press a key..." : FormatBinding(key, mods)) + "###Bind", new System.Numerics.Vector2(140 * ImGuiHelpers.GlobalScale, 0)))
        {
            if (recording) CancelCapture();
            else
            {
                captureAction = action;
                captureArmed = captureGameArmed = false;
                hotkeysArmed = false;
                pendingHotkey = HotkeyAction.None;
                bindingNotice = "";
            }
        }
        ImGui.SameLine();
        if (ImGui.Button("Clear")) AssignBinding(action, 0, 0);
        ImGui.PopID();
    }

    private void CancelCapture()
    {
        if (captureAction == HotkeyAction.None) return;
        captureAction = HotkeyAction.None;
        captureArmed = captureGameArmed = false;
        hotkeysArmed = false;
        pendingHotkey = HotkeyAction.None;
        bindingNotice = "";
    }

    // Keep WindowSystem's normal close-event inhibition enabled while recording.
    // Setting RespectCloseHotkey=false also allows native ATK close events through.
    // Consume only the Escape key that belongs to this capture, before WindowSystem
    // reads it. ImGui's independent key state keeps the release latch alive.
    private bool AllowSettingsCloseHotkey()
    {
        if (!menuOpen)
        {
            suppressEscapeCloseUntilRelease = false;
            return true;
        }
        if (captureAction == HotkeyAction.None && !suppressEscapeCloseUntilRelease)
            return true;

        bool escape = ImDown(ImGuiKey.Escape) || ImPressed(ImGuiKey.Escape) ||
            GameDown((int)VirtualKey.ESCAPE);
        if (captureAction != HotkeyAction.None && escape)
        {
            CancelCapture();
            suppressEscapeCloseUntilRelease = true;
        }
        if (!suppressEscapeCloseUntilRelease) return true;
        if (!escape)
        {
            suppressEscapeCloseUntilRelease = false;
            return true;
        }
        try
        {
            // Clear all state bits for Escape only, not the entire key buffer.
            // Never write a pressed key or change any saved game binding.
            if (KeyState.IsVirtualKeyValid((int)VirtualKey.ESCAPE))
                KeyState.SetRawValue((int)VirtualKey.ESCAPE, 0);
            return true; // Preserve native close-event inhibition on this frame.
        }
        catch (Exception ex)
        {
            // Keep the settings window open if the API cannot consume Escape.
            // Game-side suppression may be unavailable in this case.
            if (!escapeConsumeFault) Log.Warning($"Could not consume recording Escape: {ex.Message}");
            escapeConsumeFault = true;
            return false;
        }
    }

    // Scan the supported key set only while recording. Do not depend on the
    // settings window retaining keyboard focus or on a game-buffer key event.
    private void SampleCapture()
    {
        try
        {
            if (!menuOpen) { CancelCapture(); return; }
            if (ImDown(ImGuiKey.Escape) || ImPressed(ImGuiKey.Escape) || GameDown((int)VirtualKey.ESCAPE))
            {
                AllowSettingsCloseHotkey();
                return;
            }
            if (ImGui.GetIO().KeySuper || hotkeyTextInput) return;
            bool imguiHeld = false, gameHeld = false;
            int imguiCandidate = 0, gameCandidate = 0;
            foreach (int candidate in BindableKeys)
            {
                var mapped = MapKey(candidate);
                if (mapped == ImGuiKey.None) continue;
                bool id = ImDown(mapped), pressed = ImPressed(mapped);
                bool gd = GameDown(candidate);
                imguiHeld |= id || pressed;
                gameHeld |= gd;
                if (imguiCandidate == 0 && (id || pressed)) imguiCandidate = candidate;
                if (gameCandidate == 0 && gd) gameCandidate = candidate;
            }
            // Independently arm each source after release: a stale game key
            // must not stop the primary ImGui recorder from working.
            if (captureArmed && imguiCandidate != 0)
            {
                AssignBinding(captureAction, imguiCandidate, ReadModifiers(false));
                return;
            }
            if (captureGameArmed && imguiCandidate == 0 && gameCandidate != 0 && AllowGameFallback())
            {
                AssignBinding(captureAction, gameCandidate, ReadModifiers(true));
                return;
            }
            if (!imguiHeld) captureArmed = true;
            if (!gameHeld) captureGameArmed = true;
        }
        catch (Exception ex)
        {
            CancelCapture();
            bindingNotice = "Could not record the shortcut. Try again.";
            Log.Error(ex, "Shortcut recording failed.");
        }
    }

    private void AssignBinding(HotkeyAction action, int key, int mods)
    {
        if (action == HotkeyAction.None) return;
        int otherKey = action == HotkeyAction.Placement ? config.VisibilityKey : config.PlacementKey;
        int otherMods = action == HotkeyAction.Placement ? config.VisibilityModifiers : config.PlacementModifiers;
        if (key != 0 && key == otherKey && mods == otherMods)
        {
            bindingNotice = "That shortcut is already assigned. Try another.";
            captureArmed = captureGameArmed = false; // Require release before another attempt.
            return;
        }
        if (action == HotkeyAction.Placement)
        { config.PlacementKey = key; config.PlacementModifiers = mods; }
        else
        { config.VisibilityKey = key; config.VisibilityModifiers = mods; }
        captureAction = HotkeyAction.None;
        captureArmed = captureGameArmed = false;
        pendingHotkey = HotkeyAction.None;
        hotkeysArmed = false;
        hotkeyFault = false;
        bindingNotice = "";
        Save();
    }
}

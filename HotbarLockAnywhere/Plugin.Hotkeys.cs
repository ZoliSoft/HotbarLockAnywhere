using System;
using System.Runtime.InteropServices;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Keys;
using FFXIVClientStructs.FFXIV.Client.UI;

namespace HotbarLockAnywhere;

// Shortcut detection and recording. Keys are sampled during Draw; a detected shortcut is
// queued and executed on the framework thread. ImGui is the primary key source and the
// game's key buffer is an optional fallback. No OS keyboard polling, hooks or key injection.
public sealed unsafe partial class Plugin
{
    private const int HotkeyTimeoutMs = 1000;

    private HotkeyAction pendingHotkey, captureAction;
    private long pendingHotkeyUntil;
    // Armed means every relevant key was seen released, so a key that is already held cannot trigger.
    private bool hotkeysArmed, captureArmed, captureGameArmed;
    private bool placementWasDown, visibilityWasDown;
    private bool hotkeyFault, gameKeyFault, escapeConsumeFault;
    private bool suppressEscapeCloseUntilRelease;
    private volatile bool hotkeyTextInput;
    private string bindingNotice = "";

    /// <summary>One key as seen by both sources during a single frame.</summary>
    private readonly record struct KeySample(bool InImGui, bool InGame)
    {
        public bool Down => InImGui || InGame;
    }

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint hwnd, out uint processId);

    // FFXIV is a Windows process even under Proton/Wine, so this needs no
    // X11- or Wayland-specific code.
    private static bool IsGameForeground()
    {
        var foreground = GetForegroundWindow();
        if (foreground == 0) return false;
        var gameWindow = Pi.UiBuilder.WindowHandlePtr;
        if (gameWindow != 0 && foreground == gameWindow) return true;
        return GetWindowThreadProcessId(foreground, out uint pid) != 0 && pid == (uint)Environment.ProcessId;
    }

    private KeySample SampleKey(VirtualKey key)
    {
        var mapped = HotkeyBinding.ToImGuiKey(key);
        // IsKeyPressed also catches a tap that began and ended between two frames.
        bool inImGui = mapped != ImGuiKey.None && (ImGui.IsKeyDown(mapped) || ImGui.IsKeyPressed(mapped, false));
        return new KeySample(inImGui, IsGameKeyDown(key));
    }

    // An unavailable game key buffer never disables the primary ImGui source.
    private bool IsGameKeyDown(VirtualKey key)
    {
        if (gameKeyFault || key == VirtualKey.NO_KEY) return false;
        try { return KeyState.IsVirtualKeyValid(key) && KeyState[key]; }
        catch (Exception ex)
        {
            gameKeyFault = true;
            Log.Warning($"Game key-state fallback unavailable: {ex.Message}");
            return false;
        }
    }

    // The game buffer can hold stale keys after Alt-Tab, so it only counts while the game has focus.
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

    private HotkeyModifiers ReadModifiers(bool includeGame)
    {
        var io = ImGui.GetIO();
        var modifiers = HotkeyModifiers.None;
        if (io.KeyCtrl || (includeGame && IsGameKeyDown(VirtualKey.CONTROL))) modifiers |= HotkeyModifiers.Ctrl;
        if (io.KeyShift || (includeGame && IsGameKeyDown(VirtualKey.SHIFT))) modifiers |= HotkeyModifiers.Shift;
        if (io.KeyAlt || (includeGame && IsGameKeyDown(VirtualKey.MENU))) modifiers |= HotkeyModifiers.Alt;
        return modifiers;
    }

    // Only the two assigned keys are sampled during ordinary play.
    private void SampleHotkeys()
    {
        if (captureAction != HotkeyAction.None)
        {
            SampleCapture();
            return; // Never execute a shortcut on the frame that records it.
        }
        var placement = config.GetBinding(HotkeyAction.Placement);
        var visibility = config.GetBinding(HotkeyAction.Visibility);
        if (hotkeyFault || (!placement.IsBound && !visibility.IsBound)) return;
        if (hotkeyTextInput) { hotkeysArmed = false; return; }
        try
        {
            // Both sources are merged before edge detection, so one physical press
            // cannot fire twice when both of them report it.
            var placementKey = SampleKey(placement.Key);
            var visibilityKey = SampleKey(visibility.Key);
            bool placementPressed = placementKey.Down && !placementWasDown;
            bool visibilityPressed = visibilityKey.Down && !visibilityWasDown;
            placementWasDown = placementKey.Down;
            visibilityWasDown = visibilityKey.Down;
            if (!hotkeysArmed)
            {
                hotkeysArmed = !placementKey.Down && !visibilityKey.Down;
                return;
            }
            if ((!placementPressed && !visibilityPressed) || ImGui.GetIO().KeySuper) return;
            if (placementPressed && ModifiersMatch(placement, placementKey)) QueueHotkey(HotkeyAction.Placement);
            else if (visibilityPressed && ModifiersMatch(visibility, visibilityKey)) QueueHotkey(HotkeyAction.Visibility);
        }
        catch (Exception ex)
        {
            hotkeyFault = true;
            Log.Error(ex, "Shortcut input failed; reload the plugin to retry.");
        }
    }

    // Read modifiers from the source that reported the key.
    private bool ModifiersMatch(HotkeyBinding binding, KeySample key) => key.InImGui
        ? ReadModifiers(includeGame: false) == binding.Modifiers
        : AllowGameFallback() && ReadModifiers(includeGame: true) == binding.Modifiers;

    private void QueueHotkey(HotkeyAction action)
    {
        pendingHotkey = action;
        pendingHotkeyUntil = Environment.TickCount64 + HotkeyTimeoutMs;
    }

    // Framework thread, gate held. The game's text field is checked only for
    // an actual shortcut, not for every keyboard sample.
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

    // Starts recording a shortcut, or stops with None. Keys must be released before anything triggers.
    private void SetCapture(HotkeyAction action)
    {
        captureAction = action;
        captureArmed = captureGameArmed = hotkeysArmed = false;
        pendingHotkey = HotkeyAction.None;
        bindingNotice = "";
    }

    private void CancelCapture()
    {
        if (captureAction != HotkeyAction.None) SetCapture(HotkeyAction.None);
    }

    // Scan the supported key set only while recording. Do not depend on the
    // settings window retaining keyboard focus or on a game-buffer key event.
    private void SampleCapture()
    {
        try
        {
            if (!menuOpen) { CancelCapture(); return; }
            if (SampleKey(VirtualKey.ESCAPE).Down) { AllowSettingsCloseHotkey(); return; }
            if (ImGui.GetIO().KeySuper || hotkeyTextInput) return;
            VirtualKey imGuiKey = VirtualKey.NO_KEY, gameKey = VirtualKey.NO_KEY;
            foreach (var candidate in HotkeyBinding.BindableKeys)
            {
                var sample = SampleKey(candidate);
                if (sample.InImGui && imGuiKey == VirtualKey.NO_KEY) imGuiKey = candidate;
                if (sample.InGame && gameKey == VirtualKey.NO_KEY) gameKey = candidate;
            }
            bool imGuiHeld = imGuiKey != VirtualKey.NO_KEY, gameHeld = gameKey != VirtualKey.NO_KEY;
            // Independently arm each source after release: a stale game key
            // must not stop the primary ImGui recorder from working.
            if (captureArmed && imGuiHeld)
                AssignBinding(captureAction, new HotkeyBinding(imGuiKey, ReadModifiers(includeGame: false)));
            else if (captureGameArmed && !imGuiHeld && gameHeld && AllowGameFallback())
                AssignBinding(captureAction, new HotkeyBinding(gameKey, ReadModifiers(includeGame: true)));
            else
            {
                captureArmed |= !imGuiHeld;
                captureGameArmed |= !gameHeld;
            }
        }
        catch (Exception ex)
        {
            CancelCapture();
            bindingNotice = "Could not record the shortcut. Try again.";
            Log.Error(ex, "Shortcut recording failed.");
        }
    }

    private void AssignBinding(HotkeyAction action, HotkeyBinding binding)
    {
        var otherAction = action == HotkeyAction.Placement ? HotkeyAction.Visibility : HotkeyAction.Placement;
        if (binding.IsBound && binding == config.GetBinding(otherAction))
        {
            bindingNotice = "That shortcut is already assigned. Try another.";
            captureArmed = captureGameArmed = false; // Require release before another attempt.
            return;
        }
        config.SetBinding(action, binding);
        SetCapture(HotkeyAction.None);
        hotkeyFault = false;
        Save();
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
        if (captureAction == HotkeyAction.None && !suppressEscapeCloseUntilRelease) return true;

        bool escape = SampleKey(VirtualKey.ESCAPE).Down;
        if (captureAction != HotkeyAction.None && escape)
        {
            CancelCapture();
            suppressEscapeCloseUntilRelease = true;
        }
        suppressEscapeCloseUntilRelease &= escape;
        if (!suppressEscapeCloseUntilRelease) return true;
        try
        {
            // Clear all state bits for Escape only, not the entire key buffer.
            // Never write a pressed key or change any saved game binding.
            if (KeyState.IsVirtualKeyValid(VirtualKey.ESCAPE)) KeyState.SetRawValue(VirtualKey.ESCAPE, 0);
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
}

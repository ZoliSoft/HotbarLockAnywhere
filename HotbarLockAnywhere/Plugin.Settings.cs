using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Windowing;

namespace HotbarLockAnywhere;

public sealed unsafe partial class Plugin
{
    private const float BindingLabelWidth = 145f;
    private const float BindingButtonWidth = 140f;

    private sealed class SettingsWindow : Window
    {
        private readonly Plugin plugin;

        public SettingsWindow(Plugin plugin) : base("Hotbar Lock Anywhere###HLASettings")
        {
            this.plugin = plugin;
            Flags = ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoCollapse;
            Size = new Vector2(340, 0);
            SizeCondition = ImGuiCond.FirstUseEver;
            ShowCloseButton = true;
            DisableFadeInFadeOut = true;
        }

        public override void Draw() => plugin.DrawSettingsContents();
    }

    private void DrawSettingsWindow()
    {
        bool wasOpen = menuOpen;
        hotkeyTextInput = ImGui.GetIO().WantTextInput;
        settingsWindow.IsOpen = wasOpen;
        // Consume the recording Escape before the window host checks it; retain native close-event inhibition.
        lock (gate) settingsWindow.RespectCloseHotkey = AllowSettingsCloseHotkey();
        windowSystem.Draw();
        menuOpen = settingsWindow.IsOpen;
        if (wasOpen && !menuOpen && editing) FinishEditing();
    }

    private void DrawSettingsContents()
    {
        lock (gate)
        {
            if (disposed) return;
            DrawPlacementSettings();
            ImGui.Separator();
            ImGui.TextUnformatted("Hotkeys");
            DrawHotkeySettings();
        }
    }

    private void DrawPlacementSettings()
    {
        // Read once: the buttons below can change these while the row is being drawn.
        bool failed = faulted, hidden = config.PadlockHidden;
        if (failed) ImGui.TextWrapped("Padlock update stopped. Reload the plugin; details in /xllog.");
        else if (hidden) ImGui.TextUnformatted("Padlocks hidden");
        else if (editing) ImGui.TextUnformatted("Drag the padlock, then select Lock.");
        else ImGui.TextUnformatted("Placement locked");

        // Collected before the buttons, which clear it until the next native update.
        var visible = string.Join(", ", targets.Where(target => target.Snapshot.Available).Select(target => target.Label));

        ImGui.BeginDisabled(failed);
        if (ImGui.Button(editing ? "Lock###Placement" : "Unlock###Placement")) TogglePlacement();
        ImGui.SameLine();
        if (ImGui.Button("Reset")) Reset();
        ImGui.SameLine();
        if (ImGui.Button(hidden ? "Show###Visibility" : "Hide###Visibility")) ToggleVisibility();
        ImGui.EndDisabled();
        if (!failed && !hidden)
            ImGui.TextDisabled(visible.Length > 0 ? $"On screen: {visible}" : "Waiting for Hotbar 1 or the cross hotbar.");
    }

    private void DrawHotkeySettings()
    {
        DrawBindingRow(HotkeyAction.Placement, "Toggle placement");
        DrawBindingRow(HotkeyAction.Visibility, "Toggle visibility");
        if (captureAction != HotkeyAction.None)
            ImGui.TextWrapped("Press a key or key combination. Esc or clicking the binding again cancels.");
        if (!string.IsNullOrEmpty(bindingNotice)) ImGui.TextWrapped(bindingNotice);
        ImGui.TextDisabled("Choose shortcuts not already used by the game.");
    }

    private void DrawBindingRow(HotkeyAction action, string label)
    {
        bool recording = captureAction == action;
        var buttonText = recording ? "Press a key..." : config.GetBinding(action).ToString();
        ImGui.PushID((int)action);
        ImGui.TextUnformatted(label);
        ImGui.SameLine(BindingLabelWidth * ImGuiHelpers.GlobalScale);
        if (ImGui.Button($"{buttonText}###Bind", new Vector2(BindingButtonWidth * ImGuiHelpers.GlobalScale, 0)))
            SetCapture(recording ? HotkeyAction.None : action);
        ImGui.SameLine();
        if (ImGui.Button("Clear")) AssignBinding(action, default);
        ImGui.PopID();
    }
}

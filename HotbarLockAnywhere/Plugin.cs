using System;
using System.Numerics;
using System.Threading;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.Addon.Events;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Game.Command;
using Dalamud.Game.Config;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Windowing;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace HotbarLockAnywhere;

public sealed unsafe partial class Plugin : IDalamudPlugin
{
    private const string AddonName = "_ActionBar";
    private const string Command = "/hotbarlock";
    private const string ShortCommand = "/law";
    private readonly bool commandRegistered, shortCommandRegistered;
    private const float MaxOffset = 8192f;
    private const int IdlePollMs = 1000;
    private const int VerifyPollMs = 100;
    private const int CorrectionMs = 250;
    private const int CursorLeaseMs = 350;
    [PluginService] internal static IDalamudPluginInterface Pi { get; private set; } = null!;
    [PluginService] internal static IKeyState KeyState { get; private set; } = null!;
    [PluginService] internal static IGameGui GameGui { get; private set; } = null!;
    [PluginService] internal static IFramework Framework { get; private set; } = null!;
    [PluginService] internal static IAddonLifecycle Lifecycle { get; private set; } = null!;
    [PluginService] internal static ICommandManager Commands { get; private set; } = null!;
    [PluginService] internal static IGameConfig GameConfig { get; private set; } = null!;
    [PluginService] internal static IAddonEventManager AddonEvents { get; private set; } = null!;
    [PluginService] internal static IPluginLog Log { get; private set; } = null!;

    private readonly Configuration config;
    private readonly WindowSystem windowSystem = new() { Namespace = "HotbarLockAnywhere" };
    private readonly SettingsWindow settingsWindow;
    private readonly object gate = new();
    // Native pointers are only resolved/dereferenced on the framework thread.
    // Cached addresses are identity tokens, never dereferenced.
    private nint addonIdentity, nodeIdentity;
    private Vector2 nativePosition, lastWritten;
    private bool wrotePosition, hidNode, faulted, disposed;
    private long nextVisibility;
    private Snapshot snapshot;
    // Only cheap scheduling checks run every framework tick when placement is locked.
    private long nextPoll, nextCorrection, nextCollision;
    private bool urgent = true, collisionDirty;
    private long nextLifecyclePoll;
    private Vector2 clickPoint;
    private bool proxyActive;
    private const float ProxyWakeMargin = 20f;
    // Native cursor manager lease: request on hover, release on exit.
    private bool cursorLease, cursorFault;
    private long cursorLeaseUntil;
    // Handoff is scoped to the interactive padlock; these are shared Dalamud/ImGui settings.
    private bool cursorHandoff, changedCursorOverride, changedNoMouseCursorChange;
    private int cursorRefreshRemaining;
    private long nextCursorRefresh;
    
    // Interactive input queues a click; the framework thread validates and executes it.
    private bool clickPending;
    private nint clickAddon, clickNode;
    private bool? expectedLock;
    private long verifyUntil;
    // These fields belong to the UI thread; edit mode never persists across loads.
    private volatile bool menuOpen;
    private volatile bool editing, dragging;
    private Vector2 lastMouse;
    // Interactive drag anchor: UI outline follows the requested position, not stale native snapshots.
    private Vector2 interactiveStartOffset, interactiveStartPosition, interactiveStartScale;
    private readonly record struct Snapshot(bool Available, Vector2 Screen, Vector2 Size, Vector2 ParentScale, bool Relocated, bool CanClick, nint Addon, nint Node);

    public Plugin()
    {
        config = Pi.GetPluginConfig() as Configuration ?? new Configuration();
        config.OffsetX = Sanitize(config.OffsetX);
        config.OffsetY = Sanitize(config.OffsetY);
        NormalizeHotkeys();
        settingsWindow = new SettingsWindow(this);
        windowSystem.AddWindow(settingsWindow);
        commandRegistered = Commands.AddHandler(Command, new CommandInfo(OnCommand) { HelpMessage = "Open settings. Subcommands: reset, move, hide, show, toggle." });
        shortCommandRegistered = Commands.AddHandler(ShortCommand, new CommandInfo(OnCommand) { HelpMessage = "Hotbar Lock Anywhere settings. Alias of /hotbarlock." });
        if (!commandRegistered) Log.Warning("Could not register /hotbarlock; the command may already be in use.");
        if (!shortCommandRegistered) Log.Warning("Could not register /law; use /hotbarlock or the plugin settings button instead.");
        Lifecycle.RegisterListener(AddonEvent.PreFinalize, AddonName, OnFinalize);
        Lifecycle.RegisterListener(AddonEvent.PostSetup, AddonName, OnSetup);
        Framework.Update += OnUpdate;
        Pi.UiBuilder.Draw += Draw;
        Pi.UiBuilder.OpenConfigUi += OpenMenu;
        Pi.UiBuilder.OpenMainUi += OpenMenu;
        Log.Information("Hotbar Lock Anywhere v1.0.1 loaded.");
    }

    private static float Sanitize(float value) => float.IsFinite(value) ? Math.Clamp(value, -MaxOffset, MaxOffset) : 0f;
    private static bool Near(Vector2 a, Vector2 b) => MathF.Abs(a.X - b.X) < 0.02f && MathF.Abs(a.Y - b.Y) < 0.02f;

    private void OpenMenu()
    {
        menuOpen = true;
        lock (gate) urgent = true;
    }
    private void OnCommand(string command, string args)
    {
        switch (args.Trim().ToLowerInvariant())
        {
            case "reset": Reset(); break;
            case "move": TogglePlacement(); break;
            case "hide": SetHidden(true); break;
            case "show": SetHidden(false); break;
            case "toggle": ToggleVisibility(); break;
            default: OpenMenu(); break;
        }
    }

    private void Save()
    {
        lock (gate)
        {
            try { Pi.SavePluginConfig(config); }
            catch (Exception ex) { Log.Error(ex, "Could not save padlock placement."); }
        }
    }

    private void Reset()
    {
        editing = dragging = false;
        lock (gate) { CancelPointer(); config.OffsetX = 0; config.OffsetY = 0; config.PadlockHidden = false; pendingHotkey = HotkeyAction.None; clickPending = false; expectedLock = null; snapshot = default; urgent = true; }
        Save();
    }

    private void FinishEditing()
    {
        editing = dragging = false;
        lock (gate) { CancelPointer(); urgent = true; }
        Save();
    }

    private void ForgetNative()
    {
        CancelPointer();
        addonIdentity = nodeIdentity = 0;
        wrotePosition = hidNode = false;
        nextVisibility = 0;
        collisionDirty = false;
        nextCorrection = nextCollision = 0;
        snapshot = default;
        clickPending = false;
        expectedLock = null;
    }

    private void OnFinalize(AddonEvent type, AddonArgs args)
    {
        lock (gate) { ForgetNative(); pendingHotkey = HotkeyAction.None; }
    }

    private void OnSetup(AddonEvent type, AddonArgs args)
    {
        // PreFinalize and the identity check own baseline invalidation. A repeated
        // setup on the same instance must not mistake our offset for native layout.
        lock (gate) { if (addonIdentity == 0 && nextLifecyclePoll == 0) nextLifecyclePoll = Environment.TickCount64 + 100; }
    }

    private static AddonActionBar* FindAddon() => (AddonActionBar*)GameGui.GetAddonByName(AddonName, 1).Address;

    private void OnUpdate(IFramework framework)
    {
        lock (gate)
        {
            long now = Environment.TickCount64;
            if (disposed || faulted) return;
            if (cursorLease && (GameGui.GameUiHidden || now >= cursorLeaseUntil)) ReleaseCursor();
            if (cursorHandoff && cursorRefreshRemaining > 0 && now >= nextCursorRefresh)
                RefreshNativeCursor(now);
            ProcessHotkey(now);
            bool immediate = urgent;
            bool lifecycleDue = nextLifecyclePoll != 0 && now >= nextLifecyclePoll;
            // Completely dormant native traversal at stock position, with no menu or edit.
            if (!immediate && !lifecycleDue && !editing && !menuOpen && !clickPending && !expectedLock.HasValue &&
                !wrotePosition && !hidNode && !collisionDirty && !config.PadlockHidden &&
                config.OffsetX == 0 && config.OffsetY == 0) return;
            if (!immediate && !clickPending && !lifecycleDue && now < nextPoll) return;
            urgent = false;
            nextLifecyclePoll = 0;
            // Interactive drag wakes the next framework tick only when its requested offset changes.
            nextPoll = now + (expectedLock.HasValue || clickPending ? VerifyPollMs : IdlePollMs);
            try { UpdateNative(now, immediate); }
            catch (Exception ex)
            {
                faulted = true;
                ReleaseCursor();
                snapshot = default;
                Log.Error(ex, "Padlock update failed; native updates stopped. Disable/re-enable the plugin after checking compatibility.");
                try { RestoreNative(); }
                catch (Exception restoreError) { Log.Error(restoreError, "Padlock restore failed."); }
            }
        }
    }

    private void UpdateNative(long now, bool immediate)
    {
        var addon = FindAddon();
        if (addon == null) { ForgetNative(); return; }
        if (!addon->IsReady) { ForgetNative(); return; }
        var node = addon->PadlockNode;
        if (node == null || addon->PadlockCheckbox == null) { ForgetNative(); return; }
        var current = new Vector2(node->X, node->Y);
        if (!float.IsFinite(current.X) || !float.IsFinite(current.Y)) { snapshot = default; clickPending = false; return; }

        // Capture the original position anew whenever the addon/node is recreated.
        // If the game recalculates layout, its new coordinates become the baseline.
        if (addonIdentity != (nint)addon || nodeIdentity != (nint)node)
        {
            ForgetNative();
            addonIdentity = (nint)addon;
            nodeIdentity = (nint)node;
            nativePosition = current;
        }
        else if (!wrotePosition || !Near(current, lastWritten))
            nativePosition = current;

        var offset = new Vector2(config.OffsetX, config.OffsetY);
        if (offset == Vector2.Zero)
        {
            if (wrotePosition && Near(current, lastWritten) && !Near(current, nativePosition))
            {
                node->SetPositionFloat(nativePosition.X, nativePosition.Y);
                collisionDirty = true;
            }
            wrotePosition = false;
        }
        else
        {
            var desired = nativePosition + offset;
            if (!Near(current, desired))
            {
                if (editing || immediate || now >= nextCorrection)
                {
                    node->SetPositionFloat(desired.X, desired.Y);
                    lastWritten = desired;
                    wrotePosition = true;
                    collisionDirty = true;
                    nextCorrection = now + CorrectionMs;
                }
                else
                {
                    // Never claim ownership of a position we did not actually write.
                    wrotePosition = false;
                }
            }
        }

        // Hide only the native padlock node, never its hotbar or game lock state.
        // Restore only visibility we actually changed. Do not force a game-hidden node on.
        if (config.PadlockHidden)
        {
            if (addon->IsVisible && node->IsVisible() && (immediate || now >= nextVisibility))
            {
                node->ToggleVisibility(false);
                hidNode = true;
                collisionDirty = true;
                nextVisibility = now + CorrectionMs;
            }
        }
        else if (hidNode)
        {
            if (!node->IsVisible()) { node->ToggleVisibility(true); collisionDirty = true; }
            hidNode = false;
        }

        // Native collision refresh is expensive relative to moving a single node.
        // Defer it during drag; flush once when editing finishes. Locked corrections
        // are capped at four per second even if the game repeatedly resets layout.
        if (collisionDirty && !editing && (immediate || now >= nextCollision))
        {
            addon->UpdateCollisionNodeList(false);
            collisionDirty = false;
            nextCollision = now + CorrectionMs;
        }

        // No UI is drawn for a hidden addon, hidden node, or invalid transform.
        if (config.PadlockHidden || !addon->IsVisible || !node->IsVisible()) { snapshot = default; clickPending = false; ReleaseCursor(); return; }
        bool relocated = wrotePosition && offset != Vector2.Zero;
        if (!editing && !menuOpen && !clickPending && !expectedLock.HasValue &&
            !relocated)
        {
            snapshot = default;
            return;
        }
        var parentScale = Vector2.One;
        var ancestor = node->ParentNode;
        for (int depth = 0; ancestor != null; depth++, ancestor = ancestor->ParentNode)
        {
            if (depth >= 64 || !ancestor->IsVisible()) { snapshot = default; clickPending = false; return; }
            parentScale *= new Vector2(ancestor->ScaleX, ancestor->ScaleY);
        }
        if (!float.IsFinite(parentScale.X) || !float.IsFinite(parentScale.Y) || parentScale.X <= 0.01f || parentScale.Y <= 0.01f)
        { snapshot = default; clickPending = false; return; }
        var screen = new Vector2(node->ScreenX, node->ScreenY);
        var size = new Vector2(node->Width * MathF.Abs(node->ScaleX) * parentScale.X,
                               node->Height * MathF.Abs(node->ScaleY) * parentScale.Y);
        if (!float.IsFinite(screen.X) || !float.IsFinite(screen.Y) || !float.IsFinite(size.X) || !float.IsFinite(size.Y) || size.X <= 0 || size.Y <= 0)
        { snapshot = default; clickPending = false; return; }
        bool canClick = relocated && addon->PadlockCheckbox->IsEnabled && !addon->ShouldIgnoreInputs();
        snapshot = new Snapshot(true, screen, size, parentScale, relocated, canClick,
            (nint)addon, (nint)node);
        ProcessClick(addon, node, relocated, canClick);
    }

    private void ProcessClick(AddonActionBar* addon, AtkResNode* node, bool relocated, bool canClick)
    {
        // Verify the real game state after the config notification has had time to propagate.
        if (expectedLock is bool target)
        {
            if (addon->IsLocked == target)
            {
                expectedLock = null;
            }
            else if (Environment.TickCount64 >= verifyUntil)
            {
                Log.Warning("Relocated click: HotbarLock config changed but AddonActionBar.IsLocked did not match.");
                expectedLock = null;
            }
        }
        if (!clickPending) return;
        clickPending = false;
        if (config.PadlockHidden || !relocated || !canClick ||
            clickAddon != (nint)addon || clickNode != (nint)node || expectedLock.HasValue ||
            editing || !Contains(clickPoint, snapshot.Screen, snapshot.Screen + snapshot.Size)) return;
        try
        {
            if (!GameConfig.TryGet(UiConfigOption.HotbarLock, out uint oldValue) || oldValue > 1)
            {
                Log.Warning("Could not read the game's HotbarLock setting.");
                return;
            }
            // Use actual live state, not an earlier setting if the two diverged.
            bool targetLock = !addon->IsLocked;
            GameConfig.Set(UiConfigOption.HotbarLock, targetLock ? 1u : 0u);
            expectedLock = targetLock;
            verifyUntil = Environment.TickCount64 + 1500;
        }
        catch (Exception ex)
        {
            expectedLock = null;

            Log.Error(ex, "Relocated padlock click failed.");
        }
    }

    private static bool Contains(Vector2 point, Vector2 min, Vector2 max) =>
        point.X >= min.X && point.X < max.X && point.Y >= min.Y && point.Y < max.Y;

    // Only undo a position that we still own. Never overwrite a subsequent native or third-party change.
    private void RestoreNative()
    {
        lock (gate)
        {
            if (!wrotePosition && !hidNode && !collisionDirty) return;
            var addon = FindAddon();
            if (addon != null && (nint)addon == addonIdentity && addon->IsReady)
            {
                var node = addon->PadlockNode;
                if (node != null && (nint)node == nodeIdentity)
                {
                    if (wrotePosition && Near(new Vector2(node->X, node->Y), lastWritten))
                    {
                        node->SetPositionFloat(nativePosition.X, nativePosition.Y);
                        collisionDirty = true;
                    }
                    if (hidNode && !node->IsVisible())
                    {
                        node->ToggleVisibility(true);
                        collisionDirty = true;
                    }
                    if (collisionDirty)
                    {
                        addon->UpdateCollisionNodeList(false);
                    }
                }
            }
            ForgetNative();
        }
    }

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

    private void DrawSettingsContents()
    {
        Snapshot view;
        bool failed, hidden;
        lock (gate) { if (disposed) return; view = snapshot; failed = faulted; hidden = config.PadlockHidden; }
        if (failed) ImGui.TextWrapped("Padlock update stopped. Reload the plugin; details in /xllog.");
        else if (hidden) ImGui.TextUnformatted("Padlock hidden");
        else if (editing) ImGui.TextUnformatted("Drag the padlock, then select Lock.");
        else ImGui.TextUnformatted("Placement locked");

        if (failed) ImGui.BeginDisabled();
        if (ImGui.Button(editing ? "Lock###Placement" : "Unlock###Placement")) TogglePlacement();
        ImGui.SameLine();
        if (ImGui.Button("Reset")) Reset();
        ImGui.SameLine();
        if (ImGui.Button(hidden ? "Show###Visibility" : "Hide###Visibility")) ToggleVisibility();
        if (failed) ImGui.EndDisabled();
        if (!failed && !hidden && !view.Available) ImGui.TextDisabled("Waiting for Hotbar 1.");
        ImGui.Separator();
        ImGui.TextUnformatted("Hotkeys");
        DrawHotkeySettings();
    }

    private void Draw()
    {
        lock (gate) { if (disposed) return; }
        bool wasMenuOpen = menuOpen;
        hotkeyTextInput = ImGui.GetIO().WantTextInput;
        settingsWindow.IsOpen = menuOpen;
        // Consume recording Escape before the window host checks it; retain native close-event inhibition.
        lock (gate) settingsWindow.RespectCloseHotkey = AllowSettingsCloseHotkey();
        windowSystem.Draw();
        menuOpen = settingsWindow.IsOpen;
        if (!menuOpen && wasMenuOpen && editing) FinishEditing();
        lock (gate)
        {
            if (!menuOpen) CancelCapture();
            var view = snapshot;
            SampleHotkeys();
            DrawInteractivePointer(view);
        }
    }

    // Restore the input-capturing interaction from the locally tested 0.1.3 build.
    // A temporary overlay is created only near the icon or during an active drag.
    private void DrawInteractivePointer(Snapshot view)
    {
        if (disposed || faulted || config.PadlockHidden || !view.Available || GameGui.GameUiHidden)
        { if (dragging) { dragging = false; urgent = true; Save(); } SleepInteractive(); return; }
        if (editing) { proxyActive = false; DrawDragHandle(view); }
        else if (view.Relocated && view.CanClick) DrawClickProxy(view);
        else SleepInteractive();
    }

    private void SleepInteractive()
    {
        proxyActive = false;
        ReleaseCursor();
    }

    private void DrawClickProxy(Snapshot view)
    {
        // Exact intersection with the viewport: no invisible hit target at a clamped
        // position when the actual native icon is off-screen. No visual overlay.
        var viewport = ImGuiHelpers.MainViewport;
        var min = Vector2.Max(viewport.Pos, viewport.Pos + view.Screen);
        var max = Vector2.Min(viewport.Pos + viewport.Size, viewport.Pos + view.Screen + view.Size);
        var size = max - min;
        if (size.X < 1 || size.Y < 1) { SleepInteractive(); return; }
        var mouse = ImGui.GetMousePos();
        var margin = new Vector2(ProxyWakeMargin);
        bool near = Contains(mouse, min - margin, max + margin);
        // Prewarm before entering the actual hitbox (ImGui hover uses last frame's
        // windows). Keep an active press alive through release, even outside it.
        if (!near && !proxyActive) { SleepInteractive(); return; }
        // Do not wake the native scheduler on hover.
        ImGui.SetNextWindowPos(min, ImGuiCond.Always);
        ImGui.SetNextWindowSize(size, ImGuiCond.Always);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowMinSize, Vector2.One);
        const ImGuiWindowFlags flags = ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoMove |
            ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.NoScrollbar |
            ImGuiWindowFlags.NoScrollWithMouse | ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoNav |
            ImGuiWindowFlags.NoDocking | ImGuiWindowFlags.NoBringToFrontOnFocus;
        if (ImGui.Begin("###HLARelocatedClick", flags))
        {
            bool clicked = ImGui.InvisibleButton("###HLAToggle", size);
            proxyActive = ImGui.IsItemActive();
            if (clicked && Contains(mouse, min, max))
            {
                lock (gate)
                {
                    if (!disposed && !faulted && !expectedLock.HasValue)
                    {
                        clickAddon = view.Addon;
                        clickNode = view.Node;
                        clickPoint = mouse - viewport.Pos;
                        clickPending = true;
                    }
                }
            }
            // Hover is the actual ImGui item, not just its screen rectangle: a
            // window covering the icon should not trigger our game cursor.
            UpdateCursorLease(ImGui.IsItemHovered() && Contains(mouse, min, max));
        }
        else { proxyActive = false; UpdateCursorLease(false); }
        ImGui.End();
        ImGui.PopStyleVar(2);
    }

    private void DrawDragHandle(Snapshot view)
    {
        // Game ScreenX/Y are viewport-relative. The ImGui viewport origin is desktop-relative.
        var viewport = ImGuiHelpers.MainViewport;
        var size = Vector2.Max(view.Size + new Vector2(8), new Vector2(24));
        var position = viewport.Pos + view.Screen + (view.Size - size) / 2f;
        if (dragging) position = InteractiveDragPosition();
        // Do not create a ghost drag handle at a clamped off-screen position.
        if (!dragging && !Contains(position + size / 2, viewport.Pos, viewport.Pos + viewport.Size)) { SleepInteractive(); return; }
        if (!dragging && !Contains(ImGui.GetMousePos(), position - new Vector2(ProxyWakeMargin), position + size + new Vector2(ProxyWakeMargin)))
        { SleepInteractive(); ImGui.GetForegroundDrawList().AddRect(position, position + size, 0xff50dca0u); return; }
        ImGui.SetNextWindowPos(position, ImGuiCond.Always);
        ImGui.SetNextWindowSize(size, ImGuiCond.Always);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowMinSize, Vector2.One);
        const ImGuiWindowFlags flags = ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoMove |
            ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.NoScrollbar |
            ImGuiWindowFlags.NoScrollWithMouse | ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoNav |
            ImGuiWindowFlags.NoDocking;
        if (ImGui.Begin("###HLADragHandle", flags))
        {
            ImGui.InvisibleButton("###HLADragButton", size);
            bool active = ImGui.IsItemActive();
            var mouse = ImGui.GetMousePos();
            if (active && ImGui.IsMouseDown(ImGuiMouseButton.Left))
            {
                if (!dragging)
                {
                    dragging = true;
                    lastMouse = mouse;
                    interactiveStartOffset = new Vector2(config.OffsetX, config.OffsetY);
                    interactiveStartPosition = position;
                    interactiveStartScale = view.ParentScale;
                }
                else UpdateInteractiveDrag(mouse);
                // Draw at the new requested position in this very frame, even before
                // the framework applies it to the native padlock on its next tick.
                position = InteractiveDragPosition();
            }
            else if (dragging)
            {
                if (ImGui.IsMouseReleased(ImGuiMouseButton.Left)) UpdateInteractiveDrag(mouse);
                position = InteractiveDragPosition();
                dragging = false; urgent = true; Save();
            }
            // The foreground list avoids clipping the predicted outline to the old handle window.
            ImGui.GetForegroundDrawList().AddRect(position, position + size, dragging ? 0xff75e8ffu : 0xff50dca0u);
            UpdateCursorLease(ImGui.IsItemHovered() || dragging);
        }
        else { if (dragging) { dragging = false; urgent = true; Save(); } ReleaseCursor(); }
        ImGui.End();
        ImGui.PopStyleVar(2);
    }

    // DrawInteractivePointer is called with gate held. Native pointers remain on the framework thread.
    private Vector2 InteractiveDragPosition() => interactiveStartPosition +
        (new Vector2(config.OffsetX, config.OffsetY) - interactiveStartOffset) * interactiveStartScale;

    private void UpdateInteractiveDrag(Vector2 mouse)
    {
        if (!float.IsFinite(mouse.X) || !float.IsFinite(mouse.Y) ||
            mouse.X == -float.MaxValue || mouse.Y == -float.MaxValue) return;
        var desired = interactiveStartOffset + (mouse - lastMouse) / interactiveStartScale;
        var next = new Vector2(Sanitize(desired.X), Sanitize(desired.Y));
        if (next.X == config.OffsetX && next.Y == config.OffsetY) return;
        config.OffsetX = next.X;
        config.OffsetY = next.Y;
        // Coalesce any number of Draw samples into one native update per framework tick.
        nextPoll = Math.Min(nextPoll, Environment.TickCount64);
    }

    private void CancelPointer()
    {
        proxyActive = false;
        if (dragging) { dragging = false; Save(); }
        ReleaseCursor();
    }

    // Keep the known-good interactive input. Only cursor presentation is changed.
    // A lease spans draw frames so the backend cannot immediately replace the cursor.
    private void UpdateCursorLease(bool hovered)
    {
        if (!hovered || cursorFault) { ReleaseCursor(); return; }
        cursorLeaseUntil = Environment.TickCount64 + CursorLeaseMs;
        if (cursorLease) return;
        try
        {
            cursorLease = true; // cleanup also covers partial acquisition
            cursorHandoff = true;
            // OverrideGameCursor controls the game-cursor interception in Dalamud.
            // NoMouseCursorChange independently asks ImGui not to set OS shapes.
            if (Pi.UiBuilder.OverrideGameCursor)
            {
                changedCursorOverride = true;
                Pi.UiBuilder.OverrideGameCursor = false;
            }
            var io = ImGui.GetIO();
            if ((io.ConfigFlags & ImGuiConfigFlags.NoMouseCursorChange) == 0)
            {
                changedNoMouseCursorChange = true;
                io.ConfigFlags |= ImGuiConfigFlags.NoMouseCursorChange;
            }
            AddonEvents.SetCursor(AddonCursorType.Clickable);
            // A cached native cursor type may match even though the OS shape is
            // still visible. Refresh after the draw/capture transition and once
            // more 100ms later. Never force the cursor continuously.
            cursorRefreshRemaining = 2;
            nextCursorRefresh = Environment.TickCount64;
        }
        catch (Exception ex)
        {
            cursorFault = true;
            ReleaseCursor();

            Log.Error(ex, "Native cursor request failed.");
        }
    }

    // Framework thread only, independent of native HUD traversal and polling.
    private void RefreshNativeCursor(long now)
    {
        if (!cursorLease || !cursorHandoff || cursorRefreshRemaining <= 0) return;
        cursorRefreshRemaining--;
        nextCursorRefresh = now + 100;
        try
        {
            var stage = AtkStage.Instance();
            if (stage == null) return;
            stage->AtkCursor.SetCursorType((AtkCursor.CursorType)AddonCursorType.Clickable, true);
        }
        catch (Exception ex)
        {
            cursorFault = true;
            ReleaseCursor();

            Log.Error(ex, "Native cursor refresh failed.");
        }
    }

    private void ReleaseCursor()
    {
        if (!cursorLease && !cursorHandoff) return;
        cursorLease = false;
        cursorLeaseUntil = 0;
        cursorRefreshRemaining = 0;
        nextCursorRefresh = 0;
        try { AddonEvents.ResetCursor(); }
        catch (Exception ex) { cursorFault = true; Log.Error(ex, "Native cursor release failed."); }
        finally
        {
            // Restore just the flag we added, preserving every unrelated ImGui flag.
            // Draw and framework callbacks run on the game thread; Dispose schedules
            // this cleanup on the framework thread before restoring native nodes.
            try
            {
                if (changedNoMouseCursorChange && Pi.UiBuilder.UiPrepared)
                {
                    var io = ImGui.GetIO();
                    io.ConfigFlags &= ~ImGuiConfigFlags.NoMouseCursorChange;
                }
            }
            catch (Exception ex) { cursorFault = true; Log.Error(ex, "Could not restore ImGui cursor flag."); }
            finally
            {
                changedNoMouseCursorChange = false;
                RestoreCursorOverride();
                cursorHandoff = false;
            }
        }
    }

    private void RestoreCursorOverride()
    {
        if (!changedCursorOverride) return;
        try
        {
            if (!Pi.UiBuilder.OverrideGameCursor) Pi.UiBuilder.OverrideGameCursor = true;
        }
        catch (Exception ex) { cursorFault = true; Log.Error(ex, "Could not restore Dalamud cursor override."); }
        finally { changedCursorOverride = false; }
    }

    private void RestoreOnUnload()
    {
        lock (gate)
        {
            ReleaseCursor();
            RestoreNative();
        }
    }

    public void Dispose()
    {
        Pi.UiBuilder.Draw -= Draw;
        windowSystem.RemoveAllWindows();
        Pi.UiBuilder.OpenConfigUi -= OpenMenu;
        Pi.UiBuilder.OpenMainUi -= OpenMenu;
        if (shortCommandRegistered) Commands.RemoveHandler(ShortCommand);
        if (commandRegistered) Commands.RemoveHandler(Command);
        Framework.Update -= OnUpdate;
        Lifecycle.UnregisterListener(OnFinalize);
        Lifecycle.UnregisterListener(OnSetup);
        lock (gate) { disposed = true; clickPending = false; expectedLock = null; }
        Save();
        // Cleanup on the framework thread. A bounded wait avoids hanging on shutdown.
        try
        {
            if (Framework.IsInFrameworkUpdateThread) RestoreOnUnload();
            else if (!Framework.IsFrameworkUnloading)
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                Framework.RunOnTick(RestoreOnUnload, cancellationToken: cts.Token).Wait(cts.Token);
            }
        }
        catch (Exception ex) { Log.Warning($"Could not restore padlock/cursor on unload: {ex.Message}. Restart the game if necessary."); }
        finally
        {
            // Even if framework cleanup cannot run during shutdown, do not leave
            // the public backend override disabled. Avoid ImGui pointer access here.
            lock (gate)
            {
                RestoreCursorOverride();
                if (changedNoMouseCursorChange && !Framework.IsFrameworkUnloading)
                    Log.Warning("Cursor flag cleanup did not run. Restart the game if the OS cursor no longer changes normally.");
            }
        }
    }
}

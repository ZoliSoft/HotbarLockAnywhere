using System;
using System.Numerics;
using System.Threading;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Game.Command;
using Dalamud.Game.Config;
using Dalamud.Interface.Windowing;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;

namespace HotbarLockAnywhere;

/// <summary>
/// Entry point: services, commands, user actions, scheduling and unload.
/// The other parts of this class:
///   Plugin.Native.cs   - reads and changes the game's padlock nodes (framework thread)
///   Plugin.Overlay.cs  - click and drag overlays (draw)
///   Plugin.Hotkeys.cs  - shortcut detection and recording
///   Plugin.Settings.cs - settings window
/// </summary>
public sealed unsafe partial class Plugin : IDalamudPlugin
{
    private const string Command = "/hotbarlock";
    private const string ShortCommand = "/law";
    private const int IdlePollMs = 1000;
    // How soon to look again after a change, once the game has had time to process it.
    // The frame count matters when a single frame takes longer than the delay.
    private const int FollowUpMs = 100;
    private const int FollowUpFrames = 2;

    [PluginService] internal static IDalamudPluginInterface Pi { get; private set; } = null!;
    [PluginService] internal static IKeyState KeyState { get; private set; } = null!;
    [PluginService] internal static IGameGui GameGui { get; private set; } = null!;
    [PluginService] internal static IFramework Framework { get; private set; } = null!;
    [PluginService] internal static IAddonLifecycle Lifecycle { get; private set; } = null!;
    [PluginService] internal static ICommandManager Commands { get; private set; } = null!;
    [PluginService] internal static IGameConfig GameConfig { get; private set; } = null!;
    [PluginService] internal static IAddonEventManager AddonEvents { get; private set; } = null!;
    [PluginService] internal static IPluginLog Log { get; private set; } = null!;

    private readonly bool commandRegistered, shortCommandRegistered;
    private readonly Configuration config;
    private readonly WindowSystem windowSystem = new() { Namespace = "HotbarLockAnywhere" };
    private readonly SettingsWindow settingsWindow;
    private readonly NativeCursor cursor = new();

    private readonly PadlockTarget hotbarTarget = new(PadlockKind.Hotbar, "Hotbar 1", "_ActionBar", UiConfigOption.HotbarLock);
    private readonly PadlockTarget crossTarget = new(PadlockKind.Cross, "Cross hotbar", "_ActionCross", UiConfigOption.HotbarCrossLock);
    private readonly PadlockTarget[] targets;

    // Guards all state shared by the draw, framework, lifecycle and unload callbacks.
    private readonly object gate = new();
    private bool faulted, disposed;
    // Edit mode never persists across loads.
    private volatile bool menuOpen, editing;

    // Only cheap scheduling checks run on every framework tick; native work waits for one of these.
    private bool urgent = true;
    // The follow-up is a one-shot timer that other updates do not cancel.
    private long nextPoll, followUpAt;
    private int followUpFramesLeft;

    public Plugin()
    {
        config = Pi.GetPluginConfig() as Configuration ?? new Configuration();
        config.Normalize();
        targets = [hotbarTarget, crossTarget];
        settingsWindow = new SettingsWindow(this);
        windowSystem.AddWindow(settingsWindow);
        commandRegistered = Commands.AddHandler(Command, new CommandInfo(OnCommand) { HelpMessage = "Open settings. Subcommands: reset, move, hide, show, toggle." });
        shortCommandRegistered = Commands.AddHandler(ShortCommand, new CommandInfo(OnCommand) { HelpMessage = "Hotbar Lock Anywhere settings. Alias of /hotbarlock." });
        if (!commandRegistered) Log.Warning("Could not register /hotbarlock; the command may already be in use.");
        if (!shortCommandRegistered) Log.Warning("Could not register /law; use /hotbarlock or the plugin settings button instead.");
        foreach (var target in targets)
        {
            Lifecycle.RegisterListener(AddonEvent.PreFinalize, target.AddonName, OnFinalize);
            Lifecycle.RegisterListener(AddonEvent.PostSetup, target.AddonName, OnSetup);
            Lifecycle.RegisterListener(AddonEvent.PreDraw, target.AddonName, OnPreDraw);
        }
        Lifecycle.RegisterListener(AddonEvent.PostRequestedUpdate, crossTarget.AddonName, OnCrossRefresh);
        Framework.Update += OnUpdate;
        Pi.UiBuilder.Draw += Draw;
        Pi.UiBuilder.OpenConfigUi += OpenMenu;
        Pi.UiBuilder.OpenMainUi += OpenMenu;
        Log.Information($"Hotbar Lock Anywhere v{typeof(Plugin).Assembly.GetName().Version?.ToString(3)} loaded.");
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

    // User actions, shared by the commands, settings window and hotkeys.

    private void OpenMenu()
    {
        menuOpen = true;
        lock (gate) urgent = true;
    }

    private void TogglePlacement()
    {
        lock (gate)
        {
            if (disposed || faulted) return;
            if (editing) { FinishEditing(); return; }
            CancelInteractions();
            editing = true;
            if (!config.PadlockHidden) return;
            config.PadlockHidden = false;
            Save();
        }
    }

    private void FinishEditing()
    {
        lock (gate)
        {
            editing = false;
            CancelPointers();
            urgent = true;
            Save();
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
            CancelInteractions();
            if (hidden) editing = false;
            config.PadlockHidden = hidden;
            Save();
        }
    }

    // Restores both padlocks to their native position and visibility.
    private void Reset()
    {
        lock (gate)
        {
            CancelInteractions();
            editing = false;
            pendingHotkey = HotkeyAction.None;
            foreach (var target in targets) config.SetOffset(target.Kind, Vector2.Zero);
            config.PadlockHidden = false;
            Save();
        }
    }

    // Common start of every action that changes the mode: no drag, click or cursor
    // survives it, and the native side is updated on the next framework tick.
    private void CancelInteractions()
    {
        CancelPointers();
        foreach (var target in targets) target.ClearInteraction();
        urgent = true;
    }

    private void Save()
    {
        lock (gate)
        {
            try { Pi.SavePluginConfig(config); }
            catch (Exception ex) { Log.Error(ex, "Could not save the configuration."); }
        }
    }

    private void OnFinalize(AddonEvent type, AddonArgs args)
    {
        lock (gate)
        {
            foreach (var target in targets)
                if (target.AddonName == args.AddonName) ForgetNative(target);
            pendingHotkey = HotkeyAction.None;
        }
    }

    private void OnSetup(AddonEvent type, AddonArgs args)
    {
        // PreFinalize and the identity check own baseline invalidation. A repeated
        // setup on the same instance must not mistake our offset for native layout.
        lock (gate)
        {
            foreach (var target in targets)
                if (target.AddonName == args.AddonName && !target.IsTracked) ScheduleFollowUp(Environment.TickCount64);
        }
    }

    private void OnUpdate(IFramework framework)
    {
        lock (gate)
        {
            if (disposed || faulted) return;
            long now = Environment.TickCount64;
            if (followUpFramesLeft > 0) followUpFramesLeft--;
            cursor.Tick(now);
            ProcessHotkey(now);
            if (!IsNativeUpdateDue(now)) return;
            bool immediate = urgent;
            urgent = false;
            if (IsFollowUpDue(now)) followUpAt = 0;
            nextPoll = now + (AnyInteractionPending() ? FollowUpMs : IdlePollMs);
            try { foreach (var target in targets) UpdateNative(target, now, immediate); }
            catch (Exception ex)
            {
                faulted = true;
                cursor.Release();
                foreach (var target in targets) target.ClearOverlay();
                Log.Error(ex, "Padlock update failed; native updates stopped. Disable/re-enable the plugin after checking compatibility.");
                try { RestoreNative(); }
                catch (Exception restoreError) { Log.Error(restoreError, "Padlock restore failed."); }
            }
        }
    }

    // Runs every framework tick, so it must stay cheap and allocation-free.
    private bool IsNativeUpdateDue(long now)
    {
        if (urgent || IsFollowUpDue(now)) return true;
        // Completely dormant at the stock position with no menu or edit.
        bool active = editing || menuOpen || AnyInteractionPending() || config.ChangesHud ||
            Array.Exists(targets, static target => target.OwnsNativeChange);
        if (!active) return false;
        return now >= nextPoll || Array.Exists(targets, static target => target.ClickPending);
    }

    private void ScheduleFollowUp(long now)
    {
        followUpAt = now + FollowUpMs;
        followUpFramesLeft = FollowUpFrames;
    }

    private bool IsFollowUpDue(long now) => followUpAt != 0 && followUpFramesLeft == 0 && now >= followUpAt;

    private bool AnyInteractionPending() => Array.Exists(targets, static target => target.HasPendingInteraction);

    public void Dispose()
    {
        Pi.UiBuilder.Draw -= Draw;
        windowSystem.RemoveAllWindows();
        Pi.UiBuilder.OpenConfigUi -= OpenMenu;
        Pi.UiBuilder.OpenMainUi -= OpenMenu;
        if (shortCommandRegistered) Commands.RemoveHandler(ShortCommand);
        if (commandRegistered) Commands.RemoveHandler(Command);
        Framework.Update -= OnUpdate;
        Lifecycle.UnregisterListener(OnFinalize, OnSetup, OnPreDraw, OnCrossRefresh);
        lock (gate)
        {
            disposed = true;
            foreach (var target in targets) target.ClearInteraction();
        }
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
        finally { lock (gate) cursor.ReleaseWithoutImGui(); }
    }

    private void RestoreOnUnload()
    {
        lock (gate)
        {
            cursor.Release();
            RestoreNative();
        }
    }
}

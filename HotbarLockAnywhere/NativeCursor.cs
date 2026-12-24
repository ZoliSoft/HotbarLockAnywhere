using System;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.Addon.Events;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace HotbarLockAnywhere;

/// <summary>
/// Shows the game's own hand cursor while the mouse is over a padlock overlay.
/// Doing so means borrowing two shared Dalamud/ImGui settings, which are always
/// returned on release. Callers hold the plugin gate. Any failure disables the
/// cursor for the session; clicking and dragging keep working without it.
/// </summary>
internal sealed unsafe class NativeCursor
{
    private const int LeaseMs = 350;
    private const int RefreshIntervalMs = 100;
    private const int RefreshCount = 2;

    private bool held, faulted;
    private long leaseUntil;
    private bool changedCursorOverride, changedNoMouseCursorChange;
    private int refreshesRemaining;
    private long nextRefresh;

    /// <summary>Call once per drawn frame, after every padlock has been drawn.</summary>
    public void Update(bool hovered)
    {
        if (!hovered || faulted) { Release(); return; }
        // The lease spans draw frames so the backend cannot immediately replace the cursor.
        leaseUntil = Environment.TickCount64 + LeaseMs;
        if (!held) Acquire();
    }

    /// <summary>Framework thread. Releases an expired lease and applies due refreshes.</summary>
    public void Tick(long now)
    {
        if (!held) return;
        if (Plugin.GameGui.GameUiHidden || now >= leaseUntil) Release();
        else if (refreshesRemaining > 0 && now >= nextRefresh) Refresh(now);
    }

    public void Release()
    {
        if (!held) return;
        held = false;
        refreshesRemaining = 0;
        try { Plugin.AddonEvents.ResetCursor(); }
        catch (Exception ex) { Fail(ex, "Native cursor release failed."); }
        RestoreImGuiFlag();
        RestoreCursorOverride();
    }

    /// <summary>
    /// Last resort when framework cleanup could not run during unload: never leave
    /// the cursor override disabled. Avoids ImGui pointer access.
    /// </summary>
    public void ReleaseWithoutImGui()
    {
        RestoreCursorOverride();
        if (changedNoMouseCursorChange && !Plugin.Framework.IsFrameworkUnloading)
            Plugin.Log.Warning("Cursor flag cleanup did not run. Restart the game if the OS cursor no longer changes normally.");
    }

    private void Acquire()
    {
        held = true; // Set first so that Release also cleans up a partial acquisition.
        try
        {
            // OverrideGameCursor controls the game-cursor interception in Dalamud.
            // NoMouseCursorChange independently asks ImGui not to set OS shapes.
            if (Plugin.Pi.UiBuilder.OverrideGameCursor)
            {
                changedCursorOverride = true;
                Plugin.Pi.UiBuilder.OverrideGameCursor = false;
            }
            var io = ImGui.GetIO();
            if ((io.ConfigFlags & ImGuiConfigFlags.NoMouseCursorChange) == 0)
            {
                changedNoMouseCursorChange = true;
                io.ConfigFlags |= ImGuiConfigFlags.NoMouseCursorChange;
            }
            Plugin.AddonEvents.SetCursor(AddonCursorType.Clickable);
            // A cached native cursor type may match even though the OS shape is still
            // visible. Refresh after the draw/capture transition and once more shortly
            // after. Never force the cursor continuously.
            refreshesRemaining = RefreshCount;
            nextRefresh = Environment.TickCount64;
        }
        catch (Exception ex)
        {
            Release();
            Fail(ex, "Native cursor request failed.");
        }
    }

    private void Refresh(long now)
    {
        refreshesRemaining--;
        nextRefresh = now + RefreshIntervalMs;
        try
        {
            var stage = AtkStage.Instance();
            if (stage != null) stage->AtkCursor.SetCursorType((AtkCursor.CursorType)AddonCursorType.Clickable, true);
        }
        catch (Exception ex)
        {
            Release();
            Fail(ex, "Native cursor refresh failed.");
        }
    }

    // Removes only the flag we added, preserving every unrelated ImGui flag. Draw and
    // framework callbacks share the game thread, and unloading releases on that thread too.
    private void RestoreImGuiFlag()
    {
        if (!changedNoMouseCursorChange) return;
        changedNoMouseCursorChange = false;
        try
        {
            if (!Plugin.Pi.UiBuilder.UiPrepared) return;
            var io = ImGui.GetIO();
            io.ConfigFlags &= ~ImGuiConfigFlags.NoMouseCursorChange;
        }
        catch (Exception ex) { Fail(ex, "Could not restore ImGui cursor flag."); }
    }

    private void RestoreCursorOverride()
    {
        if (!changedCursorOverride) return;
        changedCursorOverride = false;
        try { Plugin.Pi.UiBuilder.OverrideGameCursor = true; }
        catch (Exception ex) { Fail(ex, "Could not restore Dalamud cursor override."); }
    }

    private void Fail(Exception ex, string message)
    {
        faulted = true;
        Plugin.Log.Error(ex, message);
    }
}

# 1.0.1 release candidate — acceptance tests

Build against API 15 with zero errors. Retain v1.0.0 or the locally verified v0.2.0 as a recovery build. Use only one enabled version. Test with the existing config and (optionally, after backing up the config) a fresh config.

## UI and keyboard

- [ ] `/law` and `/hotbarlock` open a compact settings window. Unlock/Lock, Reset, Hide/Show are on one row. No diagnostic/compatibility/performance sections.
- [ ] Existing position, visibility and hotkeys carry over. New users begin with unbound shortcuts.
- [ ] Click the first binding button; press an unused F-key. It saves and displays the selected key. Recording itself does not execute either shortcut.
- [ ] Record Ctrl+Shift+F10 for visibility. Modifier-only presses do not commit a binding. Esc cancels without changing the old binding, closing settings, or opening the native game menu. Test with an existing binding and with an unbound action. Hold Escape for several frames, release it, then press again: normal window closing resumes. With settings closed, Escape opens/closes the native game menu normally. Clicking the recording button again also cancels. Clear unbinds it.
- [ ] Try assigning the same combination to both actions. It is rejected, the original binding is retained and the recorder accepts a different combination after release.
- [ ] Holding a primary key does not repeatedly toggle. Release and press again to toggle once more. Extra modifiers do not match. Same primary key with different modifier combinations invokes the intended action.
- [ ] Test both hotkeys with settings open and closed. Close settings while recording, reopen and verify no capture is active.
- [ ] While typing in chat or another game text box, neither shortcut activates. After releasing keys and leaving the text field, shortcuts work. Confirm switching to another application does not execute shortcuts in FFXIV.
- [ ] Game bindings are not consumed: choose unused combinations. Test a quick tap and normal press, repeated presses and modifiers. Test after Alt-Tab.
- [ ] Restart the game; new assignments persist.

## Padlock regression

- [ ] Native hand cursor stays visible over relocated lock, including during movement. Cursor returns on exit and after hiding/resetting, Alt-Tab, addon changes and unload. Other UI/plugin cursor behavior is normal.
- [ ] Drag outline follows the pointer; native padlock follows closely. Click lock/unlock after placement. Actual hotbars become draggable only when the game lock is unlocked.
- [ ] Hide/show restores placement and does not toggle the game's lock state. Hidden padlock has no interactive proxy. Unlock placement reveals it; Hide ends editing.
- [ ] Reset restores position and visibility without changing shortcuts. Disable/re-enable restores native position/cursor then reapplies saved placement.
- [ ] Verify zone transitions, job changes, HUD layout, scaling/resolution changes, and no stutter at stock or relocated positions. The one-second idle watchdog remains; no diagnostic counters are exposed.

## Platforms and installation

Repeat the above on API 15 under native Windows and supported Wine/Proton installations, including X11 and Wayland if available. Test dev-location addition and enable/re-enable. A transient CheapLoc null-key error is not considered fixed until reproduced/diagnosed; record version, log and steps if it recurs. No OS compatibility claim is certified by source inspection alone.

## Release checks

- [ ] Verify ZoliSoft author, 1.0.1 assembly version, /law description and icon URL in the generated JSON manifest.
- [ ] Generate and commit packages.lock.json from the actual Release build.
- [ ] Verify `build/images/icon.png` matches `images/icon.png`; restart the game if the development installer has cached the previous icon. Verify icon on the public repository and in the installer; confirm the new handmade ZoliSoft artwork is displayed.
- [ ] Verify the migrated WindowSystem settings window: open via commands and plugin settings button; close via X and Escape; Escape cancels recording first; closing during placement relocks; verify window focus and pinning behavior.
- [x] MIT license present in repository. Verify third-party obligations before submission.
- [ ] Author review and platform testing; write own AI disclosure and PR text.

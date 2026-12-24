# Hotbar Lock Anywhere

<p><img src="images/icon.png" alt="Wireframe padlock" width="96" height="96"></p>

**ZoliSoft · v1.1.0 · Dalamud API 15**

If you appreciate my efforts, please consider supporting through tips!

[![Support ZoliSoft on Ko-fi](https://ko-fi.com/img/githubbutton_sm.svg)](https://ko-fi.com/zolisoft)

Move the native Hotbar 1 and cross hotbar padlocks anywhere on your HUD, hide them when you do not need them, and configure hotkeys for placement and visibility. Version 1.1.0 adds cross hotbar (gamepad mode) support. The plugin is under review for the official Dalamud repository and is not available there yet.

## Usage

Open `/law` (or `/hotbarlock`). Select **Unlock**, drag the padlock, then select **Lock** to prevent accidental movement. **Reset** restores the native position and visibility; **Hide / Show** toggles visibility. Click a hotkey binding and press a key or Ctrl/Shift/Alt combination. Escape cancels, Clear unbinds. Use shortcuts that do not overlap game bindings. Placement locking and visibility do not change the game's hotbar lock state.

### Cross hotbar and gamepad mode

The cross hotbar has its own native padlock, separate from Hotbar 1. Each padlock keeps its own saved position and toggles its own game lock setting. The plugin follows whichever bars are on screen, so there is nothing to switch when changing between gamepad and keyboard/mouse mode; if both bars are visible, both padlocks can be placed. The settings window lists the padlocks currently on screen. **Hide / Show** and **Reset** apply to both. Dragging a padlock, and clicking one after it has been moved, requires a mouse.

Additional commands: `/law move`, `/law hide`, `/law show`, `/law toggle`, `/law reset`.

## Build and test

Requires .NET 10 SDK and Dalamud API 15 development assemblies. Run `bash build.sh` on Linux or `./build.ps1` on Windows. Both scripts build the Release configuration to `build/`. Add the generated DLL in `/xlsettings` > Experimental > Dev Plugin Locations. Enable only one version at a time.

## Development status

The plugin uses native UI nodes with a small interactive hit target and a scoped native cursor handoff. It uses a throttled HUD watchdog, a small position check before each hotbar draw, and existing keyboard state rather than background threads or global hooks.

### Code layout

| File | Responsibility |
|---|---|
| `Plugin.cs` | Services, commands, user actions, update scheduling, load and unload |
| `Plugin.Native.cs` | Reads and changes the game's padlock nodes (framework and addon callbacks only) |
| `Plugin.Overlay.cs` | Click and drag overlays |
| `Plugin.Hotkeys.cs` | Shortcut detection and recording |
| `Plugin.Settings.cs` | Settings window |
| `PadlockTarget.cs` | State and native lookup for one padlock; one instance per hotbar |
| `NativeCursor.cs` | Borrows and returns the game's hand cursor |
| `HotkeyBinding.cs` | Key and modifier type, supported keys, display names |
| `Geometry.cs` | Shared position helpers |
| `Configuration.cs` | Saved settings and their validation |

The ImGui draw callback never touches native pointers: it queues clicks and offsets, and the framework update validates and applies them.

## License and security

Licensed under [MIT](LICENSE). Report security concerns privately as described in [SECURITY.md](SECURITY.md). Installer artwork by ZoliSoft.

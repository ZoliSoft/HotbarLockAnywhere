# Hotbar Lock Anywhere

<p><img src="images/icon.png" alt="Wireframe padlock" width="96" height="96"></p>

**ZoliSoft · v1.0.1 release candidate · Dalamud API 15**

If you appreciate my efforts, please consider supporting through tips!

[![Support ZoliSoft on Ko-fi](https://ko-fi.com/img/githubbutton_sm.svg)](https://ko-fi.com/zolisoft)

Move the native Hotbar 1 padlock anywhere on your HUD, hide it when you do not need it, and configure hotkeys for placement and visibility. The previous functional baseline passed local X11/Proton testing. Version 1.0.1 adds the author-created installer icon and migrates the configuration window to Dalamud WindowSystem. This revision requires regression testing; official distribution is not yet active.

## Usage

Open `/law` (or `/hotbarlock`). Select **Unlock**, drag the padlock, then select **Lock** to prevent accidental movement. **Reset** restores the native position and visibility; **Hide / Show** toggles visibility. Click a hotkey binding and press a key or Ctrl/Shift/Alt combination. Escape cancels, Clear unbinds. Use shortcuts that do not overlap game bindings. Placement locking and visibility do not change the game's hotbar lock state.

Additional commands: `/law move`, `/law hide`, `/law show`, `/law toggle`, `/law reset`.

## Build and test

Requires .NET 10 SDK and Dalamud API 15 development assemblies. Run `bash build.sh` on Linux or `./build.ps1` on Windows. Both scripts build the Release configuration to `build/`. Add the generated DLL in `/xlsettings` > Experimental > Dev Plugin Locations. Enable only one version at a time. See [TESTING.md](TESTING.md) for the regression checklist and [PUBLISHING.md](PUBLISHING.md) for release steps.

## Development status

The plugin uses native UI nodes with a small interactive hit target and a scoped native cursor handoff. It uses a throttled HUD watchdog and existing keyboard state rather than background threads or global hooks.

## License and security

Licensed under [MIT](LICENSE). Report security concerns privately as described in [SECURITY.md](SECURITY.md). Installer artwork by ZoliSoft.

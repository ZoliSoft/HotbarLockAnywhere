# Hotbar Lock Anywhere

<p><img src="images/icon.png" alt="Wireframe padlock" width="96" height="96"></p>

**ZoliSoft · v1.0.0 release candidate · Dalamud API 15**

Move the native Hotbar 1 padlock anywhere on your HUD, hide it when you do not need it, and configure hotkeys for placement and visibility. This release candidate preserves the functionality of v0.2.0, which passed local X11/Proton testing. Public distribution is not yet active.

## Usage

Open `/law` (or `/hotbarlock`). Select **Unlock**, drag the padlock, then select **Lock** to prevent accidental movement. **Reset** restores the native position and visibility; **Hide / Show** toggles visibility. Click a hotkey binding and press a key or Ctrl/Shift/Alt combination. Escape cancels, Clear unbinds. Use shortcuts that do not overlap game bindings. Placement locking and visibility do not change the game's hotbar lock state.

Additional commands: `/law move`, `/law hide`, `/law show`, `/law toggle`, `/law reset`.

## Build and test

Requires .NET 10 SDK and Dalamud API 15 development assemblies. Run `bash build.sh` on Linux or `./build.ps1` on Windows. Both scripts build the Release configuration to `build/`. Add the generated DLL in `/xlsettings` > Experimental > Dev Plugin Locations. Enable only one version at a time. See [TESTING.md](TESTING.md) for the regression checklist and [PUBLISHING.md](PUBLISHING.md) for release steps.

## Development status

The plugin uses native UI nodes with a small interactive hit target and a scoped native cursor handoff. It uses a throttled HUD watchdog and existing keyboard state rather than background threads or global hooks. Local v0.2.0 testing succeeded on X11/Proton; native Windows and other Wine/Proton installations still require validation. The v1.0.0 branding/packaging build has not been compiled or tested yet.

## Transparency and licensing

ChatGPT substantially assisted implementation, debugging, documentation and the geometric installer icon. The developer specified behavior and performed iterative local builds and regression tests. The developer must personally review the code and choose a license before publication. The icon is an AI-assisted vector draft; its SVG source is included. No official Dalamud acceptance or Square Enix endorsement is claimed. Use of third-party tools carries account risk.

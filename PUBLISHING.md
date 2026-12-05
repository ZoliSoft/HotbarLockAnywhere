# Official Dalamud publication checklist

The public source repository is https://github.com/ZoliSoft/HotbarLockAnywhere. The current target is API 15 / .NET 10. This is a pre-submission checklist, not an approval or a claim of cross-platform verification.

## 1. Review the release candidate

- [ ] Review all source personally, including pointer lifetime, native UI restoration, scheduler, hotkey capture, game input guards and shared cursor flags. Verify that you can explain each implementation and maintain it after game updates.
- [ ] Review the [AI usage policy](https://dalamud.dev/plugin-publishing/ai-policy/). The maintainer must write their own disclosure and submission PR description. The installer icon in v1.0.1 is handmade by ZoliSoft. The D17 manifest must include a `[plugin.ai_disclosure]` block with the accurate `assets` boolean, `code` level and human-written `context` text. Do not submit a placeholder. The maintainer must determine and disclose the code assistance level honestly. Ask the approval team about eligibility before filing if uncertain.
- [x] MIT license committed by ZoliSoft. Check any third-party obligations before submission.
- [x] SECURITY.md committed by ZoliSoft. Verify private vulnerability reporting is enabled.
- [ ] Review [restrictions](https://dalamud.dev/plugin-publishing/restrictions/) and [technical considerations](https://dalamud.dev/plugin-development/technical-considerations/). The plugin changes only local HUD placement/visibility and responds to explicit user input; reviewers make the final determination.
- [ ] Verify the settings window migration to Dalamud WindowSystem: `/law`, plugin settings button, Escape, close button, pinning, key recording (Escape cancels recording before closing the window), and closing while placement is unlocked. Verify all existing behaviors in TESTING.md, especially native cursor restoration and click/drag interaction. HUD interaction overlays remain separate from the settings window.
- [ ] Test the exact release source on the known X11/Proton setup and ideally native Windows and other Wine/Proton configurations. Record actual environment and observed results; do not mark untested platforms as passing.
- [ ] Use `/xldev` > Plugins > Open Plugin Stats to check overhead while idle, dragging, hovering, hiding, and with hotkeys configured. Check plugin disable/re-enable, UI scale, resolution, HUD layouts, zone changes, logout, Alt-Tab and other cursor-sensitive plugins.
- [ ] Confirm the [live API level](https://dalamud.dev/versions/) and corresponding SDK. Current baseline uses SDK 15.0.0. Do not change API labels without rebuilding/testing.
- [ ] Run `bash build.sh` or `./build.ps1`, then inspect `build/HotbarLockAnywhere.json` for author, name, version, API, description and repository URL. Verify the generated dependency lock file is committed. Confirm a subsequent `dotnet restore HotbarLockAnywhere/HotbarLockAnywhere.csproj --locked-mode` succeeds using the local SDK/assembly setup.
- [ ] Confirm the icon is a square PNG within 64–512 px and the original author-created artwork. Optional installer screenshots must follow D17 dimensions and naming requirements.
- [ ] Inspect `git status`, `git diff` and `git diff --cached` before committing. Do not commit secrets, local paths, build output, binaries, or personal data. Review, commit and push the exact tested source. Obtain its 40-character SHA using `git rev-parse HEAD`.

## 2. Prepare D17 testing submission

Read the [submission process](https://dalamud.dev/plugin-publishing/submission/) and [D17 repository instructions](https://github.com/goatcorp/DalamudPluginsD17). Fork D17 under ZoliSoft. Create one branch for this plugin only. Place the following files under `testing/live/HotbarLockAnywhere/`:

- `manifest.toml` (D17 source pointer)
- `images/icon.png` (copy the reviewed PNG from the exact source commit)

Manifest schema (replace the placeholder with the **final tested and pushed** source commit SHA):

```toml
[plugin]
repository = "https://github.com/ZoliSoft/HotbarLockAnywhere.git"
commit = "REPLACE_WITH_FINAL_TESTED_COMMIT_SHA"
owners = ["ZoliSoft"]
project_path = "HotbarLockAnywhere"
changelog = "Initial release: customizable hotbar padlock placement, visibility and hotkeys."
```

Add the required `[plugin.ai_disclosure]` table to the manifest using the current AI policy. Write the disclosure yourself, including the context field. The sample above is intentionally incomplete until the maintainer supplies this information.

Open the D17 PR personally with your own human-written description and AI-use disclosure. Include actual testing results and respond to reviewer questions. D17 builds the plugin from the public source commit. A separately uploaded DLL or source ZIP is not the submission. Reviewers may request changes or decline inclusion; do not represent the plugin as approved while review is pending.

## 3. Promote after testing

If accepted into testing, verify installation from the official testing channel and collect user feedback. After any required changes and successful testing, submit a new PR to promote the manifest to `stable/HotbarLockAnywhere/`, following the then-current D17 instructions. Stable distribution requires approval. For updates, submit the new tested source commit hash and accurate changelog in a new D17 PR.

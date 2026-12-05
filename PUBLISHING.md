# Publishing checklist — v1.0.0

## 1. Review and prepare the source

- Review the C# source personally (including native pointer lifetime, input capture, fallback key state and shared cursor flag restoration). Confirm you can explain and maintain it. Dalamud requires meaningful human involvement and human-written AI disclosures/PR descriptions. See https://dalamud.dev/plugin-publishing/ai-policy/. Given AI implemented most code under the developer's direction, Copilot is the likely disclosure category; verify against your own contributions. Do not hide the AI-assisted icon; replace it with a manually designed icon if desired and update the description truthfully.
- Choose a license before publication. MIT is a possible permissive license, subject to review of any third-party code and terms. No license has been selected on your behalf.
- Review https://dalamud.dev/plugin-publishing/restrictions/ and the D17 README. The settings menu currently draws directly with ImGui; the D17 technical criteria ask for regular settings windows to use Dalamud's Windowing API. Migrate/test that separately or ask reviewers whether the existing implementation is acceptable. Do not claim cross-platform verification until completed.
- Confirm the current live Dalamud API and corresponding SDK before submission. The tested baseline targets API 15 and SDK 15.0.0; do not change API labels without recompilation/testing.
- Run `bash build.sh` (Linux) or `./build.ps1` (Windows). Inspect `build/HotbarLockAnywhere.json` for author ZoliSoft, name, assembly version, API and icon URL. The SDK uses DalamudPackager. RestorePackagesWithLockFile is enabled; commit the actual generated `HotbarLockAnywhere/packages.lock.json` after a successful Release build. Do not invent a lock file. Test fresh and existing settings. Check icon after the repository is published.

## 2. Publish source to GitHub

Create an empty public repository at https://github.com/new under ZoliSoft named HotbarLockAnywhere. Do not initialize it with a README, license or gitignore if using this source bundle. Then in this extracted directory, after completing review and selecting a license:

```sh
git init -b main
git add .
git status
git commit -m "Prepare Hotbar Lock Anywhere v1.0.0"
git remote add origin https://github.com/ZoliSoft/HotbarLockAnywhere.git
git push -u origin main
git rev-parse HEAD
```

Authenticate GitHub locally using your normal Git credential setup. Review staged files for private paths, secrets and generated binaries before committing. Build/obj/bin output is ignored. The URL fields in the project assume this exact repository name and main branch. They will not resolve until published. GitHub source is not itself an installable plugin. A GitHub release tag or binary is optional for the official D17 workflow.

## 3. Submit to official Dalamud testing channel

Official instructions: https://dalamud.dev/plugin-publishing/submission/ and https://github.com/goatcorp/DalamudPluginsD17. Fork D17, create a new branch and add `testing/live/HotbarLockAnywhere/manifest.toml` and `testing/live/HotbarLockAnywhere/images/icon.png`. Copy `images/icon.png` from this repository after author review. Use the exact public source commit SHA (not a placeholder) in the manifest. Example structure:

```toml
[plugin]
repository = "https://github.com/ZoliSoft/HotbarLockAnywhere.git"
commit = "REPLACE_WITH_ACTUAL_40_CHARACTER_COMMIT_SHA"
owners = ["ZoliSoft"]
project_path = "HotbarLockAnywhere"
changelog = "Initial release: customizable hotbar padlock placement, visibility and hotkeys."
```

Open the pull request yourself with a human-written description and accurate AI-use disclosure. Do not submit until you have completed author review and the release checks. D17 builds from the specified source commit and reviews technical compliance and functionality. New plugins start in testing; after approval and successful testing, submit a new PR moving/copying the manifest directory to `stable/HotbarLockAnywhere/` per the current guidelines. Stable approval is not guaranteed. Users can then find the plugin through `/xlplugins` without adding a custom repository.

## 4. Optional independent distribution

If you choose to run a separate custom repository, follow https://dalamud.dev/plugin-publishing/custom-repositories/. It requires a publicly hosted repository JSON and a downloadable plugin binary ZIP, not the source ZIP. Use the actual generated manifest/packager output, and verify install/update/uninstall with a clean Dalamud profile. Disclose AI involvement and do not represent this route as official approval. No custom repo index or binary release is live yet.

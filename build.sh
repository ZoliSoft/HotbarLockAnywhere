#!/usr/bin/env bash
set -euo pipefail
ROOT="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"
if ! command -v dotnet >/dev/null || ! dotnet --list-sdks | grep -q '^10\.'; then
  printf '%s\n' 'Install the .NET 10 SDK (not just the runtime). On CachyOS/Arch: sudo pacman -S dotnet-sdk-10.0' 'Verify: dotnet --list-sdks' >&2
  exit 1
fi
if [[ $# -gt 1 ]]; then echo 'Usage: bash build.sh [path/to/Dalamud/Hooks/dev]' >&2; exit 2; fi
if [[ $# -eq 1 ]]; then export DALAMUD_HOME="$1"; fi
if [[ -z "${DALAMUD_HOME:-}" ]]; then
  for candidate in "$HOME/.xlcore/dalamud/Hooks/dev" "$HOME/.var/app/dev.goats.xivlauncher/.xlcore/dalamud/Hooks/dev" "$HOME/.var/app/dev.goats.xivlauncher/data/xlcore/dalamud/Hooks/dev"; do
    if [[ -f "$candidate/Dalamud.dll" ]]; then export DALAMUD_HOME="$candidate"; break; fi
  done
fi
if [[ -z "${DALAMUD_HOME:-}" || ! -f "$DALAMUD_HOME/Dalamud.dll" || ! -f "$DALAMUD_HOME/FFXIVClientStructs.dll" || ! -f "$DALAMUD_HOME/Dalamud.Bindings.ImGui.dll" ]]; then
  echo 'Could not find Dalamud API 15 reference assemblies. Launch FFXIV with Dalamud first. Then pass the actual dev/Hook directory to build.sh.' >&2
  echo 'Locate it with: find ~/.xlcore ~/.var/app/dev.goats.xivlauncher -name Dalamud.dll 2>/dev/null' >&2
  exit 1
fi
printf 'Using Dalamud assemblies: %s\n' "$DALAMUD_HOME"
# Stable output directory: point Dalamud at this exact DLL, not a temporary extraction folder.
dotnet build "$ROOT/HotbarLockAnywhere/HotbarLockAnywhere.csproj" -c Release -o "$ROOT/build" --nologo
for f in HotbarLockAnywhere.dll HotbarLockAnywhere.json; do
  if [[ ! -f "$ROOT/build/$f" ]]; then echo "Build did not produce $f" >&2; exit 1; fi
done
printf '\nBuild complete. Add this DLL in /xlsettings > Experimental > Dev Plugin Locations:\n%s/build/HotbarLockAnywhere.dll\n' "$ROOT"
printf 'Wine path (if needed): Z:%s\\build\\HotbarLockAnywhere.dll\n' "${ROOT//\//\\}"

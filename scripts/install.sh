#!/usr/bin/env bash
# A quick copy for development. The default folder is not the one the setup program uses,
# so this never replaces an installed mixr and an installed mixr never replaces this.
# Usage: scripts/install.sh [folder]     The default is %LOCALAPPDATA%\Programs\mixr-dev.
set -euo pipefail
cd "$(dirname "$0")/.."
dotnet="${DOTNET:-$HOME/.dotnet/dotnet}"
local_app_data="$(cd /mnt/c && /mnt/c/Windows/System32/cmd.exe /c 'echo %LOCALAPPDATA%' | tr -d '\r')"
folder="${1:-$(wslpath "$local_app_data")/Programs/mixr-dev}"
build=artifacts/mixr
rm -rf "$build"
"$dotnet" publish src/Mixr.App -c Release -v quiet --nologo -o "$build"
if [[ -e "$folder" && ! -e "$folder/mixr.exe" ]]; then
  echo "$folder exists and is not a mixr folder. Pick another one." >&2
  exit 1
fi
if [[ -e "$folder/mixr.exe" ]] && ! (: >> "$folder/mixr.exe") 2>/dev/null; then
  echo "mixr is running. Quit it from its tray icon, then run this again." >&2
  exit 1
fi
rm -rf "$folder"
mkdir -p "$folder"
cp -r "$build/." "$folder"
echo "Installed. Start $(wslpath -w "$folder/mixr.exe")"

#!/usr/bin/env bash
# Checks the engine on Windows. It plays only clicks too quiet to hear and moves only its own test app.
# Usage: scripts/live-test.sh "Focusrite" "VoiceMeeter Input"
#        scripts/live-test.sh soak "Focusrite" "VoiceMeeter Input" 30     watches drift and memory for 30 minutes
set -euo pipefail
cd "$(dirname "$0")/.."
dotnet="${DOTNET:-$HOME/.dotnet/dotnet}"
temp="$(wslpath "$(cd /mnt/c && /mnt/c/Windows/System32/cmd.exe /c 'echo %TEMP%' | tr -d '\r')")/mixr-live-test"
"$dotnet" build tests/Mixr.LiveTest -c Release -v quiet --nologo
rm -rf "$temp"
mkdir -p "$temp"
cp -r tests/Mixr.LiveTest/bin/Release/net10.0-windows10.0.20348.0/win-x64/. "$temp"
cd "$temp"
./Mixr.LiveTest.exe "$@"

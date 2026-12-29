#!/usr/bin/env bash
set -euo pipefail
cd -- "$(dirname -- "$0")"
game="${FON_GAME_DIR:-${HOME}/.local/share/Steam/steamapps/common/FlightOfNova}"
managed="$game/FlightOfNova_Data/Managed"
gcc -pthread -O2 -Isdk/include TestBridge.c -o dist/test
dist/test
mcs -out:dist/ManagedChecks.exe -r:dist/FlightOfNovaVR.dll -r:dist/RadianceCompatibility.dll "-r:$managed/UnityEngine.CoreModule.dll" "-r:$managed/UnityEngine.dll" "-r:$managed/netstandard.dll" "-r:$game/BepInEx/core/BepInEx.dll" Checks.cs
FON_RADIANCE_DLL="$game/BepInEx/plugins/Radiance.dll" MONO_PATH="/usr/lib/mono/4.5:$PWD/dist:$managed:$game/BepInEx/core" mono dist/ManagedChecks.exe

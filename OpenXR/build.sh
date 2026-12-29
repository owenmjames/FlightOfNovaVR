#!/usr/bin/env bash
set -euo pipefail
cd -- "$(dirname -- "$0")"
game="${FON_GAME_DIR:-${HOME}/.local/share/Steam/steamapps/common/FlightOfNova}"
managed="$game/FlightOfNova_Data/Managed"
mkdir -p dist
clang --target=x86_64-pc-windows-msvc -Isdk/include -O2 -ffreestanding -fno-stack-protector -c Bridge.c -o dist/Bridge.obj
llvm-dlltool -m i386:x86-64 -d kernel32.def -l dist/timer.lib
lld-link /dll /noentry /nodefaultlib /out:dist/FoNOpenXR.dll dist/Bridge.obj dist/timer.lib sdk/x64/lib/openxr_loader.lib
cp sdk/x64/bin/openxr_loader.dll dist/
cp sdk/share/doc/openxr/LICENSE dist/LICENSE.OpenXR
refs=("-r:$managed/UnityEngine.UI.dll" "-r:$game/BepInEx/core/BepInEx.dll" "-r:$managed/Assembly-CSharp.dll" "-r:$managed/netstandard.dll" "-r:$managed/UnityEngine.dll")
for module in CoreModule UIModule InputLegacyModule IMGUIModule ScreenCaptureModule; do
    refs+=("-r:$managed/UnityEngine.$module.dll")
done
mcs -target:library -langversion:latest -out:dist/FlightOfNovaVR.dll "${refs[@]}" Plugin.cs
mcs -target:library -langversion:latest -out:dist/RadianceCompatibility.dll "${refs[@]}" -r:dist/FlightOfNovaVR.dll "-r:$game/BepInEx/core/0Harmony.dll" ../Compatibility/RadianceCompatibility.cs

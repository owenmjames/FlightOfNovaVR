# Flight of Nova VR · OpenXR

A seated VR mod for *Flight of Nova* by **soymonster**. Fly from a tracked stereoscopic cockpit with the game's instruments and gamepad or keyboard controls. The optional [Radiance](https://github.com/owenmjames/Radiance) adapter integrates headset metering and sky lighting.

**Development build 0.5.13** renders external cameras and menus on a virtual screen. The [roadmap](../ROADMAP.md) describes the proposed move to stereo throughout the game. Development on that work is paused during desktop Radiance release preparation.

## Using the mod

See the [test build guide](../OpenXR/README.md) for setup, compatibility, controls and telemetry. Use F6 to enter or exit VR, F7 to recenter, F5 to toggle the screen and F10 for camera diagnostics.

## Building from source

The build scripts target Linux with Clang, LLD, llvm-dlltool, GCC, Mono with mcs, and Python 3. The mod runs in the Windows x64 Mono build of the game using Direct3D 11. It requires a compatible OpenXR runtime.

1. Install the game and BepInEx 5. Set `FON_GAME_DIR` to the directory containing `FlightOfNova.exe` if it differs from the Steam path in `OpenXR/build.sh`.
2. Place the [Khronos OpenXR SDK 1.1.65](https://github.com/KhronosGroup/OpenXR-SDK-Source/releases/tag/release-1.1.65) files under `OpenXR/sdk/`. The build expects `include/openxr/`, `x64/bin/openxr_loader.dll`, `x64/lib/openxr_loader.lib` and `share/doc/openxr/LICENSE`.
3. Run `bash OpenXR/build.sh`. Output goes to `OpenXR/dist/`.
4. For the full local checks, install Radiance in BepInEx and run `bash OpenXR/check.sh`. The native tests simulate the runtime. The managed checks also inspect the installed game and Radiance assemblies.

The repository excludes the SDK, game assets, compiled builds, local settings and flight telemetry. Keep the Khronos loader license with any packaged loader.

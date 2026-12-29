# Flight of Nova Cockpit VR 0.5.13 — OpenXR test build by soymonster

This development build isolates the third-person camera controller from VR eye rendering once a cockpit view has been recorded. It uses the Windows x64 Mono game, Direct3D 11 and OpenXR. It supports seated head tracking and stereo rendering. Use your normal gamepad or keyboard to fly and navigate menus.

Version 0.5.6 ran on Windows and Proton with a Samsung Odyssey+ and SteamVR. Version 0.5.13 has also been flown under Proton. Further testing is needed across headsets and runtimes. Varjo Aero performance is unverified.

## First install

Use Flight of Nova Steam build 25295661 and BepInEx 5.4.23.5 x64 to match the test setup. BepInEx is separate. Install it in the game directory, run the game once and exit. Check that BepInEx/LogOutput.log exists. For a clean first test, leave optional mods such as Radiance out. Follow steps 2–4 below.

## Switch builds while the game is closed

1. Move the existing BepInEx/plugins/FlightOfNovaVR folder outside the entire BepInEx tree for rollback. Both builds use the same plugin ID and config. Keep your existing config if you want your usual controls and scale.
2. Extract this ZIP into the directory containing FlightOfNova.exe. Confirm that BepInEx/plugins/FlightOfNovaVR contains FlightOfNovaVR.dll, FoNOpenXR.dll and openxr_loader.dll. The optional RadianceCompatibility.dll works with separately installed Radiance.
3. Use `-force-d3d11` in Steam launch options. On Proton, preserve existing overrides and place the graphics argument after `%command%`. The runtime must expose XR_KHR_D3D11_enable. Check the active runtime before launching. On Windows with a Varjo headset, select the Varjo OpenXR runtime to test the direct Varjo path. A SteamVR OpenXR runtime will still use SteamVR.
4. Start in a seated position. Press F6 in cockpit view, F7 to recenter and F5 to toggle a manual screen in the cockpit. Menus, panels and external cameras automatically show the desktop. Close the menu and return to cockpit view to clear the panel. F7 places the screen ahead of you. Press F5 at the main menu to start in the headset. The first cockpit view automatically switches to stereo. Use normal gamepad controls. F10 logs cameras. F6 stops VR.
5. To roll back, exit, move this folder out and restore the saved folder. The two versions share BepInEx/config/soymonster.flightofnova.cockpitvr.cfg.

## In-flight screen

In a seated cockpit, opening a menu, pressing F5 or selecting third person, a fixed view or the docking camera places a flat panel over the live tracked cockpit. The screen stays in place as you turn your head. F7 resets the seat and panel together. The desktop continues to show the game menu or external camera. Main menus, other camera modes and vehicles without an available cockpit use just the flat screen.

Under [Menu], set KeepCockpitVisible to false to restore the screen-only behavior. CockpitScreenElevationDegrees defaults to 10. Set it to 0 to center the screen on the seated horizon. ScreenWidthMeters and ScreenDistanceMeters still control its size and distance. Enter the cockpit once after boarding so the plugin can record the seat and camera layers for the current ship. External views temporarily switch the ship's visible mesh groups for each pair of eye renders and can cost more than the flat screen alone.

On the tested Proton setup, launching Flight of Nova with SteamVR closed and pressing F5 at the menu avoided a 30 FPS slowdown.

## Camera alignment and performance

Near and mid cameras share the tracked eye origin. CockpitNearClip now sets an upper limit, preserving the game’s closer near plane.

CacheInstrumentCanvas in [Rendering] defaults to true. It keeps the world-space instrument display active in supported external views and hides it between headset renders. The display scripts can keep running. Use Ctrl+F10 to compare if you notice missing instruments, extra graphics, or input issues. Disable CacheInstrumentCanvas to restore the original per-frame switching.

HalfRateOrbitPanel in [Rendering] defaults to false. Enabling this experimental option lets the mod reuse alternate desktop images in orbit view while continuing to render both eyes. The desktop and virtual screen can update at approximately 45 FPS when stereo runs at 90 FPS. It does not limit menus, fixed cameras or docking.

SessionCSV in [Diagnostics] defaults to true. Local logs go to BepInEx/FlightOfNovaVR/Telemetry. Rows record five-second windows and intervals ending at F5, Ctrl+F10 or shutdown. Times are UTC. The slot is sampled at the end of the interval. Check the exterior and combined counts for mixed intervals. Logs stay on the computer until removed.

## Comparing performance on Proton

The following options in [Rendering] are off by default on fresh installs. Set them to true with the game closed to test the optimized paths.

- SkipMirroredDesktop skips automatic rendering of the cockpit cameras when the desktop will be overwritten by the left eye. It requires MirrorHeadsetOnDesktop. The original desktop still renders for panels, external cameras and menus.
- HideExteriorRenderers hides exterior hull renderers for the eye draws without deactivating the exterior object hierarchy. If you see exterior geometry or lights in the cabin, switch this option off.
- CacheInteriorMeshes is experimental. Leave it off when testing third person. It keeps visual-only interior groups ready across external frames. It hides their renderers for the desktop and reveals them for the eyes. Groups with logic, cameras or physics retain the original switching behavior. The OpenXR exterior log reports how many frames reused a mesh group and the time spent switching each group.

While VR is active, Ctrl+F10 pauses the performance options for comparison. Press again to resume. If you changed CameraDiagnostics, hold Ctrl with that key instead. This switch lasts until VR stops. It keeps the same eye dimensions and exposure settings. Panel reuse is suspended. Toggle only during a steady view. Compare at least 15 seconds each way in the same location, first in the cockpit and then with the external camera panel open.

The OpenXR perf log reports paused=True for the comparison path. skippedDesktop and hiddenHull count frames using each optimization. p95GapMs is the 95th percentile interval between application submissions. At 90 Hz the target is 11.11 ms. cockpitCPU and combinedCPU measure average frame preparation for cockpit alone and cockpit plus panel. meshMs measures mesh and rig switching. captureMs measures desktop capture. A zero can mean that the mode was absent from that interval. Confirm actual presentation using the runtime's frame timing tool.

## Docking test

1. Enter the cockpit once after boarding. Approach a station and select the docking camera.
2. Check that the panel shows the docking feed. Turn and lean to verify that the surrounding cockpit remains attached to the ship and responds to head movement.
3. Return to cockpit view and close any open menu. The panel should disappear. If the cockpit went black, the docking feed filled both eyes or the panel stayed open, press F10 while the problem is visible.
4. Before restarting, save BepInEx/LogOutput.log. Include the vessel, station, headset, GPU, runtime and a description of the result. Review logs for personal paths before sharing. Look for `Seat render slot=10 type=Docking` and a positive `combined` count. A `Screen only slot=10` entry indicates fallback.

## Test and diagnose

Check BepInEx/LogOutput.log for the OpenXR runtime name, eye dimensions, stereo tracking and any failed calls. Five-second summaries count submitted stereo frames, menu frames, Unity frames skipped while submission was busy, and idle frames. The combined count tracks frames with both layers. The log counts these frames once when reporting submissions per second and Unity frame limits. Use SteamVR frame timing for actual presentation and GPU times.

The default AsyncFrameWait setting starts one background xrWaitFrame after the prior submission is queued. Unity samples the headset separately for Radiance and gets the final stereo poses after drawing the desktop. For comparison set AsyncFrameWait to false in the Rendering section with the game closed. This moves the wait to the end of the Unity frame on the main thread.

Timing summaries are in milliseconds. The runtime supplies the predicted period. The wait time includes work overlapped with the game. Blocked measures the main thread waiting for that prediction worker. Begin and locate measure the matching OpenXR calls. DrawCPU measures Unity command preparation. Queue measures time until the render callback starts. AcquireWait and copyRelease sum both eyes when in stereo. End measures xrEndFrame. These intervals overlap, so avoid adding them together.

Compare the same cockpit, desktop resolution, refresh rate and actual eye dimensions. ResolutionScale defaults to 0.8 of the runtime recommendation, which can differ across runtimes. Change it while the game is closed. If an image is upside down, toggle FlipTextureVertically under Rendering for the cockpit or Menu for the menu. Report the headset, runtime, GPU, game build and log.

The cockpit has tracked stereo. The menu is a flat quad that can be composited over it. The plugin copies rendered eye and panel images into runtime swapchains. Gamepad flight and cockpit instruments use the game's code. Radiance 0.37.1 users can adjust cockpit exposure with F1/F2.

OpenXR packages include Khronos OpenXR Loader 1.1.65 for Windows x64 from https://github.com/KhronosGroup/OpenXR-SDK-Source/releases/tag/release-1.1.65. Retain LICENSE.OpenXR with the loader.

## 0.5.13 timing notes

Install the matching FlightOfNovaVR.dll and FoNOpenXR.dll together. With HalfRateOrbitPanel enabled, a repeated orbit panel can submit the last released image again. Both eyes still render every frame. The original Prepare entry point remains available. Ctrl+F10 still suspends panel reuse for comparison.

SessionCSV keeps five-second rows and adds cumulative counts of intervals at least 16.67, 22.22 and 33.33 ms. The longest interval in each row carries its own slot, panel and repeat flags. Time is measured between managed submissions after desktop mirroring. These are application timings, not headset presentation times.

* PreXR covers time until starting the next XR frame, including Unity work. Update spans early Update through mirror planning. Desktop spans that point through end-of-frame camera restoration and any repeat blit. Both are parts of PreXR. A negative value means a missing marker.
* StartXR includes pacing, the prior submission check, any telemetry flush, frame begin, pose and fallback desktop rendering. Draw includes capture, cockpit and eye work. Mesh and Instruments are nested within Draw. Scheduling and desktop mirroring after Draw account for remaining time.
* PriorQueue and PriorEnd are native timings observed for the preceding submission and can overlap the CPU. A collection during a gap is a correlation only. A long gap can include skipped frames or a scene change. Use the compositor log for presentation statistics.

# Flight of Nova VR roadmap

**Status · Planned and paused.** The current build is 0.5.13. Desktop Radiance release preparation takes priority. All items below are future work.

## Goal

Render the active game view directly into both eyes, from the main menu through docking and back. Let the game control flight, camera selection and the camera anchor. Apply the tracked head pose relative to that anchor. Mirror an eye to the desktop after rendering. Draw flat interfaces separately so they can float at a comfortable distance without capturing an entire desktop scene.

Today, selecting an external camera can render a desktop world, capture it, switch the hull and instruments back to cockpit mode, then draw both eyes. The first prototype should establish how much of that work disappears when the active camera owns the stereo view.

## 1. Map cameras and interface layers

- [ ] Trace Far, Mid, Near, overlay and render-to-texture cameras from startup through the menu, flight, docking, ship swaps and return to menu.
- [ ] Inventory physical instruments, screen-space canvases, immediate-mode UI, projected markers, maps and camera feeds. Record how each handles input and depth.
- [ ] Capture matching baseline runs with and without Radiance. Include cockpit, orbit, docking and launcher views.

## 2. Prove stereo third person

- [ ] Start with the orbit camera. Preserve its existing pan, zoom and orbital controls. Add independent per-eye position, orientation and asymmetric projection at true world scale.
- [ ] Keep the exterior mesh active. Avoid cockpit reconstruction, instrument toggles and an independent full desktop world draw.
- [ ] Follow the selected camera's rotation through rolls and tumbles. Preserve direct head tracking and recentering. Leave stabilization and transition effects optional.
- [ ] Verify both eyes during camera changes, floating-origin shifts and close passes. Confirm the orbit controller returns to the same pose and the desktop mirror remains usable.

## 3. Separate UI from the scene

- [ ] Keep physical gauges in the cockpit. Project spatial markers per eye with correct occlusion. Separate screen-space flight symbology from menus.
- [ ] Render ordinary menus once to a transparent texture and place them on an OpenXR quad. Start near 2 m and test configurable distances from 1 to 10 m with consistent angular size.
- [ ] Support maps, mission selection, pause, settings, the launcher and loading screens. Preserve focus, pointer alignment, keyboard and gamepad navigation.
- [ ] Keep the existing flat screen as a fallback for unsupported views and manual use.

## 4. Extend the active camera path

- [ ] Support hull mounts, fixed cameras, landing and station docking. Preserve camera-specific clipping, zoom, alignment cues and control axes.
- [ ] Use stereo for the main menu's orbital scene with a separate floating menu. Allow headset startup before the first cockpit exists.
- [ ] Handle loading, crashes, unoccupied ships, seat changes, headset loss, VR shutdown and desktop restoration.

## 5. Validate visual parity and performance

- [ ] Check the full camera matrix in stock rendering and Radiance. Compare HDR, per-eye solar occlusion, atmospheric limbs, white balance, exposure, HUD ordering and near-field scale.
- [ ] Verify one simulation update per game frame and two eye views with no extra full world render in supported modes. Keep genuine instrument and auxiliary camera feeds.
- [ ] Compare CPU, GPU, compositor drops, reprojection and submission gaps on matched routes at unchanged quality. Target 11.11 ms at 90 Hz.
- [ ] Preserve 0.5.13 as a fallback until the replacement passes cockpit, menu, docking and external flight tests.

# Third Person HUD - Standalone

Shows the normal flight HUD in Orbit and Chase cameras while following your aircraft.
The game's stock G-force blackout, desaturation, vignette, and muffled-audio effect
also remains active in those views.

It does not include the other NO Tactitools features. Do not install it with NO Tactitools Plus or the older standalone ThirdPersonHUD mod.

## 1.2.0: the new 3D HUD in third person (game 0.35)

Game version 0.35 replaced the flat HUD with a 3D one that it only draws in the
cockpit. This version draws that same 3D HUD in the Orbit and Chase cameras while
you follow your own aircraft: flight instruments, weapon sights, unit markers,
target info and landing guides. Aiming marks are placed from the camera's position,
so they line up with the world from outside the aircraft. When you look away from
the aircraft's nose, the gauges move to the middle of the view, as in the cockpit.

`HUD Roll = false` keeps the HUD level in Orbit while the aircraft symbol banks.
`HUD Bound To Screen` and `HUD Screen Offset` only affect the old flat HUD.

Built and checked against the 0.35 game code. Not yet tested in flight.

## 1.1.2: periodic snapping fix

HUD positioning now runs from the Canvas render callback after UI layout. Screen
pixels are converted into canvas-local coordinates, preserving their position
when the game's floating origin moves the scene roots. This replaces the 1.1.1
camera LateUpdate hook. Invalid projection coordinates are ignored.

The build and 256 mathematical regression cases passed, including repeated world
shifts, multiple UI scales, viewport offsets, and nested rotated HUD parents.
Those checks do not replace an in-flight visual test.

## 1.1.1: third-person HUD drift fix

The third-person HUD now recalculates its screen position after the camera's
LateUpdate, including the game's world-origin shift. This corrects the stale
camera position used during fast movement or long frames. The flight-path
marker, HUD rotation, pitch-ladder zoom, and gauge text are corrected together.
Cockpit behavior, targeting, G-force effects, and existing settings are preserved.

Restart the game after replacing the DLL. Check Orbit and Chase views during
fast turns, then return to the cockpit and check the HUD and minimap.

## Install

Requires BepInEx 5. Extract the release ZIP into the Nuclear Option game folder.

Settings are created after the first launch in:

`BepInEx/config/local.nuclearoption.thirdpersonhudplusstandalone.cfg`

HUD behavior adapted from [NO Tactitools Plus by George Pied (yessidor)](https://codeberg.org/yessidor/NO_Tactitools), used under the MIT License. See `LICENSE`.

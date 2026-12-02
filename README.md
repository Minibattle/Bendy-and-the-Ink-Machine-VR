# BendyVR

A BepInEx 6 (IL2CPP) mod that adds room-scale VR to **Bendy and the Ink Machine** (Steam, Unity 2022.3 IL2CPP).

The game ships with no Unity XR plugin. The mod renders each eye from the game camera into its own texture and
hands both to SteamVR (OpenVR) on Unity's render thread, whenever SteamVR is running. Any headset SteamVR supports
works (Index, Quest via Link/Virtual Desktop, PS VR2, Vive, WMR, Steam Frame, ...).

**Without SteamVR (OpenXR).** When SteamVR isn't running, the mod uses the system's OpenXR runtime instead (Meta Quest
Link / Air Link, Virtual Desktop's VDXR, WMR...) through `bendyvr_xr.dll` and `openxr_loader.dll` (`UseOpenXR`, on by
default). The frame is waited for on the main thread (`xrWaitFrame`), the head and hands are located at that frame's
predicted display time, and the render thread begins, copies and ends that same frame. OpenXR gives only the
controllers' grip pose, so the hands are placed with a built-in fit (`HandFit.cs`), recorded once through SteamVR with the Steam
Frame's controllers: where SteamVR's hand skeleton puts each wrist round the grip, and the open hand's bones. Finger curl comes from the buttons.

**Updates.** At start, off the main thread, the mod reads the newest release of
`Minibattle/Bendy-and-the-Ink-Machine-VR` on GitHub. If its tag (`v1.1`, `1.1.0`...) is higher than the mod's version
(`VRUpdater.Version`, now 1.1), it downloads the release's `Update-Files.zip` and unpacks it into the game folder
(never `BepInEx/config`); the mod's DLLs in use are moved aside and deleted on the next start. The update takes effect
on the next launch, and the menu says so. `AutoUpdate` ("Mod Auto-Updater" in the VR settings) turns it off.

To release: set `VRUpdater.Version`, build, run `installer/build-installer.ps1`, and attach `Bendy VR Windows 1.0 - Automated Installer.zip`,
`Bendy VR Linux 1.0 - Automated Installer.zip`
and `Update-Files.zip` to a GitHub release tagged with the same version (for example `v1.1`).

## Install

Unzip the installer and run `Install.cmd`. It finds the game through Steam and copies in BepInEx 6 and the mod
(`BepInEx/plugins/BendyVR`). Then start SteamVR and launch the game.

If no headset is found, the mod logs a warning and the game runs flat with no patches applied.

**Linux (Proton).** `Bendy VR Linux 1.0 - Automated Installer.zip` holds the same files with `install.sh`; the game's Steam launch options
must be `WINEDLLOVERRIDES="winhttp=n,b" %command%` so Proton loads BepInEx. Under Wine the mod can't see SteamVR in the
Windows process list, so it reads Linux's (`Z:\proc\<id>\comm`, looking for `vrserver`). Untested on a Linux machine.

## Build

```bash
dotnet build -c Release
```

The project points at `E:\SteamLibrary\steamapps\common\Bendy and the Ink Machine`. To use a different
install, pass `-p:GameDir="..."`. The build copies the DLLs into the game unless you pass `-p:CopyToGame=false`.

To check that every Harmony patch still resolves after a game update, create an empty file
`<game>/UserData/BendyVR_patchtest` and launch. The log will show `Applied N patches (0 failed)`, and the mod
then removes the patches again. Delete the file afterwards.

## What it does

| Feature | How |
|---|---|
| **Main menu in Chapter 1** | When the title screen appears, `CH1` is loaded additively with all game scripts suppressed (`TMGMonoBehaviour.Awake` is blocked for that scene only). You stand in front of the projector, its reels spin, and the menu floats beside it. Sticks and buttons do nothing here; only the laser pointer works. |
| **Smoothed laser pointer** | Exponential smoothing of position and rotation, independent of frame rate (`LaserSmoothing`). It points along your index finger from the SteamVR skeleton. Hover and click drive the game's own `BaseUIButton` handlers, with haptic ticks. |
| **Hand model + finger tracking** | The supplied hand model (`vr-hand.zip`) is baked into the mod by `tools/convert_hand.py` and built at startup, with the left hand mirrored from the right. It's scaled to `HandLength`, auto-aligned to the SteamVR wrist frame and driven by per-finger skeletal curl. If it can't be loaded, the mod falls back to a hand from the game's own models, then to a simple primitive hand. |
| **Physical valves & wheels** | CH1 pipe valves, CH3 ink-pressure valves, and any interactable named `*valve*`, `*wheel*` or `*crank*` must be gripped and turned by hand. The rotation axis comes from the mesh's thinnest dimension. Once you pass `ValveTurnDegrees`, the game's own `Interact()` fires, so every script, tween and sound plays as normal. Pressing the button on a valve is blocked. |
| **Separate VR graphics settings** | While VR is active, the graphics `PlayerPrefs` keys are redirected to `UserData/BendyVR_Graphics.json`, so your flat-screen settings stay untouched. Quality defaults to **Medium**, and volumetric light, AO and grain default to off. |
| **Crosshair & camera motion forced off** | View bobbing, view sway, motion blur, DoF, vsync and the crosshair are forced off. Their saves are dropped, so your flat values survive. The matching rows (plus mouse sensitivity, invert, resolution and fullscreen) are hidden in Settings. |
| **"VR Settings"** | The Options ▸ *Advanced* button and page are relabelled **VR Settings** and shows only the quality preset. |
| **UI** | Every screen-space canvas is redirected to one UI camera that renders into a texture shown on a panel in the world. In gameplay it's a HUD (including subtitles) locked to your view. When paused it's a fixed panel you aim the laser at. The game's full-screen black and white fades use SteamVR compositor fades instead. |
| **World scale** | Henry's eye height is read from the player prefab, and the tracking space is scaled so it matches your own eye height. |
| **Startup** | The Joey Drew Studios logo intro is skipped, and the headset stays black until the loading screen, so it never shows. Chapter title cards are not shown. |
| **Objectives** | The objective card floats above your off hand, facing you, instead of in front of your face. |
| **Interaction** | The game's interaction ray (prompts, highlights, trigger use) comes from the dominant hand, not the head. Trigger does nothing on anything that has a hands-on method, such as doors, levers, buttons, valves, tape players and grabbable items. |
| **Regular Interactables** | Aim at one from the game's normal interaction distance, or reach for it: it glows, and grip brings it to your hand (the hand hides). Held items stay exactly in your hand while you walk and turn solid on contact, so they stop at walls and knock against each other; letting go drops or throws them, and they can be picked up again. Trigger does nothing on them. Soup is eaten by holding it to your mouth. Batteries shrink away and are collected when you let go. |
| **Hinged lids** | Trunks and toolboxes open by gripping the lid and lifting it on its hinge, and can be closed again. |
| **Floating inventory** | Near something an item works on (generator, pedestals, valves, the safehouse lever panel, ink trays, the Chapter 3 dropbox and others), the collected items float in front of you. Grip one and push it into place. Thrown items reappear in front of you after a moment. |
| **Levers** | Power levers, sliding light levers and the lever added to each save station are pulled by hand, either gripped or simply pushed down. Let go early and they spring back. |
| **Doors** | Grip the handle side of a door and push or pull it on its hinge. Handles work from either side of the door. A door that is ajar or open can be hit with a bare hand and swings as hard as you struck it, and a door opened by hand can always be closed again. An open door never pushes the player; only a shut door is solid. Locked doors stay shut and respond as if you had interacted with them. |
| **Darts** | The Chapter 1 dart minigame is replaced by the three darts in the board. Grip one, throw it, and it sticks into whatever it hits. The minigame's score is not kept. |
| **Added buttons** | Projectors and radios have a yellow button, pressable with any part of the hand. |
| **Tape players** | Touch one with your hand to play it. |
| **Recentering** | SteamVR's recenter puts you back at the menu viewpoint, or on top of Henry in game. |
| **Physical Button interactables** | The Chapter 1 projector has a small glowing yellow button on its sloped rear panel, pressed with your index fingertip. The projector no longer glows or reacts to trigger. |
| **Physical hands** | Hands stop at solid world geometry and slide along it. |
| **Weapon** | The first-person weapon is moved from its overlay camera into your dominant hand. Swinging that hand fast attacks. |

### Performance notes

- Nothing polls the scene every frame. Valves register when the game initialises them, and a grab is only
  searched for on the frame you press grip. Menus are found through hooks on the title, options and pause
  screens. The button cache refreshes only while the laser is visible, at 2 Hz.
- A 1 Hz housekeeping tick redirects canvases created outside those hooks and turns off any stray camera
  drawing to the desktop window.
- Frame pacing comes from `WaitGetPoses`; Unity vsync is forced off. Lower `RenderScale` or `EyeMSAA` for
  more headroom.
- The desktop mirror is a single overlay image of the left eye (`DesktopMirror = false` turns it off).

## Controls (default bindings)

| Action | Index / Touch | PS VR2 Sense |
|---|---|---|
| Move (head-relative) / toggle run | Left stick / click | Left stick / click |
| Turn (smooth by default) | Right stick | Right stick |
| Interact · laser click | Right trigger | R2 |
| Attack | Left trigger or swing | L2 or swing |
| Grab valves, wheels & soup cans | Grip | L1 / R1 |
| Jump | A | Cross |
| Seeing tool · menu back | B | Circle |
| Pause (press again to close) | Left B / Y | Triangle |

Vive wands are bound too. Any controller the mod has no profile for (Steam Frame, for example) gets the
Touch layout, and `ControllerProfile = quest` forces the Touch layout on every controller. The log lists
each connected controller's type and input profile. You can rebind anything in SteamVR ▸ Controller Bindings ▸ *Bendy VR*.
`LeftHanded = true` swaps the dominant hand.

## Changing the hand model

Replace `vr-hand.zip`, then rebake and rebuild:

```bash
python tools/convert_hand.py vr-hand.zip Resources/Hand
```

## Configuration

`UserData/MelonPreferences.cfg`, section `[BendyVR]`:
`RenderScale`, `EyeMSAA`, `FlipSubmitVertical` (flip this if the image is upside down), `DesktopMirror`,
`ControllerProfile`, `TurnMode` (Smooth/Snap/Off), `SmoothTurnSensitivity`, `SnapTurnSensitivity`,
`WorldScale` (0 = auto from Henry's eye height and `PlayerEyeHeight`), `PlayerEyeHeight`, `HandDirectedMovement`, `RoomScale`, `LeftHanded`, `LaserSmoothing`,
`MenuDistance`, `MenuPanelWidth`, `PredictionFrames`, `HudDistance`, `HudWidth`, `PhysicalValves`, `ValveTurnDegrees`,
`ValveGrabRadius`, `SwingAttackSpeed`, `HandLength`, `WeaponOffset`, `WeaponRotation`,
`MenuSpotBack`, `MenuSpotRight`, `MenuSideOffset`, `SkipIntro`, `SkipChapterTitles`, `ObjectivesOnHand`.

The three turn settings are also in the game under Settings > Controls (Turn Mode, Smooth Turn Sensitivity,
Snap Turn Sensitivity).

## Known limitations / tuning

- Built and patch-verified against the current Steam build, **but not yet tested in a headset**. The values most
  likely to need tuning are `FlipSubmitVertical`, `WeaponOffset`/`WeaponRotation` and the menu placement
  options. The log (`MelonLoader/Latest.log`, lines tagged `[VR]`) reports which hand model and projector
  were found.
- D3D11 only. That is the game's default renderer.
- Eye submission and `WaitGetPoses` both run in a tiny native x64 stub on Unity's render thread, like
  Valve's own Unity plugin. They share the D3D11 context, and managed code there crashes .NET under MelonLoader.
- If the game ever freezes, `UserData/BendyVR_hang.log` lists the last steps the mod ran.
- Cutscenes that move the game camera are followed by position only. Your head always keeps control of where
  you look.

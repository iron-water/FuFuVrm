# FuFuVrm

Standalone **3D VRM character infrastructure** for .NET 11 and Avalonia 12. The library provides character behavior and rendering. Applications and plugins own their layout, branding and workflow.

## Standalone viewer

The `FuFuVrm.Preview` desktop sample is a read-only viewer with a C#-built Avalonia UI. It references the core and the view, not the optional stage package. It needs no other host application, WebView, JavaScript runtime, Unity installation or network service.

```sh
dotnet run --project samples/FuFuVrm.Preview -c Release
dotnet run --project samples/FuFuVrm.Preview -c Release -- --vrm avatar.vrm --vrma motion.vrma
dotnet run --project samples/FuFuVrm.Preview -c Release -- --vrm avatar.vrm --action all
```

- Open a local VRM, GLB, glTF, ZIP or character manifest (JSON) with **Ctrl+O**, or drop one into the window (cancelable with **Esc** while loading). Drop a VRMA or BVH motion alongside a character or use **Ctrl+M** to play it on the current model. The motion menu also lists embedded clips and manifest slots.
- Press **I** for character info and set the current local file as your startup character. Open the same panel on the default character to restore the built-in example. An explicit `--vrm` overrides the default for that launch only. If the saved file is unavailable, the viewer shows a notice and the labeled example.
- Choose **System**, **Light** or **Dark** in the top-right appearance menu, or press **T** to switch between light and dark. This changes the viewer, not the character's materials, pose or playback.
- **M** opens the action panel. Choose a gesture or play all available gestures once. **← / →** switch, **P** replays the last selection, **L** loops the current gesture. `--action wave` starts in a loop; `--action all` plays a sequence and returns to idle. Use `--action` or `--vrma`, not both.
- Compatible rigs start in a relaxed idle. Select the original pose to see the unposed model. A failed import keeps the previous character.
- **Space** pauses playback; **1 / 2 / 3** switch between full body, upper body and portrait. Right drag orbits, middle drag pans, the wheel zooms, and double-clicking the right/middle button restores the view. **R** resets stance location and camera. **F11** presents full screen without controls; **Tab** hides/shows all UI chrome; **Esc** returns to the window.
- **V** cycles shading mode (`MToon 1.0`, `ClassicCel`, `PopArtAnime`, `HologramCyber`); **F2** toggles an 8-tab UniVRM-aligned developer inspector drawer:
  - **Meta**: full VRM 0.x / 1.0 metadata, permissions, distribution licenses, thumbnail and asset stats
  - **Expressions & LipSync**: `AutoEmotions`, `AutoLipSync (AIUEO)`, `AutoBlink`, Preset/Custom sliders with live `IsBinary` / `OverrideMouth` / `OverrideBlink` / `OverrideLookAt` editors, text/pinyin/RMS testers, and ARKit 52 blendshape audit
  - **Motion & Humanoid**: `.vrma` / `.bvh` open, timeline scrubber, speed/loop, `T-Pose` toggle, clipboard `PastePose` / `CopyPose`, 55-bone mapping & per-bone ControlRig X/Y/Z test sliders
  - **LookAt & FirstPerson**: Off / Pointer / Manual / 3D `TargetMover` auto-orbit, FirstPerson POV vs ThirdPerson camera switch, and live per-mesh `FirstPersonFlag` overrides
  - **Physics & Cloth**: 3D gizmos (Skeleton, BoxMan, SpringBone chains, 5 Collider shapes, LookAt ray, Cloth mesh) + `FaceCamera` picture-in-picture, SpringBone `Reconstruct` & per-chain live parameter overrides, external force / wind XYZ, and experimental `ClothWarp`-style Verlet cloth grid
  - **Materials (MToon)**: per-material live MToon 1.0 parameter editor, texture previews, UV scroll, and pop-out 14-category `MToon10Showcase` comparison wall
  - **Render & Scene**: shader presets, flags, FPS cap, camera FOV, directional light azimuth/elevation/intensity, ambient intensity, stage background presets (including chroma green), and diagnostics
  - **Tools**: comprehensive `VrmValidator` + JSON report export, VRM 1.0 runtime exporter (`VrmWriter` + `VrmDocComparer` round-trip check + `.vrm` GLB save), and `MeshUtility` (combine meshes with expression remapping, strip unused skin joints, FirstPerson headless split, restore original)
- **W / S** move, **A / D** turn during playback, except while sitting (combinable). **Esc** cancels active loading, exits full screen, closes panels/inspector, or returns to idle. No external character files are bundled.

The viewer remembers the theme and the startup file's absolute path in the user's local app data (`FuFuVrm/Preview/settings.json`). It does not copy or edit the file. A new profile follows the system theme and shows the built-in example. Capture, drive and headless modes ignore this profile.

### Everyday motion in C#

`CharacterController.Actions` works without the viewer, an extra motion file, or a model service. It offers `Idle`, `Wave`, `Nod`, `ShakeHead`, `Bow`, `Think`, `Cheer`, `Shy`, `Present`, `Shrug`, `Stretch`, `Listen`, and `Sit`. Query `Available` for the current skeleton. `Sit` bends, holds, then stands; it doesn't create a chair or solve contact with scene furniture.

```csharp
using FuFuVrm;

var actor = new CharacterController(VrmLoader.LoadFromFile("avatar.vrm"));
var actions = actor.Actions;
if (!actions.TryPlaySequence([CharacterAction.Wave, CharacterAction.Nod, CharacterAction.Bow]))
    actions.TryPlay(CharacterAction.Idle);

// For a manually driven actor only. An auto-stepping view already owns this clock.
for (int i = 0; i < 600; i++) actor.Step(1f / 60);
```

`TryPlay` starts or replays one gesture. Use `repeat: true` or `SetRepeat(true)` for a loop. `TryPlaySequence` accepts 1–64 non-idle entries, checks the whole list before replacing playback, and returns to idle after the last gesture. A new gesture, enabling repeat, or replacing the base clip cancels the queue. Invalid requests leave playback untouched. `Current`, `Progress` and `SequenceRemaining` reflect simulation time. Speed is a multiplier from 0.1 to 4. Make calls on the simulation thread. These clips are fitted to the loaded skeleton and are not portable VRMA assets.

## Layered Architecture (Zero Cross-Host Coupling)

1. **`src/FuFuVrm`** (`net11.0`, **zero third-party NuGet dependencies**) — Pure character core:
   - Binary `.glb` / `.vrm` (VRM 0.x & 1.0) reader, VRMA humanoid / expression / gaze sampling, and GLB container writing
   - Portable `CharacterAssetManifest` (model + semantic animation slot map + expression aliases)
   - Humanoid skeleton, topological FK, skinning matrix palette, and morph targets
   - `CharacterMotionMixer`: looping Base layer with smooth crossfade + One-Shot Overlay reaction layer
   - `ExpressionController`: damped base mood + timed transient reactions + auto-blink
   - `LipSyncController`: timed Mandarin pinyin or vowel annotations linked to consumed audio samples, plus estimated text and RMS fallback (not speech recognition)
   - `AvatarDrive`: bounded, timestamped multi-source pose updates, regional priorities, turn cancellation, return to local animation and receipts
   - `LocomotionController`: opt-in flat-ground gait, turning, leg IK, foot contacts and slip telemetry
   - `SpringBoneSolver`: Verlet hair/ribbon/tie physics with sphere/capsule colliders, wind, movement trailing velocity, and drag impulses
   - `TwoBoneIkSolver` (analytic arm IK) & `LookAtSolver` (damped clamped gaze)
   - `CharacterHitTester`: skeleton-ray hit-testing (`Head`, `Face`, `Hair`, `Torso`, `LeftArm`, `RightArm`, `LeftHand`, `RightHand`, `Legs`) for transparent click-through windows and part-specific reactions
   - Unified host facade `ICharacterController` / `CharacterController` + zero-asset `ProceduralAvatarBuilder`
   - `AvatarSimulationClock`: deterministic fixed-step adapter with bounded catch-up, interpolation remainder, and dropped-time telemetry
   - Integrated clean-room spec modules (merged into `FuFuVrm` with zero third-party deps): `Spec` (VRM 0.x/1.0 DOM & accessors, `ExpressionRuntime`, `LookAtMath`, `NodeConstraints`), `Humanoid` (55-bone UniVRM10-aligned table, `HumanoidControlRig`, T-pose & root-frame retargeting), `SpringBone` (`AngleLimitMath`, `SpringBoneCollisionMath`, `FastSpringBonePipeline`, `JobGraph`), `FirstPerson` (auto-split, layer allocation, camera rig), `MToon` (`MToonRenderSemantics`, `MToonOutlinePass`, `MToonCpuShading`), `Textures` (pure-C# PNG/JPEG codecs, MIME sniff, `KHR_texture_transform`), `Vrma` (reader, sampler, timeline), `MeshData` (mesh/skin/skinning), `Export` (`VrmWriter`, `GltfAccessorWriter`, `VrmDocComparer`), `Animator` (`HumanoidAvatar`, `VrmAnimatorStateMachine`), and `Cli` (`VrmCli` library)
2. **`src/FuFuVrm.Avalonia`** (`net11.0`, Avalonia 12 + SkiaSharp) — Pure character host view (zero installer/stage chrome):
   - `VrmCharacterView`: native `OpenGlControlBase` (zero Silk.NET dependency) with dual-dialect GLSL (`#version 300 es` / `#version 330 core`) NPR cel/pop-art Toon + inverted-hull comic ink outline rendering
   - Automatic 2D Skia fallback when hardware OpenGL/ANGLE is unavailable or software/reduced-motion mode is enabled
   - `AutoFrame(FullBody | UpperBody | Bust)` from live skeleton bounds, orbit / zoom / reset, GL framebuffer capture and material diagnostics
   - `HitTestCharacter` / `HitTestPart` + `PartClicked` event for desktop-pet click-through (`WM_NCHITTEST`) and touch reactions
   - Resident power throttling (`TargetFps`, `IsPaused`, `PauseWhenHidden`)
   - `TryProjectControlToWorld` / `ReachControl` for 2-Bone IK hand targeting onto arbitrary Avalonia controls
3. **`src/FuFuVrm.Stage`** *(optional)* — Opt-in stylized controls, synthesized cues and a Windows PCM playback device. Neither the core nor the viewer depends on it.

## Quick Usage (Desktop Pet / Bot Host)

```csharp
using FuFuVrm;
using FuFuVrm.Avalonia;

var view = new VrmCharacterView { TargetFps = 30, PauseWhenHidden = true };
view.LoadAvatarFromFile("avatar.vrm"); // or LoadFromManifest("character.json")
view.AutoFrame(AvatarFramingMode.FullBody);

// Wire into desktop-pet WM_NCHITTEST transparent click-through:
bool isSolid = view.HitTestCharacter(clientPoint, renderScale);

// Drive from bot / pet events without touching rig math:
view.Controller.SetBaseMood(CharacterMood.Happy);
view.Controller.FeedSpeechText("Hello!");
view.Controller.Runtime.Locomotion.SetTarget(new System.Numerics.Vector3(0f, 0f, 0.6f), 0f);
// Later: view.Controller.Runtime.Locomotion.Stop();
// SetMovementVelocity affects secondary motion only. The view already advances at fixed steps.
```

Use **one clock**: leave `AutoSimulationStepping` enabled, or disable it and call `view.AdvanceSimulation(elapsedSeconds)` yourself. A headless controller can instead use `AvatarSimulationClock.Advance(elapsedSeconds, controller.Step)` and forward `DroppedSeconds` to `controller.Drive.SkipElapsed`. `CharacterController.LoadFromManifestStrict` rejects missing files. The compatibility loader exposes fallback through `AssetReport`.

## Local control and replay

Run `dotnet run --project samples/FuFuVrm.Preview -c Release -- --drive-stdio` for caller-paced replay or use `--drive-window` for a live, auto-stepped view. Append `--vrm path/to/avatar.vrm` to load an asset. With no path both modes use the procedural avatar. Send newline-delimited UTF-8 JSON via stdin, read one reply per line, and close stdin to exit. No network service or model is required.

```jsonl
{"op":"begin","session":1,"turn":1}
{"op":"frame","frame":{"session":1,"turn":1,"source":"demo","sequence":1,"atUs":0,"holdUs":1500000,"walk":{"velocity":{"z":0.6},"facingDegrees":0},"expressions":[{"name":"happy","weight":0.8}]}}
{"op":"tick","steps":60}
{"op":"state"}
{"op":"cancel","session":1,"turn":1}
```

`tick` is headless-only (1–600 fixed steps). In a window, omit it and timestamp against `state.timeUs` on the receiving session clock. Session and turn IDs must be positive and increasing within their scope. A fresh session resets the clock; source sequence numbers restart per turn. `AvatarDrive` is owned by the simulation thread. The window marshals each request to that thread.

- Use `capabilities` for bone and expression names. Positions are in meters (right-handed, Y up); `bones` entries use `{"bone":"head","rotation":{"x":0,"y":0,"z":0,"w":1}}` in target parent space. Use `gazeWorld` for a world target. Use `walk` or set `rootWorld` and/or `yawDegrees`, not both.
- Frame fields are sparse. Omission retains a channel until expiry; zero is a value. `parts` masks writes, `release` frees that source's channels by region (e.g. `"leftArm"`). Priority ranges from 0 to 255. Ordinary changes of owner blend over 80 ms; at 192+ the channel takes over on the next step. The gait and gaze solvers retain their own smoothing.
- `queued` is not proof of delivery. Read `receipts` on subsequent replies for `applied`, `partial` (skipped channels), or rejection. `hit` accepts world `origin` and `direction`. `complete` and `cancel` stop bound speech and release pose control; `disconnect` requires a new session. The last world position is preserved.
- Limits: 64 KiB/line, 16 sources/turn, 256 pending frames and 256 receipts. Frames may be at most 5 s ahead. `holdUs` defaults to 250,000 and cannot exceed 2,000,000. With an empty queue, two seconds without accepted traffic or playback progress times out the turn. Polling `state` alone does not extend it.

Speech binding is an in-process API, not an audio upload over JSONL. Supply `SpeechVisemeTrack.FromPinyinAnnotations(...)` and a caller-owned `IInterruptiblePlayback` to `Drive.BindSpeech(session, turn, track, sink)` after starting audio. If binding fails, stop the unbound sink. The optional Windows `FuFuVrm.Stage.PcmPlaybackDevice` accepts mono PCM16. Binding uses the reported playback cursor, not queued bytes. Check `Drive.PlaybackFailures` and `LipSync.Telemetry` for stalls, missing events and drift. Dispose the device when done.

## Verification tools (source checkout)

```sh
# After a Release build; requires Node and PowerShell 7
pwsh -File eng/test-drive.ps1
# Interactive desktop only
pwsh -File eng/test-drive.ps1 -Window
dotnet run --project samples/FuFuVrm.Preview -c Release --no-build -- --capture artifacts/avatar.png --vrm avatar.vrm --repeat 2
# Optional three-vrm comparison; installs pinned npm dependencies locally, requires Edge or Chrome
node tools/assetcheck/scripts/setup-deps.mjs
node tools/assetcheck/scripts/self-test.mjs
pwsh -File eng/verify-avatar.ps1
# Reproducible file-based soak (no model, voice or artwork download)
node tools/assetcheck/scripts/generate-doll.mjs --out artifacts/doll
dotnet run --project tests/FuFuVrm.Tests -c Release --no-build -- --replay-soak 600 artifacts/doll/mannequin.vrm artifacts/doll/mannequin-check.vrma
# Windows audio device only: replace --replay-soak with --device-soak for real-time silent PCM
```

The comparison generates its own VRM and VRMA, checks the actual GL backend, compares matching world joint positions, orientations and expression weights, and reports silhouette differences separately. It does not certify full format compatibility or visual equivalence. The capture CLI uses its own reproducible camera and pose, not the viewer's display stance, backdrop or controls.

## Build & Verify

`tests/FuFuVrm.Tests` now runs the core, Avalonia, Stage, audit regression, and migrated clean-room specification tests (including `tools/unityprobe/unityprobe-out.json` differential checks) in one suite.

```sh
dotnet build FuFuVrm.sln -c Release -warnaserror
dotnet run --project tests/FuFuVrm.Tests --no-build -c Release
dotnet run --project samples/FuFuVrm.Preview --no-build -c Release -- --selftest-headless
dotnet pack src/FuFuVrm --no-build -c Release -o artifacts
dotnet pack src/FuFuVrm.Avalonia --no-build -c Release -o artifacts
dotnet pack src/FuFuVrm.Stage --no-build -c Release -o artifacts
```

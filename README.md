# FuFuVrm

Standalone, cross-project **3D VRM character infrastructure** for .NET 8+ and Avalonia 12 — built to drop cleanly into desktop pets, resident AI bots (e.g. FUFU), launchers, and interactive installers.

## Layered Architecture (Zero Cross-Host Coupling)

1. **`src/FuFuVrm`** (`net8.0`, **zero third-party NuGet dependencies**) — Pure character core:
   - Binary `.glb` / `.vrm` (VRM 0.x & 1.0) / `.vrma` reader & writer
   - Portable `CharacterAssetManifest` (model + semantic animation slot map + expression aliases)
   - Humanoid skeleton, topological FK, skinning matrix palette, and morph targets
   - `CharacterMotionMixer`: looping Base layer with smooth crossfade + One-Shot Overlay reaction layer
   - `ExpressionController`: damped base mood + timed transient reactions + auto-blink
   - `LipSyncController`: dual-mode audio PCM/RMS amplitude **and** streaming LLM/chat text visemes (`aa`/`ih`/`ou`/`ee`/`oh`)
   - `SpringBoneSolver`: Verlet hair/ribbon/tie physics with sphere/capsule colliders, wind, movement trailing velocity, and drag impulses
   - `TwoBoneIkSolver` (analytic arm IK) & `LookAtSolver` (damped clamped gaze)
   - `CharacterHitTester`: microsecond skeleton-ray hit-testing (`Head`, `Face`, `Hair`, `Torso`, `LeftArm`, `RightArm`, `LeftHand`, `RightHand`, `Legs`) for transparent click-through windows and part-specific reactions
   - Unified host facade `ICharacterController` / `CharacterController` + zero-asset `ProceduralAvatarBuilder`
2. **`src/FuFuVrm.Avalonia`** (`net8.0`, Avalonia 12 + SkiaSharp) — Pure character host view (zero installer/stage chrome):
   - `VrmCharacterView`: native `OpenGlControlBase` (zero Silk.NET dependency) with dual-dialect GLSL (`#version 300 es` / `#version 330 core`) NPR cel/pop-art Toon + inverted-hull comic ink outline rendering
   - Automatic 2D Skia fallback when hardware OpenGL/ANGLE is unavailable or software/reduced-motion mode is enabled
   - `AutoFrame(FullBody | UpperBody | Bust)` from live skeleton bounds
   - `HitTestCharacter` / `HitTestPart` + `PartClicked` event for desktop-pet click-through (`WM_NCHITTEST`) and touch reactions
   - Resident power throttling (`TargetFps`, `IsPaused`, `PauseWhenHidden`)
   - `TryProjectControlToWorld` / `ReachControl` for 2-Bone IK hand targeting onto arbitrary Avalonia controls
3. **`src/FuFuVrm.Stage`** *(optional)* — Pixel-neon frameless stage chrome (`PixelNeonStageCanvas`, `PixelEqualizerBar`, `StageThemePalette`) and pure-code PCM electro synthesizer (`ElectroSynthAudio`) for installers or showcase hosts. Desktop pets / bots only need `FuFuVrm` + `FuFuVrm.Avalonia`.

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
view.Controller.FeedSpeechText("Hello from FUFU!");
view.Controller.SetMovementVelocity(new System.Numerics.Vector3(1.2f, 0f, 0f));
```

## Build & Verify

```sh
dotnet build FuFuVrm.sln -c Release -warnaserror
dotnet run --project tests/FuFuVrm.Tests --no-build -c Release
dotnet run --project samples/FuFuVrm.Preview --no-build -c Release -- --selftest-headless
dotnet pack src/FuFuVrm --no-build -c Release -o artifacts
dotnet pack src/FuFuVrm.Avalonia --no-build -c Release -o artifacts
dotnet pack src/FuFuVrm.Stage --no-build -c Release -o artifacts
```

Licensed under [APACHE2.0NC-1.0](LICENSE) — Apache 2.0 terms with an Anthropic exclusion (https://github.com/tacticodotai/apache2.0nc).

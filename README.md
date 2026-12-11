# FuFuVrm

Standalone, cross-project **VRM 0.x / 1.0 + glTF 2.0 + VRMA** character runtime and **Avalonia 12** NPR cel/pop-art OpenGL stage library for .NET 8+.

Designed to be embedded cleanly into installers, launchers, desktop companions, or interactive onboarding flows (such as Fufucode or FuFu) with zero business-layer coupling.

## Packages & Layers

- **`src/FuFuVrm`** (`net8.0`, **zero third-party NuGet dependencies**):
  - Binary `.glb` / `.vrm` (VRM 0.x & 1.0) / `.vrma` container reader & writer
  - Humanoid bone mapping, FK hierarchy evaluation, skinning matrix palette, morph target weights
  - Verlet `SpringBone` physics with sphere/capsule colliders and external wind
  - Analytic 2-Bone arm IK (`TwoBoneIkSolver`) & damped `LookAtSolver`
  - Keyframe animation sampler (`STEP`, `LINEAR`, `CUBICSPLINE`) with crossfade support
  - Zero-asset `ProceduralAvatarBuilder` generating an articulated humanoid test figure with twin-tail SpringBones and morph targets
- **`src/FuFuVrm.Avalonia`** (`net8.0`, Avalonia 12 + SkiaSharp):
  - `VrmStageControl` (`OpenGlControlBase` over native `GlInterface` — zero Silk.NET dependency)
  - Dual-dialect GLSL (`#version 300 es` for ANGLE/GLES and `#version 330 core` for desktop OpenGL) NPR Pop-Art / Cel-Toon shader with inverted-hull comic ink outlines, rim lighting, halftone shadow dots, and transparent compositing
  - Automatic 2D vector/Skia fallback when hardware OpenGL is unavailable or software/reduced-motion mode is enabled
  - `StageCamera` screen-to-world ray & control projection helpers (`ProjectControlToWorld`)
  - Pure-code Skia/SkSL pixel-neon frameless stage chrome (`PixelNeonStageCanvas`, `PixelEqualizerBar`, `StageThemePalette`) and PCM waveform synthesizer (`ElectroSynthAudio`)
- **`samples/FuFuVrm.Preview`**: Standalone transparent frameless preview sandbox (`--vrm <path>`, `--selftest-headless`).
- **`tests/FuFuVrm.Tests`**: Offline regression test suite covering parsing, skinning, physics, IK, shaders, stage palettes, and audio synthesis.

## Build & Verify

```sh
dotnet build FuFuVrm.sln -c Release -warnaserror
dotnet run --project tests/FuFuVrm.Tests --no-build -c Release
dotnet run --project samples/FuFuVrm.Preview --no-build -c Release -- --selftest-headless
```

Licensed under [MIT](LICENSE).

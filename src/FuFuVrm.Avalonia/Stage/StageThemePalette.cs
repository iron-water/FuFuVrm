using SkiaSharp;

namespace FuFuVrm.Avalonia;

public enum StageMood
{
    DeepSpace = 0,
    TechBlue = 1,
    HighEnergy = 2,
    BrightEncore = 3,
    TwilightFarewell = 4
}

/// <summary>
/// Semantic color and energy tokens for the frameless pixel-neon stage.
/// Supports smooth interpolation across steps (deep space -> tech blue -> high energy -> bright encore / twilight farewell).
/// </summary>
public readonly record struct StageThemePalette(
    SKColor BackdropTop,
    SKColor BackdropBottom,
    SKColor PrimaryNeon,
    SKColor SecondaryNeon,
    SKColor GlowAccent,
    SKColor SurfacePanel,
    SKColor SurfaceBorder,
    float GlowIntensity,
    float SpectrumEnergy,
    float ScanlineOpacity)
{
    public static StageThemePalette ForMood(StageMood mood) => mood switch
    {
        StageMood.DeepSpace => new(
            BackdropTop: new SKColor(0x09, 0x0E, 0x1A, 0xEE),
            BackdropBottom: new SKColor(0x0D, 0x12, 0x24, 0xF2),
            PrimaryNeon: new SKColor(0x39, 0xC5, 0xBB),
            SecondaryNeon: new SKColor(0xFF, 0x2A, 0x85),
            GlowAccent: new SKColor(0x28, 0xE6, 0xDA),
            SurfacePanel: new SKColor(0x0B, 0x12, 0x21, 0xCC),
            SurfaceBorder: new SKColor(0x2E, 0x8F, 0x99, 0xB8),
            GlowIntensity: 0.78f,
            SpectrumEnergy: 0.45f,
            ScanlineOpacity: 0.14f),

        StageMood.TechBlue => new(
            BackdropTop: new SKColor(0x0B, 0x17, 0x2C, 0xEE),
            BackdropBottom: new SKColor(0x0F, 0x20, 0x3A, 0xF2),
            PrimaryNeon: new SKColor(0x39, 0xD8, 0xCF),
            SecondaryNeon: new SKColor(0xE8, 0x38, 0x96),
            GlowAccent: new SKColor(0x4C, 0xE8, 0xFF),
            SurfacePanel: new SKColor(0x0C, 0x1A, 0x30, 0xD4),
            SurfaceBorder: new SKColor(0x39, 0xC5, 0xBB, 0xCC),
            GlowIntensity: 0.88f,
            SpectrumEnergy: 0.62f,
            ScanlineOpacity: 0.16f),

        StageMood.HighEnergy => new(
            BackdropTop: new SKColor(0x11, 0x14, 0x30, 0xEE),
            BackdropBottom: new SKColor(0x1C, 0x12, 0x33, 0xF2),
            PrimaryNeon: new SKColor(0x3F, 0xF2, 0xE4),
            SecondaryNeon: new SKColor(0xFF, 0x2E, 0x93),
            GlowAccent: new SKColor(0x75, 0xFF, 0xF4),
            SurfacePanel: new SKColor(0x12, 0x17, 0x32, 0xD8),
            SurfaceBorder: new SKColor(0xFF, 0x3D, 0x9A, 0xD0),
            GlowIntensity: 1.05f,
            SpectrumEnergy: 1.0f,
            ScanlineOpacity: 0.18f),

        StageMood.BrightEncore => new(
            BackdropTop: new SKColor(0x13, 0x2B, 0x3F, 0xEC),
            BackdropBottom: new SKColor(0x26, 0x1B, 0x3D, 0xF0),
            PrimaryNeon: new SKColor(0x5A, 0xFF, 0xF0),
            SecondaryNeon: new SKColor(0xFF, 0x52, 0xA8),
            GlowAccent: new SKColor(0xB8, 0xFF, 0xFA),
            SurfacePanel: new SKColor(0x14, 0x27, 0x3A, 0xCC),
            SurfaceBorder: new SKColor(0x5A, 0xFF, 0xF0, 0xDC),
            GlowIntensity: 1.15f,
            SpectrumEnergy: 0.82f,
            ScanlineOpacity: 0.10f),

        StageMood.TwilightFarewell => new(
            BackdropTop: new SKColor(0x13, 0x10, 0x27, 0xF0),
            BackdropBottom: new SKColor(0x1B, 0x14, 0x35, 0xF4),
            PrimaryNeon: new SKColor(0x56, 0x9C, 0xD6),
            SecondaryNeon: new SKColor(0xB9, 0x5B, 0xD8),
            GlowAccent: new SKColor(0x7D, 0xB8, 0xEE),
            SurfacePanel: new SKColor(0x16, 0x13, 0x2D, 0xD6),
            SurfaceBorder: new SKColor(0x88, 0x6B, 0xC8, 0xC4),
            GlowIntensity: 0.65f,
            SpectrumEnergy: 0.30f,
            ScanlineOpacity: 0.12f),

        _ => ForMood(StageMood.DeepSpace)
    };

    public static StageThemePalette Lerp(StageThemePalette a, StageThemePalette b, float t)
    {
        t = Math.Clamp(t, 0f, 1f);
        return new StageThemePalette(
            LerpColor(a.BackdropTop, b.BackdropTop, t),
            LerpColor(a.BackdropBottom, b.BackdropBottom, t),
            LerpColor(a.PrimaryNeon, b.PrimaryNeon, t),
            LerpColor(a.SecondaryNeon, b.SecondaryNeon, t),
            LerpColor(a.GlowAccent, b.GlowAccent, t),
            LerpColor(a.SurfacePanel, b.SurfacePanel, t),
            LerpColor(a.SurfaceBorder, b.SurfaceBorder, t),
            a.GlowIntensity + (b.GlowIntensity - a.GlowIntensity) * t,
            a.SpectrumEnergy + (b.SpectrumEnergy - a.SpectrumEnergy) * t,
            a.ScanlineOpacity + (b.ScanlineOpacity - a.ScanlineOpacity) * t);
    }

    private static SKColor LerpColor(SKColor a, SKColor b, float t) => new(
        (byte)Math.Clamp(a.Red + (b.Red - a.Red) * t, 0f, 255f),
        (byte)Math.Clamp(a.Green + (b.Green - a.Green) * t, 0f, 255f),
        (byte)Math.Clamp(a.Blue + (b.Blue - a.Blue) * t, 0f, 255f),
        (byte)Math.Clamp(a.Alpha + (b.Alpha - a.Alpha) * t, 0f, 255f));
}

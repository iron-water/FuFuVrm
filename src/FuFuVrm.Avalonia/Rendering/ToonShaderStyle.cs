using System.Numerics;

namespace FuFuVrm.Avalonia;

/// <summary>
/// Runtime-tunable NPR (Non-Photorealistic) Japanese Pop-Art / Cel-Toon shader settings.
/// Drives both the GPU OpenGL shader and the 2D Skia fallback renderer.
/// </summary>
public sealed class ToonShaderStyle
{
    public Vector3 LightDirection { get; set; } = Vector3.Normalize(new Vector3(0.42f, 0.62f, 0.78f));
    public Vector3 LightColor { get; set; } = Vector3.One;
    public Vector3 AmbientColor { get; set; } = new(0.28f, 0.28f, 0.30f);
    public float ShadowThreshold { get; set; } = 0.08f;
    public float ShadowSmoothness { get; set; } = 0.045f;
    public float ShadowTintStrength { get; set; } = 0.68f;

    /// <summary>When true, uses faithful VRM MToon 1.0 shading (shift/toony/GI/matcap/rim/outline) without stylized tint overrides.</summary>
    public bool UseFaithfulMToon { get; set; }

    /// <summary>When true, decodes color textures as sRGB and encodes shader output back to sRGB.</summary>
    public bool EnableSrgb { get; set; }

    /// <summary>Blend factor for overriding material rim/outline colors with style colors (0 = respect authored model colors).</summary>
    public float StyleOverrideBlend { get; set; } = 1.0f;

    /// <summary>Intensity of the stylized Blinn-Phong highlight crest (0 for faithful MToon).</summary>
    public float SpecularIntensity { get; set; } = 0.18f;

    /// <summary>Primary silhouette rim color (default Miku teal #39C5BB).</summary>
    public Vector3 RimColor { get; set; } = new(0.224f, 0.773f, 0.733f);
    public float RimIntensity { get; set; } = 0.68f;
    public float RimPower { get; set; } = 2.6f;

    /// <summary>Secondary opposing silhouette accent (default neon magenta #FF2A85).</summary>
    public Vector3 SecondaryRimColor { get; set; } = new(1.0f, 0.165f, 0.522f);
    public float SecondaryRimIntensity { get; set; } = 0.34f;

    /// <summary>Inverted-hull comic ink outline parameters.</summary>
    public bool OutlineEnabled { get; set; } = true;
    public float OutlineWidth { get; set; } = 0.0042f;
    public Vector3 OutlineColor { get; set; } = new(0.039f, 0.055f, 0.090f);

    /// <summary>Style-5 pop-art rotated halftone shadow dot strength [0..1] and screen dot period.</summary>
    public float HalftoneStrength { get; set; } = 0.34f;
    public float HalftoneScale { get; set; } = 6.0f;

    /// <summary>Subtle cyber/hologram scanline accent [0..1].</summary>
    public float ScanlineStrength { get; set; } = 0.05f;
    public float SaturationBoost { get; set; } = 1.12f;

    /// <summary>
    /// Opt-in alpha-to-coverage for MASK materials. Requires a multisampled render target owned by the
    /// view (MSAA/antialiasing is a view decision); default off preserves the legacy hard-cutoff output.
    /// </summary>
    public bool AlphaToCoverage { get; set; }

    /// <summary>
    /// Optional ground contact shadow pass (scene ground shadow is view-owned per the blueprint).
    /// Default off so the legacy procedural avatar output is unchanged until a view enables it.
    /// </summary>
    public bool GroundShadowEnabled { get; set; }
    public float GroundShadowOpacity { get; set; } = 0.32f;
    public Vector3 GroundShadowColor { get; set; } = new(0.05f, 0.07f, 0.12f);

    /// <summary>Faithful, neutral VRM MToon 1.0 / glTF preset honoring authored material colors, widths, rims, and sRGB.</summary>
    public static ToonShaderStyle CreateMToon() => new()
    {
        UseFaithfulMToon = true,
        EnableSrgb = true,
        StyleOverrideBlend = 0f,
        SpecularIntensity = 0f,
        ShadowThreshold = 0f,
        ShadowSmoothness = 0.05f,
        ShadowTintStrength = 1f,
        RimIntensity = 1f,
        SecondaryRimIntensity = 0f,
        OutlineWidth = 1f,
        HalftoneStrength = 0f,
        ScanlineStrength = 0f,
        SaturationBoost = 1f,
        LightColor = Vector3.One,
        AmbientColor = new(0.28f, 0.28f, 0.30f)
    };

    public static ToonShaderStyle CreatePopArtAnime() => new();

    public static ToonShaderStyle CreateClassicCel() => new()
    {
        ShadowThreshold = 0.05f,
        ShadowSmoothness = 0.06f,
        RimIntensity = 0.45f,
        SecondaryRimIntensity = 0.10f,
        OutlineWidth = 0.0032f,
        HalftoneStrength = 0.0f,
        ScanlineStrength = 0.0f,
        SaturationBoost = 1.05f
    };

    public static ToonShaderStyle CreateHologramCyber() => new()
    {
        ShadowThreshold = 0.14f,
        ShadowSmoothness = 0.03f,
        RimIntensity = 0.95f,
        RimPower = 2.0f,
        SecondaryRimIntensity = 0.55f,
        OutlineWidth = 0.0050f,
        OutlineColor = new Vector3(0.224f, 0.773f, 0.733f),
        HalftoneStrength = 0.22f,
        ScanlineStrength = 0.18f,
        SaturationBoost = 1.22f
    };
}

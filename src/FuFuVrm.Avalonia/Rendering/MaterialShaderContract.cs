namespace FuFuVrm.Avalonia;

/// <summary>
/// Single source of truth for the GLSL uniform names shared by <see cref="ToonShaderSource"/> and
/// <see cref="GlAvatarRenderer"/>, plus the vertex attribute layout the shaders expect.
/// Tests assert that both dialects (GLSL ES 3.00 and Desktop 3.30 core) declare every contracted
/// uniform so a renderer-side lookup can never silently drift from the shader source.
/// </summary>
public static class MaterialShaderContract
{
    public const string ViewProj = "uViewProj";
    public const string Model = "uModel";
    public const string UseSkinning = "uUseSkinning";
    public const string Bones = "uBones";
    public const string BaseTex = "uBaseTex";
    public const string ExpressionST = "uExpressionST";
    public const string ShadeTex = "uShadeTex";
    public const string UseShadeTexture = "uUseShadeTexture";
    public const string BaseColor = "uBaseColor";
    public const string ShadeColor = "uShadeColor";
    public const string EmissiveColor = "uEmissiveColor";
    public const string AlphaMode = "uAlphaMode";
    public const string AlphaCutoff = "uAlphaCutoff";
    public const string AlphaToCoverage = "uAlphaToCoverage";
    public const string IsUnlit = "uIsUnlit";
    public const string CameraPos = "uCameraPos";
    public const string LightDir = "uLightDir";
    public const string ShadowThreshold = "uShadowThreshold";
    public const string ShadowSmoothness = "uShadowSmoothness";
    public const string ShadowTintStrength = "uShadowTintStrength";
    public const string RimColor = "uRimColor";
    public const string RimIntensity = "uRimIntensity";
    public const string RimPower = "uRimPower";
    public const string SecondaryRimColor = "uSecondaryRimColor";
    public const string SecondaryRimIntensity = "uSecondaryRimIntensity";
    public const string HalftoneStrength = "uHalftoneStrength";
    public const string HalftoneScale = "uHalftoneScale";
    public const string ScanlineStrength = "uScanlineStrength";
    public const string SaturationBoost = "uSaturationBoost";
    public const string Time = "uTime";
    public const string OutlineWidth = "uOutlineWidth";
    public const string OutlineColor = "uOutlineColor";
    public const string GroundCenter = "uGroundCenter";
    public const string GroundHalfExtent = "uGroundHalfExtent";
    public const string ShadowColor = "uShadowColor";
    public const string ShadowOpacity = "uShadowOpacity";

    /// <summary>Optional per-vertex COLOR_0 attribute (glTF multiplies base color by it).</summary>
    public const int VertexColorAttributeLocation = 5;

    public static IReadOnlyList<string> ToonUniforms { get; } =
    [
        ViewProj, Model, UseSkinning, Bones, ExpressionST,
        BaseTex, ShadeTex, UseShadeTexture,
        BaseColor, ShadeColor, EmissiveColor,
        AlphaMode, AlphaCutoff, AlphaToCoverage, IsUnlit,
        CameraPos, LightDir, ShadowThreshold, ShadowSmoothness, ShadowTintStrength,
        RimColor, RimIntensity, RimPower,
        SecondaryRimColor, SecondaryRimIntensity,
        HalftoneStrength, HalftoneScale, ScanlineStrength, SaturationBoost, Time
    ];

    public static IReadOnlyList<string> OutlineUniforms { get; } =
    [
        ViewProj, Model, UseSkinning, Bones, ExpressionST,
        OutlineWidth, BaseTex, OutlineColor, AlphaMode, AlphaCutoff, AlphaToCoverage
    ];

    public static IReadOnlyList<string> GroundShadowUniforms { get; } =
    [
        ViewProj, GroundCenter, GroundHalfExtent, ShadowColor, ShadowOpacity
    ];
}

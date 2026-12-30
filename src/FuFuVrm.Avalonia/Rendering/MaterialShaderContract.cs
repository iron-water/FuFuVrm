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
    public const string IsMToon = "uIsMToon";
    public const string LightColor = "uLightColor";
    public const string AmbientColor = "uAmbientColor";
    public const string SpecularIntensity = "uSpecularIntensity";
    public const string ShadingShift = "uShadingShift";
    public const string ShadingToony = "uShadingToony";
    public const string GiEqualization = "uGiEqualization";
    public const string RimLift = "uRimLift";
    public const string RimLightingMix = "uRimLightingMix";
    public const string MatcapFactor = "uMatcapFactor";
    public const string UseMatcap = "uUseMatcap";
    public const string MatcapTex = "uMatcapTex";
    public const string UseNormalMap = "uUseNormalMap";
    public const string NormalScale = "uNormalScale";
    public const string NormalTex = "uNormalTex";
    public const string UseEmissiveTexture = "uUseEmissiveTexture";
    public const string EmissiveTex = "uEmissiveTex";
    public const string EmissiveStrength = "uEmissiveStrength";
    public const string SrgbOutput = "uSrgbOutput";
    public const string OutlineWidthMode = "uOutlineWidthMode";
    public const string OutlineLightingMix = "uOutlineLightingMix";
    public const string ViewportHeight = "uViewportHeight";

    /// <summary>Optional per-vertex COLOR_0 attribute (glTF multiplies base color by it).</summary>
    public const int VertexColorAttributeLocation = 5;

    public static IReadOnlyList<string> ToonUniforms { get; } =
    [
        ViewProj, Model, UseSkinning, Bones, ExpressionST,
        BaseTex, ShadeTex, UseShadeTexture,
        MatcapTex, UseMatcap, MatcapFactor,
        NormalTex, UseNormalMap, NormalScale,
        EmissiveTex, UseEmissiveTexture, EmissiveStrength,
        BaseColor, ShadeColor, EmissiveColor,
        AlphaMode, AlphaCutoff, AlphaToCoverage, IsUnlit, IsMToon,
        CameraPos, LightDir, LightColor, AmbientColor, SpecularIntensity,
        ShadowThreshold, ShadowSmoothness, ShadowTintStrength,
        ShadingShift, ShadingToony, GiEqualization,
        RimColor, RimIntensity, RimPower, RimLift, RimLightingMix,
        SecondaryRimColor, SecondaryRimIntensity,
        HalftoneStrength, HalftoneScale, ScanlineStrength, SaturationBoost, SrgbOutput, Time
    ];

    public static IReadOnlyList<string> OutlineUniforms { get; } =
    [
        ViewProj, Model, UseSkinning, Bones, ExpressionST,
        OutlineWidth, OutlineWidthMode, OutlineLightingMix, ViewportHeight,
        LightDir, LightColor, BaseTex, BaseColor, OutlineColor, AlphaMode, AlphaCutoff, AlphaToCoverage, SrgbOutput
    ];

    public static IReadOnlyList<string> GroundShadowUniforms { get; } =
    [
        ViewProj, GroundCenter, GroundHalfExtent, ShadowColor, ShadowOpacity
    ];
}

using System.Numerics;

using FuFuVrm;
using FuFuVrm.Spec;

namespace FuFuVrm.MToon;

/// <summary>
/// The MToon shading inputs that live in <see cref="MToonData"/> / the glTF material, pulled into plain values
/// for the CPU reference shader. Defaults follow the VRMC_materials_mtoon schema:
/// <c>shadingShiftFactor = 0</c>, <c>shadingToonyFactor = 0.9</c>, <c>shadeColorFactor = [0, 0, 0]</c>.
/// </summary>
public readonly record struct MToonShadingParameters(
    Vector3 BaseColor,
    Vector3 ShadeColor,
    float ShadingShiftFactor = MToonCpuShading.DefaultShadingShiftFactor,
    float ShadingToonyFactor = MToonCpuShading.DefaultShadingToonyFactor)
{
    /// <summary>Builds the parameters from a parsed material (<see cref="VrmMaterialInfo.BaseColorFactor"/> rgb +
    /// the nullable <see cref="MToonData"/> fields, absent fields fall back to the schema defaults).</summary>
    public static MToonShadingParameters FromMaterial(VrmMaterialInfo material)
    {
        ArgumentNullException.ThrowIfNull(material);
        var baseColor = new Vector3(material.BaseColorFactor.X, material.BaseColorFactor.Y, material.BaseColorFactor.Z);
        return FromMToonData(baseColor, material.MToon);
    }

    public static MToonShadingParameters FromMToonData(Vector3 baseColor, MToonData? mtoon) => new(
        baseColor,
        mtoon?.ShadeColorFactor ?? Vector3.Zero,
        mtoon?.ShadingShiftFactor ?? MToonCpuShading.DefaultShadingShiftFactor,
        mtoon?.ShadingToonyFactor ?? MToonCpuShading.DefaultShadingToonyFactor);
}

/// <summary>
/// L8 CPU reference shading: the MToon lit/shade split and the parametric rim / outline colour mixing,
/// evaluated on the CPU with no GPU. The forward shader itself was not part of the decompiled C# assemblies,
/// so the formulas below are a documented reference model derived from the MToon10 property semantics
/// (MToon10Prop: ShadeColorFactor / ShadingShiftFactor / ShadingToonyFactor / ParametricRim* / RimLightingMixFactor
/// / OutlineColorFactor / OutlineLightingMixFactor) — see <see cref="LitFactor"/> for the exact math.
/// All colours are linear RGB (the same domain as glTF baseColorFactor / shadeColorFactor in this library).
/// </summary>
public static class MToonCpuShading
{
    // VRMC_materials_mtoon defaults.
    public const float DefaultShadingShiftFactor = 0f;
    public const float DefaultShadingToonyFactor = 0.9f;
    public const float DefaultRimFresnelPowerFactor = 5f;
    public const float DefaultRimLiftFactor = 0f;
    public const float DefaultRimLightingMixFactor = 0f;
    public const float DefaultOutlineLightingMixFactor = 0f;

    // VRMC_materials_mtoon ranges.
    public const float MinShadingShiftFactor = -1f;
    public const float MaxShadingShiftFactor = 1f;

    /// <summary>
    /// Lit weight in [0, 1] for one light, from <c>NdotL</c> (dot of the unit surface normal and the unit
    /// direction towards the light, -1..1) and the two MToon10 shading properties.
    ///
    /// <code>
    /// shifted = clamp(NdotL, -1, 1) + clamp(shadingShiftFactor, -1, 1)
    /// smooth  = clamp01(shifted)                          // Lambert-ish, toony = 0
    /// stepped = shifted &gt;= 0 ? 1 : 0                     // cel boundary, toony = 1
    /// lit     = lerp(smooth, stepped, clamp01(shadingToonyFactor))
    /// </code>
    ///
    /// Properties: toony = 0 gives smooth clamped Lambert; toony = 1 gives a hard step whose boundary sits at
    /// <c>NdotL = -shadingShiftFactor</c> (positive shift = bigger lit region, negative shift = bigger shade
    /// region); values in between blend the two monotonically and stay inside [0, 1].
    /// At the exact step boundary (<c>shifted == 0</c>) the surface counts as lit.
    /// </summary>
    public static float LitFactor(float ndotL, float shadingShiftFactor, float shadingToonyFactor)
    {
        var shifted = Math.Clamp(ndotL, -1f, 1f) + Math.Clamp(shadingShiftFactor, MinShadingShiftFactor, MaxShadingShiftFactor);
        var smooth = Math.Clamp(shifted, 0f, 1f);
        var stepped = shifted >= 0f ? 1f : 0f;
        var toony = Math.Clamp(shadingToonyFactor, 0f, 1f);
        return smooth + (stepped - smooth) * toony;
    }

    /// <summary><see cref="LitFactor(float,float,float)"/> from a normal and light direction (normalised here;
    /// zero vectors yield NdotL = 0).</summary>
    public static float LitFactor(
        Vector3 normal,
        Vector3 lightDirection,
        float shadingShiftFactor = DefaultShadingShiftFactor,
        float shadingToonyFactor = DefaultShadingToonyFactor)
    {
        var n = VrmMath.NormalizeSafe(normal);
        var l = VrmMath.NormalizeSafe(lightDirection);
        return LitFactor(Vector3.Dot(n, l), shadingShiftFactor, shadingToonyFactor);
    }

    /// <summary>
    /// CPU shaded colour: <c>lerp(shadeColor, baseColor, lit)</c>.
    /// </summary>
    public static Vector3 Shade(Vector3 baseColor, Vector3 shadeColor, float shadingShiftFactor, float shadingToonyFactor, float ndotL)
        => Vector3.Lerp(shadeColor, baseColor, LitFactor(ndotL, shadingShiftFactor, shadingToonyFactor));

    public static Vector3 Shade(in MToonShadingParameters parameters, float ndotL)
        => Shade(parameters.BaseColor, parameters.ShadeColor, parameters.ShadingShiftFactor, parameters.ShadingToonyFactor, ndotL);

    public static Vector3 Shade(in MToonShadingParameters parameters, Vector3 normal, Vector3 lightDirection)
    {
        var lit = LitFactor(normal, lightDirection, parameters.ShadingShiftFactor, parameters.ShadingToonyFactor);
        return Vector3.Lerp(parameters.ShadeColor, parameters.BaseColor, lit);
    }

    /// <summary>
    /// Multiplies <paramref name="color"/> by a lighting factor: <c>lerp(1, litFactor, clamp01(lightingMix))</c>
    /// (mix 0 = unlit colour, mix 1 = fully lit with the surface's lit factor).
    /// </summary>
    public static Vector3 ApplyLightingMix(Vector3 color, float lightingMix, float litFactor)
    {
        var mix = Math.Clamp(lightingMix, 0f, 1f);
        var factor = 1f + (Math.Clamp(litFactor, 0f, 1f) - 1f) * mix;
        return color * factor;
    }

    /// <summary>
    /// Parametric rim (MToon10 <c>parametricRimColorFactor</c> / <c>parametricRimFresnelPowerFactor</c> /
    /// <c>parametricRimLiftFactor</c> / <c>rimLightingMixFactor</c>):
    /// <code>
    /// fresnel = pow(clamp01(1 - clamp01(NdotV) + rimLiftFactor), max(rimFresnelPowerFactor, 0))
    /// rim     = rimColor * fresnel * lerp(1, litFactor, clamp01(rimLightingMixFactor))
    /// </code>
    /// <paramref name="ndotV"/> is the dot of the surface normal and the view direction (1 facing the camera,
    /// 0 at the silhouette).
    /// </summary>
    public static Vector3 Rim(
        Vector3 rimColor,
        float fresnelPower,
        float lift,
        float lightingMix,
        float ndotV,
        float litFactor)
    {
        var fresnel = MathF.Pow(Math.Clamp(1f - Math.Clamp(ndotV, 0f, 1f) + lift, 0f, 1f), MathF.Max(fresnelPower, 0f));
        return ApplyLightingMix(rimColor * fresnel, lightingMix, litFactor);
    }

    /// <summary>
    /// Outline colour (MToon10 <c>outlineColorFactor</c> / <c>outlineLightingMixFactor</c>):
    /// <c>outlineColor * lerp(1, litFactor, clamp01(outlineLightingMixFactor))</c>.
    /// The outline WIDTH (metres / pixels) is already resolved by <see cref="MToonOutlineWidth"/>
    /// (<see cref="MToonOutlineWidth.WorldPixelWidth"/> / <see cref="MToonOutlineWidth.ScreenPixelWidth"/>).
    /// </summary>
    public static Vector3 OutlineColor(Vector3 outlineColor, float outlineLightingMix, float litFactor)
        => ApplyLightingMix(outlineColor, outlineLightingMix, litFactor);
}

using FuFuVrm;
using FuFuVrm.Spec;

namespace FuFuVrm.Export;

/// <summary>
/// Enum → JSON spelling for the VRM 1.0 document (VRMC_vrm / VRMC_materials_mtoon).
/// The spellings are the ones UniVRM's generated <c>GltfSerializer</c> emits via
/// <c>f.Value(value.Type.ToString())</c> over lowercase-first enums
/// (study/decompiled/VRM10/UniGLTF.Extensions.VRMC_vrm/{LookAtType,FirstPersonType,ExpressionOverrideType,MaterialColorType}.cs).
/// Unknown values throw instead of silently emitting a name the reader would coerce to a default.
/// </summary>
internal static class VrmJsonNames
{
    public static string ToJsonName(VrmLookAtType type) => type switch
    {
        VrmLookAtType.Bone => "bone",
        VrmLookAtType.Expression => "expression",
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, "unknown VrmLookAtType"),
    };

    public static string ToJsonName(VrmFirstPersonFlag flag) => flag switch
    {
        VrmFirstPersonFlag.Auto => "auto",
        VrmFirstPersonFlag.Both => "both",
        VrmFirstPersonFlag.ThirdPersonOnly => "thirdPersonOnly",
        VrmFirstPersonFlag.FirstPersonOnly => "firstPersonOnly",
        _ => throw new ArgumentOutOfRangeException(nameof(flag), flag, "unknown VrmFirstPersonFlag"),
    };

    public static string ToJsonName(VrmExpressionOverride value) => value switch
    {
        VrmExpressionOverride.None => "none",
        VrmExpressionOverride.Block => "block",
        VrmExpressionOverride.Blend => "blend",
        _ => throw new ArgumentOutOfRangeException(nameof(value), value, "unknown VrmExpressionOverride"),
    };

    public static string ToJsonName(VrmMaterialColorType type) => type switch
    {
        VrmMaterialColorType.Color => "color",
        VrmMaterialColorType.EmissionColor => "emissionColor",
        VrmMaterialColorType.ShadeColor => "shadeColor",
        VrmMaterialColorType.MatcapColor => "matcapColor",
        VrmMaterialColorType.RimColor => "rimColor",
        VrmMaterialColorType.OutlineColor => "outlineColor",
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, "unknown VrmMaterialColorType"),
    };
}

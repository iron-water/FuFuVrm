using System.Globalization;
using System.Numerics;

using FuFuVrm;
using FuFuVrm.Spec;

namespace FuFuVrm.Export;

using VrmExpression = FuFuVrm.Spec.VrmExpression;

/// <summary>
/// Field-by-field comparison of two normalized <see cref="VrmDoc"/>s, used to prove that
/// "VrmDoc → JSON → VrmReader" is lossless. <see cref="Describe"/> flattens a document into one
/// line per field (dictionary keys sorted ordinal, floats in round-trip "R" text), so a
/// roundtrip is lossless exactly when both descriptions have the same lines.
///
/// Normalization the comparison applies on purpose (it is what VrmReader can represent):
///   · <see cref="MToonData.SpecVersion"/>: null and "" are the same value, because VrmReader
///     reads an absent specVersion as "" (VrmReader.ReadMToon → Str(m, "specVersion")).
/// Everything else is compared strictly (including nullable MToon fields and float bit patterns).
/// </summary>
public static class VrmDocComparer
{
    /// <summary>Line-level diff: "- " lines only in <paramref name="expected"/>, "+ " only in <paramref name="actual"/>.</summary>
    public static IReadOnlyList<string> Differences(VrmDoc expected, VrmDoc actual)
    {
        ArgumentNullException.ThrowIfNull(expected);
        ArgumentNullException.ThrowIfNull(actual);

        var expectedLines = Describe(expected);
        var actualLines = Describe(actual);
        var expectedSet = new HashSet<string>(expectedLines, StringComparer.Ordinal);
        var actualSet = new HashSet<string>(actualLines, StringComparer.Ordinal);

        var differences = new List<string>();
        foreach (var line in expectedLines)
        {
            if (!actualSet.Contains(line))
            {
                differences.Add("- " + line);
            }
        }

        foreach (var line in actualLines)
        {
            if (!expectedSet.Contains(line))
            {
                differences.Add("+ " + line);
            }
        }

        return differences;
    }

    public static bool AreEqual(VrmDoc expected, VrmDoc actual) => Differences(expected, actual).Count == 0;

    /// <summary>Canonical one-line-per-field dump of a normalized document.</summary>
    public static List<string> Describe(VrmDoc doc)
    {
        ArgumentNullException.ThrowIfNull(doc);

        var lines = new List<string>
        {
            $"version={doc.SourceVersion}",
            $"name={doc.Name}",
            $"meta.version={doc.Version}",
            $"author={doc.Author}",
            $"license={doc.License}",
        };

        lines.Add($"humanoid.count={doc.HumanoidBones.Count}");
        foreach (var bone in doc.HumanoidBones.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            lines.Add($"humanoid[{bone.Key}]={bone.Value}");
        }

        var lookAt = doc.LookAt;
        lines.Add($"lookAt.type={lookAt.Type}");
        lines.Add($"lookAt.offsetFromHeadBone={V3(lookAt.OffsetFromHead)}");
        lines.Add($"lookAt.rangeMapHorizontalInner={Range(lookAt.HorizontalInner)}");
        lines.Add($"lookAt.rangeMapHorizontalOuter={Range(lookAt.HorizontalOuter)}");
        lines.Add($"lookAt.rangeMapVerticalDown={Range(lookAt.VerticalDown)}");
        lines.Add($"lookAt.rangeMapVerticalUp={Range(lookAt.VerticalUp)}");

        lines.Add($"firstPerson.count={doc.FirstPersonMeshAnnotations.Count}");
        for (var i = 0; i < doc.FirstPersonMeshAnnotations.Count; i++)
        {
            var annotation = doc.FirstPersonMeshAnnotations[i];
            lines.Add($"firstPerson[{i}]=(node={annotation.Node},flag={annotation.Flag})");
        }

        lines.Add($"expressions.count={doc.Expressions.Count}");
        foreach (var key in doc.Expressions.Keys.OrderBy(k => k, StringComparer.Ordinal))
        {
            DescribeExpression(lines, key, doc.Expressions[key]);
        }

        lines.Add($"materials.count={doc.Materials.Count}");
        for (var i = 0; i < doc.Materials.Count; i++)
        {
            DescribeMaterial(lines, i, doc.Materials[i]);
        }

        return lines;
    }

    private static void DescribeExpression(List<string> lines, string key, VrmExpression expression)
    {
        var p = $"expressions[{key}]";
        lines.Add($"{p}.key={expression.Key}");
        lines.Add($"{p}.preset={expression.Preset}");
        lines.Add($"{p}.isBinary={expression.IsBinary}");
        lines.Add($"{p}.overrideBlink={expression.OverrideBlink}");
        lines.Add($"{p}.overrideLookAt={expression.OverrideLookAt}");
        lines.Add($"{p}.overrideMouth={expression.OverrideMouth}");

        lines.Add($"{p}.morphTargetBinds.count={expression.MorphTargetBinds.Count}");
        for (var i = 0; i < expression.MorphTargetBinds.Count; i++)
        {
            var bind = expression.MorphTargetBinds[i];
            lines.Add($"{p}.morphTargetBinds[{i}]=(node={bind.Node},index={bind.Index},weight={F(bind.Weight)})");
        }

        lines.Add($"{p}.materialColorBinds.count={expression.MaterialColorBinds.Count}");
        for (var i = 0; i < expression.MaterialColorBinds.Count; i++)
        {
            var bind = expression.MaterialColorBinds[i];
            lines.Add($"{p}.materialColorBinds[{i}]=(material={bind.Material},type={bind.Type},targetValue={V4(bind.TargetValue)})");
        }

        lines.Add($"{p}.textureTransformBinds.count={expression.TextureTransformBinds.Count}");
        for (var i = 0; i < expression.TextureTransformBinds.Count; i++)
        {
            var bind = expression.TextureTransformBinds[i];
            lines.Add($"{p}.textureTransformBinds[{i}]=(material={bind.Material},scale={V2(bind.Scale)},offset={V2(bind.Offset)})");
        }
    }

    private static void DescribeMaterial(List<string> lines, int index, VrmMaterialInfo material)
    {
        var p = $"materials[{index}]";
        lines.Add($"{p}.name={material.Name}");
        lines.Add($"{p}.baseColorFactor={V4(material.BaseColorFactor)}");

        var mtoon = material.MToon;
        if (mtoon is null)
        {
            lines.Add($"{p}.mtoon=<null>");
            return;
        }

        var m = $"{p}.mtoon";
        lines.Add($"{m}.specVersion={mtoon.SpecVersion ?? string.Empty}");
        lines.Add($"{m}.transparentWithZWrite={Bool(mtoon.TransparentWithZWrite)}");
        lines.Add($"{m}.renderQueueOffsetNumber={Int(mtoon.RenderQueueOffsetNumber)}");
        lines.Add($"{m}.shadeColorFactor={V3Opt(mtoon.ShadeColorFactor)}");
        lines.Add($"{m}.shadingShiftFactor={FloatOpt(mtoon.ShadingShiftFactor)}");
        lines.Add($"{m}.shadingToonyFactor={FloatOpt(mtoon.ShadingToonyFactor)}");
        lines.Add($"{m}.giEqualizationFactor={FloatOpt(mtoon.GiEqualizationFactor)}");
        lines.Add($"{m}.matcapFactor={V3Opt(mtoon.MatcapFactor)}");
        lines.Add($"{m}.parametricRimColorFactor={V3Opt(mtoon.ParametricRimColorFactor)}");
        lines.Add($"{m}.rimLightingMixFactor={FloatOpt(mtoon.RimLightingMixFactor)}");
        lines.Add($"{m}.parametricRimFresnelPowerFactor={FloatOpt(mtoon.ParametricRimFresnelPowerFactor)}");
        lines.Add($"{m}.parametricRimLiftFactor={FloatOpt(mtoon.ParametricRimLiftFactor)}");
        lines.Add($"{m}.outlineWidthMode={mtoon.OutlineWidthMode ?? "<null>"}");
        lines.Add($"{m}.outlineWidthFactor={FloatOpt(mtoon.OutlineWidthFactor)}");
        lines.Add($"{m}.outlineColorFactor={V3Opt(mtoon.OutlineColorFactor)}");
        lines.Add($"{m}.outlineLightingMixFactor={FloatOpt(mtoon.OutlineLightingMixFactor)}");
        lines.Add($"{m}.uvAnimationScrollXSpeedFactor={FloatOpt(mtoon.UvAnimationScrollXSpeedFactor)}");
        lines.Add($"{m}.uvAnimationScrollYSpeedFactor={FloatOpt(mtoon.UvAnimationScrollYSpeedFactor)}");
        lines.Add($"{m}.uvAnimationRotationSpeedFactor={FloatOpt(mtoon.UvAnimationRotationSpeedFactor)}");
    }

    private static string F(float value) => value.ToString("R", CultureInfo.InvariantCulture);

    private static string Bool(bool? value) => value.HasValue ? (value.Value ? "true" : "false") : "<null>";

    private static string Int(int? value) => value.HasValue ? value.Value.ToString(CultureInfo.InvariantCulture) : "<null>";

    private static string FloatOpt(float? value) => value.HasValue ? F(value.Value) : "<null>";

    private static string V2(Vector2 value) => $"({F(value.X)},{F(value.Y)})";

    private static string V3(Vector3 value) => $"({F(value.X)},{F(value.Y)},{F(value.Z)})";

    private static string V4(Vector4 value) => $"({F(value.X)},{F(value.Y)},{F(value.Z)},{F(value.W)})";

    private static string V3Opt(Vector3? value) => value.HasValue ? V3(value.Value) : "<null>";

    private static string Range(VrmLookAtRangeMap map) => $"(inputMaxValue={F(map.InputMaxValue)},outputScale={F(map.OutputScale)})";
}

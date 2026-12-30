using System.Numerics;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

using FuFuVrm;
using FuFuVrm.Spec;

namespace FuFuVrm.Export;

using VrmExpression = FuFuVrm.Spec.VrmExpression;

/// <summary>
/// Writes a normalized <see cref="VrmDoc"/> back out as a VRM 1.0 glTF JSON document
/// (extensions.VRMC_vrm + materials[].extensions.VRMC_materials_mtoon).
///
/// Scope: VRM 1.0 only. A VRM 0.x-sourced <see cref="VrmDoc"/> is already normalized into the
/// VRM 1.0-shaped model by <see cref="VrmReader"/>, so it is written as VRM 1.0 as well
/// (only <see cref="VrmDoc.SourceVersion"/> changes on a re-read); no VRM 0.x output is produced.
///
/// Field names follow UniVRM's generated serializers
/// (study/decompiled/VRM10/UniGLTF.Extensions.VRMC_vrm/GltfSerializer.cs and
/// study/decompiled/VRM10/UniGLTF.Extensions.VRMC_materials_mtoon/GltfSerializer.cs).
///
/// Roundtrip contract (VrmDoc → JSON → <see cref="VrmReader.ReadFromJson"/> = VrmDoc, checked with
/// <see cref="VrmDocComparer"/>):
///   · <see cref="VrmExpression.Key"/> must equal its key in <see cref="VrmDoc.Expressions"/> and
///     <c>Preset == VrmExpressionPresets.ParseVrm1Key(key)</c> — the section (preset / custom) is
///     chosen from the key, exactly like VrmReader derives Preset from the key.
///   · nullable MToon fields are only written when they have a value, so an absent field stays
///     absent, except <see cref="MToonData.SpecVersion"/>: VrmReader reads a missing specVersion
///     as "" (never null), so null and "" are the same normalized value.
///   · empty collections are omitted rather than written as [] (same as UniVRM), which re-reads
///     as an empty collection.
///
/// Output is deterministic: sorted keys, fixed property order, shortest round-trip float text.
/// </summary>
public static class VrmWriter
{
    /// <summary>Extension key for the VRM 1.0 avatar extension.</summary>
    public const string VrmExtensionName = "VRMC_vrm";

    /// <summary>Extension key for the MToon material extension.</summary>
    public const string MToonExtensionName = "VRMC_materials_mtoon";

    /// <summary>VRMC_vrm.specVersion written by this writer.</summary>
    public const string VrmSpecVersion = "1.0";

    /// <summary>asset.generator written by this writer.</summary>
    public const string Generator = "VrmCleanRoom VrmWriter";

    private const string GltfVersion = "2.0";

    private static readonly JsonWriterOptions Options = new()
    {
        Indented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>Exports the document as indented UTF-8 JSON text (no BOM).</summary>
    public static string Write(VrmDoc doc) => Encoding.UTF8.GetString(WriteUtf8(doc));

    /// <summary>Exports the document as UTF-8 JSON bytes (no BOM).</summary>
    public static byte[] WriteUtf8(VrmDoc doc)
    {
        ArgumentNullException.ThrowIfNull(doc);
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, Options))
        {
            WriteTo(writer, doc);
        }

        return stream.ToArray();
    }

    /// <summary>Writes the document into an existing <see cref="Utf8JsonWriter"/> (one root object).</summary>
    public static void WriteTo(Utf8JsonWriter writer, VrmDoc doc)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(doc);

        writer.WriteStartObject();

        writer.WritePropertyName("asset");
        writer.WriteStartObject();
        writer.WriteString("version", GltfVersion);
        writer.WriteString("generator", Generator);
        writer.WriteEndObject();

        writer.WritePropertyName("extensionsUsed");
        writer.WriteStartArray();
        writer.WriteStringValue(VrmExtensionName);
        if (UsesMToon(doc))
        {
            writer.WriteStringValue(MToonExtensionName);
        }

        writer.WriteEndArray();

        if (doc.Materials.Count > 0)
        {
            WriteMaterials(writer, doc.Materials);
        }

        writer.WritePropertyName("extensions");
        writer.WriteStartObject();
        writer.WritePropertyName(VrmExtensionName);
        WriteVrmExtension(writer, doc);
        writer.WriteEndObject();

        writer.WriteEndObject();
    }

    private static bool UsesMToon(VrmDoc doc)
    {
        foreach (var material in doc.Materials)
        {
            if (material.MToon is not null)
            {
                return true;
            }
        }

        return false;
    }

    // ---------- extensions.VRMC_vrm ----------

    private static void WriteVrmExtension(Utf8JsonWriter writer, VrmDoc doc)
    {
        writer.WriteStartObject();
        writer.WriteString("specVersion", VrmSpecVersion);

        writer.WritePropertyName("meta");
        writer.WriteStartObject();
        writer.WriteString("name", doc.Name);
        writer.WriteString("version", doc.Version);
        writer.WritePropertyName("authors");
        writer.WriteStartArray();
        writer.WriteStringValue(doc.Author);
        writer.WriteEndArray();
        if (!string.IsNullOrEmpty(doc.License))
        {
            writer.WriteString("licenseUrl", doc.License);
        }

        writer.WriteEndObject();

        if (doc.HumanoidBones.Count > 0)
        {
            writer.WritePropertyName("humanoid");
            writer.WriteStartObject();
            writer.WritePropertyName("humanBones");
            writer.WriteStartObject();
            foreach (var bone in doc.HumanoidBones.OrderBy(kv => kv.Key, StringComparer.Ordinal))
            {
                writer.WritePropertyName(bone.Key);
                writer.WriteStartObject();
                writer.WriteNumber("node", bone.Value);
                writer.WriteEndObject();
            }

            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        writer.WritePropertyName("lookAt");
        WriteLookAt(writer, doc.LookAt);

        if (doc.FirstPersonMeshAnnotations.Count > 0)
        {
            writer.WritePropertyName("firstPerson");
            writer.WriteStartObject();
            writer.WritePropertyName("meshAnnotations");
            writer.WriteStartArray();
            foreach (var annotation in doc.FirstPersonMeshAnnotations)
            {
                writer.WriteStartObject();
                writer.WriteNumber("node", annotation.Node);
                writer.WriteString("type", VrmJsonNames.ToJsonName(annotation.Flag));
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        if (doc.Expressions.Count > 0)
        {
            WriteExpressions(writer, doc.Expressions);
        }

        writer.WriteEndObject();
    }

    private static void WriteLookAt(Utf8JsonWriter writer, VrmLookAt lookAt)
    {
        writer.WriteStartObject();
        writer.WriteString("type", VrmJsonNames.ToJsonName(lookAt.Type));
        writer.WritePropertyName("offsetFromHeadBone");
        WriteVector3(writer, lookAt.OffsetFromHead);
        WriteRangeMap(writer, "rangeMapHorizontalInner", lookAt.HorizontalInner);
        WriteRangeMap(writer, "rangeMapHorizontalOuter", lookAt.HorizontalOuter);
        WriteRangeMap(writer, "rangeMapVerticalDown", lookAt.VerticalDown);
        WriteRangeMap(writer, "rangeMapVerticalUp", lookAt.VerticalUp);
        writer.WriteEndObject();
    }

    private static void WriteRangeMap(Utf8JsonWriter writer, string name, VrmLookAtRangeMap map)
    {
        writer.WritePropertyName(name);
        writer.WriteStartObject();
        writer.WriteNumber("inputMaxValue", map.InputMaxValue);
        writer.WriteNumber("outputScale", map.OutputScale);
        writer.WriteEndObject();
    }

    // ---------- expressions ----------

    private static void WriteExpressions(Utf8JsonWriter writer, Dictionary<string, VrmExpression> expressions)
    {
        // Same rule VrmReader uses to derive Preset: a preset key is one ParseVrm1Key understands,
        // and the JSON key of an expression is always the dictionary key.
        var presetKeys = new List<string>();
        var customKeys = new List<string>();
        foreach (var key in expressions.Keys.OrderBy(k => k, StringComparer.Ordinal))
        {
            if (VrmExpressionPresets.ParseVrm1Key(key) == VrmExpressionPreset.Custom)
            {
                customKeys.Add(key);
            }
            else
            {
                presetKeys.Add(key);
            }
        }

        writer.WritePropertyName("expressions");
        writer.WriteStartObject();

        if (presetKeys.Count > 0)
        {
            writer.WritePropertyName("preset");
            writer.WriteStartObject();
            foreach (var key in presetKeys)
            {
                writer.WritePropertyName(key);
                WriteExpression(writer, expressions[key]);
            }

            writer.WriteEndObject();
        }

        if (customKeys.Count > 0)
        {
            writer.WritePropertyName("custom");
            writer.WriteStartObject();
            foreach (var key in customKeys)
            {
                writer.WritePropertyName(key);
                WriteExpression(writer, expressions[key]);
            }

            writer.WriteEndObject();
        }

        writer.WriteEndObject();
    }

    private static void WriteExpression(Utf8JsonWriter writer, VrmExpression expression)
    {
        writer.WriteStartObject();

        if (expression.MorphTargetBinds.Count > 0)
        {
            writer.WritePropertyName("morphTargetBinds");
            writer.WriteStartArray();
            foreach (var bind in expression.MorphTargetBinds)
            {
                writer.WriteStartObject();
                writer.WriteNumber("node", bind.Node);
                writer.WriteNumber("index", bind.Index);
                writer.WriteNumber("weight", bind.Weight);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
        }

        if (expression.MaterialColorBinds.Count > 0)
        {
            writer.WritePropertyName("materialColorBinds");
            writer.WriteStartArray();
            foreach (var bind in expression.MaterialColorBinds)
            {
                writer.WriteStartObject();
                writer.WriteNumber("material", bind.Material);
                writer.WriteString("type", VrmJsonNames.ToJsonName(bind.Type));
                writer.WritePropertyName("targetValue");
                WriteVector4(writer, bind.TargetValue);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
        }

        if (expression.TextureTransformBinds.Count > 0)
        {
            writer.WritePropertyName("textureTransformBinds");
            writer.WriteStartArray();
            foreach (var bind in expression.TextureTransformBinds)
            {
                writer.WriteStartObject();
                writer.WriteNumber("material", bind.Material);
                writer.WritePropertyName("scale");
                WriteVector2(writer, bind.Scale);
                writer.WritePropertyName("offset");
                WriteVector2(writer, bind.Offset);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
        }

        writer.WriteBoolean("isBinary", expression.IsBinary);
        writer.WriteString("overrideBlink", VrmJsonNames.ToJsonName(expression.OverrideBlink));
        writer.WriteString("overrideLookAt", VrmJsonNames.ToJsonName(expression.OverrideLookAt));
        writer.WriteString("overrideMouth", VrmJsonNames.ToJsonName(expression.OverrideMouth));

        writer.WriteEndObject();
    }

    // ---------- materials ----------

    private static void WriteMaterials(Utf8JsonWriter writer, List<VrmMaterialInfo> materials)
    {
        writer.WritePropertyName("materials");
        writer.WriteStartArray();
        foreach (var material in materials)
        {
            writer.WriteStartObject();
            writer.WriteString("name", material.Name);
            writer.WritePropertyName("pbrMetallicRoughness");
            writer.WriteStartObject();
            writer.WritePropertyName("baseColorFactor");
            WriteVector4(writer, material.BaseColorFactor);
            writer.WriteEndObject();

            var mtoon = material.MToon;
            if (mtoon is not null)
            {
                writer.WritePropertyName("extensions");
                writer.WriteStartObject();
                writer.WritePropertyName(MToonExtensionName);
                WriteMToon(writer, mtoon);
                writer.WriteEndObject();
            }

            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }

    /// <summary>Property order matches MToonData's declaration order = UniVRM's serializer order.</summary>
    private static void WriteMToon(Utf8JsonWriter writer, MToonData mtoon)
    {
        writer.WriteStartObject();
        if (!string.IsNullOrEmpty(mtoon.SpecVersion))
        {
            writer.WriteString("specVersion", mtoon.SpecVersion);
        }

        if (mtoon.TransparentWithZWrite.HasValue)
        {
            writer.WriteBoolean("transparentWithZWrite", mtoon.TransparentWithZWrite.Value);
        }

        if (mtoon.RenderQueueOffsetNumber.HasValue)
        {
            writer.WriteNumber("renderQueueOffsetNumber", mtoon.RenderQueueOffsetNumber.Value);
        }

        if (mtoon.ShadeColorFactor.HasValue)
        {
            writer.WritePropertyName("shadeColorFactor");
            WriteVector3(writer, mtoon.ShadeColorFactor.Value);
        }

        WriteOptionalNumber(writer, "shadingShiftFactor", mtoon.ShadingShiftFactor);
        WriteOptionalNumber(writer, "shadingToonyFactor", mtoon.ShadingToonyFactor);
        WriteOptionalNumber(writer, "giEqualizationFactor", mtoon.GiEqualizationFactor);

        if (mtoon.MatcapFactor.HasValue)
        {
            writer.WritePropertyName("matcapFactor");
            WriteVector3(writer, mtoon.MatcapFactor.Value);
        }

        if (mtoon.ParametricRimColorFactor.HasValue)
        {
            writer.WritePropertyName("parametricRimColorFactor");
            WriteVector3(writer, mtoon.ParametricRimColorFactor.Value);
        }

        WriteOptionalNumber(writer, "rimLightingMixFactor", mtoon.RimLightingMixFactor);
        WriteOptionalNumber(writer, "parametricRimFresnelPowerFactor", mtoon.ParametricRimFresnelPowerFactor);
        WriteOptionalNumber(writer, "parametricRimLiftFactor", mtoon.ParametricRimLiftFactor);

        if (mtoon.OutlineWidthMode is not null)
        {
            writer.WriteString("outlineWidthMode", mtoon.OutlineWidthMode);
        }

        WriteOptionalNumber(writer, "outlineWidthFactor", mtoon.OutlineWidthFactor);

        if (mtoon.OutlineColorFactor.HasValue)
        {
            writer.WritePropertyName("outlineColorFactor");
            WriteVector3(writer, mtoon.OutlineColorFactor.Value);
        }

        WriteOptionalNumber(writer, "outlineLightingMixFactor", mtoon.OutlineLightingMixFactor);
        WriteOptionalNumber(writer, "uvAnimationScrollXSpeedFactor", mtoon.UvAnimationScrollXSpeedFactor);
        WriteOptionalNumber(writer, "uvAnimationScrollYSpeedFactor", mtoon.UvAnimationScrollYSpeedFactor);
        WriteOptionalNumber(writer, "uvAnimationRotationSpeedFactor", mtoon.UvAnimationRotationSpeedFactor);
        writer.WriteEndObject();
    }

    private static void WriteOptionalNumber(Utf8JsonWriter writer, string name, float? value)
    {
        if (value.HasValue)
        {
            writer.WriteNumber(name, value.Value);
        }
    }

    // ---------- small helpers ----------

    private static void WriteVector2(Utf8JsonWriter writer, Vector2 value)
    {
        writer.WriteStartArray();
        writer.WriteNumberValue(value.X);
        writer.WriteNumberValue(value.Y);
        writer.WriteEndArray();
    }

    private static void WriteVector3(Utf8JsonWriter writer, Vector3 value)
    {
        writer.WriteStartArray();
        writer.WriteNumberValue(value.X);
        writer.WriteNumberValue(value.Y);
        writer.WriteNumberValue(value.Z);
        writer.WriteEndArray();
    }

    private static void WriteVector4(Utf8JsonWriter writer, Vector4 value)
    {
        writer.WriteStartArray();
        writer.WriteNumberValue(value.X);
        writer.WriteNumberValue(value.Y);
        writer.WriteNumberValue(value.Z);
        writer.WriteNumberValue(value.W);
        writer.WriteEndArray();
    }
}

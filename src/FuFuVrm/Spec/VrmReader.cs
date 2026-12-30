using System.Numerics;
using System.Text.Json;

using FuFuVrm;
using FuFuVrm.SpringBone;

namespace FuFuVrm.Spec;

/// <summary>
/// Reads a VRM 0.x or VRM 1.0 document (JSON glTF) into the normalized <see cref="VrmDoc"/>.
/// VRM 0.x is migrated to VRM 1.0-shaped data with the same semantics as UniVRM's
/// MigrationVrm* helpers (blendShapeGroups → expressions, firstPerson.lookAt → lookAt ranges,
/// meshAnnotations.mesh → node, weight percent → 0..1).
/// </summary>
public static class VrmReader
{
    public static VrmDoc ReadFromGlb(ReadOnlySpan<byte> glb) => ReadFromJson(GlbContainer.Read(glb).Json);

    public static VrmDoc ReadFromJson(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (root.TryGetProperty("extensions", out var extensions) && extensions.ValueKind == JsonValueKind.Object)
        {
            if (extensions.TryGetProperty("VRMC_vrm", out var vrm1) && vrm1.ValueKind == JsonValueKind.Object)
            {
                return ReadVrm1(root, vrm1);
            }

            if (extensions.TryGetProperty("VRM", out var vrm0) && vrm0.ValueKind == JsonValueKind.Object)
            {
                return ReadVrm0(root, vrm0);
            }
        }

        throw new InvalidDataException("No VRMC_vrm (1.0) or VRM (0.x) extension found.");
    }

    // ---------- VRM 1.0 ----------

    private static VrmDoc ReadVrm1(JsonElement root, JsonElement vrm)
    {
        var doc = new VrmDoc { SourceVersion = VrmSpecVersion.Vrm1 };
        if (vrm.TryGetProperty("meta", out var meta))
        {
            doc.Name = Str(meta, "name");
            doc.Version = Str(meta, "version");
            if (meta.TryGetProperty("authors", out var authors) && authors.ValueKind == JsonValueKind.Array && authors.GetArrayLength() > 0)
            {
                doc.Author = authors[0].GetString() ?? string.Empty;
            }

            doc.License = Str(meta, "licenseUrl");
        }

        ReadHumanoid(doc, vrm, vrm1HumanoidArray: true);

        if (vrm.TryGetProperty("lookAt", out var lookAt) && lookAt.ValueKind == JsonValueKind.Object)
        {
            doc.LookAt = ReadVrm1LookAt(lookAt);
        }

        if (vrm.TryGetProperty("firstPerson", out var firstPerson)
            && firstPerson.TryGetProperty("meshAnnotations", out var annotations)
            && annotations.ValueKind == JsonValueKind.Array)
        {
            foreach (var a in annotations.EnumerateArray())
            {
                if (a.ValueKind != JsonValueKind.Object || !a.TryGetProperty("node", out var node) || node.ValueKind != JsonValueKind.Number)
                {
                    continue;
                }

                var flag = ParseFirstPersonFlag(Str(a, "type", "auto"));
                doc.FirstPersonMeshAnnotations.Add(new VrmMeshAnnotation(node.GetInt32(), flag));
            }
        }

        if (vrm.TryGetProperty("expressions", out var expressions) && expressions.ValueKind == JsonValueKind.Object)
        {
            if (expressions.TryGetProperty("preset", out var preset) && preset.ValueKind == JsonValueKind.Object)
            {
                foreach (var p in preset.EnumerateObject())
                {
                    doc.Expressions[p.Name] = ReadVrm1Expression(p.Name, p.Value);
                }
            }

            if (expressions.TryGetProperty("custom", out var custom) && custom.ValueKind == JsonValueKind.Object)
            {
                foreach (var p in custom.EnumerateObject())
                {
                    doc.Expressions[p.Name] = ReadVrm1Expression(p.Name, p.Value);
                }
            }
        }

        ReadMaterials(root, doc);
        return doc;
    }

    private static VrmLookAt ReadVrm1LookAt(JsonElement lookAt)
    {
        var result = new VrmLookAt
        {
            Type = Str(lookAt, "type", "bone").Equals("expression", StringComparison.OrdinalIgnoreCase)
                ? VrmLookAtType.Expression
                : VrmLookAtType.Bone,
        };

        if (TryVec3(lookAt, "offsetFromHeadBone", out var offset))
        {
            result.OffsetFromHead = offset;
        }

        if (lookAt.TryGetProperty("rangeMapHorizontalInner", out var inner) && inner.ValueKind == JsonValueKind.Object)
        {
            result.HorizontalInner = ReadRangeMap(inner, result.HorizontalInner);
        }

        if (lookAt.TryGetProperty("rangeMapHorizontalOuter", out var outer) && outer.ValueKind == JsonValueKind.Object)
        {
            result.HorizontalOuter = ReadRangeMap(outer, result.HorizontalOuter);
        }

        if (lookAt.TryGetProperty("rangeMapVerticalDown", out var down) && down.ValueKind == JsonValueKind.Object)
        {
            result.VerticalDown = ReadRangeMap(down, result.VerticalDown);
        }

        if (lookAt.TryGetProperty("rangeMapVerticalUp", out var up) && up.ValueKind == JsonValueKind.Object)
        {
            result.VerticalUp = ReadRangeMap(up, result.VerticalUp);
        }

        return result;
    }

    private static VrmLookAtRangeMap ReadRangeMap(JsonElement element, VrmLookAtRangeMap fallback) =>
        new(Num(element, "inputMaxValue", fallback.InputMaxValue), Num(element, "outputScale", fallback.OutputScale));

    private static VrmExpression ReadVrm1Expression(string key, JsonElement e)
    {
        var expression = new VrmExpression
        {
            Key = key,
            Preset = VrmExpressionPresets.ParseVrm1Key(key),
            IsBinary = Bool(e, "isBinary", false),
            OverrideBlink = ParseOverride(Str(e, "overrideBlink", "none")),
            OverrideLookAt = ParseOverride(Str(e, "overrideLookAt", "none")),
            OverrideMouth = ParseOverride(Str(e, "overrideMouth", "none")),
        };

        if (e.ValueKind != JsonValueKind.Object)
        {
            return expression;
        }

        if (e.TryGetProperty("morphTargetBinds", out var morphBinds) && morphBinds.ValueKind == JsonValueKind.Array)
        {
            foreach (var b in morphBinds.EnumerateArray())
            {
                expression.MorphTargetBinds.Add(new VrmMorphTargetBind(
                    Int(b, "node", -1), Int(b, "index", -1), Num(b, "weight", 1f)));
            }
        }

        if (e.TryGetProperty("materialColorBinds", out var colorBinds) && colorBinds.ValueKind == JsonValueKind.Array)
        {
            foreach (var b in colorBinds.EnumerateArray())
            {
                var type = ParseMaterialColorType(Str(b, "type", "color"));
                if (type is null || !TryVec4(b, "targetValue", out var target))
                {
                    continue;
                }

                expression.MaterialColorBinds.Add(new VrmMaterialColorBind(Int(b, "material", -1), type.Value, target));
            }
        }

        if (e.TryGetProperty("textureTransformBinds", out var uvBinds) && uvBinds.ValueKind == JsonValueKind.Array)
        {
            foreach (var b in uvBinds.EnumerateArray())
            {
                if (!TryVec2(b, "scale", out var scale) || !TryVec2(b, "offset", out var offset))
                {
                    continue;
                }

                expression.TextureTransformBinds.Add(new VrmTextureTransformBind(Int(b, "material", -1), scale, offset));
            }
        }

        return expression;
    }

    // ---------- VRM 0.x → normalized ----------

    private static VrmDoc ReadVrm0(JsonElement root, JsonElement vrm)
    {
        var doc = new VrmDoc { SourceVersion = VrmSpecVersion.Vrm0 };
        if (vrm.TryGetProperty("meta", out var meta))
        {
            doc.Name = Str(meta, "title");
            doc.Version = Str(meta, "version");
            doc.Author = Str(meta, "author");
            doc.License = Str(meta, "licenseName");
        }

        ReadHumanoid(doc, vrm, vrm1HumanoidArray: false);

        var materialNames = new List<string>();
        if (root.TryGetProperty("materials", out var mats) && mats.ValueKind == JsonValueKind.Array)
        {
            foreach (var m in mats.EnumerateArray())
            {
                var name = Str(m, "name");
                materialNames.Add(name);
                var baseColor = Vector4.One;
                if (m.TryGetProperty("pbrMetallicRoughness", out var pbr)
                    && pbr.ValueKind == JsonValueKind.Object
                    && TryVec4(pbr, "baseColorFactor", out var factor))
                {
                    baseColor = factor;
                }

                doc.Materials.Add(new VrmMaterialInfo { Name = name, BaseColorFactor = baseColor });
            }
        }

        var meshToNode = BuildMeshToNode(root);

        if (vrm.TryGetProperty("firstPerson", out var firstPerson) && firstPerson.ValueKind == JsonValueKind.Object)
        {
            MigrateVrm0FirstPerson(doc, root, firstPerson, meshToNode);
        }

        if (vrm.TryGetProperty("blendShapeMaster", out var blendShapeMaster)
            && blendShapeMaster.TryGetProperty("blendShapeGroups", out var groups)
            && groups.ValueKind == JsonValueKind.Array)
        {
            foreach (var group in groups.EnumerateArray())
            {
                MigrateVrm0BlendShapeGroup(doc, group, meshToNode, materialNames);
            }
        }

        return doc;
    }

    private static void MigrateVrm0FirstPerson(VrmDoc doc, JsonElement root, JsonElement firstPerson, Dictionary<int, int> meshToNode)
    {
        var lookAtType = Str(firstPerson, "lookAtTypeName", "Bone");
        var type = lookAtType.Equals("blendshape", StringComparison.OrdinalIgnoreCase) ? VrmLookAtType.Expression : VrmLookAtType.Bone;
        var defaultYRange = type == VrmLookAtType.Bone ? 10f : 1f;

        var lookAt = new VrmLookAt
        {
            Type = type,
            HorizontalInner = ReadVrm0RangeMap(firstPerson, "lookAtHorizontalInner", 90f, defaultYRange),
            HorizontalOuter = ReadVrm0RangeMap(firstPerson, "lookAtHorizontalOuter", 90f, defaultYRange),
            VerticalDown = ReadVrm0RangeMap(firstPerson, "lookAtVerticalDown", 90f, defaultYRange),
            VerticalUp = ReadVrm0RangeMap(firstPerson, "lookAtVerticalUp", 90f, defaultYRange),
        };
        if (TryVec3Object(firstPerson, "firstPersonBoneOffset", out var offset))
        {
            lookAt.OffsetFromHead = offset;
        }

        doc.LookAt = lookAt;

        if (firstPerson.TryGetProperty("meshAnnotations", out var annotations) && annotations.ValueKind == JsonValueKind.Array)
        {
            foreach (var a in annotations.EnumerateArray())
            {
                var mesh = Int(a, "mesh", -1);
                if (!meshToNode.TryGetValue(mesh, out var node))
                {
                    continue;
                }

                doc.FirstPersonMeshAnnotations.Add(new VrmMeshAnnotation(node, ParseFirstPersonFlag(Str(a, "firstPersonFlag", "auto"))));
            }
        }
    }

    private static VrmLookAtRangeMap ReadVrm0RangeMap(JsonElement firstPerson, string key, float defaultX, float defaultY)
    {
        if (firstPerson.TryGetProperty(key, out var map) && map.ValueKind == JsonValueKind.Object)
        {
            return new VrmLookAtRangeMap(Num(map, "xRange", defaultX), Num(map, "yRange", defaultY));
        }

        return new VrmLookAtRangeMap(defaultX, defaultY);
    }

    private static void MigrateVrm0BlendShapeGroup(
        VrmDoc doc,
        JsonElement group,
        Dictionary<int, int> meshToNode,
        List<string> materialNames)
    {
        var name = Str(group, "name");
        var presetName = Str(group, "presetName", "unknown");
        var preset = VrmExpressionPresets.ParseVrm0PresetName(presetName, name);
        var key = preset == VrmExpressionPreset.Custom ? name : VrmExpressionPresets.ToVrm1Key(preset);
        var expression = new VrmExpression
        {
            Key = key,
            Preset = preset,
            IsBinary = Bool(group, "isBinary", false),
        };

        if (group.TryGetProperty("binds", out var binds) && binds.ValueKind == JsonValueKind.Array)
        {
            foreach (var bind in binds.EnumerateArray())
            {
                var mesh = Int(bind, "mesh", -1);
                if (!meshToNode.TryGetValue(mesh, out var node))
                {
                    continue;
                }

                // VRM 0.x morph weights are percent (0..100) → 0..1
                expression.MorphTargetBinds.Add(new VrmMorphTargetBind(
                    node, Int(bind, "index", -1), Num(bind, "weight", 0f) * 0.01f));
            }
        }

        if (group.TryGetProperty("materialValues", out var materialValues) && materialValues.ValueKind == JsonValueKind.Array)
        {
            foreach (var mv in materialValues.EnumerateArray())
            {
                var materialName = Str(mv, "materialName");
                var materialIndex = materialNames.IndexOf(materialName);
                if (materialIndex < 0)
                {
                    continue;
                }

                var propertyName = Str(mv, "propertyName");
                var target = ReadFloatArray(mv, "targetValue");
                if (target.Length < 4)
                {
                    continue;
                }

                switch (propertyName)
                {
                    case "_MainTex_ST":
                        AddTextureTransform(expression, materialIndex, (target[0], target[1]), (target[2], target[3]));
                        break;
                    case "_MainTex_ST_S":
                        AddTextureTransform(expression, materialIndex, (target[0], 1f), (target[2], 0f));
                        break;
                    case "_MainTex_ST_T":
                        AddTextureTransform(expression, materialIndex, (1f, target[1]), (0f, target[3]));
                        break;
                    default:
                        var colorType = propertyName switch
                        {
                            "_Color" => VrmMaterialColorType.Color,
                            "_EmissionColor" => VrmMaterialColorType.EmissionColor,
                            "_RimColor" => VrmMaterialColorType.RimColor,
                            "_ShadeColor" => VrmMaterialColorType.ShadeColor,
                            "_OutlineColor" => VrmMaterialColorType.OutlineColor,
                            _ => (VrmMaterialColorType?)null,
                        };
                        if (colorType is not null)
                        {
                            expression.MaterialColorBinds.Add(new VrmMaterialColorBind(
                                materialIndex, colorType.Value, new Vector4(target[0], target[1], target[2], target[3])));
                        }

                        break;
                }
            }
        }

        doc.Expressions[key] = expression;
    }

    /// <summary>VRM 0.x Unity texture ST is vertical-flipped relative to glTF: offset.y = 1 - o.y - s.y.</summary>
    private static void AddTextureTransform(VrmExpression expression, int material, (float X, float Y) scale, (float X, float Y) offset)
    {
        if (expression.TextureTransformBinds.Exists(b => b.Material == material))
        {
            return;
        }

        expression.TextureTransformBinds.Add(new VrmTextureTransformBind(
            material, new Vector2(scale.X, scale.Y), new Vector2(offset.X, 1f - offset.Y - scale.Y)));
    }

    // ---------- shared ----------

    private static void ReadHumanoid(VrmDoc doc, JsonElement vrm, bool vrm1HumanoidArray)
    {
        if (!vrm.TryGetProperty("humanoid", out var humanoid) || humanoid.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        if (vrm1HumanoidArray)
        {
            if (humanoid.TryGetProperty("humanBones", out var humanBones) && humanBones.ValueKind == JsonValueKind.Object)
            {
                foreach (var bone in humanBones.EnumerateObject())
                {
                    if (bone.Value.ValueKind == JsonValueKind.Object && bone.Value.TryGetProperty("node", out var node) && node.ValueKind == JsonValueKind.Number)
                    {
                        doc.HumanoidBones[bone.Name] = node.GetInt32();
                    }
                }
            }
        }
        else if (humanoid.TryGetProperty("humanBones", out var humanBoneArray) && humanBoneArray.ValueKind == JsonValueKind.Array)
        {
            foreach (var entry in humanBoneArray.EnumerateArray())
            {
                var bone = Str(entry, "bone");
                if (bone.Length > 0 && entry.TryGetProperty("node", out var node) && node.ValueKind == JsonValueKind.Number)
                {
                    doc.HumanoidBones[bone] = node.GetInt32();
                }
            }
        }
    }

    private static void ReadMaterials(JsonElement root, VrmDoc doc)
    {
        if (!root.TryGetProperty("materials", out var materials) || materials.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        foreach (var material in materials.EnumerateArray())
        {
            var info = new VrmMaterialInfo { Name = Str(material, "name") };
            if (material.TryGetProperty("pbrMetallicRoughness", out var pbr) && pbr.ValueKind == JsonValueKind.Object
                && TryVec4(pbr, "baseColorFactor", out var baseColor))
            {
                info = new VrmMaterialInfo { Name = info.Name, BaseColorFactor = baseColor };
            }

            MToonData? mtoon = null;
            if (material.TryGetProperty("extensions", out var exts) && exts.ValueKind == JsonValueKind.Object
                && exts.TryGetProperty("VRMC_materials_mtoon", out var m) && m.ValueKind == JsonValueKind.Object)
            {
                mtoon = ReadMToon(m);
            }

            doc.Materials.Add(new VrmMaterialInfo { Name = info.Name, BaseColorFactor = info.BaseColorFactor, MToon = mtoon });
        }
    }

    /// <summary>Reads the VRMC_materials_mtoon extension (all fields nullable: absent stays null).</summary>
    public static MToonData ReadMToon(JsonElement m)
    {
        var data = new MToonData { SpecVersion = Str(m, "specVersion") };
        if (m.TryGetProperty("transparentWithZWrite", out var zw) && zw.ValueKind is JsonValueKind.True or JsonValueKind.False) data.TransparentWithZWrite = zw.GetBoolean();
        if (m.TryGetProperty("renderQueueOffsetNumber", out var rq) && rq.ValueKind == JsonValueKind.Number) data.RenderQueueOffsetNumber = rq.GetInt32();
        if (TryVec3(m, "shadeColorFactor", out var shade)) data.ShadeColorFactor = shade;
        data.ShadingShiftFactor = OptNum(m, "shadingShiftFactor");
        data.ShadingToonyFactor = OptNum(m, "shadingToonyFactor");
        data.GiEqualizationFactor = OptNum(m, "giEqualizationFactor");
        if (TryVec3(m, "matcapFactor", out var matcap)) data.MatcapFactor = matcap;
        if (TryVec3(m, "parametricRimColorFactor", out var rim)) data.ParametricRimColorFactor = rim;
        data.RimLightingMixFactor = OptNum(m, "rimLightingMixFactor");
        data.ParametricRimFresnelPowerFactor = OptNum(m, "parametricRimFresnelPowerFactor");
        data.ParametricRimLiftFactor = OptNum(m, "parametricRimLiftFactor");
        if (m.TryGetProperty("outlineWidthMode", out var owm) && owm.ValueKind == JsonValueKind.String) data.OutlineWidthMode = owm.GetString();
        data.OutlineWidthFactor = OptNum(m, "outlineWidthFactor");
        if (TryVec3(m, "outlineColorFactor", out var oc)) data.OutlineColorFactor = oc;
        data.OutlineLightingMixFactor = OptNum(m, "outlineLightingMixFactor");
        data.UvAnimationScrollXSpeedFactor = OptNum(m, "uvAnimationScrollXSpeedFactor");
        data.UvAnimationScrollYSpeedFactor = OptNum(m, "uvAnimationScrollYSpeedFactor");
        data.UvAnimationRotationSpeedFactor = OptNum(m, "uvAnimationRotationSpeedFactor");
        return data;
    }

    private static Dictionary<int, int> BuildMeshToNode(JsonElement root)
    {
        var map = new Dictionary<int, int>();
        if (!root.TryGetProperty("nodes", out var nodes) || nodes.ValueKind != JsonValueKind.Array)
        {
            return map;
        }

        var index = 0;
        foreach (var node in nodes.EnumerateArray())
        {
            if (node.ValueKind == JsonValueKind.Object && node.TryGetProperty("mesh", out var mesh) && mesh.ValueKind == JsonValueKind.Number)
            {
                map.TryAdd(mesh.GetInt32(), index);
            }

            index++;
        }

        return map;
    }

    private static VrmExpressionOverride ParseOverride(string value) => value.ToLowerInvariant() switch
    {
        "block" => VrmExpressionOverride.Block,
        "blend" => VrmExpressionOverride.Blend,
        _ => VrmExpressionOverride.None,
    };

    private static VrmFirstPersonFlag ParseFirstPersonFlag(string value) => value.ToLowerInvariant() switch
    {
        "both" => VrmFirstPersonFlag.Both,
        "thirdpersononly" => VrmFirstPersonFlag.ThirdPersonOnly,
        "firstpersononly" => VrmFirstPersonFlag.FirstPersonOnly,
        _ => VrmFirstPersonFlag.Auto,
    };

    private static VrmMaterialColorType? ParseMaterialColorType(string value) => value switch
    {
        "color" => VrmMaterialColorType.Color,
        "emissionColor" => VrmMaterialColorType.EmissionColor,
        "shadeColor" => VrmMaterialColorType.ShadeColor,
        "matcapColor" => VrmMaterialColorType.MatcapColor,
        "rimColor" => VrmMaterialColorType.RimColor,
        "outlineColor" => VrmMaterialColorType.OutlineColor,
        _ => null,
    };

    // ---------- JsonElement helpers ----------

    private static string Str(JsonElement e, string name, string fallback = "")
        => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString() ?? fallback
            : fallback;

    private static float Num(JsonElement e, string name, float fallback)
        => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number
            ? v.GetSingle()
            : fallback;

    private static float? OptNum(JsonElement e, string name)
        => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number
            ? v.GetSingle()
            : null;

    private static int Int(JsonElement e, string name, int fallback)
        => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number
            ? v.GetInt32()
            : fallback;

    private static bool Bool(JsonElement e, string name, bool fallback)
        => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? v.GetBoolean()
            : fallback;

    private static bool TryVec3(JsonElement e, string name, out Vector3 value)
    {
        value = default;
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out var arr) || arr.ValueKind != JsonValueKind.Array || arr.GetArrayLength() < 3)
        {
            return false;
        }

        value = new Vector3(arr[0].GetSingle(), arr[1].GetSingle(), arr[2].GetSingle());
        return true;
    }

    private static bool TryVec2(JsonElement e, string name, out Vector2 value)
    {
        value = default;
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out var arr) || arr.ValueKind != JsonValueKind.Array || arr.GetArrayLength() < 2)
        {
            return false;
        }

        value = new Vector2(arr[0].GetSingle(), arr[1].GetSingle());
        return true;
    }

    private static bool TryVec4(JsonElement e, string name, out Vector4 value)
    {
        value = default;
        if (e.ValueKind != JsonValueKind.Object
            || !e.TryGetProperty(name, out var arr)
            || arr.ValueKind != JsonValueKind.Array
            || arr.GetArrayLength() < 4)
        {
            return false;
        }

        value = new Vector4(arr[0].GetSingle(), arr[1].GetSingle(), arr[2].GetSingle(), arr[3].GetSingle());
        return true;
    }

    private static bool TryVec3Object(JsonElement e, string name, out Vector3 value)
    {
        value = default;
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out var obj) || obj.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        value = new Vector3(Num(obj, "x", 0f), Num(obj, "y", 0f), Num(obj, "z", 0f));
        return true;
    }

    private static float[] ReadFloatArray(JsonElement e, string name)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out var arr) || arr.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var result = new float[arr.GetArrayLength()];
        for (var i = 0; i < result.Length; i++)
        {
            result[i] = arr[i].GetSingle();
        }

        return result;
    }
}

using System.Numerics;
using System.Text.Json;

using FuFuVrm;
using FuFuVrm.Animator;
using FuFuVrm.Cli;
using FuFuVrm.Export;
using FuFuVrm.FirstPerson;
using FuFuVrm.Humanoid;
using FuFuVrm.MeshData;
using FuFuVrm.MToon;
using FuFuVrm.Spec;
using FuFuVrm.SpringBone;
using FuFuVrm.Textures;
using FuFuVrm.Vrma;
namespace FuFuVrm.Tests.Spec;

using VrmExpression = FuFuVrm.Spec.VrmExpression;

/// <summary>
/// L2 export slice (VRM 1.0 only): VrmDoc → glTF JSON (VrmWriter) roundtrip through VrmReader,
/// UniVRM field-name conformance, and the deterministic accessor writer (GltfAccessorWriter).
///
/// Field-name evidence: study/decompiled/VRM10/UniGLTF.Extensions.VRMC_vrm/GltfSerializer.cs
/// (meta/name|version|authors|licenseUrl, humanoid.humanBones.&lt;bone&gt;.node, lookAt.type|offsetFromHeadBone|
/// rangeMap*.inputMaxValue|outputScale, firstPerson.meshAnnotations[].node|type,
/// expressions.preset[.custom].&lt;key&gt;.morphTargetBinds[].node|index|weight,
/// materialColorBinds[].material|type|targetValue, textureTransformBinds[].material|scale|offset,
/// isBinary, overrideBlink|overrideLookAt|overrideMouth) and
/// study/decompiled/VRM10/UniGLTF.Extensions.VRMC_materials_mtoon/GltfSerializer.cs.
/// </summary>
internal static class ExportTests
{
    private const float Eps = 1e-4f;

    public static void RunAll(Action<string, Action> run)
    {
        run("EX2-01 VrmDoc → glTF JSON → VrmDoc roundtrip is field-by-field equal", Test_FullRoundtrip);
        run("EX2-02 exported JSON uses UniVRM VRMC_vrm / MToon key names", Test_FieldNames);
        run("EX2-03 reader → writer → reader roundtrip is lossless and deterministic", Test_ReaderDerivedRoundtrip);
        run("EX2-04 accessor writer → GltfAccessors readback (vec2/vec3/vec4/scalar/indices)", Test_AccessorRoundtrip);
        run("EX2-05 accessor packing: index type, alignment, min/max, deterministic bytes", Test_AccessorPacking);
        run("EX2-06 boundary: default doc exports only what exists; empty expression roundtrips", Test_EmptyDoc);
        run("EX2-07 boundary: sparse VRM1 doc and VRM0-sourced doc export as VRM 1.0", Test_SparseAndVrm0);
        run("EX2-08 writer fails loudly on input glTF cannot express", Test_WriterRejects);
    }

    // ---------- assertions ----------

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new Exception(message);
        }
    }

    private static void Near(float actual, float expected, string what, float eps = Eps) =>
        Check(MathF.Abs(actual - expected) <= eps, $"{what}: expected {expected}, got {actual}");

    private static void Throws<T>(Action action, string what) where T : Exception
    {
        try
        {
            action();
        }
        catch (T)
        {
            return;
        }
        catch (Exception ex)
        {
            throw new Exception($"{what}: expected {typeof(T).Name}, got {ex.GetType().Name}: {ex.Message}");
        }

        throw new Exception($"{what}: expected {typeof(T).Name}, nothing was thrown");
    }

    private static void NoDifferences(VrmDoc expected, VrmDoc actual, string what)
    {
        var differences = VrmDocComparer.Differences(expected, actual);
        Check(differences.Count == 0, $"{what}:\n" + string.Join("\n", differences));
    }

    // ---------- fixtures ----------

    /// <summary>Programmatically built doc that touches every field VrmWriter can express.</summary>
    private static VrmDoc FullDoc()
    {
        var doc = new VrmDoc
        {
            SourceVersion = VrmSpecVersion.Vrm1,
            Name = "CleanRoom Avatar",
            Version = "1.2.3",
            Author = "tester",
            License = "https://vrm.dev/licenses/1.0/",
            LookAt = new VrmLookAt
            {
                Type = VrmLookAtType.Expression,
                OffsetFromHead = new Vector3(0f, 0.085f, -0.01f),
                HorizontalInner = new VrmLookAtRangeMap(80f, 8f),
                HorizontalOuter = new VrmLookAtRangeMap(95f, 12f),
                VerticalDown = new VrmLookAtRangeMap(70f, 9.5f),
                VerticalUp = new VrmLookAtRangeMap(65f, 11.25f),
            },
        };

        doc.HumanoidBones["hips"] = 0;
        doc.HumanoidBones["spine"] = 1;
        doc.HumanoidBones["head"] = 3;
        doc.HumanoidBones["leftUpperArm"] = 4;

        doc.FirstPersonMeshAnnotations.Add(new VrmMeshAnnotation(3, VrmFirstPersonFlag.ThirdPersonOnly));
        doc.FirstPersonMeshAnnotations.Add(new VrmMeshAnnotation(4, VrmFirstPersonFlag.Both));
        doc.FirstPersonMeshAnnotations.Add(new VrmMeshAnnotation(5, VrmFirstPersonFlag.FirstPersonOnly));
        doc.FirstPersonMeshAnnotations.Add(new VrmMeshAnnotation(6, VrmFirstPersonFlag.Auto));

        var happy = new VrmExpression
        {
            Key = "happy",
            Preset = VrmExpressionPreset.Happy,
            IsBinary = false,
            OverrideBlink = VrmExpressionOverride.Block,
            OverrideLookAt = VrmExpressionOverride.None,
            OverrideMouth = VrmExpressionOverride.Blend,
        };
        happy.MorphTargetBinds.Add(new VrmMorphTargetBind(3, 0, 0.75f));
        happy.MorphTargetBinds.Add(new VrmMorphTargetBind(4, 2, 1f));
        happy.MaterialColorBinds.Add(new VrmMaterialColorBind(0, VrmMaterialColorType.Color, new Vector4(1f, 0.5f, 0.25f, 0.75f)));
        happy.MaterialColorBinds.Add(new VrmMaterialColorBind(1, VrmMaterialColorType.RimColor, new Vector4(0.1f, 0.2f, 0.3f, 1f)));
        happy.TextureTransformBinds.Add(new VrmTextureTransformBind(0, new Vector2(2f, 3f), new Vector2(0.25f, 0.5f)));
        doc.Expressions["happy"] = happy;

        var blink = new VrmExpression
        {
            Key = "blink",
            Preset = VrmExpressionPreset.Blink,
            IsBinary = true,
        };
        blink.MorphTargetBinds.Add(new VrmMorphTargetBind(3, 1, 1f));
        doc.Expressions["blink"] = blink;

        var custom = new VrmExpression
        {
            Key = "myFace",
            Preset = VrmExpressionPreset.Custom,
            OverrideLookAt = VrmExpressionOverride.Block,
        };
        custom.MorphTargetBinds.Add(new VrmMorphTargetBind(3, 4, 0.5f));
        doc.Expressions["myFace"] = custom;

        doc.Materials.Add(new VrmMaterialInfo
        {
            Name = "Skin",
            BaseColorFactor = new Vector4(0.9f, 0.8f, 0.7f, 1f),
            MToon = new MToonData
            {
                SpecVersion = "1.0",
                TransparentWithZWrite = true,
                RenderQueueOffsetNumber = 1,
                ShadeColorFactor = new Vector3(0.6f, 0.5f, 0.4f),
                ShadingShiftFactor = -0.05f,
                ShadingToonyFactor = 0.9f,
                GiEqualizationFactor = 0.5f,
                MatcapFactor = new Vector3(0.1f, 0.1f, 0.1f),
                ParametricRimColorFactor = new Vector3(0.2f, 0.3f, 0.4f),
                RimLightingMixFactor = 0.25f,
                ParametricRimFresnelPowerFactor = 4f,
                ParametricRimLiftFactor = 0.1f,
                OutlineWidthMode = "worldCoordinates",
                OutlineWidthFactor = 0.01f,
                OutlineColorFactor = new Vector3(0.05f, 0.05f, 0.05f),
                OutlineLightingMixFactor = 1f,
                UvAnimationScrollXSpeedFactor = 0.02f,
                UvAnimationScrollYSpeedFactor = -0.03f,
                UvAnimationRotationSpeedFactor = 0.05f,
            },
        });
        doc.Materials.Add(new VrmMaterialInfo
        {
            Name = "NoMToon",
            BaseColorFactor = new Vector4(0.2f, 0.2f, 0.2f, 1f),
        });
        doc.Materials.Add(new VrmMaterialInfo
        {
            Name = "PartialMToon",
            MToon = new MToonData { SpecVersion = "1.0", OutlineWidthMode = "none" },
        });

        return doc;
    }

    private const string Vrm1Json = """
    {
      "asset": {"version": "2.0", "generator": "UniVRM-0.131.5"},
      "extensionsUsed": ["VRMC_vrm", "VRMC_materials_mtoon"],
      "nodes": [{"name": "hips"}, {"name": "head", "mesh": 0}],
      "materials": [
        {"name": "Skin",
         "pbrMetallicRoughness": {"baseColorFactor": [0.9, 0.8, 0.7, 1.0]},
         "extensions": {"VRMC_materials_mtoon": {
            "specVersion": "1.0",
            "transparentWithZWrite": true,
            "renderQueueOffsetNumber": 1,
            "shadeColorFactor": [0.6, 0.5, 0.45],
            "shadingShiftFactor": -0.05,
            "shadingToonyFactor": 0.9,
            "giEqualizationFactor": 0.5,
            "matcapFactor": [0.1, 0.1, 0.1],
            "parametricRimColorFactor": [0.2, 0.3, 0.4],
            "rimLightingMixFactor": 0.25,
            "parametricRimFresnelPowerFactor": 4.0,
            "parametricRimLiftFactor": 0.1,
            "outlineWidthMode": "worldCoordinates",
            "outlineWidthFactor": 0.01,
            "outlineColorFactor": [0.05, 0.05, 0.05],
            "outlineLightingMixFactor": 1.0,
            "uvAnimationScrollXSpeedFactor": 0.02,
            "uvAnimationScrollYSpeedFactor": -0.03,
            "uvAnimationRotationSpeedFactor": 0.05
         }}}
      ],
      "extensions": {
        "VRMC_vrm": {
          "specVersion": "1.0",
          "meta": {
            "name": "TestAvatar", "version": "1.0", "authors": ["tester"],
            "licenseUrl": "https://vrm.dev/licenses/1.0/"
          },
          "humanoid": {"humanBones": {"hips": {"node": 0}, "head": {"node": 1}}},
          "lookAt": {
            "type": "expression",
            "offsetFromHeadBone": [0, 0.08, 0],
            "rangeMapHorizontalInner": {"inputMaxValue": 80, "outputScale": 8},
            "rangeMapHorizontalOuter": {"inputMaxValue": 90, "outputScale": 10},
            "rangeMapVerticalDown": {"inputMaxValue": 70, "outputScale": 9.5},
            "rangeMapVerticalUp": {"inputMaxValue": 60, "outputScale": 11}
          },
          "firstPerson": {"meshAnnotations": [{"node": 1, "type": "thirdPersonOnly"}]},
          "expressions": {
            "preset": {
              "happy": {
                "isBinary": false, "overrideBlink": "block", "overrideMouth": "blend",
                "morphTargetBinds": [{"node": 1, "index": 0, "weight": 0.5}],
                "materialColorBinds": [{"material": 0, "type": "rimColor", "targetValue": [1, 0.5, 0.25, 1]}],
                "textureTransformBinds": [{"material": 0, "scale": [2, 3], "offset": [0.25, 0.5]}]
              },
              "aa": {"morphTargetBinds": [{"node": 1, "index": 1, "weight": 1.0}]},
              "blink": {"isBinary": true, "morphTargetBinds": [{"node": 1, "index": 2, "weight": 1.0}]}
            },
            "custom": {
              "myFace": {"overrideLookAt": "block", "morphTargetBinds": [{"node": 1, "index": 3, "weight": 0.25}]}
            }
          }
        }
      }
    }
    """;

    private const string SparseVrm1Json = """
    {
      "asset": {"version": "2.0"},
      "materials": [
        {"name": "NoExt"},
        {"name": "Partial",
         "extensions": {"VRMC_materials_mtoon": {"shadingToonyFactor": 0.5, "outlineWidthMode": "none"}}}
      ],
      "extensions": {
        "VRMC_vrm": {
          "specVersion": "1.0",
          "humanoid": {"humanBones": {"hips": {"node": 0}}}
        }
      }
    }
    """;

    private const string Vrm0MiniJson = """
    {
      "asset": {"version": "2.0"},
      "nodes": [{"name": "hips", "mesh": 0}],
      "extensions": {
        "VRM": {
          "meta": {"title": "OldAvatar", "version": "0.1", "author": "authorA", "licenseName": "CC0"},
          "humanoid": {"humanBones": [{"bone": "hips", "node": 0}]},
          "blendShapeMaster": {"blendShapeGroups": [
            {"name": "Joy", "presetName": "joy", "isBinary": false,
             "binds": [{"mesh": 0, "index": 0, "weight": 100}]}
          ]}
        }
      }
    }
    """;

    // ---------- tests ----------

    private static void Test_FullRoundtrip()
    {
        var doc = FullDoc();
        var json = VrmWriter.Write(doc);
        var reparsed = VrmReader.ReadFromJson(json);

        Check(reparsed.SourceVersion == VrmSpecVersion.Vrm1, "export re-reads as VRM 1.0");
        NoDifferences(doc, reparsed, "VrmDoc → JSON → VrmDoc differences");
        Check(json == VrmWriter.Write(doc), "export is deterministic (same doc → same text)");
        Check(VrmDocComparer.AreEqual(doc, reparsed), "AreEqual agrees with an empty diff");
    }

    private static void Test_FieldNames()
    {
        var json = VrmWriter.Write(FullDoc());
        using var parsed = JsonDocument.Parse(json);
        var root = parsed.RootElement;

        Check(root.GetProperty("asset").GetProperty("version").GetString() == "2.0", "asset.version");
        var used = root.GetProperty("extensionsUsed").EnumerateArray().Select(e => e.GetString()).ToArray();
        Check(used.SequenceEqual(new[] { "VRMC_vrm", "VRMC_materials_mtoon" }), "extensionsUsed = VRMC_vrm + VRMC_materials_mtoon");

        var vrm = root.GetProperty("extensions").GetProperty("VRMC_vrm");
        Check(vrm.GetProperty("specVersion").GetString() == "1.0", "VRMC_vrm.specVersion");

        var meta = vrm.GetProperty("meta");
        Check(meta.GetProperty("name").GetString() == "CleanRoom Avatar", "meta.name");
        Check(meta.GetProperty("version").GetString() == "1.2.3", "meta.version");
        Check(meta.GetProperty("authors").GetArrayLength() == 1 && meta.GetProperty("authors")[0].GetString() == "tester", "meta.authors[]");
        Check(meta.GetProperty("licenseUrl").GetString() == "https://vrm.dev/licenses/1.0/", "meta.licenseUrl");

        var bones = vrm.GetProperty("humanoid").GetProperty("humanBones");
        Check(bones.GetProperty("hips").GetProperty("node").GetInt32() == 0, "humanoid.humanBones.hips.node");
        Check(bones.GetProperty("leftUpperArm").GetProperty("node").GetInt32() == 4, "camelCase bone key leftUpperArm");

        var lookAt = vrm.GetProperty("lookAt");
        Check(lookAt.GetProperty("type").GetString() == "expression", "lookAt.type name");
        Check(lookAt.GetProperty("offsetFromHeadBone").GetArrayLength() == 3, "lookAt.offsetFromHeadBone[3]");
        Near(lookAt.GetProperty("offsetFromHeadBone")[1].GetSingle(), 0.085f, "offsetFromHeadBone.y");
        var inner = lookAt.GetProperty("rangeMapHorizontalInner");
        Near(inner.GetProperty("inputMaxValue").GetSingle(), 80f, "rangeMapHorizontalInner.inputMaxValue");
        Near(inner.GetProperty("outputScale").GetSingle(), 8f, "rangeMapHorizontalInner.outputScale");
        foreach (var name in new[] { "rangeMapHorizontalOuter", "rangeMapVerticalDown", "rangeMapVerticalUp" })
        {
            var map = lookAt.GetProperty(name);
            Check(map.TryGetProperty("inputMaxValue", out _) && map.TryGetProperty("outputScale", out _), $"lookAt.{name} keys");
        }

        var annotations = vrm.GetProperty("firstPerson").GetProperty("meshAnnotations");
        Check(annotations.GetArrayLength() == 4, "firstPerson.meshAnnotations length");
        Check(annotations[0].GetProperty("node").GetInt32() == 3, "meshAnnotations[0].node");
        Check(annotations[0].GetProperty("type").GetString() == "thirdPersonOnly", "flag name thirdPersonOnly");
        Check(annotations[1].GetProperty("type").GetString() == "both", "flag name both");
        Check(annotations[2].GetProperty("type").GetString() == "firstPersonOnly", "flag name firstPersonOnly");
        Check(annotations[3].GetProperty("type").GetString() == "auto", "flag name auto");

        var expressions = vrm.GetProperty("expressions");
        var preset = expressions.GetProperty("preset");
        var happy = preset.GetProperty("happy");
        Check(happy.GetProperty("isBinary").GetBoolean() == false, "expressions.preset.happy.isBinary");
        Check(happy.GetProperty("overrideBlink").GetString() == "block", "overrideBlink = block");
        Check(happy.GetProperty("overrideLookAt").GetString() == "none", "overrideLookAt = none");
        Check(happy.GetProperty("overrideMouth").GetString() == "blend", "overrideMouth = blend");

        var morph = happy.GetProperty("morphTargetBinds");
        Check(morph.GetArrayLength() == 2, "morphTargetBinds length");
        Check(morph[0].GetProperty("node").GetInt32() == 3 && morph[0].GetProperty("index").GetInt32() == 0, "morphTargetBinds[0].node|index");
        Near(morph[0].GetProperty("weight").GetSingle(), 0.75f, "morphTargetBinds[0].weight");

        var color = happy.GetProperty("materialColorBinds");
        Check(color.GetArrayLength() == 2, "materialColorBinds length");
        Check(color[0].GetProperty("material").GetInt32() == 0, "materialColorBinds[0].material");
        Check(color[0].GetProperty("type").GetString() == "color", "materialColorBinds[0].type = color");
        Check(color[0].GetProperty("targetValue").GetArrayLength() == 4, "materialColorBinds[0].targetValue[4]");
        Near(color[0].GetProperty("targetValue")[1].GetSingle(), 0.5f, "targetValue.g");
        Check(color[1].GetProperty("type").GetString() == "rimColor", "materialColorBinds[1].type = rimColor");

        var uv = happy.GetProperty("textureTransformBinds");
        Check(uv.GetArrayLength() == 1, "textureTransformBinds length");
        Check(uv[0].GetProperty("material").GetInt32() == 0, "textureTransformBinds[0].material");
        Near(uv[0].GetProperty("scale")[1].GetSingle(), 3f, "textureTransformBinds[0].scale.y");
        Near(uv[0].GetProperty("offset")[0].GetSingle(), 0.25f, "textureTransformBinds[0].offset.x");

        Check(preset.GetProperty("blink").GetProperty("isBinary").GetBoolean(), "expressions.preset.blink.isBinary");
        Check(preset.TryGetProperty("happy", out _) && preset.TryGetProperty("blink", out _), "preset section holds happy + blink");
        Check(!preset.TryGetProperty("myFace", out _), "custom key is not in the preset section");
        Check(expressions.GetProperty("custom").TryGetProperty("myFace", out _), "expressions.custom.myFace");

        var materials = root.GetProperty("materials");
        Check(materials.GetArrayLength() == 3, "materials length");
        var skin = materials[0];
        Near(skin.GetProperty("pbrMetallicRoughness").GetProperty("baseColorFactor")[0].GetSingle(), 0.9f, "baseColorFactor.r");
        var mtoon = skin.GetProperty("extensions").GetProperty("VRMC_materials_mtoon");
        Check(mtoon.GetProperty("specVersion").GetString() == "1.0", "mtoon.specVersion");
        Check(mtoon.GetProperty("transparentWithZWrite").GetBoolean(), "mtoon.transparentWithZWrite");
        Check(mtoon.GetProperty("renderQueueOffsetNumber").GetInt32() == 1, "mtoon.renderQueueOffsetNumber");
        Check(mtoon.GetProperty("shadeColorFactor").GetArrayLength() == 3, "mtoon.shadeColorFactor[3]");
        Near(mtoon.GetProperty("shadingShiftFactor").GetSingle(), -0.05f, "mtoon.shadingShiftFactor");
        Near(mtoon.GetProperty("giEqualizationFactor").GetSingle(), 0.5f, "mtoon.giEqualizationFactor");
        Near(mtoon.GetProperty("rimLightingMixFactor").GetSingle(), 0.25f, "mtoon.rimLightingMixFactor");
        Near(mtoon.GetProperty("parametricRimFresnelPowerFactor").GetSingle(), 4f, "mtoon.parametricRimFresnelPowerFactor");
        Check(mtoon.GetProperty("outlineWidthMode").GetString() == "worldCoordinates", "mtoon.outlineWidthMode");
        Near(mtoon.GetProperty("outlineWidthFactor").GetSingle(), 0.01f, "mtoon.outlineWidthFactor");
        Near(mtoon.GetProperty("uvAnimationRotationSpeedFactor").GetSingle(), 0.05f, "mtoon.uvAnimationRotationSpeedFactor");

        Check(!materials[1].TryGetProperty("extensions", out _), "material without MToon carries no extensions object");
        var partial = materials[2].GetProperty("extensions").GetProperty("VRMC_materials_mtoon");
        Check(partial.TryGetProperty("outlineWidthMode", out _), "partial MToon keeps the fields it has");
        Check(!partial.TryGetProperty("shadeColorFactor", out _), "absent MToon fields are not written as null");
    }

    private static void Test_ReaderDerivedRoundtrip()
    {
        var source = VrmReader.ReadFromJson(Vrm1Json);
        var first = VrmWriter.Write(source);
        var round = VrmReader.ReadFromJson(first);

        NoDifferences(source, round, "reader → writer → reader differences");
        Check(first == VrmWriter.Write(round), "re-export of the reparsed doc is byte-identical (fixpoint)");
        Check(round.Expressions["happy"].Preset == VrmExpressionPreset.Happy, "preset key happy re-reads as Happy");
        Check(round.Expressions["myFace"].Preset == VrmExpressionPreset.Custom, "custom key myFace re-reads as Custom");
        Check(round.Materials[0].MToon is not null && round.Materials[0].MToon!.RimLightingMixFactor == 0.25f, "MToon floats survive");
    }

    private static void Test_AccessorRoundtrip()
    {
        var writer = new GltfAccessorWriter();
        var vec2 = new[] { new Vector2(1f, -2.5f), new Vector2(0.25f, 3.5f) };
        var vec3 = new[] { new Vector3(1f, 2f, 3f), new Vector3(-4.5f, 0.125f, 1e-3f), new Vector3(0f, -1.5f, 7f) };
        var vec4 = new[] { new Vector4(0.1f, 0.2f, 0.3f, 0.4f), new Vector4(1f, 0f, 0f, 1f) };
        var scalars = new[] { 42f, -7.5f, 0f, 3.25f };
        var indices = new uint[] { 0, 1, 2, 2, 1, 0 };

        var a2 = writer.AddVec2(vec2);
        var a3 = writer.AddVec3(vec3);
        var a4 = writer.AddVec4(vec4);
        var a1 = writer.AddFloats(scalars);
        var ai = writer.AddIndices(indices);

        Check(a2 == 0 && a3 == 1 && a4 == 2 && a1 == 3 && ai == 4, "accessor indices are sequential");
        Check(writer.AccessorCount == 5 && writer.BufferViewCount == 5, "one bufferView per accessor");

        var json = writer.ToJson();

        using (var parsed = JsonDocument.Parse(json))
        {
            var accessors = parsed.RootElement.GetProperty("accessors");
            Check(accessors[0].GetProperty("type").GetString() == "VEC2", "accessor 0 type VEC2");
            Check(accessors[1].GetProperty("type").GetString() == "VEC3", "accessor 1 type VEC3");
            Check(accessors[2].GetProperty("type").GetString() == "VEC4", "accessor 2 type VEC4");
            Check(accessors[3].GetProperty("type").GetString() == "SCALAR", "accessor 3 type SCALAR");
            Check(accessors[3].GetProperty("count").GetInt32() == scalars.Length, "accessor 3 count");
            Check(accessors[4].GetProperty("componentType").GetInt32() == 5121, "6 small indices → UNSIGNED_BYTE");
            Check(accessors[1].GetProperty("count").GetInt32() == vec3.Length, "accessor 1 count");
            for (var i = 0; i < 4; i++)
            {
                Check(accessors[i].GetProperty("componentType").GetInt32() == 5126, $"accessor {i} componentType FLOAT");
            }
        }

        using var accessors2 = new GltfAccessors(json, null);

        var r2 = accessors2.ReadVec2(a2);
        Check(r2.Length == vec2.Length, "vec2 count");
        for (var i = 0; i < vec2.Length; i++)
        {
            Check(r2[i] == vec2[i], $"vec2[{i}]: expected {vec2[i]}, got {r2[i]}");
        }

        var r3 = accessors2.ReadVec3(a3);
        Check(r3.Length == vec3.Length, "vec3 count");
        for (var i = 0; i < vec3.Length; i++)
        {
            Check(r3[i] == vec3[i], $"vec3[{i}]: expected {vec3[i]}, got {r3[i]}");
        }

        var r4 = accessors2.ReadVec4(a4);
        Check(r4.Length == vec4.Length, "vec4 count");
        for (var i = 0; i < vec4.Length; i++)
        {
            Check(r4[i] == vec4[i], $"vec4[{i}]: expected {vec4[i]}, got {r4[i]}");
        }

        Check(accessors2.ReadFloats(a1).SequenceEqual(scalars), "SCALAR floats readback");
        Check(accessors2.ReadIndices(ai).SequenceEqual(indices), "index readback");
    }

    private static void Test_AccessorPacking()
    {
        var positions = new[] { new Vector3(0f, 0f, 0f), new Vector3(1f, 0f, 0f), new Vector3(1f, 1f, 0f) };
        var writer = new GltfAccessorWriter();
        var pos = writer.AddVec3(positions);
        var small = writer.AddIndices(new uint[] { 0, 1, 2 });
        var medium = writer.AddIndices(new uint[] { 0, 300 });
        var large = writer.AddIndices(new uint[] { 0, 70000 });
        var json = writer.ToJson();

        using var parsed = JsonDocument.Parse(json);
        var root = parsed.RootElement;
        var accessors = root.GetProperty("accessors");

        Check(accessors[small].GetProperty("componentType").GetInt32() == 5121, "max index 2 → UNSIGNED_BYTE");
        Check(accessors[medium].GetProperty("componentType").GetInt32() == 5123, "max index 300 → UNSIGNED_SHORT");
        Check(accessors[large].GetProperty("componentType").GetInt32() == 5125, "max index 70000 → UNSIGNED_INT");

        var min = accessors[pos].GetProperty("min");
        var max = accessors[pos].GetProperty("max");
        Near(min[0].GetSingle(), 0f, "min.x");
        Near(min[1].GetSingle(), 0f, "min.y");
        Near(min[2].GetSingle(), 0f, "min.z");
        Near(max[0].GetSingle(), 1f, "max.x");
        Near(max[1].GetSingle(), 1f, "max.y");
        Near(max[2].GetSingle(), 0f, "max.z");
        Check(!accessors[small].TryGetProperty("min", out _), "index accessors carry no min/max");

        var views = root.GetProperty("bufferViews");
        Check(views.GetArrayLength() == 4, "one bufferView per accessor");
        var buffer = root.GetProperty("buffers")[0];
        var byteLength = buffer.GetProperty("byteLength").GetInt32();
        var expectedNext = 0;
        for (var i = 0; i < views.GetArrayLength(); i++)
        {
            var view = views[i];
            var offset = view.GetProperty("byteOffset").GetInt32();
            var length = view.GetProperty("byteLength").GetInt32();
            Check(offset % 4 == 0, $"bufferView {i} byteOffset {offset} is 4-byte aligned");
            Check(offset == expectedNext, $"bufferView {i} starts at {expectedNext}, got {offset}");
            Check(length > 0, $"bufferView {i} byteLength > 0");
            expectedNext = (offset + length + 3) & ~3;
        }

        Check(byteLength == expectedNext, $"buffer.byteLength {byteLength} covers the padded views ({expectedNext})");
        var uri = buffer.GetProperty("uri").GetString() ?? string.Empty;
        Check(uri.StartsWith("data:application/octet-stream;base64,", StringComparison.Ordinal), "buffer uri is a base64 data URI");
        var payload = Convert.FromBase64String(uri[(uri.IndexOf(',') + 1)..]);
        Check(payload.Length == byteLength, "data URI payload length equals buffer.byteLength");

        // same input in a fresh writer → byte-identical JSON
        var again = new GltfAccessorWriter();
        again.AddVec3(positions);
        again.AddIndices(new uint[] { 0, 1, 2 });
        again.AddIndices(new uint[] { 0, 300 });
        again.AddIndices(new uint[] { 0, 70000 });
        Check(again.ToJson() == json, "same input → identical JSON text");
        Check(again.ToBuffer().SequenceEqual(writer.ToBuffer()), "same input → identical buffer bytes");

        using var readback = new GltfAccessors(json, null);
        Check(readback.ReadIndices(small).SequenceEqual(new uint[] { 0, 1, 2 }), "UNSIGNED_BYTE indices readback");
        Check(readback.ReadIndices(medium).SequenceEqual(new uint[] { 0, 300 }), "UNSIGNED_SHORT indices readback");
        Check(readback.ReadIndices(large).SequenceEqual(new uint[] { 0, 70000 }), "UNSIGNED_INT indices readback");
        Check(readback.ReadVec3(pos).SequenceEqual(positions), "positions readback");
    }

    private static void Test_EmptyDoc()
    {
        var doc = new VrmDoc();
        var json = VrmWriter.Write(doc);
        using (var parsed = JsonDocument.Parse(json))
        {
            var root = parsed.RootElement;
            Check(root.GetProperty("asset").GetProperty("version").GetString() == "2.0", "asset.version");
            var used = root.GetProperty("extensionsUsed").EnumerateArray().Select(e => e.GetString()).ToArray();
            Check(used.SequenceEqual(new[] { "VRMC_vrm" }), "no material uses MToon → only VRMC_vrm in extensionsUsed");
            Check(!root.TryGetProperty("materials", out _), "no materials array when the doc has none");

            var vrm = root.GetProperty("extensions").GetProperty("VRMC_vrm");
            Check(vrm.GetProperty("specVersion").GetString() == "1.0", "specVersion");
            Check(!vrm.TryGetProperty("humanoid", out _), "no humanoid section without bones");
            Check(!vrm.TryGetProperty("firstPerson", out _), "no firstPerson section without annotations");
            Check(!vrm.TryGetProperty("expressions", out _), "no expressions section when empty");

            var meta = vrm.GetProperty("meta");
            Check(meta.GetProperty("name").GetString() == string.Empty, "default name is the empty string");
            Check(meta.GetProperty("version").GetString() == string.Empty, "default version is the empty string");
            Check(meta.GetProperty("authors").GetArrayLength() == 1, "authors always has the single author slot");
            Check(!meta.TryGetProperty("licenseUrl", out _), "empty license is not written");

            var lookAt = vrm.GetProperty("lookAt");
            Check(lookAt.GetProperty("type").GetString() == "bone", "default lookAt type is bone");
            Near(lookAt.GetProperty("offsetFromHeadBone")[1].GetSingle(), 0.06f, "default offsetFromHeadBone.y");
            Near(lookAt.GetProperty("rangeMapHorizontalInner").GetProperty("inputMaxValue").GetSingle(), 90f, "default inputMaxValue");
            Near(lookAt.GetProperty("rangeMapVerticalUp").GetProperty("outputScale").GetSingle(), 10f, "default outputScale");
        }

        NoDifferences(doc, VrmReader.ReadFromJson(json), "default VrmDoc roundtrip differences");

        // an expression with no binds at all still roundtrips (empty bind lists are omitted, not written as [])
        doc.Expressions["empty"] = new VrmExpression { Key = "empty", Preset = VrmExpressionPreset.Custom };
        var json2 = VrmWriter.Write(doc);
        using (var parsed2 = JsonDocument.Parse(json2))
        {
            var empty = parsed2.RootElement.GetProperty("extensions").GetProperty("VRMC_vrm")
                .GetProperty("expressions").GetProperty("custom").GetProperty("empty");
            Check(!empty.TryGetProperty("morphTargetBinds", out _), "empty morphTargetBinds is omitted");
            Check(!empty.TryGetProperty("materialColorBinds", out _), "empty materialColorBinds is omitted");
            Check(!empty.TryGetProperty("textureTransformBinds", out _), "empty textureTransformBinds is omitted");
            Check(empty.GetProperty("isBinary").GetBoolean() == false, "isBinary written for an empty expression");
            Check(empty.GetProperty("overrideBlink").GetString() == "none", "default override written as none");
        }

        NoDifferences(doc, VrmReader.ReadFromJson(json2), "empty-expression roundtrip differences");
    }

    private static void Test_SparseAndVrm0()
    {
        // ---- sparse VRM 1.0: no meta, no lookAt, no firstPerson, no expressions, partial MToon ----
        var sparse = VrmReader.ReadFromJson(SparseVrm1Json);
        Check(sparse.Materials.Count == 2, "sparse fixture has 2 materials");
        Check(sparse.Materials[0].MToon is null, "material without the MToon extension stays null");
        Check(sparse.Materials[0].BaseColorFactor == Vector4.One, "absent baseColorFactor defaults to One");
        Check(sparse.Materials[1].MToon is not null && sparse.Materials[1].MToon!.SpecVersion == string.Empty,
            "absent mtoon specVersion reads as the empty string");
        Check(sparse.LookAt.Type == VrmLookAtType.Bone && sparse.Expressions.Count == 0, "sparse fixture uses defaults");

        NoDifferences(sparse, VrmReader.ReadFromJson(VrmWriter.Write(sparse)), "sparse VRM 1.0 roundtrip differences");

        // ---- VRM 0.x is never written: a migrated doc is exported as VRM 1.0 ----
        var vrm0 = VrmReader.ReadFromJson(Vrm0MiniJson);
        Check(vrm0.SourceVersion == VrmSpecVersion.Vrm0, "VRM 0.x fixture reads as Vrm0");
        var exported = VrmWriter.Write(vrm0);
        using (var parsed = JsonDocument.Parse(exported))
        {
            Check(parsed.RootElement.GetProperty("extensions").TryGetProperty("VRMC_vrm", out _), "export carries VRMC_vrm");
            Check(!parsed.RootElement.GetProperty("extensions").TryGetProperty("VRM", out _), "no VRM 0.x extension is written");
        }

        var round = VrmReader.ReadFromJson(exported);
        Check(round.SourceVersion == VrmSpecVersion.Vrm1, "re-read of the exported doc is VRM 1.0");
        var differences = VrmDocComparer.Differences(vrm0, round);
        Check(differences.Count == 2 && differences.All(d => d.Contains("version=Vrm", StringComparison.Ordinal)),
            "only SourceVersion differs after exporting a VRM 0.x-sourced doc:\n" + string.Join("\n", differences));
    }

    private static void Test_WriterRejects()
    {
        var writer = new GltfAccessorWriter();
        Throws<ArgumentException>(() => writer.AddVec3(Array.Empty<Vector3>()), "empty vec3 array");
        Throws<ArgumentException>(() => writer.AddFloats(Array.Empty<float>()), "empty float array");
        Throws<ArgumentException>(() => writer.AddIndices(Array.Empty<uint>()), "empty index array");
        Throws<ArgumentException>(() => writer.AddFloats(new[] { 1f, float.NaN }), "NaN float");
        Throws<ArgumentException>(() => writer.AddVec2(new[] { new Vector2(float.PositiveInfinity, 0f) }), "infinite float");
        Check(writer.AccessorCount == 0 && writer.BufferViewCount == 0 && writer.BufferLength == 0,
            "a rejected add leaves the writer untouched");

        using (var parsed = JsonDocument.Parse(writer.ToJson()))
        {
            var root = parsed.RootElement;
            Check(!root.TryGetProperty("buffers", out _), "empty writer emits no buffers");
            Check(!root.TryGetProperty("accessors", out _), "empty writer emits no accessors");
            Check(root.GetProperty("asset").GetProperty("version").GetString() == "2.0", "empty writer still has asset");
        }

        // unknown enum values fail loudly instead of writing a name the reader would coerce to a default
        var badLookAt = new VrmDoc { LookAt = new VrmLookAt { Type = (VrmLookAtType)42 } };
        Throws<ArgumentOutOfRangeException>(() => VrmWriter.Write(badLookAt), "unknown VrmLookAtType");

        var badFlag = new VrmDoc();
        badFlag.FirstPersonMeshAnnotations.Add(new VrmMeshAnnotation(0, (VrmFirstPersonFlag)9));
        Throws<ArgumentOutOfRangeException>(() => VrmWriter.Write(badFlag), "unknown VrmFirstPersonFlag");

        var badOverride = new VrmDoc();
        badOverride.Expressions["happy"] = new VrmExpression
        {
            Key = "happy",
            Preset = VrmExpressionPreset.Happy,
            OverrideBlink = (VrmExpressionOverride)7,
        };
        Throws<ArgumentOutOfRangeException>(() => VrmWriter.Write(badOverride), "unknown VrmExpressionOverride");

        // glTF floats must be finite: a NaN in a VrmDoc is rejected by the JSON writer
        var badColor = new VrmDoc();
        badColor.Materials.Add(new VrmMaterialInfo { Name = "M", BaseColorFactor = new Vector4(float.NaN, 0f, 0f, 1f) });
        Throws<ArgumentException>(() => VrmWriter.Write(badColor), "NaN in baseColorFactor");
    }
}

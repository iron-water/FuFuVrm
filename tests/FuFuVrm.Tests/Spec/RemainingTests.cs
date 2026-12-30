using System.Buffers.Binary;
using System.Numerics;
using System.Text;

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

/// <summary>Tests for the second clean-room slice: GLB/VRM IO, expressions, look-at, MToon, v0 migration.</summary>
internal static class RemainingTests
{
    private const float Eps = 1e-4f;

    public static void RunAll(Action<string, Action> run)
    {
        run("IO-01 GLB container parses JSON + BIN chunks", Test_GlbContainer);
        run("IO-02 VRM 1.0 document parse (humanoid/lookAt/firstPerson/expressions/mtoon)", Test_Vrm1Parse);
        run("IO-03 VRM 0.x → normalized migration (expressions/lookAt/firstPerson/weights)", Test_Vrm0Migration);
        run("IO-04 glTF accessor reader: vec3 floats + uint16 indices from BIN buffer", Test_Accessors);
        run("EX-01 expression validator: override rates + binary + eye direction scale", Test_Validator);
        run("EX-02 binary expression rounding", Test_BinaryRounding);
        run("EX-03 bind accumulation: morph / color / uv / node transform", Test_Accumulation);
        run("LA-01 calc yaw/pitch + curve mapper", Test_LookAtCalc);
        run("LA-02 look-at bone angles vs expression weights", Test_LookAtApply);
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new Exception(message);
        }
    }

    private static void Near(float actual, float expected, string what, float eps = Eps) =>
        Check(MathF.Abs(actual - expected) <= eps, $"{what}: expected {expected}, got {actual}");

    private static void NearVec(Vector3 actual, Vector3 expected, string what, float eps = Eps) =>
        Check(System.Numerics.Vector3.Distance(actual, expected) <= eps, $"{what}: expected {expected}, got {actual}");

    private static void NearQuat(Quaternion actual, Quaternion expected, string what, float eps = Eps)
    {
        var dot = MathF.Abs(Quaternion.Dot(Quaternion.Normalize(actual), Quaternion.Normalize(expected)));
        Check(1f - dot <= eps, $"{what}: expected {expected}, got {actual}");
    }

    // ---------- IO ----------

    private static void Test_GlbContainer()
    {
        var json = "{\"asset\":{\"version\":\"2.0\"},\"buffers\":[{\"byteLength\":4}]}";
        var bin = new byte[] { 1, 2, 3, 4 };
        var glb = BuildGlb(json, bin);

        var container = GlbContainer.Read(glb);

        Check(Encoding.UTF8.GetString(container.JsonUtf8) == json || Encoding.UTF8.GetString(container.JsonUtf8).TrimEnd() == json, "JSON chunk round-trip");
        Check(container.BinaryBuffer is not null && container.BinaryBuffer.SequenceEqual(bin), "BIN chunk round-trip");
    }

    private static byte[] BuildGlb(string json, byte[] bin)
    {
        var jsonBytes = Encoding.UTF8.GetBytes(json);
        var jsonPadded = (jsonBytes.Length + 3) & ~3;
        var binPadded = (bin.Length + 3) & ~3;
        var total = 12 + 8 + jsonPadded + 8 + binPadded;
        var buffer = new byte[total];
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(0), 0x46546C67);
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(4), 2);
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(8), (uint)total);

        var offset = 12;
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(offset), (uint)jsonPadded);
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(offset + 4), 0x4E4F534A);
        offset += 8;
        jsonBytes.CopyTo(buffer.AsSpan(offset));
        for (var i = jsonBytes.Length; i < jsonPadded; i++) buffer[offset + i] = (byte)' ';
        offset += jsonPadded;

        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(offset), (uint)binPadded);
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(offset + 4), 0x004E4942);
        offset += 8;
        bin.CopyTo(buffer.AsSpan(offset));
        return buffer;
    }

    private const string Vrm1Json = """
    {
      "asset": {"version": "2.0"},
      "nodes": [{"name": "hips"}, {"name": "head", "mesh": 0}],
      "meshes": [{"name": "Face"}],
      "materials": [
        {"name": "Skin", "pbrMetallicRoughness": {"baseColorFactor": [0.9, 0.8, 0.7, 1.0]},
         "extensions": {"VRMC_materials_mtoon": {
            "specVersion": "1.0", "transparentWithZWrite": true, "renderQueueOffsetNumber": 1,
            "shadingShiftFactor": -0.05, "shadingToonyFactor": 0.9, "giEqualizationFactor": 0.5,
            "parametricRimColorFactor": [0.2, 0.3, 0.4], "rimLightingMixFactor": 0.25,
            "outlineWidthMode": "worldCoordinates", "outlineWidthFactor": 0.01,
            "outlineColorFactor": [0.1, 0.1, 0.1], "uvAnimationScrollXSpeedFactor": 0.02
         }}}
      ],
      "extensions": {
        "VRMC_vrm": {
          "specVersion": "1.0",
          "meta": {"name": "TestAvatar", "version": "1.0", "authors": ["tester"]},
          "humanoid": {"humanBones": {"hips": {"node": 0}, "head": {"node": 1}}},
          "lookAt": {
            "type": "expression", "offsetFromHeadBone": [0, 0.08, 0],
            "rangeMapHorizontalOuter": {"inputMaxValue": 90, "outputScale": 1}
          },
          "firstPerson": {"meshAnnotations": [{"node": 1, "type": "thirdPersonOnly"}]},
          "expressions": {
            "preset": {
              "happy": {"isBinary": false, "overrideBlink": "block",
                        "morphTargetBinds": [{"node": 1, "index": 0, "weight": 0.5}]},
              "aa": {"morphTargetBinds": [{"node": 1, "index": 1, "weight": 1.0}]}
            },
            "custom": {"myFace": {"morphTargetBinds": [{"node": 1, "index": 2, "weight": 0.2}]}}
          }
        }
      }
    }
    """;

    private static void Test_Vrm1Parse()
    {
        var doc = VrmReader.ReadFromJson(Vrm1Json);

        Check(doc.SourceVersion == VrmSpecVersion.Vrm1, "spec version");
        Check(doc.Name == "TestAvatar" && doc.Author == "tester", "meta");
        Check(doc.HumanoidBones["head"] == 1, "humanoid head node");
        Check(doc.LookAt.Type == VrmLookAtType.Expression, "lookAt type");
        NearVec(doc.LookAt.OffsetFromHead, new Vector3(0, 0.08f, 0), "lookAt offset");
        Near(doc.LookAt.HorizontalOuter.OutputScale, 1f, "outer outputScale");
        Near(doc.LookAt.HorizontalInner.OutputScale, 10f, "inner default outputScale");
        Check(doc.FirstPersonMeshAnnotations.Count == 1
              && doc.FirstPersonMeshAnnotations[0] == new VrmMeshAnnotation(1, VrmFirstPersonFlag.ThirdPersonOnly),
            "firstPerson annotation");

        var happy = doc.Expressions["happy"];
        Check(happy.Preset == VrmExpressionPreset.Happy && happy.OverrideBlink == VrmExpressionOverride.Block, "happy preset/override");
        Check(happy.MorphTargetBinds.Count == 1 && happy.MorphTargetBinds[0] == new VrmMorphTargetBind(1, 0, 0.5f), "happy bind");
        Check(doc.Expressions["myFace"].Preset == VrmExpressionPreset.Custom, "custom preset");

        var mtoon = doc.Materials[0].MToon;
        Check(mtoon is not null, "mtoon present");
        Check(mtoon!.TransparentWithZWrite == true && mtoon.RenderQueueOffsetNumber == 1, "mtoon zwrite/queue");
        Near(mtoon.ShadingShiftFactor ?? 99, -0.05f, "shadingShift");
        Near(mtoon.ShadingToonyFactor ?? 99, 0.9f, "shadingToony");
        Near(mtoon.GiEqualizationFactor ?? 99, 0.5f, "giEqualization");
        Check(mtoon.OutlineWidthMode == "worldCoordinates", "outline mode");
        Near(mtoon.OutlineWidthFactor ?? 99, 0.01f, "outline width");
        NearVec(mtoon.ParametricRimColorFactor ?? Vector3.Zero, new Vector3(0.2f, 0.3f, 0.4f), "rim color");
        Near(doc.Materials[0].BaseColorFactor.X, 0.9f, "baseColorFactor");
    }

    private const string Vrm0Json = """
    {
      "asset": {"version": "2.0"},
      "nodes": [{"name": "hips"}, {"name": "face", "mesh": 0}],
      "meshes": [{"name": "Face"}],
      "materials": [{"name": "M1"}],
      "extensions": {
        "VRM": {
          "meta": {"title": "OldAvatar", "version": "0.1", "author": "authorA", "licenseName": "CC0"},
          "humanoid": {"humanBones": [{"bone": "hips", "node": 0}, {"bone": "head", "node": 1}]},
          "blendShapeMaster": {"blendShapeGroups": [
            {"name": "Joy", "presetName": "joy", "binds": [{"mesh": 0, "index": 0, "weight": 100}],
             "materialValues": [
               {"materialName": "M1", "propertyName": "_Color", "targetValue": [0.1, 0.2, 0.3, 1.0]},
               {"materialName": "M1", "propertyName": "_MainTex_ST", "targetValue": [2, 3, 0.25, 0.5]}
             ],
             "isBinary": false},
            {"name": "Custom A", "presetName": "unknown", "binds": []}
          ]},
          "firstPerson": {
            "lookAtTypeName": "BlendShape",
            "firstPersonBoneOffset": {"x": 0, "y": 0.05, "z": 0.02},
            "lookAtHorizontalOuter": {"xRange": 90, "yRange": 1},
            "meshAnnotations": [{"mesh": 0, "firstPersonFlag": "ThirdPersonOnly"}]
          }
        }
      }
    }
    """;

    private static void Test_Vrm0Migration()
    {
        var doc = VrmReader.ReadFromJson(Vrm0Json);

        Check(doc.SourceVersion == VrmSpecVersion.Vrm0, "spec version");
        Check(doc.Name == "OldAvatar" && doc.Author == "authorA" && doc.License == "CC0", "meta");
        Check(doc.HumanoidBones["head"] == 1, "humanoid");

        var happy = doc.Expressions["happy"];
        Check(happy.Preset == VrmExpressionPreset.Happy, "joy → happy preset");
        Check(happy.MorphTargetBinds.Count == 1
              && happy.MorphTargetBinds[0] == new VrmMorphTargetBind(1, 0, 1f), "percent weight → 0..1 and mesh → node");

        Check(happy.MaterialColorBinds.Count == 1
              && happy.MaterialColorBinds[0].Type == VrmMaterialColorType.Color
              && happy.MaterialColorBinds[0].TargetValue == new Vector4(0.1f, 0.2f, 0.3f, 1f), "material color bind");

        Check(happy.TextureTransformBinds.Count == 1, "uv bind");
        var uv = happy.TextureTransformBinds[0];
        Near(uv.Scale.X, 2f, "uv scale x");
        Near(uv.Scale.Y, 3f, "uv scale y");
        Near(uv.Offset.X, 0.25f, "uv offset x");
        Near(uv.Offset.Y, 1f - 0.5f - 3f, "uv offset y vertical flip");

        Check(doc.Expressions.ContainsKey("Custom A") && doc.Expressions["Custom A"].Preset == VrmExpressionPreset.Custom,
            "unknown presetName falls back to group name; preset=Custom");

        Check(doc.LookAt.Type == VrmLookAtType.Expression, "lookAtTypeName BlendShape → Expression");
        Near(doc.LookAt.HorizontalOuter.OutputScale, 1f, "explicit yRange");
        Near(doc.LookAt.VerticalUp.OutputScale, 1f, "default yRange for expression type");
        NearVec(doc.LookAt.OffsetFromHead, new Vector3(0, 0.05f, 0.02f), "firstPersonBoneOffset → OffsetFromHead");
        Check(doc.FirstPersonMeshAnnotations.Count == 1
              && doc.FirstPersonMeshAnnotations[0] == new VrmMeshAnnotation(1, VrmFirstPersonFlag.ThirdPersonOnly),
            "mesh→node annotation");
    }

    // ---------- glTF accessors ----------

    private static void Test_Accessors()
    {
        var bin = new byte[32];
        BinaryPrimitives.WriteSingleLittleEndian(bin.AsSpan(0), 1f);
        BinaryPrimitives.WriteSingleLittleEndian(bin.AsSpan(4), 2f);
        BinaryPrimitives.WriteSingleLittleEndian(bin.AsSpan(8), 3f);
        BinaryPrimitives.WriteSingleLittleEndian(bin.AsSpan(12), 4f);
        BinaryPrimitives.WriteSingleLittleEndian(bin.AsSpan(16), 5f);
        BinaryPrimitives.WriteSingleLittleEndian(bin.AsSpan(20), 6f);
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(24), 0);
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(26), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(28), 0);

        const string json = """
        {
          "asset": {"version": "2.0"},
          "buffers": [{"byteLength": 32}],
          "bufferViews": [
            {"buffer": 0, "byteOffset": 0, "byteLength": 24},
            {"buffer": 0, "byteOffset": 24, "byteLength": 6}
          ],
          "accessors": [
            {"bufferView": 0, "componentType": 5126, "count": 2, "type": "VEC3"},
            {"bufferView": 1, "componentType": 5123, "count": 3, "type": "SCALAR"}
          ]
        }
        """;

        using var accessors = new GltfAccessors(json, bin);
        var positions = accessors.ReadVec3(0);
        Check(positions.Length == 2, "vec3 count");
        NearVec(positions[0], new Vector3(1, 2, 3), "position 0");
        NearVec(positions[1], new Vector3(4, 5, 6), "position 1");
        Check(accessors.ReadIndices(1).SequenceEqual(new uint[] { 0, 1, 0 }), "indices");
    }

    // ---------- expressions ----------

    private static VrmDoc ValidatorDoc()
    {
        var doc = new VrmDoc();
        doc.Expressions["happy"] = new VrmExpression
        {
            Key = "happy", Preset = VrmExpressionPreset.Happy, OverrideBlink = VrmExpressionOverride.Block,
        };
        doc.Expressions["angry"] = new VrmExpression
        {
            Key = "angry", Preset = VrmExpressionPreset.Angry, OverrideLookAt = VrmExpressionOverride.Blend,
        };
        doc.Expressions["blink"] = new VrmExpression { Key = "blink", Preset = VrmExpressionPreset.Blink };
        doc.Expressions["lookLeft"] = new VrmExpression { Key = "lookLeft", Preset = VrmExpressionPreset.LookLeft };
        doc.Expressions["aa"] = new VrmExpression { Key = "aa", Preset = VrmExpressionPreset.Aa };
        return doc;
    }

    private static void Test_Validator()
    {
        var doc = ValidatorDoc();
        var weights = new Dictionary<string, float>
        {
            ["happy"] = 0.4f, ["angry"] = 0.25f, ["blink"] = 0.8f, ["lookLeft"] = 0.9f, ["aa"] = 0.6f,
        };

        var result = ExpressionRuntime.Validate(doc, weights, new LookAtEyeDirection(10f, -20f));

        Near(result.BlinkOverrideRate, 1f, "blink override rate");
        Near(result.LookAtOverrideRate, 0.25f, "lookAt override rate");
        Near(result.MouthOverrideRate, 0f, "mouth override rate");
        Near(result.ActualWeights["blink"], 0f, "blink suppressed by block");
        Near(result.ActualWeights["lookLeft"], 0.9f * 0.75f, "lookLeft scaled by lookAt factor");
        Near(result.ActualWeights["happy"], 0.4f, "happy actual weight");
        Near(result.ActualEyeDirection.Yaw, 7.5f, "eye yaw scaled by 1 - override");
        Near(result.ActualEyeDirection.Pitch, -15f, "eye pitch scaled by 1 - override");
    }

    private static void Test_BinaryRounding()
    {
        var doc = new VrmDoc();
        doc.Expressions["big"] = new VrmExpression { Key = "big", Preset = VrmExpressionPreset.Custom, IsBinary = true };
        doc.Expressions["soft"] = new VrmExpression { Key = "soft", Preset = VrmExpressionPreset.Custom, IsBinary = false };

        var result = ExpressionRuntime.Validate(doc, new Dictionary<string, float> { ["big"] = 0.4f, ["soft"] = 0.4f }, default);
        Near(result.ActualWeights["big"], 0f, "binary 0.4 → 0");
        Near(result.ActualWeights["soft"], 0.4f, "non-binary keeps 0.4");

        var result2 = ExpressionRuntime.Validate(doc, new Dictionary<string, float> { ["big"] = 0.6f, ["soft"] = 0.6f }, default);
        Near(result2.ActualWeights["big"], 1f, "binary 0.6 → 1");
    }

    private static void Test_Accumulation()
    {
        Near(ExpressionRuntime.MorphTargetWeight(new VrmMorphTargetBind(0, 0, 0.5f), 0.8f), 40f, "morph weight");

        var color = ExpressionRuntime.MaterialColor(new Vector4(1, 1, 1, 1), new Vector4(0, 0, 0, 1), 0.5f);
        NearVec(new Vector3(color.X, color.Y, color.Z), new Vector3(0.5f), "material color");

        var uv = ExpressionRuntime.TextureTransform(new Vector4(1, 1, 0, 0), new Vector4(2, 2, 0.5f, 0.5f), 0.25f);
        Near(uv.X, 1.25f, "uv base+delta x");
        Near(uv.Z, 0.125f, "uv base+delta z");

        var init = new TransformState(Vector3.Zero, new Vector3(1, 2, 3), Quaternion.Identity, Quaternion.Identity, Vector3.One);
        var offsetRotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2f);
        var posed = ExpressionRuntime.ApplyNodeTransform(init, new Vector3(0, 1, 0), offsetRotation, new Vector3(2, 2, 2), 0.5f);

        NearVec(posed.LocalPosition, new Vector3(1, 2.5f, 3), "node local position offset");
        NearQuat(posed.LocalRotation, Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 4f), "node rotation half slerp");
        NearVec(posed.LocalScale, new Vector3(1.5f, 1.5f, 1.5f), "node scale lerp");

        var noScale = ExpressionRuntime.ApplyNodeTransform(init, Vector3.Zero, Quaternion.Identity, Vector3.Zero, 1f);
        NearVec(noScale.LocalScale, Vector3.One, "zero target scale keeps init scale");
    }

    // ---------- look-at ----------

    private static void Test_LookAtCalc()
    {
        var a = LookAtMath.CalcYawPitch(new Vector3(1, 0, 1));
        Near(a.Yaw, 45f, "yaw 45");
        Near(a.Pitch, 0f, "pitch 0");

        var b = LookAtMath.CalcYawPitch(new Vector3(0, 1, 1));
        Near(b.Yaw, 0f, "yaw 0");
        Near(b.Pitch, 45f, "pitch 45");

        Near(new VrmLookAtRangeMap(90, 10).Map(45), 5f, "curve mapper 45→5");
        Near(new VrmLookAtRangeMap(90, 10).Map(180), 10f, "curve mapper clamps to max");
        Near(new VrmLookAtRangeMap(0.001f, 1).Map(0), 0f, "curve mapper zero input");
    }

    private static void Test_LookAtApply()
    {
        var lookAt = new VrmLookAt(); // defaults 90 → 10 for all four maps (bone mode)
        var positive = LookAtMath.ToBoneAngles(new LookAtEyeDirection(45f, 45f), lookAt);
        Near(positive.LeftYaw, 5f, "bone positive yaw left");
        Near(positive.RightYaw, 5f, "bone positive yaw right");
        Near(positive.Pitch, -5f, "bone positive pitch → negative X");

        var negative = LookAtMath.ToBoneAngles(new LookAtEyeDirection(-45f, -45f), lookAt);
        Near(negative.LeftYaw, -5f, "bone negative yaw left");
        Near(negative.RightYaw, -5f, "bone negative yaw right");
        Near(negative.Pitch, 5f, "bone negative pitch → down");

        var expressionLookAt = new VrmLookAt
        {
            Type = VrmLookAtType.Expression,
            HorizontalOuter = new VrmLookAtRangeMap(90, 1),
            VerticalUp = new VrmLookAtRangeMap(90, 1),
            VerticalDown = new VrmLookAtRangeMap(90, 1),
        };
        var weights = LookAtMath.ToExpressionWeights(new LookAtEyeDirection(-45f, -45f), expressionLookAt);
        Near(weights["lookLeft"], 0.5f, "expression lookLeft");
        Near(weights["lookRight"], 0f, "expression lookRight");
        Near(weights["lookDown"], 0.5f, "expression lookDown");
        Near(weights["lookUp"], 0f, "expression lookUp");
    }
}

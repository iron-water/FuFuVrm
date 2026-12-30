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
using VrmExpression = FuFuVrm.Spec.VrmExpression;

namespace FuFuVrm.Tests.Spec;

/// <summary>
/// L7 CLI / L8 CPU reference shading / animator + avatar tests.
/// Sources: CLI is a façade over VrmReader / HumanoidRig.Validate (VRM 1.0 spec keys + UniVRM v0 migration rules);
/// the CPU shading formulas are a documented reference model over the MToon10 property semantics
/// (MToon10Prop: ShadeColorFactor / ShadingShiftFactor / ShadingToonyFactor / ParametricRim* / RimLightingMixFactor /
/// OutlineColorFactor / OutlineLightingMixFactor — the forward shader itself was not decompiled);
/// the avatar / state machine are clean-room constructs over HumanoidRig / HumanoidPose / HumanoidPoseMath.
/// </summary>
internal static class CliShadingAnimatorTests
{
    private const float Eps = 1e-4f;

    private static readonly Quaternion HeadRest = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.4f);
    private static readonly Quaternion LeftLowerArmRest = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.3f);

    public static void RunAll(Action<string, Action> run)
    {
        run("CS-01 CLI inspect: VRM1 JSON summary (name/version/humanoid/expressions/lookAt/firstPerson/mtoon)", Test_CliInspectJson);
        run("CS-02 CLI: inspect GLB, migrate VRM0→1 / no-op, migrate keys; unknown command / missing file exit codes", Test_CliGlbMigrateAndErrors);
        run("CS-03 CLI validate: valid 15-bone hierarchy → 0 issues; missing leftHand → issues + exit 1", Test_CliValidate);
        run("CS-04 CPU shading: smooth/toony/shift lit factor + base↔shade colour + normal/light overload", Test_ShadingCore);
        run("CS-05 CPU shading: material defaults, rim fresnel/lift/lighting-mix, outline colour mix + outline pixels", Test_ShadingRimOutline);
        run("CS-06 HumanoidAvatar: normalized round-trip, rest capture, capture/apply through control rig", Test_AvatarNormalization);
        run("CS-07 Animator state machine: conditions, transition, CrossFade slerp, parameter validation", Test_StateMachineTransitions);
        run("CS-08 Animator state machine: additive hips offset + pose applied through the control rig", Test_StateMachinePose);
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

    private static void NearVec(Vector3 actual, Vector3 expected, string what, float eps = Eps) =>
        Check(Vector3.Distance(actual, expected) <= eps, $"{what}: expected {expected}, got {actual}");

    private static void NearQuat(Quaternion actual, Quaternion expected, string what, float eps = Eps)
    {
        var dot = MathF.Abs(Quaternion.Dot(Quaternion.Normalize(actual), Quaternion.Normalize(expected)));
        Check(1f - dot <= eps, $"{what}: expected {expected}, got {actual}");
    }

    private static void Threw(Action action, string message)
    {
        try
        {
            action();
        }
        catch (Exception)
        {
            return;
        }

        throw new Exception(message + ": expected an exception");
    }

    private static (int ExitCode, string Text) RunCli(params string[] args)
    {
        using var writer = new StringWriter();
        var code = VrmCli.Run(args, writer);
        return (code, writer.ToString());
    }

    private static string WriteTempFile(string fileName, byte[] bytes)
    {
        var dir = Path.Combine(Path.GetTempPath(), "FuFuVrm.Tests");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, fileName);
        File.WriteAllBytes(path, bytes);
        return path;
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

    // ---------- JSON fixtures ----------

    private const string InspectJson = """
    {
      "asset": {"version": "2.0"},
      "nodes": [{"name": "hips"}, {"name": "head"}],
      "materials": [
        {"name": "Skin", "pbrMetallicRoughness": {"baseColorFactor": [0.9, 0.8, 0.7, 1.0]},
         "extensions": {"VRMC_materials_mtoon": {"specVersion": "1.0", "shadingShiftFactor": -0.05, "shadingToonyFactor": 0.9}}},
        {"name": "Plain"}
      ],
      "extensions": {
        "VRMC_vrm": {
          "specVersion": "1.0",
          "meta": {"name": "TestAvatar", "version": "1.0", "authors": ["tester"]},
          "humanoid": {"humanBones": {"hips": {"node": 0}, "head": {"node": 1}}},
          "lookAt": {"type": "expression", "offsetFromHeadBone": [0, 0.08, 0]},
          "firstPerson": {"meshAnnotations": [{"node": 1, "type": "thirdPersonOnly"}]},
          "expressions": {
            "preset": {
              "happy": {"morphTargetBinds": [{"node": 1, "index": 0, "weight": 0.5}]},
              "aa": {"morphTargetBinds": [{"node": 1, "index": 1, "weight": 1.0}]}
            },
            "custom": {"myFace": {"morphTargetBinds": [{"node": 1, "index": 2, "weight": 0.2}]}}
          }
        }
      }
    }
    """;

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
            {"name": "Joy", "presetName": "joy", "binds": [{"mesh": 0, "index": 0, "weight": 100}]},
            {"name": "Custom A", "presetName": "unknown", "binds": []}
          ]},
          "firstPerson": {
            "lookAtTypeName": "BlendShape",
            "meshAnnotations": [{"mesh": 0, "firstPersonFlag": "ThirdPersonOnly"}]
          }
        }
      }
    }
    """;

    /// <summary>
    /// Valid 15-required-bone rig as a glTF node array. Deliberately NOT in preorder (the arms hang under
    /// spine, which is listed before the leg branches), so the CLI has to re-index the node hierarchy.
    /// </summary>
    private const string ValidVrm1Json = """
    {
      "asset": {"version": "2.0"},
      "nodes": [
        {"name": "root", "children": [1]},
        {"name": "hips", "children": [2, 4, 7]},
        {"name": "spine", "children": [3, 10, 13]},
        {"name": "head"},
        {"name": "leftUpperLeg", "children": [5]},
        {"name": "leftLowerLeg", "children": [6]},
        {"name": "leftFoot"},
        {"name": "rightUpperLeg", "children": [8]},
        {"name": "rightLowerLeg", "children": [9]},
        {"name": "rightFoot"},
        {"name": "leftUpperArm", "children": [11]},
        {"name": "leftLowerArm", "children": [12]},
        {"name": "leftHand"},
        {"name": "rightUpperArm", "children": [14]},
        {"name": "rightLowerArm", "children": [15]},
        {"name": "rightHand"}
      ],
      "extensions": {
        "VRMC_vrm": {
          "specVersion": "1.0",
          "meta": {"name": "ValidAvatar", "version": "1.0"},
          "humanoid": {"humanBones": {
            "hips": {"node": 1},
            "spine": {"node": 2},
            "head": {"node": 3},
            "leftUpperLeg": {"node": 4},
            "leftLowerLeg": {"node": 5},
            "leftFoot": {"node": 6},
            "rightUpperLeg": {"node": 7},
            "rightLowerLeg": {"node": 8},
            "rightFoot": {"node": 9},
            "leftUpperArm": {"node": 10},
            "leftLowerArm": {"node": 11},
            "leftHand": {"node": 12},
            "rightUpperArm": {"node": 13},
            "rightLowerArm": {"node": 14},
            "rightHand": {"node": 15}
          }}
        }
      }
    }
    """;

    // ---------- CS-01 ----------

    private static void Test_CliInspectJson()
    {
        var path = WriteTempFile("cli-inspect-vrm1.json", Encoding.UTF8.GetBytes(InspectJson));
        try
        {
            var (code, text) = RunCli("inspect", path);
            Check(code == VrmCli.ExitOk, $"inspect exit code: {code}\n{text}");
            Check(text.Contains("name: TestAvatar"), $"name line missing:\n{text}");
            Check(text.Contains("version: 1.0"), $"version line missing:\n{text}");
            Check(text.Contains("source: VRM1"), $"source line missing:\n{text}");
            Check(text.Contains("humanoid: 2"), $"humanoid count missing:\n{text}");
            Check(text.Contains("expressions: 3"), $"expressions count missing:\n{text}");
            Check(text.Contains("lookAt: Expression offset=(0, 0.08, 0)"), $"lookAt line missing:\n{text}");
            Check(text.Contains("firstPerson: 1"), $"firstPerson count missing:\n{text}");
            Check(text.Contains("mtoon: 1/2"), $"mtoon count missing:\n{text}");
        }
        finally
        {
            File.Delete(path);
        }
    }

    // ---------- CS-02 ----------

    private static void Test_CliGlbMigrateAndErrors()
    {
        var glbPath = WriteTempFile("cli-inspect-vrm1.glb", BuildGlb(InspectJson, new byte[] { 0, 0, 0, 0 }));
        var v0Path = WriteTempFile("cli-migrate-vrm0.json", Encoding.UTF8.GetBytes(Vrm0Json));
        var v1Path = WriteTempFile("cli-migrate-vrm1.json", Encoding.UTF8.GetBytes(InspectJson));
        try
        {
            var (glbCode, glbText) = RunCli("inspect", glbPath);
            Check(glbCode == VrmCli.ExitOk, $"GLB inspect exit code: {glbCode}\n{glbText}");
            Check(glbText.Contains("name: TestAvatar"), $"GLB inspect name:\n{glbText}");
            Check(glbText.Contains("mtoon: 1/2"), $"GLB inspect mtoon count:\n{glbText}");

            var (migrateCode, migrateText) = RunCli("migrate", v0Path);
            Check(migrateCode == VrmCli.ExitOk, $"migrate VRM0 exit code: {migrateCode}\n{migrateText}");
            Check(migrateText.Contains("source: VRM0"), $"migrate source:\n{migrateText}");
            Check(migrateText.Contains("target: VRM1"), $"migrate target:\n{migrateText}");
            Check(migrateText.Contains("migration: applied"), $"migrate applied:\n{migrateText}");
            Check(migrateText.Contains("humanoid: 2"), $"migrate humanoid:\n{migrateText}");
            Check(migrateText.Contains("expressions: 2"), $"migrate expressions:\n{migrateText}");
            Check(migrateText.Contains("expression keys: happy, Custom A"), $"migrate expression keys:\n{migrateText}");
            Check(migrateText.Contains("mtoon: 0/1"), $"migrate mtoon:\n{migrateText}");

            var (noopCode, noopText) = RunCli("migrate", v1Path);
            Check(noopCode == VrmCli.ExitOk, $"migrate VRM1 exit code: {noopCode}\n{noopText}");
            Check(noopText.Contains("migration: none"), $"VRM1 migrate is a no-op:\n{noopText}");

            var (unknownCode, unknownText) = RunCli("frobnicate");
            Check(unknownCode == VrmCli.ExitError, $"unknown command exit code: {unknownCode}");
            Check(unknownText.Contains("unknown command"), $"unknown command message:\n{unknownText}");

            var (noPathCode, noPathText) = RunCli("inspect");
            Check(noPathCode == VrmCli.ExitError, $"missing path exit code: {noPathCode}");
            Check(noPathText.Contains("needs a file path"), $"missing path message:\n{noPathText}");

            var missing = Path.Combine(Path.GetTempPath(), "FuFuVrm.Tests", "definitely-missing-vrm-file.glb");
            var (missingCode, missingText) = RunCli("inspect", missing);
            Check(missingCode == VrmCli.ExitError, $"missing file exit code: {missingCode}");
            Check(missingText.Contains("cannot read file"), $"missing file message:\n{missingText}");

            var (emptyCode, emptyText) = RunCli();
            Check(emptyCode == VrmCli.ExitError && emptyText.Contains("usage:"), "no arguments prints usage and exits 2");

            var (helpCode, _) = RunCli("help");
            Check(helpCode == VrmCli.ExitOk, "help exits 0");
        }
        finally
        {
            File.Delete(glbPath);
            File.Delete(v0Path);
            File.Delete(v1Path);
        }
    }

    // ---------- CS-03 ----------

    private static void Test_CliValidate()
    {
        var validPath = WriteTempFile("cli-validate-valid.json", Encoding.UTF8.GetBytes(ValidVrm1Json));
        var brokenJson = ValidVrm1Json.Replace("\"leftHand\": {\"node\": 12},", string.Empty);
        Check(brokenJson != ValidVrm1Json, "the invalid fixture must actually drop leftHand");
        var brokenPath = WriteTempFile("cli-validate-missing-hand.json", Encoding.UTF8.GetBytes(brokenJson));
        try
        {
            var (validCode, validText) = RunCli("validate", validPath);
            Check(validCode == VrmCli.ExitOk, $"valid rig exit code: {validCode}\n{validText}");
            Check(validText.Contains("humanoid: 15 bones (15 keys)"), $"valid rig bone counts:\n{validText}");
            Check(validText.Contains("issues: 0"), $"valid rig issues:\n{validText}");
            Check(validText.Contains("result: valid"), $"valid rig result:\n{validText}");

            var (brokenCode, brokenText) = RunCli("validate", brokenPath);
            Check(brokenCode == VrmCli.ExitInvalid, $"broken rig exit code: {brokenCode}\n{brokenText}");
            Check(brokenText.Contains("issues: 1"), $"broken rig issue count:\n{brokenText}");
            Check(brokenText.Contains("MissingRequiredBone [LeftHand]"), $"broken rig issue line:\n{brokenText}");
            Check(brokenText.Contains("result: invalid"), $"broken rig result:\n{brokenText}");
        }
        finally
        {
            File.Delete(validPath);
            File.Delete(brokenPath);
        }
    }

    // ---------- CS-04 ----------

    private static void Test_ShadingCore()
    {
        // toony = 0: smooth clamped Lambert of NdotL + shift
        Near(MToonCpuShading.LitFactor(0.5f, 0f, 0f), 0.5f, "smooth 0.5");
        Near(MToonCpuShading.LitFactor(0.25f, 0.5f, 0f), 0.75f, "smooth + shift 0.5");
        Near(MToonCpuShading.LitFactor(-0.8f, 0.5f, 0f), 0f, "smooth clamps below 0");
        Near(MToonCpuShading.LitFactor(1.5f, 0f, 0f), 1f, "NdotL clamped to 1");

        // toony = 1: hard step at NdotL = -shift; the boundary itself counts as lit
        Near(MToonCpuShading.LitFactor(0.2f, 0f, 1f), 1f, "step lit");
        Near(MToonCpuShading.LitFactor(-0.2f, 0f, 1f), 0f, "step shade");
        Near(MToonCpuShading.LitFactor(0f, 0f, 1f), 1f, "boundary counts as lit");
        Near(MToonCpuShading.LitFactor(-0.2f, 0.3f, 1f), 1f, "shift 0.3 moves the boundary to -0.3 (lit)");
        Near(MToonCpuShading.LitFactor(-0.4f, 0.3f, 1f), 0f, "below the shifted boundary is shade");
        Near(MToonCpuShading.LitFactor(0.4f, -0.5f, 1f), 0f, "negative shift moves the boundary to +0.5");
        Near(MToonCpuShading.LitFactor(0.6f, -0.5f, 1f), 1f, "above the negative-shift boundary is lit");

        // 0 < toony < 1: lerp(smooth, step); 0.5 → smooth 0.5, step 1 → 0.75
        Near(MToonCpuShading.LitFactor(0.5f, 0f, 0.5f), 0.75f, "half-toony interpolation");
        Near(MToonCpuShading.LitFactor(0.5f, 0f, MToonCpuShading.DefaultShadingToonyFactor), 0.95f, "default toony 0.9");

        var baseColor = new Vector3(1f, 0.5f, 0.25f);
        var shadeColor = new Vector3(0.2f, 0.1f, 0.05f);
        NearVec(MToonCpuShading.Shade(baseColor, shadeColor, 0f, 1f, 0.2f), baseColor, "lit → baseColor");
        NearVec(MToonCpuShading.Shade(baseColor, shadeColor, 0f, 1f, -0.2f), shadeColor, "shade → shadeColor");
        NearVec(MToonCpuShading.Shade(baseColor, shadeColor, 0f, 0f, 0.5f), Vector3.Lerp(shadeColor, baseColor, 0.5f), "smooth half blend");

        // normal + light direction overload (normalised here, NdotL = dot)
        var parameters = new MToonShadingParameters(baseColor, shadeColor, 0f, 1f);
        NearVec(MToonCpuShading.Shade(parameters, Vector3.UnitY, Vector3.UnitY), baseColor, "normal along light → lit");
        NearVec(MToonCpuShading.Shade(parameters, Vector3.UnitY, -Vector3.UnitY), shadeColor, "normal opposed to light → shade");
        NearVec(MToonCpuShading.Shade(parameters, Vector3.UnitY, Vector3.UnitX), baseColor, "orthogonal (boundary) → lit");
        NearVec(MToonCpuShading.Shade(parameters, new Vector3(0f, 2f, 0f), Vector3.UnitY), baseColor, "unnormalised inputs");
    }

    // ---------- CS-05 ----------

    private static void Test_ShadingRimOutline()
    {
        var material = new VrmMaterialInfo
        {
            Name = "Skin",
            BaseColorFactor = new Vector4(0.9f, 0.8f, 0.7f, 1f),
            MToon = new MToonData
            {
                ShadeColorFactor = new Vector3(0.2f, 0.3f, 0.4f),
                ShadingShiftFactor = -0.05f,
                ShadingToonyFactor = 0.9f,
            },
        };
        var parameters = MToonShadingParameters.FromMaterial(material);
        NearVec(parameters.BaseColor, new Vector3(0.9f, 0.8f, 0.7f), "base color from baseColorFactor rgb");
        NearVec(parameters.ShadeColor, new Vector3(0.2f, 0.3f, 0.4f), "shade color from mtoon");
        Near(parameters.ShadingShiftFactor, -0.05f, "shift from mtoon");
        Near(parameters.ShadingToonyFactor, 0.9f, "toony from mtoon");

        // no VRMC_materials_mtoon → schema defaults
        var plain = MToonShadingParameters.FromMaterial(new VrmMaterialInfo { Name = "Plain" });
        NearVec(plain.BaseColor, Vector3.One, "default base color = baseColorFactor (1,1,1)");
        NearVec(plain.ShadeColor, Vector3.Zero, "default shade color = black");
        Near(plain.ShadingShiftFactor, 0f, "default shift 0");
        Near(plain.ShadingToonyFactor, 0.9f, "default toony 0.9");

        // parametric rim
        var rimColor = new Vector3(1f, 0f, 0f);
        NearVec(MToonCpuShading.Rim(rimColor, 2f, 0f, 0f, 0.5f, 1f), new Vector3(0.25f, 0f, 0f), "fresnel (1-0.5)^2 = 0.25");
        NearVec(MToonCpuShading.Rim(rimColor, 4f, 0f, 0f, 0f, 1f), rimColor, "silhouette → full rim");
        NearVec(MToonCpuShading.Rim(rimColor, 4f, 0f, 0f, 1f, 1f), Vector3.Zero, "facing the camera → no rim");
        NearVec(MToonCpuShading.Rim(rimColor, 2f, 0.5f, 0f, 0.5f, 1f), rimColor, "lift clamps fresnel base to 1");
        NearVec(MToonCpuShading.Rim(rimColor, 2f, 0f, 1f, 0.5f, 0.5f), new Vector3(0.125f, 0f, 0f), "rim lighting mix 1 × lit 0.5");
        NearVec(MToonCpuShading.Rim(rimColor, 2f, 0f, 1f, 0.5f, 0f), Vector3.Zero, "rim fully shaded");

        // outline colour lighting mix
        var outline = new Vector3(0.2f, 0.2f, 0.2f);
        NearVec(MToonCpuShading.OutlineColor(outline, 0f, 0.5f), outline, "outline mix 0 stays unlit");
        NearVec(MToonCpuShading.OutlineColor(outline, 1f, 0.5f), new Vector3(0.1f, 0.1f, 0.1f), "outline mix 1 follows lit factor");

        // outline width still comes from the existing MToonOutlineWidth model:
        // 0.01 m at 1 m distance, 90° vertical FOV → visible height 2 m → 0.01 / 2 × 1000 px = 5 px
        var worldWidth = new MToonOutlineWidth(MToonOutlineWidthMode.WorldCoordinates, 0.01f);
        Near(worldWidth.WorldPixelWidth(1f, MathF.PI / 2f, 1000f), 5f, "world outline pixels");
    }

    // ---------- skeleton fixture for CS-06..CS-08 ----------

    private static Skeleton ValidSkeleton() => new(new[]
    {
        new SkeletonNode(),                                                                          // 0 root
        new SkeletonNode { ParentIndex = 0, LocalPosition = new Vector3(0f, 1f, 0f) },               // 1 hips
        new SkeletonNode { ParentIndex = 1, LocalPosition = new Vector3(0f, 0.1f, 0f) },              // 2 spine
        new SkeletonNode { ParentIndex = 2, LocalPosition = new Vector3(0f, 0.5f, 0f), LocalRotation = HeadRest }, // 3 head
        new SkeletonNode { ParentIndex = 1, LocalPosition = new Vector3(0.1f, 0f, 0f) },              // 4 left upper leg
        new SkeletonNode { ParentIndex = 4, LocalPosition = new Vector3(0f, -0.4f, 0f) },             // 5 left lower leg
        new SkeletonNode { ParentIndex = 5, LocalPosition = new Vector3(0f, -0.4f, 0f) },             // 6 left foot
        new SkeletonNode { ParentIndex = 1, LocalPosition = new Vector3(-0.1f, 0f, 0f) },             // 7 right upper leg
        new SkeletonNode { ParentIndex = 7, LocalPosition = new Vector3(0f, -0.4f, 0f) },             // 8 right lower leg
        new SkeletonNode { ParentIndex = 8, LocalPosition = new Vector3(0f, -0.4f, 0f) },             // 9 right foot
        new SkeletonNode { ParentIndex = 2, LocalPosition = new Vector3(0.15f, 0.1f, 0f) },           // 10 left upper arm
        new SkeletonNode { ParentIndex = 10, LocalPosition = new Vector3(0.25f, 0f, 0f), LocalRotation = LeftLowerArmRest }, // 11 left lower arm
        new SkeletonNode { ParentIndex = 11, LocalPosition = new Vector3(0.25f, 0f, 0f) },            // 12 left hand
        new SkeletonNode { ParentIndex = 2, LocalPosition = new Vector3(-0.15f, 0.1f, 0f) },          // 13 right upper arm
        new SkeletonNode { ParentIndex = 13, LocalPosition = new Vector3(-0.25f, 0f, 0f) },           // 14 right lower arm
        new SkeletonNode { ParentIndex = 14, LocalPosition = new Vector3(-0.25f, 0f, 0f) },           // 15 right hand
    });

    private static HumanoidRig ValidRig(out Skeleton skeleton)
    {
        skeleton = ValidSkeleton();
        var map = new Dictionary<HumanoidBone, int>
        {
            [HumanoidBone.Hips] = 1,
            [HumanoidBone.Spine] = 2,
            [HumanoidBone.Head] = 3,
            [HumanoidBone.LeftUpperLeg] = 4,
            [HumanoidBone.LeftLowerLeg] = 5,
            [HumanoidBone.LeftFoot] = 6,
            [HumanoidBone.RightUpperLeg] = 7,
            [HumanoidBone.RightLowerLeg] = 8,
            [HumanoidBone.RightFoot] = 9,
            [HumanoidBone.LeftUpperArm] = 10,
            [HumanoidBone.LeftLowerArm] = 11,
            [HumanoidBone.LeftHand] = 12,
            [HumanoidBone.RightUpperArm] = 13,
            [HumanoidBone.RightLowerArm] = 14,
            [HumanoidBone.RightHand] = 15,
        };
        return HumanoidRig.FromBoneMap(map, skeleton);
    }

    // ---------- CS-06 ----------

    private static void Test_AvatarNormalization()
    {
        var rig = ValidRig(out var skeleton);
        var validation = rig.Validate();
        Check(validation.IsValid, $"fixture rig must be valid: {validation.Summarize()}");

        var avatar = HumanoidAvatar.Create(rig);
        Check(avatar.BoneCount == 15, $"avatar bones: {avatar.BoneCount}");
        Check(avatar.Contains(HumanoidBone.LeftHand), "avatar contains left hand");
        Check(!avatar.Contains(HumanoidBone.LeftToes), "avatar does not contain unmapped toes");
        NearVec(avatar.TPoseHipsPosition, new Vector3(0f, 1f, 0f), "avatar T-pose hips");
        Check(avatar.TryGetTPosePosition(HumanoidBone.Head, out var headTPose), "TPose position lookup");
        NearVec(headTPose, new Vector3(0f, 1.6f, 0f), "head T-pose position");

        // normalized rotations: identity == T-pose, non-identity rest rotations are removed
        NearQuat(avatar.NormalizeLocalRotation(HumanoidBone.Head, HeadRest), Quaternion.Identity, "head rest normalizes to identity");
        NearQuat(avatar.NormalizeLocalRotation(HumanoidBone.LeftLowerArm, LeftLowerArmRest), Quaternion.Identity, "lower arm rest normalizes to identity");
        NearQuat(avatar.DenormalizeLocalRotation(HumanoidBone.Head, Quaternion.Identity), HeadRest, "identity denormalizes to head rest");
        NearQuat(avatar.DenormalizeLocalRotation(HumanoidBone.LeftLowerArm, Quaternion.Identity), LeftLowerArmRest, "identity denormalizes to lower arm rest");
        NearQuat(avatar.GetRestLocalRotation(HumanoidBone.Head), HeadRest, "rest local rotation accessor");

        var tilt = Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.7f);
        var normalizedTilt = avatar.NormalizeLocalRotation(HumanoidBone.LeftLowerArm, tilt);
        Check(1f - MathF.Abs(Quaternion.Dot(normalizedTilt, Quaternion.Identity)) > 1e-3f, "tilted lower arm normalizes to a non-identity rotation");
        NearQuat(avatar.DenormalizeLocalRotation(HumanoidBone.LeftLowerArm, normalizedTilt), tilt, "normalize → denormalize round trip");
        NearQuat(avatar.NormalizeLocalRotation(HumanoidBone.Spine, tilt), tilt, "identity rest bone keeps its local delta");

        // T-pose pose + capture of the rest skeleton
        var tpose = avatar.CreateTPose();
        NearVec(tpose.RawHipsPosition, new Vector3(0f, 1f, 0f), "CreateTPose raw hips");
        foreach (var bone in avatar.Bones)
        {
            NearQuat(tpose.GetNormalizedLocalRotation(bone, null), Quaternion.Identity, $"T-pose normalized {bone}");
        }

        var capturedRest = avatar.CaptureNormalizedPose(skeleton);
        NearVec(capturedRest.RawHipsPosition, new Vector3(0f, 1f, 0f), "captured rest raw hips");
        foreach (var bone in avatar.Bones)
        {
            NearQuat(capturedRest.GetNormalizedLocalRotation(bone, null), Quaternion.Identity, $"captured rest normalized {bone}");
        }

        // perturb the live skeleton: tilt the head, shift the hips
        var controlRig = new HumanoidControlRig(rig);
        var headTilt = Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.5f);
        skeleton.SetLocalRotation(3, headTilt);
        skeleton.Node(1).LocalPosition = new Vector3(0.1f, 1.05f, 0f);
        skeleton.MarkDirty();

        var captured = avatar.CaptureNormalizedPose(skeleton);
        NearVec(captured.RawHipsPosition, new Vector3(0.1f, 1.05f, 0f), "captured raw hips after move");
        // rest global == rest local == HeadRest for the head (its ancestors are at rest),
        // so normalized = G0 * L0^-1 * L * G0^-1 = L * inverse(HeadRest)
        NearQuat(captured.GetNormalizedLocalRotation(HumanoidBone.Head, null), headTilt * Quaternion.Inverse(HeadRest), "captured head normalized");
        NearQuat(captured.GetNormalizedLocalRotation(HumanoidBone.Spine, null), Quaternion.Identity, "captured spine stays identity");
        NearQuat(captured.GetNormalizedLocalRotation(HumanoidBone.LeftLowerArm, null), Quaternion.Identity, "captured lower arm stays identity");

        // apply the captured pose through a control rig: local = L0 * (G0^-1 * N * G0)
        skeleton.SetLocalRotation(3, HeadRest);
        skeleton.Node(1).LocalPosition = Vector3.Zero;
        skeleton.MarkDirty();

        avatar.ApplyNormalizedPose(captured, controlRig);
        controlRig.Process();
        NearQuat(skeleton.LocalRotation(3), headTilt, "apply restores the tilted head local rotation");
        NearVec(skeleton.GetWorldPosition(1), new Vector3(0.1f, 1.05f, 0f), "apply snaps the hips to the captured raw hips");
        NearQuat(skeleton.LocalRotation(11), LeftLowerArmRest, "untouched lower arm is back on its rest rotation");
        NearQuat(skeleton.LocalRotation(2), Quaternion.Identity, "untouched spine is at its rest rotation");

        // applying the T-pose resets everything
        avatar.ApplyNormalizedPose(avatar.CreateTPose(), controlRig);
        controlRig.Process();
        NearVec(skeleton.GetWorldPosition(1), new Vector3(0f, 1f, 0f), "T-pose restores the hips");
        NearQuat(skeleton.LocalRotation(3), HeadRest, "T-pose restores the head rest rotation");
        NearQuat(skeleton.LocalRotation(11), LeftLowerArmRest, "T-pose restores the lower arm rest rotation");
    }

    // ---------- CS-07 ----------

    private static void Test_StateMachineTransitions()
    {
        var rig = ValidRig(out _);
        var avatar = HumanoidAvatar.Create(rig);

        var walkRotation = Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.5f);
        var waveRotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 1.0f);

        var machine = new VrmAnimatorStateMachine(avatar);
        machine.AddFloat("speed", 0f);
        machine.AddBool("wave", false);
        machine.AddInt("mode", 0);
        machine.AddState("idle");
        machine.AddState("walk", new AnimatorPose().Set(HumanoidBone.LeftUpperLeg, walkRotation));
        machine.AddState("wave", new AnimatorPose().Set(HumanoidBone.LeftUpperArm, waveRotation));
        machine.AddTransition("idle", "walk", 0.2f, new AnimatorCondition(AnimatorConditionMode.Greater, "speed", 0.5f));
        machine.AddTransition("walk", "idle", 0.2f, new AnimatorCondition(AnimatorConditionMode.Less, "speed", 0.1f));
        machine.AddTransition(
            "idle", "wave", 0f,
            new AnimatorCondition(AnimatorConditionMode.If, "wave"),
            new AnimatorCondition(AnimatorConditionMode.Equal, "mode", 2f));

        // authoring validation
        Threw(
            () => machine.AddTransition("idle", "walk", 0f, new AnimatorCondition(AnimatorConditionMode.Greater, "wave", 0.5f)),
            "bool parameter rejects Greater");
        Threw(
            () => machine.AddTransition("idle", "nowhere", 0f),
            "unknown target state rejected");
        Threw(
            () => machine.AddTransition("idle", "walk", 0f, new AnimatorCondition(AnimatorConditionMode.If, "nope")),
            "unknown parameter rejected");
        Threw(() => machine.SetFloat("wave", 1f), "type mismatch rejected");
        Threw(() => machine.Sample(0.016f), "Sample before Play rejected");

        machine.Play("idle");
        var p0 = machine.Sample(0f);
        Check(machine.CurrentState == "idle", $"current state: {machine.CurrentState}");
        Check(!machine.IsFading, "no fade after the first Play");
        NearQuat(p0.GetNormalizedLocalRotation(HumanoidBone.LeftUpperLeg, null), Quaternion.Identity, "idle left upper leg");
        NearVec(p0.RawHipsPosition, new Vector3(0f, 1f, 0f), "idle raw hips");

        // condition met → transition starts, the pose of this step is still the pre-transition pose
        machine.SetFloat("speed", 0.8f);
        var p1 = machine.Sample(0.016f);
        Check(machine.CurrentState == "walk", $"transition to walk: {machine.CurrentState}");
        Check(machine.IsFading, "fade to walk is running");
        Near(machine.FadeProgress, 0f, "fade starts at 0");
        NearQuat(p1.GetNormalizedLocalRotation(HumanoidBone.LeftUpperLeg, null), Quaternion.Identity, "transition step keeps the from-pose");

        // halfway: slerp(identity, X 0.5°, 0.5) with the same axis = X rotation angle 0.25
        var halfway = machine.Sample(0.1f);
        Near(machine.FadeProgress, 0.5f, "fade progress halfway");
        NearQuat(halfway.GetNormalizedLocalRotation(HumanoidBone.LeftUpperLeg, null),
            Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.25f), "halfway cross-fade slerp");

        var arrived = machine.Sample(0.1f);
        Check(!machine.IsFading, "fade completed");
        NearQuat(arrived.GetNormalizedLocalRotation(HumanoidBone.LeftUpperLeg, null), walkRotation, "walk pose reached");

        // walk → idle via the Less condition
        machine.SetFloat("speed", 0f);
        var leaving = machine.Sample(0.016f);
        Check(machine.CurrentState == "idle", $"transition back to idle: {machine.CurrentState}");
        Check(machine.IsFading, "fade to idle is running");
        NearQuat(leaving.GetNormalizedLocalRotation(HumanoidBone.LeftUpperLeg, null), walkRotation, "leaving keeps the walk pose");
        var back = machine.Sample(0.2f);
        Check(!machine.IsFading, "fade to idle completed");
        NearQuat(back.GetNormalizedLocalRotation(HumanoidBone.LeftUpperLeg, null), Quaternion.Identity, "idle pose reached");

        // zero-duration transition: bool If + int Equal 2
        machine.SetBool("wave", true);
        machine.SetInt("mode", 2);
        var waved = machine.Sample(0.016f);
        Check(machine.CurrentState == "wave", $"transition to wave: {machine.CurrentState}");
        Check(!machine.IsFading, "zero-duration transition does not fade");
        NearQuat(waved.GetNormalizedLocalRotation(HumanoidBone.LeftUpperArm, null), waveRotation, "wave pose applied immediately");
        NearQuat(waved.GetNormalizedLocalRotation(HumanoidBone.LeftUpperLeg, null), Quaternion.Identity, "wave keeps the leg at T-pose");

        // explicit CrossFade wave → walk over 0.4 s
        machine.CrossFade("walk", 0.4f);
        Check(machine.CurrentState == "walk", "CrossFade switches the target state");
        Check(machine.IsFading, "CrossFade is fading");
        Near(machine.FadeProgress, 0f, "CrossFade starts at 0");

        var mid = machine.Sample(0.2f);
        Near(machine.FadeProgress, 0.5f, "CrossFade half progress");
        NearQuat(mid.GetNormalizedLocalRotation(HumanoidBone.LeftUpperArm, null),
            Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.5f), "CrossFade midpoint: upper arm Z 1.0 → 0 slerp halfway");
        NearQuat(mid.GetNormalizedLocalRotation(HumanoidBone.LeftUpperLeg, null),
            Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.25f), "CrossFade midpoint: upper leg 0 → X 0.5 slerp halfway");

        machine.SetFloat("speed", 0.8f); // keep walk active once the fade completes
        var end = machine.Sample(0.2f);
        Check(!machine.IsFading, "CrossFade completed");
        Check(machine.CurrentState == "walk", $"still in walk: {machine.CurrentState}");
        NearQuat(end.GetNormalizedLocalRotation(HumanoidBone.LeftUpperArm, null), Quaternion.Identity, "walk has no upper-arm offset");
        NearQuat(end.GetNormalizedLocalRotation(HumanoidBone.LeftUpperLeg, null), walkRotation, "walk pose reached after CrossFade");
    }

    // ---------- CS-08 ----------

    private static void Test_StateMachinePose()
    {
        var rig = ValidRig(out var skeleton);
        var avatar = HumanoidAvatar.Create(rig);
        var controlRig = new HumanoidControlRig(rig);

        var upperLegRotation = Quaternion.CreateFromAxisAngle(Vector3.UnitX, -0.6f);
        var lowerLegRotation = Quaternion.CreateFromAxisAngle(Vector3.UnitX, 1.2f);
        var spineRotation = Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.2f);

        var machine = new VrmAnimatorStateMachine(avatar);
        machine.AddFloat("crouch", 0f);
        machine.AddState("stand");
        machine.AddState("crouch", new AnimatorPose { HipsOffset = new Vector3(0f, -0.3f, 0.05f) }
            .Set(HumanoidBone.LeftUpperLeg, upperLegRotation)
            .Set(HumanoidBone.LeftLowerLeg, lowerLegRotation)
            .Set(HumanoidBone.Spine, spineRotation));
        machine.AddTransition("stand", "crouch", 0.1f, new AnimatorCondition(AnimatorConditionMode.Greater, "crouch", 0.5f));

        machine.Play("stand");
        var stand = machine.Sample(0f);
        NearVec(stand.RawHipsPosition, new Vector3(0f, 1f, 0f), "stand raw hips = T-pose hips");
        avatar.ApplyNormalizedPose(stand, controlRig);
        controlRig.Process();
        NearVec(skeleton.GetWorldPosition(1), new Vector3(0f, 1f, 0f), "stand hips world");
        NearQuat(skeleton.LocalRotation(5), Quaternion.Identity, "stand left lower leg at rest");
        NearQuat(skeleton.LocalRotation(11), LeftLowerArmRest, "stand left lower arm at rest");
        NearQuat(skeleton.LocalRotation(3), HeadRest, "stand head at rest");

        machine.SetFloat("crouch", 1f);
        machine.Sample(0.016f); // trigger the fade
        var crouch = machine.Sample(0.1f); // fade completes (0.1 s duration)
        Check(machine.CurrentState == "crouch", $"crouch state: {machine.CurrentState}");
        Check(!machine.IsFading, "crouch fade completed");
        NearVec(crouch.RawHipsPosition, new Vector3(0f, 0.7f, 0.05f), "crouch raw hips = T-pose hips + offset");

        avatar.ApplyNormalizedPose(crouch, controlRig);
        controlRig.Process();
        NearVec(skeleton.GetWorldPosition(1), new Vector3(0f, 0.7f, 0.05f), "crouch hips world");
        NearQuat(skeleton.LocalRotation(4), upperLegRotation, "crouch left upper leg local = normalized (identity rest)");
        NearQuat(skeleton.LocalRotation(5), lowerLegRotation, "crouch left lower leg local = normalized (identity rest)");
        NearQuat(skeleton.LocalRotation(2), spineRotation, "crouch spine local = normalized (identity rest)");
        NearQuat(skeleton.LocalRotation(3), HeadRest, "crouch head stays on its rest rotation");
        NearQuat(skeleton.LocalRotation(11), LeftLowerArmRest, "crouch left lower arm stays on its rest rotation");
        NearQuat(skeleton.LocalRotation(15), Quaternion.Identity, "crouch right hand stays at rest");
    }
}

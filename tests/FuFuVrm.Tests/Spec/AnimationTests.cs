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
/// Tests for the VRMA slice (VRMC_vrm_animation): extension parsing, glTF animation sampling
/// (STEP / LINEAR / CUBICSPLINE), clip sampling, expression weight mapping and timeline playback.
/// </summary>
internal static class AnimationTests
{
    private const float Eps = 1e-4f;

    public static void RunAll(Action<string, Action> run)
    {
        run("AN-01 VRMA parse: humanoid/expressions/lookAt + channels/samplers (JSON + GLB)", Test_Parse);
        run("AN-02 LINEAR: translation/scale lerp + rotation slerp (shortest arc)", Test_Linear);
        run("AN-03 STEP: holds the previous keyframe", Test_Step);
        run("AN-04 CUBICSPLINE: Hermite value/tangent + quaternion normalisation", Test_CubicSpline);
        run("AN-05 expression tracks -> ExpressionKey weights (preset/custom/ExpressionMap)", Test_ExpressionWeights);
        run("AN-06 VrmaTimeline: Play/Advance/Seek/Loop determinism", Test_Timeline);
        run("AN-07 time edges: clamp at both ends + SampleLoop wrap + single keyframe", Test_TimeEdges);
        run("AN-08 VrmaPose.ApplyTo(Skeleton): world position and rotation", Test_ApplyToSkeleton);
    }

    // ---------- helpers ----------

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new Exception(message);
        }
    }

    private static void Near(float actual, float expected, string what, float eps = Eps) =>
        Check(MathF.Abs(actual - expected) <= eps, $"{what}: expected {expected}, got {actual}");

    private static void Near(double actual, double expected, string what, double eps = 1e-9) =>
        Check(Math.Abs(actual - expected) <= eps, $"{what}: expected {expected}, got {actual}");

    private static void NearVec(Vector3 actual, Vector3 expected, string what, float eps = Eps) =>
        Check(System.Numerics.Vector3.Distance(actual, expected) <= eps, $"{what}: expected {expected}, got {actual}");

    private static void NearQuat(Quaternion actual, Quaternion expected, string what, float eps = 1e-5f)
    {
        var dot = MathF.Abs(Quaternion.Dot(Quaternion.Normalize(actual), Quaternion.Normalize(expected)));
        Check(1f - dot <= eps, $"{what}: expected {expected}, got {actual} (1-|dot|={1f - dot})");
    }

    /// <summary>Rotation of <paramref name="degrees"/> around +Y.</summary>
    private static Quaternion Yaw(float degrees) => Quaternion.CreateFromAxisAngle(Vector3.UnitY, degrees * MathF.PI / 180f);

    /// <summary>Result of <see cref="GltfBuilder.Add"/> for a SCALAR accessor holding two keyframe times.</summary>
    private static int Times01(GltfBuilder builder) => builder.Add(1, 0f, 1f);

    /// <summary>Tiny glTF writer: float accessors in one data-URI buffer plus animations / extension payloads.</summary>
    private sealed class GltfBuilder
    {
        private readonly List<float> _floats = new();
        private readonly List<string> _bufferViews = new();
        private readonly List<string> _accessors = new();

        public int Add(int components, params float[] values)
        {
            if (values.Length == 0 || values.Length % components != 0)
            {
                throw new InvalidOperationException("accessor payload does not match the component count");
            }

            var type = components switch
            {
                1 => "SCALAR",
                3 => "VEC3",
                4 => "VEC4",
                _ => throw new InvalidOperationException($"unsupported component count {components}"),
            };

            var offset = _floats.Count;
            _floats.AddRange(values);
            _bufferViews.Add($"{{\"buffer\":0,\"byteOffset\":{offset * 4},\"byteLength\":{values.Length * 4}}}");
            _accessors.Add(
                $"{{\"bufferView\":{_bufferViews.Count - 1},\"componentType\":5126,\"count\":{values.Length / components},\"type\":\"{type}\"}}");
            return _accessors.Count - 1;
        }

        public string Build(string animationsJson, string extensionJson)
        {
            var bytes = new byte[_floats.Count * 4];
            for (var i = 0; i < _floats.Count; i++)
            {
                BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(i * 4), _floats[i]);
            }

            var viewList = string.Join(", ", _bufferViews);
            var accessorList = string.Join(", ", _accessors);
            var payload = Convert.ToBase64String(bytes);

            return $$$"""
            {
              "asset": {"version": "2.0"},
              "buffers": [{"byteLength": {{{bytes.Length}}}, "uri": "data:application/octet-stream;base64,{{{payload}}}"}],
              "bufferViews": [{{{viewList}}}],
              "accessors": [{{{accessorList}}}],
              "animations": [{{{animationsJson}}}],
              "extensions": {"VRMC_vrm_animation": {{{extensionJson}}}}
            }
            """;
        }
    }

    /// <summary>GLB container with a single JSON chunk (the test buffers are data URIs).</summary>
    private static byte[] BuildGlb(string json)
    {
        var jsonBytes = Encoding.UTF8.GetBytes(json);
        var padded = (jsonBytes.Length + 3) & ~3;
        var total = 12 + 8 + padded;
        var buffer = new byte[total];
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(0), 0x46546C67);
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(4), 2);
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(8), (uint)total);
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(12), (uint)padded);
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(16), 0x4E4F534A);
        jsonBytes.CopyTo(buffer.AsSpan(20));
        for (var i = jsonBytes.Length; i < padded; i++)
        {
            buffer[20 + i] = (byte)' ';
        }

        return buffer;
    }

    // ---------- AN-01 ----------

    private static void Test_Parse()
    {
        var b = new GltfBuilder();
        var times = Times01(b);
        var hipsPos = b.Add(3, 0f, 0f, 0f, 0f, 1f, 0f);
        var headRot = b.Add(4, 0f, 0f, 0f, 1f, 0f, 0.70710678f, 0f, 0.70710678f);
        var armScale = b.Add(3, 1f, 1f, 1f, 2f, 2f, 2f);
        var happyWeight = b.Add(3, 0f, 0f, 0f, 1f, 0f, 0f);
        var lookRot = b.Add(4, 0f, 0f, 0f, 1f, 0f, 0f, 0.38268343f, 0.92387953f);

        var animation = $$$"""
        {
          "name": "VRMA",
          "samplers": [
            {"input": {{{times}}}, "output": {{{hipsPos}}}, "interpolation": "LINEAR"},
            {"input": {{{times}}}, "output": {{{headRot}}}, "interpolation": "LINEAR"},
            {"input": {{{times}}}, "output": {{{armScale}}}, "interpolation": "LINEAR"},
            {"input": {{{times}}}, "output": {{{happyWeight}}}, "interpolation": "LINEAR"},
            {"input": {{{times}}}, "output": {{{lookRot}}}, "interpolation": "LINEAR"}
          ],
          "channels": [
            {"sampler": 0, "target": {"node": 0, "path": "translation"}},
            {"sampler": 1, "target": {"node": 1, "path": "rotation"}},
            {"sampler": 2, "target": {"node": 2, "path": "scale"}},
            {"sampler": 3, "target": {"node": 3, "path": "translation"}},
            {"sampler": 4, "target": {"node": 6, "path": "rotation"}}
          ]
        }
        """;

        var extension = """
        {
          "specVersion": "1.0",
          "humanoid": {"humanBones": {"hips": {"node": 0}, "head": {"node": 1}, "leftUpperArm": {"node": 2}}},
          "expressions": {
            "preset": {"happy": {"node": 3}, "blinkLeft": {"node": 4}},
            "custom": {"wink": {"node": 5}}
          },
          "lookAt": {"node": 6, "offsetFromHeadBone": [0, 0.06, 0]}
        }
        """;

        var json = b.Build(animation, extension);
        var doc = VrmaReader.ReadFromJson(json);

        Check(doc.SpecVersion == "1.0", "specVersion");
        Check(doc.HumanBones.Count == 3 && doc.HumanBones["hips"] == 0 && doc.HumanBones["head"] == 1
              && doc.HumanBones["leftUpperArm"] == 2, "humanoid humanBones");
        Check(VrmaHumanoidBones.All.Count == 53 && VrmaHumanoidBones.Contains("hips") && !VrmaHumanoidBones.Contains("leftEye"),
            "VRMA bone vocabulary (53 bones, no eye bones)");

        Check(doc.Expressions.Count == 3, $"expression bindings: {doc.Expressions.Count}");
        Check(doc.Expressions[0].Key == "happy" && doc.Expressions[0].Preset == VrmExpressionPreset.Happy
              && doc.Expressions[0].Node == 3 && doc.Expressions[0].PropertyName == "preset_happy"
              && !doc.Expressions[0].IsCustom, "happy binding");
        Check(doc.Expressions[1].Key == "blinkLeft" && doc.Expressions[1].Preset == VrmExpressionPreset.BlinkLeft
              && doc.Expressions[1].Node == 4 && doc.Expressions[1].PropertyName == "preset_blinkleft", "blinkLeft binding");
        Check(doc.Expressions[2].Key == "wink" && doc.Expressions[2].Preset == VrmExpressionPreset.Custom
              && doc.Expressions[2].Node == 5 && doc.Expressions[2].PropertyName == "custom_00"
              && doc.Expressions[2].IsCustom, "custom binding");

        Check(doc.LookAt is not null && doc.LookAt.Node == 6, "lookAt node");
        Check(doc.LookAt!.OffsetFromHeadBone == new Vector3(0f, 0.06f, 0f), "lookAt offsetFromHeadBone");

        Check(doc.Animations.Count == 1, "one animation");
        var anim = doc.Animations[0];
        Check(anim.Name == "VRMA" && anim.Channels.Count == 5, "animation name / channel count");
        Check(anim.Channels[0].Node == 0 && anim.Channels[0].Path == VrmaChannelPath.Translation
              && anim.Channels[0].Sampler.KeyCount == 2 && anim.Channels[0].Sampler.Components == 3
              && anim.Channels[0].Sampler.Interpolation == VrmaInterpolation.Linear, "translation channel");
        Check(anim.Channels[4].Node == 6 && anim.Channels[4].Path == VrmaChannelPath.Rotation
              && anim.Channels[4].Sampler.Components == 4, "lookAt rotation channel");
        Check(anim.Duration == 1.0, $"duration: {anim.Duration}");

        var clip = new VrmaClip(doc);
        Check(clip.Duration == 1.0 && clip.Name == "VRMA" && clip.Expressions.Count == 3, "clip metadata");

        // The extension object can be parsed on its own (no accessors / animations involved).
        using (var extensionDocument = System.Text.Json.JsonDocument.Parse(extension))
        {
            var extensionOnly = VrmaReader.ReadExtension(extensionDocument.RootElement);
            Check(extensionOnly.HumanBones.Count == 3 && extensionOnly.Expressions.Count == 3
                  && extensionOnly.Animations.Count == 0 && extensionOnly.LookAt is not null, "extension-only parse");
        }

        // The same document through the GLB container path.
        var fromGlb = VrmaReader.ReadFromGlb(BuildGlb(json));
        Check(fromGlb.Animations.Count == 1 && fromGlb.Animations[0].Channels.Count == 5
              && fromGlb.HumanBones["head"] == 1 && fromGlb.Expressions.Count == 3, "GLB path");

        // A glTF without the extension is rejected.
        var threw = false;
        try
        {
            VrmaReader.ReadFromJson("""{"asset": {"version": "2.0"}}""");
        }
        catch (InvalidDataException)
        {
            threw = true;
        }

        Check(threw, "missing VRMC_vrm_animation throws");
    }

    // ---------- AN-02 ----------

    private static void Test_Linear()
    {
        var b = new GltfBuilder();
        var times = Times01(b);
        var pos = b.Add(3, 0f, 0f, 0f, 2f, 0f, 0f);
        var rot = b.Add(4, 0f, 0f, 0f, 1f, 0f, 0.70710678f, 0f, 0.70710678f); // identity → +90° about Y
        var scale = b.Add(3, 1f, 1f, 1f, 2f, 2f, 2f);

        var animation = $$$"""
        {
          "samplers": [
            {"input": {{{times}}}, "output": {{{pos}}}, "interpolation": "LINEAR"},
            {"input": {{{times}}}, "output": {{{rot}}}},
            {"input": {{{times}}}, "output": {{{scale}}}, "interpolation": "LINEAR"}
          ],
          "channels": [
            {"sampler": 0, "target": {"node": 0, "path": "translation"}},
            {"sampler": 1, "target": {"node": 0, "path": "rotation"}},
            {"sampler": 2, "target": {"node": 0, "path": "scale"}}
          ]
        }
        """;

        var clip = new VrmaClip(VrmaReader.ReadFromJson(b.Build(animation, """{"specVersion": "1.0"}""")));
        Check(clip.Duration == 1.0, "duration");
        Check(clip.HumanBones.Count == 0 && clip.Expressions.Count == 0, "minimal extension is accepted");

        var start = clip.Sample(0.0);
        NearVec(start.Nodes[0].Translation!.Value, Vector3.Zero, "t=0 translation");
        NearQuat(start.Nodes[0].Rotation!.Value, Quaternion.Identity, "t=0 rotation");
        NearVec(start.Nodes[0].Scale!.Value, Vector3.One, "t=0 scale");

        var quarter = clip.Sample(0.25);
        NearVec(quarter.Nodes[0].Translation!.Value, new Vector3(0.5f, 0f, 0f), "t=0.25 translation (lerp)");
        NearQuat(quarter.Nodes[0].Rotation!.Value, Yaw(22.5f), "t=0.25 rotation (slerp quarter)");
        NearVec(quarter.Nodes[0].Scale!.Value, new Vector3(1.25f, 1.25f, 1.25f), "t=0.25 scale (lerp)");

        var half = clip.Sample(0.5);
        NearVec(half.Nodes[0].Translation!.Value, new Vector3(1f, 0f, 0f), "t=0.5 translation");
        NearQuat(half.Nodes[0].Rotation!.Value, Yaw(45f), "t=0.5 rotation");

        // glTF rotation slerp must take the shortest arc: a negated target is the same rotation.
        var negated = new VrmaSampler(
            VrmaInterpolation.Linear,
            new[] { 0f, 1f },
            new[] { 0f, 0f, 0f, 1f, 0f, -0.70710678f, 0f, -0.70710678f },
            4);
        NearQuat(negated.SampleRotation(0.5), Yaw(45f), "shortest-arc slerp");
    }

    // ---------- AN-03 ----------

    private static void Test_Step()
    {
        var step = new VrmaSampler(
            VrmaInterpolation.Step,
            new[] { 0f, 0.5f, 1f },
            new[] { 10f, 0f, 0f, 20f, 0f, 0f, 30f, 0f, 0f },
            3);

        Near(step.SampleVector3(0.0).X, 10f, "step t=0");
        Near(step.SampleVector3(0.49).X, 10f, "step t=0.49");
        Near(step.SampleVector3(0.5).X, 20f, "step t=0.5 (next key)");
        Near(step.SampleVector3(0.999).X, 20f, "step t=0.999");
        Near(step.SampleVector3(1.0).X, 30f, "step t=1");
        Near(step.SampleVector3(5.0).X, 30f, "step past the end");

        var stepRot = new VrmaSampler(
            VrmaInterpolation.Step,
            new[] { 0f, 1f },
            new[] { 0f, 0f, 0f, 1f, 0f, 0.70710678f, 0f, 0.70710678f },
            4);
        NearQuat(stepRot.SampleRotation(0.9), Quaternion.Identity, "step rotation holds key 0");
        NearQuat(stepRot.SampleRotation(1.0), Yaw(90f), "step rotation at the last key");
    }

    // ---------- AN-04 ----------

    private static void Test_CubicSpline()
    {
        // Two keys at t=0 / t=2: p0 = 0, p1 = 1 on x, zero tangents → Hermite, not a linear ramp.
        var flat = new VrmaSampler(
            VrmaInterpolation.CubicSpline,
            new[] { 0f, 2f },
            new[]
            {
                0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, // key 0: in-tangent, value, out-tangent
                0f, 0f, 0f, 1f, 0f, 0f, 0f, 0f, 0f, // key 1
            },
            3);

        Near(flat.SampleVector3(0.0).X, 0f, "cubic t=0");
        Near(flat.SampleVector3(0.5).X, 0.15625f, "cubic s=0.25 → 3s²−2s³");
        Near(flat.SampleVector3(1.0).X, 0.5f, "cubic s=0.5");
        Near(flat.SampleVector3(1.5).X, 0.84375f, "cubic s=0.75");
        Near(flat.SampleVector3(2.0).X, 1f, "cubic t=2 (last key)");
        Check(MathF.Abs(flat.SampleVector3(0.5).X - 0.25f) > 0.05f, "cubic differs from a linear ramp");

        // Out-tangent m0 = 4 stretches the curve: h10(s) · dt · m0 with dt = 2.
        var tangent = new VrmaSampler(
            VrmaInterpolation.CubicSpline,
            new[] { 0f, 2f },
            new[]
            {
                0f, 0f, 0f, 0f, 0f, 0f, 4f, 0f, 0f,
                0f, 0f, 0f, 1f, 0f, 0f, 0f, 0f, 0f,
            },
            3);
        Near(tangent.SampleVector3(0.5).X, 1.28125f, "cubic out-tangent m0=4 at s=0.25");

        // CUBICSPLINE rotations are normalised after interpolation.
        var rot = new VrmaSampler(
            VrmaInterpolation.CubicSpline,
            new[] { 0f, 1f },
            new[]
            {
                0f, 0f, 0f, 0f, 0f, 0f, 0f, 1f, 0f, 0f, 0f, 0f,
                0f, 0f, 0f, 0f, 0f, 0.70710678f, 0f, 0.70710678f, 0f, 0f, 0f, 0f,
            },
            4);
        var q = rot.SampleRotation(0.25);
        Near(q.Length(), 1f, "cubic rotation is normalised", 1e-5f);
        Near(q.Y / q.W, 0.15625f * 0.70710678f / (0.84375f + 0.15625f * 0.70710678f), "cubic rotation direction", 1e-4f);
    }

    // ---------- AN-05 ----------

    private static void Test_ExpressionWeights()
    {
        var b = new GltfBuilder();
        var times = Times01(b);
        var happy = b.Add(3, 0f, 0f, 0f, 1f, 0f, 0f);
        var blinkLeft = b.Add(3, 0.25f, 0f, 0f, 0.25f, 0f, 0f);
        var smirk = b.Add(3, 0f, 0f, 0f, 0.5f, 0f, 0f);
        var hips = b.Add(3, 0f, 0f, 0f, 0f, 0.5f, 0f);

        var animation = $$$"""
        {
          "samplers": [
            {"input": {{{times}}}, "output": {{{happy}}}},
            {"input": {{{times}}}, "output": {{{blinkLeft}}}},
            {"input": {{{times}}}, "output": {{{smirk}}}},
            {"input": {{{times}}}, "output": {{{hips}}}}
          ],
          "channels": [
            {"sampler": 0, "target": {"node": 3, "path": "translation"}},
            {"sampler": 1, "target": {"node": 4, "path": "translation"}},
            {"sampler": 2, "target": {"node": 5, "path": "translation"}},
            {"sampler": 3, "target": {"node": 0, "path": "translation"}}
          ]
        }
        """;

        var extension = """
        {
          "specVersion": "1.0",
          "humanoid": {"humanBones": {"hips": {"node": 0}, "head": {"node": 1}}},
          "expressions": {
            "preset": {"happy": {"node": 3}, "blinkLeft": {"node": 4}},
            "custom": {"wink": {"node": 6}, "smirk": {"node": 5}}
          }
        }
        """;

        var doc = VrmaReader.ReadFromJson(b.Build(animation, extension));

        // Custom entries are numbered after sorting by node: smirk(5) → custom_00, wink(6) → custom_01.
        Check(doc.Expressions.Count == 4, $"bindings: {doc.Expressions.Count}");
        Check(doc.Expressions[2].Key == "smirk" && doc.Expressions[2].PropertyName == "custom_00", "smirk is custom_00");
        Check(doc.Expressions[3].Key == "wink" && doc.Expressions[3].PropertyName == "custom_01", "wink is custom_01");

        var clip = new VrmaClip(doc);
        var pose = clip.Sample(0.5);
        Check(pose.ExpressionWeights.Count == 3, $"weights: {pose.ExpressionWeights.Count}");
        Near(pose.ExpressionWeights["happy"], 0.5f, "happy weight at 0.5");
        Near(pose.ExpressionWeights["blinkLeft"], 0.25f, "blinkLeft weight (constant)");
        Near(pose.ExpressionWeights["smirk"], 0.25f, "smirk weight at 0.5");
        Check(!pose.ExpressionWeights.ContainsKey("wink"), "wink has no channel → no track");

        // Expression channels are consumed by the expression track (the importer removes node + channel).
        Check(!pose.Nodes.ContainsKey(3) && !pose.Nodes.ContainsKey(4) && !pose.Nodes.ContainsKey(5),
            "expression nodes are not node tracks");
        Check(pose.Nodes.ContainsKey(0), "the hips channel stays a node track");
        Near(pose.Nodes[0].Translation!.Value.Y, 0.25f, "hips translation at 0.5");

        // ExpressionMap: key → live weight getter (Vrm10AnimationInstance.ExpressionMap analogue).
        var timeline = new VrmaTimeline(clip);
        var map = timeline.ExpressionMap;
        Check(map.Count == 3, "expression map size");

        var happyKey = VrmaExpressionKey.FromName("happy");
        Check(happyKey.Preset == VrmExpressionPreset.Happy && happyKey.Name == "happy" && !happyKey.IsCustom, "preset key");
        Check(map.ContainsKey(happyKey), "expression map has happy");
        timeline.Seek(0.25);
        Near(map[happyKey](), 0.25f, "live happy weight at 0.25");
        timeline.Seek(1.0);
        Near(map[happyKey](), 1f, "live happy weight at 1.0");

        timeline.Seek(0.5);
        var smirkKey = VrmaExpressionKey.FromName("smirk");
        Check(smirkKey.Preset == VrmExpressionPreset.Custom && smirkKey.IsCustom && smirkKey.ToString() == "smirk", "custom key");
        Near(map[smirkKey](), 0.25f, "live smirk weight at 0.5");
        Check(map.ContainsKey(VrmaExpressionKey.FromName("blinkLeft")), "expression map has blinkLeft");
        Check(VrmaExpressionKey.FromName("blinkLeft").Preset == VrmExpressionPreset.BlinkLeft, "blinkLeft preset");
    }

    // ---------- AN-06 ----------

    /// <summary>One LINEAR translation channel on node 0: (0,0,0) → (0,1,0) over one second.</summary>
    private static VrmaClip BuildSimpleClip()
    {
        var b = new GltfBuilder();
        var times = Times01(b);
        var pos = b.Add(3, 0f, 0f, 0f, 0f, 1f, 0f);
        var animation = $$$"""
        {
          "samplers": [{"input": {{{times}}}, "output": {{{pos}}}, "interpolation": "LINEAR"}],
          "channels": [{"sampler": 0, "target": {"node": 0, "path": "translation"}}]
        }
        """;
        return new VrmaClip(VrmaReader.ReadFromJson(b.Build(animation, """{"specVersion": "1.0"}""")));
    }

    private static void Test_Timeline()
    {
        var clip = BuildSimpleClip();
        var timeline = new VrmaTimeline(clip);

        Check(timeline.Time == 0.0 && !timeline.IsPlaying && !timeline.HasEnded, "initial state");
        timeline.Advance(0.5);
        Check(timeline.Time == 0.0, "advance while paused is a no-op");

        timeline.Play();
        var pose = timeline.Advance(0.25);
        Check(timeline.IsPlaying, "playing after Play");
        Near(pose.Time, 0.25, "pose time after first advance");
        Near(pose.Nodes[0].Translation!.Value.Y, 0.25f, "pose at 0.25");
        timeline.Advance(0.25);
        Near(timeline.Time, 0.5, "time after two steps");
        Near(timeline.Sample().Nodes[0].Translation!.Value.Y, 0.5f, "pose at 0.5");
        Near(timeline.CurrentPose.Nodes[0].Translation!.Value.Y, 0.5f, "CurrentPose at 0.5");

        timeline.Seek(0.75);
        Near(timeline.Time, 0.75, "seek");
        Near(timeline.Sample().Nodes[0].Translation!.Value.Y, 0.75f, "pose after seek");

        timeline.Speed = 2.0;
        timeline.Advance(0.1);
        Near(timeline.Time, 0.95, "speed scales Advance");
        timeline.Speed = 1.0;

        // Determinism: k advances by dt land on the same time/pose as one seek to Σdt (looping).
        var stepped = new VrmaTimeline(clip, loop: true);
        stepped.Play();
        for (var i = 0; i < 4; i++)
        {
            stepped.Advance(0.3);
        }

        var sought = new VrmaTimeline(clip, loop: true);
        sought.Seek(1.2);
        Near(stepped.Time, sought.Time, "looped playhead matches seek", 1e-9);
        Near(stepped.Time, 0.2, "1.2 s wraps into a 1 s clip");
        Near(stepped.Sample().Nodes[0].Translation!.Value.Y, sought.Sample().Nodes[0].Translation!.Value.Y,
            "looped pose matches seek", 1e-6f);

        // Non-looping playback clamps at the end and stays there.
        var once = new VrmaTimeline(clip);
        once.Play();
        once.Advance(2.0);
        Check(once.Time == clip.Duration && once.HasEnded, "clamped at the end");
        Near(once.Sample().Nodes[0].Translation!.Value.Y, 1f, "end pose");
        once.Advance(1.0);
        Check(once.Time == clip.Duration, "stays at the end while playing");
        once.Pause();
        once.Advance(0.5);
        Check(once.Time == clip.Duration, "paused at the end");
        once.Seek(-1.0);
        Check(once.Time == 0.0, "seek clamps below zero");

        once.Play();
        once.Stop();
        Check(once.Time == 0.0 && !once.IsPlaying, "Stop rewinds and pauses");

        // Negative seek wraps when looping.
        var looped = new VrmaTimeline(clip, loop: true);
        looped.Seek(-0.25);
        Near(looped.Time, 0.75, "negative seek wraps", 1e-12);
    }

    // ---------- AN-07 ----------

    private static void Test_TimeEdges()
    {
        var clip = BuildSimpleClip();

        Near(clip.Sample(-3.0).Nodes[0].Translation!.Value.Y, 0f, "before the start → first key");
        Near(clip.Sample(0.0).Nodes[0].Translation!.Value.Y, 0f, "at the start");
        Near(clip.Sample(1.0).Nodes[0].Translation!.Value.Y, 1f, "at the end");
        Near(clip.Sample(99.0).Nodes[0].Translation!.Value.Y, 1f, "after the end → last key");
        Check(clip.Sample(-3.0).Time == 0.0 && clip.Sample(99.0).Time == 1.0, "sampled time is clamped");

        Near(clip.SampleLoop(0.25).Nodes[0].Translation!.Value.Y, 0.25f, "SampleLoop in range");
        Near(clip.SampleLoop(1.25).Nodes[0].Translation!.Value.Y, 0.25f, "SampleLoop wraps forward");
        Near(clip.SampleLoop(-0.25).Nodes[0].Translation!.Value.Y, 0.75f, "SampleLoop wraps backward");

        var single = new VrmaSampler(VrmaInterpolation.Linear, new[] { 0.5f }, new[] { 7f, 8f, 9f }, 3);
        NearVec(single.SampleVector3(-10.0), new Vector3(7f, 8f, 9f), "single key before");
        NearVec(single.SampleVector3(0.5), new Vector3(7f, 8f, 9f), "single key at");
        NearVec(single.SampleVector3(10.0), new Vector3(7f, 8f, 9f), "single key after");
        Near(single.Duration, 0.5, "single key duration");

        // A clip without any animation is a valid, empty, zero-length clip.
        var empty = new VrmaClip(VrmaReader.ReadFromJson("""
            {"asset": {"version": "2.0"}, "extensions": {"VRMC_vrm_animation": {"specVersion": "1.0"}}}
            """));
        Check(empty.Duration == 0.0 && empty.Sample(5.0).Nodes.Count == 0 && empty.Sample(5.0).ExpressionWeights.Count == 0,
            "empty clip");
    }

    // ---------- AN-08 ----------

    private static void Test_ApplyToSkeleton()
    {
        var b = new GltfBuilder();
        var times = Times01(b);
        var hipsPos = b.Add(3, 0f, 0f, 0f, 0f, 1f, 0f);
        var headRot = b.Add(4, 0f, 0f, 0f, 1f, 0f, 0.70710678f, 0f, 0.70710678f);
        var animation = $$$"""
        {
          "samplers": [
            {"input": {{{times}}}, "output": {{{hipsPos}}}},
            {"input": {{{times}}}, "output": {{{headRot}}}}
          ],
          "channels": [
            {"sampler": 0, "target": {"node": 0, "path": "translation"}},
            {"sampler": 1, "target": {"node": 1, "path": "rotation"}}
          ]
        }
        """;
        var extension = """
        {"specVersion": "1.0", "humanoid": {"humanBones": {"hips": {"node": 0}, "head": {"node": 1}}}, "lookAt": {"node": 1, "offsetFromHeadBone": [0, 0.06, 0]}}
        """;

        var clip = new VrmaClip(VrmaReader.ReadFromJson(b.Build(animation, extension)));
        var skeleton = new Skeleton(new[]
        {
            new SkeletonNode(), // 0: hips
            new SkeletonNode { ParentIndex = 0, LocalPosition = new Vector3(0f, 1f, 0f) }, // 1: head
        });

        var pose = clip.Sample(0.5);
        Check(pose.TryGetBone("hips", out var hipsPose) && hipsPose.Translation.HasValue, "hips resolves through the humanoid map");
        NearVec(hipsPose.Translation!.Value, new Vector3(0f, 0.5f, 0f), "hips local translation");
        Check(pose.TryGetBone("head", out var headPose) && headPose.Rotation.HasValue, "head resolves (rotation channel)");
        Check(!pose.TryGetBone("leftFoot", out _), "unknown bone");
        Check(pose.LookAt.HasValue, "lookAt sample present");
        var lookAt = pose.LookAt.GetValueOrDefault();
        Check(lookAt.Node == 1 && lookAt.OffsetFromHeadBone == new Vector3(0f, 0.06f, 0f), "lookAt node + offsetFromHeadBone");
        Check(lookAt.Rotation.HasValue, "lookAt rotation was sampled from the node channel");
        NearQuat(lookAt.Rotation.GetValueOrDefault(), Yaw(45f), "lookAt node rotation (node 1 channel)");

        pose.ApplyTo(skeleton);
        NearVec(skeleton.GetWorldPosition(0), new Vector3(0f, 0.5f, 0f), "hips world position");
        NearVec(skeleton.GetWorldPosition(1), new Vector3(0f, 1.5f, 0f), "head world position");
        NearQuat(skeleton.GetWorldRotation(1), Yaw(45f), "head world rotation");
        NearVec(skeleton.Node(1).LocalPosition, new Vector3(0f, 1f, 0f), "a channel-free property keeps the rest local position");

        // Applying a later time updates the world cache (MarkDirty) and replaces the local values.
        clip.Sample(1.0).ApplyTo(skeleton);
        NearVec(skeleton.GetWorldPosition(0), new Vector3(0f, 1f, 0f), "hips world position at the end");
        NearVec(skeleton.GetWorldPosition(1), new Vector3(0f, 2f, 0f), "head world position at the end");
        NearQuat(skeleton.GetWorldRotation(1), Yaw(90f), "head world rotation at the end");
    }
}

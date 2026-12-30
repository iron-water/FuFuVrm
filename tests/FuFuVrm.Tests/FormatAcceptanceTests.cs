using System.Numerics;
using FuFuVrm;

/// <summary>
/// Blueprint A2 (VRM translation semantics) and A1 (inspection/acceptance regressions) checks for
/// the formal library. No third-party dependencies; no reference to VrmCleanRoom.
/// </summary>
internal static class FormatAcceptanceTests
{
    private const float Eps = 1e-4f;

    public static void Run()
    {
        L4_VrmaExpressionVersusPlainGltf();
        VrmaHumanoidRetargetAndNoNakedIndex();
        VrmaLookAtDirectionAndOverride();
        ExpressionOverridesAndBinaryQuantization();
        NodeConstraintsParsingAndSolve();
        Vrm0NormalizationAndBindingDiagnostics();
        PlainGltfWeightsChannel();
        RealCharacterControllerStepPath();
        NonFiniteInputsRejected();
        Console.WriteLine("  FormatAcceptanceTests: A2 semantics + A1 diagnostics passed.");
    }

    // ---------- helpers ----------

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void Near(float actual, float expected, float tolerance, string label)
    {
        if (!float.IsFinite(actual) || MathF.Abs(actual - expected) > tolerance)
            throw new InvalidOperationException($"{label}: expected {expected} ± {tolerance}, actual {actual}");
    }

    private static void NearVec(Vector3 actual, Vector3 expected, float tolerance, string label)
    {
        if (Vector3.Distance(actual, expected) > tolerance)
            throw new InvalidOperationException($"{label}: expected {expected} ± {tolerance}, actual {actual}");
    }

    private static void NearQuat(Quaternion actual, Quaternion expected, string label, float tolerance = 1e-4f)
    {
        var dot = MathF.Abs(Quaternion.Dot(VrmMath.SafeNormalize(actual), VrmMath.SafeNormalize(expected)));
        if (!float.IsFinite(dot) || 1f - dot > tolerance)
            throw new InvalidOperationException($"{label}: expected {expected}, actual {actual} (1-|dot|={1f - dot})");
    }

    private static bool HasCode(IEnumerable<VrmDiagnostic> diagnostics, string code) =>
        diagnostics.Any(d => string.Equals(d.Code, code, StringComparison.Ordinal));

    private static void WriteFloats(MemoryStream stream, params float[] values)
    {
        Span<byte> buffer = stackalloc byte[4];
        foreach (var value in values)
        {
            System.Buffers.Binary.BinaryPrimitives.WriteSingleLittleEndian(buffer, value);
            stream.Write(buffer);
        }
    }

    private static VrmDocument MakeDoc(
        IReadOnlyList<VrmNode> nodes,
        IReadOnlyDictionary<HumanoidBone, int>? humanoid = null,
        IReadOnlyDictionary<string, VrmExpression>? expressions = null,
        IReadOnlyList<VrmMesh>? meshes = null,
        IReadOnlyList<VrmNodeConstraint>? constraints = null,
        VrmLookAtSpec? lookAt = null,
        VrmSpecVersion spec = VrmSpecVersion.Vrm1)
    {
        return new VrmDocument
        {
            Metadata = new VrmMetadata("Test", "1.0", "Test", "MIT", spec),
            Nodes = nodes,
            RootNodeIndices = [0],
            Meshes = meshes ?? [],
            Skins = [],
            Materials = [],
            Textures = [],
            HumanoidBones = humanoid ?? new Dictionary<HumanoidBone, int>(),
            Expressions = expressions ?? new Dictionary<string, VrmExpression>(StringComparer.OrdinalIgnoreCase),
            Colliders = [],
            SpringBoneChains = [],
            NodeConstraints = constraints ?? [],
            LookAt = lookAt ?? new VrmLookAtSpec()
        };
    }

    private static VrmMesh MakeMorphMesh(int morphCount)
    {
        var targets = new List<VrmMorphTarget>();
        for (var i = 0; i < morphCount; i++)
            targets.Add(new VrmMorphTarget { Name = $"target_{i}" });

        var primitive = new VrmPrimitive
        {
            Positions = [Vector3.Zero, Vector3.UnitX, Vector3.UnitY],
            Normals = [Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitZ],
            TexCoords = [Vector2.Zero, Vector2.Zero, Vector2.Zero],
            JointIndices = [0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0],
            JointWeights = [Vector4.One, Vector4.One, Vector4.One],
            Indices = [0, 1, 2],
            MorphTargets = targets
        };
        return new VrmMesh
        {
            Name = "Face",
            Primitives = [primitive],
            DefaultMorphWeights = new float[morphCount]
        };
    }

    // ---------- A2: L4 VRMA expression vs plain glTF control ----------

    private static VrmAnimationClip BuildL4Clip(bool vrma, string expressionName = "happy", float endValue = 1f)
    {
        using var stream = new MemoryStream();
        WriteFloats(stream, 0f, 1f);
        WriteFloats(stream, 0f, 0f, 0f, endValue, 0f, 0f);

        var extension = vrma
            ? "\"extensionsUsed\": [\"VRMC_vrm_animation\"],\n"
              + "\"extensions\": {\"VRMC_vrm_animation\": {\n"
              + "  \"specVersion\": \"1.0\",\n"
              + "  \"expressions\": {\"preset\": {\"" + expressionName + "\": {\"node\": 0}}}\n"
              + "}},\n"
            : string.Empty;

        var json = """
            {
              "asset": {"version":"2.0"},
              __EXT__
              "scene":0, "scenes":[{"nodes":[0]}], "nodes":[{"name":"Source"}],
              "buffers":[{"byteLength":32}],
              "bufferViews":[{"buffer":0,"byteLength":8},{"buffer":0,"byteOffset":8,"byteLength":24}],
              "accessors":[{"bufferView":0,"componentType":5126,"count":2,"type":"SCALAR","min":[0],"max":[1]},
                           {"bufferView":1,"componentType":5126,"count":2,"type":"VEC3"}],
              "animations":[{"samplers":[{"input":0,"output":1,"interpolation":"LINEAR"}],
                             "channels":[{"sampler":0,"target":{"node":0,"path":"translation"}}]}]
            }
            """.Replace("__EXT__", extension);
        return VrmLoader.LoadAnimationsFromBytes(GlbContainer.Write(json, stream.ToArray())).Single();
    }

    private static void L4_VrmaExpressionVersusPlainGltf()
    {
        var target = ProceduralAvatarBuilder.CreateCyberIdolTestAvatar();
        var root = target.RootNodeIndices[0];

        // Control: ordinary glTF keeps bare node-index translation (0 -> 1 over 1s).
        var plain = BuildL4Clip(vrma: false);
        Check(!plain.IsVrma, "Plain glTF clip must not be flagged as VRMA.");
        var plainPose = new AvatarPose(target);
        AnimationSampler.SampleInto(plainPose, plain, 0.5f, loop: false);
        Near(plainPose.LocalTranslations[root].X, 0.5f, Eps, "plain glTF control root X");
        Near(plainPose.GetExpressionWeight("happy"), 0f, Eps, "plain glTF control must not touch expressions");

        // L4 experiment: translation.x on the expression node is the happy weight, not a root offset.
        var vrma = BuildL4Clip(vrma: true);
        Check(vrma.IsVrma, "VRMA clip must be flagged IsVrma.");
        var channel = vrma.Channels.Single();
        Check(channel.Kind == VrmAnimationChannelKind.Expression && channel.ExpressionName == "happy",
            $"Expected semantic expression channel, got {channel.Kind}/{channel.ExpressionName}");
        var pose = new AvatarPose(target);
        var diagnostics = new List<VrmDiagnostic>();
        AnimationSampler.SampleInto(pose, vrma, 0.5f, loop: false, 1f, diagnostics);
        Check(diagnostics.Count == 0, $"Unexpected diagnostics: {string.Join("; ", diagnostics.Select(d => d.Code))}");
        Near(pose.GetExpressionWeight("happy"), 0.5f, Eps, "L4 happy weight at 0.5s");
        Near(pose.GetResolvedExpressionWeight("happy"), 0.5f, Eps, "L4 resolved happy weight at 0.5s");
        Near(pose.LocalTranslations[root].X, 0f, Eps, "L4 root X must stay 0");
        pose.ResolveMorphWeights();
        Near(pose.GetResolvedMorphWeights(0)[3], 0.5f, 1e-3f, "L4 happy morph target weight");

        // Out-of-range translation.x is clamped to [0,1].
        var clampedClip = BuildL4Clip(vrma: true, endValue: 2.5f);
        var clampedPose = new AvatarPose(target);
        AnimationSampler.SampleInto(clampedPose, clampedClip, 1.0f, loop: false);
        Near(clampedPose.GetExpressionWeight("happy"), 1f, Eps, "VRMA expression weight clamp");

        // Expression weight channels honour STEP / CUBICSPLINE sampling (component-wise x).
        var stepClip = new VrmAnimationClip
        {
            Name = "step-expression",
            Duration = 1f,
            Channels =
            [
                new VrmAnimationChannel
                {
                    Kind = VrmAnimationChannelKind.Expression,
                    ExpressionName = "happy",
                    Path = VrmAnimationPath.Translation,
                    Interpolation = VrmAnimationInterpolation.Step,
                    InputTimes = [0f, 0.5f, 1f],
                    OutputValues = [0f, 0f, 0f, 0.2f, 0f, 0f, 1f, 0f, 0f],
                    ComponentStride = 3
                }
            ]
        };
        var stepPose = new AvatarPose(target);
        AnimationSampler.SampleInto(stepPose, stepClip, 0.75f, loop: false);
        Near(stepPose.GetExpressionWeight("happy"), 0.2f, Eps, "STEP expression weight holds previous key");

        var cubicClip = new VrmAnimationClip
        {
            Name = "cubic-expression",
            Duration = 2f,
            Channels =
            [
                new VrmAnimationChannel
                {
                    Kind = VrmAnimationChannelKind.Expression,
                    ExpressionName = "happy",
                    Path = VrmAnimationPath.Translation,
                    Interpolation = VrmAnimationInterpolation.CubicSpline,
                    InputTimes = [0f, 2f],
                    OutputValues =
                    [
                        0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f,
                        0f, 0f, 0f, 1f, 0f, 0f, 0f, 0f, 0f
                    ],
                    ComponentStride = 3
                }
            ]
        };
        var cubicPose = new AvatarPose(target);
        AnimationSampler.SampleInto(cubicPose, cubicClip, 1.0f, loop: false);
        Near(cubicPose.GetExpressionWeight("happy"), 0.5f, Eps, "CUBICSPLINE expression weight at midpoint");

        // Missing target expression: skip explicitly with a diagnostic, never fall back to node translation.
        var missingClip = BuildL4Clip(vrma: true, expressionName: "sad");
        var missingPose = new AvatarPose(target);
        var missingDiagnostics = new List<VrmDiagnostic>();
        AnimationSampler.SampleInto(missingPose, missingClip, 0.5f, loop: false, 1f, missingDiagnostics);
        Check(HasCode(missingDiagnostics, "unmapped_expression"),
            "Missing target expression must emit unmapped_expression diagnostic.");
        Near(missingPose.GetExpressionWeight("sad"), 0f, Eps, "unmapped expression weight stays 0");
        Near(missingPose.LocalTranslations[root].X, 0f, Eps, "unmapped expression must not translate root");
    }

    // ---------- A2: VRMA humanoid retarget, no naked-index binding ----------

    private static byte[] BuildHumanoidVrmaGlb()
    {
        using var stream = new MemoryStream();
        WriteFloats(stream, 0f, 1f);
        var q = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI * 0.5f);
        WriteFloats(stream, 0f, 0f, 0f, 1f, q.X, q.Y, q.Z, q.W);
        WriteFloats(stream, 0f, 0f, 0f, 1f, 0f, 0f);

        var json = """
            {
              "asset": {"version":"2.0"},
              "scene":0, "scenes":[{"nodes":[0]}],
              "nodes":[{"name":"SourceHips"},{"name":"SourceHead"},{"name":"Prop"}],
              "buffers":[{"byteLength":64}],
              "bufferViews":[
                {"buffer":0,"byteLength":8},
                {"buffer":0,"byteOffset":8,"byteLength":32},
                {"buffer":0,"byteOffset":40,"byteLength":24}
              ],
              "accessors":[
                {"bufferView":0,"componentType":5126,"count":2,"type":"SCALAR","min":[0],"max":[1]},
                {"bufferView":1,"componentType":5126,"count":2,"type":"VEC4"},
                {"bufferView":2,"componentType":5126,"count":2,"type":"VEC3"}
              ],
              "animations":[{
                "name":"Retarget",
                "samplers":[
                  {"input":0,"output":1,"interpolation":"LINEAR"},
                  {"input":0,"output":2,"interpolation":"LINEAR"}
                ],
                "channels":[
                  {"sampler":0,"target":{"node":1,"path":"rotation"}},
                  {"sampler":1,"target":{"node":2,"path":"translation"}}
                ]
              }],
              "extensions":{
                "VRMC_vrm_animation":{
                  "specVersion":"1.0",
                  "humanoid":{"humanBones":{"hips":{"node":0},"head":{"node":1}}}
                }
              }
            }
            """;
        return GlbContainer.Write(json, stream.ToArray());
    }

    private static void VrmaHumanoidRetargetAndNoNakedIndex()
    {
        var glb = BuildHumanoidVrmaGlb();
        var sourceDoc = VrmLoader.LoadFromBytes(glb);
        var clip = sourceDoc.Animations.Single();
        Check(clip.IsVrma, "VRMA humanoid clip IsVrma.");
        Check(clip.Channels.Any(c => c.Kind == VrmAnimationChannelKind.Humanoid && c.TargetHumanoidBone == HumanoidBone.Head),
            "Head channel must be humanoid-bound.");
        Check(clip.Channels.Any(c => c.Kind == VrmAnimationChannelKind.Node && c.TargetNodeIndex == 2),
            "Prop channel stays a raw node channel.");

        var target = ProceduralAvatarBuilder.CreateCyberIdolTestAvatar();
        target.TryGetHumanoidNode(HumanoidBone.Head, out var targetHead);
        target.TryGetHumanoidNode(HumanoidBone.Hips, out var targetHips);
        var hipsRest = target.Nodes[targetHips].LocalRotation;
        Check(targetHips == 1, "Fixture expectation: procedural Hips is node 1 (the VRMA source Head index).");

        var pose = new AvatarPose(target);
        var diagnostics = new List<VrmDiagnostic>();
        AnimationSampler.SampleInto(pose, clip, 1.0f, loop: false, 1f, diagnostics);
        var q = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI * 0.5f);
        NearQuat(pose.LocalRotations[targetHead], q, "VRMA head retargets by humanoid bone");
        NearQuat(pose.LocalRotations[targetHips], hipsRest, "VRMA source index 1 must not rotate target Hips");
        Check(HasCode(diagnostics, "cross_character_node_channel"),
            "Raw VRMA node channel on another character must emit cross_character_node_channel.");

        // Same document: raw node channels remain usable (plain glTF / same-skeleton pose).
        var sourcePose = new AvatarPose(sourceDoc);
        var sameDiagnostics = new List<VrmDiagnostic>();
        AnimationSampler.SampleInto(sourcePose, clip, 1.0f, loop: false, 1f, sameDiagnostics);
        NearVec(sourcePose.LocalTranslations[2], new Vector3(1f, 0f, 0f), Eps, "same-doc raw prop translation");
        Check(!HasCode(sameDiagnostics, "cross_character_node_channel"), "Same-doc raw node channel must be allowed.");

        // Missing humanoid binding on target: skip and diagnose, never fall back to the raw source index
        // even when that index exists on the target skeleton.
        var noHumanoid = MakeDoc(
        [
            new VrmNode { Index = 0, Name = "Root" },
            new VrmNode { Index = 1, Name = "NotHead", ParentIndex = 0 },
            new VrmNode { Index = 2, Name = "NotProp", ParentIndex = 0 }
        ]);
        var noHumanoidPose = new AvatarPose(noHumanoid);
        var noHumanoidDiagnostics = new List<VrmDiagnostic>();
        AnimationSampler.SampleInto(noHumanoidPose, clip, 1.0f, loop: false, 1f, noHumanoidDiagnostics);
        Check(HasCode(noHumanoidDiagnostics, "unmapped_humanoid"),
            "Missing humanoid binding must emit unmapped_humanoid.");
        Check(HasCode(noHumanoidDiagnostics, "cross_character_node_channel"),
            "Missing bone binding must also skip the raw prop channel.");
        NearQuat(noHumanoidPose.LocalRotations[1], Quaternion.Identity, "unmapped humanoid must not fall back to raw node 1");
        NearVec(noHumanoidPose.LocalTranslations[2], Vector3.Zero, 1e-4f, "raw prop channel must not leak into target node 2");
    }

    // ---------- A2: VRMA lookAt direction + expression overrideLookAt ----------

    private static VrmDocument CreateLookAtTarget(bool happyOverrideLookAtBlock)
    {
        var nodes = new List<VrmNode>
        {
            new() { Index = 0, Name = "Root", Children = [1] },
            new() { Index = 1, Name = "Neck", ParentIndex = 0, LocalTranslation = new Vector3(0f, 1.35f, 0f), Children = [2] },
            new() { Index = 2, Name = "Head", ParentIndex = 1, LocalTranslation = new Vector3(0f, 0.1f, 0f), Children = [3, 4] },
            new() { Index = 3, Name = "LeftEye", ParentIndex = 2, LocalTranslation = new Vector3(0.04f, 0.04f, 0.09f) },
            new() { Index = 4, Name = "RightEye", ParentIndex = 2, LocalTranslation = new Vector3(-0.04f, 0.04f, 0.09f) }
        };
        var humanoid = new Dictionary<HumanoidBone, int>
        {
            [HumanoidBone.Neck] = 1,
            [HumanoidBone.Head] = 2,
            [HumanoidBone.LeftEye] = 3,
            [HumanoidBone.RightEye] = 4
        };
        var expressions = new Dictionary<string, VrmExpression>(StringComparer.OrdinalIgnoreCase)
        {
            ["happy"] = new()
            {
                Name = "happy",
                OverrideLookAt = happyOverrideLookAtBlock ? VrmExpressionOverride.Block : VrmExpressionOverride.None
            }
        };
        return MakeDoc(nodes, humanoid, expressions);
    }

    private static VrmAnimationClip BuildLookAtVrma(float yawDegrees, float pitchDegrees, bool withHappyExpression)
    {
        var q = Quaternion.CreateFromAxisAngle(Vector3.UnitY, yawDegrees * VrmMath.DegToRad)
                * Quaternion.CreateFromAxisAngle(Vector3.UnitX, -pitchDegrees * VrmMath.DegToRad);

        using var stream = new MemoryStream();
        WriteFloats(stream, 0f, 1f);
        WriteFloats(stream, 0f, 0f, 0f, 1f, q.X, q.Y, q.Z, q.W);
        if (withHappyExpression)
            WriteFloats(stream, 0f, 0f, 0f, 1f, 0f, 0f);

        var exprExtension = withHappyExpression
            ? """
              ,"expressions":{"preset":{"happy":{"node":1}}}
              """
            : string.Empty;
        var exprView = withHappyExpression
            ? """,{"buffer":0,"byteOffset":40,"byteLength":24}"""
            : string.Empty;
        var exprAccessor = withHappyExpression
            ? """,{"bufferView":2,"componentType":5126,"count":2,"type":"VEC3"}"""
            : string.Empty;
        var exprChannel = withHappyExpression
            ? """,{"sampler":1,"target":{"node":1,"path":"translation"}}"""
            : string.Empty;
        var exprSampler = withHappyExpression
            ? """,{"input":0,"output":2,"interpolation":"LINEAR"}"""
            : string.Empty;
        var bufferLength = withHappyExpression ? 64 : 40;

        var json = """
            {
              "asset":{"version":"2.0"},
              "scene":0,"scenes":[{"nodes":[0]}],
              "nodes":[{"name":"LookAtSource"},{"name":"ExpressionSource"}],
              "buffers":[{"byteLength":__BUFFER_LENGTH__}],
              "bufferViews":[
                {"buffer":0,"byteLength":8},
                {"buffer":0,"byteOffset":8,"byteLength":32}__EXPR_VIEW__
              ],
              "accessors":[
                {"bufferView":0,"componentType":5126,"count":2,"type":"SCALAR","min":[0],"max":[1]},
                {"bufferView":1,"componentType":5126,"count":2,"type":"VEC4"}__EXPR_ACCESSOR__
              ],
              "animations":[{
                "name":"Gaze",
                "samplers":[
                  {"input":0,"output":1,"interpolation":"LINEAR"}__EXPR_SAMPLER__
                ],
                "channels":[
                  {"sampler":0,"target":{"node":0,"path":"rotation"}}__EXPR_CHANNEL__
                ]
              }],
              "extensions":{
                "VRMC_vrm_animation":{
                  "specVersion":"1.0",
                  "lookAt":{"node":0,"offsetFromHeadBone":[0,0.06,0]}__EXPR_EXTENSION__
                }
              }
            }
            """
            .Replace("__BUFFER_LENGTH__", bufferLength.ToString())
            .Replace("__EXPR_VIEW__", exprView)
            .Replace("__EXPR_ACCESSOR__", exprAccessor)
            .Replace("__EXPR_SAMPLER__", exprSampler)
            .Replace("__EXPR_CHANNEL__", exprChannel)
            .Replace("__EXPR_EXTENSION__", exprExtension);
        return VrmLoader.LoadAnimationsFromBytes(GlbContainer.Write(json, stream.ToArray())).Single();
    }

    private static void VrmaLookAtDirectionAndOverride()
    {
        var target = ProceduralAvatarBuilder.CreateCyberIdolTestAvatar();
        target.TryGetHumanoidNode(HumanoidBone.Head, out var headIdx);
        target.TryGetHumanoidNode(HumanoidBone.Neck, out var neckIdx);
        target.TryGetHumanoidNode(HumanoidBone.LeftEye, out var leftEye);
        var root = target.RootNodeIndices[0];

        // Yaw +30 deg: source lookAt node index 0 collides with target root 0 and must NOT rotate it.
        var yawClip = BuildLookAtVrma(30f, 0f, withHappyExpression: false);
        Check(yawClip.Channels.Single().Kind == VrmAnimationChannelKind.LookAt, "LookAt channel classification.");
        var pose = new AvatarPose(target);
        AnimationSampler.SampleInto(pose, yawClip, 1.0f, loop: false);
        NearVec(Vector3.Transform(new Vector3(0f, 0f, 1f), pose.LocalRotations[root]), new Vector3(0f, 0f, 1f), 1e-4f,
            "VRMA lookAt source index 0 must not rotate target root");
        Check(pose.HasAnimationLookAt, "LookAt state recorded.");
        Near(pose.AnimationLookAtYawDegrees, 30f, 1e-3f, "LookAt yaw direction");
        var expectedEye = Quaternion.CreateFromYawPitchRoll(MathF.Min(30f * 0.85f, target.LookAt.HorizontalInnerMaxDegrees) * VrmMath.DegToRad, 0f, 0f);
        var clampedYaw = MathF.Min(30f, target.LookAt.HeadMaxYawDegrees);
        var expectedHead = Quaternion.CreateFromYawPitchRoll(clampedYaw * 0.65f * 0.65f * VrmMath.DegToRad, 0f, 0f);
        var expectedNeck = Quaternion.CreateFromYawPitchRoll(clampedYaw * 0.65f * 0.35f * VrmMath.DegToRad, 0f, 0f);
        NearQuat(pose.LocalRotations[leftEye], expectedEye, "LookAt eye yaw");
        NearQuat(pose.LocalRotations[headIdx], expectedHead, "LookAt head yaw");
        NearQuat(pose.LocalRotations[neckIdx], expectedNeck, "LookAt neck yaw");

        // Pitch +20 deg (looking up) => negative X rotation on eyes/head, clamped by verticalUp.
        var pitchClip = BuildLookAtVrma(0f, 20f, withHappyExpression: false);
        var pitchPose = new AvatarPose(target);
        AnimationSampler.SampleInto(pitchPose, pitchClip, 1.0f, loop: false);
        Near(pitchPose.AnimationLookAtPitchDegrees, 20f, 1e-3f, "LookAt pitch direction");
        var expectedEyePitch = Quaternion.CreateFromYawPitchRoll(
            0f, -MathF.Min(20f * 0.85f, target.LookAt.VerticalUpMaxDegrees) * VrmMath.DegToRad, 0f);
        var clampedPitch = MathF.Min(20f, target.LookAt.HeadMaxPitchDegrees);
        var expectedHeadPitch = Quaternion.CreateFromYawPitchRoll(0f, -clampedPitch * 0.65f * 0.65f * VrmMath.DegToRad, 0f);
        NearQuat(pitchPose.LocalRotations[leftEye], expectedEyePitch, "LookAt eye pitch (up = -X)");
        NearQuat(pitchPose.LocalRotations[headIdx], expectedHeadPitch, "LookAt head pitch (up = -X)");

        // overrideLookAt block: expression channel drives happy=1, gaze must be suppressed.
        var combinedClip = BuildLookAtVrma(30f, 0f, withHappyExpression: true);
        var blockingTarget = CreateLookAtTarget(happyOverrideLookAtBlock: true);
        var blockingPose = new AvatarPose(blockingTarget);
        AnimationSampler.SampleInto(blockingPose, combinedClip, 1.0f, loop: false);
        Near(blockingPose.GetExpressionWeight("happy"), 1f, Eps, "combined clip happy weight");
        Near(blockingPose.LookAtOverrideFactor, 0f, Eps, "overrideLookAt block factor");
        NearQuat(blockingPose.LocalRotations[2], Quaternion.Identity, "blocked head lookAt");
        NearQuat(blockingPose.LocalRotations[3], Quaternion.Identity, "blocked eye lookAt");
        Check(MathF.Abs(blockingPose.AnimationLookAtYawDegrees - 30f) < 1e-3f, "blocked gaze direction still recorded.");

        // Positive control: same target without overrideLookAt does rotate the eyes/head.
        var openTarget = CreateLookAtTarget(happyOverrideLookAtBlock: false);
        var openPose = new AvatarPose(openTarget);
        AnimationSampler.SampleInto(openPose, combinedClip, 1.0f, loop: false);
        Near(openPose.LookAtOverrideFactor, 1f, Eps, "no overrideLookAt factor");
        Check(MathF.Abs(openPose.LocalRotations[3].Y) > 0.05f, "positive control eye must rotate.");
    }

    // ---------- A2: VRM 1.0 expression overrides + binary ----------

    private static VrmDocument CreateExpressionDoc()
    {
        var expressions = new Dictionary<string, VrmExpression>(StringComparer.OrdinalIgnoreCase)
        {
            ["blink"] = new() { Name = "blink", MorphBindings = [new VrmMorphBinding(0, 0, 1f)] },
            ["happy"] = new()
            {
                Name = "happy",
                OverrideBlink = VrmExpressionOverride.Block,
                OverrideMouth = VrmExpressionOverride.Blend,
                OverrideLookAt = VrmExpressionOverride.Block,
                MorphBindings = [new VrmMorphBinding(0, 1, 1f)]
            },
            ["aa"] = new() { Name = "aa", MorphBindings = [new VrmMorphBinding(0, 2, 1f)] },
            ["smile"] = new() { Name = "smile", IsBinary = true, MorphBindings = [new VrmMorphBinding(0, 3, 1f)] }
        };
        return MakeDoc(
            [new VrmNode { Index = 0, Name = "Root" }],
            expressions: expressions,
            meshes: [MakeMorphMesh(4)]);
    }

    private static void ExpressionOverridesAndBinaryQuantization()
    {
        var doc = CreateExpressionDoc();
        var pose = new AvatarPose(doc);
        pose.SetExpressionWeight("blink", 0.8f);
        pose.SetExpressionWeight("happy", 0.5f);
        pose.SetExpressionWeight("aa", 0.7f);
        pose.ResolveMorphWeights();

        Near(pose.GetResolvedExpressionWeight("happy"), 0.5f, Eps, "happy input weight");
        Near(pose.GetResolvedExpressionWeight("blink"), 0f, Eps, "overrideBlink block suppresses blink");
        Near(pose.GetResolvedExpressionWeight("aa"), 0.35f, 1e-3f, "overrideMouth blend scales mouth expression");
        Near(pose.LookAtOverrideFactor, 0f, Eps, "overrideLookAt block factor");
        var weights = pose.GetResolvedMorphWeights(0);
        Near(weights[0], 0f, Eps, "resolved blink morph");
        Near(weights[1], 0.5f, Eps, "resolved happy morph");
        Near(weights[2], 0.35f, 1e-3f, "resolved aa morph");

        // Binary expression uses the >= 0.5 threshold and is also zeroed when override suppresses its category.
        pose.SetAnimationExpressionWeight("smile", 0.4f);
        pose.ResolveMorphWeights();
        Near(pose.GetResolvedExpressionWeight("smile"), 0f, Eps, "binary 0.4 -> 0");
        Near(pose.GetResolvedMorphWeights(0)[3], 0f, Eps, "binary morph 0 at 0.4");

        pose.SetAnimationExpressionWeight("smile", 0.6f);
        pose.ResolveMorphWeights();
        Near(pose.GetResolvedExpressionWeight("smile"), 1f, Eps, "binary 0.6 -> 1");
        Near(pose.GetResolvedMorphWeights(0)[3], 1f, Eps, "binary morph 1 at 0.6");

        // Real controller path: ExpressionController host blink + animation happy overrideBlink block.
        var controllerDoc = CreateExpressionDoc();
        var controllerPose = new AvatarPose(controllerDoc);
        var expressions = new ExpressionController { EnableAutoBlink = false };
        expressions.SetManualOverride("blink", 0.9f);
        for (var i = 0; i < 20; i++)
            expressions.StepAndApply(controllerPose, 1f / 60f);
        Check(expressions.GetWeight("blink") > 0.8f, "host blink weight should be active.");
        controllerPose.SetAnimationExpressionWeight("happy", 0.5f);
        controllerPose.ResolveMorphWeights();
        Near(expressions.GetResolvedWeight(controllerPose, "happy"), 0.5f, Eps, "GetResolvedWeight sees animation layer");
        Near(controllerPose.GetResolvedExpressionWeight("blink"), 0f, Eps, "animation happy blocks host blink");
        Near(controllerPose.GetResolvedMorphWeights(0)[0], 0f, Eps, "host blink morph suppressed");
    }

    // ---------- A2: node constraints ----------

    private static VrmDocument CreateConstraintDoc(params VrmNodeConstraint[] constraints)
    {
        var nodes = new List<VrmNode>
        {
            new() { Index = 0, Name = "Root", Children = [1, 2] },
            new() { Index = 1, Name = "Target", ParentIndex = 0, LocalTranslation = new Vector3(0f, 0f, 0f) },
            new() { Index = 2, Name = "Source", ParentIndex = 0, LocalTranslation = new Vector3(1f, 0f, 0f) }
        };
        return MakeDoc(nodes, constraints: constraints);
    }

    private static void NodeConstraintsParsingAndSolve()
    {
        const string json = """
            {
              "asset":{"version":"2.0"},
              "nodes":[
                {"name":"Root"},
                {"name":"TargetRot","extensions":{"VRMC_node_constraint":{"specVersion":"1.0","constraint":{"rotation":{"source":4,"weight":0.5}}}}},
                {"name":"TargetRoll","extensions":{"VRMC_node_constraint":{"specVersion":"1.0","constraint":{"roll":{"source":4,"rollAxis":"Z","weight":1.0}}}}},
                {"name":"TargetAim","extensions":{"VRMC_node_constraint":{"specVersion":"1.0","constraint":{"aim":{"source":4,"aimAxis":"PositiveX","weight":0.75}}}}},
                {"name":"Source"}
              ],
              "extensionsUsed":["VRMC_node_constraint"]
            }
            """;
        var parsed = VrmLoader.LoadFromBytes(GlbContainer.Write(json, []));
        Check(parsed.NodeConstraints.Count == 3, $"Expected 3 node constraints, got {parsed.NodeConstraints.Count}");
        Check(parsed.NodeConstraints[0].Kind == VrmNodeConstraintKind.Rotation &&
              parsed.NodeConstraints[0].SourceNodeIndex == 4 &&
              parsed.NodeConstraints[0].TargetNodeIndex == 1 &&
              MathF.Abs(parsed.NodeConstraints[0].Weight - 0.5f) < Eps, "rotation constraint parse");
        Check(parsed.NodeConstraints[1].Kind == VrmNodeConstraintKind.Roll &&
              parsed.NodeConstraints[1].TargetNodeIndex == 2 &&
              parsed.NodeConstraints[1].RollAxis == VrmRollAxis.Z, "roll constraint parse");
        Check(parsed.NodeConstraints[2].Kind == VrmNodeConstraintKind.Aim &&
              parsed.NodeConstraints[2].TargetNodeIndex == 3 &&
              parsed.NodeConstraints[2].AimAxis == VrmAimAxis.PositiveX &&
              MathF.Abs(parsed.NodeConstraints[2].Weight - 0.75f) < Eps, "aim constraint parse");

        const string invalidJson = """
            {
              "asset":{"version":"2.0"},
              "nodes":[
                {"name":"Root"},
                {"name":"TargetBadSrc","extensions":{"VRMC_node_constraint":{"specVersion":"1.0","constraint":{"rotation":{"source":99,"weight":1.0}}}}},
                {"name":"TargetMultiKind","extensions":{"VRMC_node_constraint":{"specVersion":"1.0","constraint":{"rotation":{"source":3},"roll":{"source":3}}}}},
                {"name":"Source"}
              ],
              "extensionsUsed":["VRMC_node_constraint"],
              "extensions":{"VRMC_node_constraint":{"specVersion":"1.0","constraints":[]}}
            }
            """;
        var invalid = VrmLoader.LoadFromBytes(GlbContainer.Write(invalidJson, []));
        Check(invalid.NodeConstraints.Count == 0, "Invalid constraints must be skipped.");
        Check(HasCode(invalid.Diagnostics, "node_constraint_node_out_of_range"), "Out-of-range constraint diagnostic.");
        Check(HasCode(invalid.Diagnostics, "node_constraint_invalid_kind"), "Multiple-kind constraint diagnostic.");
        Check(HasCode(invalid.Diagnostics, "node_constraint_nonstandard_root_extension"), "Non-standard root-level constraint warning.");

        // Rotation constraint (full weight) follows rest-relative source delta.
        var yaw30 = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 30f * VrmMath.DegToRad);
        var rotationDoc = CreateConstraintDoc(new VrmNodeConstraint
        {
            Kind = VrmNodeConstraintKind.Rotation,
            SourceNodeIndex = 2,
            TargetNodeIndex = 1,
            Weight = 1f
        });
        var rotationPose = new AvatarPose(rotationDoc);
        rotationPose.LocalRotations[2] = yaw30;
        rotationPose.EvaluateWorldMatrices();
        NearQuat(rotationPose.LocalRotations[1], yaw30, "rotation constraint copies source delta");

        // Half weight uses rest-relative Slerp and is stable across repeated evaluation.
        var halfDoc = CreateConstraintDoc(new VrmNodeConstraint
        {
            Kind = VrmNodeConstraintKind.Rotation,
            SourceNodeIndex = 2,
            TargetNodeIndex = 1,
            Weight = 0.5f
        });
        var halfPose = new AvatarPose(halfDoc);
        halfPose.LocalRotations[2] = yaw30;
        halfPose.EvaluateWorldMatrices();
        var yaw15 = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 15f * VrmMath.DegToRad);
        NearQuat(halfPose.LocalRotations[1], yaw15, "half-weight rotation constraint");
        halfPose.EvaluateWorldMatrices();
        NearQuat(halfPose.LocalRotations[1], yaw15, "half-weight rotation constraint is stable");

        // Roll constraint axis X with source rotation about X.
        var x45 = Quaternion.CreateFromAxisAngle(Vector3.UnitX, 45f * VrmMath.DegToRad);
        var rollDoc = CreateConstraintDoc(new VrmNodeConstraint
        {
            Kind = VrmNodeConstraintKind.Roll,
            SourceNodeIndex = 2,
            TargetNodeIndex = 1,
            Weight = 1f,
            RollAxis = VrmRollAxis.X
        });
        var rollPose = new AvatarPose(rollDoc);
        rollPose.LocalRotations[2] = x45;
        rollPose.EvaluateWorldMatrices();
        NearQuat(rollPose.LocalRotations[1], x45, "roll constraint copies axis roll");

        // Roll around Y ignores an X rotation (no roll component around Y).
        var rollYDoc = CreateConstraintDoc(new VrmNodeConstraint
        {
            Kind = VrmNodeConstraintKind.Roll,
            SourceNodeIndex = 2,
            TargetNodeIndex = 1,
            Weight = 1f,
            RollAxis = VrmRollAxis.Y
        });
        var rollYPose = new AvatarPose(rollYDoc);
        rollYPose.LocalRotations[2] = x45;
        rollYPose.EvaluateWorldMatrices();
        NearQuat(rollYPose.LocalRotations[1], Quaternion.Identity, "roll Y extracts no roll from X rotation");

        // Aim constraint: target at origin aims +Z at source at +X.
        var aimDoc = CreateConstraintDoc(new VrmNodeConstraint
        {
            Kind = VrmNodeConstraintKind.Aim,
            SourceNodeIndex = 2,
            TargetNodeIndex = 1,
            Weight = 1f,
            AimAxis = VrmAimAxis.PositiveZ
        });
        var aimPose = new AvatarPose(aimDoc);
        NodeConstraintSolver.ApplyAll(aimPose);
        var aimed = Vector3.Transform(Vector3.UnitZ, VrmMath.ExtractRotation(aimPose.WorldMatrices[1]));
        NearVec(aimed, Vector3.UnitX, 1e-3f, "aim constraint points +Z at source");
    }

    // ---------- A2: VRM 0.x normalization + mapping diagnostics ----------

    private static void Vrm0NormalizationAndBindingDiagnostics()
    {
        const string vrm0Json = """
            {
              "asset":{"version":"2.0"},
              "nodes":[{"name":"root"},{"name":"thumb1"},{"name":"thumb2"},{"name":"thumb3"}],
              "extensions":{"VRM":{
                "meta":{"title":"V0","version":"0.x","author":"Test"},
                "humanoid":{"humanBones":[
                  {"bone":"hips","node":0},
                  {"bone":"leftThumbProximal","node":1},
                  {"bone":"leftThumbIntermediate","node":2},
                  {"bone":"leftThumbDistal","node":3},
                  {"bone":"notABone","node":0}
                ]},
                "blendShapeMaster":{"blendShapeGroups":[
                  {"name":"Joy","presetName":"joy","binds":[{"mesh":0,"index":0,"weight":50}]},
                  {"name":"S","presetName":"sorrow"},
                  {"name":"F","presetName":"fun"},
                  {"name":"LU","presetName":"lookup"},
                  {"name":"BL","presetName":"blink_l"},
                  {"name":"A","presetName":"a"},
                  {"name":"Custom","presetName":"unknown"},
                  {"name":"Weird","presetName":"weird"}
                ]}
              }}
            }
            """;
        var vrm0 = VrmLoader.LoadFromBytes(GlbContainer.Write(vrm0Json, []));
        Check(vrm0.Metadata.SpecVersion == VrmSpecVersion.Vrm0, "VRM0 spec detection.");
        Near(vrm0.DefaultForwardYawRadians, MathF.PI, 1e-4f, "VRM0 forward yaw");
        Check(vrm0.TryGetHumanoidNode(HumanoidBone.LeftThumbMetacarpal, out var metacarpal) && metacarpal == 1,
            "VRM0 thumbProximal -> LeftThumbMetacarpal");
        Check(vrm0.TryGetHumanoidNode(HumanoidBone.LeftThumbProximal, out var proximal) && proximal == 2,
            "VRM0 thumbIntermediate -> LeftThumbProximal");
        Check(vrm0.TryGetHumanoidNode(HumanoidBone.LeftThumbDistal, out var distal) && distal == 3,
            "VRM0 thumbDistal -> LeftThumbDistal");
        Check(HasCode(vrm0.Diagnostics, "vrm0_unknown_humanoid_bone"), "VRM0 unknown bone diagnostic");

        Check(vrm0.Expressions.ContainsKey("happy") && vrm0.Expressions["happy"].MorphBindings.Count == 0,
            "VRM0 joy -> happy and invalid bind skipped");
        Check(HasCode(vrm0.Diagnostics, "vrm0_morph_binding_out_of_range"), "VRM0 invalid bind diagnostic");
        Check(vrm0.Expressions.ContainsKey("sad"), "VRM0 sorrow -> sad");
        Check(vrm0.Expressions.ContainsKey("relaxed"), "VRM0 fun -> relaxed");
        Check(vrm0.Expressions.ContainsKey("lookUp"), "VRM0 lookup -> lookUp");
        Check(vrm0.Expressions.ContainsKey("blinkLeft"), "VRM0 blink_l -> blinkLeft");
        Check(vrm0.Expressions.ContainsKey("aa"), "VRM0 a -> aa");
        Check(vrm0.Expressions.ContainsKey("Custom") && vrm0.Expressions.ContainsKey("Weird"),
            "Unknown/unknown VRM0 presets use group names as custom keys");
        Check(HasCode(vrm0.Diagnostics, "vrm0_unknown_expression_preset"), "VRM0 unknown preset diagnostic");

        const string vrm1Json = """
            {
              "asset":{"version":"2.0"},
              "nodes":[{"name":"root"}],
              "extensions":{"VRMC_vrm":{
                "specVersion":"1.0",
                "meta":{"name":"V1"},
                "humanoid":{"humanBones":{"hips":{"node":0},"noSuchBone":{"node":0}}},
                "expressions":{
                  "preset":{
                    "happy":{
                      "isBinary":false,
                      "overrideBlink":"block",
                      "overrideLookAt":"blend",
                      "overrideMouth":"none",
                      "morphTargetBinds":[{"node":0,"index":0,"weight":1.0}]
                    },
                    "sad":{"overrideBlink":"bogus"}
                  },
                  "custom":{"wink":{"overrideLookAt":"block"}}
                }
              }}
            }
            """;
        var vrm1 = VrmLoader.LoadFromBytes(GlbContainer.Write(vrm1Json, []));
        Check(vrm1.Metadata.SpecVersion == VrmSpecVersion.Vrm1, "VRM1 spec detection.");
        Check(vrm1.Expressions.TryGetValue("happy", out var happy) &&
              happy!.OverrideBlink == VrmExpressionOverride.Block &&
              happy.OverrideLookAt == VrmExpressionOverride.Blend &&
              happy.OverrideMouth == VrmExpressionOverride.None, "VRM1 override fields parse.");
        Check(happy!.MorphBindings.Count == 0, "VRM1 bind to mesh-less node must be skipped.");
        Check(vrm1.Expressions.TryGetValue("wink", out var wink) && wink!.OverrideLookAt == VrmExpressionOverride.Block,
            "VRM1 custom expression override parse.");
        Check(HasCode(vrm1.Diagnostics, "vrm1_unknown_humanoid_bone"), "VRM1 unknown humanoid diagnostic.");
        Check(HasCode(vrm1.Diagnostics, "expression_bind_node_has_no_mesh"), "VRM1 mesh-less bind diagnostic.");
        Check(HasCode(vrm1.Diagnostics, "expression_unknown_override"), "VRM1 unknown override diagnostic.");

        const string vrmaDiagnosticsJson = """
            {
              "asset":{"version":"2.0"},
              "nodes":[{"name":"Only"}],
              "extensions":{"VRMC_vrm_animation":{
                "specVersion":"1.0",
                "humanoid":{"humanBones":{"noSuchBone":{"node":0},"head":{"node":50}}},
                "expressions":{"preset":{"happy":{"node":99}}},
                "lookAt":{"node":7}
              }}
            }
            """;
        var vrmaDoc = VrmLoader.LoadFromBytes(GlbContainer.Write(vrmaDiagnosticsJson, []));
        Check(HasCode(vrmaDoc.Diagnostics, "vrma_unknown_humanoid_bone"), "VRMA unknown humanoid diagnostic.");
        Check(HasCode(vrmaDoc.Diagnostics, "vrma_humanoid_node_out_of_range"), "VRMA humanoid node range diagnostic.");
        Check(HasCode(vrmaDoc.Diagnostics, "vrma_expression_node_out_of_range"), "VRMA expression node range diagnostic.");
        Check(HasCode(vrmaDoc.Diagnostics, "vrma_lookat_node_out_of_range"), "VRMA lookAt node range diagnostic.");
    }

    // ---------- A2: ordinary glTF morph weights channel ----------

    private static void PlainGltfWeightsChannel()
    {
        var doc = ProceduralAvatarBuilder.CreateCyberIdolTestAvatar();
        var meshNode = doc.Nodes.First(n => n.MeshIndex == 0).Index;
        var clip = new VrmAnimationClip
        {
            Name = "Weights",
            Duration = 1f,
            Channels =
            [
                new VrmAnimationChannel
                {
                    TargetNodeIndex = meshNode,
                    Path = VrmAnimationPath.Weights,
                    InputTimes = [0f, 1f],
                    OutputValues = [0f, 0f, 0f, 0f, 1f, 0.5f, 0f, 0f],
                    ComponentStride = 4
                }
            ]
        };
        var pose = new AvatarPose(doc);
        AnimationSampler.SampleInto(pose, clip, 0.5f, loop: false);
        pose.ResolveMorphWeights();
        var weights = pose.GetResolvedMorphWeights(0);
        Near(weights[0], 0.5f, 1e-3f, "glTF weights target 0 at 0.5s");
        Near(weights[1], 0.25f, 1e-3f, "glTF weights target 1 at 0.5s");
        Near(weights[2], 0f, 1e-4f, "glTF weights target 2 default");
    }

    // ---------- non-finite input hardening ----------

    private static bool IsFiniteMatrix(in Matrix4x4 m) =>
        float.IsFinite(m.M11) && float.IsFinite(m.M12) && float.IsFinite(m.M13) && float.IsFinite(m.M14) &&
        float.IsFinite(m.M21) && float.IsFinite(m.M22) && float.IsFinite(m.M23) && float.IsFinite(m.M24) &&
        float.IsFinite(m.M31) && float.IsFinite(m.M32) && float.IsFinite(m.M33) && float.IsFinite(m.M34) &&
        float.IsFinite(m.M41) && float.IsFinite(m.M42) && float.IsFinite(m.M43) && float.IsFinite(m.M44);

    private static bool AllLocalTransformsFinite(AvatarPose pose)
    {
        for (var i = 0; i < pose.LocalTranslations.Length; i++)
        {
            if (!VrmMath.IsFinite(pose.LocalTranslations[i])) return false;
            if (!VrmMath.IsRotation(pose.LocalRotations[i])) return false;
            if (!VrmMath.IsFinite(pose.LocalScales[i])) return false;
        }
        return true;
    }

    private static VrmAnimationClip MakeManualHeadClip(string name, float yawRadians, float duration)
    {
        var q = Quaternion.CreateFromAxisAngle(Vector3.UnitY, yawRadians);
        return new VrmAnimationClip
        {
            Name = name,
            Duration = duration,
            Channels =
            [
                new VrmAnimationChannel
                {
                    TargetHumanoidBone = HumanoidBone.Head,
                    Path = VrmAnimationPath.Rotation,
                    InputTimes = [0f, duration],
                    OutputValues = [q.X, q.Y, q.Z, q.W, q.X, q.Y, q.Z, q.W],
                    ComponentStride = 4
                }
            ]
        };
    }

    private static void NonFiniteInputsRejected()
    {
        var doc = ProceduralAvatarBuilder.CreateCyberIdolTestAvatar();

        // 1) AvatarPose root properties reject non-finite values and keep the previous value.
        var rootPose = new AvatarPose(doc);
        var rootPos = new Vector3(0.2f, 0.3f, -0.4f);
        rootPose.RootPosition = rootPos;
        rootPose.RootPosition = new Vector3(float.NaN, 0f, 0f);
        rootPose.RootPosition = new Vector3(0f, float.PositiveInfinity, 0f);
        NearVec(rootPose.RootPosition, rootPos, 1e-5f, "RootPosition rejects non-finite");
        rootPose.RootYawRadians = 0.35f;
        rootPose.RootYawRadians = float.NaN;
        rootPose.RootYawRadians = float.NegativeInfinity;
        Near(rootPose.RootYawRadians, 0.35f, 1e-5f, "RootYawRadians rejects non-finite");
        rootPose.RootScale = 1.25f;
        rootPose.RootScale = float.NaN;
        rootPose.RootScale = float.PositiveInfinity;
        Near(rootPose.RootScale, 1.25f, 1e-5f, "RootScale rejects non-finite");

        // FK sanitizes poisoned local arrays before composing world matrices.
        doc.TryGetHumanoidNode(HumanoidBone.Head, out var headNode);
        var restHeadTranslation = doc.Nodes[headNode].LocalTranslation;
        rootPose.LocalTranslations[headNode] = new Vector3(float.NaN, float.PositiveInfinity, 0f);
        rootPose.LocalRotations[headNode] = new Quaternion(float.NaN, 0f, 0f, 0f);
        rootPose.LocalScales[headNode] = new Vector3(float.NaN, 1f, 1f);
        rootPose.EvaluateWorldMatrices();
        NearVec(rootPose.LocalTranslations[headNode], restHeadTranslation, 1e-4f, "FK restores poisoned translation");
        Check(VrmMath.IsRotation(rootPose.LocalRotations[headNode]), "FK restores poisoned rotation");
        Check(VrmMath.IsFinite(rootPose.LocalScales[headNode]), "FK restores poisoned scale");
        Check(rootPose.WorldMatrices.All(m => IsFiniteMatrix(m)), "FK world matrices must stay finite");

        // SetExpressionWeight / SetAnimationExpressionWeight / morph weights reject non-finite.
        var exprPose = new AvatarPose(doc);
        exprPose.SetExpressionWeight("happy", 0.4f);
        exprPose.SetExpressionWeight("happy", float.NaN);
        exprPose.SetExpressionWeight("happy", float.PositiveInfinity);
        Near(exprPose.GetExpressionWeight("happy"), 0.4f, 1e-5f, "SetExpressionWeight rejects non-finite");
        exprPose.ClearExpressions();
        exprPose.SetAnimationExpressionWeight("happy", 0.3f);
        exprPose.SetAnimationExpressionWeight("happy", float.NaN);
        Near(exprPose.GetAnimationExpressionWeight("happy"), 0.3f, 1e-5f, "SetAnimationExpressionWeight rejects non-finite");
        exprPose.ClearExpressions();

        var badExprMap = new Dictionary<string, VrmExpression>(StringComparer.OrdinalIgnoreCase)
        {
            ["bad"] = new()
            {
                Name = "bad",
                MorphBindings = [new VrmMorphBinding(0, 0, float.NaN), new VrmMorphBinding(0, 1, 1f)]
            },
            ["overflow"] = new()
            {
                Name = "overflow",
                MorphBindings = [new VrmMorphBinding(0, 2, float.PositiveInfinity)]
            }
        };
        var badDoc = MakeDoc([new VrmNode { Index = 0, Name = "Root" }], expressions: badExprMap, meshes: [MakeMorphMesh(4)]);
        var badExprPose = new AvatarPose(badDoc);
        badExprPose.SetExpressionWeight("bad", 0.8f);
        badExprPose.SetExpressionWeight("overflow", 0.8f);
        badExprPose.SetAnimationMorphWeights(0, [float.NaN, float.NaN, float.PositiveInfinity, 0.25f], 1f);
        badExprPose.ResolveMorphWeights();
        var badWeights = badExprPose.GetResolvedMorphWeights(0);
        Check(badWeights.Length == 4 && badWeights.ToArray().All(float.IsFinite), "ResolveMorphWeights must stay finite");
        Near(badWeights[0], 0f, 1e-4f, "NaN morph bind weight skipped");
        Near(badWeights[1], 0.8f, 1e-4f, "valid morph bind still applied");
        Near(badWeights[2], 0f, 1e-4f, "infinite morph bind weight skipped");
        Near(badWeights[3], 0.25f, 1e-4f, "finite animated morph weight kept");

        // 2) Sampler rejects non-finite time/blend weight and never writes non-finite values.
        var samplerDoc = ProceduralAvatarBuilder.CreateCyberIdolTestAvatar();
        samplerDoc.TryGetHumanoidNode(HumanoidBone.Head, out var samplerHead);
        var goodClip = MakeManualHeadClip("good", 0.4f, 1f);
        var samplerPose = new AvatarPose(samplerDoc);
        AnimationSampler.SampleInto(samplerPose, goodClip, 0.5f, loop: false);
        var baselineRotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.4f);
        NearQuat(samplerPose.LocalRotations[samplerHead], baselineRotation, "sampler finite baseline");
        AnimationSampler.SampleInto(samplerPose, goodClip, float.NaN, loop: false);
        AnimationSampler.SampleInto(samplerPose, goodClip, float.PositiveInfinity, loop: false);
        AnimationSampler.SampleInto(samplerPose, goodClip, 0.5f, loop: false, blendWeight: float.NaN);
        AnimationSampler.SampleInto(samplerPose, goodClip, 0.5f, loop: false, blendWeight: float.PositiveInfinity);
        NearQuat(samplerPose.LocalRotations[samplerHead], baselineRotation, "non-finite sampler args ignored");

        var badClip = new VrmAnimationClip
        {
            Name = "bad-sampler",
            Duration = 1f,
            Channels =
            [
                new VrmAnimationChannel
                {
                    TargetNodeIndex = 0, Path = VrmAnimationPath.Translation,
                    InputTimes = [0f, 1f],
                    OutputValues = [float.NaN, 0f, 0f, float.PositiveInfinity, float.NaN, 0f],
                    ComponentStride = 3
                },
                new VrmAnimationChannel
                {
                    TargetNodeIndex = 0, Path = VrmAnimationPath.Rotation,
                    InputTimes = [0f, 1f],
                    OutputValues = [float.NaN, 0f, 0f, 0f, 0f, 0f, 0f, float.NaN],
                    ComponentStride = 4
                },
                new VrmAnimationChannel
                {
                    TargetNodeIndex = 0, Path = VrmAnimationPath.Scale,
                    InputTimes = [0f, 1f],
                    OutputValues = [float.NaN, 1f, 1f, float.NegativeInfinity, 1f, 1f],
                    ComponentStride = 3
                },
                new VrmAnimationChannel
                {
                    Kind = VrmAnimationChannelKind.Expression, ExpressionName = "happy", Path = VrmAnimationPath.Translation,
                    InputTimes = [0f, 1f],
                    OutputValues = [float.NaN, 0f, 0f, 0.5f, 0f, 0f],
                    ComponentStride = 3
                },
                new VrmAnimationChannel
                {
                    Kind = VrmAnimationChannelKind.Expression, ExpressionName = "happy", Path = VrmAnimationPath.Translation,
                    InputTimes = [0f], OutputValues = [float.NaN, 0f, 0f], ComponentStride = 3
                },
                new VrmAnimationChannel
                {
                    TargetHumanoidBone = HumanoidBone.Head, Path = VrmAnimationPath.Rotation,
                    InputTimes = [0f], OutputValues = [float.NaN, float.PositiveInfinity, 0f, 0f], ComponentStride = 4
                }
            ]
        };
        var badSamplerPose = new AvatarPose(samplerDoc);
        AnimationSampler.SampleInto(badSamplerPose, badClip, 0.5f, loop: false);
        Check(AllLocalTransformsFinite(badSamplerPose), "sampler must not write non-finite local transforms");
        Near(badSamplerPose.GetExpressionWeight("happy"), 0f, 1e-4f, "non-finite expression weight skipped");
        badSamplerPose.ResolveMorphWeights();
        Check(badSamplerPose.GetResolvedMorphWeights(0).ToArray().All(float.IsFinite), "sampler morph weights finite");
        badSamplerPose.EvaluateWorldMatrices();
        Check(badSamplerPose.WorldMatrices.All(m => IsFiniteMatrix(m)), "sampler world matrices finite");

        // 3) CharacterMotionMixer rejects non-finite fade parameters and time steps.
        var mixerDoc = ProceduralAvatarBuilder.CreateCyberIdolTestAvatar();
        var mixerPose = new AvatarPose(mixerDoc);
        var mixer = new CharacterMotionMixer();
        var clipA = MakeManualHeadClip("m-a", 0f, 1f);
        var clipB = MakeManualHeadClip("m-b", 0.5f, 1f);
        mixer.CrossFadeBase(clipA, 0f);
        mixer.StepAndApply(mixerPose, 1f / 60f);
        var beforeMix = mixerPose.LocalRotations[mixerDoc.HumanoidBones[HumanoidBone.Head]];

        mixer.CrossFadeBase(clipB, float.NaN);
        Check(ReferenceEquals(mixer.ActiveBaseClip, clipA), "crossfade rejects NaN duration");
        mixer.CrossFadeBase(clipB, 0.5f, true, float.PositiveInfinity);
        Check(ReferenceEquals(mixer.ActiveBaseClip, clipA), "crossfade rejects non-finite speed");
        mixer.PlayOverlayOneShot(clipB, fadeInSeconds: float.NaN);
        mixer.PlayOverlayOneShot(clipB, fadeOutSeconds: float.PositiveInfinity);
        mixer.PlayOverlayOneShot(clipB, speed: float.NaN);
        mixer.PlayOverlayOneShot(clipB, weight: float.NaN);
        Check(!mixer.IsPlayingOverlay, "overlay rejects non-finite parameters");
        mixer.StepAndApply(mixerPose, float.NaN);
        mixer.StepAndApply(mixerPose, float.PositiveInfinity);
        mixer.StepAndApply(mixerPose, float.NegativeInfinity);
        NearQuat(mixerPose.LocalRotations[mixerDoc.HumanoidBones[HumanoidBone.Head]], beforeMix,
            "mixer ignores non-finite deltaSeconds");

        mixer.CrossFadeBase(clipB, 0f);
        mixer.StepAndApply(mixerPose, 1f / 60f);
        NearQuat(mixerPose.LocalRotations[mixerDoc.HumanoidBones[HumanoidBone.Head]],
            Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.5f), "mixer recovers after invalid inputs");
        mixer.PlayOverlayOneShot(clipA, 0.05f, 0.05f, 1f, 0.5f);
        mixer.StepAndApply(mixerPose, 1f / 60f);
        Check(AllLocalTransformsFinite(mixerPose), "mixer overlay result finite");

        // 4) ExpressionController rejects non-finite weights, durations and delta time.
        var controllerDoc = CreateExpressionDoc();
        var controllerPose = new AvatarPose(controllerDoc);
        var expressions = new ExpressionController { EnableAutoBlink = false };
        expressions.BlendSharpness = float.NaN;
        Near(expressions.BlendSharpness, 12f, 1e-4f, "BlendSharpness rejects NaN");
        expressions.BlendSharpness = float.PositiveInfinity;
        Near(expressions.BlendSharpness, 12f, 1e-4f, "BlendSharpness rejects infinity");
        expressions.SetManualOverride("happy", float.NaN);
        expressions.SetManualOverride("happy", float.PositiveInfinity);
        expressions.StepAndApply(controllerPose, 1f / 60f);
        Near(expressions.GetWeight("happy"), 0f, 1e-4f, "non-finite manual override rejected");
        expressions.TriggerTransientMood(CharacterMood.Happy, float.NaN);
        expressions.StepAndApply(controllerPose, 1f / 60f);
        Check(expressions.EffectiveMood == CharacterMood.Neutral, "non-finite transient duration rejected");
        expressions.StepAndApply(controllerPose, float.NaN);
        expressions.StepAndApply(controllerPose, float.PositiveInfinity);
        expressions.SetManualOverride("happy", 0.5f);
        for (var i = 0; i < 60; i++)
            expressions.StepAndApply(controllerPose, 1f / 60f);
        Check(float.IsFinite(expressions.GetWeight("happy")) && expressions.GetWeight("happy") > 0.4f,
            "ExpressionController recovers after invalid inputs");
        controllerPose.ResolveMorphWeights();
        Check(controllerPose.GetResolvedMorphWeights(0).ToArray().All(float.IsFinite), "controller morph weights finite");

        // 5) Node constraint with non-finite weight is ignored.
        var nanConstraintDoc = CreateConstraintDoc(new VrmNodeConstraint
        {
            Kind = VrmNodeConstraintKind.Rotation,
            SourceNodeIndex = 2,
            TargetNodeIndex = 1,
            Weight = float.NaN
        });
        var nanConstraintPose = new AvatarPose(nanConstraintDoc);
        nanConstraintPose.LocalRotations[2] = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.5f);
        nanConstraintPose.EvaluateWorldMatrices();
        NearQuat(nanConstraintPose.LocalRotations[1], Quaternion.Identity, "NaN constraint weight ignored");
    }

    // ---------- A2/A1: real CharacterController.Step path ----------

    private static void RealCharacterControllerStepPath()
    {
        var doc = ProceduralAvatarBuilder.CreateCyberIdolTestAvatar();
        var root = doc.RootNodeIndices[0];
        var vrmaClip = BuildL4Clip(vrma: true);

        var controller = new CharacterController(doc);
        controller.RegisterClipSlot("l4-vrma", vrmaClip);
        Check(controller.TryPlayBaseSlot("l4-vrma", fadeSeconds: 0f, loop: true), "Play base VRMA slot.");
        for (var i = 0; i < 30; i++)
            controller.Step(1f / 60f);

        var pose = controller.Runtime.Pose;
        Near(pose.GetExpressionWeight("happy"), 0.5f, 2e-3f, "Controller.Step VRMA happy weight at 0.5s");
        Near(pose.GetResolvedExpressionWeight("happy"), 0.5f, 2e-3f, "Controller.Step resolved happy");
        Near(controller.Expressions.GetResolvedWeight(pose, "happy"), 0.5f, 2e-3f, "ExpressionController.GetResolvedWeight");
        Near(pose.GetResolvedMorphWeights(0)[3], 0.5f, 2e-3f, "Controller.Step happy morph weight");
        Near(pose.LocalTranslations[root].X, 0f, Eps, "Controller.Step L4 root X must stay 0");

        // Control: plain glTF clip keeps translating the root through the same controller path.
        var plainDoc = ProceduralAvatarBuilder.CreateCyberIdolTestAvatar();
        var plainController = new CharacterController(plainDoc);
        plainController.RegisterClipSlot("plain", BuildL4Clip(vrma: false));
        Check(plainController.TryPlayBaseSlot("plain", fadeSeconds: 0f, loop: true), "Play base plain slot.");
        for (var i = 0; i < 30; i++)
            plainController.Step(1f / 60f);
        Near(plainController.Runtime.Pose.LocalTranslations[plainDoc.RootNodeIndices[0]].X, 0.5f, 2e-3f,
            "Controller.Step plain glTF root translation control");

        // Real controller path for VRMA humanoid retargeting (rotation only; breathing touches Chest/Hips translation).
        var humanoidDoc = ProceduralAvatarBuilder.CreateCyberIdolTestAvatar();
        humanoidDoc.TryGetHumanoidNode(HumanoidBone.Head, out var humanoidHead);
        humanoidDoc.TryGetHumanoidNode(HumanoidBone.Hips, out var humanoidHips);
        var humanoidController = new CharacterController(humanoidDoc);
        humanoidController.RegisterClipSlot("retarget", VrmLoader.LoadAnimationsFromBytes(BuildHumanoidVrmaGlb()).Single());
        Check(humanoidController.TryPlayBaseSlot("retarget", fadeSeconds: 0f, loop: false), "Play VRMA humanoid slot.");
        for (var i = 0; i < 60; i++)
            humanoidController.Step(1f / 60f);
        NearQuat(humanoidController.Runtime.Pose.LocalRotations[humanoidHead],
            Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI * 0.5f), "Controller.Step humanoid head retarget");
        NearQuat(humanoidController.Runtime.Pose.LocalRotations[humanoidHips], Quaternion.Identity,
            "Controller.Step humanoid must not misbind target Hips");

        // Real controller path for VRMA lookAt direction.
        var lookDoc = CreateLookAtTarget(happyOverrideLookAtBlock: false);
        var lookController = new CharacterController(lookDoc);
        lookController.RegisterClipSlot("gaze", BuildLookAtVrma(30f, 0f, withHappyExpression: false));
        Check(lookController.TryPlayBaseSlot("gaze", fadeSeconds: 0f, loop: false), "Play VRMA lookAt slot.");
        for (var i = 0; i < 60; i++)
            lookController.Step(1f / 60f);
        Check(lookController.Runtime.Pose.HasAnimationLookAt, "Controller.Step VRMA lookAt state.");
        Near(lookController.Runtime.Pose.AnimationLookAtYawDegrees, 30f, 1e-2f, "Controller.Step VRMA lookAt yaw");
        Check(lookController.Runtime.Pose.LocalRotations[3] != Quaternion.Identity, "Controller.Step VRMA lookAt rotates eyes.");
        NearQuat(lookController.Runtime.Pose.LocalRotations[0], Quaternion.Identity, "Controller.Step VRMA lookAt must not rotate source index 0 root");
    }
}

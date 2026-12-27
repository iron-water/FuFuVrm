using System.Numerics;
using FuFuVrm;

internal static class SemanticIntegrationTests
{
    private static void Check(bool condition, string description)
    {
        if (!condition) throw new InvalidOperationException(description);
    }

    public static void AuthoredMappings()
    {
        const string json = """
            {"asset":{"version":"2.0"},"scene":0,"scenes":[{"nodes":[0]}],
             "nodes":[{"name":"Root","children":[1,4]},{"name":"Head","children":[2,3]},
                      {"name":"EyeL","translation":[0.05,0.1,0.1]},{"name":"EyeR","translation":[-0.05,0.1,0.1]},
                      {"name":"Hair","children":[5]},{"name":"Tail","translation":[0,-0.1,0]}],
             "materials":[{"name":"Material","pbrMetallicRoughness":{"baseColorFactor":[1,1,1,1]},
               "extensions":{"KHR_materials_unlit":{},"VRMC_materials_mtoon":{"specVersion":"1.0"}}}],
             "extensions":{"VRMC_vrm":{"specVersion":"1.0","humanoid":{"humanBones":{"head":{"node":1},"leftEye":{"node":2},"rightEye":{"node":3}}},
               "lookAt":{"type":"bone","rangeMapHorizontalOuter":{"inputMaxValue":90,"outputScale":10},
                         "rangeMapHorizontalInner":{"inputMaxValue":60,"outputScale":15}},
               "expressions":{"preset":{"happy":{"materialColorBinds":[{"material":0,"type":"color","targetValue":[1,0,0,1]}],
                 "textureTransformBinds":[{"material":0,"scale":[0.5,0.5],"offset":[0,0.2]}]}}}},
             "VRMC_springBone":{"springs":[{"center":0,"joints":[{"node":4,"dragForce":0,"stiffness":2},
                 {"node":5,"stiffness":0.35,"hitRadius":0.03,"dragForce":1}]}]}}}
            """;
        var doc = VrmLoader.LoadFromBytes(GlbContainer.Write(json, []));
        var chain = doc.SpringBoneChains.Single();
        Check(chain.CenterNodeIndex == 0 && chain.Joints is [{ DragForce: 0, Stiffness: 2 }, { DragForce: 1, Stiffness: .35f }],
            "per-joint spring settings collapsed to first joint");
        Check(!doc.Materials[0].IsUnlit, "fallback extension bypassed MToon");
        var pose = new AvatarPose(doc);
        var neutral = new AvatarPose(doc);
        pose.SetExpressionWeight("happy", .5f);
        pose.ResolveMorphWeights();
        pose.ResolveMorphWeights();
        var colors = pose.GetMaterial(0, doc.Materials[0]);
        Check(colors.BaseColorFactor.Y == .5f && colors.TextureTransform == new Vector4(.75f, .75f, 0, .1f) &&
              neutral.GetMaterial(0, doc.Materials[0]).BaseColorFactor == Vector4.One, "material leaked between poses or frames");
        pose.ApplyAnimationLookAtDegrees(15, 0);
        pose.EvaluateWorldMatrices();
        Check(pose.LocalRotations[1] == Quaternion.Identity && pose.GetNodeWorldPosition(2) == neutral.GetNodeWorldPosition(2),
            "VRMA lookAt moved an already animated head");
        var leftYaw = 2f * MathF.Asin(pose.LocalRotations[2].Y) * VrmMath.RadToDeg;
        var rightYaw = 2f * MathF.Asin(pose.LocalRotations[3].Y) * VrmMath.RadToDeg;
        Check(Math.Abs(leftYaw - 15f / 9) < 1e-4 && Math.Abs(rightYaw - 3.75f) < 1e-4, "range map not applied");
        var rig = new AvatarRuntime(doc) { AmbientWind = Vector3.Zero, EnableSubtleBreathing = false };
        rig.Pose.RootPosition = new(2, 0, 1);
        rig.Step(1f / 60);
        Check(Math.Abs(rig.Pose.LocalRotations[4].W) > .9999f, "center movement introduced spring impulse");
    }

    public static void ExpressionGaze()
    {
        const string model = """
            {"asset":{"version":"2.0"},"scene":0,"scenes":[{"nodes":[0]}],"nodes":[{"name":"head"}],
             "extensions":{"VRMC_vrm":{"specVersion":"1.0","humanoid":{"humanBones":{"head":{"node":0}}},
               "lookAt":{"type":"expression","rangeMapHorizontalOuter":{"inputMaxValue":60,"outputScale":1}},
               "expressions":{"preset":{"lookLeft":{},"lookRight":{},"happy":{"overrideLookAt":"blend"}}}}}}
            """;
        var c = new CharacterController(VrmLoader.LoadFromBytes(GlbContainer.Write(model, [])));
        var pose = c.Runtime.Pose;
        var q = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 30f * VrmMath.DegToRad);
        var clip = new VrmAnimationClip { Name = "eye", IsVrma = true, Duration = 1,
            Channels = [new VrmAnimationChannel { Kind = VrmAnimationChannelKind.LookAt,
                Path = VrmAnimationPath.Rotation, ComponentStride = 4, InputTimes = [0], OutputValues = [q.X, q.Y, q.Z, q.W] }] };
        c.MotionMixer.CrossFadeBase(clip, 0);
        c.Step(1f / 60f);
        Check(Math.Abs(pose.GetResolvedExpressionWeight("lookLeft") - .5f) < 1e-5, "host layer erased expression gaze");
        c.Drive.BeginTurn(1, 1);
        c.Drive.Submit(new(1, 1, "face", 1, 0) { Priority = 245, Expressions = [new("happy", .5f)] });
        c.Step(1f / 60f);
        Check(Math.Abs(pose.GetResolvedExpressionWeight("lookLeft") - .25f) < 1e-5, "lookAt attenuation not applied exactly once");
        c.MotionMixer.Clear();
        c.Step(1f / 60f);
        Check(pose.GetResolvedExpressionWeight("lookLeft") == 0, "gaze leaked across frames");
        c.LookAtNormalized(-.7f, 0);
        for (var i = 0; i < 30; i++) c.Step(1f / 60f);
        Check(pose.GetResolvedExpressionWeight("lookRight") > .2f, "live gaze did not use expression-only rig");
    }

    public static void RestRelativeHips()
    {
        const string source = """
        {"asset":{"version":"2.0"},"scene":0,"scenes":[{"nodes":[0]}],
         "nodes":[{"translation":[0,2,0],"children":[1]},{"name":"neck","rotation":[0,0.70710678,0,0.70710678]}],
         "buffers":[{"byteLength":32}],"bufferViews":[{"buffer":0,"byteLength":32}],
         "accessors":[{"bufferView":0,"componentType":5126,"count":1,"type":"SCALAR"},
                      {"bufferView":0,"byteOffset":4,"componentType":5126,"count":1,"type":"VEC3"},
                      {"bufferView":0,"byteOffset":16,"componentType":5126,"count":1,"type":"VEC4"}],
         "animations":[{"samplers":[{"input":0,"output":1},{"input":0,"output":2}],"channels":[
           {"sampler":0,"target":{"node":0,"path":"translation"}},
           {"sampler":1,"target":{"node":1,"path":"rotation"}},
           {"sampler":0,"target":{"node":1,"path":"translation"}}]}],
         "extensions":{"VRMC_vrm_animation":{"specVersion":"1.0","humanoid":{"humanBones":{"hips":{"node":0},"neck":{"node":1}}}}}}
        """;
        using var ms = new MemoryStream();
        using var writer = new BinaryWriter(ms);
        foreach (var v in new[] { 0f, .4f, 2.2f, 0f, 0f, .70710678f, 0f, .70710678f }) writer.Write(v);
        var clip = VrmLoader.LoadAnimationsFromBytes(GlbContainer.Write(source, ms.ToArray())).Single();
        var target = ProceduralAvatarBuilder.CreateCyberIdolTestAvatar();
        var pose = new AvatarPose(target);
        var hips = target.HumanoidBones[HumanoidBone.Hips];
        var neck = target.HumanoidBones[HumanoidBone.Neck];
        var issues = new List<VrmDiagnostic>();
        AnimationSampler.SampleInto(pose, clip, 0, diagnostics: issues);
        var rest = target.Nodes[hips].LocalTranslation;
        Check(Vector3.Distance(pose.LocalTranslations[hips], rest + new Vector3(.2f, .1f, 0) * rest.Y) < 1e-5f,
            "imported absolute source hips height");
        Check(MathF.Abs(Quaternion.Dot(pose.LocalRotations[neck], target.Nodes[neck].LocalRotation)) > .9999f,
            "neutral source rotation should be neutral on the target");
        Check(issues.Any(d => d.Code == "unsupported_vrma_humanoid_path") && pose.LocalTranslations[neck] == target.Nodes[neck].LocalTranslation,
            "non-hips translation was not rejected");
    }

    public static void ExpressionFades()
    {
        var c = new CharacterController(ProceduralAvatarBuilder.CreateCyberIdolTestAvatar());
        var clip = new VrmAnimationClip
        {
            Name = "smile", Duration = 2, IsVrma = true, Channels = [new VrmAnimationChannel
            {
                Kind = VrmAnimationChannelKind.Expression, ExpressionName = "happy", Path = VrmAnimationPath.Translation,
                InputTimes = [0, 2], OutputValues = [1, 0, 0, 1, 0, 0], ComponentStride = 3
            }]
        };
        c.MotionMixer.CrossFadeBase(clip, 0);
        c.Step(1f / 60);
        c.MotionMixer.CrossFadeBase(null, 1);
        for (int i = 0; i < 30; i++) c.Step(1f / 60);
        var pose = c.Runtime.Pose;
        Check(Math.Abs(pose.GetAnimationExpressionWeight("happy") - .5f) < .0001f, "expression ignored base fade");
        c.MotionMixer.CrossFadeBase(clip, 1);
        c.Step(1f / 60);
        Check(Math.Abs(pose.GetAnimationExpressionWeight("happy") - .5f) < .01f, "expression interrupted from wrong base");
        c.Drive.BeginTurn(1, 1);
        c.Drive.Submit(new(1, 1, "quiet", 1, 0) { Priority = 200, Expressions = [new("happy", 0)] });
        c.Step(1f / 60);
        Check(pose.GetExpressionWeight("happy") == 0, "explicit zero failed to mask active animation");
        c.Drive.Cancel(1, 1);
        for (int i = 0; i < 12; i++) c.Step(1f / 60);
        Check(pose.GetExpressionWeight("happy") > .5f, "lease release did not return to animation");
    }
}

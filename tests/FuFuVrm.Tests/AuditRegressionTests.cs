using System.Numerics;
using FuFuVrm;
using FuFuVrm.Avalonia;
using FuFuVrm.MToon;
using FuFuVrm.SpringBone;
using FuFuVrm.Stage;

internal static class AuditRegressionTests
{
    public static void Run()
    {
        SpringBoneExtendedCollidersLimitsAndUnknownSkipped();
        Vrm0BranchedLeafPreservedAndLongChain();
        MToonBlackRimPreservedAndPlainGltfUntouched();
        Vrm0MaterialValuesBlendModeAndUnlit();
        HitTesterVrm0ForwardFaceAndLiveHead();
        TwoBoneIkVrm0PoleMicroScaleAndRelease();
        LookAtSubtractedNeckHeadAndOffset();
        SpeechPinyinUmlautAndNfd();
        ElectroSynthVolumeCacheAndNaN();
        ProceduralOutlinesInMetresAndGpuBoneBudget();
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void Near(float actual, float expected, float tol, string label)
    {
        if (!float.IsFinite(actual) || MathF.Abs(actual - expected) > tol)
            throw new InvalidOperationException($"{label}: expected {expected} ± {tol}, actual {actual}");
    }

    private static void SpringBoneExtendedCollidersLimitsAndUnknownSkipped()
    {
        const string json = """
            {
              "asset":{"version":"2.0"},
              "nodes":[{"name":"Root"},{"name":"Head","children":[2]},{"name":"Tail","translation":[0,-0.2,0]}],
              "extensions":{
                "VRMC_springBone":{
                  "colliders":[
                    {"node":1,"shape":{"unknownFutureShape":{"radius":0.5}}},
                    {"node":1,"extensions":{"VRMC_springBone_extended_collider":{"shape":{"plane":{"offset":[0,0,0],"normal":[0,1,0]}}}}},
                    {"node":1,"extensions":{"VRMC_springBone_extended_collider":{"shape":{"sphere":{"offset":[0,0,0],"radius":0.4,"inside":true}}}}},
                    {"node":1,"extensions":{"VRMC_springBone_extended_collider":{"shape":{"capsule":{"offset":[0,0,0],"tail":[0,0.3,0],"radius":0.2,"inside":true}}}}}
                  ],
                  "colliderGroups":[{"colliders":[0,1,2,3]}],
                  "springs":[{
                    "name":"Limited",
                    "joints":[
                      {"node":1,"stiffness":1.0,"extensions":{"VRMC_springBone_limit":{"limit":{"cone":{"rotation":[0,0,0,1],"angle":0.5}}}}},
                      {"node":2}
                    ],
                    "colliderGroups":[0]
                  }]
                }
              }
            }
            """;
        var doc = VrmLoader.LoadFromBytes(GlbContainer.Write(json, []));
        Check(doc.Colliders.Count == 3, $"Expected 3 supported colliders (unknown skipped), got {doc.Colliders.Count}");
        Check(doc.Colliders[0].Shape == VrmColliderShape.Plane, "Expected Plane extended collider.");
        Check(doc.Colliders[1].Shape == VrmColliderShape.SphereInside, "Expected SphereInside extended collider.");
        Check(doc.Colliders[2].Shape == VrmColliderShape.CapsuleInside, "Expected CapsuleInside extended collider.");
        Check(doc.SpringBoneChains.Count == 1, "Expected 1 spring chain.");
        Check(doc.SpringBoneChains[0].ColliderIndices.SequenceEqual([0, 1, 2]),
            $"Remapped collider indices mismatch: [{string.Join(",", doc.SpringBoneChains[0].ColliderIndices)}]");
        Check(doc.SpringBoneChains[0].Joints[0].AngleLimit.Kind == AngleLimitKind.Cone, "Expected Cone angle limit parsed.");
        Near(doc.SpringBoneChains[0].Joints[0].AngleLimit.Limit1, 0.5f, 1e-4f, "Cone limit angle");
    }

    private static void Vrm0BranchedLeafPreservedAndLongChain()
    {
        // Build a 70-node linear chain (beyond old 64-step cap) plus a mid-branch leaf.
        var nodes = new List<string>();
        for (var i = 0; i < 70; i++)
        {
            if (i == 1) nodes.Add("""{"name":"Branch","children":[2,70],"translation":[0,-0.02,0]}""");
            else if (i < 69) nodes.Add($$"""{"name":"N{{i}}","children":[{{i + 1}}],"translation":[0,-0.02,0]}""");
            else nodes.Add("""{"name":"Tip","translation":[0,-0.02,0]}""");
        }
        nodes.Add("""{"name":"SideLeaf","translation":[0.1,-0.02,0]}""");
        var json = """{"asset":{"version":"2.0"},"nodes":["""
            + string.Join(",", nodes)
            + """],"extensions":{"VRM":{"secondaryAnimation":{"boneGroups":[{"comment":"Long","bones":[0]}]}}}}""";
        var doc = VrmLoader.LoadFromBytes(GlbContainer.Write(json, []));
        Check(doc.SpringBoneChains.Any(c => c.JointNodeIndices.Contains(70)), "Mid-branch leaf node 70 was dropped.");
        Check(doc.SpringBoneChains.Any(c => c.JointNodeIndices.Contains(69)), "Long chain >64 nodes was truncated.");
    }

    private static void MToonBlackRimPreservedAndPlainGltfUntouched()
    {
        const string json = """
            {
              "asset":{"version":"2.0"},
              "nodes":[{"name":"Root"}],
              "materials":[
                {"name":"PlainGltf","pbrMetallicRoughness":{"baseColorFactor":[0.5,0.6,0.7,1.0]}},
                {"name":"MToonBlackRim","extensions":{"VRMC_materials_mtoon":{
                  "specVersion":"1.0",
                  "parametricRimColorFactor":[0,0,0],
                  "outlineWidthMode":"worldCoordinates",
                  "outlineWidthFactor":0.0025,
                  "shadingShiftFactor":-0.2,
                  "shadingToonyFactor":0.85,
                  "giEqualizationFactor":0.6
                }}}
              ]
            }
            """;
        var doc = VrmLoader.LoadFromBytes(GlbContainer.Write(json, []));
        var plain = doc.Materials[0];
        Check(!plain.IsMToon && plain.OutlineWidthMode == MToonOutlineWidthMode.None && plain.OutlineWidth == 0f,
            "Plain glTF material must not get fake MToon outline defaults.");
        Check(plain.RimColorFactor == Vector3.Zero, "Plain glTF material must keep zero rim color.");

        var mtoon = doc.Materials[1];
        Check(mtoon.IsMToon, "MToon material must set IsMToon=true.");
        Check(mtoon.RimColorFactor == Vector3.Zero, "Explicit black (0,0,0) rim color must not be overwritten.");
        Near(mtoon.OutlineWidth, 0.0025f, 1e-6f, "MToon 1.0 outline width");
        Near(mtoon.ShadingShiftFactor, -0.2f, 1e-5f, "MToon shadingShiftFactor");
        Near(mtoon.ShadingToonyFactor, 0.85f, 1e-5f, "MToon shadingToonyFactor");
        Near(mtoon.GiEqualizationFactor, 0.6f, 1e-5f, "MToon giEqualizationFactor");
    }

    private static void Vrm0MaterialValuesBlendModeAndUnlit()
    {
        const string json = """
            {
              "asset":{"version":"2.0"},
              "nodes":[{"name":"Root"}],
              "materials":[{"name":"Cutout"},{"name":"UnlitCutout"},{"name":"BlackRim0"}],
              "extensions":{
                "VRM":{
                  "materialProperties":[
                    {"name":"Cutout","shader":"VRM/MToon","floatProperties":{"_BlendMode":1,"_Cutoff":0.42,"_OutlineWidthMode":1,"_OutlineWidth":0.5}},
                    {"name":"UnlitCutout","shader":"VRM/UnlitCutout","floatProperties":{"_Cutoff":0.35}},
                    {"name":"BlackRim0","shader":"VRM/MToon","vectorProperties":{"_RimColor":[0,0,0,1]}}
                  ],
                  "blendShapeMaster":{
                    "blendShapeGroups":[
                      {"name":"BlinkUV","presetName":"blink","materialValues":[
                        {"materialName":"Cutout","propertyName":"_MainTex_ST","targetValue":[1,0.5,0,0.25]}
                      ]}
                    ]
                  }
                }
              }
            }
            """;
        var doc = VrmLoader.LoadFromBytes(GlbContainer.Write(json, []));
        Check(doc.Materials[0].AlphaMode == VrmAlphaMode.Mask, "VRM 0.x _BlendMode=1 must parse as Mask.");
        Near(doc.Materials[0].AlphaCutoff, 0.42f, 1e-4f, "VRM 0.x _Cutoff");
        Near(doc.Materials[0].OutlineWidth, 0.005f, 1e-5f, "VRM 0.x outline width converts via x0.01");
        Check(doc.Materials[1].IsUnlit && doc.Materials[1].AlphaMode == VrmAlphaMode.Mask, "VRM/UnlitCutout must be unlit + Mask.");
        Check(doc.Materials[2].RimColorFactor == Vector3.Zero, "VRM 0.x black _RimColor must be preserved.");
        Check(doc.Expressions.TryGetValue("blink", out var blink) && blink.MaterialBindings.Count > 0,
            "VRM 0.x blendShapeMaster.materialValues must bind onto expressions.");
    }

    private static void HitTesterVrm0ForwardFaceAndLiveHead()
    {
        var baseDoc = ProceduralAvatarBuilder.CreateCyberIdolTestAvatar();
        var vrm0Doc = new VrmDocument
        {
            Metadata = new("V0", "1", "Test", "MIT", VrmSpecVersion.Vrm0),
            Nodes = baseDoc.Nodes,
            RootNodeIndices = baseDoc.RootNodeIndices,
            Meshes = baseDoc.Meshes,
            Skins = baseDoc.Skins,
            Materials = baseDoc.Materials,
            Textures = baseDoc.Textures,
            HumanoidBones = baseDoc.HumanoidBones,
            Expressions = baseDoc.Expressions,
            Colliders = baseDoc.Colliders,
            SpringBoneChains = baseDoc.SpringBoneChains
        };
        var pose = new AvatarPose(vrm0Doc);
        Check(pose.TryGetHumanoidWorldPosition(HumanoidBone.Head, out var head), "Missing head.");
        // AvatarPose initializes VRM 0.x RootYawRadians = DefaultForwardYawRadians (PI) so it faces +Z.
        // A ray from +Z hits Face; a ray from behind (-Z) hits Head.
        var frontHit = CharacterHitTester.HitTestRay(pose, head + new Vector3(0f, 0.05f, +1f), -Vector3.UnitZ);
        var backHit = CharacterHitTester.HitTestRay(pose, head + new Vector3(0f, 0.05f, -1f), Vector3.UnitZ);
        Check(frontHit.Hit && frontHit.Part == CharacterHitPart.Face, $"Expected VRM 0.x face hit from +Z, got {frontHit.Part}.");
        Check(backHit.Hit && backHit.Part == CharacterHitPart.Head, $"Expected VRM 0.x head hit from -Z, got {backHit.Part}.");

        // Rotating head +90° around Y moves Face hemisphere to +X.
        pose.LocalRotations[vrm0Doc.HumanoidBones[HumanoidBone.Head]] = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI * 0.5f);
        pose.EvaluateWorldMatrices();
        var turnedHit = CharacterHitTester.HitTestRay(pose, head + new Vector3(+1f, 0.05f, 0f), -Vector3.UnitX);
        Check(turnedHit.Hit && turnedHit.Part == CharacterHitPart.Face, $"Expected rotated head face hit from +X, got {turnedHit.Part}.");
    }

    private static void TwoBoneIkVrm0PoleMicroScaleAndRelease()
    {
        var doc = ProceduralAvatarBuilder.CreateCyberIdolTestAvatar();
        var pose = new AvatarPose(doc);
        pose.RootScale = 0.05f; // tiny 8cm tall figurine
        pose.EvaluateWorldMatrices();
        Check(doc.TryGetHumanoidNode(HumanoidBone.LeftUpperArm, out var u), "Missing LeftUpperArm.");
        Check(doc.TryGetHumanoidNode(HumanoidBone.LeftHand, out var h), "Missing LeftHand.");
        var shoulder = pose.GetNodeWorldPosition(u);
        var target = shoulder + new Vector3(0.009f, 0.002f, 0.014f);
        Check(TwoBoneIkSolver.SolveArm(pose, ArmSide.Left, target, 1f), "Micro-scale 2-bone IK failed.");
        var err = Vector3.Distance(pose.GetNodeWorldPosition(h), target);
        Check(err < 0.002f, $"Micro-scale 2-bone IK error too high: {err}");

        var solver = new ArmReachState();
        solver.SetTarget(target, 1f, new Vector3(0f, 1f, 0f));
        solver.Release();
        Check(solver.PoleHintWorld is null, "Release() must clear PoleHintWorld.");
    }

    private static void LookAtSubtractedNeckHeadAndOffset()
    {
        var doc = ProceduralAvatarBuilder.CreateCyberIdolTestAvatar();
        var pose = new AvatarPose(doc);
        var solver = new LookAtSolver();
        solver.SetWorldTarget(pose, new Vector3(1.5f, 1.5f, 1.5f));
        for (var i = 0; i < 60; i++)
        {
            pose.ResetToRestPose();
            solver.StepAndApply(pose, 1f / 60f);
        }
        // Combined neck+head+eye yaw must not overshoot target yaw (~45 deg) by 150%.
        Check(solver.CurrentYawDegrees is > 20f and < 55f,
            $"LookAt yaw out of sane non-overshooting bounds: {solver.CurrentYawDegrees}");
    }

    private static void SpeechPinyinUmlautAndNfd()
    {
        var umlaut = SpeechPinyin.MapSyllable("yü");
        var normalizedV = SpeechPinyin.MapSyllable("yu");
        Check(umlaut == SpeechPinyin.VowelOu && umlaut == normalizedV, $"Expected yü ({umlaut}) == yu ({normalizedV}) == ou.");
        // NFD form of "lǘ" with combining diaeresis (U+0308) + combining acute accent (U+0301).
        var nfd = SpeechPinyin.MapSyllable("lu\u0308\u0301");
        Check(nfd == SpeechPinyin.MapSyllable("lv2"), $"Expected NFD lu\\u0308\\u0301 ({nfd}) == lv2.");
    }

    private static void ElectroSynthVolumeCacheAndNaN()
    {
        using var synth = new ElectroSynthAudio();
        synth.MasterVolume = 0.2f;
        var quiet = synth.GetOrGenerate(SynthCue.Click, 0);
        synth.MasterVolume = 0.9f;
        var loud = synth.GetOrGenerate(SynthCue.Click, 0);
        Check(!ReferenceEquals(quiet, loud), "ElectroSynthAudio cache must distinguish volumes.");
        var quietPeak = MaxSample(quiet);
        var loudPeak = MaxSample(loud);
        Check(loudPeak > quietPeak * 2, $"Loud peak ({loudPeak}) should exceed quiet peak ({quietPeak}).");

        var nanWav = ElectroSynthAudio.GeneratePcmWav(SynthCue.Click, 0, float.NaN);
        Check(MaxSample(nanWav) == 0, "NaN volume must synthesize silence.");
    }

    private static int MaxSample(byte[] wav)
    {
        var peak = 0;
        for (var i = 44; i + 1 < wav.Length; i += 2)
            peak = Math.Max(peak, Math.Abs(System.Buffers.Binary.BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(i, 2))));
        return peak;
    }

    private static void ProceduralOutlinesInMetresAndGpuBoneBudget()
    {
        var avatar = ProceduralAvatarBuilder.CreateCyberIdolTestAvatar();
        foreach (var mat in avatar.Materials)
        {
            Check(mat.OutlineWidthMode == MToonOutlineWidthMode.WorldCoordinates,
                $"Procedural material {mat.Name} must use WorldCoordinates outline mode.");
            Check(mat.OutlineWidth is > 1e-4f and < 0.01f,
                $"Procedural material {mat.Name} outline width must be in realistic metres, got {mat.OutlineWidth}.");
        }
        // 52 matrices * 4 vec4 = 208 vec4, leaving headroom for ~40 scalar/vec/mat uniforms under the 256-vec4 GLES 3.0 minimum.
        Check(ToonShaderSource.MaxGpuBones == 52, $"Expected MaxGpuBones=52, got {ToonShaderSource.MaxGpuBones}.");
    }
}

using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using FuFuVrm;
using FuFuVrm.Avalonia;
using FuFuVrm.Stage;
using SkiaSharp;

if (args.Length != 0)
{
    if (args is ["--device-soak", _] or ["--device-soak" or "--replay-soak", _, _, _])
    {
        PlaybackSoak.Run(int.Parse(args[1], System.Globalization.CultureInfo.InvariantCulture),
            args[0] == "--device-soak", args.ElementAtOrDefault(2), args.ElementAtOrDefault(3));
        return 0;
    }
    Console.Error.WriteLine("Expected no args, --device-soak seconds [model.vrm clip.vrma], or --replay-soak seconds model.vrm clip.vrma");
    return 2;
}

var tests = new List<(string Name, Action Run)>
{
    ("Actions_DailyMotionCatalog", CharacterActionTests.Catalog),
    ("Actions_LoopReturnInterruptAndReplay", CharacterActionTests.Transitions),
    ("Actions_RigAdaptationAndExternalTakeover", CharacterActionTests.RigAdaptation),
    ("Actions_PlantedSitAndInterruptedStand", CharacterActionTests.PlantedInterruptions),
    ("Actions_SequenceTimingAndCancellation", CharacterActionTests.Sequences),
    ("Actions_Vrm0RotatedBindFrames", CharacterActionTests.RotatedBindFrames),
    ("Manifest_StrictAndReportedFallback", DriveAcceptanceTests.ManifestIdentity),
    ("Drive_NonFiniteIsolationAndRecovery", DriveAcceptanceTests.NonFiniteIsolation),
    ("Drive_MaskedReflexAndLeaseRelease", DriveAcceptanceTests.LayerArbitration),
    ("Drive_ReorderCancelReconnectTimeoutAndBackpressure", DriveAcceptanceTests.OrderAndTimeout),
    ("Drive_BoundedJsonStdioReplay", DriveAcceptanceTests.StdioReplay),
    ("Drive_UnknownWireJointAndSameSourceInterruption", DriveAcceptanceTests.WireAndTurnBoundaries),
    ("Drive_PlaybackReadStopAndRecovery", DriveAcceptanceTests.PlaybackFaults),
    ("Drive_DeviceProgressDuringPresentationGap", DriveAcceptanceTests.PlaybackAcrossPresentationGap),
    ("Drive_JitterVersusOrderedControlAndFootLeases", DriveAcceptanceTests.JitterAndContacts),
    ("Drive_WorldWeightsGaitTimeoutAndHeading", DriveAcceptanceTests.RootLeaseAndGait),
    ("Format_NonIdentityRestRetarget", SemanticIntegrationTests.RestRelativeHips),
    ("Format_VrmaOffsetHipsAndScaledParents", SemanticIntegrationTests.HipsParentFrames),
    ("Format_Vrm0LookAtRangeAndHeadIsolation", SemanticIntegrationTests.LegacyGaze),
    ("Rendering_MToonTransparentZWriteAndQueue", MaterialRenderingTests.TransparentDepth),
    ("Format_VrmaOverridesConstraintsAndBindings", FormatAcceptanceTests.Run),
    ("Format_AuthoredGazeMaterialAndSpring", SemanticIntegrationTests.AuthoredMappings),
    ("Format_ExpressionOnlyGazeClipAndLive", SemanticIntegrationTests.ExpressionGaze),
    ("Format_SparseExpressionBlendAndRelease", SemanticIntegrationTests.ExpressionFades),
    ("Locomotion_StartStopTurnFootContact", LocomotionTests.Run),
    ("Speech_AnnotatedPlaybackClockAndGaze", FuFuVrm.Tests.SpeechAcceptanceTests.Run),
    ("View_FixedStepCameraAndCaptureGuards", ViewAcceptanceTests.Run),
    ("Rendering_MToonTexturesAndAlpha", MaterialRenderingTests.Run),
    ("Drive_TenMinuteDeterministicPlaybackReplay", PlaybackSoak.Replay),
    ("GlbContainer_RoundTripAndValidation", TestGlbContainer),
    ("VrmLoader_ParsesVrm0BinaryFixture", TestVrm0BinaryFixture),
    ("VrmLoader_ParsesVrm1AndVrmaBinaryFixture", TestVrm1AndVrmaFixture),
    ("Math_OpenGlPerspectiveAndRayRoundTrip", TestOpenGlPerspectiveAndRay),
    ("AvatarPose_TopologicalFkAndIdentityBindSkinning", TestPoseTopologicalFkAndSkinning),
    ("SpringBone_LengthWindAndColliderConstraints", TestSpringBonePhysics),
    ("TwoBoneIk_ReachesTargetAndPreservesBoneLengths", TestTwoBoneIk),
    ("LookAt_RespectsRangeLimitsAndDamping", TestLookAt),
    ("ProceduralAvatar_AndFallback2DRender", TestProceduralAvatarAndFallback),
    ("Shaders_DualDialect_SkslAndSynthAudio", TestShadersPaletteAndAudio),
    ("CharacterMotionMixer_BaseCrossfadeAndOverlayOneShot", TestCharacterMotionMixer),
    ("CharacterMotionMixer_InterruptedMidpointsAnd100Pairs", MotionTransitionTests.MidpointsAndGrid),
    ("CharacterMotionMixer_100ConsecutiveInterruptions", MotionTransitionTests.RepeatedInterruptions),
    ("CharacterMotionMixer_OverlayAndSparseChannels", MotionTransitionTests.OverlayAndSparseChannels),
    ("CharacterMotionMixer_LivePlaybackRetargetAndReset", MotionTransitionTests.PlaybackAndReset),
    ("ExpressionController_BaseTransientMoodAndAliasResolution", TestExpressionController),
    ("LipSync_AudioRmsAndStreamingTextVisemes", TestLipSyncController),
    ("CharacterHitTester_PartHitAndTransparentMiss", TestCharacterHitTester),
    ("AutoFrame_FullBodyUpperBodyBustAndManifestRoundTrip", TestAutoFrameAndManifest),
    ("CharacterController_MovementVelocityAndPhysicsImpulse", TestCharacterControllerInertia),
    ("VrmLoader_ParsesSparseMorphAccessor", TestSparseMorphAccessor),
    ("VrmLoader_ExpandsBranchedVrm0SpringBones", TestBranchedVrm0SpringBones),
    ("AnimationSampler_RetargetsRestPoseVrm0FlipAndWeights", TestVrmaRestPoseRetargetAndWeights),
    ("AvatarSimulationClock_FixedStepCatchUpAndTelemetry", AvatarSimulationClockTests.Run),
    ("AvatarSimulationClock_ReplayAt30_60_144Hz", AvatarReplayTests.PresentationRates),
    ("AvatarSimulationClock_Replay100msPauseWithAndWithoutDrop", AvatarReplayTests.PauseAndCatchUp),
    ("Audit_RegressionsAndExtendedSpec", AuditRegressionTests.Run)
};
UniVrmParityTests.RegisterAll((name, body) => tests.Add((name, body)));
FuFuVrm.Tests.Spec.SpecSuiteTests.RunAll((name, body) => tests.Add((name, body)));

var failed = 0;
foreach (var (name, run) in tests)
{
    try
    {
        run();
        Console.WriteLine($"PASS  {name}");
    }
    catch (Exception ex)
    {
        failed++;
        Console.Error.WriteLine($"FAIL  {name}: {ex.Message}\n{ex}");
    }
}

Console.WriteLine($"FuFuVrm.Tests summary: {tests.Count - failed}/{tests.Count} passed.");
return failed == 0 ? 0 : 1;

static void Assert(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

static void AssertNear(float actual, float expected, float tolerance, string label)
{
    if (!float.IsFinite(actual) || MathF.Abs(actual - expected) > tolerance)
        throw new InvalidOperationException($"{label}: expected {expected} ± {tolerance}, actual {actual}");
}

static void TestGlbContainer()
{
    var payload = new byte[] { 1, 2, 3, 4, 5 }; // intentional non-4-byte length to verify 4-byte padding
    var glb = GlbContainer.Write("""{"asset":{"version":"2.0"}}""", payload);
    Assert(glb.Length % 4 == 0, "GLB output must be 4-byte aligned.");

    var chunks = GlbContainer.Read(glb);
    var json = Encoding.UTF8.GetString(chunks.JsonUtf8).Trim();
    Assert(json == """{"asset":{"version":"2.0"}}""", $"Unexpected JSON chunk: {json}");
    Assert(chunks.BinaryBuffer.Length >= payload.Length, "BIN chunk shorter than source.");
    for (var i = 0; i < payload.Length; i++)
        Assert(chunks.BinaryBuffer[i] == payload[i], $"BIN byte mismatch at {i}");

    var threwBadMagic = false;
    try { GlbContainer.Read(new byte[32]); }
    catch (InvalidDataException) { threwBadMagic = true; }
    Assert(threwBadMagic, "Invalid magic must throw InvalidDataException.");
}

static void TestVrm0BinaryFixture()
{
    // Build a real binary GLB with 3 vertices, 1 triangle, 2 skinned nodes, morph target, VRM 0.x extensions.
    using var bin = new MemoryStream();
    void WriteFloats(params float[] values)
    {
        Span<byte> buf = stackalloc byte[4];
        foreach (var v in values)
        {
            BinaryPrimitives.WriteSingleLittleEndian(buf, v);
            bin.Write(buf);
        }
    }
    void WriteUShorts(params ushort[] values)
    {
        Span<byte> buf = stackalloc byte[2];
        foreach (var v in values)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(buf, v);
            bin.Write(buf);
        }
    }
    void Align4()
    {
        while (bin.Length % 4 != 0) bin.WriteByte(0);
    }

    var posOff = (int)bin.Length;
    WriteFloats(0, 0, 0, 1, 0, 0, 0, 1, 0);
    var posLen = (int)bin.Length - posOff;

    var idxOff = (int)bin.Length;
    WriteUShorts(0, 1, 2);
    var idxLen = (int)bin.Length - idxOff;
    Align4();

    var morphOff = (int)bin.Length;
    WriteFloats(0, 0.2f, 0, 0, 0.2f, 0, 0, 0.2f, 0);
    var morphLen = (int)bin.Length - morphOff;

    var ibmOff = (int)bin.Length;
    // Two identity inverse bind matrices (32 floats).
    WriteFloats(
        1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1,
        1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, -0.5f, 0, 1);
    var ibmLen = (int)bin.Length - ibmOff;

    var binBytes = bin.ToArray();
    var json = $$"""
    {
      "asset": { "version": "2.0" },
      "scene": 0,
      "scenes": [ { "nodes": [0] } ],
      "nodes": [
        { "name": "Hips", "children": [1], "mesh": 0, "skin": 0 },
        { "name": "Head", "translation": [0, 0.5, 0], "children": [2] },
        { "name": "HairTip", "translation": [0, -0.3, 0] }
      ],
      "skins": [ { "joints": [0, 1], "inverseBindMatrices": 3 } ],
      "materials": [ { "name": "MikuMat", "pbrMetallicRoughness": { "baseColorFactor": [0.2, 0.8, 0.75, 1.0] } } ],
      "meshes": [
        {
          "name": "Body",
          "primitives": [
            {
              "attributes": { "POSITION": 0 },
              "indices": 1,
              "material": 0,
              "targets": [ { "POSITION": 2 } ]
            }
          ]
        }
      ],
      "buffers": [ { "byteLength": {{binBytes.Length}} } ],
      "bufferViews": [
        { "buffer": 0, "byteOffset": {{posOff}}, "byteLength": {{posLen}} },
        { "buffer": 0, "byteOffset": {{idxOff}}, "byteLength": {{idxLen}} },
        { "buffer": 0, "byteOffset": {{morphOff}}, "byteLength": {{morphLen}} },
        { "buffer": 0, "byteOffset": {{ibmOff}}, "byteLength": {{ibmLen}} }
      ],
      "accessors": [
        { "bufferView": 0, "componentType": 5126, "count": 3, "type": "VEC3" },
        { "bufferView": 1, "componentType": 5123, "count": 3, "type": "SCALAR" },
        { "bufferView": 2, "componentType": 5126, "count": 3, "type": "VEC3" },
        { "bufferView": 3, "componentType": 5126, "count": 2, "type": "MAT4" }
      ],
      "extensions": {
        "VRM": {
          "meta": { "title": "TestMiku0", "version": "1.0", "author": "UnitTest", "licenseName": "NonCommercial" },
          "humanoid": {
            "humanBones": [
              { "bone": "hips", "node": 0 },
              { "bone": "head", "node": 1 }
            ]
          },
          "blendShapeMaster": {
            "blendShapeGroups": [
              { "name": "Joy", "presetName": "joy", "binds": [ { "mesh": 0, "index": 0, "weight": 80 } ] }
            ]
          },
          "secondaryAnimation": {
            "colliderGroups": [
              { "node": 1, "colliders": [ { "offset": { "x": 0, "y": 0, "z": 0 }, "radius": 0.12 } ] }
            ],
            "boneGroups": [
              { "comment": "Hair0", "stiffness": 0.9, "gravityPower": 0.4, "dragForce": 0.35, "hitRadius": 0.02, "bones": [1], "colliderGroups": [0] }
            ]
          },
          "materialProperties": [
            { "vectorProperties": { "_ShadeColor": [0.1, 0.4, 0.5, 1.0] }, "floatProperties": { "_OutlineWidthMode": 1, "_OutlineWidth": 0.6 } }
          ]
        }
      }
    }
    """;

    var doc = VrmLoader.LoadFromBytes(GlbContainer.Write(json, binBytes));
    Assert(doc.Metadata.SpecVersion == VrmSpecVersion.Vrm0, "Should detect VRM 0.x spec.");
    Assert(doc.Metadata.Title == "TestMiku0", "VRM 0.x title mismatch.");
    AssertNear(doc.DefaultForwardYawRadians, MathF.PI, 1e-4f, "VRM 0.x forward yaw should be PI.");
    Assert(doc.TryGetHumanoidNode(HumanoidBone.Head, out var headNode) && headNode == 1, "VRM 0.x head bone mapping failed.");
    Assert(doc.Expressions.TryGetValue("happy", out var happyExpr) && happyExpr is not null && happyExpr.MorphBindings.Count == 1, "VRM 0.x 'joy' preset should normalize to 'happy'.");
    AssertNear(happyExpr!.MorphBindings[0].Weight, 0.8f, 1e-4f, "VRM 0.x morph weight (0..100) should normalize to 0..1.");
    Assert(doc.SpringBoneChains.Count == 1 && doc.SpringBoneChains[0].JointNodeIndices.SequenceEqual([1, 2]), "VRM 0.x spring chain expansion failed.");
    Assert(doc.Colliders.Count == 1 && doc.Colliders[0].Shape == VrmColliderShape.Sphere, "VRM 0.x collider parsing failed.");
    AssertNear(doc.Materials[0].ShadeColorFactor.X, 0.1f, 1e-4f, "VRM 0.x MToon shade color override failed.");
}

static void TestVrm1AndVrmaFixture()
{
    // Build VRM 1.0 + VRMA rotation animation clip targeting humanoid Head bone.
    using var bin = new MemoryStream();
    void WriteFloats(params float[] values)
    {
        Span<byte> buf = stackalloc byte[4];
        foreach (var v in values)
        {
            BinaryPrimitives.WriteSingleLittleEndian(buf, v);
            bin.Write(buf);
        }
    }

    var timesOff = (int)bin.Length;
    WriteFloats(0f, 1f);
    var timesLen = (int)bin.Length - timesOff;

    var q1 = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.6f);
    var rotsOff = (int)bin.Length;
    WriteFloats(0, 0, 0, 1, q1.X, q1.Y, q1.Z, q1.W);
    var rotsLen = (int)bin.Length - rotsOff;

    var binBytes = bin.ToArray();
    var json = $$"""
    {
      "asset": { "version": "2.0" },
      "scene": 0,
      "scenes": [ { "nodes": [0] } ],
      "nodes": [
        { "name": "Root", "children": [1] },
        { "name": "Head", "translation": [0, 1.4, 0], "children": [2] },
        { "name": "Tail", "translation": [0, -0.25, 0] }
      ],
      "buffers": [ { "byteLength": {{binBytes.Length}} } ],
      "bufferViews": [
        { "buffer": 0, "byteOffset": {{timesOff}}, "byteLength": {{timesLen}} },
        { "buffer": 0, "byteOffset": {{rotsOff}}, "byteLength": {{rotsLen}} }
      ],
      "accessors": [
        { "bufferView": 0, "componentType": 5126, "count": 2, "type": "SCALAR" },
        { "bufferView": 1, "componentType": 5126, "count": 2, "type": "VEC4" }
      ],
      "animations": [
        {
          "name": "HeadTurn",
          "samplers": [ { "input": 0, "output": 1, "interpolation": "LINEAR" } ],
          "channels": [ { "sampler": 0, "target": { "node": 1, "path": "rotation" } } ]
        }
      ],
      "extensions": {
        "VRMC_vrm": {
          "specVersion": "1.0",
          "meta": { "name": "TestMiku1", "authors": ["FuFu"], "licenseUrl": "https://vrm.dev" },
          "humanoid": { "humanBones": { "head": { "node": 1 } } },
          "lookAt": { "rangeMapHorizontalOuter": { "outputScale": 25.0 } }
        },
        "VRMC_springBone": {
          "colliders": [ { "node": 1, "shape": { "capsule": { "offset": [0, 0, 0], "tail": [0, -0.2, 0], "radius": 0.1 } } } ],
          "colliderGroups": [ { "colliders": [0] } ],
          "springs": [ { "name": "Twin1", "joints": [ { "node": 1, "stiffness": 0.7 }, { "node": 2 } ], "colliderGroups": [0] } ]
        }
      }
    }
    """;

    var doc = VrmLoader.LoadFromBytes(GlbContainer.Write(json, binBytes));
    Assert(doc.Metadata.SpecVersion == VrmSpecVersion.Vrm1, "Should detect VRM 1.0 spec.");
    AssertNear(doc.DefaultForwardYawRadians, 0f, 1e-4f, "VRM 1.0 forward yaw should be 0.");
    Assert(doc.Colliders.Count == 1 && doc.Colliders[0].Shape == VrmColliderShape.Capsule, "VRM 1.0 capsule collider parsing failed.");
    Assert(doc.Animations.Count == 1 && doc.Animations[0].Channels[0].TargetHumanoidBone == HumanoidBone.Head, "Animation should tag Head humanoid bone for VRMA retargeting.");

    // Retarget that animation clip onto the procedural avatar (where Head has a completely different node index!).
    var avatar = ProceduralAvatarBuilder.CreateCyberIdolTestAvatar();
    var pose = new AvatarPose(avatar);
    AnimationSampler.SampleInto(pose, doc.Animations[0], 0.5f, loop: false);
    Assert(avatar.TryGetHumanoidNode(HumanoidBone.Head, out var avatarHeadIdx), "Procedural avatar missing Head.");
    var expectedHalf = Quaternion.Slerp(Quaternion.Identity, q1, 0.5f);
    var dot = MathF.Abs(Quaternion.Dot(pose.LocalRotations[avatarHeadIdx], expectedHalf));
    Assert(dot > 0.999f, $"VRMA humanoid retargeting rotation mismatch (dot={dot}).");
}

static void TestOpenGlPerspectiveAndRay()
{
    var near = 0.1f;
    var far = 20f;
    var proj = VrmMath.CreateOpenGlPerspective(60f * VrmMath.DegToRad, 16f / 9f, near, far);

    var pNear = Vector4.Transform(new Vector4(0, 0, -near, 1), proj);
    var pFar = Vector4.Transform(new Vector4(0, 0, -far, 1), proj);
    AssertNear(pNear.Z / pNear.W, -1f, 1e-4f, "OpenGL near plane must map to NDC z=-1.");
    AssertNear(pFar.Z / pFar.W, +1f, 1e-4f, "OpenGL far plane must map to NDC z=+1.");

    var cam = new StageCamera();
    var targetWorld = new Vector3(0.35f, 1.15f, 0.2f);
    Assert(cam.TryProjectToScreen(targetWorld, 1000, 600, out var screen), "Project to screen failed.");
    Assert(cam.TryScreenToWorldOnPlane(screen.X, screen.Y, 1000, 600, new Vector3(0, 0, 0.2f), Vector3.UnitZ, out var unprojected), "Unproject onto plane failed.");
    Assert(Vector3.Distance(targetWorld, unprojected) < 1e-3f, $"Ray round-trip mismatch: {targetWorld} vs {unprojected}");
}

static void TestPoseTopologicalFkAndSkinning()
{
    // Verify rest-pose skinning matrices equal Identity on procedural avatar.
    var doc = ProceduralAvatarBuilder.CreateCyberIdolTestAvatar();
    var pose = new AvatarPose(doc);
    var skin = doc.Skins[0];
    var palette = new Matrix4x4[skin.JointNodeIndices.Length];
    pose.ComputeSkinningMatrices(0, palette);

    for (var i = 0; i < palette.Length; i++)
    {
        var p = Vector3.Transform(new Vector3(0.25f, 1.1f, -0.3f), palette[i]);
        Assert(Vector3.Distance(p, new Vector3(0.25f, 1.1f, -0.3f)) < 1e-4f, $"Bind-pose skin matrix {i} deviated from identity.");
    }

    // Verify reversed node order (child at index 0, parent at index 1) still evaluates FK correctly.
    var reversedDoc = new VrmDocument
    {
        Metadata = new("Rev", "1", "Test", "MIT", VrmSpecVersion.Vrm1),
        Nodes =
        [
            new VrmNode { Index = 0, Name = "Child", ParentIndex = 1, LocalTranslation = new Vector3(0, 1, 0) },
            new VrmNode { Index = 1, Name = "Parent", ParentIndex = -1, Children = [0], LocalTranslation = new Vector3(2, 0, 0) }
        ],
        RootNodeIndices = [1],
        Meshes = [],
        Skins = [],
        Materials = [],
        Textures = [],
        HumanoidBones = new Dictionary<HumanoidBone, int>(),
        Expressions = new Dictionary<string, VrmExpression>(),
        Colliders = [],
        SpringBoneChains = []
    };
    var revPose = new AvatarPose(reversedDoc);
    var childWorld = revPose.GetNodeWorldPosition(0);
    Assert(Vector3.Distance(childWorld, new Vector3(2, 1, 0)) < 1e-4f, $"Out-of-order parent/child FK failed: {childWorld}");
}

static void TestSpringBonePhysics()
{
    var doc = ProceduralAvatarBuilder.CreateCyberIdolTestAvatar();
    var pose = new AvatarPose(doc);
    var solver = new SpringBoneSolver(pose);
    var tailChain = doc.SpringBoneChains.First(c => c.Name == "TwinTailLeft");

    var restLen0 = Vector3.Distance(
        pose.GetNodeWorldPosition(tailChain.JointNodeIndices[0]),
        pose.GetNodeWorldPosition(tailChain.JointNodeIndices[1]));
    var tipRest = pose.GetNodeWorldPosition(tailChain.JointNodeIndices[^1]);

    // Apply steady wind and simulate 120 frames; confirm displacement, stability, and exact segment length retention.
    for (var i = 0; i < 120; i++)
    {
        pose.EvaluateWorldMatrices();
        solver.Step(pose, 1f / 60f, new Vector3(4.5f, 0f, 1.2f));
    }

    var tipMoved = pose.GetNodeWorldPosition(tailChain.JointNodeIndices[^1]);
    Assert(float.IsFinite(tipMoved.X) && float.IsFinite(tipMoved.Y) && float.IsFinite(tipMoved.Z), "SpringBone exploded to NaN/Inf.");
    Assert(Vector3.Distance(tipRest, tipMoved) > 0.02f, "SpringBone tip should deflect noticeably under wind.");

    var newLen0 = Vector3.Distance(
        pose.GetNodeWorldPosition(tailChain.JointNodeIndices[0]),
        pose.GetNodeWorldPosition(tailChain.JointNodeIndices[1]));
    AssertNear(newLen0, restLen0, 1e-3f, "SpringBone segment length constraint violated.");

    // Verify head collider keeps tail joints outside collider radius.
    var headCol = doc.Colliders[0];
    var headCenter = Vector3.Transform(headCol.Offset, pose.WorldMatrices[headCol.NodeIndex]);
    for (var i = 1; i < tailChain.JointNodeIndices.Length; i++)
    {
        var jPos = pose.GetNodeWorldPosition(tailChain.JointNodeIndices[i]);
        var dist = Vector3.Distance(jPos, headCenter);
        Assert(dist >= headCol.Radius + tailChain.HitRadius - 0.015f, $"SpringBone joint {i} penetrated head collider (dist={dist}).");
    }
}

static void TestTwoBoneIk()
{
    var doc = ProceduralAvatarBuilder.CreateCyberIdolTestAvatar();
    var pose = new AvatarPose(doc);

    Assert(doc.TryGetHumanoidNode(HumanoidBone.LeftUpperArm, out var u), "Missing LeftUpperArm.");
    Assert(doc.TryGetHumanoidNode(HumanoidBone.LeftLowerArm, out var l), "Missing LeftLowerArm.");
    Assert(doc.TryGetHumanoidNode(HumanoidBone.LeftHand, out var h), "Missing LeftHand.");

    var len1Before = Vector3.Distance(pose.GetNodeWorldPosition(u), pose.GetNodeWorldPosition(l));
    var len2Before = Vector3.Distance(pose.GetNodeWorldPosition(l), pose.GetNodeWorldPosition(h));

    // Reachable target in front and to the right of the left shoulder.
    var shoulder = pose.GetNodeWorldPosition(u);
    var target = shoulder + new Vector3(0.18f, 0.04f, 0.28f);

    var solved = TwoBoneIkSolver.SolveArm(pose, ArmSide.Left, target, weight: 1f);
    Assert(solved, "TwoBoneIkSolver.SolveArm returned false.");

    var handAfter = pose.GetNodeWorldPosition(h);
    var err = Vector3.Distance(handAfter, target);
    Assert(err < 0.015f, $"2-Bone IK hand missed reachable target by {err:F4}m.");

    var len1After = Vector3.Distance(pose.GetNodeWorldPosition(u), pose.GetNodeWorldPosition(l));
    var len2After = Vector3.Distance(pose.GetNodeWorldPosition(l), pose.GetNodeWorldPosition(h));
    AssertNear(len1After, len1Before, 1e-3f, "Upper arm length changed during IK.");
    AssertNear(len2After, len2Before, 1e-3f, "Lower arm length changed during IK.");

    // Also verify IK accuracy after turning the character 90 degrees (exercises parent world rotation inversion).
    pose.ResetToRestPose();
    pose.RootYawRadians = MathF.PI * 0.5f;
    pose.EvaluateWorldMatrices();
    var turnedShoulder = pose.GetNodeWorldPosition(u);
    var turnedTarget = turnedShoulder + new Vector3(0.24f, 0.05f, -0.16f);
    Assert(TwoBoneIkSolver.SolveArm(pose, ArmSide.Left, turnedTarget, weight: 1f), "Turned 2-Bone IK failed.");
    var turnedErr = Vector3.Distance(pose.GetNodeWorldPosition(h), turnedTarget);
    Assert(turnedErr < 0.015f, $"Turned 90deg 2-Bone IK hand missed target by {turnedErr:F4}m.");
}

static void TestLookAt()
{
    var doc = ProceduralAvatarBuilder.CreateCyberIdolTestAvatar();
    var pose = new AvatarPose(doc);
    var lookAt = new LookAtSolver();

    lookAt.SetWorldTarget(pose, new Vector3(25f, 15f, 1f)); // extreme corner
    for (var i = 0; i < 60; i++)
    {
        pose.ResetToRestPose();
        lookAt.StepAndApply(pose, 1f / 60f);
    }

    Assert(MathF.Abs(lookAt.CurrentYawDegrees) <= doc.LookAt.HeadMaxYawDegrees + 0.01f, "LookAt yaw exceeded spec clamp.");
    Assert(MathF.Abs(lookAt.CurrentPitchDegrees) <= doc.LookAt.HeadMaxPitchDegrees + 0.01f, "LookAt pitch exceeded spec clamp.");
    Assert(lookAt.CurrentYawDegrees > 10f, "LookAt yaw did not converge toward target.");
}

static void TestProceduralAvatarAndFallback()
{
    var doc = ProceduralAvatarBuilder.CreateCyberIdolTestAvatar();
    Assert(doc.Meshes.Count == 1 && doc.Meshes[0].Primitives.Count >= 6, "Procedural avatar primitives missing.");
    Assert(doc.SpringBoneChains.Count >= 3, "Procedural avatar should include dual twin-tails + tie chains.");
    Assert(doc.Expressions.ContainsKey("blink") && doc.Expressions.ContainsKey("happy") && doc.Expressions.ContainsKey("aa"), "Procedural morph expressions missing.");

    var runtime = new AvatarRuntime(doc);
    runtime.TargetTurnYawDegrees = 45f;
    runtime.SetExpression("happy", 1f);
    for (var i = 0; i < 45; i++) runtime.Step(1f / 60f);

    Assert(runtime.CurrentTurnYawDegrees > 35f, $"Turn yaw did not smoothly converge: {runtime.CurrentTurnYawDegrees}");
    var morphWeights = runtime.Pose.GetResolvedMorphWeights(0);
    Assert(morphWeights.Length >= 5 && morphWeights[3] > 0.9f, "Happy expression morph weight did not resolve.");

    using var surface = SKSurface.Create(new SKImageInfo(320, 240, SKColorType.Rgba8888, SKAlphaType.Premul));
    Assert(surface is not null, "Failed to allocate offscreen SKSurface.");
    surface!.Canvas.Clear(SKColors.Transparent);
    Fallback2DAvatarPainter.Draw(surface.Canvas, runtime, new StageCamera(), ToonShaderStyle.CreatePopArtAnime(), 320, 240);
    using var img = surface.Snapshot();
    using var bmp = SKBitmap.FromImage(img);
    var drawn = 0;
    for (var y = 0; y < bmp.Height; y += 2)
        for (var x = 0; x < bmp.Width; x += 2)
            if (bmp.GetPixel(x, y).Alpha > 16) drawn++;
    Assert(drawn > 100, $"2D fallback painter drew too few pixels ({drawn}).");
}

static void TestShadersPaletteAndAudio()
{
    foreach (var isEs in new[] { true, false })
    {
        var tv = ToonShaderSource.BuildToonVertex(isEs);
        var tf = ToonShaderSource.BuildToonFragment(isEs);
        var ov = ToonShaderSource.BuildOutlineVertex(isEs);
        var of = ToonShaderSource.BuildOutlineFragment(isEs);
        var expectedHeader = isEs ? "#version 300 es" : "#version 330 core";
        Assert(tv.StartsWith(expectedHeader) && tf.StartsWith(expectedHeader), $"Toon shader header mismatch (isEs={isEs}).");
        Assert(ov.StartsWith(expectedHeader) && of.StartsWith(expectedHeader), $"Outline shader header mismatch (isEs={isEs}).");
        Assert(tf.Contains("popHalftone", StringComparison.Ordinal), "Pop-Art halftone function missing from fragment shader.");
    }

    Assert(PixelNeonStageCanvas.CanCompileAuroraShader(), "SkSL StageAurora shader failed to compile.");

    var a = StageThemePalette.ForMood(StageMood.DeepSpace);
    var b = StageThemePalette.ForMood(StageMood.BrightEncore);
    var mid = StageThemePalette.Lerp(a, b, 0.5f);
    Assert(mid.GlowIntensity > a.GlowIntensity && mid.GlowIntensity < b.GlowIntensity, "Palette interpolation invalid.");

    foreach (var cue in Enum.GetValues<SynthCue>())
    {
        var wav = ElectroSynthAudio.GeneratePcmWav(cue, variant: 2);
        Assert(wav.Length > 44, $"Empty WAV for cue {cue}.");
        Assert(Encoding.ASCII.GetString(wav, 0, 4) == "RIFF" && Encoding.ASCII.GetString(wav, 8, 4) == "WAVE", $"Invalid RIFF/WAVE header for cue {cue}.");
        var peak = 0;
        for (var i = 44; i + 1 < wav.Length; i += 2)
            peak = Math.Max(peak, Math.Abs(BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(i, 2))));
        Assert(peak > 200, $"Synthesized audio waveform for {cue} is silent (peak={peak}).");
    }
}

static void TestCharacterMotionMixer()
{
    var doc = ProceduralAvatarBuilder.CreateCyberIdolTestAvatar();
    Assert(doc.TryGetHumanoidNode(HumanoidBone.Head, out var headIdx), "Missing Head.");

    VrmAnimationClip MakeHeadClip(string name, float yawRad, float duration)
    {
        var q = Quaternion.CreateFromAxisAngle(Vector3.UnitY, yawRad);
        return new VrmAnimationClip
        {
            Name = name,
            Duration = duration,
            Channels =
            [
                new VrmAnimationChannel
                {
                    TargetNodeIndex = headIdx,
                    TargetHumanoidBone = HumanoidBone.Head,
                    Path = VrmAnimationPath.Rotation,
                    InputTimes = [0f, duration],
                    OutputValues = [q.X, q.Y, q.Z, q.W, q.X, q.Y, q.Z, q.W],
                    ComponentStride = 4
                }
            ]
        };
    }

    var pose = new AvatarPose(doc);
    var mixer = new CharacterMotionMixer();
    var clipA = MakeHeadClip("baseA", 0.0f, 1.0f);
    var clipB = MakeHeadClip("baseB", 0.8f, 1.0f);
    var overlay = MakeHeadClip("react", -0.6f, 0.4f);

    mixer.CrossFadeBase(clipA, fadeDurationSeconds: 0f);
    mixer.StepAndApply(pose, 0.1f);
    mixer.CrossFadeBase(clipB, fadeDurationSeconds: 0.4f);

    // Mid-crossfade must sit smoothly between A (0.0) and B (0.8).
    pose.ResetToRestPose();
    mixer.StepAndApply(pose, 0.2f);
    var midDotB = MathF.Abs(Quaternion.Dot(pose.LocalRotations[headIdx], Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.8f)));
    Assert(midDotB > 0.92f && midDotB < 0.9995f, $"Crossfade should blend smoothly mid-transition (dot={midDotB}).");

    // Finish crossfade -> converges to clipB.
    pose.ResetToRestPose();
    mixer.StepAndApply(pose, 0.3f);
    var endDotB = MathF.Abs(Quaternion.Dot(pose.LocalRotations[headIdx], Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.8f)));
    Assert(endDotB > 0.999f, $"Crossfade did not converge to baseB (dot={endDotB}).");

    // Play one-shot overlay -> overrides while active, then clears cleanly after duration.
    mixer.PlayOverlayOneShot(overlay, fadeInSeconds: 0.05f, fadeOutSeconds: 0.05f);
    Assert(mixer.IsPlayingOverlay, "Overlay should be active.");
    pose.ResetToRestPose();
    mixer.StepAndApply(pose, 0.2f);
    var overlayDot = MathF.Abs(Quaternion.Dot(pose.LocalRotations[headIdx], Quaternion.CreateFromAxisAngle(Vector3.UnitY, -0.6f)));
    Assert(overlayDot > 0.99f, $"Overlay did not take priority mid-clip (dot={overlayDot}).");

    pose.ResetToRestPose();
    mixer.StepAndApply(pose, 0.3f);
    Assert(!mixer.IsPlayingOverlay, "One-shot overlay should terminate automatically after its duration.");
}

static void TestExpressionController()
{
    var doc = ProceduralAvatarBuilder.CreateCyberIdolTestAvatar();
    var pose = new AvatarPose(doc);
    var expr = new ExpressionController { EnableAutoBlink = false };
    expr.SetAliases(new Dictionary<string, string> { ["smile"] = "happy" });

    expr.SetBaseMood(CharacterMood.Neutral);
    expr.TriggerTransientMood(CharacterMood.Happy, durationSeconds: 0.3f);

    for (var i = 0; i < 12; i++)
        expr.StepAndApply(pose, 1f / 60f);
    Assert(expr.GetWeight("happy") > 0.55f, $"Transient Happy mood failed to rise ({expr.GetWeight("happy")}).");

    // After transient expires, smoothly decays back toward Neutral.
    for (var i = 0; i < 45; i++)
        expr.StepAndApply(pose, 1f / 60f);
    Assert(expr.EffectiveMood == CharacterMood.Neutral, "Transient mood should revert to base mood.");
    Assert(expr.GetWeight("happy") < 0.08f, $"Happy weight did not decay after transient expiry ({expr.GetWeight("happy")}).");

    // Verify custom alias manual override maps 'smile' -> 'happy'.
    expr.SetManualOverride("smile", 0.9f);
    for (var i = 0; i < 30; i++)
        expr.StepAndApply(pose, 1f / 60f);
    Assert(pose.GetExpressionWeight("happy") > 0.8f, "Expression alias did not resolve to 'happy'.");

    // Speech and an independently damped expression may use the same alias. Stopping the
    // lip layer must restore the ordinary target without leaking speech into its history.
    var face = new ExpressionController { EnableAutoBlink = false };
    face.SetAliases(new Dictionary<string, string> { ["aa"] = "happy" });
    face.SetManualOverride("happy", .25f);
    var lip = new LipSyncController();
    lip.PlayTrack(SpeechVisemeTrack.FromPinyinAnnotations([new("hao3", 0, .2, .85f)]));
    lip.SyncPlayback(new SpeechPlaybackHead(100, 1000, true));
    lip.Step(1f / 60f);
    face.StepAndApply(pose, 1f / 60f, lip);
    Assert(Math.Abs(face.GetWeight("happy") - .85f) < 1e-5 && pose.GetExpressionWeight("happy") == face.GetWeight("happy"),
        "Lip alias should combine without a second envelope.");
    face.StepAndApply(pose, 1f / 60f);
    var expected = .25f * (1f - MathF.Exp(-2f * face.BlendSharpness / 60f));
    Assert(Math.Abs(face.GetWeight("happy") - expected) < 1e-5 && pose.GetExpressionWeight("happy") == face.GetWeight("happy"),
        "Lip layer persisted in the independently damped mood.");
}

static void TestLipSyncController()
{
    var lip = new LipSyncController();

    // 1. Audio PCM RMS path.
    var tone = new float[256];
    for (var i = 0; i < tone.Length; i++) tone[i] = 0.5f * MathF.Sin(i * 0.2f);
    lip.PushAudioSamples(tone);
    for (var i = 0; i < 10; i++) lip.Step(1f / 60f);
    Assert(lip.CurrentOpenness > 0.4f, $"Audio RMS failed to open mouth ({lip.CurrentOpenness}).");

    lip.StopSpeaking();
    for (var i = 0; i < 40; i++) lip.Step(1f / 60f);
    Assert(lip.CurrentOpenness < 0.05f, $"Mouth failed to close after StopSpeaking ({lip.CurrentOpenness}).");

    // 2. Streaming text viseme path (bot replies without audio).
    lip.FeedTextChunk("你好，FUFU 桌宠！");
    var peakOpen = 0f;
    for (var i = 0; i < 30; i++)
    {
        lip.Step(1f / 60f);
        peakOpen = MathF.Max(peakOpen, lip.CurrentOpenness);
    }
    Assert(peakOpen > 0.35f, $"Text-stream lip-sync failed to drive visemes (peak={peakOpen}).");
}

static void TestCharacterHitTester()
{
    var doc = ProceduralAvatarBuilder.CreateCyberIdolTestAvatar();
    var pose = new AvatarPose(doc);
    var cam = new StageCamera();
    cam.AutoFrame(pose, AvatarFramingMode.FullBody, aspect: 1f);
    var vp = cam.CreateViewProjection(1f);

    // Ray through character head center must hit Face or Head.
    Assert(pose.TryGetHumanoidWorldPosition(HumanoidBone.Head, out var headPos), "Missing Head.");
    Assert(cam.TryProjectToScreen(headPos + new Vector3(0f, 0.05f, 0f), 400, 400, out var headScreen), "Head projection failed.");
    var (nx, ny) = StageCamera.ScreenToNdc(headScreen.X, headScreen.Y, 400, 400);
    Assert(VrmMath.TryUnprojectRay(nx, ny, vp, out var ro, out var rd), "Unproject head ray failed.");
    var headHit = CharacterHitTester.HitTestRay(pose, ro, rd);
    Assert(headHit.Hit && headHit.Part is CharacterHitPart.Head or CharacterHitPart.Face, $"Expected Head/Face hit, got {headHit.Part}.");

    // Ray at far empty transparent corner must miss (enables desktop-pet click-through!).
    var (mx, my) = StageCamera.ScreenToNdc(4, 4, 400, 400);
    Assert(VrmMath.TryUnprojectRay(mx, my, vp, out var mro, out var mrd), "Unproject corner ray failed.");
    var miss = CharacterHitTester.HitTestRay(pose, mro, mrd);
    Assert(!miss.Hit && miss.Part == CharacterHitPart.None, $"Empty corner should miss for transparent click-through, got {miss.Part}.");
}

static void TestAutoFrameAndManifest()
{
    var doc = ProceduralAvatarBuilder.CreateCyberIdolTestAvatar();
    var pose = new AvatarPose(doc);
    var cam = new StageCamera();

    cam.AutoFrame(pose, AvatarFramingMode.FullBody, aspect: 1f);
    var fullDist = Vector3.Distance(cam.Eye, cam.Target);
    cam.AutoFrame(pose, AvatarFramingMode.UpperBody, aspect: 1f);
    var upperDist = Vector3.Distance(cam.Eye, cam.Target);
    cam.AutoFrame(pose, AvatarFramingMode.Bust, aspect: 1f);
    var bustDist = Vector3.Distance(cam.Eye, cam.Target);
    Assert(fullDist > upperDist && upperDist > bustDist, $"Expected FullBody ({fullDist}) > UpperBody ({upperDist}) > Bust ({bustDist}).");

    var manifest = new CharacterAssetManifest
    {
        Id = "miku-default",
        DisplayName = "Miku",
        ModelPath = "models/miku.vrm",
        Scale = 1.05f,
        DefaultYawDegrees = 10f,
        DefaultFraming = AvatarFramingMode.FullBody,
        AnimationSlots = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["idle"] = "motions/idle.vrma",
            ["walk"] = "motions/walk.vrma"
        },
        ExpressionAliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["smile"] = "happy"
        }
    };

    var roundTrip = CharacterAssetManifest.FromJson(manifest.ToJson());
    Assert(roundTrip.Id == "miku-default" && roundTrip.DefaultFraming == AvatarFramingMode.FullBody, "Manifest framing/id round-trip failed.");
    Assert(roundTrip.AnimationSlots["walk"] == "motions/walk.vrma", "Manifest animation slots round-trip failed.");
    Assert(roundTrip.ExpressionAliases["smile"] == "happy", "Manifest expression aliases round-trip failed.");
}

static void TestCharacterControllerInertia()
{
    var doc = ProceduralAvatarBuilder.CreateCyberIdolTestAvatar();
    var controller = new CharacterController(doc);
    controller.Runtime.AmbientWind = Vector3.Zero;
    var tailChain = doc.SpringBoneChains.First(c => c.Name == "TwinTailLeft");
    var tipBefore = controller.Runtime.Pose.GetNodeWorldPosition(tailChain.JointNodeIndices[^1]);

    // Simulate desktop pet being dragged quickly to the right (+X) -> hair trails toward -X!
    controller.SetMovementVelocity(new Vector3(3.5f, 0f, 0f));
    for (var i = 0; i < 45; i++)
        controller.Step(1f / 60f);

    var tipDuringDrag = controller.Runtime.Pose.GetNodeWorldPosition(tailChain.JointNodeIndices[^1]);
    Assert(tipDuringDrag.X < tipBefore.X - 0.02f, $"SpringBone hair did not trail behind +X movement ({tipBefore.X:F3} -> {tipDuringDrag.X:F3}).");

    // Apply impulse and verify simulation stays finite and responsive.
    controller.SetMovementVelocity(Vector3.Zero);
    controller.ApplyPhysicsImpulse(new Vector3(-6f, 1f, 0f));
    for (var i = 0; i < 30; i++)
        controller.Step(1f / 60f);
    var tipAfter = controller.Runtime.Pose.GetNodeWorldPosition(tailChain.JointNodeIndices[^1]);
    Assert(float.IsFinite(tipAfter.X) && float.IsFinite(tipAfter.Y) && float.IsFinite(tipAfter.Z), "Physics impulse destabilized SpringBone.");
}

static void TestSparseMorphAccessor()
{
    using var bin = new MemoryStream();
    void WriteFloats(params float[] values)
    {
        Span<byte> buf = stackalloc byte[4];
        foreach (var v in values)
        {
            BinaryPrimitives.WriteSingleLittleEndian(buf, v);
            bin.Write(buf);
        }
    }
    void WriteUShorts(params ushort[] values)
    {
        Span<byte> buf = stackalloc byte[2];
        foreach (var v in values)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(buf, v);
            bin.Write(buf);
        }
    }

    var posOff = (int)bin.Length;
    WriteFloats(0f, 0f, 0f, 1f, 0f, 0f, 0f, 1f, 0f);
    var posLen = (int)bin.Length - posOff;

    var spIdxOff = (int)bin.Length;
    WriteUShorts(1);
    while (bin.Length % 4 != 0) bin.WriteByte(0);
    var spIdxLen = 2;

    var spValOff = (int)bin.Length;
    WriteFloats(0f, 0.25f, 0.5f);
    var spValLen = (int)bin.Length - spValOff;

    var binBytes = bin.ToArray();
    var json = $$"""
    {
      "asset": { "version": "2.0" },
      "scene": 0,
      "scenes": [ { "nodes": [0] } ],
      "nodes": [ { "name": "MeshNode", "mesh": 0 } ],
      "meshes": [
        {
          "name": "Face",
          "primitives": [
            {
              "attributes": { "POSITION": 0 },
              "targets": [ { "POSITION": 1 } ]
            }
          ]
        }
      ],
      "buffers": [ { "byteLength": {{binBytes.Length}} } ],
      "bufferViews": [
        { "buffer": 0, "byteOffset": {{posOff}}, "byteLength": {{posLen}} },
        { "buffer": 0, "byteOffset": {{spIdxOff}}, "byteLength": {{spIdxLen}} },
        { "buffer": 0, "byteOffset": {{spValOff}}, "byteLength": {{spValLen}} }
      ],
      "accessors": [
        { "bufferView": 0, "componentType": 5126, "count": 3, "type": "VEC3" },
        {
          "componentType": 5126,
          "count": 3,
          "type": "VEC3",
          "sparse": {
            "count": 1,
            "indices": { "bufferView": 1, "byteOffset": 0, "componentType": 5123 },
            "values": { "bufferView": 2, "byteOffset": 0 }
          }
        }
      ]
    }
    """;

    var doc = VrmLoader.LoadFromBytes(GlbContainer.Write(json, binBytes));
    var deltas = doc.Meshes[0].Primitives[0].MorphTargets[0].PositionDeltas;
    Assert(deltas.Length == 3, "Sparse morph accessor count mismatch.");
    AssertNear(deltas[0].Length(), 0f, 1e-5f, "Unpatched sparse vertex 0 should remain zero.");
    AssertNear(deltas[1].Y, 0.25f, 1e-5f, "Sparse vertex 1 Y delta mismatch.");
    AssertNear(deltas[1].Z, 0.5f, 1e-5f, "Sparse vertex 1 Z delta mismatch.");
    AssertNear(deltas[2].Length(), 0f, 1e-5f, "Unpatched sparse vertex 2 should remain zero.");
}

static void TestBranchedVrm0SpringBones()
{
    var json = """
    {
      "asset": { "version": "2.0" },
      "scene": 0,
      "scenes": [ { "nodes": [0] } ],
      "nodes": [
        { "name": "Head", "children": [1] },
        { "name": "HairRoot", "children": [2, 4] },
        { "name": "Left0", "children": [3] },
        { "name": "Left1" },
        { "name": "Right0", "children": [5] },
        { "name": "Right1" }
      ],
      "extensions": {
        "VRM": {
          "meta": { "title": "BranchedHair0" },
          "humanoid": { "humanBones": [ { "bone": "head", "node": 0 } ] },
          "secondaryAnimation": {
            "boneGroups": [
              { "comment": "Bangs", "bones": [1] }
            ]
          }
        }
      }
    }
    """;

    var doc = VrmLoader.LoadFromBytes(GlbContainer.Write(json, []));
    Assert(doc.SpringBoneChains.Count == 2, $"Expected 2 branched VRM 0.x spring chains, got {doc.SpringBoneChains.Count}.");
    Assert(doc.SpringBoneChains[0].JointNodeIndices.SequenceEqual([2, 3]), "Left spring branch mismatch.");
    Assert(doc.SpringBoneChains[1].JointNodeIndices.SequenceEqual([4, 5]), "Right spring branch mismatch.");
}

static void TestVrmaRestPoseRetargetAndWeights()
{
    var srcRest = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 30f * VrmMath.DegToRad);
    var worldPitch = Quaternion.CreateFromAxisAngle(Vector3.UnitX, 20f * VrmMath.DegToRad);
    var srcAnimEnd = VrmMath.SafeNormalize(worldPitch * srcRest);

    var clip = new VrmAnimationClip
    {
        Name = "RestAndPitch",
        Duration = 1f,
        Channels =
        [
            new VrmAnimationChannel
            {
                TargetNodeIndex = 0,
                TargetHumanoidBone = HumanoidBone.Head,
                Path = VrmAnimationPath.Rotation,
                Interpolation = VrmAnimationInterpolation.Linear,
                InputTimes = [0f, 1f],
                OutputValues = [srcRest.X, srcRest.Y, srcRest.Z, srcRest.W, srcAnimEnd.X, srcAnimEnd.Y, srcAnimEnd.Z, srcAnimEnd.W],
                ComponentStride = 4,
                SourceRestLocalRotation = srcRest,
                SourceRestWorldRotation = srcRest,
                SourceRestParentWorldRotation = Quaternion.Identity,
                SourceSpecVersion = VrmSpecVersion.Vrm1
            },
            new VrmAnimationChannel
            {
                TargetNodeIndex = 0,
                Path = VrmAnimationPath.Weights,
                Interpolation = VrmAnimationInterpolation.Linear,
                InputTimes = [0f, 1f],
                OutputValues = [0f, 0.75f],
                ComponentStride = 1
            }
        ]
    };

    var dstRest = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -15f * VrmMath.DegToRad);
    var dstDoc = new VrmDocument
    {
        Metadata = new VrmMetadata("TargetVrm0", "1", "Test", "MIT", VrmSpecVersion.Vrm0),
        Nodes = [new VrmNode { Index = 0, Name = "Head", LocalRotation = dstRest, MeshIndex = 0 }],
        RootNodeIndices = [0],
        Meshes =
        [
            new VrmMesh
            {
                Name = "Face",
                Primitives =
                [
                    new VrmPrimitive
                    {
                        Positions = [Vector3.Zero],
                        Normals = [Vector3.UnitY],
                        TexCoords = [Vector2.Zero],
                        JointIndices = [0, 0, 0, 0],
                        JointWeights = [new Vector4(1, 0, 0, 0)],
                        Indices = [0],
                        MorphTargets = [new VrmMorphTarget { Name = "blink", PositionDeltas = [Vector3.UnitY] }]
                    }
                ]
            }
        ],
        Skins = [],
        Materials = [],
        Textures = [],
        HumanoidBones = new Dictionary<HumanoidBone, int> { [HumanoidBone.Head] = 0 },
        Expressions = new Dictionary<string, VrmExpression>(),
        Colliders = [],
        SpringBoneChains = []
    };

    var pose = new AvatarPose(dstDoc);

    AnimationSampler.SampleInto(pose, clip, 0f, loop: false);
    var dotRest = MathF.Abs(Quaternion.Dot(pose.LocalRotations[0], dstRest));
    Assert(dotRest > 0.999f, $"Rest pose not preserved during VRMA retargeting (dot={dotRest}).");

    pose.ResetToRestPose();
    AnimationSampler.SampleInto(pose, clip, 1f, loop: false);
    var expectedFlip = VrmMath.SafeNormalize(Quaternion.CreateFromAxisAngle(Vector3.UnitX, -20f * VrmMath.DegToRad) * dstRest);
    var dotFlip = MathF.Abs(Quaternion.Dot(pose.LocalRotations[0], expectedFlip));
    Assert(dotFlip > 0.999f, $"VRM 1.0 -> VRM 0.x VRMA forward flip mismatch (dot={dotFlip}).");

    pose.ResolveMorphWeights();
    AssertNear(pose.GetResolvedMorphWeights(0)[0], 0.75f, 1e-4f, "AnimationSampler Weights channel was not applied.");
}

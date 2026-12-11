using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using FuFuVrm;
using FuFuVrm.Avalonia;
using SkiaSharp;

var tests = new (string Name, Action Run)[]
{
    ("GlbContainer_RoundTripAndValidation", TestGlbContainer),
    ("VrmLoader_ParsesVrm0BinaryFixture", TestVrm0BinaryFixture),
    ("VrmLoader_ParsesVrm1AndVrmaBinaryFixture", TestVrm1AndVrmaFixture),
    ("Math_OpenGlPerspectiveAndRayRoundTrip", TestOpenGlPerspectiveAndRay),
    ("AvatarPose_TopologicalFkAndIdentityBindSkinning", TestPoseTopologicalFkAndSkinning),
    ("SpringBone_LengthWindAndColliderConstraints", TestSpringBonePhysics),
    ("TwoBoneIk_ReachesTargetAndPreservesBoneLengths", TestTwoBoneIk),
    ("LookAt_RespectsRangeLimitsAndDamping", TestLookAt),
    ("ProceduralAvatar_AndFallback2DRender", TestProceduralAvatarAndFallback),
    ("Shaders_DualDialect_SkslAndSynthAudio", TestShadersPaletteAndAudio)
};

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

Console.WriteLine($"FuFuVrm.Tests summary: {tests.Length - failed}/{tests.Length} passed.");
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

using System.IO.Compression;
using System.Numerics;
using System.Text;
using System.Text.Json;
using FuFuVrm;
using FuFuVrm.Avalonia;
using FuFuVrm.Export;
using FuFuVrm.MToon;
using FuFuVrm.Spec;
using FuFuVrm.SpringBone;

internal static class UniVrmParityTests
{
    public static void RegisterAll(Action<string, Action> add)
    {
        add("UniVrmParity_Vrm1ExtendedMetadata", Vrm1Metadata_ParsesAllExtendedPermissionAndLicenseFields);
        add("UniVrmParity_Vrm0LegacyMetadata", Vrm0Metadata_ParsesLegacyPermissionFields);
        add("UniVrmParity_ZipArchiveLoading", ZipLoader_ReadsEmbeddedVrmAndRejectsEmptyArchive);
        add("UniVrmParity_BvhLoaderAndRetarget", BvhLoader_ParsesHierarchyAndRetargetsOntoAvatar);
        add("UniVrmParity_PoseJsonRoundTrip", PoseSerializer_RoundTripsBoneRotationsAndExpressions);
        add("UniVrmParity_RuntimeOverridesAndReconstruct", RuntimeOverrides_WorkWithoutMutatingDocument);
        add("UniVrmParity_AutoEmotionsAIUEO_TPose_Seek", AutoEmotions_AutoLipSync_ForceTPose_And_SeekClipWork);
        add("UniVrmParity_ValidatorExporterMeshClothShowcaseCameras", Validator_Exporter_MeshUtility_Cloth_Showcase_And_CamerasAllSucceed);
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void Eq<T>(T expected, T actual, string label)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new InvalidOperationException($"{label}: expected '{expected}', actual '{actual}'");
    }

    private static void Vrm1Metadata_ParsesAllExtendedPermissionAndLicenseFields()
    {
        const string json = """
        {
          "asset": { "version": "2.0" },
          "scenes": [{ "nodes": [0] }],
          "nodes": [{ "name": "Hips" }],
          "extensions": {
            "VRMC_vrm": {
              "specVersion": "1.0",
              "meta": {
                "name": "TestAvatar10",
                "version": "2.1.0",
                "authors": ["Alice", "Bob"],
                "copyrightInformation": "(c) 2026 Alice",
                "contactInformation": "alice@example.com",
                "references": ["https://example.com/ref1"],
                "thirdPartyLicenses": "MIT",
                "avatarPermission": "onlyAuthor",
                "allowExcessivelyViolentUsage": false,
                "allowExcessivelySexualUsage": false,
                "commercialUsage": "personalNonProfit",
                "allowPoliticalOrReligiousUsage": false,
                "allowAntisocialOrHateUsage": false,
                "creditNotation": "required",
                "allowRedistribution": true,
                "modification": "allowModification",
                "licenseUrl": "https://vrm.dev/licenses/1.0/",
                "otherLicenseUrl": "https://example.com/license"
              },
              "humanoid": { "humanBones": { "hips": { "node": 0 } } }
            }
          }
        }
        """;

        var doc = VrmLoader.LoadFromBytes(GlbContainer.Write(json, []));
        var m = doc.Metadata;
        Eq("TestAvatar10", m.Title, "Title");
        Eq("2.1.0", m.Version, "Version");
        Check(m.Authors.SequenceEqual(["Alice", "Bob"]), "Authors mismatch");
        Eq("(c) 2026 Alice", m.CopyrightInformation, "Copyright");
        Eq("alice@example.com", m.ContactInformation, "Contact");
        Check(m.References.SequenceEqual(["https://example.com/ref1"]), "References mismatch");
        Eq("MIT", m.ThirdPartyLicenses, "ThirdPartyLicenses");
        Eq("onlyAuthor", m.AvatarPermission, "AvatarPermission");
        Eq("Disallow", m.AllowExcessivelyViolentUsage, "Violent");
        Eq("Disallow", m.AllowExcessivelySexualUsage, "Sexual");
        Eq("personalNonProfit", m.CommercialUsage, "Commercial");
        Eq("required", m.CreditNotation, "Credit");
        Eq("Allow", m.AllowRedistribution, "Redistribution");
        Eq("allowModification", m.Modification, "Modification");
        Eq("https://vrm.dev/licenses/1.0/", m.LicenseUrl, "LicenseUrl");
        Eq("https://example.com/license", m.OtherLicenseUrl, "OtherLicenseUrl");
    }

    private static void Vrm0Metadata_ParsesLegacyPermissionFields()
    {
        const string json = """
        {
          "asset": { "version": "2.0" },
          "scenes": [{ "nodes": [0] }],
          "nodes": [{ "name": "Hips" }],
          "extensions": {
            "VRM": {
              "exporterVersion": "UniVRM-0.120",
              "meta": {
                "title": "Legacy0x",
                "version": "1.0",
                "author": "Carol",
                "contactInformation": "carol@example.com",
                "reference": "https://example.com/carol",
                "allowedUserName": "Everyone",
                "violentUssageName": "Disallow",
                "sexualUssageName": "Disallow",
                "commercialUssageName": "Allow",
                "otherPermissionUrl": "https://example.com/perm",
                "licenseName": "Redistribution_Prohibited",
                "otherLicenseUrl": "https://example.com/other"
              },
              "humanoid": { "humanBones": [{ "bone": "hips", "node": 0 }] }
            }
          }
        }
        """;

        var doc = VrmLoader.LoadFromBytes(GlbContainer.Write(json, []));
        var m = doc.Metadata;
        Eq(VrmSpecVersion.Vrm0, m.SpecVersion, "SpecVersion");
        Eq("Legacy0x", m.Title, "Title");
        Eq("Carol", m.Author, "Author");
        Eq("carol@example.com", m.ContactInformation, "Contact");
        Check(m.References.SequenceEqual(["https://example.com/carol"]), "References");
        Eq("Everyone", m.AvatarPermission, "AllowedUser");
        Eq("Disallow", m.AllowExcessivelyViolentUsage, "Violent");
        Eq("Allow", m.CommercialUsage, "Commercial");
        Eq("https://example.com/perm", m.OtherPermissionUrl, "OtherPermissionUrl");
        Eq("Redistribution_Prohibited", m.RawLicenseName, "RawLicenseName");
        Eq("https://example.com/other", m.OtherLicenseUrl, "OtherLicenseUrl");
    }

    private static void ZipLoader_ReadsEmbeddedVrmAndRejectsEmptyArchive()
    {
        var doc = ProceduralAvatarBuilder.CreateCyberIdolTestAvatar();
        var glb = VrmDocumentExporter.BuildVrm1Glb(doc);

        using (var ms = new MemoryStream())
        {
            using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
            {
                var entry = zip.CreateEntry("nested/cyber.vrm");
                using var s = entry.Open();
                s.Write(glb, 0, glb.Length);
            }
            var loaded = VrmLoader.LoadFromZipBytes(ms.ToArray());
            Eq(VrmSpecVersion.Vrm1, loaded.Metadata.SpecVersion, "Zip VrmSpecVersion");
            Eq(doc.HumanoidBones.Count, loaded.HumanoidBones.Count, "Zip HumanoidCount");
        }

        var threw = false;
        using (var emptyMs = new MemoryStream())
        {
            using (var zip = new ZipArchive(emptyMs, ZipArchiveMode.Create, leaveOpen: true))
            {
                var entry = zip.CreateEntry("readme.txt");
                using var s = entry.Open();
                s.Write(Encoding.UTF8.GetBytes("hello"));
            }
            try { VrmLoader.LoadFromZipBytes(emptyMs.ToArray()); }
            catch (InvalidDataException) { threw = true; }
        }
        Check(threw, "Expected InvalidDataException for ZIP without model");
    }

    private static void BvhLoader_ParsesHierarchyAndRetargetsOntoAvatar()
    {
        const string bvh = """
        HIERARCHY
        ROOT Hips
        {
          OFFSET 0.0 95.0 0.0
          CHANNELS 6 Xposition Yposition Zposition Zrotation Xrotation Yrotation
          JOINT Spine
          {
            OFFSET 0.0 15.0 0.0
            CHANNELS 3 Zrotation Xrotation Yrotation
            JOINT Head
            {
              OFFSET 0.0 45.0 0.0
              CHANNELS 3 Zrotation Xrotation Yrotation
              End Site
              {
                OFFSET 0.0 15.0 0.0
              }
            }
          }
        }
        MOTION
        Frames: 3
        Frame Time: 0.0333333
        0.0 95.0 0.0 0.0 0.0 0.0 0.0 5.0 0.0 0.0 10.0 15.0
        1.0 96.0 0.0 0.0 0.0 5.0 0.0 10.0 0.0 0.0 15.0 25.0
        2.0 95.0 0.0 0.0 0.0 10.0 0.0 15.0 0.0 0.0 20.0 35.0
        """;

        var clip = BvhLoader.LoadFromText(bvh, "unit_bvh");
        Check(clip.IsVrma && clip.Duration > 0.05f, "BVH clip metadata invalid");
        Check(clip.Channels.Any(c => c.TargetHumanoidBone == HumanoidBone.Head && c.Path == VrmAnimationPath.Rotation), "BVH missing Head rotation");
        Check(clip.Channels.Any(c => c.TargetHumanoidBone == HumanoidBone.Hips && c.Path == VrmAnimationPath.Translation), "BVH missing Hips translation");

        var avatar = ProceduralAvatarBuilder.CreateCyberIdolTestAvatar();
        var runtime = new AvatarRuntime(avatar);
        runtime.PlayClip(clip, loop: true);
        runtime.Step(0.05f);
        Check(avatar.TryGetHumanoidNode(HumanoidBone.Head, out var headIdx), "Missing head");
        Check(VrmMath.IsFinite(runtime.Pose.GetNodeWorldPosition(headIdx)), "Head world position non-finite after BVH");
    }

    private static void PoseSerializer_RoundTripsBoneRotationsAndExpressions()
    {
        var doc = ProceduralAvatarBuilder.CreateCyberIdolTestAvatar();
        var pose = new AvatarPose(doc);
        Check(doc.TryGetHumanoidNode(HumanoidBone.Head, out var headIdx), "Missing head");
        pose.LocalRotations[headIdx] = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.4f);
        pose.SetExpressionWeight("happy", 0.8f);
        pose.EvaluateWorldMatrices();

        var json = VrmPoseSerializer.ExportPoseJson(pose);
        var clip = VrmPoseSerializer.ParsePoseClip(json);
        Check(clip.Channels.Any(c => c.TargetHumanoidBone == HumanoidBone.Head), "Pose JSON missing Head");
        Check(clip.Channels.Any(c => c.Kind == VrmAnimationChannelKind.Expression && c.ExpressionName == "happy"), "Pose JSON missing happy");
    }

    private static void RuntimeOverrides_WorkWithoutMutatingDocument()
    {
        var doc = ProceduralAvatarBuilder.CreateCyberIdolTestAvatar();
        var ctrl = new CharacterController(doc);
        var pose = ctrl.Runtime.Pose;

        // Expression rule override
        Check(!doc.Expressions["happy"].IsBinary, "Expected non-binary default happy");
        pose.SetExpressionRuleOverride("happy", new ExpressionRuleOverride(true, VrmExpressionOverride.Block, VrmExpressionOverride.Block, VrmExpressionOverride.None));
        pose.SetExpressionWeight("happy", 0.55f);
        pose.SetExpressionWeight("blink", 0.9f);
        Check(MathF.Abs(pose.GetResolvedExpressionWeight("happy") - 1f) < 1e-3f, "Binary quantize failed");
        Check(pose.GetResolvedExpressionWeight("blink") < 1e-3f, "OverrideBlink block failed");
        Check(!doc.Expressions["happy"].IsBinary, "VrmDocument expression mutated");

        // Material override
        var origMat = doc.Materials[0];
        var tweaked = new VrmMaterial { Name = origMat.Name, ShadingToonyFactor = 0.25f, BaseColorFactor = new Vector4(0.1f, 0.2f, 0.3f, 0.5f) };
        pose.SetMaterialOverride(0, tweaked);
        Check(MathF.Abs(pose.GetEffectiveMaterial(0).ShadingToonyFactor - 0.25f) < 1e-4f, "Material override not applied");
        Check(MathF.Abs(doc.Materials[0].ShadingToonyFactor - 0.25f) > 1e-3f, "Document material mutated");

        // FirstPerson flag override
        pose.SetFirstPersonFlagOverride(0, VrmFirstPersonFlag.ThirdPersonOnly);
        Eq(VrmFirstPersonFlag.ThirdPersonOnly, pose.GetEffectiveFirstPersonFlag(0), "FirstPerson override");
        pose.ClearFirstPersonFlagOverrides();

        // SpringBone chain disable override & Reconstruct
        ctrl.Runtime.AmbientWind = Vector3.Zero;
        ctrl.Runtime.EnableSubtleBreathing = false;
        ctrl.Runtime.ConstantExternalForce = new Vector3(14f, 0f, 0f);
        ctrl.Runtime.SpringBones.SetChainOverride(0, new SpringChainOverride(false, 1f, 0f, 0.4f, 0.03f));
        var chain0Tip = doc.SpringBoneChains[0].JointNodeIndices[^1];
        var startPos = pose.GetNodeWorldPosition(chain0Tip);
        for (var i = 0; i < 15; i++) ctrl.Step(1f / 60f);
        Check(Vector3.Distance(startPos, pose.GetNodeWorldPosition(chain0Tip)) < 1e-3f, "Disabled spring chain moved");

        ctrl.Runtime.SpringBones.ClearChainOverrides();
        ctrl.Runtime.SpringBones.Reconstruct(pose);
        for (var i = 0; i < 20; i++) ctrl.Step(1f / 60f);
        Check(Vector3.Distance(startPos, pose.GetNodeWorldPosition(chain0Tip)) > 0.01f, "Reconstructed spring chain did not move");
        Check(ctrl.Runtime.SpringBones.GetDebugSegments(pose).Count > 0, "Expected non-empty SpringBone debug segments");
    }

    private static void AutoEmotions_AutoLipSync_ForceTPose_And_SeekClipWork()
    {
        var doc = ProceduralAvatarBuilder.CreateCyberIdolTestAvatar();
        var ctrl = new CharacterController(doc);
        ctrl.Expressions.EnableAutoEmotions = true;
        ctrl.Expressions.EnableAutoLipSync = true;
        var sawEmotion = false;
        var sawMouth = false;
        for (var i = 0; i < 180; i++)
        {
            ctrl.Step(1f / 30f);
            if (ctrl.Runtime.Pose.GetResolvedExpressionWeight("happy") > 0.5f) sawEmotion = true;
            if (ctrl.Runtime.Pose.GetResolvedExpressionWeight("aa") > 0.5f) sawMouth = true;
        }
        Check(sawEmotion, "AutoEmotions did not drive happy");
        Check(sawMouth, "AutoLipSync did not drive aa");

        Check(ctrl.Actions.TryPlay(CharacterAction.Wave, fadeSeconds: 0f, repeat: true), "Wave action failed");
        ctrl.Runtime.ForceTPose = true;
        ctrl.Step(0.3f);
        Check(doc.TryGetHumanoidNode(HumanoidBone.RightUpperArm, out var armIdx), "Missing arm");
        Check(Quaternion.Dot(doc.Nodes[armIdx].LocalRotation, ctrl.Runtime.Pose.LocalRotations[armIdx]) > 0.9999f, "ForceTPose did not hold rest rotation");

        ctrl.Runtime.ForceTPose = false;
        ctrl.Runtime.SeekClip(0.5f);
        Check(MathF.Abs(ctrl.Runtime.ClipTimeSeconds - 0.5f) < 0.02f, "SeekClip did not move clip time");
    }

    private static void Validator_Exporter_MeshUtility_Cloth_Showcase_And_CamerasAllSucceed()
    {
        var doc = ProceduralAvatarBuilder.CreateCyberIdolTestAvatar();

        var report = VrmValidator.Validate(doc);
        Check(report.IsValid, "Procedural avatar should validate cleanly");
        Eq(15, report.RequiredHumanoidMapped, "Required humanoid count");
        Eq(52, report.ArKit52.TotalCount, "ARKit 52 count");
        using var parsedJson = JsonDocument.Parse(report.ToJson());
        Check(parsedJson.RootElement.GetProperty("isValid").GetBoolean(), "Validation JSON isValid false");

        var exported = VrmDocumentExporter.Export(doc);
        Check(exported.IsRoundTripClean, "Round-trip diffs: " + string.Join("; ", exported.RoundTripDifferences));
        var reloaded = VrmLoader.LoadFromBytes(exported.GlbBytes);
        Eq(VrmSpecVersion.Vrm1, reloaded.Metadata.SpecVersion, "Reloaded VrmSpecVersion");
        Eq(doc.HumanoidBones.Count, reloaded.HumanoidBones.Count, "Reloaded humanoid count");
        Eq(doc.SpringBoneChains.Count, reloaded.SpringBoneChains.Count, "Reloaded spring count");

        var combined = MeshUtility.CombineMeshes(doc);
        Check(combined.After.MeshCount <= combined.Before.MeshCount, "CombineMeshes did not reduce mesh count");
        Eq(combined.Before.TriangleCount, combined.After.TriangleCount, "CombineMeshes triangle count");
        var stripped = MeshUtility.StripUnusedSkinJoints(doc);
        Check(stripped.After.TotalSkinJoints <= stripped.Before.TotalSkinJoints, "StripUnusedSkinJoints increased joints");
        var headless = MeshUtility.CreateFirstPersonHeadlessVariant(doc);
        Check(headless.After.TriangleCount <= headless.Before.TriangleCount, "Headless split increased triangles");

        var runtime = new AvatarRuntime(doc);
        runtime.Cloth.Enabled = true;
        runtime.Cloth.Reset(runtime.Pose);
        var y0 = runtime.Cloth.WorldPositions[^1].Y;
        for (var i = 0; i < 30; i++) runtime.Step(1f / 60f);
        Check(VrmMath.IsFinite(runtime.Cloth.WorldPositions[^1]), "Cloth particle non-finite");
        Check(MathF.Abs(runtime.Cloth.WorldPositions[^1].Y - y0) > 1e-4f, "Cloth did not simulate");

        var showcase = MToonShowcaseRenderer.Render(cellSize: 32);
        Eq(14, showcase.Rows.Count, "Showcase row count");
        Eq(32 * 4, showcase.Width, "Showcase width");
        Eq(32 * 14, showcase.Height, "Showcase height");
        Eq(showcase.Width * showcase.Height * 4, showcase.BgraPixels.Length, "Showcase pixel buffer length");

        var cam = new StageCamera();
        var eyeBefore = cam.Eye;
        Check(cam.Pan(0.25f, -0.1f), "Camera.Pan returned false");
        Check(Vector3.Distance(eyeBefore, cam.Eye) > 0.01f, "Camera.Pan did not move eye");
        var faceCam = StageCamera.CreateFaceCamera(runtime.Pose);
        var fpCam = StageCamera.CreateFirstPersonCamera(runtime.Pose);
        Check(VrmMath.IsFinite(faceCam.Eye) && VrmMath.IsFinite(faceCam.Target), "FaceCamera non-finite");
        Check(VrmMath.IsFinite(fpCam.Eye) && VrmMath.IsFinite(fpCam.Target), "FirstPersonCamera non-finite");
    }
}

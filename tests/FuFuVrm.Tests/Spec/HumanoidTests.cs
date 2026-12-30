using System.Numerics;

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
/// Humanoid tests: bone specification / hierarchy validation, T-pose, Vrm10Retarget and the
/// Vrm10RuntimeControlRig core. All numbers come from the decompiled UniVRM 10 sources
/// (Vrm10HumanoidBoneSpecification, Vrm10TPose, Vrm10Retarget, Vrm10RuntimeControlRig, Vrm10ControlBone,
/// InitRotationPoseProvider / BoneInitialRotation, AnimatorPoseProvider).
/// </summary>
internal static class HumanoidTests
{
    private const float Eps = 1e-4f;

    // fixture node indices
    private const int RootNode = 0;
    private const int HipsNode = 1;
    private const int SpineNode = 2;
    private const int ChestNode = 3;
    private const int NeckNode = 4;
    private const int HeadNode = 5;
    private const int LeftUpperLegNode = 6;
    private const int LeftLowerLegNode = 7;
    private const int LeftFootNode = 8;
    private const int RightUpperLegNode = 9;
    private const int RightLowerLegNode = 10;
    private const int RightFootNode = 11;
    private const int LeftUpperArmNode = 12;
    private const int LeftLowerArmNode = 13;
    private const int LeftHandNode = 14;
    private const int RightUpperArmNode = 15;
    private const int RightLowerArmNode = 16;
    private const int RightHandNode = 17;

    private const float Deg10 = MathF.PI / 18f;
    private const float Deg15 = MathF.PI / 12f;
    private const float Deg20 = MathF.PI / 9f;

    private static readonly Quaternion NeckRest = Quaternion.CreateFromAxisAngle(Vector3.UnitX, Deg10);
    private static readonly Quaternion HeadRest = Quaternion.CreateFromAxisAngle(Vector3.UnitY, Deg15);
    private static readonly Quaternion LeftLowerArmRest = Quaternion.CreateFromAxisAngle(Vector3.UnitY, Deg20);

    public static void RunAll(Action<string, Action> run)
    {
        run("HM-01 humanoid spec: 15 required bones, parents, unity ordinals, v0/v1 keys", Test_Spec);
        run("HM-02 validation: missing required / unknown name / hierarchy mismatch / needs-parent", Test_ValidationIssues);
        run("HM-03 validation: T-pose hierarchy is valid, VRM0 thumb names migrate", Test_ValidationOk);
        run("HM-04 T-pose: root-local world transforms, normalized identity, round trip", Test_TPose);
        run("HM-05 retarget identity: sink stays exactly on its T-pose", Test_RetargetIdentity);
        run("HM-06 retarget: one rotation change + hips scaled by the T-pose height ratio", Test_RetargetRotation);
        run("HM-07 control rig step: normalized rotation -> target local rotation + hips snap", Test_ControlRigStep);
        run("HM-08 EnforceTPose resets a perturbed control rig to the T-pose", Test_EnforceTPose);
    }

    // ---------- fixture ----------

    /// <summary>
    /// A 19-node T-pose skeleton: root -> hips -> spine -> chest -> neck -> head, both legs and both arms
    /// (arms out along +/-X, authored rest rotations: neck 10 deg X, head 15 deg Y, left lower arm 20 deg Y).
    /// </summary>
    private static SkeletonNode[] TposeNodes(float hipsY = 1f) => new[]
    {
        new SkeletonNode(),                                                                                     // 0 root
        new SkeletonNode { ParentIndex = RootNode, LocalPosition = new Vector3(0f, hipsY, 0f) },                 // 1 hips
        new SkeletonNode { ParentIndex = HipsNode, LocalPosition = new Vector3(0f, 0.1f, 0f) },                  // 2 spine
        new SkeletonNode { ParentIndex = SpineNode, LocalPosition = new Vector3(0f, 0.1f, 0f) },                 // 3 chest
        new SkeletonNode { ParentIndex = ChestNode, LocalPosition = new Vector3(0f, 0.2f, 0f), LocalRotation = NeckRest }, // 4 neck
        new SkeletonNode { ParentIndex = NeckNode, LocalPosition = new Vector3(0f, 0.1f, 0f), LocalRotation = HeadRest },  // 5 head
        new SkeletonNode { ParentIndex = HipsNode, LocalPosition = new Vector3(0.1f, 0f, 0f) },                  // 6 left upper leg
        new SkeletonNode { ParentIndex = LeftUpperLegNode, LocalPosition = new Vector3(0f, -0.4f, 0f) },         // 7 left lower leg
        new SkeletonNode { ParentIndex = LeftLowerLegNode, LocalPosition = new Vector3(0f, -0.4f, 0f) },         // 8 left foot
        new SkeletonNode { ParentIndex = HipsNode, LocalPosition = new Vector3(-0.1f, 0f, 0f) },                 // 9 right upper leg
        new SkeletonNode { ParentIndex = RightUpperLegNode, LocalPosition = new Vector3(0f, -0.4f, 0f) },        // 10 right lower leg
        new SkeletonNode { ParentIndex = RightLowerLegNode, LocalPosition = new Vector3(0f, -0.4f, 0f) },        // 11 right foot
        new SkeletonNode { ParentIndex = ChestNode, LocalPosition = new Vector3(0.15f, 0.1f, 0f) },              // 12 left upper arm
        new SkeletonNode { ParentIndex = LeftUpperArmNode, LocalPosition = new Vector3(0.25f, 0f, 0f), LocalRotation = LeftLowerArmRest }, // 13
        new SkeletonNode { ParentIndex = LeftLowerArmNode, LocalPosition = new Vector3(0.25f, 0f, 0f) },         // 14 left hand
        new SkeletonNode { ParentIndex = ChestNode, LocalPosition = new Vector3(-0.15f, 0.1f, 0f) },             // 15 right upper arm
        new SkeletonNode { ParentIndex = RightUpperArmNode, LocalPosition = new Vector3(-0.25f, 0f, 0f) },       // 16 right lower arm
        new SkeletonNode { ParentIndex = RightLowerArmNode, LocalPosition = new Vector3(-0.25f, 0f, 0f) },       // 17 right hand
    };

    private static Dictionary<HumanoidBone, int> FixtureMap() => new()
    {
        [HumanoidBone.Hips] = HipsNode,
        [HumanoidBone.Spine] = SpineNode,
        [HumanoidBone.Chest] = ChestNode,
        [HumanoidBone.Neck] = NeckNode,
        [HumanoidBone.Head] = HeadNode,
        [HumanoidBone.LeftUpperLeg] = LeftUpperLegNode,
        [HumanoidBone.LeftLowerLeg] = LeftLowerLegNode,
        [HumanoidBone.LeftFoot] = LeftFootNode,
        [HumanoidBone.RightUpperLeg] = RightUpperLegNode,
        [HumanoidBone.RightLowerLeg] = RightLowerLegNode,
        [HumanoidBone.RightFoot] = RightFootNode,
        [HumanoidBone.LeftUpperArm] = LeftUpperArmNode,
        [HumanoidBone.LeftLowerArm] = LeftLowerArmNode,
        [HumanoidBone.LeftHand] = LeftHandNode,
        [HumanoidBone.RightUpperArm] = RightUpperArmNode,
        [HumanoidBone.RightLowerArm] = RightLowerArmNode,
        [HumanoidBone.RightHand] = RightHandNode,
    };

    private static VrmDoc Doc(IReadOnlyDictionary<HumanoidBone, int> map, VrmSpecVersion version = VrmSpecVersion.Vrm1)
    {
        var doc = new VrmDoc { SourceVersion = version };
        foreach (var pair in map)
        {
            doc.HumanoidBones[HumanoidBoneSpecification.ToVrm1Key(pair.Key)] = pair.Value;
        }

        return doc;
    }

    private static HumanoidRig MakeRig(out Skeleton skeleton, float hipsY = 1f)
    {
        skeleton = new Skeleton(TposeNodes(hipsY));
        return HumanoidRig.FromDoc(Doc(FixtureMap()), skeleton);
    }

    // ---------- assertion helpers ----------

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new Exception(message);
        }
    }

    private static void NearVec(Vector3 actual, Vector3 expected, string what, float eps = Eps)
        => Check(Vector3.Distance(actual, expected) <= eps, $"{what}: expected {expected}, got {actual}");

    private static void NearQuat(Quaternion actual, Quaternion expected, string what, float eps = Eps)
    {
        var dot = MathF.Abs(Quaternion.Dot(Quaternion.Normalize(actual), Quaternion.Normalize(expected)));
        Check(1f - dot <= eps, $"{what}: expected {expected}, got {actual}");
    }

    private static EuclideanTransform Require(IHumanoidTPoseProvider provider, HumanoidBone bone)
        => provider.GetWorldTransform(bone) ?? throw new Exception($"provider has no transform for {bone}");

    // ---------- HM-01 ----------

    private static void Test_Spec()
    {
        Check(HumanoidBoneSpecification.Definitions.Count == 55, "the table has 55 bones");
        Check(Enum.GetValues<HumanoidBone>().Length == 55, "the enum has 55 values");

        var required = HumanoidBoneSpecification.RequiredBones;
        Check(required.Count == 15, $"15 required bones, got {required.Count}");
        foreach (var bone in new[]
                 {
                     HumanoidBone.Hips, HumanoidBone.Spine, HumanoidBone.Head,
                     HumanoidBone.LeftUpperLeg, HumanoidBone.LeftLowerLeg, HumanoidBone.LeftFoot,
                     HumanoidBone.RightUpperLeg, HumanoidBone.RightLowerLeg, HumanoidBone.RightFoot,
                     HumanoidBone.LeftUpperArm, HumanoidBone.LeftLowerArm, HumanoidBone.LeftHand,
                     HumanoidBone.RightUpperArm, HumanoidBone.RightLowerArm, HumanoidBone.RightHand,
                 })
        {
            Check(required.Contains(bone), $"{bone} must be required");
        }

        Check(!required.Contains(HumanoidBone.Chest), "chest is optional");
        Check(!required.Contains(HumanoidBone.Neck), "neck is optional");
        Check(!required.Contains(HumanoidBone.LeftShoulder), "shoulder is optional");
        Check(HumanoidBoneSpecification.Definitions.Count(d => d.IsRequired) == 15, "exactly 15 rows flagged required");

        var hips = HumanoidBoneSpecification.GetDefine(HumanoidBone.Hips);
        Check(hips.ParentBone is null && hips.NeedsParentBone is null, "hips has no parent");
        Check(hips.UnityBone == UnityHumanBodyBones.Hips, "hips unity ordinal 0");

        var spine = HumanoidBoneSpecification.GetDefine(HumanoidBone.Spine);
        Check(spine.ParentBone == HumanoidBone.Hips && spine.NeedsParentBone is null, "spine parent hips");
        Check(spine.UnityBone == UnityHumanBodyBones.Spine, "spine unity ordinal 7");

        var upperChest = HumanoidBoneSpecification.GetDefine(HumanoidBone.UpperChest);
        Check(upperChest.ParentBone == HumanoidBone.Chest && upperChest.NeedsParentBone == true, "upperChest needs chest");
        Check(upperChest.UnityBone == UnityHumanBodyBones.UpperChest, "upperChest unity ordinal 54");

        var neck = HumanoidBoneSpecification.GetDefine(HumanoidBone.Neck);
        Check(neck.ParentBone == HumanoidBone.UpperChest && neck.NeedsParentBone == false, "neck parent upperChest, skippable");

        var head = HumanoidBoneSpecification.GetDefine(HumanoidBone.Head);
        Check(head.ParentBone == HumanoidBone.Neck && head.NeedsParentBone == false && head.IsRequired, "head");

        var leftUpperArm = HumanoidBoneSpecification.GetDefine(HumanoidBone.LeftUpperArm);
        Check(leftUpperArm.ParentBone == HumanoidBone.LeftShoulder && leftUpperArm.NeedsParentBone == false, "left upper arm parent shoulder");
        Check(leftUpperArm.UnityBone == UnityHumanBodyBones.LeftUpperArm, "left upper arm unity ordinal 13");

        var metacarpal = HumanoidBoneSpecification.GetDefine(HumanoidBone.LeftThumbMetacarpal);
        Check(metacarpal.ParentBone == HumanoidBone.LeftHand && metacarpal.NeedsParentBone is null, "thumb metacarpal parent hand");
        Check(metacarpal.UnityBone == UnityHumanBodyBones.LeftThumbProximal, "VRM thumb metacarpal == Unity thumb proximal (24)");

        var proximal = HumanoidBoneSpecification.GetDefine(HumanoidBone.LeftThumbProximal);
        Check(proximal.ParentBone == HumanoidBone.LeftThumbMetacarpal && proximal.NeedsParentBone == true, "thumb proximal needs metacarpal");
        Check(proximal.UnityBone == UnityHumanBodyBones.LeftThumbIntermediate, "VRM thumb proximal == Unity thumb intermediate (25)");

        foreach (var definition in HumanoidBoneSpecification.Definitions)
        {
            var unity = HumanoidBoneSpecification.ConvertToUnityBone(definition.Bone);
            Check(unity == definition.UnityBone, $"{definition.Bone} unity mapping");
            Check(HumanoidBoneSpecification.ConvertFromUnityBone(unity) == definition.Bone, $"{definition.Bone} unity round trip");
        }

        Check(Enum.GetValues<UnityHumanBodyBones>().Length == 56, "Unity ordinals 0..55");
        Check((int)UnityHumanBodyBones.LastBone == 55, "LastBone == 55");

        Check(HumanoidBoneSpecification.ToVrm1Key(HumanoidBone.LeftUpperArm) == "leftUpperArm", "vrm1 key camelCase");
        Check(HumanoidBoneSpecification.ToVrm1Key(HumanoidBone.Hips) == "hips", "vrm1 key hips");
        Check(HumanoidBoneSpecification.TryParseVrm1Key("hips", out var parsed) && parsed == HumanoidBone.Hips, "parse vrm1 hips");
        Check(!HumanoidBoneSpecification.TryParseVrm1Key("tail", out _), "unknown key rejected");

        Check(HumanoidBoneSpecification.TryParseVrm0Key("leftThumbProximal", out var v0Proximal)
              && v0Proximal == HumanoidBone.LeftThumbMetacarpal, "v0 leftThumbProximal -> VRM1 LeftThumbMetacarpal");
        Check(HumanoidBoneSpecification.TryParseVrm0Key("leftThumbIntermediate", out var v0Intermediate)
              && v0Intermediate == HumanoidBone.LeftThumbProximal, "v0 leftThumbIntermediate -> VRM1 LeftThumbProximal");
        Check(HumanoidBoneSpecification.TryParseVrm0Key("leftThumbDistal", out var v0Distal)
              && v0Distal == HumanoidBone.LeftThumbDistal, "v0 leftThumbDistal -> LeftThumbDistal");
        Check(!HumanoidBoneSpecification.TryParseVrm0Key("leftThumbMetacarpal", out _), "v0 has no leftThumbMetacarpal key");
    }

    // ---------- HM-02 ----------

    private static void Test_ValidationIssues()
    {
        // (a) missing required bone
        var missingDoc = Doc(FixtureMap());
        missingDoc.HumanoidBones.Remove("leftHand");
        var missing = HumanoidRig.FromDoc(missingDoc, new Skeleton(TposeNodes())).Validate();
        Check(missing.Has(HumanoidIssueKind.MissingRequiredBone, HumanoidBone.LeftHand), "left hand reported missing");
        Check(missing.Count(HumanoidIssueKind.MissingRequiredBone) == 1, $"only leftHand is missing, got: {missing.Summarize()}");
        Check(!missing.Has(HumanoidIssueKind.ParentHierarchyMismatch), "removing leftHand does not break the hierarchy");

        // (b) unknown bone name
        var unknownDoc = Doc(FixtureMap());
        unknownDoc.HumanoidBones["tail"] = HeadNode;
        var unknown = HumanoidRig.FromDoc(unknownDoc, new Skeleton(TposeNodes())).Validate();
        Check(unknown.Has(HumanoidIssueKind.UnknownBoneName), "unknown name reported");
        Check(unknown.Count(HumanoidIssueKind.UnknownBoneName) == 1, "one unknown name");
        Check(!unknown.Has(HumanoidIssueKind.DuplicateNode), "unknown names do not claim nodes");
        Check(!unknown.Has(HumanoidIssueKind.MissingRequiredBone), "nothing else broke");

        // (c) node index outside the skeleton
        var outOfRangeDoc = Doc(FixtureMap());
        outOfRangeDoc.HumanoidBones["leftHand"] = 99;
        var outOfRange = HumanoidRig.FromDoc(outOfRangeDoc, new Skeleton(TposeNodes())).Validate();
        Check(outOfRange.Has(HumanoidIssueKind.NodeOutOfRange, HumanoidBone.LeftHand), "out of range node");

        // (d) hierarchy mismatch: head parented to hips instead of neck
        var wrongNodes = TposeNodes();
        wrongNodes[HeadNode].ParentIndex = HipsNode;
        var mismatch = HumanoidRig.FromDoc(Doc(FixtureMap()), new Skeleton(wrongNodes)).Validate();
        Check(mismatch.Has(HumanoidIssueKind.ParentHierarchyMismatch, HumanoidBone.Head), "head under hips is reported");
        Check(mismatch.Count(HumanoidIssueKind.ParentHierarchyMismatch) == 1, $"only the head is misplaced, got: {mismatch.Summarize()}");

        // (e) needs-parent: thumb proximal present without the metacarpal
        var nodes = TposeNodes().Append(new SkeletonNode { ParentIndex = LeftHandNode, LocalPosition = new Vector3(0.05f, 0f, 0f) }).ToArray();
        var thumbDoc = Doc(FixtureMap());
        thumbDoc.HumanoidBones["leftThumbProximal"] = 18;
        var needsParent = HumanoidRig.FromDoc(thumbDoc, new Skeleton(nodes)).Validate();
        Check(needsParent.Has(HumanoidIssueKind.MissingParentBone, HumanoidBone.LeftThumbProximal), "thumb proximal requires the metacarpal");
        Check(!needsParent.Has(HumanoidIssueKind.ParentHierarchyMismatch, HumanoidBone.LeftThumbProximal), "the node still hangs off the hand");

        // (f) two bones claiming the same node
        var duplicateDoc = Doc(FixtureMap());
        duplicateDoc.HumanoidBones["leftLowerArm"] = LeftHandNode;
        var duplicate = HumanoidRig.FromDoc(duplicateDoc, new Skeleton(TposeNodes())).Validate();
        Check(duplicate.Has(HumanoidIssueKind.DuplicateNode), "a node claimed by two bones is reported");
    }

    // ---------- HM-03 ----------

    private static void Test_ValidationOk()
    {
        var rig = MakeRig(out _);
        var report = rig.Validate();
        Check(report.IsValid, $"the T-pose fixture must be valid: {report.Summarize()}");
        Check(report.Issues.Count == 0, "no issues");
        Check(rig.BoneCount == FixtureMap().Count, "all 17 fixture bones are bound");
        Check(rig.NodeOf(HumanoidBone.LeftHand) == LeftHandNode, "left hand node");
        Check(rig.NearestHumanoidAncestor(HumanoidBone.LeftLowerArm) == HumanoidBone.LeftUpperArm, "nearest ancestor");
        Check(rig.ExpectedParentBone(HumanoidBone.LeftUpperArm) == HumanoidBone.Chest, "shoulder is skipped -> chest is the expected parent");
        Check(rig.ExpectedParentBone(HumanoidBone.Head) == HumanoidBone.Neck, "head parent is neck");

        // VRM 0.x thumb chain: 0.x Proximal -> VRM1 Metacarpal, 0.x Intermediate -> VRM1 Proximal
        var nodes = TposeNodes().Concat(new[]
        {
            new SkeletonNode { ParentIndex = LeftHandNode, LocalPosition = new Vector3(0.05f, 0f, 0f) }, // 18 metacarpal
            new SkeletonNode { ParentIndex = 18, LocalPosition = new Vector3(0.03f, 0f, 0f) },            // 19 proximal
            new SkeletonNode { ParentIndex = 19, LocalPosition = new Vector3(0.02f, 0f, 0f) },            // 20 distal
        }).ToArray();
        var v0Doc = Doc(FixtureMap(), VrmSpecVersion.Vrm0);
        v0Doc.HumanoidBones["leftThumbProximal"] = 18;
        v0Doc.HumanoidBones["leftThumbIntermediate"] = 19;
        v0Doc.HumanoidBones["leftThumbDistal"] = 20;
        var v0Rig = HumanoidRig.FromDoc(v0Doc, new Skeleton(nodes));
        var v0Report = v0Rig.Validate();
        Check(v0Report.IsValid, $"the v0 thumb chain must be valid: {v0Report.Summarize()}");
        Check(v0Rig.NodeOf(HumanoidBone.LeftThumbMetacarpal) == 18, "v0 leftThumbProximal -> LeftThumbMetacarpal");
        Check(v0Rig.NodeOf(HumanoidBone.LeftThumbProximal) == 19, "v0 leftThumbIntermediate -> LeftThumbProximal");
        Check(v0Rig.NodeOf(HumanoidBone.LeftThumbDistal) == 20, "v0 leftThumbDistal -> LeftThumbDistal");
    }

    // ---------- HM-04 ----------

    private static void Test_TPose()
    {
        var rig = MakeRig(out var skeleton);
        var tp = rig.CaptureTPose();

        var cos20 = MathF.Cos(Deg20);
        var sin20 = MathF.Sin(Deg20);

        NearVec(Require(tp, HumanoidBone.Hips).Translation, new Vector3(0f, 1f, 0f), "hips");
        NearVec(Require(tp, HumanoidBone.LeftFoot).Translation, new Vector3(0.1f, 0.2f, 0f), "left foot");
        NearVec(Require(tp, HumanoidBone.RightHand).Translation, new Vector3(-0.65f, 1.3f, 0f), "right hand");
        NearVec(Require(tp, HumanoidBone.LeftLowerArm).Translation, new Vector3(0.4f, 1.3f, 0f), "left lower arm");
        NearVec(Require(tp, HumanoidBone.LeftHand).Translation,
            new Vector3(0.4f + 0.25f * cos20, 1.3f, -0.25f * sin20), "left hand (bent 20 deg about Y)");
        NearVec(Require(tp, HumanoidBone.Head).Translation,
            new Vector3(0f, 1.4f + 0.1f * MathF.Cos(Deg10), 0.1f * MathF.Sin(Deg10)), "head (neck tilted 10 deg about X)");
        NearQuat(Require(tp, HumanoidBone.Head).Rotation, NeckRest * HeadRest, "head world rotation = neck * head");
        NearQuat(Require(tp, HumanoidBone.LeftLowerArm).Rotation, LeftLowerArmRest, "left lower arm world rotation");
        Check(tp.GetWorldTransform(HumanoidBone.LeftToes) is null, "toes are not part of the rig");
        Check(tp.Count == FixtureMap().Count, "T-pose has one entry per mapped bone");

        // normalized rotation of the rest pose is the identity on every bone
        var provider = new HumanoidInitPoseProvider(rig);
        foreach (var pair in rig.BoneToNode)
        {
            NearQuat(provider.GetNormalizedLocalRotation(pair.Key, null), Quaternion.Identity, $"T-pose normalized {pair.Key}");
        }

        NearVec(provider.GetRawHipsPosition(), new Vector3(0f, 1f, 0f), "raw hips of the T-pose");
        Check(provider.GetWorldTransform(HumanoidBone.Hips) is not null, "init provider exposes the T-pose world map");

        // identity normalized rotation de-normalizes back to the authored rest rotation
        var headGlobal = Require(tp, HumanoidBone.Head).Rotation;
        NearQuat(HumanoidPoseMath.LocalRotationFromNormalized(headGlobal, HeadRest, Quaternion.Identity), HeadRest,
            "normalized identity -> rest local rotation");

        // normalize / de-normalize round trip
        var tilted = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.7f);
        var normalized = HumanoidPoseMath.NormalizedLocalRotation(headGlobal, HeadRest, tilted);
        Check(1f - MathF.Abs(Quaternion.Dot(normalized, Quaternion.Identity)) > 0.01f, "a tilted head normalizes to a non-identity rotation");
        NearQuat(HumanoidPoseMath.LocalRotationFromNormalized(headGlobal, HeadRest, normalized), tilted, "normalize -> de-normalize round trip");

        // while the parent stays at rest, the normalized rotation equals the world-space delta G * inverse(G0)
        skeleton.SetLocalRotation(LeftLowerArmNode, tilted);
        skeleton.MarkDirty();
        var worldDelta = skeleton.GetWorldRotation(LeftLowerArmNode) * Quaternion.Inverse(Require(tp, HumanoidBone.LeftLowerArm).Rotation);
        NearQuat(provider.GetNormalizedLocalRotation(HumanoidBone.LeftLowerArm, HumanoidBone.LeftUpperArm), worldDelta,
            "normalized == world delta while the parent is at rest");
    }

    // ---------- HM-05 ----------

    private static void Test_RetargetIdentity()
    {
        var rig = MakeRig(out var skeleton);
        var rest = rig.CaptureRestPose();
        var sourceTPose = rig.CaptureTPose();
        var controlRig = new HumanoidControlRig(rig);

        // a source pose identical to the T-pose: every normalized rotation identity, hips on the T-pose hips
        var sourcePose = HumanoidPose.CreateTPose(sourceTPose.HipsPosition);

        HumanoidRetarget.Retarget(
            new HumanoidPoseSource(sourcePose, sourceTPose),
            new HumanoidPoseSink(controlRig, controlRig));
        controlRig.Process();

        foreach (var pair in rig.BoneToNode)
        {
            Check(rest.TryGet(pair.Key, out var restBone), $"rest snapshot for {pair.Key}");
            NearQuat(skeleton.LocalRotation(restBone.Node), restBone.InitialLocalRotation, $"local rotation {pair.Key}");
            var controlBone = controlRig.GetControlBone(pair.Key);
            Check(controlBone is not null, $"control bone for {pair.Key}");
            NearQuat(controlBone!.LocalRotation, Quaternion.Identity, $"normalized rotation {pair.Key}");
        }

        NearVec(skeleton.GetWorldPosition(HipsNode), new Vector3(0f, 1f, 0f), "hips stay on the T-pose hips");
        NearVec(controlRig.HipBone!.Position, new Vector3(0f, 1f, 0f), "control hips position");
        Check(controlRig.Bones.Count == FixtureMap().Count, "a control bone per mapped bone");
    }

    // ---------- HM-06 ----------

    private static void Test_RetargetRotation()
    {
        // source model: 1.0 m hips. sink model: 1.2 m hips => hips offset is scaled by 1.2
        var sourceRig = MakeRig(out _, 1f);
        var sourceTPose = sourceRig.CaptureTPose();

        var sinkRig = MakeRig(out var sinkSkeleton, 1.2f);
        var sinkRest = sinkRig.CaptureRestPose();
        var controlRig = new HumanoidControlRig(sinkRig);

        var sourcePose = new HumanoidPose { RawHipsPosition = new Vector3(0.05f, 1.05f, 0f) };
        var upperArmDelta = Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 6f); // 30 deg about X
        var lowerArmDelta = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.7f);
        sourcePose.SetNormalizedLocalRotation(HumanoidBone.LeftUpperArm, upperArmDelta);
        sourcePose.SetNormalizedLocalRotation(HumanoidBone.LeftLowerArm, lowerArmDelta);

        HumanoidRetarget.Retarget(
            new HumanoidPoseSource(sourcePose, sourceTPose),
            new HumanoidPoseSink(controlRig, controlRig));
        controlRig.Process();

        // LeftUpperArm rest: L0 = identity, G0 = identity  =>  local = normalized
        NearQuat(sinkSkeleton.LocalRotation(LeftUpperArmNode), upperArmDelta, "left upper arm local = normalized");
        // LeftLowerArm rest: L0 = G0 = 20 deg about Y  =>  local = L0 * inverse(G0) * N * G0 = N * L0
        NearQuat(sinkSkeleton.LocalRotation(LeftLowerArmNode), lowerArmDelta * LeftLowerArmRest, "left lower arm local = N * L0");
        // bones the source left at identity are reset to their rest rotation
        NearQuat(sinkSkeleton.LocalRotation(LeftHandNode), Quaternion.Identity, "left hand stays on its rest rotation");
        NearQuat(sinkSkeleton.LocalRotation(RightUpperArmNode), Quaternion.Identity, "right upper arm stays on its rest rotation");
        NearQuat(sinkSkeleton.LocalRotation(HeadNode), HeadRest, "head stays on its rest rotation");
        NearQuat(sinkSkeleton.LocalRotation(NeckNode), NeckRest, "neck stays on its rest rotation");

        // hips: sinkTposeHips + (sourceRawHips - sourceTposeHips) * (sinkTposeHipsY / sourceTposeHipsY)
        Check(sinkRest.TryGet(HumanoidBone.Hips, out var sinkHipsRest), "sink hips rest");
        var expectedHips = sinkHipsRest.InitialGlobalPosition
                           + (new Vector3(0.05f, 1.05f, 0f) - sourceTPose.HipsPosition) * (1.2f / 1.0f);
        NearVec(sinkSkeleton.GetWorldPosition(HipsNode), expectedHips, "hips scaled by the T-pose height ratio");
        NearVec(expectedHips, new Vector3(0.06f, 1.26f, 0f), "expected hips numbers");

        // the source T-pose provider is untouched by the retarget
        NearVec(sourceTPose.HipsPosition, new Vector3(0f, 1f, 0f), "source T-pose hips unchanged");
    }

    // ---------- HM-07 ----------

    private static void Test_ControlRigStep()
    {
        var rig = MakeRig(out var skeleton);
        var controlRig = new HumanoidControlRig(rig);

        Check(controlRig.Bones.Count == FixtureMap().Count, "a control bone per mapped humanoid bone");
        Check(controlRig.HipBone is not null && controlRig.HipBone.BoneType == HumanoidBone.Hips, "hips is the control rig root");
        Check(controlRig.HipBone!.ParentBone is null, "hips has no control parent");
        Check(controlRig.GetControlBone(HumanoidBone.LeftLowerArm)!.ParentBone == HumanoidBone.LeftUpperArm, "control parent = nearest humanoid ancestor");
        Check(controlRig.GetControlBone(HumanoidBone.LeftUpperArm)!.ParentBone == HumanoidBone.Chest, "shoulder skipped: upper arm hangs off chest");

        // the control rig's T-pose = the initial target positions (root-local), rotation identity
        var controlHead = Require(controlRig, HumanoidBone.Head);
        NearVec(controlHead.Translation,
            new Vector3(0f, 1.4f + 0.1f * MathF.Cos(Deg10), 0.1f * MathF.Sin(Deg10)), "control rig T-pose head position");
        NearQuat(controlHead.Rotation, Quaternion.Identity, "control rig T-pose rotation is identity");
        Check(controlRig.GetWorldTransform(HumanoidBone.LeftToes) is null, "unmapped bones have no control bone");

        // one control-rig step
        var normalized = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.9f);
        controlRig.SetNormalizedLocalRotation(HumanoidBone.LeftLowerArm, normalized);
        controlRig.SetRawHipsPosition(new Vector3(0.1f, 1.05f, 0f));
        controlRig.Process();

        NearQuat(controlRig.GetControlBone(HumanoidBone.LeftLowerArm)!.LocalRotation, normalized, "control bone stores the normalized rotation");
        NearQuat(skeleton.LocalRotation(LeftLowerArmNode), normalized * LeftLowerArmRest,
            "target local = L0 * inverse(G0) * N * G0");
        NearVec(skeleton.GetWorldPosition(HipsNode), new Vector3(0.1f, 1.05f, 0f), "hips node snaps to the control hips position");
        NearQuat(skeleton.LocalRotation(LeftUpperArmNode), Quaternion.Identity, "untouched bones keep their rest rotation");
        NearQuat(skeleton.LocalRotation(HeadNode), HeadRest, "head keeps its rest rotation");
        NearQuat(skeleton.LocalRotation(NeckNode), NeckRest, "neck keeps its rest rotation");
    }

    // ---------- HM-08 ----------

    private static void Test_EnforceTPose()
    {
        var rig = MakeRig(out var skeleton);
        var rest = rig.CaptureRestPose();
        var controlRig = new HumanoidControlRig(rig);

        // perturb every kind of control: normalized rotations + hips position, then apply
        controlRig.SetNormalizedLocalRotation(HumanoidBone.LeftLowerArm, Quaternion.CreateFromAxisAngle(Vector3.UnitX, 1.0f));
        controlRig.SetNormalizedLocalRotation(HumanoidBone.Spine, Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.4f));
        controlRig.SetNormalizedLocalRotation(HumanoidBone.Head, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.3f));
        controlRig.SetRawHipsPosition(new Vector3(0.3f, 0.8f, 0f));
        controlRig.Process();

        NearVec(skeleton.GetWorldPosition(HipsNode), new Vector3(0.3f, 0.8f, 0f), "perturbed hips");
        Check(1f - MathF.Abs(Quaternion.Dot(skeleton.LocalRotation(SpineNode), Quaternion.Identity)) > 1e-3f, "perturbed spine");

        HumanoidRetarget.EnforceTPose(new HumanoidPoseSink(controlRig, controlRig));
        controlRig.Process();

        foreach (var pair in rig.BoneToNode)
        {
            Check(rest.TryGet(pair.Key, out var restBone), $"rest snapshot for {pair.Key}");
            NearQuat(skeleton.LocalRotation(restBone.Node), restBone.InitialLocalRotation, $"local rotation {pair.Key} restored");
            NearQuat(controlRig.GetControlBone(pair.Key)!.LocalRotation, Quaternion.Identity, $"normalized rotation {pair.Key} reset");
        }

        NearVec(skeleton.GetWorldPosition(HipsNode), new Vector3(0f, 1f, 0f), "hips restored to the T-pose hips position");
        NearQuat(skeleton.LocalRotation(HeadNode), HeadRest, "head back on its rest rotation");
        NearQuat(skeleton.LocalRotation(LeftLowerArmNode), LeftLowerArmRest, "left lower arm back on its rest rotation");

        // the same reset driven by the Vrm10TPose animation (identity normalized rotations, hips-only T-pose)
        controlRig.SetNormalizedLocalRotation(HumanoidBone.LeftUpperArm, Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.6f));
        controlRig.SetRawHipsPosition(new Vector3(-0.2f, 0.9f, 0f));
        controlRig.Process();
        NearVec(skeleton.GetWorldPosition(HipsNode), new Vector3(-0.2f, 0.9f, 0f), "perturbed again");

        var tposeAnimation = new HumanoidTPoseAnimation(new Vector3(0f, 1f, 0f));
        Check(tposeAnimation.GetWorldTransform(HumanoidBone.Head) is null, "Vrm10TPose only exposes the hips");
        NearQuat(tposeAnimation.GetNormalizedLocalRotation(HumanoidBone.LeftUpperArm, HumanoidBone.LeftShoulder),
            Quaternion.Identity, "Vrm10TPose never rotates a bone");

        HumanoidRetarget.Retarget(
            new HumanoidPoseSource(tposeAnimation, tposeAnimation),
            new HumanoidPoseSink(controlRig, controlRig));
        controlRig.Process();

        NearVec(skeleton.GetWorldPosition(HipsNode), new Vector3(0f, 1f, 0f), "hips back on the T-pose hips after the T-pose animation retarget");
        foreach (var pair in rig.BoneToNode)
        {
            Check(rest.TryGet(pair.Key, out var restBone), $"rest snapshot for {pair.Key}");
            NearQuat(skeleton.LocalRotation(restBone.Node), restBone.InitialLocalRotation,
                $"local rotation {pair.Key} restored by the T-pose animation");
        }
    }
}

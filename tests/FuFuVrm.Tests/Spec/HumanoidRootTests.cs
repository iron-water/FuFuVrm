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
/// L5 supplement: root-frame semantics for the humanoid normalized pose / retarget when the model root
/// carries a rotation and/or translation.
/// <para>
/// Evidence (study/decompiled/VRM10/UniVRM10):
/// <list type="bullet">
/// <item>Vrm10ControlBone.cs:78-80,93 — <c>_initialTargetGlobalRotation = controlTarget.rotation</c> (world);
/// <c>InitialTargetGlobalPosition = root.worldToLocalMatrix.MultiplyPoint(...)</c> (root-local);
/// <c>L = L0 * (inverse(G0) * N * G0)</c>.</item>
/// <item>Vrm10RuntimeControlRig.cs:27-28,55-56,75,85 — control-rig root under the VRM root with identity local
/// transform; <c>SetRawHipsPosition</c> does <c>_controlRigRoot.TransformPoint(position)</c>; normalized
/// rotation is stored on the control bone's <c>localRotation</c>.</item>
/// <item>Vrm10Retarget.cs:32-42 — copy source normalized rotations into the sink; root-local hips formula
/// <c>sinkTposeHips + (sourceRawHips - sourceTposeHips) * (sinkHipsY / sourceHipsY)</c>.</item>
/// <item>Vrm10Runtime.cs:85,95 — retarget runs first, then <c>ControlRig.Process()</c>.</item>
/// <item>BoneInitialRotation.cs:13,30 — <c>InitialGlobalRotation = transform.rotation</c> (world) and
/// <c>N = G0 * L0^-1 * L * G0^-1</c>; InitRotationPoseProvider.cs:40,72-75 — T-pose map and raw hips are
/// root-local.</item>
/// </list>
/// </para>
/// <para>
/// Frame convention: the Humanoid core uses UniVRM's world-frame normalized rotations (G0 = the bone's world
/// rest rotation) — <see cref="HumanoidInitPoseProvider"/> returns them and <see cref="HumanoidControlRig"/>
/// consumes them. Root-local (body-relative) deltas are bridged with
/// <see cref="HumanoidRootTransform.ToWorldNormalizedRotation"/> / <see cref="HumanoidRootTransform.ToRootLocalNormalizedRotation"/>,
/// and <see cref="HumanoidRootTransform.RetargetWithRoot"/> adds the root-frame conversion for the root-local
/// hips offset.
/// </para>
/// </summary>
internal static class HumanoidRootTests
{
    private const float Eps = 1e-4f;
    private const float QuatEps = 1e-5f;

    // fixture node indices
    private const int RootNode = 0;
    private const int HipsNode = 1;
    private const int SpineNode = 2;
    private const int ChestNode = 3;
    private const int NeckNode = 4;
    private const int HeadNode = 5;
    private const int LeftUpperArmNode = 6;
    private const int LeftLowerArmNode = 7;
    private const int LeftHandNode = 8;
    private const int RightUpperArmNode = 9;
    private const int RightLowerArmNode = 10;
    private const int RightHandNode = 11;

    private const float Deg10 = MathF.PI / 18f;
    private const float Deg15 = MathF.PI / 12f;
    private const float Deg20 = MathF.PI / 9f;

    private static readonly Quaternion NeckRest = Quaternion.CreateFromAxisAngle(Vector3.UnitX, Deg10);
    private static readonly Quaternion HeadRest = Quaternion.CreateFromAxisAngle(Vector3.UnitY, Deg15);
    private static readonly Quaternion LeftLowerArmRest = Quaternion.CreateFromAxisAngle(Vector3.UnitY, Deg20);

    private static readonly Quaternion Root90 = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2f);
    private static readonly Vector3 RootOffset = new(10f, 2f, -3f);

    private static readonly Quaternion Rx30 = Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 6f);
    private static readonly Quaternion Rz07 = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.7f);

    public static void RunAll(Action<string, Action> run)
    {
        run("HR-01 root-frame rotations: 90° Y and arbitrary root roundtrip (root-local <-> world)", Test_RotationRoundTrip);
        run("HR-02 root-frame positions: roundtrip + T-pose/rest captures stay root-local under a moved root", Test_PositionRoundTrip);
        run("HR-03 normalized rotation is a world-frame delta: 90° conjugation + arbitrary roundtrip", Test_NormalizedConjugation);
        run("HR-04 control rig under rotated+translated root: hips world = root * raw, world = N_world * G0_world", Test_ControlRigWithRoot);
        run("HR-05 RetargetWithRoot: identity roots == Retarget, common rotated root cancels", Test_RetargetWithRootCommonRoot);
        run("HR-06 RetargetWithRoot: source identity -> sink 90° root conjugates rotations, rotates+scales hips", Test_RetargetWithRootDifferentRoots);
    }

    // ---------- fixture ----------

    /// <summary>
    /// A 12-node T-pose rig: root -> hips -> spine -> chest -> {neck -> head, left arm chain, right arm chain}.
    /// Rest rotations: neck 10° X, head 15° Y, left lower arm 20° Y. Root node carries the root transform.
    /// </summary>
    private static SkeletonNode[] Nodes(float hipsY = 1f, Vector3 rootPosition = default, Quaternion? rootRotation = null) => new[]
    {
        new SkeletonNode { LocalPosition = rootPosition, LocalRotation = rootRotation ?? Quaternion.Identity }, // 0 root
        new SkeletonNode { ParentIndex = RootNode, LocalPosition = new Vector3(0f, hipsY, 0f) },                 // 1 hips
        new SkeletonNode { ParentIndex = HipsNode, LocalPosition = new Vector3(0f, 0.1f, 0f) },                  // 2 spine
        new SkeletonNode { ParentIndex = SpineNode, LocalPosition = new Vector3(0f, 0.1f, 0f) },                 // 3 chest
        new SkeletonNode { ParentIndex = ChestNode, LocalPosition = new Vector3(0f, 0.2f, 0f), LocalRotation = NeckRest },  // 4 neck
        new SkeletonNode { ParentIndex = NeckNode, LocalPosition = new Vector3(0f, 0.1f, 0f), LocalRotation = HeadRest },   // 5 head
        new SkeletonNode { ParentIndex = ChestNode, LocalPosition = new Vector3(0.15f, 0.1f, 0f) },              // 6 left upper arm
        new SkeletonNode { ParentIndex = LeftUpperArmNode, LocalPosition = new Vector3(0.25f, 0f, 0f), LocalRotation = LeftLowerArmRest }, // 7
        new SkeletonNode { ParentIndex = LeftLowerArmNode, LocalPosition = new Vector3(0.25f, 0f, 0f) },         // 8 left hand
        new SkeletonNode { ParentIndex = ChestNode, LocalPosition = new Vector3(-0.15f, 0.1f, 0f) },             // 9 right upper arm
        new SkeletonNode { ParentIndex = RightUpperArmNode, LocalPosition = new Vector3(-0.25f, 0f, 0f) },       // 10 right lower arm
        new SkeletonNode { ParentIndex = RightLowerArmNode, LocalPosition = new Vector3(-0.25f, 0f, 0f) },       // 11 right hand
    };

    private static Dictionary<HumanoidBone, int> BoneMap() => new()
    {
        [HumanoidBone.Hips] = HipsNode,
        [HumanoidBone.Spine] = SpineNode,
        [HumanoidBone.Chest] = ChestNode,
        [HumanoidBone.Neck] = NeckNode,
        [HumanoidBone.Head] = HeadNode,
        [HumanoidBone.LeftUpperArm] = LeftUpperArmNode,
        [HumanoidBone.LeftLowerArm] = LeftLowerArmNode,
        [HumanoidBone.LeftHand] = LeftHandNode,
        [HumanoidBone.RightUpperArm] = RightUpperArmNode,
        [HumanoidBone.RightLowerArm] = RightLowerArmNode,
        [HumanoidBone.RightHand] = RightHandNode,
    };

    private static (Skeleton Skeleton, HumanoidRig Rig) MakeRig(float hipsY = 1f, Vector3 rootPosition = default, Quaternion? rootRotation = null)
    {
        var skeleton = new Skeleton(Nodes(hipsY, rootPosition, rootRotation));
        return (skeleton, HumanoidRig.FromBoneMap(BoneMap(), skeleton));
    }

    /// <summary>
    /// Source pose deltas authored in the source rig root frame (Rx30 on the left upper arm, Rz(0.7) on the
    /// left lower arm), converted into the core's world-frame normalized convention for
    /// <paramref name="rootWorldRotation"/> (identity root = the two frames coincide).
    /// </summary>
    private static HumanoidPose MakeSourcePose(Quaternion? rootWorldRotation = null)
    {
        var root = rootWorldRotation ?? Quaternion.Identity;
        var pose = new HumanoidPose { RawHipsPosition = new Vector3(0.05f, 1.05f, 0.10f) };
        pose.SetNormalizedLocalRotation(HumanoidBone.LeftUpperArm, HumanoidRootTransform.ToWorldNormalizedRotation(root, Rx30));
        pose.SetNormalizedLocalRotation(HumanoidBone.LeftLowerArm, HumanoidRootTransform.ToWorldNormalizedRotation(root, Rz07));
        return pose;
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
    {
        var distance = Vector3.Distance(actual, expected);
        Check(distance <= eps, $"{what}: expected {expected}, got {actual} (distance {distance})");
    }

    private static void NearQuat(Quaternion actual, Quaternion expected, string what, float eps = QuatEps)
    {
        var dot = MathF.Abs(Quaternion.Dot(Quaternion.Normalize(actual), Quaternion.Normalize(expected)));
        Check(1f - dot <= eps, $"{what}: expected {expected}, got {actual} (1-|dot|={1f - dot})");
    }

    private static EuclideanTransform Require(IHumanoidTPoseProvider provider, HumanoidBone bone)
        => provider.GetWorldTransform(bone) ?? throw new Exception($"provider has no transform for {bone}");

    // ---------- HR-01 ----------

    private static void Test_RotationRoundTrip()
    {
        // root = 90° about Y, bone rotated 30° about its root-local X
        var local = Rx30;
        var world = HumanoidRootTransform.ToRootWorldRotation(Root90, local);
        NearQuat(world, Root90 * local, "world = root * root-local");
        NearVec(Vector3.Transform(Vector3.UnitY, world), new Vector3(0.5f, MathF.Sqrt(3f) / 2f, 0f),
            "root 90° Y + local 30° X sends +Y to (sin30, cos30, 0)");
        NearQuat(HumanoidRootTransform.ToRootLocalRotation(Root90, world), local,
            "90° root: local -> world -> local roundtrip");

        // arbitrary root rotation: local -> world -> local
        var root = Quaternion.CreateFromAxisAngle(Vector3.Normalize(new Vector3(1f, 2f, -3f)), 0.9f);
        var local2 = Quaternion.CreateFromAxisAngle(Vector3.Normalize(new Vector3(-0.4f, 0.6f, 0.8f)), 1.37f);
        var world2 = HumanoidRootTransform.ToRootWorldRotation(root, local2);
        NearQuat(HumanoidRootTransform.ToRootLocalRotation(root, world2), local2,
            "arbitrary root: local -> world -> local roundtrip");

        // arbitrary root rotation: world -> local -> world
        var world3 = Quaternion.CreateFromAxisAngle(Vector3.Normalize(new Vector3(0.2f, -0.7f, 0.5f)), 2.1f);
        var local3 = HumanoidRootTransform.ToRootLocalRotation(root, world3);
        NearQuat(HumanoidRootTransform.ToRootWorldRotation(root, local3), world3,
            "arbitrary root: world -> local -> world roundtrip");

        // matrix overloads extract the same root rotation from the root local-to-world matrix
        var rootWorld = Matrix4x4.CreateFromQuaternion(root) * Matrix4x4.CreateTranslation(new Vector3(3f, -1f, 5f));
        NearQuat(HumanoidRootTransform.ToRootLocalRotation(rootWorld, world2), local2,
            "matrix overload: world -> root-local");
        NearQuat(HumanoidRootTransform.ToRootWorldRotation(rootWorld, local2), world2,
            "matrix overload: root-local -> world");
    }

    // ---------- HR-02 ----------

    private static void Test_PositionRoundTrip()
    {
        var (skeleton, rig) = MakeRig(1f, RootOffset, Root90);
        var rootWorld = skeleton.GetWorldMatrix(RootNode);

        NearVec(HumanoidRootTransform.ToRootWorldPosition(rootWorld, new Vector3(0.1f, 1.05f, 0f)),
            new Vector3(10f, 3.05f, -3.1f), "root-local -> world under (10,2,-3) + 90° Y");
        NearVec(HumanoidRootTransform.ToRootLocalPosition(rootWorld, new Vector3(10f, 3.05f, -3.1f)),
            new Vector3(0.1f, 1.05f, 0f), "world -> root-local under (10,2,-3) + 90° Y");

        var local = new Vector3(0.3f, 1.7f, -0.4f);
        NearVec(HumanoidRootTransform.ToRootLocalPosition(rootWorld, HumanoidRootTransform.ToRootWorldPosition(rootWorld, local)),
            local, "position roundtrip under a rotated + translated root");

        NearVec(HumanoidRootTransform.ToRootWorldDirection(rootWorld, Vector3.UnitX), new Vector3(0f, 0f, -1f),
            "root-local +X direction -> world -Z (90° Y)");
        NearVec(HumanoidRootTransform.ToRootLocalDirection(rootWorld, Vector3.UnitX), new Vector3(0f, 0f, 1f),
            "world +X direction -> root-local +Z (90° Y)");

        // CaptureTPose / CaptureRestPose stay root-local: identical to the identity-root fixture
        var (identitySkeleton, identityRig) = MakeRig(1f);
        var tp = rig.CaptureTPose();
        var identityTp = identityRig.CaptureTPose();
        var rest = rig.CaptureRestPose();
        var identityRest = identityRig.CaptureRestPose();
        foreach (var bone in BoneMap().Keys)
        {
            var t = Require(tp, bone);
            var t0 = Require(identityTp, bone);
            NearVec(t.Translation, t0.Translation, $"T-pose root-local position {bone}");
            NearQuat(t.Rotation, t0.Rotation, $"T-pose root-local rotation {bone}");

            Check(rest.TryGet(bone, out var r), $"rest snapshot for {bone}");
            Check(identityRest.TryGet(bone, out var r0), $"identity rest snapshot for {bone}");
            NearQuat(HumanoidRootTransform.ToRootLocalRotation(rootWorld, r.InitialGlobalRotation), r0.InitialGlobalRotation, $"rest root-local global rotation {bone}");
        }

        NearVec(tp.HipsPosition, new Vector3(0f, 1f, 0f), "T-pose hips root-local (0, 1, 0)");
        var headLocal = new Vector3(0f, 1.4f + 0.1f * MathF.Cos(Deg10), 0.1f * MathF.Sin(Deg10));
        NearVec(Require(tp, HumanoidBone.Head).Translation, headLocal, "head T-pose root-local position");
        NearQuat(Require(tp, HumanoidBone.Head).Rotation, NeckRest * HeadRest, "head T-pose root-local rotation");
        NearVec(skeleton.GetWorldPosition(HeadNode), new Vector3(10.0173645f, 3.4984808f, -3f),
            "head world position = root * root-local");
        NearQuat(HumanoidRootTransform.ToRootLocalRotation(rootWorld, skeleton.GetWorldRotation(HeadNode)),
            NeckRest * HeadRest, "head world rotation -> root-local");

        var provider = new HumanoidInitPoseProvider(rig);
        NearVec(provider.GetRawHipsPosition(), new Vector3(0f, 1f, 0f), "init pose provider raw hips stays root-local");
        NearQuat(provider.GetNormalizedLocalRotation(HumanoidBone.Head, HumanoidBone.Neck), Quaternion.Identity,
            "rest normalized rotation is identity even under a moved root");
        NearVec(identitySkeleton.GetWorldPosition(HipsNode), new Vector3(0f, 1f, 0f), "identity fixture hips");
    }

    // ---------- HR-03 ----------

    private static void Test_NormalizedConjugation()
    {
        // root-local delta: 30° about X
        var n = Rx30;
        var world = HumanoidRootTransform.ToWorldNormalizedRotation(Root90, n);

        // 90° about Y maps X -> -Z: the same delta in world frame is 30° about -Z
        NearQuat(world, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -MathF.PI / 6f),
            "90° Y root maps a local 30° X delta to a world 30° -Z delta");
        NearVec(Vector3.Transform(Vector3.UnitY, world), new Vector3(0.5f, MathF.Sqrt(3f) / 2f, 0f),
            "world delta rotates +Y to (sin30, cos30, 0)");
        NearQuat(HumanoidRootTransform.ToRootLocalNormalizedRotation(Root90, world), n,
            "90° root: root-local -> world -> root-local roundtrip");

        NearQuat(HumanoidRootTransform.ToWorldNormalizedRotation(Quaternion.Identity, n), n, "identity root: to world");
        NearQuat(HumanoidRootTransform.ToRootLocalNormalizedRotation(Quaternion.Identity, n), n, "identity root: to root-local");

        // arbitrary root: conjugation maps the axis by the root rotation and keeps the angle
        var root = Quaternion.CreateFromAxisAngle(Vector3.Normalize(new Vector3(0.4f, -0.8f, 0.45f)), 1.1f);
        var axis = Vector3.Normalize(new Vector3(0.2f, 0.9f, -0.3f));
        var localDelta = Quaternion.CreateFromAxisAngle(axis, 0.73f);
        var worldDelta = HumanoidRootTransform.ToWorldNormalizedRotation(root, localDelta);
        NearQuat(worldDelta, root * localDelta * Quaternion.Inverse(root), "world delta = root * local * inverse(root)");

        var probe = Vector3.Cross(axis, Vector3.UnitX); // perpendicular to the delta axis
        NearVec(Vector3.Transform(Vector3.Transform(probe, root), worldDelta),
            Vector3.Transform(Vector3.Transform(probe, localDelta), root),
            "world delta acts on the root-rotated probe like the local delta");
        NearQuat(HumanoidRootTransform.ToRootLocalNormalizedRotation(root, worldDelta), localDelta,
            "arbitrary root: normalized roundtrip");
    }

    // ---------- HR-04 ----------

    private static void Test_ControlRigWithRoot()
    {
        var (skeleton, rig) = MakeRig(1f, RootOffset, Root90);
        var rootWorld = skeleton.GetWorldMatrix(RootNode);
        var controlRig = new HumanoidControlRig(rig);

        var headLocal = new Vector3(0f, 1.4f + 0.1f * MathF.Cos(Deg10), 0.1f * MathF.Sin(Deg10));
        NearVec(Require(controlRig, HumanoidBone.Head).Translation, headLocal,
            "control-rig T-pose stays root-local under a moved root");

        // The core's normalized rotation is world-frame (G0 = the target's world rest rotation), so a
        // root-local delta is converted with ToWorldNormalizedRotation before it is handed to the control rig.
        var nRootLocal = Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.6f);
        var nWorld = HumanoidRootTransform.ToWorldNormalizedRotation(Root90, nRootLocal);
        NearQuat(HumanoidRootTransform.ToRootLocalNormalizedRotation(Root90, nWorld), nRootLocal,
            "root-local delta -> world-frame normalized -> root-local roundtrip");
        controlRig.SetNormalizedLocalRotation(HumanoidBone.LeftLowerArm, nWorld);
        controlRig.SetRawHipsPosition(new Vector3(0.1f, 1.05f, 0f));
        controlRig.Process();

        // SetRawHipsPosition: root.TransformPoint(position) (Vrm10RuntimeControlRig.cs:75), then Process snaps the hips
        NearVec(skeleton.GetWorldPosition(HipsNode), new Vector3(10f, 3.05f, -3.1f),
            "hips world position = root * raw root-local hips");
        NearVec(HumanoidRootTransform.ToRootLocalPosition(rootWorld, skeleton.GetWorldPosition(HipsNode)),
            new Vector3(0.1f, 1.05f, 0f), "raw hips root-local value preserved");

        // ProcessRecursively (Vrm10ControlBone.cs:93): L = L0 * (G0_world^-1 * N * G0_world).
        // With N_world = R * n_rootLocal * R^-1 and G0_world = R * L0 this collapses to n_rootLocal * L0.
        var expectedLocal = nRootLocal * LeftLowerArmRest;
        NearQuat(controlRig.GetControlBone(HumanoidBone.LeftLowerArm)!.LocalRotation, nWorld,
            "control bone stores the world-frame normalized rotation");
        NearQuat(controlRig.GetControlBone(HumanoidBone.LeftLowerArm)!.InitialTargetGlobalRotation,
            Root90 * LeftLowerArmRest, "control bone G0 is the world rest rotation");
        NearQuat(skeleton.LocalRotation(LeftLowerArmNode), expectedLocal, "local rotation = root-local N * L0");

        var worldRotation = skeleton.GetWorldRotation(LeftLowerArmNode);
        NearQuat(worldRotation, Root90 * expectedLocal, "world rotation = root * root-local rotation");
        NearQuat(worldRotation, nWorld * (Root90 * LeftLowerArmRest), "world rotation = N_world * G0_world");
        NearQuat(HumanoidRootTransform.ToRootLocalRotation(rootWorld, worldRotation), expectedLocal,
            "world rotation -> root-local recovers N * L0");
        NearQuat(HumanoidRootTransform.ToRootLocalNormalizedRotation(Root90,
                controlRig.GetControlBone(HumanoidBone.LeftLowerArm)!.LocalRotation),
            nRootLocal, "control bone world-frame N -> root-local delta");

        NearQuat(skeleton.GetWorldRotation(HeadNode), Root90 * (NeckRest * HeadRest), "untouched head world rotation");
        NearVec(skeleton.GetWorldPosition(HeadNode), new Vector3(10.0173645f, 3.5484805f, -3.1f),
            "head follows the moved hips: root * (head T-pose + (0.1, 0.05, 0))");
        NearQuat(skeleton.LocalRotation(LeftUpperArmNode), Quaternion.Identity, "untouched bone keeps the rest local rotation");

        // the same root-local pose on an identity-root fixture: identical root-local result
        var (identitySkeleton, identityRig) = MakeRig(1f);
        var identityControl = new HumanoidControlRig(identityRig);
        identityControl.SetNormalizedLocalRotation(HumanoidBone.LeftLowerArm, nRootLocal); // identity root: world N == root-local N
        identityControl.SetRawHipsPosition(new Vector3(0.1f, 1.05f, 0f));
        identityControl.Process();
        NearQuat(identitySkeleton.LocalRotation(LeftLowerArmNode), skeleton.LocalRotation(LeftLowerArmNode),
            "the root cancels in the local rotation");
        NearVec(HumanoidRootTransform.ToRootLocalPosition(rootWorld, skeleton.GetWorldPosition(LeftLowerArmNode)),
            identitySkeleton.GetWorldPosition(LeftLowerArmNode), "root-local bone position matches the identity-root rig");

        // control: the same root-local delta handed directly to the world-frame sink lands conjugated by the root
        var (directSkeleton, directRig) = MakeRig(1f, RootOffset, Root90);
        var directControl = new HumanoidControlRig(directRig);
        directControl.SetNormalizedLocalRotation(HumanoidBone.LeftLowerArm, nRootLocal);
        directControl.Process();
        NearQuat(directSkeleton.LocalRotation(LeftLowerArmNode),
            Quaternion.Inverse(Root90) * nRootLocal * Root90 * LeftLowerArmRest,
            "raw root-local delta consumed as world-frame lands as R^-1 * n * R * L0");
    }

    // ---------- HR-05 ----------

    private static void Test_RetargetWithRootCommonRoot()
    {
        var (_, sourceRig) = MakeRig(1f);
        var sourceTPose = sourceRig.CaptureTPose();

        // baseline: plain HumanoidRetarget.Retarget (identity roots); sink hips 1.2 m => height ratio 1.2
        var (baselineSkeleton, baselineRig) = MakeRig(1.2f);
        var baseline = new HumanoidControlRig(baselineRig);
        HumanoidRetarget.Retarget(
            new HumanoidPoseSource(MakeSourcePose(), sourceTPose),
            new HumanoidPoseSink(baseline, baseline));
        baseline.Process();

        var expectedRawHips = new Vector3(0.06f, 1.26f, 0.12f);
        NearVec(baseline.HipBone!.Position, expectedRawHips, "baseline raw hips = (0,1.2,0) + (0.05,0.05,0.10) * 1.2");
        NearQuat(baseline.GetControlBone(HumanoidBone.LeftUpperArm)!.LocalRotation, Rx30, "baseline normalized left upper arm");
        NearQuat(baselineSkeleton.LocalRotation(LeftLowerArmNode), Rz07 * LeftLowerArmRest, "baseline left lower arm local = N * L0");

        // (1) identity roots: RetargetWithRoot == Retarget
        var (identitySkeleton, identityRig) = MakeRig(1.2f);
        var identityControl = new HumanoidControlRig(identityRig);
        HumanoidRootTransform.RetargetWithRoot(
            new HumanoidPoseSource(MakeSourcePose(), sourceTPose), Matrix4x4.Identity,
            new HumanoidPoseSink(identityControl, identityControl), Matrix4x4.Identity);
        identityControl.Process();
        NearVec(identityControl.HipBone!.Position, expectedRawHips, "identity roots: raw hips");
        foreach (var bone in BoneMap().Keys)
        {
            var node = baselineRig.BoneToNode[bone];
            NearQuat(identityControl.GetControlBone(bone)!.LocalRotation, baseline.GetControlBone(bone)!.LocalRotation,
                $"identity roots: normalized {bone}");
            NearQuat(identitySkeleton.LocalRotation(node), baselineSkeleton.LocalRotation(node),
                $"identity roots: local rotation {bone}");
        }

        // (2) both models under the same rotated + translated root: the root cancels
        var (sourceRooted, sourceRootedRig) = MakeRig(1f, RootOffset, Root90);
        var (sinkRooted, sinkRootedRig) = MakeRig(1.2f, RootOffset, Root90);
        var sourceRootWorld = sourceRooted.GetWorldMatrix(RootNode);
        var sinkRootWorld = sinkRooted.GetWorldMatrix(RootNode);
        var rootedSourcePose = MakeSourcePose(Root90);

        // the rooted source pose's world-frame normalized values are what a core provider reports for a
        // rooted source skeleton posed with the same root-local deltas
        var (probeSkeleton, probeRig) = MakeRig(1f, RootOffset, Root90);
        var probeProvider = new HumanoidInitPoseProvider(probeRig);
        probeSkeleton.SetLocalRotation(LeftUpperArmNode, Rx30);
        probeSkeleton.SetLocalRotation(LeftLowerArmNode, Rz07 * LeftLowerArmRest);
        probeSkeleton.MarkDirty();
        NearQuat(probeProvider.GetNormalizedLocalRotation(HumanoidBone.LeftUpperArm, HumanoidBone.Chest),
            rootedSourcePose.GetNormalizedLocalRotation(HumanoidBone.LeftUpperArm, HumanoidBone.Chest),
            "init provider (rooted) left upper arm == MakeSourcePose(Root90): world-frame delta");
        NearQuat(probeProvider.GetNormalizedLocalRotation(HumanoidBone.LeftLowerArm, HumanoidBone.LeftUpperArm),
            rootedSourcePose.GetNormalizedLocalRotation(HumanoidBone.LeftLowerArm, HumanoidBone.LeftUpperArm),
            "init provider (rooted) left lower arm == MakeSourcePose(Root90): world-frame delta");
        NearQuat(rootedSourcePose.GetNormalizedLocalRotation(HumanoidBone.LeftUpperArm, HumanoidBone.Chest),
            HumanoidRootTransform.ToWorldNormalizedRotation(Root90, Rx30),
            "rooted source pose stores the world-frame normalized (R * Rx30 * R^-1)");

        var rootedControl = new HumanoidControlRig(sinkRootedRig);
        HumanoidRootTransform.RetargetWithRoot(
            new HumanoidPoseSource(rootedSourcePose, sourceRootedRig.CaptureTPose()), sourceRootWorld,
            new HumanoidPoseSink(rootedControl, rootedControl), sinkRootWorld);
        rootedControl.Process();

        NearVec(HumanoidRootTransform.ToRootLocalPosition(sinkRootWorld, rootedControl.HipBone!.Position), expectedRawHips,
            "common root: raw hips stays root-local");
        NearVec(rootedControl.HipBone!.Position, new Vector3(10.12f, 3.26f, -3.06f),
            "common root: control hips world position = root * raw hips");
        NearQuat(rootedControl.GetControlBone(HumanoidBone.LeftUpperArm)!.LocalRotation,
            HumanoidRootTransform.ToWorldNormalizedRotation(Root90, Rx30),
            "common root: control bone stores the world-frame normalized delta");
        foreach (var bone in BoneMap().Keys)
        {
            var node = baselineRig.BoneToNode[bone];
            NearQuat(HumanoidRootTransform.ToRootLocalNormalizedRotation(Root90,
                    rootedControl.GetControlBone(bone)!.LocalRotation),
                baseline.GetControlBone(bone)!.LocalRotation,
                $"common root: root-local normalized {bone}");
            NearQuat(sinkRooted.LocalRotation(node), baselineSkeleton.LocalRotation(node),
                $"common root: local rotation {bone}");
            NearVec(HumanoidRootTransform.ToRootLocalPosition(sinkRootWorld, sinkRooted.GetWorldPosition(node)),
                baselineSkeleton.GetWorldPosition(node), $"common root: root-local position {bone}");
        }

        NearVec(sourceRooted.GetWorldMatrix(RootNode).Translation, RootOffset, "source root matrix untouched");
    }

    // ---------- HR-06 ----------

    private static void Test_RetargetWithRootDifferentRoots()
    {
        var (_, sourceRig) = MakeRig(1f); // source root is the identity
        var sourceTPose = sourceRig.CaptureTPose();

        // sink model placed at (5, 0, 2) and rotated 90° about Y, hips 1.2 m
        var sinkOffset = new Vector3(5f, 0f, 2f);
        var (sinkSkeleton, sinkRig) = MakeRig(1.2f, sinkOffset, Root90);
        var sinkRootWorld = sinkSkeleton.GetWorldMatrix(RootNode);
        var controlRig = new HumanoidControlRig(sinkRig);

        HumanoidRootTransform.RetargetWithRoot(
            new HumanoidPoseSource(MakeSourcePose(), sourceTPose), Matrix4x4.Identity,
            new HumanoidPoseSink(controlRig, controlRig), sinkRootWorld);
        controlRig.Process();

        // normalized rotations are world-frame on both ends (core convention): the source N passes through
        NearQuat(controlRig.GetControlBone(HumanoidBone.LeftUpperArm)!.LocalRotation, Rx30,
            "sink control bone stores the source world-frame normalized left upper arm");
        NearQuat(controlRig.GetControlBone(HumanoidBone.LeftLowerArm)!.LocalRotation, Rz07,
            "sink control bone stores the source world-frame normalized left lower arm");
        NearQuat(controlRig.GetControlBone(HumanoidBone.RightUpperArm)!.LocalRotation, Quaternion.Identity,
            "identity stays identity");

        // read back as root-local deltas for the 90° sink root: 30° about X -> 30° about +Z, Rz(0.7) -> Ry-90 * Rz * Ry90
        var expectedUpperArm = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 6f);
        var expectedLowerArm = Quaternion.Inverse(Root90) * Rz07 * Root90;
        NearQuat(HumanoidRootTransform.ToRootLocalNormalizedRotation(Root90,
                controlRig.GetControlBone(HumanoidBone.LeftUpperArm)!.LocalRotation),
            expectedUpperArm, "sink root-local delta left upper arm = Ry-90 * Rx30 * Ry90 = 30° about +Z");
        NearQuat(HumanoidRootTransform.ToRootLocalNormalizedRotation(Root90,
                controlRig.GetControlBone(HumanoidBone.LeftLowerArm)!.LocalRotation),
            expectedLowerArm, "sink root-local delta left lower arm = Ry-90 * Rz(0.7) * Ry90");

        // source offset (0.05, 0.05, 0.10) -> sink root-local Ry-90 * offset = (-0.10, 0.05, 0.05), scaled by 1.2
        var expectedRawHips = new Vector3(-0.12f, 1.26f, 0.06f);
        NearVec(HumanoidRootTransform.ToRootLocalPosition(sinkRootWorld, controlRig.HipBone!.Position),
            expectedRawHips, "sink raw hips = sinkTposeHips + Ry-90(source offset) * 1.2");
        NearVec(sinkSkeleton.GetWorldPosition(HipsNode), new Vector3(5.06f, 1.26f, 2.12f),
            "sink hips world position = sink root * raw hips");

        // the world-frame delta is preserved: ToWorldNormalizedRotation(root, root-local delta) == source N
        NearQuat(HumanoidRootTransform.ToWorldNormalizedRotation(Root90, expectedUpperArm), Rx30,
            "ToWorldNormalizedRotation(root, root-local delta) recovers the source upper arm delta");
        NearQuat(HumanoidRootTransform.ToWorldNormalizedRotation(Root90, expectedLowerArm), Rz07,
            "ToWorldNormalizedRotation(root, root-local delta) recovers the source lower arm delta");
        NearQuat(sinkSkeleton.GetWorldRotation(LeftUpperArmNode), Rx30 * Root90,
            "left upper arm world rotation = Rx30 * G0_world (rest rotation identity)");
        NearQuat(sinkSkeleton.LocalRotation(LeftUpperArmNode), expectedUpperArm,
            "left upper arm local rotation = normalized (identity rest)");
        NearQuat(sinkSkeleton.GetWorldRotation(LeftLowerArmNode), Rx30 * Rz07 * (Root90 * LeftLowerArmRest),
            "left lower arm world rotation = Rx30 * Rz07 * G0_world (parent delta included)");
        NearQuat(sinkSkeleton.LocalRotation(LeftLowerArmNode), expectedLowerArm * LeftLowerArmRest,
            "left lower arm local rotation = N * L0");
        NearQuat(sinkSkeleton.GetWorldRotation(HeadNode), Root90 * (NeckRest * HeadRest),
            "untouched head keeps its rest pose under the sink root");
    }
}

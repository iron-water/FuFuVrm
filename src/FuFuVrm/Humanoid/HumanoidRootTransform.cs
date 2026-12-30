using System.Numerics;

using FuFuVrm;
using FuFuVrm.Spec;
using FuFuVrm.SpringBone;

namespace FuFuVrm.Humanoid;

/// <summary>
/// Root-frame semantics for the humanoid normalized pose and retarget (supplement to the Humanoid set).
/// <para>
/// The decompiled UniVRM 10 runtime (all references <c>study/decompiled/VRM10/UniVRM10/*.cs</c>) mixes two
/// frames when the model root carries a rotation and/or translation:
/// </para>
/// <list type="bullet">
/// <item><description>
/// <b>Positions are root-local; the root matrix turns them into world points.</b>
/// <c>Vrm10ControlBone</c> captures
/// <c>InitialTargetGlobalPosition = root.worldToLocalMatrix.MultiplyPoint(controlTarget.position)</c>
/// (Vrm10ControlBone.cs:79-80), and <c>Vrm10RuntimeControlRig.SetRawHipsPosition</c> applies
/// <c>_controlRigRoot.TransformPoint(position)</c> (Vrm10RuntimeControlRig.cs:75). The control-rig root is a
/// child of the VRM root with an identity local transform (Vrm10RuntimeControlRig.cs:27-28), so those two
/// operations are exact inverses of each other: root-local &lt;-&gt; world through the root local-to-world matrix.
/// The T-pose maps and raw hips positions of the providers are root-local as well
/// (InitRotationPoseProvider.cs:40, 72-75; AnimatorPoseProvider.cs:37).
/// </description></item>
/// <item><description>
/// <b>Rotations: the normalized rotation is a world-frame delta from the rest pose.</b>
/// <c>BoneInitialRotation</c> snapshots <c>InitialGlobalRotation = transform.rotation</c> — a <i>world</i>
/// rotation, not a root-local one (BoneInitialRotation.cs:13) — and computes
/// <c>G0 * inverse(L0) * L * inverse(G0)</c> (BoneInitialRotation.cs:30). <c>Vrm10ControlBone</c> symmetrically
/// captures <c>_initialTargetGlobalRotation = controlTarget.rotation</c> (world, Vrm10ControlBone.cs:78)
/// and un-projects with <c>L0 * (inverse(G0) * N * G0)</c> (Vrm10ControlBone.cs:93).
/// The clean-room Humanoid core follows the same convention: <c>HumanoidRig.CaptureRestPose</c> snapshots the
/// bone's <b>world</b> rotation, <c>HumanoidInitPoseProvider.GetNormalizedLocalRotation</c> returns the
/// world-frame delta and <c>HumanoidControlRig</c> applies it against the target's world rest rotation.
/// A normalized rotation expressed in the rig root's rest frames (a <i>root-local delta</i>, e.g.
/// body-relative pose data) is therefore related to the core's world-frame value by
/// <c>N_world = R * N_rootLocal * inverse(R)</c> and the inverse
/// <c>N_rootLocal = inverse(R) * N_world * R</c> (<see cref="ToWorldNormalizedRotation"/> /
/// <see cref="ToRootLocalNormalizedRotation"/>).
/// </description></item>
/// <item><description>
/// <b>Retarget</b> (<c>Vrm10Retarget.Retarget</c>, Vrm10Retarget.cs:32-42; called from
/// <c>Vrm10Runtime.Process</c> at Vrm10Runtime.cs:85 followed by <c>ControlRig.Process()</c> at
/// Vrm10Runtime.cs:95) copies the world-frame normalized rotations unchanged into the sink and computes the
/// sink hips in root-local space: <c>sinkTposeHips + (sourceRawHips - sourceTposeHips) * (sinkHipsY / sourceHipsY)</c>
/// (Vrm10Retarget.cs:40-42). That hips step subtracts source root-local from sink root-local directly, so it
/// only lines up when both models share the same root frame. <see cref="RetargetWithRoot"/> keeps the
/// world-frame normalized copy and adds the missing root conversion for the hips offset
/// (source root-local -&gt; world -&gt; sink root-local).
/// </description></item>
/// </list>
/// <para>
/// These helpers are pure functions layered on top of the existing Humanoid types; no existing Humanoid file
/// is touched. Rotations are normalized with <c>VrmMath.NormalizeSafe</c>. A root matrix that cannot be
/// inverted falls back to identity, matching the rest of the code-base. Root scale is handled for
/// positions/directions through the matrix; the retarget hips scale ratio is still the root-local T-pose
/// hips height ratio used by <see cref="HumanoidRetarget.Retarget"/>.
/// </para>
/// </summary>
public static class HumanoidRootTransform
{
    /// <summary>
    /// Bone world rotation -&gt; root-local rotation:
    /// <c>inverse(rootWorldRotation) * worldRotation</c>.
    /// <para>
    /// Matches the <c>Skeleton</c> convention <c>world = root * rootLocal</c>; e.g.
    /// <c>ToRootLocalRotation(rootWorld, skeleton.GetWorldRotation(node))</c> gives the bone's root-local
    /// rest rotation.
    /// </para>
    /// </summary>
    public static Quaternion ToRootLocalRotation(Quaternion rootWorldRotation, Quaternion worldRotation)
    {
        var root = VrmMath.NormalizeSafe(rootWorldRotation);
        return VrmMath.NormalizeSafe(Quaternion.Inverse(root) * worldRotation);
    }

    /// <summary>Rotation extracted from the root local-to-world matrix, then <see cref="ToRootLocalRotation(Quaternion, Quaternion)"/>.</summary>
    public static Quaternion ToRootLocalRotation(in Matrix4x4 rootWorld, Quaternion worldRotation)
        => ToRootLocalRotation(EuclideanTransform.RotationFromMatrix(rootWorld), worldRotation);

    /// <summary>
    /// Root-local rotation -&gt; bone world rotation: <c>rootWorldRotation * rootLocalRotation</c>
    /// (the <c>Skeleton</c> convention: <c>worldRotation = rootRotation * rootLocalRotation</c>).
    /// </summary>
    public static Quaternion ToRootWorldRotation(Quaternion rootWorldRotation, Quaternion rootLocalRotation)
    {
        var root = VrmMath.NormalizeSafe(rootWorldRotation);
        return VrmMath.NormalizeSafe(root * rootLocalRotation);
    }

    /// <summary>Rotation extracted from the root local-to-world matrix, then <see cref="ToRootWorldRotation(Quaternion, Quaternion)"/>.</summary>
    public static Quaternion ToRootWorldRotation(in Matrix4x4 rootWorld, Quaternion rootLocalRotation)
        => ToRootWorldRotation(EuclideanTransform.RotationFromMatrix(rootWorld), rootLocalRotation);

    /// <summary>
    /// World position -&gt; root-local position: <c>rootWorld^-1 * worldPosition</c>
    /// (mirrors <c>root.worldToLocalMatrix.MultiplyPoint(position)</c>, Vrm10ControlBone.cs:79-80).
    /// </summary>
    public static Vector3 ToRootLocalPosition(in Matrix4x4 rootWorld, Vector3 worldPosition)
        => Vector3.Transform(worldPosition, InverseOrIdentity(rootWorld));

    /// <summary>
    /// Root-local position -&gt; world position: <c>rootWorld * rootLocalPosition</c>
    /// (mirrors <c>_controlRigRoot.TransformPoint(position)</c>, Vrm10RuntimeControlRig.cs:75).
    /// </summary>
    public static Vector3 ToRootWorldPosition(in Matrix4x4 rootWorld, Vector3 rootLocalPosition)
        => Vector3.Transform(rootLocalPosition, rootWorld);

    /// <summary>World direction/offset -&gt; root-local direction/offset (linear part of <c>rootWorld^-1</c>, no translation).</summary>
    public static Vector3 ToRootLocalDirection(in Matrix4x4 rootWorld, Vector3 worldDirection)
        => Vector3.TransformNormal(worldDirection, InverseOrIdentity(rootWorld));

    /// <summary>Root-local direction/offset -&gt; world direction/offset (linear part of <c>rootWorld</c>, no translation).</summary>
    public static Vector3 ToRootWorldDirection(in Matrix4x4 rootWorld, Vector3 rootLocalDirection)
        => Vector3.TransformNormal(rootLocalDirection, rootWorld);

    /// <summary>
    /// Root-local normalized delta -&gt; world-frame normalized rotation (the value the core consumes):
    /// <c>rootWorldRotation * normalizedRootLocal * inverse(rootWorldRotation)</c>.
    /// <para>
    /// UniVRM's <c>BoneInitialRotation</c> computes <c>N = G0 * L0^-1 * L * G0^-1</c> with
    /// <c>G0 = transform.rotation</c> (world, BoneInitialRotation.cs:13,30); with
    /// <c>G0_world = R * G0_rootLocal</c> that is <c>R * N_rootLocal * inverse(R)</c>. The clean-room core
    /// uses this world-frame value (<c>HumanoidRig.CaptureRestPose</c> /
    /// <c>HumanoidInitPoseProvider.GetNormalizedLocalRotation</c> return it and
    /// <c>HumanoidControlRig.SetNormalizedLocalRotation</c> expects it). Use this helper when a pose is
    /// authored as a root-local (body-relative) delta and has to be fed to the core.
    /// </para>
    /// </summary>
    public static Quaternion ToWorldNormalizedRotation(Quaternion rootWorldRotation, Quaternion normalizedRootLocalRotation)
    {
        var root = VrmMath.NormalizeSafe(rootWorldRotation);
        return VrmMath.NormalizeSafe(root * normalizedRootLocalRotation * Quaternion.Inverse(root));
    }

    /// <summary>
    /// World-frame normalized rotation (the core's convention) -&gt; root-local normalized delta:
    /// <c>inverse(rootWorldRotation) * normalizedWorld * rootWorldRotation</c>.
    /// </summary>
    public static Quaternion ToRootLocalNormalizedRotation(Quaternion rootWorldRotation, Quaternion normalizedWorldRotation)
    {
        var root = VrmMath.NormalizeSafe(rootWorldRotation);
        return VrmMath.NormalizeSafe(Quaternion.Inverse(root) * normalizedWorldRotation * root);
    }

    /// <summary>
    /// <c>Vrm10Retarget.Retarget</c> (Vrm10Retarget.cs:32-42) with explicit root frames.
    /// <para>
    /// The normalized rotations follow the core's world-frame convention on both sides
    /// (<c>HumanoidPoseMath</c> / <c>HumanoidInitPoseProvider</c> conjugate by the bone's world rest rotation
    /// and <c>HumanoidControlRig</c> applies the same world <c>G0</c>), so they are copied unchanged exactly
    /// like <see cref="HumanoidRetarget.Retarget"/>; a rotated model root is already carried by the world
    /// <c>G0</c> on each side. A caller holding root-local normalized deltas should convert them with
    /// <see cref="ToWorldNormalizedRotation"/> first.
    /// </para>
    /// <para>
    /// The hips positions are root-local on both ends (<c>GetRawHipsPosition</c> / <c>SetRawHipsPosition</c>),
    /// so the source offset from the source T-pose hips is mapped source root-local -&gt; world (source root
    /// matrix) -&gt; sink root-local (inverse sink root matrix), scaled by the root-local T-pose hips height
    /// ratio (<c>sinkHipsT.y / sourceHipsT.y</c>, Vrm10Retarget.cs:40) and added to the sink T-pose hips
    /// (Vrm10Retarget.cs:41-42).
    /// </para>
    /// <para>
    /// With both root matrices equal to identity this is exactly <see cref="HumanoidRetarget.Retarget"/>.
    /// When both models share the same root transform and the source pose is the world-frame pose for that
    /// root (e.g. from <c>HumanoidInitPoseProvider</c> on the rooted source rig), the root cancels in the
    /// processed pose and the result matches the identity-root retarget.
    /// </para>
    /// </summary>
    public static void RetargetWithRoot(
        HumanoidPoseSource source,
        in Matrix4x4 sourceRootWorld,
        HumanoidPoseSink sink,
        in Matrix4x4 sinkRootWorld)
    {
        ArgumentNullException.ThrowIfNull(source.Pose);
        ArgumentNullException.ThrowIfNull(source.TPose);
        ArgumentNullException.ThrowIfNull(sink.Pose);
        ArgumentNullException.ThrowIfNull(sink.TPose);

        // World-frame normalized rotations are frame-consistent across both sides of the core
        // (G0 = world rest rotation), so they pass through unchanged like Vrm10Retarget.Retarget.
        foreach (var (bone, parent) in HumanoidRetarget.EnumerateBoneParentPairs(sink.TPose))
        {
            var normalized = source.Pose.GetNormalizedLocalRotation(bone, parent);
            sink.Pose.SetNormalizedLocalRotation(bone, normalized);
        }

        var sinkHips = sink.TPose.GetWorldTransform(HumanoidBone.Hips)
            ?? throw new InvalidOperationException("the sink T-pose has no Hips");
        var sourceHips = source.TPose.GetWorldTransform(HumanoidBone.Hips)
            ?? throw new InvalidOperationException("the source T-pose has no Hips");

        var scale = sinkHips.Translation.Y / sourceHips.Translation.Y;

        // Hips offsets are root-local: take the source offset to world through the source root and back into
        // the sink root frame before scaling (Vrm10Retarget.cs:41-42 subtracts root-local values directly,
        // which mixes the two root frames when they differ).
        var sourceRawWorld = ToRootWorldPosition(sourceRootWorld, source.Pose.GetRawHipsPosition());
        var sourceTPoseWorld = ToRootWorldPosition(sourceRootWorld, sourceHips.Translation);
        var offsetInSinkRootLocal = ToRootLocalDirection(sinkRootWorld, sourceRawWorld - sourceTPoseWorld);

        sink.Pose.SetRawHipsPosition(sinkHips.Translation + offsetInSinkRootLocal * scale);
    }

    private static Matrix4x4 InverseOrIdentity(in Matrix4x4 matrix)
        => Matrix4x4.Invert(matrix, out var inverse) ? inverse : Matrix4x4.Identity;
}

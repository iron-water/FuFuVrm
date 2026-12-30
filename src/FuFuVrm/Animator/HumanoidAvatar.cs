using System.Numerics;

using FuFuVrm;
using FuFuVrm.Humanoid;
using FuFuVrm.Spec;
using FuFuVrm.SpringBone;
using FuFuVrm.Vrma;

namespace FuFuVrm.Animator;

/// <summary>
/// L8 clean-room "Humanoid avatar": the bone map plus the normalized-pose reference (T-pose and rest snapshot)
/// of one <see cref="HumanoidRig"/>, captured once. Where Unity would build an <c>Avatar</c> / <c>Animator</c> from
/// the control rig (<c>HumanoidLoader.BuildHumanAvatarFromMap</c>, Unity-only and not decompiled), this type only
/// carries the pure data the normalized-pose math needs, so a pose can be normalized, captured and applied
/// without Unity:
/// <list type="bullet">
/// <item><see cref="NormalizeLocalRotation"/>: local rotation → normalized (T-pose relative) rotation
///       (<see cref="HumanoidPoseMath.NormalizedLocalRotation"/> over the captured rest G0 / L0).</item>
/// <item><see cref="DenormalizeLocalRotation"/>: normalized rotation → local rotation
///       (<see cref="HumanoidPoseMath.LocalRotationFromNormalized"/>).</item>
/// <item><see cref="CaptureNormalizedPose"/>: reads a live <see cref="Skeleton"/> into a <see cref="HumanoidPose"/>
///       (identity == T-pose everywhere).</item>
/// <item><see cref="ApplyNormalizedPose"/>: writes a <see cref="HumanoidPose"/> into any
///       <see cref="INormalizedPoseApplicable"/> sink (e.g. a <see cref="HumanoidControlRig"/>).</item>
/// </list>
/// Bones whose node index is out of range are skipped (they are reported by <see cref="HumanoidRig.Validate"/>).
/// </summary>
public sealed class HumanoidAvatar
{
    private readonly record struct AvatarBone(
        int Node,
        Quaternion InitialLocalRotation,
        Quaternion InitialGlobalRotation,
        Vector3 TPosePosition);

    private readonly HumanoidRig _rig;
    private readonly HumanoidTPose _tPose;
    private readonly HumanoidRestPose _restPose;
    private readonly Dictionary<HumanoidBone, AvatarBone> _bones = new();
    private readonly List<HumanoidBone> _orderedBones = new();

    private HumanoidAvatar(HumanoidRig rig)
    {
        _rig = rig;
        _tPose = rig.CaptureTPose();
        _restPose = rig.CaptureRestPose();

        // Enum ordinal order keeps sampling deterministic (same order as HumanoidRetarget).
        foreach (var bone in Enum.GetValues<HumanoidBone>())
        {
            if (!rig.TryGetNode(bone, out var node) || !_restPose.TryGet(bone, out var rest))
            {
                continue;
            }

            _bones[bone] = new AvatarBone(
                node,
                rest.InitialLocalRotation,
                rest.InitialGlobalRotation,
                _tPose.GetWorldTransform(bone)?.Translation ?? rest.InitialGlobalPosition);
            _orderedBones.Add(bone);
        }
    }

    /// <summary>Snapshots the rig's current skeleton state as the avatar's T-pose / rest reference.</summary>
    public static HumanoidAvatar Create(HumanoidRig rig)
    {
        ArgumentNullException.ThrowIfNull(rig);
        return new HumanoidAvatar(rig);
    }

    public HumanoidRig Rig => _rig;

    public HumanoidTPose TPose => _tPose;

    public HumanoidRestPose RestPose => _restPose;

    /// <summary>Bones that belong to the avatar (mapped and inside the skeleton), in <see cref="HumanoidBone"/> order.</summary>
    public IReadOnlyList<HumanoidBone> Bones => _orderedBones;

    public int BoneCount => _orderedBones.Count;

    public bool Contains(HumanoidBone bone) => _bones.ContainsKey(bone);

    /// <summary>Root-local hips position of the T-pose.</summary>
    public Vector3 TPoseHipsPosition => _tPose.HipsPosition;

    public Quaternion GetRestLocalRotation(HumanoidBone bone)
        => _bones.TryGetValue(bone, out var entry) ? entry.InitialLocalRotation : Quaternion.Identity;

    public bool TryGetTPosePosition(HumanoidBone bone, out Vector3 position)
    {
        if (_bones.TryGetValue(bone, out var entry))
        {
            position = entry.TPosePosition;
            return true;
        }

        position = default;
        return false;
    }

    /// <summary>Local rotation → normalized (T-pose relative) local rotation. Unknown bones read identity.</summary>
    public Quaternion NormalizeLocalRotation(HumanoidBone bone, Quaternion localRotation)
    {
        if (!_bones.TryGetValue(bone, out var entry))
        {
            return Quaternion.Identity;
        }

        return VrmMath.NormalizeSafe(HumanoidPoseMath.NormalizedLocalRotation(
            entry.InitialGlobalRotation, entry.InitialLocalRotation, localRotation));
    }

    /// <summary>Normalized (T-pose relative) rotation → local rotation. Unknown bones read identity.</summary>
    public Quaternion DenormalizeLocalRotation(HumanoidBone bone, Quaternion normalizedLocalRotation)
    {
        if (!_bones.TryGetValue(bone, out var entry))
        {
            return Quaternion.Identity;
        }

        return VrmMath.NormalizeSafe(HumanoidPoseMath.LocalRotationFromNormalized(
            entry.InitialGlobalRotation, entry.InitialLocalRotation, normalizedLocalRotation));
    }

    /// <summary>The identity normalized pose: every bone at its T-pose rotation, hips on the T-pose hips position.</summary>
    public HumanoidPose CreateTPose() => HumanoidPose.CreateTPose(_bones.ContainsKey(HumanoidBone.Hips) ? TPoseHipsPosition : Vector3.Zero);

    /// <summary>
    /// Reads the live skeleton: per-bone normalized rotation (identity while the skeleton sits in its rest pose)
    /// plus the raw hips position (root-local; the hips local position when parented directly to the rig root,
    /// otherwise the hips world position converted to root-local — same branch as
    /// <see cref="HumanoidInitPoseProvider.GetRawHipsPosition"/>).
    /// </summary>
    public HumanoidPose CaptureNormalizedPose(Skeleton skeleton)
    {
        ArgumentNullException.ThrowIfNull(skeleton);
        var pose = new HumanoidPose();

        foreach (var bone in _orderedBones)
        {
            var node = _bones[bone].Node;
            if (node < 0 || node >= skeleton.Count)
            {
                continue;
            }

            pose.SetNormalizedLocalRotation(bone, NormalizeLocalRotation(bone, skeleton.LocalRotation(node)));
        }

        if (_bones.TryGetValue(HumanoidBone.Hips, out var hips) && hips.Node >= 0 && hips.Node < skeleton.Count)
        {
            if (skeleton.Node(hips.Node).ParentIndex == _rig.RootNode)
            {
                pose.RawHipsPosition = skeleton.LocalPosition(hips.Node);
            }
            else
            {
                var rootWorld = skeleton.GetWorldMatrix(_rig.RootNode);
                var rootInverse = Matrix4x4.Invert(rootWorld, out var inverse) ? inverse : Matrix4x4.Identity;
                pose.RawHipsPosition = Vector3.Transform(skeleton.GetWorldPosition(hips.Node), rootInverse);
            }
        }

        return pose;
    }

    /// <summary>
    /// Writes a normalized pose into a sink (normalized rotations for every avatar bone, then the raw hips
    /// position). Bones the pose does not define are written as identity (= T-pose), the same rule
    /// <see cref="HumanoidRetarget.Retarget"/> uses.
    /// </summary>
    public void ApplyNormalizedPose(HumanoidPose pose, INormalizedPoseApplicable sink)
    {
        ArgumentNullException.ThrowIfNull(pose);
        ArgumentNullException.ThrowIfNull(sink);

        foreach (var bone in _orderedBones)
        {
            sink.SetNormalizedLocalRotation(bone, pose.GetNormalizedLocalRotation(bone, _rig.NearestHumanoidAncestor(bone)));
        }

        sink.SetRawHipsPosition(pose.GetRawHipsPosition());
    }
}

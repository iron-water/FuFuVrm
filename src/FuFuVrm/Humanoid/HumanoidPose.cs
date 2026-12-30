using System.Numerics;

using FuFuVrm;
using FuFuVrm.Spec;
using FuFuVrm.SpringBone;

namespace FuFuVrm.Humanoid;

/// <summary>
/// Plain normalized-pose data: a T-pose relative (normalized) local rotation per bone plus the raw
/// (root-local) hips position. Missing bones read back as identity, exactly like the UniVRM providers.
/// </summary>
public sealed class HumanoidPose : INormalizedPoseProvider, INormalizedPoseApplicable
{
    private readonly Dictionary<HumanoidBone, Quaternion> _rotations = new();

    /// <summary>Raw hips position in root-local space.</summary>
    public Vector3 RawHipsPosition { get; set; }

    public int Count => _rotations.Count;

    public static HumanoidPose CreateTPose(Vector3 rawHipsPosition) => new() { RawHipsPosition = rawHipsPosition };

    public bool TryGetNormalizedLocalRotation(HumanoidBone bone, out Quaternion rotation)
        => _rotations.TryGetValue(bone, out rotation);

    public Quaternion GetNormalizedLocalRotation(HumanoidBone bone, HumanoidBone? parentBone)
        => _rotations.TryGetValue(bone, out var rotation) ? rotation : Quaternion.Identity;

    public Vector3 GetRawHipsPosition() => RawHipsPosition;

    public void SetNormalizedLocalRotation(HumanoidBone bone, Quaternion normalizedLocalRotation)
        => _rotations[bone] = normalizedLocalRotation;

    public void SetRawHipsPosition(Vector3 position) => RawHipsPosition = position;
}

/// <summary>
/// Mirrors <c>UniVRM10.InitRotationPoseProvider</c>: reads the normalized pose off a live skeleton
/// using the rest snapshot captured in the constructor.
/// <list type="bullet">
/// <item><c>GetNormalizedLocalRotation</c> = <see cref="HumanoidPoseMath.NormalizedLocalRotation"/> of the
/// <i>current</i> local rotation (identity while the skeleton stays in its rest pose).</item>
/// <item><c>GetRawHipsPosition</c>: the hips local position when the hips are parented directly to the root,
/// otherwise the hips position converted into root-local space (same branch as the decompiled source).</item>
/// <item><c>GetWorldTransform</c>: the root-local skeleton state captured at construction (the T-pose).</item>
/// </list>
/// <para>
/// Frames: the normalized rotation is conjugated by <see cref="HumanoidBoneRest.InitialGlobalRotation"/> — the
/// bone's rest <b>world</b> rotation (<c>BoneInitialRotation.InitialGlobalRotation = transform.rotation</c>,
/// decompiled IL <c>get_rotation</c>) — so a rig root that carries a rotation is reflected in the value exactly
/// like UniVRM.
/// </para>
/// <para>
/// Limitation (faithful-deviation note): UniVRM's <c>InitRotationPoseProvider</c> builds its T-pose map with
/// <c>new EuclideanTransform(root.localToWorldMatrix * transform.localToWorldMatrix)</c> (both operands are
/// <c>get_localToWorldMatrix</c> in the IL), which equals a root-local transform only while the rig root is
/// identity. The clean-room T-pose map stays root-local — <c>root.worldToLocalMatrix * transform.localToWorldMatrix</c>,
/// the <c>AnimatorPoseProvider</c> formula and the <c>ITPoseProvider</c> contract ("TPose 時のモデルルートを
/// 基準とした … world 回転と位置") — so a rotated/translated root keeps a valid hips T-pose position for
/// <see cref="HumanoidRetarget"/> instead of reproducing that matrix-order bug.
/// </para>
/// </summary>
public sealed class HumanoidInitPoseProvider : INormalizedPoseProvider, IHumanoidTPoseProvider
{
    private readonly HumanoidRig _rig;
    private readonly Skeleton _skeleton;
    private readonly HumanoidRestPose _rest;
    private readonly HumanoidTPose _tpose;

    public HumanoidInitPoseProvider(HumanoidRig rig)
    {
        ArgumentNullException.ThrowIfNull(rig);
        _rig = rig;
        _skeleton = rig.Skeleton;
        _rest = rig.CaptureRestPose();
        _tpose = rig.CaptureTPose();
    }

    public HumanoidRestPose RestPose => _rest;

    public Quaternion GetNormalizedLocalRotation(HumanoidBone bone, HumanoidBone? parentBone)
    {
        if (!_rest.TryGet(bone, out var rest))
        {
            return Quaternion.Identity;
        }

        return HumanoidPoseMath.NormalizedLocalRotation(
            rest.InitialGlobalRotation,
            rest.InitialLocalRotation,
            _skeleton.LocalRotation(rest.Node));
    }

    public Vector3 GetRawHipsPosition()
    {
        if (!_rest.TryGet(HumanoidBone.Hips, out var hips))
        {
            return Vector3.Zero;
        }

        if (_skeleton.Node(hips.Node).ParentIndex == _rig.RootNode)
        {
            return _skeleton.LocalPosition(hips.Node);
        }

        var rootWorld = _skeleton.GetWorldMatrix(_rig.RootNode);
        var rootInverse = Matrix4x4.Invert(rootWorld, out var inverse) ? inverse : Matrix4x4.Identity;
        return Vector3.Transform(_skeleton.GetWorldPosition(hips.Node), rootInverse);
    }

    public EuclideanTransform? GetWorldTransform(HumanoidBone bone) => _tpose.GetWorldTransform(bone);
}

/// <summary>
/// Mirrors <c>UniVRM10.AnimatorPoseProvider</c>: the pose is read straight off the skeleton's raw local
/// rotations (a Unity Humanoid Animator already stores bone local rotations in normalized space), and the
/// world transforms are snapshotted once in the constructor.
/// <para>
/// Faithful quirk: <see cref="GetRawHipsPosition"/> returns the hips <c>localPosition</c>, i.e. relative to
/// the hips' own parent, not to the model root (the decompiled provider does the same).
/// </para>
/// </summary>
public sealed class HumanoidAnimatorPoseProvider : INormalizedPoseProvider, IHumanoidTPoseProvider
{
    private readonly Skeleton _skeleton;
    private readonly IReadOnlyDictionary<HumanoidBone, int> _boneToNode;
    private readonly HumanoidTPose _tpose;

    public HumanoidAnimatorPoseProvider(HumanoidRig rig)
    {
        ArgumentNullException.ThrowIfNull(rig);
        _skeleton = rig.Skeleton;
        _boneToNode = rig.BoneToNode;
        _tpose = rig.CaptureTPose();
    }

    public Quaternion GetNormalizedLocalRotation(HumanoidBone bone, HumanoidBone? parentBone)
        => _boneToNode.TryGetValue(bone, out var node) ? _skeleton.LocalRotation(node) : Quaternion.Identity;

    public Vector3 GetRawHipsPosition()
        => _boneToNode.TryGetValue(HumanoidBone.Hips, out var node) ? _skeleton.LocalPosition(node) : Vector3.Zero;

    public EuclideanTransform? GetWorldTransform(HumanoidBone bone) => _tpose.GetWorldTransform(bone);
}

/// <summary>
/// Mirrors <c>UniVRM10.Vrm10TPose</c> (the "T-pose animation"): the <c>NoRotation</c> pose provider plus the
/// hips-only <c>TPose</c> provider.
/// <list type="bullet">
/// <item><c>GetNormalizedLocalRotation</c> is the identity for every bone (no bone is rotated away from T-pose).</item>
/// <item><c>GetWorldTransform</c> only knows <see cref="HumanoidBone.Hips"/> (the baked hips position), so a retarget
///       driven by it walks the <i>sink</i> bone list and writes identity rotations everywhere.</item>
/// <item><c>GetRawHipsPosition</c> returns the baked hips position.</item>
/// </list>
/// </summary>
public sealed class HumanoidTPoseAnimation : INormalizedPoseProvider, IHumanoidTPoseProvider
{
    private readonly Vector3 _hips;

    /// <param name="hips">Root-local hips position of the T-pose.</param>
    public HumanoidTPoseAnimation(Vector3 hips) => _hips = hips;

    public Quaternion GetNormalizedLocalRotation(HumanoidBone bone, HumanoidBone? parentBone) => Quaternion.Identity;

    public Vector3 GetRawHipsPosition() => _hips;

    public EuclideanTransform? GetWorldTransform(HumanoidBone bone)
        => bone == HumanoidBone.Hips ? new EuclideanTransform(_hips, Quaternion.Identity) : null;
}

/// <summary>Source side of <see cref="HumanoidRetarget.Retarget"/> (mirrors <c>VrmAnimation.ControlRig</c>).</summary>
public readonly record struct HumanoidPoseSource(INormalizedPoseProvider Pose, IHumanoidTPoseProvider TPose);

/// <summary>Sink side of <see cref="HumanoidRetarget.Retarget"/> (mirrors the runtime control rig).</summary>
public readonly record struct HumanoidPoseSink(INormalizedPoseApplicable Pose, IHumanoidTPoseProvider TPose);

/// <summary>
/// Clean-room port of <c>UniVRM10.Vrm10Retarget</c> plus <c>ITPoseProviderExtensions</c>.
/// Pure functions over the pose / T-pose provider pair.
/// </summary>
public static class HumanoidRetarget
{
    /// <summary>
    /// Every bone known to the T-pose provider, in <see cref="HumanoidBone"/> ordinal order
    /// (the decompiled code iterates <c>Enum.GetValues&lt;HumanBodyBones&gt;()</c>), paired with the nearest
    /// ancestor that is also present. Hips is paired with null (the decompiled code uses HumanBodyBones.LastBone).
    /// </summary>
    public static IEnumerable<(HumanoidBone Bone, HumanoidBone? Parent)> EnumerateBoneParentPairs(
        IHumanoidTPoseProvider tpose)
    {
        ArgumentNullException.ThrowIfNull(tpose);
        foreach (var bone in Enum.GetValues<HumanoidBone>())
        {
            if (!tpose.GetWorldTransform(bone).HasValue)
            {
                continue;
            }

            if (bone == HumanoidBone.Hips)
            {
                yield return (bone, null);
                continue;
            }

            yield return (bone, GetParent(tpose, bone));
        }
    }

    /// <summary>
    /// Walks the spec parent chain upwards until a bone that the T-pose provider knows about is found
    /// (e.g. LeftUpperArm -> LeftShoulder -> UpperChest -> Chest -> Spine). Throws if none exists.
    /// </summary>
    public static HumanoidBone GetParent(IHumanoidTPoseProvider tpose, HumanoidBone bone)
    {
        ArgumentNullException.ThrowIfNull(tpose);
        var current = bone;
        for (var i = 0; i < 100; i++)
        {
            var parent = HumanoidBoneSpecification.GetDefine(current).ParentBone;
            if (parent is null)
            {
                break;
            }

            if (tpose.GetWorldTransform(parent.Value).HasValue)
            {
                return parent.Value;
            }

            current = parent.Value;
        }

        throw new InvalidOperationException($"humanoid parent not found for {bone}");
    }

    /// <summary>
    /// <c>Vrm10Retarget.Retarget</c>:
    /// <list type="number">
    /// <item>for every (bone, parent) pair of the sink T-pose:
    ///       <c>sink.SetNormalizedLocalRotation(bone, source.GetNormalizedLocalRotation(bone, parent))</c></item>
    /// <item>hips: <c>scale = sinkTpose.hips.y / sourceTpose.hips.y</c>;
    ///       <c>sink.SetRawHipsPosition(sinkTpose.hips + (source.rawHips - sourceTpose.hips) * scale)</c></item>
    /// </list>
    /// </summary>
    public static void Retarget(HumanoidPoseSource source, HumanoidPoseSink sink)
    {
        ArgumentNullException.ThrowIfNull(source.Pose);
        ArgumentNullException.ThrowIfNull(source.TPose);
        ArgumentNullException.ThrowIfNull(sink.Pose);
        ArgumentNullException.ThrowIfNull(sink.TPose);

        foreach (var (bone, parent) in EnumerateBoneParentPairs(sink.TPose))
        {
            var normalized = source.Pose.GetNormalizedLocalRotation(bone, parent);
            sink.Pose.SetNormalizedLocalRotation(bone, normalized);
        }

        var sinkHips = sink.TPose.GetWorldTransform(HumanoidBone.Hips)
            ?? throw new InvalidOperationException("the sink T-pose has no Hips");
        var sourceHips = source.TPose.GetWorldTransform(HumanoidBone.Hips)
            ?? throw new InvalidOperationException("the source T-pose has no Hips");

        var scale = sinkHips.Translation.Y / sourceHips.Translation.Y;
        var offset = source.Pose.GetRawHipsPosition() - sourceHips.Translation;
        sink.Pose.SetRawHipsPosition(sinkHips.Translation + offset * scale);
    }

    /// <summary>
    /// <c>Vrm10Retarget.EnforceTPose</c>: writes the identity normalized rotation for every bone of the
    /// sink T-pose and puts the raw hips position back on the T-pose hips position.
    /// </summary>
    public static void EnforceTPose(HumanoidPoseSink sink)
    {
        ArgumentNullException.ThrowIfNull(sink.Pose);
        ArgumentNullException.ThrowIfNull(sink.TPose);

        foreach (var (bone, _) in EnumerateBoneParentPairs(sink.TPose))
        {
            sink.Pose.SetNormalizedLocalRotation(bone, Quaternion.Identity);
        }

        var sinkHips = sink.TPose.GetWorldTransform(HumanoidBone.Hips)
            ?? throw new InvalidOperationException("the sink T-pose has no Hips");
        sink.Pose.SetRawHipsPosition(sinkHips.Translation);
    }
}

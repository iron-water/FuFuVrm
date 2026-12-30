using System.Numerics;

using FuFuVrm;
using FuFuVrm.Spec;
using FuFuVrm.SpringBone;

namespace FuFuVrm.Humanoid;

/// <summary>
/// Mirrors <c>UniVRM10.Vrm10ControlBone</c>: one control-rig bone drives one model bone.
/// <para>
/// A control bone carries the <b>normalized</b> local rotation (identity == T-pose). Its position is only
/// consumed for the Hips (the control target's position is snapped to it in
/// <see cref="HumanoidControlRig.Process"/>).
/// </para>
/// <para>
/// Coordinate frames (same split as UniVRM, verified in the decompiled <c>Vrm10ControlBone</c> ctor IL):
/// <see cref="InitialTargetGlobalPosition"/> is <b>root-local</b>
/// (<c>root.worldToLocalMatrix.MultiplyPoint(controlTarget.position)</c>) while
/// <see cref="InitialTargetGlobalRotation"/> is the <b>world</b> rotation (<c>controlTarget.rotation</c>).
/// With a rotated model root the two frames differ, and <see cref="ProcessRecursively"/> must conjugate the
/// normalized rotation by the world rotation to produce UniVRM's result.
/// </para>
/// </summary>
public sealed class HumanoidControlBone
{
    private readonly List<HumanoidControlBone> _children = new();
    private readonly Quaternion _initialTargetLocalRotation;
    private readonly Quaternion _initialTargetGlobalRotation;

    internal HumanoidControlBone(
        HumanoidBone boneType,
        int targetNode,
        HumanoidBone? parentBone,
        Vector3 targetWorldPosition,
        Quaternion targetLocalRotation,
        Quaternion targetWorldRotation,
        Vector3 initialTargetRootLocalPosition)
    {
        BoneType = boneType;
        TargetNode = targetNode;
        ParentBone = parentBone;
        Position = targetWorldPosition;
        _initialTargetLocalRotation = targetLocalRotation;
        _initialTargetGlobalRotation = targetWorldRotation;
        InitialTargetGlobalPosition = initialTargetRootLocalPosition;
    }

    public HumanoidBone BoneType { get; }

    /// <summary>Skeleton node (the <c>ControlTarget</c> transform) this control bone writes to.</summary>
    public int TargetNode { get; }

    /// <summary>Nearest humanoid ancestor = parent control bone (null for Hips).</summary>
    public HumanoidBone? ParentBone { get; }

    /// <summary>
    /// The control target's T-pose position in root-local space
    /// (<c>root.worldToLocalMatrix.MultiplyPoint(controlTarget.position)</c>).
    /// </summary>
    public Vector3 InitialTargetGlobalPosition { get; }

    /// <summary>Normalized-space local rotation of the control bone (<c>Vrm10ControlBone.ControlBone.localRotation</c>).</summary>
    public Quaternion LocalRotation { get; set; } = Quaternion.Identity;

    /// <summary>Control bone position in world space. Only the Hips entry is consumed by <see cref="HumanoidControlRig.Process"/>.</summary>
    public Vector3 Position { get; set; }

    public IReadOnlyList<HumanoidControlBone> Children => _children;

    /// <summary>Initial target world rotation (<c>controlTarget.rotation</c>), <b>not</b> root-local.</summary>
    public Quaternion InitialTargetGlobalRotation => _initialTargetGlobalRotation;

    /// <summary>Initial target local rotation (<c>controlTarget.localRotation</c>), parent-relative.</summary>
    public Quaternion InitialTargetLocalRotation => _initialTargetLocalRotation;

    internal void AddChild(HumanoidControlBone child) => _children.Add(child);

    /// <summary>
    /// <c>Vrm10ControlBone.ProcessRecursively</c>:
    /// <c>ControlTarget.localRotation = initialTargetLocalRotation * (inverse(initialTargetGlobalRotation)
    ///   * ControlBone.localRotation * initialTargetGlobalRotation)</c>,
    /// where <c>initialTargetGlobalRotation</c> is the target's <b>world</b> rotation at capture time and
    /// <c>ControlBone.localRotation</c> is the normalized (T-pose relative) rotation. Conjugating by the world
    /// rotation makes the normalized rotation a world-space delta: with the parent at rest the target's world
    /// rotation becomes <c>normalized * initialGlobalRotation</c>, also when the rig root is rotated.
    /// </summary>
    public void ProcessRecursively(Skeleton target)
    {
        ArgumentNullException.ThrowIfNull(target);
        var local = _initialTargetLocalRotation
                    * (Quaternion.Inverse(_initialTargetGlobalRotation) * LocalRotation * _initialTargetGlobalRotation);
        target.SetLocalRotation(TargetNode, VrmMath.NormalizeSafe(local));

        foreach (var child in _children)
        {
            child.ProcessRecursively(target);
        }
    }
}

/// <summary>
/// Mirrors <c>UniVRM10.Vrm10RuntimeControlRig</c>: a normalized-pose sink (<c>INormalizedPoseApplicable</c>)
/// and T-pose provider (<c>ITPoseProvider</c>) that drives the model skeleton.
/// <para>
/// <see cref="SetNormalizedLocalRotation"/> stores the normalized rotation on the control bone;
/// <see cref="Process"/> then snaps the hips node to the control hips position and writes every target
/// bone's local rotation through <see cref="HumanoidControlBone.ProcessRecursively"/>.
/// </para>
/// <para>
/// Root frame conversions (UniVRM's <c>Vrm10RuntimeControlRig</c> / <c>Vrm10ControlBone</c>):
/// <list type="bullet">
/// <item><see cref="SetRawHipsPosition"/>: root-local → world via the rig root's local-to-world matrix
///       (<c>_controlRigRoot.TransformPoint(position)</c>; the control-rig root is an identity-local child of
///       the VRM root, so its matrix equals the rig root's world matrix).</item>
/// <item><see cref="HumanoidControlBone.InitialTargetGlobalPosition"/>: world → root-local
///       (<c>root.worldToLocalMatrix.MultiplyPoint(position)</c>).</item>
/// <item><see cref="HumanoidControlBone.InitialTargetGlobalRotation"/>: the target's <b>world</b> rotation
///       (<c>Transform.rotation</c>), so a rotated model root is handled by the conjugation in
///       <see cref="HumanoidControlBone.ProcessRecursively"/> instead of a root-local approximation.</item>
/// <item><see cref="GetWorldTransform"/>: root-local T-pose position, rotation identity
///       (<c>new EuclideanTransform(InitialTargetGlobalPosition)</c>).</item>
/// </list>
/// </para>
/// <para>
/// Limitation: UniVRM additionally builds a Unity Avatar / Animator on the control rig
/// (<c>HumanoidLoader.BuildHumanAvatarFromMap</c>); that Unity-only step has no clean-room equivalent and is
/// not modelled here. The rotation/position semantics above are the ones the decompiled code actually uses.
/// </para>
/// </summary>
public sealed class HumanoidControlRig : INormalizedPoseApplicable, IHumanoidTPoseProvider
{
    private readonly HumanoidRig _rig;
    private readonly Skeleton _skeleton;
    private readonly Dictionary<HumanoidBone, HumanoidControlBone> _bones = new();
    private readonly HumanoidControlBone? _hipBone;

    public HumanoidControlRig(HumanoidRig rig)
    {
        ArgumentNullException.ThrowIfNull(rig);
        _rig = rig;
        _skeleton = rig.Skeleton;
        _hipBone = Build();
    }

    public HumanoidRig Rig => _rig;

    public IReadOnlyDictionary<HumanoidBone, HumanoidControlBone> Bones => _bones;

    public HumanoidControlBone? HipBone => _hipBone;

    public HumanoidControlBone? GetControlBone(HumanoidBone bone)
        => _bones.TryGetValue(bone, out var controlBone) ? controlBone : null;

    /// <summary>
    /// <c>Vrm10RuntimeControlRig.Process</c>:
    /// <c>hip.ControlTarget.position = hip.ControlBone.position; hip.ProcessRecursively();</c>
    /// </summary>
    public void Process()
    {
        if (_hipBone is null)
        {
            return;
        }

        SetWorldPosition(_hipBone.TargetNode, _hipBone.Position);
        _hipBone.ProcessRecursively(_skeleton);
    }

    /// <summary><c>INormalizedPoseApplicable.SetRawHipsPosition</c>: root-local position, transformed by the rig root.</summary>
    public void SetRawHipsPosition(Vector3 position)
    {
        if (_hipBone is null)
        {
            return;
        }

        var rootWorld = _skeleton.GetWorldMatrix(_rig.RootNode);
        _hipBone.Position = Vector3.Transform(position, rootWorld);
    }

    /// <summary><c>INormalizedPoseApplicable.SetNormalizedLocalRotation</c>: writes the control bone's local rotation.</summary>
    public void SetNormalizedLocalRotation(HumanoidBone bone, Quaternion normalizedLocalRotation)
    {
        if (_bones.TryGetValue(bone, out var controlBone))
        {
            controlBone.LocalRotation = normalizedLocalRotation;
        }
    }

    /// <summary><c>ITPoseProvider.GetWorldTransform</c>: root-local T-pose position, rotation identity.</summary>
    public EuclideanTransform? GetWorldTransform(HumanoidBone bone)
        => _bones.TryGetValue(bone, out var controlBone)
            ? new EuclideanTransform(controlBone.InitialTargetGlobalPosition, Quaternion.Identity)
            : null;

    private HumanoidControlBone? Build()
    {
        if (!_rig.TryGetNode(HumanoidBone.Hips, out var hipsNode)
            || hipsNode < 0
            || hipsNode >= _skeleton.Count)
        {
            return null;
        }

        CreateControlBone(HumanoidBone.Hips, null);

        // Mirrors Vrm10ControlBone.BuildRecursively: only bones that descend from Hips become control bones,
        // and each one's parent is the nearest humanoid ancestor.
        var pending = new List<HumanoidBone>();
        foreach (var bone in Enum.GetValues<HumanoidBone>())
        {
            if (bone != HumanoidBone.Hips && _rig.BoneToNode.ContainsKey(bone))
            {
                pending.Add(bone);
            }
        }

        var progress = true;
        while (pending.Count > 0 && progress)
        {
            progress = false;
            for (var i = 0; i < pending.Count; i++)
            {
                var bone = pending[i];
                var parent = _rig.NearestHumanoidAncestor(bone);
                if (parent is null || !_bones.ContainsKey(parent.Value))
                {
                    continue;
                }

                CreateControlBone(bone, parent);
                pending.RemoveAt(i);
                i--;
                progress = true;
            }
        }

        return _bones.TryGetValue(HumanoidBone.Hips, out var hips) ? hips : null;
    }

    private void CreateControlBone(HumanoidBone bone, HumanoidBone? parentBone)
    {
        var node = _rig.BoneToNode[bone];
        var rootWorld = _skeleton.GetWorldMatrix(_rig.RootNode);
        var rootInverse = Matrix4x4.Invert(rootWorld, out var inverse) ? inverse : Matrix4x4.Identity;

        var worldPosition = _skeleton.GetWorldPosition(node);
        var rootLocalPosition = Vector3.Transform(worldPosition, rootInverse);
        // Vrm10ControlBone ctor (IL: get_rotation): _initialTargetGlobalRotation = controlTarget.rotation,
        // i.e. the WORLD rotation. Using the root-local rotation here only works for an unrotated root.
        var worldRotation = VrmMath.NormalizeSafe(_skeleton.GetWorldRotation(node));

        var controlBone = new HumanoidControlBone(
            bone,
            node,
            parentBone,
            worldPosition,
            _skeleton.LocalRotation(node),
            worldRotation,
            rootLocalPosition);

        _bones[bone] = controlBone;
        if (parentBone is { } parent && _bones.TryGetValue(parent, out var parentControlBone))
        {
            parentControlBone.AddChild(controlBone);
        }
    }

    private void SetWorldPosition(int node, Vector3 worldPosition)
    {
        var parent = _skeleton.Node(node).ParentIndex;
        if (parent < 0)
        {
            _skeleton.Node(node).LocalPosition = worldPosition;
        }
        else
        {
            var parentWorld = _skeleton.GetWorldMatrix(parent);
            _skeleton.Node(node).LocalPosition = Matrix4x4.Invert(parentWorld, out var inverse)
                ? Vector3.Transform(worldPosition, inverse)
                : worldPosition;
        }

        _skeleton.MarkDirty();
    }
}

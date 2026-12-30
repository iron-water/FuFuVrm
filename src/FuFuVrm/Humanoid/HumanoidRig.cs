using System.Numerics;

using FuFuVrm;
using FuFuVrm.Spec;
using FuFuVrm.SpringBone;

namespace FuFuVrm.Humanoid;

/// <summary>
/// Position + rotation of one bone. T-pose providers return it in <b>root-local</b> space
/// (the frame of <see cref="HumanoidRig.RootNode"/>).
/// </summary>
public readonly record struct EuclideanTransform(Vector3 Translation, Quaternion Rotation)
{
    public static EuclideanTransform FromMatrix(in Matrix4x4 matrix)
        => new(matrix.Translation, RotationFromMatrix(matrix));

    /// <summary>Rotation part of a row-vector TRS matrix (scale is discarded).</summary>
    public static Quaternion RotationFromMatrix(in Matrix4x4 matrix)
    {
        if (Matrix4x4.Decompose(matrix, out _, out var rotation, out _))
        {
            return VrmMath.NormalizeSafe(rotation);
        }

        // Degenerate scale (Decompose failed): orthonormalize the row-vector basis.
        // Row N is the image of the N-th unit axis (System.Numerics uses row vectors).
        var ex = VrmMath.NormalizeSafe(new Vector3(matrix.M11, matrix.M12, matrix.M13), Vector3.UnitX);
        var eyRaw = new Vector3(matrix.M21, matrix.M22, matrix.M23);
        var ey = VrmMath.NormalizeSafe(eyRaw - ex * Vector3.Dot(ex, eyRaw), Vector3.UnitY);
        var ez = VrmMath.NormalizeSafe(Vector3.Cross(ex, ey), Vector3.UnitZ);
        var orthonormal = new Matrix4x4(
            ex.X, ex.Y, ex.Z, 0f,
            ey.X, ey.Y, ey.Z, 0f,
            ez.X, ez.Y, ez.Z, 0f,
            0f, 0f, 0f, 1f);
        return VrmMath.NormalizeSafe(Quaternion.CreateFromRotationMatrix(orthonormal));
    }
}

/// <summary>Mirrors <c>UniVRM10.ITPoseProvider</c> (returns root-local T-pose transform; null = bone not in the rig).</summary>
public interface IHumanoidTPoseProvider
{
    EuclideanTransform? GetWorldTransform(HumanoidBone bone);
}

/// <summary>Mirrors <c>UniVRM10.INormalizedPoseProvider</c>.</summary>
public interface INormalizedPoseProvider
{
    /// <summary>Rotation of the bone relative to the T-pose, expressed in the rest frame (identity == T-pose).</summary>
    Quaternion GetNormalizedLocalRotation(HumanoidBone bone, HumanoidBone? parentBone);

    /// <summary>Hips position relative to the model root (root-local), before any scaling.</summary>
    Vector3 GetRawHipsPosition();
}

/// <summary>Mirrors <c>UniVRM10.INormalizedPoseApplicable</c>.</summary>
public interface INormalizedPoseApplicable
{
    void SetNormalizedLocalRotation(HumanoidBone bone, Quaternion normalizedLocalRotation);

    void SetRawHipsPosition(Vector3 position);
}

/// <summary>
/// T-pose reference for one skeleton: the root-local world transform of every mapped humanoid bone
/// captured while the skeleton sits in its authored (rest / T) pose.
/// (The <c>ITPoseProvider</c> half of <c>InitRotationPoseProvider</c> / <c>AnimatorPoseProvider</c>.)
/// </summary>
public sealed class HumanoidTPose : IHumanoidTPoseProvider
{
    private readonly Dictionary<HumanoidBone, EuclideanTransform> _world;

    public HumanoidTPose(IEnumerable<KeyValuePair<HumanoidBone, EuclideanTransform>> world)
    {
        ArgumentNullException.ThrowIfNull(world);
        _world = new Dictionary<HumanoidBone, EuclideanTransform>(world);
    }

    public IReadOnlyDictionary<HumanoidBone, EuclideanTransform> World => _world;

    public int Count => _world.Count;

    public EuclideanTransform? GetWorldTransform(HumanoidBone bone)
        => _world.TryGetValue(bone, out var transform) ? transform : null;

    public bool Contains(HumanoidBone bone) => _world.ContainsKey(bone);

    /// <summary>Root-local hips position of the T-pose (the pivot used by the retarget scale).</summary>
    public Vector3 HipsPosition
        => _world.TryGetValue(HumanoidBone.Hips, out var hips)
            ? hips.Translation
            : throw new InvalidOperationException("the T-pose has no Hips");
}

/// <summary>
/// Per-bone rest snapshot. Mirrors <c>UniVRM10.BoneInitialRotation</c>
/// (initial local position / local rotation / global rotation at capture time).
/// <para>
/// <see cref="InitialGlobalRotation"/> is the bone's <b>world</b> rotation, exactly like UniVRM's
/// <c>BoneInitialRotation.InitialGlobalRotation = transform.rotation</c> (verified in the decompiled
/// <c>BoneInitialRotation</c> IL: <c>get_rotation</c>). It is deliberately NOT root-local: the normalized
/// pose (<see cref="HumanoidPoseMath.NormalizedLocalRotation"/>) conjugates the local rotation by this
/// world rotation, so a model root that carries a rotation still yields UniVRM's world-space rotation delta.
/// </para>
/// <para>
/// <see cref="InitialGlobalPosition"/> is the bone position in the <b>rig root's local frame</b>
/// (<c>root.worldToLocalMatrix.MultiplyPoint(position)</c>, the frame of
/// <see cref="INormalizedPoseProvider.GetRawHipsPosition"/> and of the T-pose map).
/// (UniVRM's <c>BoneInitialRotation</c> has no position field; this is the clean-room equivalent of the
/// root-relative position it keeps through the owning <c>Transform</c>.)
/// </para>
/// </summary>
public readonly record struct HumanoidBoneRest(
    HumanoidBone Bone,
    int Node,
    Vector3 InitialLocalPosition,
    Quaternion InitialLocalRotation,
    Quaternion InitialGlobalRotation,
    Vector3 InitialGlobalPosition);

/// <summary>The rest snapshots of every mapped humanoid bone, keyed by bone.</summary>
public sealed class HumanoidRestPose
{
    private readonly Dictionary<HumanoidBone, HumanoidBoneRest> _rest;

    public HumanoidRestPose(IEnumerable<HumanoidBoneRest> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        _rest = new Dictionary<HumanoidBone, HumanoidBoneRest>();
        foreach (var entry in entries)
        {
            _rest[entry.Bone] = entry;
        }
    }

    public IReadOnlyDictionary<HumanoidBone, HumanoidBoneRest> Bones => _rest;

    public int Count => _rest.Count;

    public bool TryGet(HumanoidBone bone, out HumanoidBoneRest rest) => _rest.TryGetValue(bone, out rest);

    public HumanoidBoneRest? this[HumanoidBone bone]
        => _rest.TryGetValue(bone, out var rest) ? rest : null;
}

public enum HumanoidIssueKind
{
    /// <summary>A key in <see cref="VrmDoc.HumanoidBones"/> is not a humanoid bone name.</summary>
    UnknownBoneName,

    /// <summary>The node index is outside the skeleton.</summary>
    NodeOutOfRange,

    /// <summary>Two bones claim the same skeleton node.</summary>
    DuplicateNode,

    /// <summary>A bone flagged required by <see cref="HumanoidBoneSpecification"/> is absent.</summary>
    MissingRequiredBone,

    /// <summary>The bone is present but its parent is flagged <c>NeedsParentBone == true</c> and absent.</summary>
    MissingParentBone,

    /// <summary>
    /// The nearest humanoid ancestor in the skeleton hierarchy is not the spec parent
    /// (after skipping absent optional ancestors).
    /// </summary>
    ParentHierarchyMismatch,
}

public readonly record struct HumanoidIssue(HumanoidIssueKind Kind, HumanoidBone? Bone, string Message)
{
    public override string ToString()
        => Bone is null ? $"{Kind}: {Message}" : $"{Kind} [{Bone}]: {Message}";
}

/// <summary>Result of <see cref="HumanoidRig.Validate"/>.</summary>
public sealed class HumanoidValidationReport
{
    public HumanoidValidationReport(IReadOnlyList<HumanoidIssue> issues)
    {
        ArgumentNullException.ThrowIfNull(issues);
        Issues = issues;
    }

    public IReadOnlyList<HumanoidIssue> Issues { get; }

    public bool IsValid => Issues.Count == 0;

    public int Count(HumanoidIssueKind kind) => Issues.Count(i => i.Kind == kind);

    public bool Has(HumanoidIssueKind kind) => Issues.Any(i => i.Kind == kind);

    public bool Has(HumanoidIssueKind kind, HumanoidBone bone) => Issues.Any(i => i.Kind == kind && i.Bone == bone);

    public string Summarize()
        => IsValid ? "humanoid: ok" : string.Join(" | ", Issues.Select(i => i.ToString()));
}

/// <summary>
/// Clean-room humanoid rig binding: <see cref="HumanoidBone"/> -> skeleton node index, built from the
/// document's <see cref="VrmDoc.HumanoidBones"/> (the VRMC_vrm.humanoid.humanBones map).
///
/// It plays the role of UniVRM10's Humanoid + InitRotationPoseProvider together:
/// <list type="bullet">
/// <item><see cref="Validate"/> reports missing required bones and hierarchy errors.</item>
/// <item><see cref="CaptureTPose"/> snapshots the T-pose world transforms (root-local).</item>
/// <item><see cref="CaptureRestPose"/> snapshots the per-bone rest rotations used by the normalized pose math.</item>
/// </list>
/// </summary>
public sealed class HumanoidRig
{
    private readonly Skeleton _skeleton;
    private readonly int _rootNode;
    private readonly Dictionary<HumanoidBone, int> _boneToNode;
    private readonly Dictionary<int, HumanoidBone> _nodeToBone;
    private readonly List<string> _unknownNames;

    private HumanoidRig(Skeleton skeleton, int rootNode, Dictionary<HumanoidBone, int> boneToNode, List<string> unknownNames)
    {
        _skeleton = skeleton;
        _rootNode = rootNode;
        _boneToNode = boneToNode;
        _unknownNames = unknownNames;
        _nodeToBone = new Dictionary<int, HumanoidBone>();
        foreach (var pair in OrderedEntries())
        {
            // Only bound bones take part in ancestor lookups (an out-of-range node is dropped by Vrm10Importer).
            if (IsNodeInRange(pair.Value))
            {
                _nodeToBone.TryAdd(pair.Value, pair.Key);
            }
        }
    }

    /// <summary>
    /// Builds the rig from <see cref="VrmDoc.HumanoidBones"/>.
    /// VRM 0.x documents use the 0.x thumb names (see <see cref="HumanoidBoneSpecification.TryParseVrm0Key"/>).
    /// </summary>
    public static HumanoidRig FromDoc(VrmDoc doc, Skeleton skeleton, int rootNode = 0)
    {
        ArgumentNullException.ThrowIfNull(doc);
        ArgumentNullException.ThrowIfNull(skeleton);

        var boneToNode = new Dictionary<HumanoidBone, int>();
        var unknownNames = new List<string>();
        var version = doc.SourceVersion == VrmSpecVersion.Vrm0 ? VrmSpecVersion.Vrm0 : VrmSpecVersion.Vrm1;

        foreach (var pair in doc.HumanoidBones)
        {
            if (!HumanoidBoneSpecification.TryParseKey(pair.Key, version, out var bone))
            {
                unknownNames.Add(pair.Key);
                continue;
            }

            boneToNode[bone] = pair.Value;
        }

        return new HumanoidRig(skeleton, rootNode, boneToNode, unknownNames);
    }

    public static HumanoidRig FromBoneMap(
        IReadOnlyDictionary<HumanoidBone, int> boneToNode,
        Skeleton skeleton,
        int rootNode = 0,
        IEnumerable<string>? unknownBoneNames = null)
    {
        ArgumentNullException.ThrowIfNull(boneToNode);
        ArgumentNullException.ThrowIfNull(skeleton);
        var unknown = unknownBoneNames is null ? new List<string>() : new List<string>(unknownBoneNames);
        return new HumanoidRig(skeleton, rootNode, new Dictionary<HumanoidBone, int>(boneToNode), unknown);
    }

    public Skeleton Skeleton => _skeleton;

    /// <summary>Skeleton node whose frame is the "root" of all root-local values (default 0).</summary>
    public int RootNode => _rootNode;

    public IReadOnlyDictionary<HumanoidBone, int> BoneToNode => _boneToNode;

    public int BoneCount => _boneToNode.Count;

    public bool TryGetNode(HumanoidBone bone, out int nodeIndex) => _boneToNode.TryGetValue(bone, out nodeIndex);

    public int? NodeOf(HumanoidBone bone) => _boneToNode.TryGetValue(bone, out var node) ? node : null;

    public bool Contains(HumanoidBone bone) => _boneToNode.ContainsKey(bone);

    /// <summary>
    /// Nearest humanoid-bone ancestor of <paramref name="bone"/> in the skeleton hierarchy (null if none /
    /// not mapped / the bone's node is outside the skeleton — an out-of-range bone is not bound, mirroring
    /// <c>Vrm10Importer.EnumerateHumanbones</c> which drops it via <c>TryGetValidIndex</c>).
    /// </summary>
    public HumanoidBone? NearestHumanoidAncestor(HumanoidBone bone)
        => _boneToNode.TryGetValue(bone, out var node) && IsNodeInRange(node)
            ? NearestHumanoidAncestorOfNode(node)
            : null;

    /// <summary>
    /// Spec parent reached by walking <see cref="HumanoidBoneDefinition.ParentBone"/> upwards until a bone
    /// that is actually <b>bound</b> in this rig (node index inside the skeleton) is found.
    /// </summary>
    public HumanoidBone? ExpectedParentBone(HumanoidBone bone)
    {
        var current = HumanoidBoneSpecification.GetDefine(bone).ParentBone;
        for (var guard = 0; current is not null && guard < 64; guard++)
        {
            if (_boneToNode.TryGetValue(current.Value, out var node) && IsNodeInRange(node))
            {
                return current.Value;
            }

            current = HumanoidBoneSpecification.GetDefine(current.Value).ParentBone;
        }

        return null;
    }

    /// <summary>
    /// VRM 1.0 humanoid checks, aligned with the rules the UniVRM runtime actually applies:
    /// <list type="bullet">
    /// <item><b>Unknown bone names</b>: the VRM 1.0 <c>humanBones</c> key set is closed
    ///       (<c>UniGLTF.Extensions.VRMC_vrm.HumanBones</c> declares exactly the 55 slots) and the VRM 0.x
    ///       migration (<c>MigrationVrmHumanoid</c> / <c>MigrationCheck.CheckHumanoid</c>) throws on a bone
    ///       name outside the table, including the v1-only <c>leftThumbMetacarpal</c> key on a v0 document.</item>
    /// <item><b>Node range</b> (“越界”): <c>Vrm10Importer.EnumerateHumanbones</c> keeps a bone only when
    ///       <c>IndexExtensions.TryGetValidIndex(node, nodes.Count)</c> accepts it (<c>0 &lt;= node &lt; count</c>).
    ///       A bone pointing outside the skeleton is reported as <see cref="HumanoidIssueKind.NodeOutOfRange"/> and
    ///       counts as <b>not bound</b> for every other rule (the importer drops it, so the official
    ///       <c>UniHumanoid.Humanoid.Validate()</c> then reports a dropped required bone as missing).</item>
    /// <item><b>Required bones</b>: the 15 bones <c>UniHumanoid.Humanoid.Validate()</c> demands
    ///       (Hips / Spine / Head + both arms + both legs) must be bound.</item>
    /// <item><b>Duplicate nodes</b> (“重复”): no node may be claimed by two humanoid bones; every claiming bone
    ///       gets its own issue (the first claimant is not privileged).</item>
    /// <item><b>NeedsParentBone</b>: a bound bone whose <see cref="HumanoidBoneDefinition.NeedsParentBone"/> is
    ///       <c>true</c> requires its spec parent to be bound as well — UpperChest→Chest and the finger
    ///       intermediate/distal / thumb proximal/distal chain. Optional ancestors flagged <c>false</c>
    ///       (Neck, Head, Shoulder, UpperArm) and <c>null</c> rows whose parent is required may be skipped.</item>
    /// <item><b>Hierarchy</b> (“层级”): every bound bone's nearest humanoid ancestor in the skeleton must be its
    ///       nearest <i>bound</i> spec ancestor (non-humanoid nodes in between are allowed); Hips must have no
    ///       humanoid ancestor at all (it is the root of the humanoid skeleton).</item>
    /// </list>
    /// </summary>
    public HumanoidValidationReport Validate()
    {
        var issues = new List<HumanoidIssue>();

        foreach (var name in _unknownNames)
        {
            issues.Add(new HumanoidIssue(HumanoidIssueKind.UnknownBoneName, null, $"unknown humanoid bone name '{name}'"));
        }

        var bonesByNode = new Dictionary<int, List<HumanoidBone>>();
        foreach (var pair in OrderedEntries())
        {
            var node = pair.Value;
            if (!IsNodeInRange(node))
            {
                issues.Add(new HumanoidIssue(
                    HumanoidIssueKind.NodeOutOfRange,
                    pair.Key,
                    $"{pair.Key} points at node {node}, outside the skeleton (count {_skeleton.Count})"));
                continue;
            }

            if (!bonesByNode.TryGetValue(node, out var list))
            {
                bonesByNode[node] = list = new List<HumanoidBone>();
            }

            list.Add(pair.Key);
        }

        foreach (var pair in bonesByNode.OrderBy(p => p.Key))
        {
            if (pair.Value.Count <= 1)
            {
                continue;
            }

            var claimants = string.Join(", ", pair.Value);
            foreach (var bone in pair.Value)
            {
                issues.Add(new HumanoidIssue(
                    HumanoidIssueKind.DuplicateNode,
                    bone,
                    $"node {pair.Key} is claimed by several bones: {claimants}"));
            }
        }

        foreach (var required in HumanoidBoneSpecification.RequiredBones)
        {
            // A required bone whose node index is outside the skeleton is not bound either
            // (Vrm10Importer drops it via TryGetValidIndex, so Humanoid.Validate reports it missing).
            if (!_boneToNode.TryGetValue(required, out var requiredNode) || !IsNodeInRange(requiredNode))
            {
                issues.Add(new HumanoidIssue(
                    HumanoidIssueKind.MissingRequiredBone,
                    required,
                    $"required bone {required} is missing"));
            }
        }

        foreach (var pair in OrderedEntries())
        {
            var bone = pair.Key;
            if (!IsNodeInRange(pair.Value))
            {
                continue;
            }

            var definition = HumanoidBoneSpecification.GetDefine(bone);
            if (definition.NeedsParentBone == true
                && definition.ParentBone is { } requiredParent
                && (!_boneToNode.TryGetValue(requiredParent, out var requiredParentNode)
                    || !IsNodeInRange(requiredParentNode)))
            {
                issues.Add(new HumanoidIssue(
                    HumanoidIssueKind.MissingParentBone,
                    bone,
                    $"{bone} needs its parent {requiredParent}, which is missing"));
            }

            if (bone == HumanoidBone.Hips)
            {
                var hipsAncestor = NearestHumanoidAncestorOfNode(pair.Value);
                if (hipsAncestor is not null)
                {
                    issues.Add(new HumanoidIssue(
                        HumanoidIssueKind.ParentHierarchyMismatch,
                        bone,
                        $"Hips must be the topmost humanoid bone but sits under {hipsAncestor}"));
                }

                continue;
            }

            var expected = ExpectedParentBone(bone);
            if (expected is null)
            {
                // No present humanoid ancestor in the spec chain to compare against
                // (the missing required bone is reported separately).
                continue;
            }

            var actual = NearestHumanoidAncestorOfNode(pair.Value);
            if (actual != expected)
            {
                issues.Add(new HumanoidIssue(
                    HumanoidIssueKind.ParentHierarchyMismatch,
                    bone,
                    $"{bone} expects parent {expected} but the nearest humanoid ancestor in the skeleton is {actual?.ToString() ?? "<none>"}"));
            }
        }

        return new HumanoidValidationReport(issues);
    }

    /// <summary>
    /// Snapshots the current skeleton state as the T-pose reference — positions and rotations in the
    /// <b>rig root's local frame</b> (<c>root.worldToLocalMatrix * transform.localToWorldMatrix</c>, the
    /// <c>ITPoseProvider</c> contract / <c>AnimatorPoseProvider</c> formula). The T-pose map is therefore
    /// invariant to a rotated or translated rig root, which is what <see cref="HumanoidRetarget"/>'s hips
    /// scaling relies on.
    /// </summary>
    public HumanoidTPose CaptureTPose()
    {
        var rootInverse = RootWorldInverse();
        var entries = new Dictionary<HumanoidBone, EuclideanTransform>();
        foreach (var pair in OrderedEntries())
        {
            var node = pair.Value;
            if (node < 0 || node >= _skeleton.Count)
            {
                continue;
            }

            var rootLocal = _skeleton.GetWorldMatrix(node) * rootInverse;
            entries[pair.Key] = EuclideanTransform.FromMatrix(rootLocal);
        }

        return new HumanoidTPose(entries);
    }

    /// <summary>
    /// Snapshots the current skeleton state as the per-bone rest pose, mirroring
    /// <c>UniVRM10.BoneInitialRotation</c>:
    /// <list type="bullet">
    /// <item><see cref="HumanoidBoneRest.InitialLocalPosition"/> / <see cref="HumanoidBoneRest.InitialLocalRotation"/>:
    ///       <c>localPosition</c> / <c>localRotation</c> (parent-relative).</item>
    /// <item><see cref="HumanoidBoneRest.InitialGlobalRotation"/>: <c>Transform.rotation</c> — the <b>world</b>
    ///       rotation (includes the rig root's rotation).</item>
    /// <item><see cref="HumanoidBoneRest.InitialGlobalPosition"/>: root-local position
    ///       (<c>root.worldToLocalMatrix.MultiplyPoint(position)</c>).</item>
    /// </list>
    /// </summary>
    public HumanoidRestPose CaptureRestPose()
    {
        var rootInverse = RootWorldInverse();
        var entries = new List<HumanoidBoneRest>();

        foreach (var pair in OrderedEntries())
        {
            var node = pair.Value;
            if (!IsNodeInRange(node))
            {
                continue;
            }

            var rootLocalPosition = Vector3.Transform(_skeleton.GetWorldPosition(node), rootInverse);
            // BoneInitialRotation.InitialGlobalRotation = transform.rotation (world, not root-local).
            var worldRotation = VrmMath.NormalizeSafe(_skeleton.GetWorldRotation(node));
            entries.Add(new HumanoidBoneRest(
                pair.Key,
                node,
                _skeleton.LocalPosition(node),
                _skeleton.LocalRotation(node),
                worldRotation,
                rootLocalPosition));
        }

        return new HumanoidRestPose(entries);
    }

    /// <summary>Creates the runtime control rig (mirrors <c>Vrm10RuntimeControlRig</c>) driving this skeleton.</summary>
    public HumanoidControlRig CreateControlRig() => new(this);

    private List<KeyValuePair<HumanoidBone, int>> OrderedEntries()
        => _boneToNode.OrderBy(p => (int)p.Key).ToList();

    private HumanoidBone? NearestHumanoidAncestorOfNode(int nodeIndex)
    {
        var parent = _skeleton.Node(nodeIndex).ParentIndex;
        for (var guard = 0; parent >= 0 && parent < _skeleton.Count && guard <= _skeleton.Count; guard++)
        {
            if (_nodeToBone.TryGetValue(parent, out var bone))
            {
                return bone;
            }

            parent = _skeleton.Node(parent).ParentIndex;
        }

        return null;
    }

    private bool IsNodeInRange(int node) => node >= 0 && node < _skeleton.Count;

    private Matrix4x4 RootWorldInverse()
    {
        var rootWorld = _skeleton.GetWorldMatrix(_rootNode);
        return Matrix4x4.Invert(rootWorld, out var inverse) ? inverse : Matrix4x4.Identity;
    }
}

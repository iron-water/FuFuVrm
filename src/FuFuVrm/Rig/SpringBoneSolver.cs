using System.Numerics;
using FuFuVrm.SpringBone;

namespace FuFuVrm;

/// <summary>
/// VRM 1.0 / FastSpringBone-aligned Verlet SpringBone solver supporting VRM 0.x and VRM 1.0 chains,
/// all five collider shapes (Sphere, Capsule, Plane, SphereInside, CapsuleInside), all three angle
/// limits (Cone, Hinge, Spherical), center-node inertia isolation, runtime lossyScale handling,
/// writeback toggle, NaN isolation, and explicit reset on teleports.
/// </summary>
/// <summary>Runtime per-chain SpringBone override (for interactive viewer tuning without mutating VrmDocument).</summary>
public readonly record struct SpringChainOverride(
    bool Enabled,
    float Stiffness,
    float GravityPower,
    float DragForce,
    float HitRadius)
{
    public static SpringChainOverride FromChain(VrmSpringBoneChain chain) =>
        new(true, chain.Stiffness, chain.GravityPower, chain.DragForce, chain.HitRadius);
}

/// <summary>World-space live SpringBone segment snapshot for 3D debug gizmos.</summary>
public readonly record struct SpringLinkDebugSegment(
    int ChainIndex,
    int HeadNode,
    int TailNode,
    Vector3 HeadWorld,
    Vector3 TailWorld,
    float HitRadius);

public sealed class SpringBoneSolver
{
    private readonly List<ChainState> _chains = [];
    private readonly Dictionary<int, SpringChainOverride> _chainOverrides = [];

    private sealed class LinkState
    {
        public int NodeIndex;
        public int TailNodeIndex;
        public required VrmSpringJoint Settings;
        public Vector3 RestLocalBoneAxis;
        public Quaternion RestLocalRotation;
        public float BoneLength;
        public Vector3 CurrentTail;
        public Vector3 PrevTail;
    }

    private sealed class ChainState
    {
        public required VrmSpringBoneChain Spec;
        public required LinkState[] Links;
        public Matrix4x4 LastCenter;
    }

    public SpringBoneSolver(AvatarPose initialPose)
    {
        ArgumentNullException.ThrowIfNull(initialPose);
        Initialize(initialPose);
    }

    public int ChainCount => _chains.Count;

    /// <summary>When true, physics state still advances without writing rotated transforms back to the pose.</summary>
    public bool StopWriteback { get; set; }

    /// <summary>Scales spring forces and lengths with live world lossyScale (matches UniVRM SupportsScalingAtRuntime).</summary>
    public bool SupportsScalingAtRuntime { get; set; } = true;

    public void SetChainOverride(int chainIndex, SpringChainOverride? value)
    {
        if (value is null) _chainOverrides.Remove(chainIndex);
        else _chainOverrides[chainIndex] = value.Value;
    }

    public SpringChainOverride? GetChainOverride(int chainIndex) =>
        _chainOverrides.TryGetValue(chainIndex, out var ov) ? ov : null;

    public void ClearChainOverrides() => _chainOverrides.Clear();

    /// <summary>
    /// Reconstructs internal spring chain buffers from the document and current pose while keeping
    /// active runtime chain overrides (matches UniVRM <c>ReconstructSpringBone</c>).
    /// </summary>
    public void Reconstruct(AvatarPose pose)
    {
        ArgumentNullException.ThrowIfNull(pose);
        Initialize(pose);
        Reset(pose);
    }

    /// <summary>Returns live world-space head→tail segments of all chains for debug visualization.</summary>
    public List<SpringLinkDebugSegment> GetDebugSegments(AvatarPose pose)
    {
        var result = new List<SpringLinkDebugSegment>();
        for (var c = 0; c < _chains.Count; c++)
        {
            var ov = GetChainOverride(c);
            foreach (var link in _chains[c].Links)
            {
                var head = pose.GetNodeWorldPosition(link.NodeIndex);
                var radius = ov?.HitRadius ?? link.Settings.HitRadius;
                result.Add(new SpringLinkDebugSegment(c, link.NodeIndex, link.TailNodeIndex, head, link.CurrentTail, radius));
            }
        }
        return result;
    }

    public void Initialize(AvatarPose pose)
    {
        _chains.Clear();
        pose.EvaluateWorldMatrices();
        var nodes = pose.Document.Nodes;

        foreach (var chain in pose.Document.SpringBoneChains)
        {
            if (chain.JointNodeIndices.Length < 2) continue;
            var links = new List<LinkState>(chain.JointNodeIndices.Length - 1);
            for (var i = 0; i < chain.JointNodeIndices.Length - 1; i++)
            {
                var headNode = chain.JointNodeIndices[i];
                var tailNode = chain.JointNodeIndices[i + 1];
                if (headNode < 0 || headNode >= nodes.Count || tailNode < 0 || tailNode >= nodes.Count)
                    continue;

                var headWorld = pose.GetNodeWorldPosition(headNode);
                var tailWorld = pose.GetNodeWorldPosition(tailNode);
                var length = Vector3.Distance(headWorld, tailWorld);
                if (!float.IsFinite(length) || length < 1e-4f) length = 0.05f;

                var headScale = SupportsScalingAtRuntime
                    ? MathF.Max(0.0001f, VrmMath.MaxAbsComponent(VrmMath.ExtractLossyScale(pose.WorldMatrices[headNode])))
                    : MathF.Max(0.0001f, pose.RootScale);

                Vector3 localAxis;
                if (nodes[tailNode].ParentIndex == headNode)
                {
                    var tailScale = nodes[tailNode].LocalScale;
                    localAxis = VrmMath.SafeNormalize(nodes[tailNode].LocalTranslation * tailScale, -Vector3.UnitY);
                }
                else
                {
                    var headWorldRot = VrmMath.ExtractRotation(pose.WorldMatrices[headNode]);
                    localAxis = VrmMath.SafeNormalize(
                        Vector3.Transform(tailWorld - headWorld, Quaternion.Inverse(headWorldRot)),
                        -Vector3.UnitY);
                }

                links.Add(new LinkState
                {
                    NodeIndex = headNode,
                    TailNodeIndex = tailNode,
                    Settings = i < chain.Joints.Length ? chain.Joints[i] :
                        new(chain.Stiffness, chain.GravityPower, chain.GravityDirection, chain.DragForce, chain.HitRadius),
                    RestLocalBoneAxis = localAxis,
                    RestLocalRotation = nodes[headNode].LocalRotation,
                    BoneLength = length / headScale,
                    CurrentTail = tailWorld,
                    PrevTail = tailWorld
                });
            }

            if (links.Count > 0)
                _chains.Add(new ChainState
                {
                    Spec = chain,
                    Links = links.ToArray(),
                    LastCenter = (uint)chain.CenterNodeIndex < nodes.Count ? pose.WorldMatrices[chain.CenterNodeIndex] : Matrix4x4.Identity
                });
        }
    }

    /// <summary>Snaps all tails back to the current pose with zero velocity (use after teleporting the character).</summary>
    public void Reset(AvatarPose pose)
    {
        ArgumentNullException.ThrowIfNull(pose);
        pose.EvaluateWorldMatrices();
        var nodes = pose.Document.Nodes;
        foreach (var chain in _chains)
        {
            chain.LastCenter = (uint)chain.Spec.CenterNodeIndex < nodes.Count
                ? pose.WorldMatrices[chain.Spec.CenterNodeIndex]
                : Matrix4x4.Identity;
            foreach (var link in chain.Links)
            {
                var tailPos = pose.GetNodeWorldPosition(link.TailNodeIndex);
                if (!VrmMath.IsFinite(tailPos))
                    tailPos = pose.GetNodeWorldPosition(link.NodeIndex) + link.RestLocalBoneAxis * link.BoneLength;
                link.CurrentTail = tailPos;
                link.PrevTail = tailPos;
            }
        }
    }

    public void Step(AvatarPose pose, float deltaSeconds, Vector3 externalWind)
    {
        if (_chains.Count == 0 || !float.IsFinite(deltaSeconds) || deltaSeconds <= 0f) return;
        if (!VrmMath.IsFinite(externalWind)) externalWind = Vector3.Zero;

        // Clamp step duration to keep Verlet integration unconditionally stable across frame stalls.
        var dt = Math.Clamp(deltaSeconds, 1f / 240f, 1f / 15f);
        var nodes = pose.Document.Nodes;
        var colliders = pose.Document.Colliders;

        for (var chainIndex = 0; chainIndex < _chains.Count; chainIndex++)
        {
            var chain = _chains[chainIndex];
            var chainOverride = GetChainOverride(chainIndex);
            if (chainOverride is { Enabled: false }) continue;
            var spec = chain.Spec;
            var centered = (uint)spec.CenterNodeIndex < nodes.Count;
            var delta = Matrix4x4.Identity;
            if (centered)
            {
                var center = pose.WorldMatrices[spec.CenterNodeIndex];
                if (Matrix4x4.Invert(chain.LastCenter, out var inv))
                {
                    delta = inv * center;
                    chain.LastCenter = center;
                }
            }

            foreach (var link in chain.Links)
            {
                if (centered)
                {
                    // Carry both samples in the center's frame so translating a centered chain adds no velocity.
                    var ct = Vector3.Transform(link.CurrentTail, delta);
                    var pt = Vector3.Transform(link.PrevTail, delta);
                    if (VrmMath.IsFinite(ct) && VrmMath.IsFinite(pt))
                    {
                        link.CurrentTail = ct;
                        link.PrevTail = pt;
                    }
                }

                var joint = link.Settings;
                var drag = Math.Clamp(float.IsFinite(chainOverride?.DragForce ?? joint.DragForce) ? (chainOverride?.DragForce ?? joint.DragForce) : 0.4f, 0f, 1f);
                var stiffness = MathF.Max(float.IsFinite(chainOverride?.Stiffness ?? joint.Stiffness) ? (chainOverride?.Stiffness ?? joint.Stiffness) : 0f, 0f);
                var gravityPower = float.IsFinite(chainOverride?.GravityPower ?? joint.GravityPower) ? (chainOverride?.GravityPower ?? joint.GravityPower) : 0f;
                var gravityDir = VrmMath.IsFinite(joint.GravityDirection) ? joint.GravityDirection : -Vector3.UnitY;
                var hitRadius = MathF.Max(float.IsFinite(chainOverride?.HitRadius ?? joint.HitRadius) ? (chainOverride?.HitRadius ?? joint.HitRadius) : 0f, 0f);

                var parentIdx = nodes[link.NodeIndex].ParentIndex;
                var parentWorld = parentIdx >= 0 ? pose.WorldMatrices[parentIdx] : pose.RootTransform;
                var headWorld = VrmMath.ExtractTranslation(pose.WorldMatrices[link.NodeIndex]);
                var parentWorldRot = VrmMath.ExtractRotation(parentWorld);
                var scale = SupportsScalingAtRuntime
                    ? MathF.Max(0.0001f, VrmMath.MaxAbsComponent(VrmMath.ExtractLossyScale(pose.WorldMatrices[link.NodeIndex])))
                    : MathF.Max(0.0001f, pose.RootScale);
                var length = link.BoneLength * scale;

                if (!VrmMath.IsFinite(headWorld)) continue;
                var authoredWorldRot = VrmMath.SafeNormalize(parentWorldRot * link.RestLocalRotation);
                var restWorldDir = VrmMath.SafeNormalize(
                    Vector3.Transform(link.RestLocalBoneAxis, authoredWorldRot),
                    -Vector3.UnitY);

                // Self-heal poisoned tail samples rather than propagating NaN permanently.
                if (!VrmMath.IsFinite(link.CurrentTail) || !VrmMath.IsFinite(link.PrevTail))
                {
                    var resetTail = headWorld + restWorldDir * length;
                    link.CurrentTail = resetTail;
                    link.PrevTail = resetTail;
                }

                // VRM 1.0 / FastSpringBone Verlet step:
                // next = current + (current - prev) * (1 - drag)
                //        + authoredAxisWorld * (stiffness * dt * scale)
                //        + (gravityDir * gravityPower + externalForce) * dt * scale
                var inertia = (link.CurrentTail - link.PrevTail) * (1f - drag);
                var stiffnessDisp = restWorldDir * (stiffness * dt * scale);
                var forceDisp = (gravityDir * gravityPower + externalWind) * (dt * scale);
                var nextTail = link.CurrentTail + inertia + stiffnessDisp + forceDisp;

                // Enforce rigid bone length + optional angle limit.
                var limit = joint.AngleLimit;
                nextTail = headWorld + VrmMath.SafeNormalize(nextTail - headWorld, restWorldDir) * length;
                nextTail = ApplyAngleLimit(in limit, authoredWorldRot, link.RestLocalBoneAxis, headWorld, length, nextTail);

                // Resolve all 5 collider types using shared SpringBoneCollisionMath, then re-clamp angle limit.
                if (spec.ColliderIndices.Length > 0 && colliders.Count > 0)
                {
                    foreach (var colIdx in spec.ColliderIndices)
                    {
                        if ((uint)colIdx >= (uint)colliders.Count) continue;
                        var col = colliders[colIdx];
                        if ((uint)col.NodeIndex >= (uint)pose.WorldMatrices.Length) continue;
                        var colWorld = pose.WorldMatrices[col.NodeIndex];
                        var colScale = SupportsScalingAtRuntime
                            ? VrmMath.MaxAbsComponent(VrmMath.ExtractLossyScale(colWorld))
                            : pose.RootScale;
                        var p0 = Vector3.Transform(col.Offset, colWorld);
                        if (!VrmMath.IsFinite(p0)) continue;

                        Vector3 resolved;
                        var collided = false;
                        switch (col.Shape)
                        {
                            case VrmColliderShape.Capsule:
                                var p1 = Vector3.Transform(col.Tail, colWorld);
                                if (VrmMath.IsFinite(p1))
                                    collided = SpringBoneCollisionMath.TryResolveCapsuleOutside(
                                        headWorld, length, hitRadius * scale, col.Radius, colScale, p0, p1, nextTail, out resolved);
                                else resolved = default;
                                break;
                            case VrmColliderShape.Plane:
                                var normal = Vector3.TransformNormal(col.Tail, colWorld);
                                collided = SpringBoneCollisionMath.TryResolvePlane(
                                    p0, normal, hitRadius * scale, nextTail, out resolved);
                                break;
                            case VrmColliderShape.SphereInside:
                                collided = SpringBoneCollisionMath.TryResolveSphereInside(
                                    p0, hitRadius * scale, col.Radius * colScale, nextTail, out resolved);
                                break;
                            case VrmColliderShape.CapsuleInside:
                                var p1In = Vector3.Transform(col.Tail, colWorld);
                                if (VrmMath.IsFinite(p1In))
                                    collided = SpringBoneCollisionMath.TryResolveCapsuleInside(
                                        p0, p1In, hitRadius * scale, col.Radius * colScale, nextTail, out resolved);
                                else resolved = default;
                                break;
                            default:
                                collided = SpringBoneCollisionMath.TryResolveSphereOutside(
                                    headWorld, length, hitRadius * scale, col.Radius, colScale, p0, nextTail, out resolved);
                                break;
                        }

                        if (collided && VrmMath.IsFinite(resolved))
                        {
                            nextTail = headWorld + VrmMath.SafeNormalize(resolved - headWorld, restWorldDir) * length;
                            nextTail = ApplyAngleLimit(in limit, authoredWorldRot, link.RestLocalBoneAxis, headWorld, length, nextTail);
                        }
                    }
                }

                if (!VrmMath.IsFinite(nextTail)) continue;
                link.PrevTail = link.CurrentTail;
                link.CurrentTail = nextTail;

                if (StopWriteback) continue;

                var authoredAxisWorld = Vector3.Transform(link.RestLocalBoneAxis, authoredWorldRot);
                var worldDelta = VrmMath.FromToRotation(authoredAxisWorld, nextTail - headWorld);
                var worldRotation = VrmMath.SafeNormalize(worldDelta * authoredWorldRot);
                pose.LocalRotations[link.NodeIndex] = VrmMath.SafeNormalize(Quaternion.Inverse(parentWorldRot) * worldRotation);

                // Propagate immediately to child nodes so subsequent links start from exact headWorld.
                pose.EvaluateSubtreeWorldMatrices(link.NodeIndex);
            }
        }
    }

    private static Vector3 ApplyAngleLimit(
        in AngleLimitSettings limit,
        Quaternion authoredWorldRot,
        Vector3 boneAxis,
        Vector3 headWorld,
        float length,
        Vector3 nextTail)
    {
        if (limit.Kind == AngleLimitKind.None) return nextTail;
        var offset = limit.Offset.LengthSquared() > 1e-12f ? limit.Offset : Quaternion.Identity;
        var limitSpace = authoredWorldRot * (VrmMath.GetAxisRotation(boneAxis) * offset);
        var localDir = Vector3.Transform(
            VrmMath.SafeNormalize(nextTail - headWorld, Vector3.UnitY),
            Quaternion.Inverse(limitSpace));
        localDir = AngleLimitMath.Apply(limit, localDir);
        return headWorld + Vector3.Transform(localDir, limitSpace) * length;
    }
}

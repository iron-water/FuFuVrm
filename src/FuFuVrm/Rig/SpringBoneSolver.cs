using System.Numerics;

namespace FuFuVrm;

/// <summary>
/// Verlet SpringBone solver supporting VRM 0.x and VRM 1.0 spring chains, sphere/capsule colliders,
/// stiffness, gravity, drag, and dynamic wind forces.
/// </summary>
public sealed class SpringBoneSolver
{
    private readonly List<ChainState> _chains = [];

    private sealed class LinkState
    {
        public int NodeIndex;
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
                if (length < 1e-4f) length = 0.05f;

                var localAxis = nodes[tailNode].ParentIndex == headNode
                    ? VrmMath.SafeNormalize(nodes[tailNode].LocalTranslation, -Vector3.UnitY)
                    : -Vector3.UnitY;

                links.Add(new LinkState
                {
                    NodeIndex = headNode,
                    Settings = i < chain.Joints.Length ? chain.Joints[i] :
                        new(chain.Stiffness, chain.GravityPower, chain.GravityDirection, chain.DragForce, chain.HitRadius),
                    RestLocalBoneAxis = localAxis,
                    RestLocalRotation = nodes[headNode].LocalRotation,
                    BoneLength = length / MathF.Max(0.0001f, pose.RootScale),
                    CurrentTail = tailWorld,
                    PrevTail = tailWorld
                });
            }

            if (links.Count > 0)
                _chains.Add(new ChainState
                {
                    Spec = chain, Links = links.ToArray(),
                    LastCenter = (uint)chain.CenterNodeIndex < nodes.Count ? pose.WorldMatrices[chain.CenterNodeIndex] : Matrix4x4.Identity
                });
        }
    }

    public void Step(AvatarPose pose, float deltaSeconds, Vector3 externalWind)
    {
        if (_chains.Count == 0 || !float.IsFinite(deltaSeconds) || deltaSeconds <= 0f) return;
        if (!VrmMath.IsFinite(externalWind)) externalWind = Vector3.Zero;

        // Clamp step duration to keep Verlet integration unconditionally stable across frame stalls.
        var dt = Math.Clamp(deltaSeconds, 1f / 240f, 1f / 20f);
        var nodes = pose.Document.Nodes;
        var colliders = pose.Document.Colliders;

        foreach (var chain in _chains)
        {
            var spec = chain.Spec;
            var centered = (uint)spec.CenterNodeIndex < nodes.Count;
            var delta = Matrix4x4.Identity;
            if (centered)
            {
                var center = pose.WorldMatrices[spec.CenterNodeIndex];
                if (Matrix4x4.Invert(chain.LastCenter, out var inv)) delta = inv * center;
                chain.LastCenter = center;
            }

            foreach (var link in chain.Links)
            {
                if (centered)
                {
                    // Carry both samples in the center's frame, so translating a centered chain adds no velocity.
                    link.CurrentTail = Vector3.Transform(link.CurrentTail, delta);
                    link.PrevTail = Vector3.Transform(link.PrevTail, delta);
                }
                var joint = link.Settings;
                var drag = Math.Clamp(joint.DragForce, 0f, 1f);
                var stiffness = MathF.Max(joint.Stiffness, 0f);
                var gravityAccel = joint.GravityDirection * (joint.GravityPower * 9.8f) + externalWind;
                var length = link.BoneLength * pose.RootScale;
                var parentIdx = nodes[link.NodeIndex].ParentIndex;
                var parentWorld = parentIdx >= 0 ? pose.WorldMatrices[parentIdx] : pose.RootTransform;
                var headWorld = VrmMath.ExtractTranslation(pose.WorldMatrices[link.NodeIndex]);
                var parentWorldRot = VrmMath.ExtractRotation(parentWorld);

                var restWorldRot = VrmMath.SafeNormalize(parentWorldRot * link.RestLocalRotation);
                var restWorldDir = VrmMath.SafeNormalize(
                    Vector3.Transform(link.RestLocalBoneAxis, restWorldRot),
                    -Vector3.UnitY);

                // Verlet integration: inertia + stiffness pull toward rest pose + gravity/wind.
                var inertia = (link.CurrentTail - link.PrevTail) * (1f - drag);
                var stiffnessDisp = restWorldDir * (stiffness * dt * length * 2.5f);
                var forceDisp = gravityAccel * (dt * dt);

                var nextTail = link.CurrentTail + inertia + stiffnessDisp + forceDisp;

                // Enforce rigid bone length constraint.
                nextTail = headWorld + VrmMath.SafeNormalize(nextTail - headWorld, restWorldDir) * length;

                // Resolve sphere & capsule colliders.
                if (spec.ColliderIndices.Length > 0 && colliders.Count > 0)
                {
                    foreach (var colIdx in spec.ColliderIndices)
                    {
                        if (colIdx < 0 || colIdx >= colliders.Count) continue;
                        var col = colliders[colIdx];
                        if (col.NodeIndex < 0 || col.NodeIndex >= pose.WorldMatrices.Length) continue;
                        var colWorld = pose.WorldMatrices[col.NodeIndex];
                        var p0 = Vector3.Transform(col.Offset, colWorld);
                        var minDist = (col.Radius + joint.HitRadius) * pose.RootScale;

                        if (col.Shape == VrmColliderShape.Capsule)
                        {
                            var p1 = Vector3.Transform(col.Tail, colWorld);
                            var closest = ClosestPointOnSegment(nextTail, p0, p1);
                            var diff = nextTail - closest;
                            var dist = diff.Length();
                            if (dist < minDist)
                            {
                                var normal = dist > 1e-5f ? diff / dist : Vector3.UnitX;
                                nextTail = closest + normal * minDist;
                                nextTail = headWorld + VrmMath.SafeNormalize(nextTail - headWorld, restWorldDir) * length;
                            }
                        }
                        else
                        {
                            var diff = nextTail - p0;
                            var dist = diff.Length();
                            if (dist < minDist)
                            {
                                var normal = dist > 1e-5f ? diff / dist : Vector3.UnitX;
                                nextTail = p0 + normal * minDist;
                                nextTail = headWorld + VrmMath.SafeNormalize(nextTail - headWorld, restWorldDir) * length;
                            }
                        }
                    }
                }

                link.PrevTail = link.CurrentTail;
                link.CurrentTail = nextTail;

                // Convert world tail direction into node local rotation.
                var desiredWorldDir = VrmMath.SafeNormalize(nextTail - headWorld, restWorldDir);
                var invParentRot = Quaternion.Inverse(parentWorldRot);
                var desiredLocalDir = VrmMath.SafeNormalize(Vector3.Transform(desiredWorldDir, invParentRot), link.RestLocalBoneAxis);
                var restInParentDir = VrmMath.SafeNormalize(Vector3.Transform(link.RestLocalBoneAxis, link.RestLocalRotation), link.RestLocalBoneAxis);
                var correction = VrmMath.FromToRotation(restInParentDir, desiredLocalDir);
                pose.LocalRotations[link.NodeIndex] = VrmMath.SafeNormalize(correction * link.RestLocalRotation);

                // Propagate immediately to child node so subsequent links start from exact headWorld.
                pose.EvaluateSubtreeWorldMatrices(link.NodeIndex);
            }
        }
    }

    private static Vector3 ClosestPointOnSegment(Vector3 p, Vector3 a, Vector3 b)
    {
        var ab = b - a;
        var denom = ab.LengthSquared();
        if (denom < 1e-8f) return a;
        var t = Math.Clamp(Vector3.Dot(p - a, ab) / denom, 0f, 1f);
        return a + ab * t;
    }
}

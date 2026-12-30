using System.Numerics;

using FuFuVrm;

namespace FuFuVrm.SpringBone;

/// <summary>
/// Clean-room VRM 1.0 style fast spring bone stepper (single-threaded reference implementation).
///
/// Semantics reproduced from the observed behaviour of UniVRM's FastSpringBone job:
///   next = current + (current - previous) * (1 - drag)
///          + (parentRotation * restLocalRotation * boneAxis) * stiffness * dt * scale
///          + (gravityDir * gravityPower + model.ExternalForce) * dt * scale
///   next = head + normalize(next - head) * length
///   next = angle-limit(next)
///   for each collider: next = collide(next); if collided -> angle-limit(next)
///   write back: head.localRotation = inverse(parentRotation) * FromToRotation(authoredAxisWorld, next - head) * authoredAxisWorld
/// </summary>
public sealed class SpringBoneSimulator
{
    private sealed class BoundChain
    {
        public required BoundJoint[] Joints;
        public required SpringCollider[] Colliders;
    }

    private struct BoundJoint
    {
        public int HeadNode;
        public int ParentNode;
        public int TailNode;
        public float Length;
        public Quaternion RestLocalRotation;
        public Vector3 BoneAxis;
        public SpringJointSettings Settings;
        public Vector3 PrevTail;
        public Vector3 CurrentTail;
    }

    private readonly Skeleton _skeleton;
    private readonly ModelLevelSettings _modelLevel;
    private readonly int _centerNodeIndex;
    private readonly BoundChain[] _chains;

    public SpringBoneSimulator(
        Skeleton skeleton,
        IEnumerable<SpringChain> chains,
        ModelLevelSettings modelLevel = default,
        int centerNodeIndex = -1)
    {
        ArgumentNullException.ThrowIfNull(skeleton);
        ArgumentNullException.ThrowIfNull(chains);

        _skeleton = skeleton;
        _modelLevel = modelLevel;
        _centerNodeIndex = centerNodeIndex;
        _skeleton.UpdateWorld();

        var centerMatrix = GetCenterMatrix();
        var centerInverse = GetCenterInverse();
        var bound = new List<BoundChain>();
        foreach (var chain in chains)
        {
            bound.Add(Bind(chain, centerMatrix, centerInverse));
        }

        _chains = bound.ToArray();
    }

    public int ChainCount => _chains.Length;

    public int JointCount(int chainIndex) => _chains[chainIndex].Joints.Length;

    /// <summary>Current tail position of a joint, in world space.</summary>
    public Vector3 GetCurrentTailWorld(int chainIndex, int jointIndex)
    {
        ref var joint = ref _chains[chainIndex].Joints[jointIndex];
        return ToWorld(joint.CurrentTail, _centerNodeIndex >= 0, GetCenterMatrix());
    }

    /// <summary>Previous tail position of a joint, in world space.</summary>
    public Vector3 GetPrevTailWorld(int chainIndex, int jointIndex)
    {
        ref var joint = ref _chains[chainIndex].Joints[jointIndex];
        return ToWorld(joint.PrevTail, _centerNodeIndex >= 0, GetCenterMatrix());
    }

    public void SetJointSettings(int chainIndex, int jointIndex, SpringJointSettings settings) =>
        _chains[chainIndex].Joints[jointIndex].Settings = settings;

    public void Step(float deltaTime)
    {
        _skeleton.UpdateWorld();

        var hasCenter = _centerNodeIndex >= 0;
        var centerMatrix = hasCenter ? _skeleton.GetWorldMatrix(_centerNodeIndex) : Matrix4x4.Identity;
        var centerInverse = Matrix4x4.Identity;
        if (hasCenter && !Matrix4x4.Invert(centerMatrix, out centerInverse))
        {
            centerInverse = Matrix4x4.Identity;
        }

        foreach (var chain in _chains)
        {
            var joints = chain.Joints;
            for (var j = 0; j < joints.Length; j++)
            {
                ref var joint = ref joints[j];

                var headPosition = _skeleton.GetWorldPosition(joint.HeadNode);
                var parentRotation = joint.ParentNode >= 0
                    ? _skeleton.GetWorldRotation(joint.ParentNode)
                    : Quaternion.Identity;
                var scale = _modelLevel.SupportsScalingAtRuntime
                    ? VrmMath.MaxAbsComponent(_skeleton.GetLossyScale(joint.HeadNode))
                    : 1f;

                var currentWorld = ToWorld(joint.CurrentTail, hasCenter, centerMatrix);
                var previousWorld = ToWorld(joint.PrevTail, hasCenter, centerMatrix);

                var acceleration = (joint.Settings.GravityDir * joint.Settings.GravityPower + _modelLevel.ExternalForce) * deltaTime;
                var authoredAxisWorld = VrmMath.Rotate(parentRotation * joint.RestLocalRotation, joint.BoneAxis);

                var nextTail =
                    currentWorld
                    + (currentWorld - previousWorld) * (1f - joint.Settings.DragForce)
                    + authoredAxisWorld * (joint.Settings.StiffnessForce * deltaTime * scale)
                    + acceleration * scale;

                nextTail = headPosition + VrmMath.NormalizeSafe(nextTail - headPosition) * joint.Length;
                nextTail = ApplyAngleLimit(in joint, parentRotation, headPosition, nextTail);

                foreach (var collider in chain.Colliders)
                {
                    if (TryCollide(in joint, collider, headPosition, nextTail, out var resolved))
                    {
                        nextTail = ApplyAngleLimit(in joint, parentRotation, headPosition, resolved);
                    }
                }

                joint.PrevTail = joint.CurrentTail;
                joint.CurrentTail = ToLocal(nextTail, hasCenter, centerInverse);

                ApplyRotationWriteBack(in joint, parentRotation, headPosition, nextTail);
            }
        }
    }

    private void ApplyRotationWriteBack(in BoundJoint joint, Quaternion parentRotation, Vector3 headPosition, Vector3 nextTail)
    {
        if (_modelLevel.StopSpringBoneWriteback)
        {
            return;
        }

        var authoredWorldRotation = VrmMath.NormalizeSafe(parentRotation * joint.RestLocalRotation);
        var authoredAxisWorld = VrmMath.Rotate(authoredWorldRotation, joint.BoneAxis);
        var delta = VrmMath.FromToRotation(authoredAxisWorld, nextTail - headPosition);
        var worldRotation = delta * authoredWorldRotation;
        var localRotation = VrmMath.NormalizeSafe(Quaternion.Inverse(parentRotation) * worldRotation);

        _skeleton.SetLocalRotation(joint.HeadNode, localRotation);
        _skeleton.UpdateWorld();
    }

    private Vector3 ApplyAngleLimit(in BoundJoint joint, Quaternion parentRotation, Vector3 headPosition, Vector3 nextTail)
    {
        var limit = joint.Settings.AngleLimit;
        if (limit.Kind == AngleLimitKind.None)
        {
            return nextTail;
        }

        // A default-initialized struct has a zero quaternion; treat that as "no offset".
        var offset = limit.Offset.LengthSquared() > 1e-12f ? limit.Offset : Quaternion.Identity;
        var limitSpace = parentRotation
            * joint.RestLocalRotation
            * (VrmMath.GetAxisRotation(joint.BoneAxis) * offset);
        var localDirection = VrmMath.Rotate(
            Quaternion.Inverse(limitSpace),
            VrmMath.NormalizeSafe(nextTail - headPosition));
        localDirection = AngleLimitMath.Apply(limit, localDirection);
        return headPosition + VrmMath.Rotate(limitSpace, localDirection) * joint.Length;
    }

    private bool TryCollide(in BoundJoint joint, SpringCollider collider, Vector3 headPosition, Vector3 nextTail, out Vector3 resolved)
    {
        var colliderMatrix = _skeleton.GetWorldMatrix(collider.NodeIndex);
        var colliderScale = VrmMath.MaxAbsComponent(_skeleton.GetLossyScale(collider.NodeIndex));
        var colliderCenter = Vector3.Transform(collider.Offset, colliderMatrix);

        switch (collider.Kind)
        {
            case SpringColliderKind.Sphere:
                return SpringBoneCollisionMath.TryResolveSphereOutside(
                    headPosition, joint.Length, joint.Settings.Radius, collider.Radius, colliderScale,
                    colliderCenter, nextTail, out resolved);

            case SpringColliderKind.Capsule:
            {
                var capsuleEnd = Vector3.Transform(collider.TailOrNormal, colliderMatrix);
                return SpringBoneCollisionMath.TryResolveCapsuleOutside(
                    headPosition, joint.Length, joint.Settings.Radius, collider.Radius, colliderScale,
                    colliderCenter, capsuleEnd, nextTail, out resolved);
            }

            case SpringColliderKind.Plane:
            {
                var normal = Vector3.TransformNormal(collider.TailOrNormal, colliderMatrix);
                return SpringBoneCollisionMath.TryResolvePlane(
                    colliderCenter, normal, joint.Settings.Radius, nextTail, out resolved);
            }

            case SpringColliderKind.SphereInside:
                return SpringBoneCollisionMath.TryResolveSphereInside(
                    colliderCenter, joint.Settings.Radius, collider.Radius, nextTail, out resolved);

            case SpringColliderKind.CapsuleInside:
            {
                var capsuleEnd = Vector3.Transform(collider.TailOrNormal, colliderMatrix);
                return SpringBoneCollisionMath.TryResolveCapsuleInside(
                    colliderCenter, capsuleEnd, joint.Settings.Radius, collider.Radius, nextTail, out resolved);
            }

            default:
                throw new ArgumentOutOfRangeException(nameof(collider.Kind), collider.Kind, "Unknown collider kind.");
        }
    }

    private BoundChain Bind(SpringChain chain, in Matrix4x4 centerMatrix, in Matrix4x4 centerInverse)
    {
        if (chain.Nodes.Length < 2)
        {
            throw new ArgumentException("A spring chain needs at least 2 nodes.", nameof(chain));
        }

        if (chain.Joints.Length != chain.Nodes.Length - 1)
        {
            throw new ArgumentException("Joint settings length must equal Nodes.Length - 1.", nameof(chain));
        }

        var hasCenter = _centerNodeIndex >= 0;
        var joints = new BoundJoint[chain.Joints.Length];
        for (var j = 0; j < joints.Length; j++)
        {
            var headNode = chain.Nodes[j];
            var tailNode = chain.Nodes[j + 1];
            if ((uint)headNode >= (uint)_skeleton.Count || (uint)tailNode >= (uint)_skeleton.Count)
            {
                throw new ArgumentOutOfRangeException(nameof(chain), "Chain node index is out of range.");
            }

            var tailLocalPosition = _skeleton.Node(tailNode).LocalPosition;
            var tailLossyScale = _skeleton.GetLossyScale(tailNode);
            var scaledLocalChild = new Vector3(
                tailLocalPosition.X * tailLossyScale.X,
                tailLocalPosition.Y * tailLossyScale.Y,
                tailLocalPosition.Z * tailLossyScale.Z);

            var tailWorld = _skeleton.GetWorldPosition(tailNode);
            var initialTail = ToLocal(tailWorld, hasCenter, centerInverse);

            joints[j] = new BoundJoint
            {
                HeadNode = headNode,
                ParentNode = _skeleton.Node(headNode).ParentIndex,
                TailNode = tailNode,
                Length = scaledLocalChild.Length(),
                RestLocalRotation = _skeleton.Node(headNode).LocalRotation,
                BoneAxis = VrmMath.NormalizeSafe(scaledLocalChild),
                Settings = chain.Joints[j],
                PrevTail = initialTail,
                CurrentTail = initialTail,
            };
        }

        return new BoundChain
        {
            Joints = joints,
            Colliders = chain.Colliders.ToArray(),
        };
    }

    private Matrix4x4 GetCenterMatrix()
    {
        _skeleton.UpdateWorld();
        return _centerNodeIndex >= 0 ? _skeleton.GetWorldMatrix(_centerNodeIndex) : Matrix4x4.Identity;
    }

    private Matrix4x4 GetCenterInverse()
    {
        if (_centerNodeIndex < 0)
        {
            return Matrix4x4.Identity;
        }

        return Matrix4x4.Invert(GetCenterMatrix(), out var inverse) ? inverse : Matrix4x4.Identity;
    }

    private static Vector3 ToWorld(Vector3 value, bool hasCenter, in Matrix4x4 centerMatrix) =>
        hasCenter ? Vector3.Transform(value, centerMatrix) : value;

    private static Vector3 ToLocal(Vector3 value, bool hasCenter, in Matrix4x4 centerInverse) =>
        hasCenter ? Vector3.Transform(value, centerInverse) : value;
}

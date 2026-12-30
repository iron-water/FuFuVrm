using System.Numerics;

using FuFuVrm;

namespace FuFuVrm.SpringBone;

public enum AngleLimitKind
{
    None = 0,
    Cone = 1,
    Hinge = 2,
    Spherical = 3,
}

/// <summary>Per-joint angle limits, expressed in the joint's local "limit space".</summary>
public struct AngleLimitSettings
{
    public AngleLimitKind Kind;
    /// <summary>Cone: half angle. Hinge: half angle. Spherical: pitch half angle.</summary>
    public float Limit1;
    /// <summary>Spherical: yaw half angle.</summary>
    public float Limit2;
    public Quaternion Offset;
}

/// <summary>Per-joint spring parameters (the "mutable" joint data).</summary>
public struct SpringJointSettings
{
    public float StiffnessForce;
    public float GravityPower;
    public Vector3 GravityDir;
    /// <summary>0 = no damping of the Verlet inertia, 1 = full damping.</summary>
    public float DragForce;
    /// <summary>Joint hit radius used by collision tests.</summary>
    public float Radius;
    public AngleLimitSettings AngleLimit;
}

public enum SpringColliderKind
{
    Sphere = 0,
    Capsule = 1,
    Plane = 2,
    SphereInside = 3,
    CapsuleInside = 4,
}

/// <summary>A collider attached to one skeleton node (offset / radius / tail-or-normal in node-local space).</summary>
public sealed class SpringCollider
{
    public required int NodeIndex { get; init; }
    public SpringColliderKind Kind { get; init; }
    public Vector3 Offset { get; init; }
    public float Radius { get; init; }
    /// <summary>Capsule: local end point. Plane: local normal.</summary>
    public Vector3 TailOrNormal { get; init; }
}

/// <summary>
/// One spring: a chain of nodes (N joints = N-1 links; the last node is the chain's tail node)
/// plus the colliders this spring reacts to.
/// </summary>
public sealed class SpringChain
{
    /// <summary>Joint node indices followed by the tail node. Nodes[j] is the head of joint j.</summary>
    public required int[] Nodes { get; init; }

    /// <summary>Joint settings; length must equal Nodes.Length - 1.</summary>
    public required SpringJointSettings[] Joints { get; init; }

    public List<SpringCollider> Colliders { get; } = new();
}

/// <summary>Per-model spring settings (external force / scale / write-back switch).</summary>
public struct ModelLevelSettings
{
    public Vector3 ExternalForce;
    public bool SupportsScalingAtRuntime;
    public bool StopSpringBoneWriteback;
}

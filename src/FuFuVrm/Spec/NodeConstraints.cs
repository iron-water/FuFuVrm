using System.Numerics;

using FuFuVrm;
using FuFuVrm.SpringBone;

namespace FuFuVrm.Spec;

public enum NodeConstraintKind
{
    Rotation,
    Roll,
    Aim,
}

public enum AimAxis
{
    PositiveX,
    NegativeX,
    PositiveY,
    NegativeY,
    PositiveZ,
    NegativeZ,
}

public enum RollAxis
{
    X,
    Y,
    Z,
}

/// <summary>Snapshot of a node transform (mirrors the fields UniVRM stores per Transform).</summary>
public readonly record struct TransformState(
    Vector3 Position,
    Vector3 LocalPosition,
    Quaternion Rotation,
    Quaternion LocalRotation,
    Vector3 LocalScale)
{
    public static TransformState Capture(Skeleton skeleton, int nodeIndex)
    {
        skeleton.UpdateWorld();
        return new TransformState(
            skeleton.GetWorldPosition(nodeIndex),
            skeleton.Node(nodeIndex).LocalPosition,
            skeleton.GetWorldRotation(nodeIndex),
            skeleton.Node(nodeIndex).LocalRotation,
            skeleton.Node(nodeIndex).LocalScale);
    }
}

/// <summary>VRMC_node_constraint description: rotation / roll / aim.</summary>
public sealed class NodeConstraint
{
    public required NodeConstraintKind Kind { get; init; }
    public required int TargetNode { get; init; }
    public required int SourceNode { get; init; }
    public float Weight { get; init; } = 1f;
    public AimAxis AimAxis { get; init; } = AimAxis.PositiveZ;
    public RollAxis RollAxis { get; init; } = RollAxis.X;
}

/// <summary>
/// Pure-data implementation of VRM 1.0 node constraints.
/// Constraint maths read the <b>initial pose</b> (rest snapshots) for the local rotations while
/// source / target positions and the target's parent rotation come from the live skeleton,
/// which is also what UniVRM's runtime does.
/// </summary>
public static class NodeConstraintSolver
{
    public static void Apply(Skeleton skeleton, IReadOnlyList<TransformState> initialPose, NodeConstraint constraint)
    {
        ArgumentNullException.ThrowIfNull(skeleton);
        ArgumentNullException.ThrowIfNull(initialPose);
        ArgumentNullException.ThrowIfNull(constraint);

        var target = initialPose[constraint.TargetNode];
        var source = initialPose[constraint.SourceNode];

        switch (constraint.Kind)
        {
            case NodeConstraintKind.Rotation:
                ApplyRotation(skeleton, constraint, target, source);
                break;
            case NodeConstraintKind.Roll:
                ApplyRoll(skeleton, constraint, target, source);
                break;
            case NodeConstraintKind.Aim:
                ApplyAim(skeleton, constraint, target, source);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(constraint.Kind), constraint.Kind, null);
        }
    }

    private static void ApplyRotation(Skeleton skeleton, NodeConstraint constraint, in TransformState target, in TransformState source)
    {
        var sourceLocal = skeleton.LocalRotation(constraint.SourceNode);
        var delta = Quaternion.Inverse(source.LocalRotation) * sourceLocal;
        var newLocal = VrmMath.SlerpUnclamped(target.LocalRotation, target.LocalRotation * delta, constraint.Weight);
        skeleton.SetLocalRotation(constraint.TargetNode, newLocal);
    }

    private static void ApplyRoll(Skeleton skeleton, NodeConstraint constraint, in TransformState target, in TransformState source)
    {
        var sourceLocal = skeleton.LocalRotation(constraint.SourceNode);
        var rotationDelta = Quaternion.Inverse(source.LocalRotation) * sourceLocal;
        var inSourceSpace = source.LocalRotation * rotationDelta * Quaternion.Inverse(source.LocalRotation);
        var inTargetSpace = Quaternion.Inverse(target.LocalRotation) * inSourceSpace * target.LocalRotation;
        var rollVector = constraint.RollAxis switch
        {
            RollAxis.X => Vector3.UnitX,
            RollAxis.Y => Vector3.UnitY,
            RollAxis.Z => Vector3.UnitZ,
            _ => throw new ArgumentOutOfRangeException(nameof(constraint.RollAxis), constraint.RollAxis, null),
        };
        var rotatedRoll = VrmMath.Rotate(inTargetSpace, rollVector);
        var twist = VrmMath.FromToRotation(rollVector, rotatedRoll);
        var desired = target.LocalRotation * Quaternion.Inverse(twist) * inTargetSpace;
        var newLocal = VrmMath.SlerpUnclamped(target.LocalRotation, desired, constraint.Weight);
        skeleton.SetLocalRotation(constraint.TargetNode, newLocal);
    }

    private static void ApplyAim(Skeleton skeleton, NodeConstraint constraint, in TransformState target, in TransformState source)
    {
        var parentIndex = skeleton.Node(constraint.TargetNode).ParentIndex;
        var parentRotation = parentIndex >= 0 ? skeleton.GetWorldRotation(parentIndex) : Quaternion.Identity;
        var axis = constraint.AimAxis switch
        {
            AimAxis.PositiveX => Vector3.UnitX,
            AimAxis.NegativeX => -Vector3.UnitX,
            AimAxis.PositiveY => Vector3.UnitY,
            AimAxis.NegativeY => -Vector3.UnitY,
            AimAxis.PositiveZ => Vector3.UnitZ,
            AimAxis.NegativeZ => -Vector3.UnitZ,
            _ => throw new ArgumentOutOfRangeException(nameof(constraint.AimAxis), constraint.AimAxis, null),
        };

        var currentAxisWorld = VrmMath.Rotate(parentRotation * target.LocalRotation, axis);
        var sourcePosition = skeleton.GetWorldPosition(constraint.SourceNode);
        var targetPosition = skeleton.GetWorldPosition(constraint.TargetNode);
        var direction = VrmMath.NormalizeSafe(sourcePosition - targetPosition);
        var rotation = VrmMath.FromToRotation(currentAxisWorld, direction);
        var desiredLocal = Quaternion.Inverse(parentRotation) * rotation * parentRotation * target.LocalRotation;
        var newLocal = VrmMath.SlerpUnclamped(target.LocalRotation, desiredLocal, constraint.Weight);
        skeleton.SetLocalRotation(constraint.TargetNode, newLocal);
    }
}

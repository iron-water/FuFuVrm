using System.Numerics;

namespace FuFuVrm;

/// <summary>VRMC_node_constraint-1.0 constraint kind.</summary>
public enum VrmNodeConstraintKind
{
    Rotation = 0,
    Roll = 1,
    Aim = 2
}

public enum VrmRollAxis
{
    X = 0,
    Y = 1,
    Z = 2
}

public enum VrmAimAxis
{
    PositiveX = 0,
    NegativeX = 1,
    PositiveY = 2,
    NegativeY = 3,
    PositiveZ = 4,
    NegativeZ = 5
}

/// <summary>
/// One VRMC_node_constraint entry. Source and target are node indices of the document that declares
/// <see cref="VrmDocument.NodeConstraints"/>; the math mirrors the VRM 1.0 / UniVRM semantics
/// (rest local rotations for the initial pose, live source local rotation, live world positions).
/// </summary>
public sealed class VrmNodeConstraint
{
    public VrmNodeConstraintKind Kind { get; init; }
    public int SourceNodeIndex { get; init; } = -1;
    public int TargetNodeIndex { get; init; } = -1;
    public float Weight { get; init; } = 1f;
    public VrmRollAxis RollAxis { get; init; } = VrmRollAxis.X;
    public VrmAimAxis AimAxis { get; init; } = VrmAimAxis.PositiveZ;
}

/// <summary>
/// Applies VRMC_node_constraint rotation / roll / aim entries to an <see cref="AvatarPose"/>.
/// <para>
/// "Initial pose" means the rest local rotation stored on the document node, matching UniVRM's
/// runtime where constraint deltas are measured against the model's rest transforms. Source/target
/// world positions and the target parent world rotation come from the live pose.
/// </para>
/// </summary>
public static class NodeConstraintSolver
{
    /// <summary>
    /// Evaluates the pose FK, applies every constraint declared on the document in order and
    /// refreshes world matrices. Safe to call repeatedly; constraint results are recomputed from
    /// rest local rotations so weight &lt; 1 never drifts.
    /// </summary>
    public static void ApplyAll(AvatarPose pose)
    {
        ArgumentNullException.ThrowIfNull(pose);
        pose.EvaluateWorldMatricesCore();
        if (pose.Document.NodeConstraints.Count > 0)
            ApplyConstraints(pose);
    }

    /// <summary>Applies a single constraint to the currently posed local rotations.</summary>
    public static void Apply(AvatarPose pose, VrmNodeConstraint constraint)
    {
        ArgumentNullException.ThrowIfNull(pose);
        ArgumentNullException.ThrowIfNull(constraint);
        pose.EvaluateWorldMatricesCore();
        ApplyCore(pose, constraint);
        pose.EvaluateWorldMatricesCore();
    }

    /// <summary>Assumes the pose world matrices are up to date; applies in topological dependency order.</summary>
    internal static void ApplyConstraints(AvatarPose pose)
    {
        var constraints = pose.Document.NodeConstraints;
        if (constraints.Count == 0) return;
        var order = pose.GetConstraintOrder();
        for (var i = 0; i < order.Length; i++)
        {
            var idx = order[i];
            if (ApplyCore(pose, constraints[idx]))
                pose.EvaluateWorldMatricesCore();
        }
    }

    internal static bool ApplyCore(AvatarPose pose, VrmNodeConstraint constraint)
    {
        var document = pose.Document;
        var nodes = document.Nodes;
        var source = constraint.SourceNodeIndex;
        var target = constraint.TargetNodeIndex;
        if (source < 0 || source >= nodes.Count || target < 0 || target >= nodes.Count || source == target)
            return false;

        var weight = constraint.Weight;
        if (!float.IsFinite(weight)) return false;
        weight = Math.Clamp(weight, 0f, 1f);
        if (weight <= 1e-5f) return false;

        var sourceRest = VrmMath.SafeNormalize(nodes[source].LocalRotation);
        var targetRest = VrmMath.SafeNormalize(nodes[target].LocalRotation);
        var sourceLocal = VrmMath.SafeNormalize(pose.LocalRotations[source]);
        var prev = pose.LocalRotations[target];

        switch (constraint.Kind)
        {
            case VrmNodeConstraintKind.Rotation:
                ApplyRotation(pose, target, targetRest, sourceRest, sourceLocal, weight);
                break;
            case VrmNodeConstraintKind.Roll:
                ApplyRoll(pose, target, targetRest, sourceRest, sourceLocal, constraint.RollAxis, weight);
                break;
            case VrmNodeConstraintKind.Aim:
                ApplyAim(pose, source, target, targetRest, constraint.AimAxis, weight);
                break;
            default:
                return false;
        }

        return MathF.Abs(Quaternion.Dot(prev, pose.LocalRotations[target])) < 0.9999999f;
    }

    private static void ApplyRotation(
        AvatarPose pose,
        int target,
        Quaternion targetRest,
        Quaternion sourceRest,
        Quaternion sourceLocal,
        float weight)
    {
        var delta = VrmMath.SafeNormalize(Quaternion.Inverse(sourceRest) * sourceLocal);
        var desired = VrmMath.SafeNormalize(targetRest * delta);
        pose.LocalRotations[target] = VrmMath.SafeNormalize(Quaternion.Slerp(targetRest, desired, weight));
    }

    private static void ApplyRoll(
        AvatarPose pose,
        int target,
        Quaternion targetRest,
        Quaternion sourceRest,
        Quaternion sourceLocal,
        VrmRollAxis rollAxis,
        float weight)
    {
        var rotationDelta = VrmMath.SafeNormalize(Quaternion.Inverse(sourceRest) * sourceLocal);
        var inverseSource = Quaternion.Inverse(sourceRest);
        var inSourceSpace = VrmMath.SafeNormalize(sourceRest * rotationDelta * inverseSource);
        var inverseTarget = Quaternion.Inverse(targetRest);
        var inTargetSpace = VrmMath.SafeNormalize(inverseTarget * inSourceSpace * targetRest);
        var rollVector = rollAxis switch
        {
            VrmRollAxis.X => Vector3.UnitX,
            VrmRollAxis.Y => Vector3.UnitY,
            VrmRollAxis.Z => Vector3.UnitZ,
            _ => Vector3.UnitX
        };
        var rotatedRoll = Vector3.Transform(rollVector, inTargetSpace);
        var twist = VrmMath.FromToRotation(rollVector, rotatedRoll);
        var desired = VrmMath.SafeNormalize(targetRest * Quaternion.Inverse(twist) * inTargetSpace);
        pose.LocalRotations[target] = VrmMath.SafeNormalize(Quaternion.Slerp(targetRest, desired, weight));
    }

    private static void ApplyAim(
        AvatarPose pose,
        int source,
        int target,
        Quaternion targetRest,
        VrmAimAxis aimAxis,
        float weight)
    {
        var parentIndex = pose.Document.Nodes[target].ParentIndex;
        var parentRotation = parentIndex >= 0
            ? VrmMath.ExtractRotation(pose.WorldMatrices[parentIndex])
            : VrmMath.ExtractRotation(pose.RootTransform);
        var axis = aimAxis switch
        {
            VrmAimAxis.PositiveX => Vector3.UnitX,
            VrmAimAxis.NegativeX => -Vector3.UnitX,
            VrmAimAxis.PositiveY => Vector3.UnitY,
            VrmAimAxis.NegativeY => -Vector3.UnitY,
            VrmAimAxis.PositiveZ => Vector3.UnitZ,
            VrmAimAxis.NegativeZ => -Vector3.UnitZ,
            _ => Vector3.UnitZ
        };

        var currentAxisWorld = Vector3.Transform(axis, VrmMath.SafeNormalize(parentRotation * targetRest));
        var sourcePosition = pose.GetNodeWorldPosition(source);
        var targetPosition = pose.GetNodeWorldPosition(target);
        var toSource = sourcePosition - targetPosition;
        if (toSource.LengthSquared() < 1e-12f)
        {
            pose.LocalRotations[target] = targetRest;
            return;
        }

        var direction = VrmMath.SafeNormalize(toSource, currentAxisWorld);
        var rotation = VrmMath.FromToRotation(currentAxisWorld, direction);
        var desiredLocal = VrmMath.SafeNormalize(
            Quaternion.Inverse(parentRotation) * rotation * parentRotation * targetRest);
        pose.LocalRotations[target] = VrmMath.SafeNormalize(Quaternion.Slerp(targetRest, desiredLocal, weight));
    }
}

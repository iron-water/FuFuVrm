using System.Numerics;

namespace FuFuVrm;

public enum ArmSide
{
    Left = 0,
    Right = 1
}

/// <summary>
/// Smoothly damped arm-reach state for driving 2-Bone IK toward arbitrary world targets
/// (such as projected UI controls). Pure primitive with no application-specific choreography.
/// </summary>
public sealed class ArmReachState
{
    public bool IsActive { get; private set; }
    public Vector3 TargetWorldPosition { get; private set; }
    public Vector3? PoleHintWorld { get; private set; }
    public float TargetWeight { get; private set; }
    public float CurrentWeight { get; private set; }
    public Vector3 CurrentWorldPosition { get; private set; }

    public void SetTarget(Vector3 worldPosition, float weight = 1f, Vector3? poleHintWorld = null)
    {
        if (!VrmMath.IsFinite(worldPosition) || !float.IsFinite(weight) ||
            (poleHintWorld is { } hint && !VrmMath.IsFinite(hint))) return;
        if (!IsActive && CurrentWeight < 0.01f)
            CurrentWorldPosition = worldPosition;
        TargetWorldPosition = worldPosition;
        PoleHintWorld = poleHintWorld;
        TargetWeight = Math.Clamp(weight, 0f, 1f);
        IsActive = TargetWeight > 0.001f;
    }

    public void Release()
    {
        TargetWeight = 0f;
        IsActive = false;
        PoleHintWorld = null;
    }

    public void Step(float deltaSeconds, float blendSharpness = 12f)
    {
        if (!float.IsFinite(deltaSeconds) || deltaSeconds <= 0 || !float.IsFinite(blendSharpness) || blendSharpness < 0f) return;
        var factor = VrmMath.ExpDampFactor(blendSharpness, deltaSeconds);
        CurrentWeight += (TargetWeight - CurrentWeight) * factor;
        if (CurrentWeight < 0.0005f && !IsActive)
            CurrentWeight = 0f;
        CurrentWorldPosition = Vector3.Lerp(CurrentWorldPosition, TargetWorldPosition, factor);
    }
}

/// <summary>
/// Analytic Law-of-Cosines 2-Bone IK solver for humanoid arms (UpperArm -> LowerArm -> Hand).
/// </summary>
public static class TwoBoneIkSolver
{
    public static bool SolveArm(
        AvatarPose pose,
        ArmSide side,
        Vector3 targetWorld,
        float weight,
        Vector3? poleHintWorld = null)
    {
        weight = Math.Clamp(weight, 0f, 1f);
        if (weight <= 1e-4f) return false;

        var upperBone = side == ArmSide.Left ? HumanoidBone.LeftUpperArm : HumanoidBone.RightUpperArm;
        var lowerBone = side == ArmSide.Left ? HumanoidBone.LeftLowerArm : HumanoidBone.RightLowerArm;
        var handBone = side == ArmSide.Left ? HumanoidBone.LeftHand : HumanoidBone.RightHand;

        if (!pose.Document.TryGetHumanoidNode(upperBone, out var upperIdx) ||
            !pose.Document.TryGetHumanoidNode(lowerBone, out var lowerIdx) ||
            !pose.Document.TryGetHumanoidNode(handBone, out var handIdx))
        {
            return false;
        }

        return SolveChain(pose, upperIdx, lowerIdx, handIdx, targetWorld, weight, side, poleHintWorld);
    }

    public static bool SolveChain(
        AvatarPose pose,
        int upperIdx,
        int lowerIdx,
        int endIdx,
        Vector3 targetWorld,
        float weight,
        ArmSide side,
        Vector3? poleHintWorld = null)
    {
        if (!float.IsFinite(weight) || weight <= 0f || !VrmMath.IsFinite(targetWorld) ||
            (poleHintWorld is { } hint && !VrmMath.IsFinite(hint)) ||
            (uint)upperIdx >= pose.WorldMatrices.Length || (uint)lowerIdx >= pose.WorldMatrices.Length ||
            (uint)endIdx >= pose.WorldMatrices.Length) return false;
        weight = Math.Min(weight, 1f);
        pose.EvaluateSubtreeWorldMatrices(upperIdx);

        var a = pose.GetNodeWorldPosition(upperIdx);
        var b = pose.GetNodeWorldPosition(lowerIdx);
        var c = pose.GetNodeWorldPosition(endIdx);

        var ab = b - a;
        var bc = c - b;
        var len1 = ab.Length();
        var len2 = bc.Length();
        if (len1 < 1e-4f || len2 < 1e-4f) return false;

        var at = targetWorld - a;
        var rawDist = at.Length();
        if (rawDist < 1e-5f) return false;

        var margin = MathF.Min(0.005f, (len1 + len2) * 0.02f);
        var minReach = MathF.Abs(len1 - len2) + margin;
        var maxReach = MathF.Max(minReach, (len1 + len2) - margin);
        var clampedDist = Math.Clamp(rawDist, minReach, maxReach);
        var dirToTarget = at / rawDist;
        var effectiveTarget = a + dirToTarget * clampedDist;

        // Law of cosines for shoulder angle alpha between (a -> target) and (a -> elbow).
        var cosAlpha = Math.Clamp((len1 * len1 + clampedDist * clampedDist - len2 * len2) / (2f * len1 * clampedDist), -1f, 1f);
        var sinAlpha = MathF.Sqrt(MathF.Max(0f, 1f - cosAlpha * cosAlpha));

        // Pole vector determines elbow bend plane (natural elbow bends slightly back, down, and outward).
        // Subtract DefaultForwardYawRadians so VRM 0.x elbows bend backward rather than forward into the torso.
        var facingYaw = pose.RootYawRadians - pose.Document.DefaultForwardYawRadians;
        var defaultPoleOffset = Vector3.Transform(
            new Vector3(side == ArmSide.Left ? 0.35f : -0.35f, -0.55f, -0.45f),
            Quaternion.CreateFromAxisAngle(Vector3.UnitY, facingYaw));
        var poleWorld = poleHintWorld ?? (a + defaultPoleOffset);
        var toPole = poleWorld - a;
        var bendAxis = toPole - dirToTarget * Vector3.Dot(toPole, dirToTarget);
        if (bendAxis.LengthSquared() < 1e-6f)
            bendAxis = Vector3.Cross(dirToTarget, Vector3.UnitY);
        if (bendAxis.LengthSquared() < 1e-6f)
            bendAxis = Vector3.UnitX;
        bendAxis = Vector3.Normalize(bendAxis);

        var desiredElbow = a + (dirToTarget * cosAlpha + bendAxis * sinAlpha) * len1;

        // 1. Rotate upper arm so (a -> b) aligns with (a -> desiredElbow).
        ApplyWorldDirectionAlignment(pose, upperIdx, ab, desiredElbow - a, weight);
        pose.EvaluateSubtreeWorldMatrices(upperIdx);

        // 2. Rotate lower arm so updated (b' -> c') aligns with (b' -> effectiveTarget).
        var bNew = pose.GetNodeWorldPosition(lowerIdx);
        var cNew = pose.GetNodeWorldPosition(endIdx);
        ApplyWorldDirectionAlignment(pose, lowerIdx, cNew - bNew, effectiveTarget - bNew, weight);
        pose.EvaluateSubtreeWorldMatrices(lowerIdx);

        return true;
    }

    private static void ApplyWorldDirectionAlignment(
        AvatarPose pose,
        int nodeIdx,
        Vector3 currentWorldDir,
        Vector3 desiredWorldDir,
        float weight)
    {
        var cur = VrmMath.SafeNormalize(currentWorldDir, Vector3.UnitX);
        var des = VrmMath.SafeNormalize(desiredWorldDir, Vector3.UnitX);
        var worldDelta = VrmMath.FromToRotation(cur, des);

        var parentIdx = pose.Document.Nodes[nodeIdx].ParentIndex;
        var parentRot = parentIdx >= 0
            ? VrmMath.ExtractRotation(pose.WorldMatrices[parentIdx])
            : VrmMath.ExtractRotation(pose.RootTransform);

        var curWorldRot = VrmMath.ExtractRotation(pose.WorldMatrices[nodeIdx]);
        // System.Numerics.Quaternion uses Hamilton order (outer * inner):
        // world = parent * local, so applying worldDelta after curWorldRot is worldDelta * curWorldRot.
        var targetWorldRot = VrmMath.SafeNormalize(worldDelta * curWorldRot);
        var targetLocalRot = VrmMath.SafeNormalize(Quaternion.Inverse(parentRot) * targetWorldRot);

        pose.LocalRotations[nodeIdx] = VrmMath.SafeNormalize(
            Quaternion.Slerp(pose.LocalRotations[nodeIdx], targetLocalRot, weight));
    }
}

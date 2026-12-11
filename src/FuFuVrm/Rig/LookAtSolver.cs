using System.Numerics;

namespace FuFuVrm;

/// <summary>
/// Smoothly damped eye + head/neck LookAt solver clamped to <see cref="VrmLookAtSpec"/> limits.
/// </summary>
public sealed class LookAtSolver
{
    public float TargetYawDegrees { get; private set; }
    public float TargetPitchDegrees { get; private set; }
    public float CurrentYawDegrees { get; private set; }
    public float CurrentPitchDegrees { get; private set; }
    public float HeadFollowWeight { get; set; } = 0.65f;
    public float EyeFollowWeight { get; set; } = 0.85f;
    public float DampingSharpness { get; set; } = 10f;

    public void SetNormalizedTarget(float normalizedX, float normalizedY, VrmLookAtSpec spec)
    {
        var nx = Math.Clamp(normalizedX, -1f, 1f);
        var ny = Math.Clamp(normalizedY, -1f, 1f);
        TargetYawDegrees = nx * spec.HeadMaxYawDegrees;
        TargetPitchDegrees = ny * spec.HeadMaxPitchDegrees;
    }

    public void SetWorldTarget(AvatarPose pose, Vector3 worldTarget)
    {
        var spec = pose.Document.LookAt;
        var headPos = pose.TryGetHumanoidWorldPosition(HumanoidBone.Head, out var hp)
            ? hp
            : new Vector3(0f, 1.45f, 0f);

        var deltaWorld = worldTarget - headPos;
        if (deltaWorld.LengthSquared() < 1e-5f)
        {
            Reset();
            return;
        }

        // Convert target vector into character-facing local space (where +Z is forward, +X is character's left).
        var invRootYaw = Quaternion.CreateFromAxisAngle(Vector3.UnitY, -pose.RootYawRadians);
        var local = Vector3.Transform(Vector3.Normalize(deltaWorld), invRootYaw);

        // VRM 0.x faces -Z in local rig space while VRM 1.0 faces +Z; RootYawRadians already rotated +Z toward viewer.
        var yawRad = MathF.Atan2(local.X, MathF.Max(0.25f, local.Z));
        var pitchRad = MathF.Asin(Math.Clamp(local.Y, -0.95f, 0.95f));

        TargetYawDegrees = Math.Clamp(yawRad * VrmMath.RadToDeg, -spec.HeadMaxYawDegrees, spec.HeadMaxYawDegrees);
        TargetPitchDegrees = Math.Clamp(pitchRad * VrmMath.RadToDeg, -spec.HeadMaxPitchDegrees, spec.HeadMaxPitchDegrees);
    }

    public void Reset()
    {
        TargetYawDegrees = 0f;
        TargetPitchDegrees = 0f;
    }

    public void StepAndApply(AvatarPose pose, float deltaSeconds)
    {
        var factor = VrmMath.ExpDampFactor(DampingSharpness, deltaSeconds);
        CurrentYawDegrees += (TargetYawDegrees - CurrentYawDegrees) * factor;
        CurrentPitchDegrees += (TargetPitchDegrees - CurrentPitchDegrees) * factor;

        if (MathF.Abs(CurrentYawDegrees) < 0.01f && MathF.Abs(CurrentPitchDegrees) < 0.01f)
            return;

        var spec = pose.Document.LookAt;
        var forwardSign = pose.Document.Metadata.SpecVersion == VrmSpecVersion.Vrm0 ? -1f : 1f;
        var headYawRad = CurrentYawDegrees * HeadFollowWeight * VrmMath.DegToRad;
        var headPitchRad = -CurrentPitchDegrees * HeadFollowWeight * VrmMath.DegToRad * forwardSign;

        if (pose.Document.TryGetHumanoidNode(HumanoidBone.Neck, out var neckIdx))
        {
            var qNeck = Quaternion.CreateFromYawPitchRoll(headYawRad * 0.35f, headPitchRad * 0.35f, 0f);
            pose.LocalRotations[neckIdx] = VrmMath.SafeNormalize(pose.LocalRotations[neckIdx] * qNeck);
        }

        if (pose.Document.TryGetHumanoidNode(HumanoidBone.Head, out var headIdx))
        {
            var qHead = Quaternion.CreateFromYawPitchRoll(headYawRad * 0.65f, headPitchRad * 0.65f, 0f);
            pose.LocalRotations[headIdx] = VrmMath.SafeNormalize(pose.LocalRotations[headIdx] * qHead);
        }

        var eyeYawMax = MathF.Min(spec.HorizontalInnerMaxDegrees, spec.HorizontalOuterMaxDegrees);
        var eyePitchUp = spec.VerticalUpMaxDegrees;
        var eyePitchDown = spec.VerticalDownMaxDegrees;
        var clampedEyeYaw = Math.Clamp(CurrentYawDegrees * EyeFollowWeight, -eyeYawMax, eyeYawMax) * VrmMath.DegToRad;
        var clampedEyePitch = -Math.Clamp(CurrentPitchDegrees * EyeFollowWeight, -eyePitchDown, eyePitchUp) * VrmMath.DegToRad * forwardSign;
        var qEye = Quaternion.CreateFromYawPitchRoll(clampedEyeYaw, clampedEyePitch, 0f);

        if (pose.Document.TryGetHumanoidNode(HumanoidBone.LeftEye, out var lEye))
            pose.LocalRotations[lEye] = VrmMath.SafeNormalize(pose.LocalRotations[lEye] * qEye);
        if (pose.Document.TryGetHumanoidNode(HumanoidBone.RightEye, out var rEye))
            pose.LocalRotations[rEye] = VrmMath.SafeNormalize(pose.LocalRotations[rEye] * qEye);
    }
}

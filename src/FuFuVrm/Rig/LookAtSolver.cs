using System.Numerics;

namespace FuFuVrm;

/// <summary>
/// Smoothly damped eye + head/neck gaze solver clamped to <see cref="VrmLookAtSpec"/> limits.
/// </summary>
/// <remarks>
/// Two independent channels are damped toward the same target: the eye channel
/// (<see cref="EyeDampingSharpness"/>, faster by default) arrives first and the neck/head channel
/// (<see cref="DampingSharpness"/>) follows, giving an eyes-lead-head response. Applied rotations are attenuated
/// by <see cref="AvatarPose.LookAtOverrideFactor"/> (VRM 1.0 <c>overrideLookAt</c>): channels keep tracking while
/// the pose is blocked. <see cref="Reset"/> snaps both channels and the target back to rest; <see cref="Release"/>
/// only clears the target so damping returns the gaze to rest smoothly. Non-finite targets or deltas are ignored
/// instead of poisoning the channels.
/// </remarks>
public sealed class LookAtSolver
{
    public float TargetYawDegrees { get; private set; }
    public float TargetPitchDegrees { get; private set; }

    /// <summary>Damped head/neck gaze channel in degrees (drives neck/head rotations).</summary>
    public float CurrentYawDegrees { get; private set; }
    public float CurrentPitchDegrees { get; private set; }

    /// <summary>Damped eye gaze channel in degrees; leads <see cref="CurrentYawDegrees"/> by default.</summary>
    public float EyeYawDegrees { get; private set; }
    public float EyePitchDegrees { get; private set; }

    public float HeadFollowWeight { get; set; } = 0.65f;
    public float EyeFollowWeight { get; set; } = 0.85f;

    /// <summary>Damping sharpness of the head/neck channel (lower = slower head follow).</summary>
    public float DampingSharpness { get; set; } = 10f;

    /// <summary>Damping sharpness of the eye channel; faster than head by default so eyes lead the head.</summary>
    public float EyeDampingSharpness { get; set; } = 22f;

    public void SetNormalizedTarget(float normalizedX, float normalizedY, VrmLookAtSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        var nx = float.IsFinite(normalizedX) ? Math.Clamp(normalizedX, -1f, 1f) : 0f;
        var ny = float.IsFinite(normalizedY) ? Math.Clamp(normalizedY, -1f, 1f) : 0f;
        TargetYawDegrees = nx * MathF.Max(0f, spec.HeadMaxYawDegrees);
        TargetPitchDegrees = ny * MathF.Max(0f, spec.HeadMaxPitchDegrees);
    }

    public void SetWorldTarget(AvatarPose pose, Vector3 worldTarget)
    {
        ArgumentNullException.ThrowIfNull(pose);
        if (!IsFinite(worldTarget))
            return; // ignore non-finite targets rather than poisoning the solver

        var spec = pose.Document.LookAt;
        var headPos = pose.TryGetHumanoidWorldPosition(HumanoidBone.Head, out var hp)
            ? hp
            : new Vector3(0f, 1.45f, 0f);

        var deltaWorld = worldTarget - headPos;
        if (!IsFinite(deltaWorld) || deltaWorld.LengthSquared() < 1e-5f)
        {
            Reset();
            return;
        }

        // Convert target vector into character-facing local space (where +Z is forward, +X is character's left).
        var facingYaw = pose.RootYawRadians - pose.Document.DefaultForwardYawRadians;
        var invRootYaw = Quaternion.CreateFromAxisAngle(Vector3.UnitY, -facingYaw);
        var local = Vector3.Transform(Vector3.Normalize(deltaWorld), invRootYaw);
        if (!IsFinite(local))
        {
            Reset();
            return;
        }

        // VRM 0.x faces -Z in local rig space while VRM 1.0 faces +Z; RootYawRadians already rotated +Z toward viewer.
        var yawRad = MathF.Atan2(local.X, MathF.Max(0.25f, local.Z));
        var pitchRad = MathF.Asin(Math.Clamp(local.Y, -0.95f, 0.95f));

        TargetYawDegrees = Math.Clamp(yawRad * VrmMath.RadToDeg, -spec.HeadMaxYawDegrees, spec.HeadMaxYawDegrees);
        TargetPitchDegrees = Math.Clamp(pitchRad * VrmMath.RadToDeg, -spec.HeadMaxPitchDegrees, spec.HeadMaxPitchDegrees);
    }

    /// <summary>Clears the target and snaps both the eye and head/neck channels back to rest immediately.</summary>
    public void Reset()
    {
        TargetYawDegrees = 0f;
        TargetPitchDegrees = 0f;
        CurrentYawDegrees = 0f;
        CurrentPitchDegrees = 0f;
        EyeYawDegrees = 0f;
        EyePitchDegrees = 0f;
    }

    /// <summary>Clears the target only; the damped channels return to rest over the following steps.</summary>
    public void Release()
    {
        TargetYawDegrees = 0f;
        TargetPitchDegrees = 0f;
    }

    public void StepAndApply(AvatarPose pose, float deltaSeconds)
    {
        ArgumentNullException.ThrowIfNull(pose);
        if (!float.IsFinite(deltaSeconds) || deltaSeconds <= 0f) return;

        // Eyes first: the eye channel is damped with the faster sharpness; the head channel lags behind.
        var eyeFactor = VrmMath.ExpDampFactor(SafeSharpness(EyeDampingSharpness, 22f), deltaSeconds);
        EyeYawDegrees += (TargetYawDegrees - EyeYawDegrees) * eyeFactor;
        EyePitchDegrees += (TargetPitchDegrees - EyePitchDegrees) * eyeFactor;

        var headFactor = VrmMath.ExpDampFactor(SafeSharpness(DampingSharpness, 10f), deltaSeconds);
        CurrentYawDegrees += (TargetYawDegrees - CurrentYawDegrees) * headFactor;
        CurrentPitchDegrees += (TargetPitchDegrees - CurrentPitchDegrees) * headFactor;

        if (!float.IsFinite(EyeYawDegrees)) EyeYawDegrees = 0f;
        if (!float.IsFinite(EyePitchDegrees)) EyePitchDegrees = 0f;
        if (!float.IsFinite(CurrentYawDegrees)) CurrentYawDegrees = 0f;
        if (!float.IsFinite(CurrentPitchDegrees)) CurrentPitchDegrees = 0f;

        if (MathF.Abs(CurrentYawDegrees) < 0.01f && MathF.Abs(CurrentPitchDegrees) < 0.01f
            && MathF.Abs(EyeYawDegrees) < 0.01f && MathF.Abs(EyePitchDegrees) < 0.01f)
            return;

        // VRM 1.0 overrideLookAt attenuation from the current expression weights (1 = free, 0 = blocked).
        var overrideFactor = pose.LookAtOverrideFactor;
        if (!float.IsFinite(overrideFactor)) overrideFactor = 1f;
        overrideFactor = Math.Clamp(overrideFactor, 0f, 1f);
        if (overrideFactor <= 1e-5f)
            return; // Channels keep tracking the target, but the pose is fully blocked by an override expression.

        var spec = pose.Document.LookAt;
        var forwardSign = pose.Document.Metadata.SpecVersion == VrmSpecVersion.Vrm0 ? -1f : 1f;
        var headYawDegrees = CurrentYawDegrees * overrideFactor;
        var headPitchDegrees = CurrentPitchDegrees * overrideFactor;
        var headYawRad = headYawDegrees * HeadFollowWeight * VrmMath.DegToRad;
        var headPitchRad = -headPitchDegrees * HeadFollowWeight * VrmMath.DegToRad * forwardSign;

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

        if (pose.TryApplyMappedGaze(EyeYawDegrees, EyePitchDegrees,
            float.IsFinite(EyeFollowWeight) ? Math.Clamp(EyeFollowWeight, 0f, 1f) : 0f)) return;

        var eyeYawMax = MathF.Min(spec.HorizontalInnerMaxDegrees, spec.HorizontalOuterMaxDegrees);
        var eyePitchUp = spec.VerticalUpMaxDegrees;
        var eyePitchDown = spec.VerticalDownMaxDegrees;
        var eyeYawDegrees = EyeYawDegrees * overrideFactor;
        var eyePitchDegrees = EyePitchDegrees * overrideFactor;
        var clampedEyeYaw = Math.Clamp(eyeYawDegrees * EyeFollowWeight, -eyeYawMax, eyeYawMax) * VrmMath.DegToRad;
        var clampedEyePitch = -Math.Clamp(eyePitchDegrees * EyeFollowWeight, -eyePitchDown, eyePitchUp) * VrmMath.DegToRad * forwardSign;
        var qEye = Quaternion.CreateFromYawPitchRoll(clampedEyeYaw, clampedEyePitch, 0f);

        if (pose.Document.TryGetHumanoidNode(HumanoidBone.LeftEye, out var lEye))
            pose.LocalRotations[lEye] = VrmMath.SafeNormalize(pose.LocalRotations[lEye] * qEye);
        if (pose.Document.TryGetHumanoidNode(HumanoidBone.RightEye, out var rEye))
            pose.LocalRotations[rEye] = VrmMath.SafeNormalize(pose.LocalRotations[rEye] * qEye);
    }

    private static float SafeSharpness(float sharpness, float fallback) =>
        float.IsFinite(sharpness) ? MathF.Max(0f, sharpness) : fallback;

    private static bool IsFinite(Vector3 v) =>
        float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);
}

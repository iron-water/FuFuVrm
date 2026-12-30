using System.Numerics;

using FuFuVrm;
using FuFuVrm.Spec;
using FuFuVrm.SpringBone;

namespace FuFuVrm.Humanoid;

/// <summary>
/// The normalized-pose rotation math of UniVRM 10.
///
/// <para><b>Normalized local rotation</b> (<c>UniVRM10.BoneInitialRotation.NormalizedLocalRotation</c>):</para>
/// <code>
/// normalized = G0 * inverse(L0) * L * inverse(G0)
/// </code>
/// where <c>L0</c> is the bone's rest local rotation (<c>Transform.localRotation</c>) and <c>G0</c> its rest
/// global rotation (<c>Transform.rotation</c> — the <b>world</b> rotation, <i>not</i> root-local; see
/// <see cref="HumanoidRig.CaptureRestPose"/>). It is identity when <c>L == L0</c>, i.e. identity means
/// "the bone sits in its T-pose".
///
/// <para>
/// Because <c>G0</c> is the world rotation, the normalized rotation is a world-space delta conjugated into the
/// bone's rest frame. While the bone's parent stays at its rest pose (<c>P = P0</c>, so the current world
/// rotation is <c>G = P0 * L</c>):
/// </para>
/// <code>
/// normalized = P0 * L * inverse(L0) * inverse(P0) = G * inverse(G0)
/// </code>
/// which is <see cref="HumanoidRetarget"/>'s source rotation and — with the parent at rest — the world rotation
/// the sink bone ends up with (<c>world = normalized * G0</c>). A rotated model root is therefore carried by
/// <c>G0</c> on both sides instead of being cancelled by a root-local approximation.
///
/// <para><b>Back to local</b> (<c>UniVRM10.Vrm10ControlBone.ProcessRecursively</c>):</para>
/// <code>
/// L = L0 * (inverse(G0) * normalized * G0)
/// </code>
/// </summary>
public static class HumanoidPoseMath
{
    /// <summary>
    /// Bone local rotation -> normalized (T-pose relative) local rotation.
    /// <paramref name="initialGlobalRotation"/> is the bone's rest <b>world</b> rotation
    /// (<c>Transform.rotation</c>); pass the value captured by <see cref="HumanoidRig.CaptureRestPose"/>.
    /// </summary>
    public static Quaternion NormalizedLocalRotation(
        Quaternion initialGlobalRotation,
        Quaternion initialLocalRotation,
        Quaternion localRotation)
        => initialGlobalRotation
           * Quaternion.Inverse(initialLocalRotation)
           * localRotation
           * Quaternion.Inverse(initialGlobalRotation);

    /// <summary>
    /// Normalized (T-pose relative) rotation -> the bone's local rotation.
    /// <paramref name="initialGlobalRotation"/> is the bone's rest <b>world</b> rotation
    /// (<c>Transform.rotation</c>), the same value the matching <see cref="NormalizedLocalRotation"/> used.
    /// </summary>
    public static Quaternion LocalRotationFromNormalized(
        Quaternion initialGlobalRotation,
        Quaternion initialLocalRotation,
        Quaternion normalizedLocalRotation)
        => initialLocalRotation
           * (Quaternion.Inverse(initialGlobalRotation)
              * normalizedLocalRotation
              * initialGlobalRotation);
}

using System.Numerics;

using FuFuVrm;
using FuFuVrm.Spec;
using FuFuVrm.Humanoid;
using FuFuVrm.SpringBone;

namespace FuFuVrm.Vrma;

/// <summary>glTF animation sampler interpolation (VRMC_vrm_animation reuses the plain glTF set).</summary>
public enum VrmaInterpolation
{
    /// <summary>glTF default: component-wise linear for translation / scale, spherical (slerp) for rotation.</summary>
    Linear,

    /// <summary>Hold the previous keyframe value until the next keyframe.</summary>
    Step,

    /// <summary>Cubic Hermite spline with per-keyframe (in-tangent, value, out-tangent) triplets.</summary>
    CubicSpline,
}

/// <summary>glTF animation channel target path (the subset a VRMA clip animates).</summary>
public enum VrmaChannelPath
{
    Translation,
    Rotation,
    Scale,
}

/// <summary>One resolved glTF animation channel: target node + path + the sampler that feeds it.</summary>
public sealed class VrmaChannel
{
    /// <summary>Index into the glTF <c>nodes</c> array (the node whose local TRS is animated).</summary>
    public int Node { get; init; }

    public VrmaChannelPath Path { get; init; }

    /// <summary>Index into the owning animation's sampler list (kept for reference / diagnostics).</summary>
    public int SamplerIndex { get; init; }

    public required VrmaSampler Sampler { get; init; }
}

/// <summary>One glTF animation. A VRMA file carries a single animation (conventionally named "VRMA").</summary>
public sealed class VrmaAnimation
{
    public string Name { get; init; } = string.Empty;

    public List<VrmaChannel> Channels { get; } = new();

    /// <summary>Seconds: the largest sampler input time across the channels of this animation.</summary>
    public double Duration
    {
        get
        {
            var duration = 0.0;
            foreach (var channel in Channels)
            {
                duration = Math.Max(duration, channel.Sampler.Duration);
            }

            return duration;
        }
    }
}

/// <summary>
/// Key of a VRMA expression track. Mirrors UniVRM's <c>ExpressionKey</c> (preset + custom name);
/// <see cref="Name"/> is the VRM 1.0 expression key, i.e. the same string that keys
/// <see cref="VrmDoc.Expressions"/> and the weight dictionary of <see cref="ExpressionRuntime.Validate"/>.
/// </summary>
public readonly record struct VrmaExpressionKey(VrmExpressionPreset Preset, string Name)
{
    /// <summary>Parses a VRM 1.0 expression key ("happy", "blinkLeft", or a custom name).</summary>
    public static VrmaExpressionKey FromName(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return new VrmaExpressionKey(VrmExpressionPresets.ParseVrm1Key(name), name);
    }

    public bool IsCustom => Preset == VrmExpressionPreset.Custom;

    public override string ToString() => Name;
}

/// <summary>
/// One VRMA expression track (<c>VRMC_vrm_animation.expressions.preset.*</c> / <c>.custom.*</c>).
/// The animated value is the x component of the translation channel that targets <see cref="Node"/>
/// (same reading as UniVRM's VrmAnimationImporter, which builds the curve from <c>output[i * 3]</c>).
/// </summary>
public sealed class VrmaExpressionBinding
{
    /// <summary>VRM 1.0 expression key: the preset key ("happy" / "blinkLeft" …) or the custom name.</summary>
    public required string Key { get; init; }

    public VrmExpressionPreset Preset { get; init; }

    /// <summary>Node whose translation.x drives the expression weight.</summary>
    public int Node { get; init; }

    /// <summary>
    /// Unity-side field name used by UniVRM's importer: "preset_happy" / "preset_blinkleft"
    /// (preset keys lower-cased) or "custom_00" (custom entries numbered after sorting by node).
    /// </summary>
    public string PropertyName { get; init; } = string.Empty;

    public bool IsCustom => Preset == VrmExpressionPreset.Custom;

    public VrmaExpressionKey ExpressionKey => new(Preset, Key);
}

/// <summary>VRMC_vrm_animation.lookAt: the look-at node index plus the offset from the head bone.</summary>
public sealed class VrmaLookAtInfo
{
    public int Node { get; init; }

    /// <summary>Offset from the head bone to the look-at origin (glTF/spec space, metres).</summary>
    public Vector3 OffsetFromHeadBone { get; init; }
}

/// <summary>
/// Parsed VRMA document: the VRMC_vrm_animation extension (humanoid / expressions / lookAt)
/// plus the glTF animations (channels → samplers).
/// </summary>
public sealed class VrmaDocument
{
    public string SpecVersion { get; set; } = "1.0";

    /// <summary>VRM 1.0 humanoid bone name (camelCase) → node index. Unknown names are kept as-is.</summary>
    public Dictionary<string, int> HumanBones { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// Expression bindings in importer order: the 14 VRMA presets first (happy, angry, sad, relaxed,
    /// surprised, aa, ih, ou, ee, oh, blink, blinkLeft, blinkRight, neutral) then the custom entries
    /// sorted by node index.
    /// </summary>
    public List<VrmaExpressionBinding> Expressions { get; } = new();

    public VrmaLookAtInfo? LookAt { get; set; }

    public List<VrmaAnimation> Animations { get; } = new();
}

/// <summary>
/// The bone vocabulary of <c>VRMC_vrm_animation.humanoid.humanBones</c> (VRM 1.0 names in camelCase).
/// The VRMA schema carries 53 bones and — unlike VRMC_vrm — no eye bones.
/// </summary>
public static class VrmaHumanoidBones
{
    public static readonly IReadOnlyList<string> All = new[]
    {
        "hips", "spine", "chest", "upperChest", "neck", "head", "jaw",
        "leftUpperLeg", "leftLowerLeg", "leftFoot", "leftToes",
        "rightUpperLeg", "rightLowerLeg", "rightFoot", "rightToes",
        "leftShoulder", "leftUpperArm", "leftLowerArm", "leftHand",
        "rightShoulder", "rightUpperArm", "rightLowerArm", "rightHand",
        "leftThumbMetacarpal", "leftThumbProximal", "leftThumbDistal",
        "leftIndexProximal", "leftIndexIntermediate", "leftIndexDistal",
        "leftMiddleProximal", "leftMiddleIntermediate", "leftMiddleDistal",
        "leftRingProximal", "leftRingIntermediate", "leftRingDistal",
        "leftLittleProximal", "leftLittleIntermediate", "leftLittleDistal",
        "rightThumbMetacarpal", "rightThumbProximal", "rightThumbDistal",
        "rightIndexProximal", "rightIndexIntermediate", "rightIndexDistal",
        "rightMiddleProximal", "rightMiddleIntermediate", "rightMiddleDistal",
        "rightRingProximal", "rightRingIntermediate", "rightRingDistal",
        "rightLittleProximal", "rightLittleIntermediate", "rightLittleDistal",
    };

    private static readonly HashSet<string> Known = new(All, StringComparer.Ordinal);

    public static bool Contains(string name) => Known.Contains(name);
}

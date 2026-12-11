namespace FuFuVrm;

/// <summary>
/// Canonical VRM 0.x / 1.0 humanoid bone identifiers.
/// </summary>
public enum HumanoidBone
{
    Hips,
    Spine,
    Chest,
    UpperChest,
    Neck,
    Head,
    LeftEye,
    RightEye,
    Jaw,
    LeftShoulder,
    LeftUpperArm,
    LeftLowerArm,
    LeftHand,
    RightShoulder,
    RightUpperArm,
    RightLowerArm,
    RightHand,
    LeftUpperLeg,
    LeftLowerLeg,
    LeftFoot,
    LeftToes,
    RightUpperLeg,
    RightLowerLeg,
    RightFoot,
    RightToes,
    LeftThumbMetacarpal,
    LeftThumbProximal,
    LeftThumbDistal,
    LeftIndexProximal,
    LeftIndexIntermediate,
    LeftIndexDistal,
    LeftMiddleProximal,
    LeftMiddleIntermediate,
    LeftMiddleDistal,
    LeftRingProximal,
    LeftRingIntermediate,
    LeftRingDistal,
    LeftLittleProximal,
    LeftLittleIntermediate,
    LeftLittleDistal,
    RightThumbMetacarpal,
    RightThumbProximal,
    RightThumbDistal,
    RightIndexProximal,
    RightIndexIntermediate,
    RightIndexDistal,
    RightMiddleProximal,
    RightMiddleIntermediate,
    RightMiddleDistal,
    RightRingProximal,
    RightRingIntermediate,
    RightRingDistal,
    RightLittleProximal,
    RightLittleIntermediate,
    RightLittleDistal
}

public static class HumanoidBoneNames
{
    private static readonly Dictionary<string, HumanoidBone> NameMap = BuildMap();

    private static Dictionary<string, HumanoidBone> BuildMap()
    {
        var map = new Dictionary<string, HumanoidBone>(StringComparer.OrdinalIgnoreCase);
        foreach (var bone in Enum.GetValues<HumanoidBone>())
        {
            map[bone.ToString()] = bone;
        }

        // VRM 0.x thumb naming aliases (leftThumbProximal/Intermediate/Distal).
        map["leftThumbIntermediate"] = HumanoidBone.LeftThumbProximal;
        map["rightThumbIntermediate"] = HumanoidBone.RightThumbProximal;
        return map;
    }

    public static bool TryParse(string? name, out HumanoidBone bone)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            bone = default;
            return false;
        }
        return NameMap.TryGetValue(name.Trim(), out bone);
    }

    public static string ToVrmCamelCase(HumanoidBone bone)
    {
        var s = bone.ToString();
        return char.ToLowerInvariant(s[0]) + s[1..];
    }
}

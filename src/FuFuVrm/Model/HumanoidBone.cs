namespace FuFuVrm;

/// <summary>
/// Canonical VRM 0.x / 1.0 humanoid bone identifiers.
/// Ordinal values mirror <c>UniVRM10.Vrm10HumanoidBones</c> (0..54).
/// </summary>
public enum HumanoidBone
{
    Hips = 0,
    Spine = 1,
    Chest = 2,
    UpperChest = 3,
    Neck = 4,
    Head = 5,
    LeftEye = 6,
    RightEye = 7,
    Jaw = 8,
    LeftUpperLeg = 9,
    LeftLowerLeg = 10,
    LeftFoot = 11,
    LeftToes = 12,
    RightUpperLeg = 13,
    RightLowerLeg = 14,
    RightFoot = 15,
    RightToes = 16,
    LeftShoulder = 17,
    LeftUpperArm = 18,
    LeftLowerArm = 19,
    LeftHand = 20,
    RightShoulder = 21,
    RightUpperArm = 22,
    RightLowerArm = 23,
    RightHand = 24,
    LeftThumbMetacarpal = 25,
    LeftThumbProximal = 26,
    LeftThumbDistal = 27,
    LeftIndexProximal = 28,
    LeftIndexIntermediate = 29,
    LeftIndexDistal = 30,
    LeftMiddleProximal = 31,
    LeftMiddleIntermediate = 32,
    LeftMiddleDistal = 33,
    LeftRingProximal = 34,
    LeftRingIntermediate = 35,
    LeftRingDistal = 36,
    LeftLittleProximal = 37,
    LeftLittleIntermediate = 38,
    LeftLittleDistal = 39,
    RightThumbMetacarpal = 40,
    RightThumbProximal = 41,
    RightThumbDistal = 42,
    RightIndexProximal = 43,
    RightIndexIntermediate = 44,
    RightIndexDistal = 45,
    RightMiddleProximal = 46,
    RightMiddleIntermediate = 47,
    RightMiddleDistal = 48,
    RightRingProximal = 49,
    RightRingIntermediate = 50,
    RightRingDistal = 51,
    RightLittleProximal = 52,
    RightLittleIntermediate = 53,
    RightLittleDistal = 54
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

    /// <summary>Parses a VRM 0.x humanoid bone name, mapping legacy thumb names to VRM 1.0 bones.</summary>
    public static bool TryParseVrm0(string? name, out HumanoidBone bone)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            bone = default;
            return false;
        }

        var trimmed = name.Trim();
        switch (trimmed.ToLowerInvariant())
        {
            case "leftthumbproximal":
                bone = HumanoidBone.LeftThumbMetacarpal;
                return true;
            case "leftthumbintermediate":
                bone = HumanoidBone.LeftThumbProximal;
                return true;
            case "rightthumbproximal":
                bone = HumanoidBone.RightThumbMetacarpal;
                return true;
            case "rightthumbintermediate":
                bone = HumanoidBone.RightThumbProximal;
                return true;
            default:
                return NameMap.TryGetValue(trimmed, out bone);
        }
    }

    public static string ToVrmCamelCase(HumanoidBone bone)
    {
        var s = bone.ToString();
        return char.ToLowerInvariant(s[0]) + s[1..];
    }
}

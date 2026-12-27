namespace VrmCleanRoom;

/// <summary>
/// VRM 1.0 humanoid bones. Ordinal values mirror <c>UniVRM10.Vrm10HumanoidBones</c> (0..54).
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
    RightLittleDistal = 54,
}

/// <summary>
/// The ordinals of Unity's <c>HumanBodyBones</c> that <c>Vrm10HumanoidBoneSpecification</c> stores.
/// Kept as plain numbers so the clean room never references UnityEngine.
/// </summary>
public enum UnityHumanBodyBones
{
    Hips = 0,
    LeftUpperLeg = 1,
    RightUpperLeg = 2,
    LeftLowerLeg = 3,
    RightLowerLeg = 4,
    LeftFoot = 5,
    RightFoot = 6,
    Spine = 7,
    Chest = 8,
    Neck = 9,
    Head = 10,
    LeftShoulder = 11,
    RightShoulder = 12,
    LeftUpperArm = 13,
    RightUpperArm = 14,
    LeftLowerArm = 15,
    RightLowerArm = 16,
    LeftHand = 17,
    RightHand = 18,
    LeftToes = 19,
    RightToes = 20,
    LeftEye = 21,
    RightEye = 22,
    Jaw = 23,
    LeftThumbProximal = 24,
    LeftThumbIntermediate = 25,
    LeftThumbDistal = 26,
    LeftIndexProximal = 27,
    LeftIndexIntermediate = 28,
    LeftIndexDistal = 29,
    LeftMiddleProximal = 30,
    LeftMiddleIntermediate = 31,
    LeftMiddleDistal = 32,
    LeftRingProximal = 33,
    LeftRingIntermediate = 34,
    LeftRingDistal = 35,
    LeftLittleProximal = 36,
    LeftLittleIntermediate = 37,
    LeftLittleDistal = 38,
    RightThumbProximal = 39,
    RightThumbIntermediate = 40,
    RightThumbDistal = 41,
    RightIndexProximal = 42,
    RightIndexIntermediate = 43,
    RightIndexDistal = 44,
    RightMiddleProximal = 45,
    RightMiddleIntermediate = 46,
    RightMiddleDistal = 47,
    RightRingProximal = 48,
    RightRingIntermediate = 49,
    RightRingDistal = 50,
    RightLittleProximal = 51,
    RightLittleIntermediate = 52,
    RightLittleDistal = 53,
    UpperChest = 54,
    LastBone = 55,
}

/// <summary>
/// One row of <c>UniVRM10.Vrm10HumanoidBoneAttribute</c>:
/// <list type="bullet">
/// <item><c>IsRequired</c>: the bone must exist in VRMC_vrm.humanoid.humanBones.</item>
/// <item><c>ParentBone</c>: the spec parent (nearest specified ancestor).</item>
/// <item><c>NeedsParentBone</c>: true = the parent bone must also be present when this bone is present;
///       false = the parent may be skipped (e.g. Neck when UpperChest is absent); null = no opinion.</item>
/// </list>
/// </summary>
public readonly record struct HumanoidBoneDefinition(
    HumanoidBone Bone,
    bool IsRequired,
    HumanoidBone? ParentBone,
    bool? NeedsParentBone,
    UnityHumanBodyBones UnityBone);

/// <summary>
/// Clean-room port of <c>UniVRM10.Vrm10HumanoidBoneSpecification</c>:
/// the 55-bone table (required flag / spec parent / needs-parent flag / Unity ordinal) plus the
/// VRM 1.0 JSON key names and the VRM 0.x key aliases.
/// </summary>
public static class HumanoidBoneSpecification
{
    private static readonly HumanoidBoneDefinition[] Table =
    {
        new(HumanoidBone.Hips, true, null, null, UnityHumanBodyBones.Hips),
        new(HumanoidBone.Spine, true, HumanoidBone.Hips, null, UnityHumanBodyBones.Spine),
        new(HumanoidBone.Chest, false, HumanoidBone.Spine, null, UnityHumanBodyBones.Chest),
        new(HumanoidBone.UpperChest, false, HumanoidBone.Chest, true, UnityHumanBodyBones.UpperChest),
        new(HumanoidBone.Neck, false, HumanoidBone.UpperChest, false, UnityHumanBodyBones.Neck),
        new(HumanoidBone.Head, true, HumanoidBone.Neck, false, UnityHumanBodyBones.Head),
        new(HumanoidBone.LeftEye, false, HumanoidBone.Head, null, UnityHumanBodyBones.LeftEye),
        new(HumanoidBone.RightEye, false, HumanoidBone.Head, null, UnityHumanBodyBones.RightEye),
        new(HumanoidBone.Jaw, false, HumanoidBone.Head, null, UnityHumanBodyBones.Jaw),
        new(HumanoidBone.LeftUpperLeg, true, HumanoidBone.Hips, null, UnityHumanBodyBones.LeftUpperLeg),
        new(HumanoidBone.LeftLowerLeg, true, HumanoidBone.LeftUpperLeg, null, UnityHumanBodyBones.LeftLowerLeg),
        new(HumanoidBone.LeftFoot, true, HumanoidBone.LeftLowerLeg, null, UnityHumanBodyBones.LeftFoot),
        new(HumanoidBone.LeftToes, false, HumanoidBone.LeftFoot, null, UnityHumanBodyBones.LeftToes),
        new(HumanoidBone.RightUpperLeg, true, HumanoidBone.Hips, null, UnityHumanBodyBones.RightUpperLeg),
        new(HumanoidBone.RightLowerLeg, true, HumanoidBone.RightUpperLeg, null, UnityHumanBodyBones.RightLowerLeg),
        new(HumanoidBone.RightFoot, true, HumanoidBone.RightLowerLeg, null, UnityHumanBodyBones.RightFoot),
        new(HumanoidBone.RightToes, false, HumanoidBone.RightFoot, null, UnityHumanBodyBones.RightToes),
        new(HumanoidBone.LeftShoulder, false, HumanoidBone.UpperChest, false, UnityHumanBodyBones.LeftShoulder),
        new(HumanoidBone.LeftUpperArm, true, HumanoidBone.LeftShoulder, false, UnityHumanBodyBones.LeftUpperArm),
        new(HumanoidBone.LeftLowerArm, true, HumanoidBone.LeftUpperArm, null, UnityHumanBodyBones.LeftLowerArm),
        new(HumanoidBone.LeftHand, true, HumanoidBone.LeftLowerArm, null, UnityHumanBodyBones.LeftHand),
        new(HumanoidBone.RightShoulder, false, HumanoidBone.UpperChest, false, UnityHumanBodyBones.RightShoulder),
        new(HumanoidBone.RightUpperArm, true, HumanoidBone.RightShoulder, false, UnityHumanBodyBones.RightUpperArm),
        new(HumanoidBone.RightLowerArm, true, HumanoidBone.RightUpperArm, null, UnityHumanBodyBones.RightLowerArm),
        new(HumanoidBone.RightHand, true, HumanoidBone.RightLowerArm, null, UnityHumanBodyBones.RightHand),
        new(HumanoidBone.LeftThumbMetacarpal, false, HumanoidBone.LeftHand, null, UnityHumanBodyBones.LeftThumbProximal),
        new(HumanoidBone.LeftThumbProximal, false, HumanoidBone.LeftThumbMetacarpal, true, UnityHumanBodyBones.LeftThumbIntermediate),
        new(HumanoidBone.LeftThumbDistal, false, HumanoidBone.LeftThumbProximal, true, UnityHumanBodyBones.LeftThumbDistal),
        new(HumanoidBone.LeftIndexProximal, false, HumanoidBone.LeftHand, null, UnityHumanBodyBones.LeftIndexProximal),
        new(HumanoidBone.LeftIndexIntermediate, false, HumanoidBone.LeftIndexProximal, true, UnityHumanBodyBones.LeftIndexIntermediate),
        new(HumanoidBone.LeftIndexDistal, false, HumanoidBone.LeftIndexIntermediate, true, UnityHumanBodyBones.LeftIndexDistal),
        new(HumanoidBone.LeftMiddleProximal, false, HumanoidBone.LeftHand, null, UnityHumanBodyBones.LeftMiddleProximal),
        new(HumanoidBone.LeftMiddleIntermediate, false, HumanoidBone.LeftMiddleProximal, true, UnityHumanBodyBones.LeftMiddleIntermediate),
        new(HumanoidBone.LeftMiddleDistal, false, HumanoidBone.LeftMiddleIntermediate, true, UnityHumanBodyBones.LeftMiddleDistal),
        new(HumanoidBone.LeftRingProximal, false, HumanoidBone.LeftHand, null, UnityHumanBodyBones.LeftRingProximal),
        new(HumanoidBone.LeftRingIntermediate, false, HumanoidBone.LeftRingProximal, true, UnityHumanBodyBones.LeftRingIntermediate),
        new(HumanoidBone.LeftRingDistal, false, HumanoidBone.LeftRingIntermediate, true, UnityHumanBodyBones.LeftRingDistal),
        new(HumanoidBone.LeftLittleProximal, false, HumanoidBone.LeftHand, null, UnityHumanBodyBones.LeftLittleProximal),
        new(HumanoidBone.LeftLittleIntermediate, false, HumanoidBone.LeftLittleProximal, true, UnityHumanBodyBones.LeftLittleIntermediate),
        new(HumanoidBone.LeftLittleDistal, false, HumanoidBone.LeftLittleIntermediate, true, UnityHumanBodyBones.LeftLittleDistal),
        new(HumanoidBone.RightThumbMetacarpal, false, HumanoidBone.RightHand, null, UnityHumanBodyBones.RightThumbProximal),
        new(HumanoidBone.RightThumbProximal, false, HumanoidBone.RightThumbMetacarpal, true, UnityHumanBodyBones.RightThumbIntermediate),
        new(HumanoidBone.RightThumbDistal, false, HumanoidBone.RightThumbProximal, true, UnityHumanBodyBones.RightThumbDistal),
        new(HumanoidBone.RightIndexProximal, false, HumanoidBone.RightHand, null, UnityHumanBodyBones.RightIndexProximal),
        new(HumanoidBone.RightIndexIntermediate, false, HumanoidBone.RightIndexProximal, true, UnityHumanBodyBones.RightIndexIntermediate),
        new(HumanoidBone.RightIndexDistal, false, HumanoidBone.RightIndexIntermediate, true, UnityHumanBodyBones.RightIndexDistal),
        new(HumanoidBone.RightMiddleProximal, false, HumanoidBone.RightHand, null, UnityHumanBodyBones.RightMiddleProximal),
        new(HumanoidBone.RightMiddleIntermediate, false, HumanoidBone.RightMiddleProximal, true, UnityHumanBodyBones.RightMiddleIntermediate),
        new(HumanoidBone.RightMiddleDistal, false, HumanoidBone.RightMiddleIntermediate, true, UnityHumanBodyBones.RightMiddleDistal),
        new(HumanoidBone.RightRingProximal, false, HumanoidBone.RightHand, null, UnityHumanBodyBones.RightRingProximal),
        new(HumanoidBone.RightRingIntermediate, false, HumanoidBone.RightRingProximal, true, UnityHumanBodyBones.RightRingIntermediate),
        new(HumanoidBone.RightRingDistal, false, HumanoidBone.RightRingIntermediate, true, UnityHumanBodyBones.RightRingDistal),
        new(HumanoidBone.RightLittleProximal, false, HumanoidBone.RightHand, null, UnityHumanBodyBones.RightLittleProximal),
        new(HumanoidBone.RightLittleIntermediate, false, HumanoidBone.RightLittleProximal, true, UnityHumanBodyBones.RightLittleIntermediate),
        new(HumanoidBone.RightLittleDistal, false, HumanoidBone.RightLittleIntermediate, true, UnityHumanBodyBones.RightLittleDistal),
    };

    private static readonly Dictionary<HumanoidBone, HumanoidBoneDefinition> ByBone = Table.ToDictionary(x => x.Bone);
    private static readonly Dictionary<UnityHumanBodyBones, HumanoidBone> FromUnity = Table.ToDictionary(x => x.UnityBone, x => x.Bone);
    private static readonly Dictionary<string, HumanoidBone> Vrm1Keys = Table.ToDictionary(x => ToVrm1Key(x.Bone), x => x.Bone, StringComparer.Ordinal);
    private static readonly Dictionary<string, HumanoidBone> Vrm0Keys = BuildVrm0Keys();
    private static readonly HumanoidBone[] Required = Table.Where(x => x.IsRequired).Select(x => x.Bone).ToArray();

    /// <summary>All 55 definitions, in the same order as the UniVRM table.</summary>
    public static IReadOnlyList<HumanoidBoneDefinition> Definitions => Table;

    /// <summary>The 15 bones VRM 1.0 requires (Hips / Spine / Head, both arms and both legs).</summary>
    public static IReadOnlyList<HumanoidBone> RequiredBones => Required;

    public static HumanoidBoneDefinition GetDefine(HumanoidBone bone)
        => ByBone.TryGetValue(bone, out var definition)
            ? definition
            : throw new ArgumentOutOfRangeException(nameof(bone), bone, "not a VRM 1.0 humanoid bone");

    public static UnityHumanBodyBones ConvertToUnityBone(HumanoidBone bone) => GetDefine(bone).UnityBone;

    public static HumanoidBone ConvertFromUnityBone(UnityHumanBodyBones bone)
        => FromUnity.TryGetValue(bone, out var vrm)
            ? vrm
            : throw new ArgumentOutOfRangeException(nameof(bone), bone, "no VRM 1.0 bone maps to this Unity HumanBodyBones");

    /// <summary>VRM 1.0 JSON key (camelCase of the enum name), e.g. "leftUpperArm".</summary>
    public static string ToVrm1Key(HumanoidBone bone)
    {
        var name = bone.ToString();
        return char.ToLowerInvariant(name[0]).ToString() + name[1..];
    }

    public static bool TryParseVrm1Key(string key, out HumanoidBone bone) => Vrm1Keys.TryGetValue(key, out bone);

    /// <summary>
    /// VRM 0.x JSON key. Identical to VRM 1.0 except the thumb chain: 0.x had one more bone before the
    /// metacarpal (MigrationVrmHumanoid: "leftThumbProximal" -> LeftThumbMetacarpal,
    /// "leftThumbIntermediate" -> LeftThumbProximal, "leftThumbDistal" -> LeftThumbDistal).
    /// </summary>
    public static bool TryParseVrm0Key(string key, out HumanoidBone bone) => Vrm0Keys.TryGetValue(key, out bone);

    public static bool TryParseKey(string key, VrmSpecVersion version, out HumanoidBone bone)
        => version == VrmSpecVersion.Vrm0 ? TryParseVrm0Key(key, out bone) : TryParseVrm1Key(key, out bone);

    private static Dictionary<string, HumanoidBone> BuildVrm0Keys()
    {
        var map = new Dictionary<string, HumanoidBone>(StringComparer.Ordinal);
        foreach (var definition in Table)
        {
            var bone = definition.Bone;
            // VRM 0.x has no "ThumbMetacarpal" key: the chain starts at "ThumbProximal".
            if (bone is HumanoidBone.LeftThumbMetacarpal or HumanoidBone.RightThumbMetacarpal)
            {
                continue;
            }

            map[ToVrm1Key(bone)] = bone;
        }

        map["leftThumbProximal"] = HumanoidBone.LeftThumbMetacarpal;
        map["leftThumbIntermediate"] = HumanoidBone.LeftThumbProximal;
        map["rightThumbProximal"] = HumanoidBone.RightThumbMetacarpal;
        map["rightThumbIntermediate"] = HumanoidBone.RightThumbProximal;
        return map;
    }
}

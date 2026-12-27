using System.Numerics;

namespace VrmCleanRoom;

public enum VrmSpecVersion
{
    Vrm0,
    Vrm1,
}

public enum VrmExpressionPreset
{
    Custom,
    Happy,
    Angry,
    Sad,
    Relaxed,
    Surprised,
    Aa,
    Ih,
    Ou,
    Ee,
    Oh,
    Blink,
    BlinkLeft,
    BlinkRight,
    LookUp,
    LookDown,
    LookLeft,
    LookRight,
    Neutral,
}

public static class VrmExpressionPresets
{
    /// <summary>VRM 1.0 preset key (as spelled in VRMC_vrm.expressions.preset).</summary>
    public static string ToVrm1Key(VrmExpressionPreset preset) => preset switch
    {
        VrmExpressionPreset.Happy => "happy",
        VrmExpressionPreset.Angry => "angry",
        VrmExpressionPreset.Sad => "sad",
        VrmExpressionPreset.Relaxed => "relaxed",
        VrmExpressionPreset.Surprised => "surprised",
        VrmExpressionPreset.Aa => "aa",
        VrmExpressionPreset.Ih => "ih",
        VrmExpressionPreset.Ou => "ou",
        VrmExpressionPreset.Ee => "ee",
        VrmExpressionPreset.Oh => "oh",
        VrmExpressionPreset.Blink => "blink",
        VrmExpressionPreset.BlinkLeft => "blinkLeft",
        VrmExpressionPreset.BlinkRight => "blinkRight",
        VrmExpressionPreset.LookUp => "lookUp",
        VrmExpressionPreset.LookDown => "lookDown",
        VrmExpressionPreset.LookLeft => "lookLeft",
        VrmExpressionPreset.LookRight => "lookRight",
        VrmExpressionPreset.Neutral => "neutral",
        _ => throw new ArgumentOutOfRangeException(nameof(preset), preset, null),
    };

    public static VrmExpressionPreset ParseVrm1Key(string key) => key switch
    {
        "happy" => VrmExpressionPreset.Happy,
        "angry" => VrmExpressionPreset.Angry,
        "sad" => VrmExpressionPreset.Sad,
        "relaxed" => VrmExpressionPreset.Relaxed,
        "surprised" => VrmExpressionPreset.Surprised,
        "aa" => VrmExpressionPreset.Aa,
        "ih" => VrmExpressionPreset.Ih,
        "ou" => VrmExpressionPreset.Ou,
        "ee" => VrmExpressionPreset.Ee,
        "oh" => VrmExpressionPreset.Oh,
        "blink" => VrmExpressionPreset.Blink,
        "blinkLeft" => VrmExpressionPreset.BlinkLeft,
        "blinkRight" => VrmExpressionPreset.BlinkRight,
        "lookUp" => VrmExpressionPreset.LookUp,
        "lookDown" => VrmExpressionPreset.LookDown,
        "lookLeft" => VrmExpressionPreset.LookLeft,
        "lookRight" => VrmExpressionPreset.LookRight,
        "neutral" => VrmExpressionPreset.Neutral,
        _ => VrmExpressionPreset.Custom,
    };

    /// <summary>
    /// VRM 0.x blendShapeGroup presetName/name → VRM 1.0 expression preset.
    /// (Behaviour of UniVRM's MigrationVrmExpression.ToPreset.)
    /// "unknown" falls back to the group name; unknown strings become custom.
    /// </summary>
    public static VrmExpressionPreset ParseVrm0PresetName(string presetName, string groupName)
    {
        var key = presetName.Equals("unknown", StringComparison.OrdinalIgnoreCase)
            ? groupName.ToLowerInvariant()
            : presetName.ToLowerInvariant();
        return key switch
        {
            "neutral" => VrmExpressionPreset.Neutral,
            "a" => VrmExpressionPreset.Aa,
            "i" => VrmExpressionPreset.Ih,
            "u" => VrmExpressionPreset.Ou,
            "e" => VrmExpressionPreset.Ee,
            "o" => VrmExpressionPreset.Oh,
            "blink" => VrmExpressionPreset.Blink,
            "blink_l" => VrmExpressionPreset.BlinkLeft,
            "blink_r" => VrmExpressionPreset.BlinkRight,
            "joy" => VrmExpressionPreset.Happy,
            "angry" => VrmExpressionPreset.Angry,
            "sorrow" => VrmExpressionPreset.Sad,
            "fun" => VrmExpressionPreset.Relaxed,
            "surprised" => VrmExpressionPreset.Surprised,
            "lookup" => VrmExpressionPreset.LookUp,
            "lookdown" => VrmExpressionPreset.LookDown,
            "lookleft" => VrmExpressionPreset.LookLeft,
            "lookright" => VrmExpressionPreset.LookRight,
            _ => VrmExpressionPreset.Custom,
        };
    }

    public static bool IsBlink(VrmExpressionPreset p) => p is VrmExpressionPreset.Blink or VrmExpressionPreset.BlinkLeft or VrmExpressionPreset.BlinkRight;

    public static bool IsLookAt(VrmExpressionPreset p) => p is VrmExpressionPreset.LookUp or VrmExpressionPreset.LookDown or VrmExpressionPreset.LookLeft or VrmExpressionPreset.LookRight;

    public static bool IsMouth(VrmExpressionPreset p) => p is VrmExpressionPreset.Aa or VrmExpressionPreset.Ih or VrmExpressionPreset.Ou or VrmExpressionPreset.Ee or VrmExpressionPreset.Oh;
}

public enum VrmExpressionOverride
{
    None,
    Block,
    Blend,
}

public enum VrmMaterialColorType
{
    Color,
    EmissionColor,
    ShadeColor,
    MatcapColor,
    RimColor,
    OutlineColor,
}

public readonly record struct VrmMorphTargetBind(int Node, int Index, float Weight);

public readonly record struct VrmMaterialColorBind(int Material, VrmMaterialColorType Type, Vector4 TargetValue);

public readonly record struct VrmTextureTransformBind(int Material, Vector2 Scale, Vector2 Offset);

public sealed class VrmExpression
{
    /// <summary>Preset key (e.g. "happy") or a custom name.</summary>
    public required string Key { get; init; }
    public VrmExpressionPreset Preset { get; init; }
    public bool IsBinary { get; init; }
    public VrmExpressionOverride OverrideBlink { get; init; }
    public VrmExpressionOverride OverrideLookAt { get; init; }
    public VrmExpressionOverride OverrideMouth { get; init; }
    public List<VrmMorphTargetBind> MorphTargetBinds { get; } = new();
    public List<VrmMaterialColorBind> MaterialColorBinds { get; } = new();
    public List<VrmTextureTransformBind> TextureTransformBinds { get; } = new();
}

public readonly record struct VrmLookAtRangeMap(float InputMaxValue, float OutputScale)
{
    public float Map(float src) => Math.Clamp(src / MathF.Max(0.001f, InputMaxValue), 0f, 1f) * OutputScale;
}

public enum VrmLookAtType
{
    Bone,
    Expression,
}

public sealed class VrmLookAt
{
    public VrmLookAtType Type { get; set; } = VrmLookAtType.Bone;
    /// <summary>Offset from head bone (spec coordinates, metres).</summary>
    public Vector3 OffsetFromHead { get; set; } = new(0f, 0.06f, 0f);
    public VrmLookAtRangeMap HorizontalInner { get; set; } = new(90f, 10f);
    public VrmLookAtRangeMap HorizontalOuter { get; set; } = new(90f, 10f);
    public VrmLookAtRangeMap VerticalDown { get; set; } = new(90f, 10f);
    public VrmLookAtRangeMap VerticalUp { get; set; } = new(90f, 10f);
}

public enum VrmFirstPersonFlag
{
    Auto,
    Both,
    ThirdPersonOnly,
    FirstPersonOnly,
}

public readonly record struct VrmMeshAnnotation(int Node, VrmFirstPersonFlag Flag);

/// <summary>VRMC_materials_mtoon extension data (raw, nullable = absent in file).</summary>
public sealed class MToonData
{
    public string? SpecVersion { get; set; }
    public bool? TransparentWithZWrite { get; set; }
    public int? RenderQueueOffsetNumber { get; set; }
    public Vector3? ShadeColorFactor { get; set; }
    public float? ShadingShiftFactor { get; set; }
    public float? ShadingToonyFactor { get; set; }
    public float? GiEqualizationFactor { get; set; }
    public Vector3? MatcapFactor { get; set; }
    public Vector3? ParametricRimColorFactor { get; set; }
    public float? RimLightingMixFactor { get; set; }
    public float? ParametricRimFresnelPowerFactor { get; set; }
    public float? ParametricRimLiftFactor { get; set; }
    public string? OutlineWidthMode { get; set; }
    public float? OutlineWidthFactor { get; set; }
    public Vector3? OutlineColorFactor { get; set; }
    public float? OutlineLightingMixFactor { get; set; }
    public float? UvAnimationScrollXSpeedFactor { get; set; }
    public float? UvAnimationScrollYSpeedFactor { get; set; }
    public float? UvAnimationRotationSpeedFactor { get; set; }
}

public sealed class VrmMaterialInfo
{
    public required string Name { get; init; }
    public Vector4 BaseColorFactor { get; init; } = Vector4.One;
    public MToonData? MToon { get; init; }
}

/// <summary>Normalized VRM document (VRM 0.x is migrated into this VRM 1.0-shaped model).</summary>
public sealed class VrmDoc
{
    public VrmSpecVersion SourceVersion { get; init; } = VrmSpecVersion.Vrm1;
    public string Name { get; set; } = string.Empty;
    public string Version { get; set; } = string.Empty;
    public string Author { get; set; } = string.Empty;
    public string License { get; set; } = string.Empty;

    /// <summary>Humanoid bone name → node index.</summary>
    public Dictionary<string, int> HumanoidBones { get; } = new(StringComparer.Ordinal);

    /// <summary>Expression key (preset key or custom name) → expression.</summary>
    public Dictionary<string, VrmExpression> Expressions { get; } = new(StringComparer.Ordinal);

    public VrmLookAt LookAt { get; set; } = new();
    public List<VrmMeshAnnotation> FirstPersonMeshAnnotations { get; } = new();
    public List<VrmMaterialInfo> Materials { get; } = new();
}

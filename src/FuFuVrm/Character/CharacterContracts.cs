using System.Text.Json;
using System.Text.Json.Serialization;

namespace FuFuVrm;

/// <summary>
/// Framing presets automatically computed from humanoid skeleton bounds (feet/hips/chest/head).
/// </summary>
public enum AvatarFramingMode
{
    FullBody = 0,
    UpperBody = 1,
    Bust = 2,
    Custom = 3
}

/// <summary>
/// Semantic character mood layer decoupled from any specific host application (desktop pet, bot, or installer).
/// </summary>
public enum CharacterMood
{
    Neutral = 0,
    Happy = 1,
    Relaxed = 2,
    Focused = 3,
    Surprised = 4,
    Sad = 5,
    Angry = 6,
    Sleepy = 7
}

/// <summary>
/// Semantic body region reported by <see cref="CharacterHitTester"/> for click-through transparency
/// and part-aware interaction (e.g., head pat, cheek poke, hand grab, drag body).
/// </summary>
public enum CharacterHitPart
{
    None = 0,
    Head = 1,
    Face = 2,
    Hair = 3,
    Torso = 4,
    LeftArm = 5,
    RightArm = 6,
    LeftHand = 7,
    RightHand = 8,
    Legs = 9
}

/// <summary>
/// Serializable manifest describing a portable character asset package (model + animation slots + defaults)
/// so desktop pets, bots, and installers can swap characters purely by pointing to a manifest.
/// </summary>
public sealed class CharacterAssetManifest
{
    public int SchemaVersion { get; set; } = 1;
    public string Id { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string ModelPath { get; set; } = string.Empty;
    public float Scale { get; set; } = 1f;
    public float DefaultYawDegrees { get; set; }
    public AvatarFramingMode DefaultFraming { get; set; } = AvatarFramingMode.FullBody;
    public string DefaultShaderPreset { get; set; } = "pop-art";

    /// <summary>
    /// Maps host-defined semantic animation slot names (e.g., "idle", "walk", "thinking", "working", "success", "error")
    /// to relative .vrma / .glb clip file paths.
    /// </summary>
    public Dictionary<string, string> AnimationSlots { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Optional custom expression alias mapping (e.g., "smile" -> "happy").</summary>
    public Dictionary<string, string> ExpressionAliases { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);

    public static CharacterAssetManifest FromJson(string json)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);
        return JsonSerializer.Deserialize<CharacterAssetManifest>(json, JsonOptions)
            ?? throw new InvalidDataException("Character manifest JSON deserialized to null.");
    }

    public static CharacterAssetManifest LoadFromFile(string path) =>
        FromJson(File.ReadAllText(path));

    public string ResolveRelativePath(string manifestDirectory, string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath)) return string.Empty;
        return Path.IsPathRooted(relativePath)
            ? relativePath
            : Path.GetFullPath(Path.Combine(manifestDirectory, relativePath));
    }
}

/// <summary>Identity of the model bytes actually parsed. Null hash means an in-memory document or fallback.</summary>
public sealed record CharacterAssetReport(string? ModelPath, string? ModelSha256, bool UsedPlaceholder,
    IReadOnlyList<string> Warnings);

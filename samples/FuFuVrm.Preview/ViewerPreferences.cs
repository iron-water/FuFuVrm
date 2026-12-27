using System.Text.Json;
using System.Text.Json.Serialization;

namespace FuFuVrm.Preview;

[JsonConverter(typeof(JsonStringEnumConverter<ViewerTheme>))]
internal enum ViewerTheme { System, Light, Dark }

/// <summary>Per-user settings for the interactive viewer only. Never look in the checkout or next to a model.</summary>
internal sealed record ViewerPreferences(ViewerTheme Theme = ViewerTheme.System, string? DefaultAvatar = null)
{
    internal static string? FilePath
    {
        get
        {
            var root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return string.IsNullOrEmpty(root) ? null : Path.Combine(root, "FuFuVrm", "Preview", "settings.json");
        }
    }

    // Keep the original manifest path so that relative clip slots keep working after restart.
    internal static bool IsLocalModel(string? path) => !string.IsNullOrWhiteSpace(path) &&
        Path.IsPathFullyQualified(path) && path.IndexOfAny(Path.GetInvalidPathChars()) < 0 &&
        path is not ['/' or '\\', '/' or '\\', ..] &&
        Path.GetExtension(path).ToLowerInvariant() is ".vrm" or ".glb" or ".json";

    internal static ViewerPreferences Load(string? file)
    {
        if (file is null) return new();
        try
        {
            using var input = File.OpenRead(file);
            if (input.Length > 64 * 1024) return new();
            var settings = JsonSerializer.Deserialize<ViewerPreferences>(input) ?? new();
            return new(Enum.IsDefined(settings.Theme) ? settings.Theme : ViewerTheme.System,
                IsLocalModel(settings.DefaultAvatar) ? settings.DefaultAvatar : null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return new(); // The viewer is still usable without a writable profile.
        }
    }

    internal bool TrySave(string? file)
    {
        if (file is null || DefaultAvatar is not null && !IsLocalModel(DefaultAvatar)) return false;
        var temporary = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                JsonSerializer.Serialize(output, this);
            File.Move(temporary, file, overwrite: true);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            try { File.Delete(temporary); }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException) { }
            return false;
        }
    }
}

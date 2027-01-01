using System.Security.Cryptography;
using FuFuVrm.Avalonia;

namespace FuFuVrm.Preview;

/// <summary>Strict local loading shared by the desktop viewer and the framebuffer capture command.</summary>
internal sealed record PreviewSource(string? VrmPath, string? ManifestPath, bool AllowPlaceholder = false)
{
    private static void EnsureRenderable(VrmDocument document)
    {
        if (!document.Meshes.Any(m => m.Primitives.Any(p => p.Positions.Length >= 3)))
            throw new InvalidDataException("Model contains no drawable geometry. A VRMA belongs in --vrma, not --vrm.");
    }

    public bool TryLoad(
        out CharacterController? controller,
        out ViewLoadReport assetReport,
        out string error, string? pngPath = null, string? reportPath = null)
    {
        controller = null;
        error = string.Empty;
        var manifestFull = ManifestPath ?? string.Empty;
        var vrmFull = VrmPath ?? string.Empty;
        var source = ManifestPath is not null
            ? ViewAssetSource.Manifest
            : VrmPath is not null ? ViewAssetSource.VrmFile : ViewAssetSource.None;
        var manifestSha = string.Empty;
        var modelPath = string.Empty;
        var modelSha = string.Empty;
        if (VrmPath is not null)
        {
            modelPath = vrmFull;
            modelSha = TryHash(vrmFull);
        }

        try
        {
            if (ManifestPath is not null)
            {
                manifestSha = TryHash(manifestFull);
                var dir = Path.GetDirectoryName(manifestFull) ?? Environment.CurrentDirectory;
                var manifest = CharacterAssetManifest.LoadFromFile(manifestFull);
                modelPath = manifest.ResolveRelativePath(dir, manifest.ModelPath);
                modelSha = TryHash(modelPath);
                if (new[] { modelPath }.Concat(manifest.AnimationSlots.Values.Select(p => manifest.ResolveRelativePath(dir, p)))
                    .Any(p => string.Equals(p, pngPath, StringComparison.OrdinalIgnoreCase) ||
                              string.Equals(p, reportPath, StringComparison.OrdinalIgnoreCase)))
                    throw new ArgumentException("Capture outputs conflict with declared assets.");
                var loaded = CharacterController.LoadFromManifestStrict(manifestFull);
                EnsureRenderable(loaded.Runtime.Document);
                var asset = loaded.AssetReport;
                if (!string.IsNullOrEmpty(asset.ModelPath)) modelPath = asset.ModelPath;
                if (!string.IsNullOrEmpty(asset.ModelSha256)) modelSha = asset.ModelSha256;
                var placeholder = asset.UsedPlaceholder || LooksLikePlaceholder(loaded.Runtime.Document);
                assetReport = new ViewLoadReport(
                    true,
                    ViewAssetSource.Manifest,
                    manifestFull,
                    manifestFull,
                    manifestSha,
                    modelPath,
                    modelSha,
                    placeholder,
                    $"Strict manifest load (slots={loaded.RegisteredSlots.Count}).",
                    asset.Warnings);
                controller = loaded;
                return true;
            }

            if (VrmPath is not null)
            {
                var bytes = File.ReadAllBytes(vrmFull);
                var sha = Convert.ToHexStringLower(SHA256.HashData(bytes));
                modelSha = sha;
                var document = VrmLoader.LoadFromFile(vrmFull);
                EnsureRenderable(document);
                var loaded = new CharacterController(document);
                assetReport = new ViewLoadReport(
                    true,
                    ViewAssetSource.VrmFile,
                    vrmFull,
                    string.Empty,
                    string.Empty,
                    vrmFull,
                    sha,
                    LooksLikePlaceholder(document),
                    "Loaded VRM/GLB/ZIP file.",
                    Array.Empty<string>());
                controller = loaded;
                return true;
            }

            if (!AllowPlaceholder)
            {
                error = "No --vrm or --manifest provided. Refusing implicit procedural placeholder without --allow-placeholder.";
                assetReport = new ViewLoadReport(
                    false,
                    ViewAssetSource.None,
                    string.Empty,
                    string.Empty,
                    string.Empty,
                    string.Empty,
                    string.Empty,
                    false,
                    error,
                    Array.Empty<string>());
                return false;
            }

            var placeholderDocument = ProceduralAvatarBuilder.CreateCyberIdolTestAvatar();
            controller = new CharacterController(placeholderDocument);
            assetReport = new ViewLoadReport(
                true,
                ViewAssetSource.ProceduralPlaceholder,
                string.Empty,
                string.Empty,
                string.Empty,
                string.Empty,
                string.Empty,
                true,
                "Explicit procedural placeholder (--allow-placeholder).",
                Array.Empty<string>());
            return true;
        }
        catch (Exception ex)
        {
            error = $"{ex.GetType().Name}: {ex.Message}";
            assetReport = new ViewLoadReport(
                false,
                source,
                source == ViewAssetSource.Manifest ? manifestFull : vrmFull,
                source == ViewAssetSource.Manifest ? manifestFull : string.Empty,
                manifestSha,
                modelPath,
                modelSha,
                false,
                error,
                Array.Empty<string>());
            return false;
        }
    }

    private static bool LooksLikePlaceholder(VrmDocument document)
    {
        var title = document.Metadata.Title;
        if (string.IsNullOrEmpty(title)) return false;
        return title.Equals("FuFuVrm Procedural Cyber-Idol Placeholder", StringComparison.OrdinalIgnoreCase)
            || (title.Contains("Procedural", StringComparison.OrdinalIgnoreCase)
                && title.Contains("Placeholder", StringComparison.OrdinalIgnoreCase));
    }

    private static string TryHash(string path)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                return string.Empty;
            using var stream = File.OpenRead(path);
            return Convert.ToHexStringLower(SHA256.HashData(stream));
        }
        catch
        {
            return string.Empty;
        }
    }
}

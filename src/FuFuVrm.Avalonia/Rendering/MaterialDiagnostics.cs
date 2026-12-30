using System.Globalization;
using System.Text;
using SkiaSharp;

namespace FuFuVrm.Avalonia;

/// <summary>Why a referenced material texture cannot be sampled by the renderer.</summary>
public enum MaterialTextureIssue
{
    None = 0,
    IndexOutOfRange = 1,
    EmptyPayload = 2,
    DecodeFailed = 3
}

public enum MaterialTextureRole
{
    BaseColor = 0,
    Shade = 1,
    Normal = 2,
    Emissive = 3,
    Matcap = 4,
    Rim = 5,
    ShadingShift = 6,
    OutlineWidth = 7,
    UvAnimationMask = 8
}

/// <summary>Per-texture payload probe result shared by <see cref="MaterialDiagnostics"/> and the GL uploader.</summary>
public readonly record struct MaterialTextureProbe(int TextureIndex, MaterialTextureIssue Issue, int Width, int Height)
{
    public bool IsUsable => Issue == MaterialTextureIssue.None;
}

/// <summary>A material references a texture that the renderer will replace with the solid white fallback.</summary>
public sealed record MaterialIssue(
    int MaterialIndex,
    string MaterialName,
    MaterialTextureRole Role,
    int TextureIndex,
    MaterialTextureIssue Issue,
    string Detail);

public sealed record MaterialDiagnosticsReport(
    int MaterialCount,
    int TextureCount,
    IReadOnlyList<MaterialIssue> Issues)
{
    public static MaterialDiagnosticsReport Empty { get; } = new(0, 0, []);

    public bool HasIssues => Issues.Count > 0;

    /// <summary>Deterministic one-line-per-issue text form for diagnostics overlays and logs.</summary>
    public string ToText()
    {
        var sb = new StringBuilder();
        sb.Append(CultureInfo.InvariantCulture,
            $"material diagnostics: {MaterialCount} material(s), {TextureCount} texture(s), {Issues.Count} issue(s)");
        foreach (var issue in Issues)
        {
            sb.Append('\n');
            sb.Append(CultureInfo.InvariantCulture,
                $"- [{issue.MaterialIndex}] '{issue.MaterialName}' {issue.Role} texture {issue.TextureIndex}: {issue.Issue} ({issue.Detail})");
        }
        return sb.ToString();
    }
}

/// <summary>
/// Headless-inspectable material texture diagnostics. Missing or undecodable textures are replaced by
/// the white fallback in the GL renderer; this class reports exactly which material/role/index failed
/// instead of leaving a silent white surface.
/// </summary>
public static class MaterialDiagnostics
{
    public static MaterialTextureIssue ClassifyDecodedPayload(int encodedLength, int decodedWidth, int decodedHeight)
    {
        if (encodedLength <= 0) return MaterialTextureIssue.EmptyPayload;
        if (decodedWidth <= 0 || decodedHeight <= 0) return MaterialTextureIssue.DecodeFailed;
        return MaterialTextureIssue.None;
    }

    // Decode directly into straight RGBA. CopyTo(colorType) retains Skia's premultiplied
    // alpha, which would darken translucent colors a second time in the fragment shader.
    internal static SKBitmap? DecodeTexture(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes, writable: false);
        using var codec = SKCodec.Create(stream);
        if (codec is null) return null;
        var info = codec.Info;
        var alpha = info.AlphaType == SKAlphaType.Opaque ? SKAlphaType.Opaque : SKAlphaType.Unpremul;
        return SKBitmap.Decode(codec, new SKImageInfo(info.Width, info.Height, SKColorType.Rgba8888, alpha));
    }

    public static MaterialTextureProbe ProbeTexture(int textureIndex, VrmTextureImage? image)
    {
        if (image is null || image.EncodedBytes.Length == 0)
            return new MaterialTextureProbe(textureIndex, MaterialTextureIssue.EmptyPayload, 0, 0);
        try
        {
            using var decoded = DecodeTexture(image.EncodedBytes);
            var width = decoded?.Width ?? 0;
            var height = decoded?.Height ?? 0;
            return new MaterialTextureProbe(
                textureIndex,
                ClassifyDecodedPayload(image.EncodedBytes.Length, width, height),
                width,
                height);
        }
        catch
        {
            return new MaterialTextureProbe(textureIndex, MaterialTextureIssue.DecodeFailed, 0, 0);
        }
    }

    public static IReadOnlyList<MaterialTextureProbe> ProbeTextures(VrmDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var probes = new MaterialTextureProbe[document.Textures.Count];
        for (var i = 0; i < probes.Length; i++)
            probes[i] = ProbeTexture(i, document.Textures[i]);
        return probes;
    }

    /// <summary>
    /// Inspects every material's base-color and shade texture references. Pass texture probes that were
    /// already computed (e.g. from GPU upload) to avoid decoding payloads twice.
    /// </summary>
    public static MaterialDiagnosticsReport Inspect(VrmDocument document, IReadOnlyList<MaterialTextureProbe>? textureProbes = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        textureProbes ??= ProbeTextures(document);
        var issues = new List<MaterialIssue>();
        for (var i = 0; i < document.Materials.Count; i++)
        {
            var material = document.Materials[i];
            InspectSlot(issues, i, material, MaterialTextureRole.BaseColor, material.BaseColorTextureIndex, textureProbes);
            InspectSlot(issues, i, material, MaterialTextureRole.Shade, material.ShadeTextureIndex, textureProbes);
            InspectSlot(issues, i, material, MaterialTextureRole.Normal, material.NormalTextureIndex, textureProbes);
            InspectSlot(issues, i, material, MaterialTextureRole.Emissive, material.EmissiveTextureIndex, textureProbes);
            InspectSlot(issues, i, material, MaterialTextureRole.Matcap, material.MatcapTextureIndex, textureProbes);
            InspectSlot(issues, i, material, MaterialTextureRole.Rim, material.RimMultiplyTextureIndex, textureProbes);
            InspectSlot(issues, i, material, MaterialTextureRole.ShadingShift, material.ShadingShiftTextureIndex, textureProbes);
            InspectSlot(issues, i, material, MaterialTextureRole.OutlineWidth, material.OutlineWidthMultiplyTextureIndex, textureProbes);
            InspectSlot(issues, i, material, MaterialTextureRole.UvAnimationMask, material.UvAnimationMaskTextureIndex, textureProbes);
        }
        return new MaterialDiagnosticsReport(document.Materials.Count, document.Textures.Count, issues);
    }

    private static void InspectSlot(
        List<MaterialIssue> issues,
        int materialIndex,
        VrmMaterial material,
        MaterialTextureRole role,
        int textureIndex,
        IReadOnlyList<MaterialTextureProbe> probes)
    {
        if (textureIndex < 0) return;
        if (textureIndex >= probes.Count)
        {
            issues.Add(new MaterialIssue(
                materialIndex,
                material.Name,
                role,
                textureIndex,
                MaterialTextureIssue.IndexOutOfRange,
                string.Create(CultureInfo.InvariantCulture,
                    $"texture index {textureIndex} is out of range ({probes.Count} texture(s) in document)")));
            return;
        }

        var probe = probes[textureIndex];
        if (probe.IsUsable) return;
        var detail = probe.Issue switch
        {
            MaterialTextureIssue.EmptyPayload => string.Create(CultureInfo.InvariantCulture,
                $"texture {textureIndex} has no encoded bytes"),
            MaterialTextureIssue.DecodeFailed => string.Create(CultureInfo.InvariantCulture,
                $"texture {textureIndex} could not be decoded"),
            _ => string.Create(CultureInfo.InvariantCulture,
                $"texture {textureIndex} reported {probe.Issue}")
        };
        issues.Add(new MaterialIssue(materialIndex, material.Name, role, textureIndex, probe.Issue, detail));
    }
}

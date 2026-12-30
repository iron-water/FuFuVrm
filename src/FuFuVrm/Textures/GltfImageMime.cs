using FuFuVrm;

namespace FuFuVrm.Textures;

/// <summary>Recognised glTF image mime types.</summary>
public enum GltfImageKind
{
    Unknown,
    Png,
    Jpeg,
    Ktx2,
}

/// <summary>
/// glTF image mimeType recognition.
/// Mirrors UniGLTF GltfData.GetBytesFromImage / GuessMimeFromUri
/// (study/decompiled/UniGLTF/UniGLTF/GltfData.cs:393-437):
/// the declared <c>glTFImage.mimeType</c> wins, otherwise the mime is guessed from the uri
/// (data: URI media type or .png / .jpg / .jpeg extension; everything else yields null).
/// </summary>
public static class GltfImageMime
{
    public const string Png = "image/png";
    public const string Jpeg = "image/jpeg";
    public const string Ktx2 = "image/ktx2";

    public static GltfImageKind Classify(string? mimeType)
    {
        if (string.IsNullOrWhiteSpace(mimeType))
        {
            return GltfImageKind.Unknown;
        }

        return mimeType.Trim().ToLowerInvariant() switch
        {
            Png => GltfImageKind.Png,
            Jpeg => GltfImageKind.Jpeg,
            Ktx2 => GltfImageKind.Ktx2,
            _ => GltfImageKind.Unknown,
        };
    }

    /// <summary>
    /// True when the clean-room decoder can decode this mime type: image/png and image/jpeg
    /// (KTX2 / Basis GPU-compressed payloads are recognised but rejected by <see cref="ImageConversion.Load"/>).
    /// </summary>
    public static bool IsDecodable(string? mimeType) => Classify(mimeType) is GltfImageKind.Png or GltfImageKind.Jpeg;

    /// <summary>
    /// Guesses a glTF image mime type from a uri: data: URI media type (image/png or image/jpeg only)
    /// or the file extension (.png / .jpg / .jpeg). Anything else yields null.
    /// </summary>
    public static string? GuessFromUri(string? uri)
    {
        if (string.IsNullOrEmpty(uri))
        {
            return null;
        }

        const string dataPrefix = "data:";
        if (uri.StartsWith(dataPrefix, StringComparison.Ordinal))
        {
            var comma = uri.IndexOf(',');
            if (comma < 0)
            {
                return null;
            }

            var header = uri.Substring(dataPrefix.Length, comma - dataPrefix.Length);
            var semicolon = header.IndexOf(';');
            var mediaType = semicolon >= 0 ? header[..semicolon] : header;
            return mediaType is Png or Jpeg ? mediaType : null;
        }

        return Path.GetExtension(uri).ToLowerInvariant() switch
        {
            ".png" => Png,
            ".jpg" or ".jpeg" => Jpeg,
            _ => null,
        };
    }

    /// <summary>
    /// Effective glTF image mime type: a non-empty declared mimeType wins, otherwise guessed from the uri.
    /// (UniGLTF does <c>mimeType ?? GuessMimeFromUri(uri)</c>; this treats "" as absent as well.)
    /// </summary>
    public static string? Resolve(string? declaredMimeType, string? uri) =>
        string.IsNullOrEmpty(declaredMimeType) ? GuessFromUri(uri) : declaredMimeType;
}

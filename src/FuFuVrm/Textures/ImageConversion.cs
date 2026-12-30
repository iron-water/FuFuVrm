using FuFuVrm;

namespace FuFuVrm.Textures;

/// <summary>Image container recognised from magic bytes.</summary>
public enum ImageFileFormat
{
    Unknown,
    Png,
    Jpeg,
    Ktx2,
    Basis,
}

/// <summary>
/// Clean-room replacement for UnityEngine.ImageConversion (the UnityEngine.ImageConversionModule
/// dependency referenced by UniGLTF: UnitySupportedImageTypeDeserializer calls
/// ImageConversion.LoadImage(texture, bytes, ...) and RuntimeTextureSerializer calls
/// ImageConversion.EncodeToPNG(texture)).
///
/// Load(byte[]) / Load(Stream) identify the container by signature and decode:
///   PNG  → <see cref="PngCodec"/> (all spec colour types / bit depths, Adam7);
///   JPEG → <see cref="JpegCodec"/> (baseline SOF0, 8-bit Huffman).
/// KTX2, Basis Universal and the other recognised-but-undecoded containers are rejected with
/// NotSupportedException whose message names the format ("Unsupported format …"); KTX2 / Basis carry
/// GPU-compressed payloads that a pure managed decoder cannot expand (UASTC / ETC1S / BCn / ASTC).
/// Data that matches no known signature throws InvalidDataException.
/// SavePng(TextureImage) encodes an 8-bit RGBA PNG.
/// </summary>
public static class ImageConversion
{
    private static readonly byte[] JpegMagic = { 0xFF, 0xD8, 0xFF };
    private static readonly byte[] Ktx2Magic = { 0xAB, 0x4B, 0x54, 0x58, 0x20, 0x32, 0x30, 0xBB, 0x0D, 0x0A, 0x1A, 0x0A };
    private static readonly byte[] Ktx1Magic = { 0xAB, 0x4B, 0x54, 0x58, 0x20, 0x31, 0x31, 0xBB, 0x0D, 0x0A, 0x1A, 0x0A };

    public static ImageFileFormat DetectFormat(ReadOnlySpan<byte> data)
    {
        if (PngCodec.HasPngSignature(data))
        {
            return ImageFileFormat.Png;
        }

        if (JpegCodec.HasJpegSignature(data))
        {
            return ImageFileFormat.Jpeg;
        }

        if (StartsWith(data, Ktx2Magic))
        {
            return ImageFileFormat.Ktx2;
        }

        if (IsBasis(data))
        {
            return ImageFileFormat.Basis;
        }

        return ImageFileFormat.Unknown;
    }

    public static string? DetectMimeType(ReadOnlySpan<byte> data) => DetectFormat(data) switch
    {
        ImageFileFormat.Png => GltfImageMime.Png,
        ImageFileFormat.Jpeg => GltfImageMime.Jpeg,
        ImageFileFormat.Ktx2 => GltfImageMime.Ktx2,
        _ => null,
    };

    public static bool IsPng(ReadOnlySpan<byte> data) => PngCodec.HasPngSignature(data);

    public static bool IsJpeg(ReadOnlySpan<byte> data) => JpegCodec.HasJpegSignature(data);

    /// <summary>Decodes PNG or JPEG bytes into an RGBA32 image (equivalent of ImageConversion.LoadImage).</summary>
    public static TextureImage Load(byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        return Load(data.AsSpan());
    }

    public static TextureImage Load(ReadOnlySpan<byte> data)
    {
        switch (DetectFormat(data))
        {
            case ImageFileFormat.Png:
                return PngCodec.Decode(data);
            case ImageFileFormat.Jpeg:
                return JpegCodec.Decode(data);
            case ImageFileFormat.Ktx2:
                throw UnsupportedFormat("KTX2 (image/ktx2, GPU-compressed container)");
            case ImageFileFormat.Basis:
                throw UnsupportedFormat("Basis Universal (.basis, GPU-compressed supercompressed texture)");
            default:
                var other = DetectOtherFormatName(data);
                if (other is not null)
                {
                    throw UnsupportedFormat(other);
                }

                throw new InvalidDataException(
                    "Unrecognised image data: no PNG, JPEG, KTX2 or Basis signature (supported containers: PNG, JPEG).");
        }
    }

    /// <summary>Reads the stream to the end and decodes it like <see cref="Load(byte[])"/>.</summary>
    public static TextureImage Load(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return Load(buffer.ToArray());
    }

    /// <summary>Encodes an image as an 8-bit RGBA PNG (equivalent of ImageConversion.EncodeToPNG).</summary>
    public static byte[] SavePng(TextureImage image) => PngCodec.Encode(image);

    /// <summary>Encodes an opaque grayscale image as an 8-bit grayscale PNG (see <see cref="PngCodec.EncodeGrayscale"/>).</summary>
    public static byte[] SaveGrayscalePng(TextureImage image) => PngCodec.EncodeGrayscale(image);

    private static NotSupportedException UnsupportedFormat(string formatName) =>
        new($"Unsupported format: {formatName}. The clean-room image decoder decodes PNG and baseline JPEG only.");

    private static bool StartsWith(ReadOnlySpan<byte> data, ReadOnlySpan<byte> magic) =>
        data.Length >= magic.Length && data[..magic.Length].SequenceEqual(magic);

    /// <summary>Basis Universal ".basis" files start with the two signature bytes 's','B' (uint16 0x4273).</summary>
    private static bool IsBasis(ReadOnlySpan<byte> data) =>
        data.Length >= 2 && data[0] == (byte)'s' && data[1] == (byte)'B';

    /// <summary>Names of containers that are recognised but deliberately not decoded.</summary>
    private static string? DetectOtherFormatName(ReadOnlySpan<byte> data)
    {
        if (StartsWith(data, Ktx1Magic))
        {
            return "KTX1 (GPU-compressed container, no glTF 2.0 mapping)";
        }

        if (data.Length >= 12 && data[..4].SequenceEqual("RIFF"u8) && data.Slice(8, 4).SequenceEqual("WEBP"u8))
        {
            return "WebP";
        }

        if (data.Length >= 6 && (data[..6].SequenceEqual("GIF87a"u8) || data[..6].SequenceEqual("GIF89a"u8)))
        {
            return "GIF";
        }

        if (data.Length >= 2 && data[0] == (byte)'B' && data[1] == (byte)'M')
        {
            return "BMP";
        }

        if (data.Length >= 4
            && ((data[0] == (byte)'I' && data[1] == (byte)'I' && data[2] == 42 && data[3] == 0)
                || (data[0] == (byte)'M' && data[1] == (byte)'M' && data[2] == 0 && data[3] == 42)))
        {
            return "TIFF";
        }

        if (data.Length >= 4 && data[..4].SequenceEqual("8BPS"u8))
        {
            return "PSD";
        }

        return null;
    }
}

/// <summary>
/// Whether a loaded texture should be marked non-readable after import
/// (UniGLTF ImportedTexturesAccessibility).
/// </summary>
public enum ImportedTextureReadability
{
    Auto,
    Readable,
    NonReadable,
}

public static class ImportedTextureReadabilityExtensions
{
    /// <summary>
    /// Behaviour of TextureReadableParamExtensions.ToMarkNonReadable:
    /// Auto → non-readable only while the application is playing; Readable → false; NonReadable → true.
    /// </summary>
    public static bool ToMarkNonReadable(this ImportedTextureReadability readability, bool applicationIsPlaying) => readability switch
    {
        ImportedTextureReadability.Auto => applicationIsPlaying,
        ImportedTextureReadability.Readable => false,
        ImportedTextureReadability.NonReadable => true,
        _ => throw new ArgumentException($"Unknown texture readability '{readability}'.", nameof(readability)),
    };
}

using FuFuVrm;

namespace FuFuVrm.Textures;

/// <summary>
/// Decoded 8-bit RGBA32 image (row-major, top row first — the PNG / glTF image storage order,
/// where UV v=0 addresses the first row).
///
/// Clean-room stand-in for the pixel buffer UniGLTF loads into a Unity Texture2D (RGBA32)
/// through UnityEngine.ImageConversionModule (UnitySupportedImageTypeDeserializer.LoadTextureAsync);
/// no engine dependency.
/// </summary>
public sealed class TextureImage
{
    public const int BytesPerPixel = 4;

    public TextureImage(int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);

        var pixels = (long)width * height;
        if (pixels > Array.MaxLength / BytesPerPixel)
        {
            throw new ArgumentOutOfRangeException(nameof(width),
                $"{width}x{height} RGBA32 pixels exceeds the maximum array length.");
        }

        Width = width;
        Height = height;
        Rgba32 = new byte[(int)(pixels * BytesPerPixel)];
    }

    /// <summary>Copies an existing RGBA32 buffer (Width * Height * 4 bytes).</summary>
    public TextureImage(int width, int height, byte[] rgba32) : this(width, height)
    {
        ArgumentNullException.ThrowIfNull(rgba32);
        if (rgba32.Length != Rgba32.Length)
        {
            throw new ArgumentException(
                $"RGBA32 buffer must be exactly {Rgba32.Length} bytes ({width}x{height}x{BytesPerPixel}), got {rgba32.Length}.",
                nameof(rgba32));
        }

        rgba32.CopyTo(Rgba32, 0);
    }

    public int Width { get; }

    public int Height { get; }

    /// <summary>Width * Height * 4 bytes in R, G, B, A order, rows from top to bottom.</summary>
    public byte[] Rgba32 { get; }

    /// <summary>Encodes this image as an 8-bit RGBA PNG (equivalent of ImageConversion.EncodeToPNG).</summary>
    public byte[] SavePng() => PngCodec.Encode(this);

    public (byte R, byte G, byte B, byte A) GetPixel(int x, int y)
    {
        var offset = PixelOffset(x, y);
        return (Rgba32[offset], Rgba32[offset + 1], Rgba32[offset + 2], Rgba32[offset + 3]);
    }

    public void SetPixel(int x, int y, byte r, byte g, byte b, byte a)
    {
        var offset = PixelOffset(x, y);
        Rgba32[offset] = r;
        Rgba32[offset + 1] = g;
        Rgba32[offset + 2] = b;
        Rgba32[offset + 3] = a;
    }

    private int PixelOffset(int x, int y)
    {
        if (x < 0 || x >= Width)
        {
            throw new ArgumentOutOfRangeException(nameof(x), x, $"x must be in [0, {Width}).");
        }

        if (y < 0 || y >= Height)
        {
            throw new ArgumentOutOfRangeException(nameof(y), y, $"y must be in [0, {Height}).");
        }

        return (y * Width + x) * BytesPerPixel;
    }
}

using System.Buffers.Binary;
using System.IO.Compression;

using FuFuVrm;

namespace FuFuVrm.Textures;

/// <summary>
/// Pure managed PNG codec: the slice of UnityEngine.ImageConversionModule that UniGLTF uses
/// (UnitySupportedImageTypeDeserializer → ImageConversion.LoadImage, RuntimeTextureSerializer → ImageConversion.EncodeToPNG).
///
/// Decoder — full non-animated PNG image set, expanded to an 8-bit RGBA32 buffer:
///   colour types: 0 grayscale, 2 truecolour RGB, 3 indexed / palette (PLTE + tRNS),
///                 4 grayscale + alpha, 6 truecolour RGBA;
///   bit depths:   1 / 2 / 4 / 8 / 16 as allowed by the spec for each colour type;
///   tRNS:         palette alpha table, grayscale key, RGB colour key (alpha = 0 on match);
///   interlacing:  none and Adam7 (7 passes);
///   filters:      all five scanline filters (None / Sub / Up / Average / Paeth);
///   16-bit channels are reduced to 8-bit by taking the high-order byte; sub-byte grayscale samples are
///   scaled to 0..255; sub-byte palette indices are zero-extended.
/// Chunk CRC is verified, multiple IDAT chunks are concatenated, ancillary chunks
/// (sRGB, gAMA, pHYs, iCCP, tEXt, ...) are skipped and unknown critical chunks are rejected.
///
/// Encoder: <see cref="Encode"/> always writes a valid 8-bit RGBA (colour type 6) non-interlaced PNG
/// with filter None rows, a single IDAT chunk and correct CRCs; <see cref="EncodeGrayscale"/>
/// writes an 8-bit grayscale (colour type 0) PNG for images whose pixels are R == G == B, A == 255.
/// </summary>
public static class PngCodec
{
    private const uint ChunkIhdr = 0x49484452; // "IHDR"
    private const uint ChunkPlte = 0x504C5445; // "PLTE"
    private const uint ChunkIdat = 0x49444154; // "IDAT"
    private const uint ChunkIend = 0x49454E44; // "IEND"
    private const uint ChunkTrns = 0x74524E53; // "tRNS"

    private const int ColorTypeGray = 0;
    private const int ColorTypeRgb = 2;
    private const int ColorTypePalette = 3;
    private const int ColorTypeGrayAlpha = 4;
    private const int ColorTypeRgba = 6;

    // Adam7 pass geometry: start column/row and column/row step of passes 0..6.
    private static readonly int[] Adam7XStart = { 0, 4, 0, 2, 0, 1, 0 };
    private static readonly int[] Adam7YStart = { 0, 0, 4, 0, 2, 0, 1 };
    private static readonly int[] Adam7XStep = { 8, 8, 4, 4, 2, 2, 1 };
    private static readonly int[] Adam7YStep = { 8, 8, 8, 4, 4, 2, 2 };

    private static readonly byte[] SignatureBytes = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
    private static readonly uint[] CrcTable = BuildCrcTable();

    /// <summary>The 8-byte PNG file signature.</summary>
    public static ReadOnlySpan<byte> Signature => SignatureBytes;

    public static bool HasPngSignature(ReadOnlySpan<byte> data) =>
        data.Length >= SignatureBytes.Length && data[..SignatureBytes.Length].SequenceEqual(SignatureBytes);

    /// <summary>
    /// Decodes a PNG (any spec colour type / bit depth, non-interlaced or Adam7) into an RGBA32 image.
    /// Known limitations: animated PNG (acTL) is not interpreted (the default image is returned),
    /// 16-bit samples are reduced to 8 bits, and unknown critical chunks throw NotSupportedException.
    /// </summary>
    public static TextureImage Decode(ReadOnlySpan<byte> png)
    {
        if (!HasPngSignature(png))
        {
            throw new InvalidDataException("Not a PNG: missing the 8-byte PNG signature.");
        }

        var offset = 8;
        var sawHeader = false;
        var sawImageData = false;
        var sawEnd = false;
        int width = 0, height = 0, bitDepth = 0, colorType = 0, compression = 0, filterMethod = 0, interlace = 0;
        byte[]? palette = null;
        byte[]? trns = null;
        using var idat = new MemoryStream();

        while (offset < png.Length)
        {
            if (png.Length - offset < 12)
            {
                throw new InvalidDataException("Truncated PNG chunk header.");
            }

            var length = BinaryPrimitives.ReadUInt32BigEndian(png.Slice(offset, 4));
            if (length > (uint)(png.Length - offset - 12))
            {
                throw new InvalidDataException(
                    $"PNG chunk length {length} exceeds the remaining {png.Length - offset - 12} bytes.");
            }

            var chunk = png.Slice(offset, 12 + (int)length);
            var type = BinaryPrimitives.ReadUInt32BigEndian(chunk.Slice(4, 4));
            var data = chunk.Slice(8, (int)length);
            var storedCrc = BinaryPrimitives.ReadUInt32BigEndian(chunk.Slice(8 + (int)length, 4));
            if (ComputeCrc32(chunk.Slice(4, 4 + (int)length)) != storedCrc)
            {
                throw new InvalidDataException($"PNG chunk '{ChunkTypeName(type)}' has a CRC mismatch.");
            }

            offset += 12 + (int)length;

            switch (type)
            {
                case ChunkIhdr:
                    if (sawHeader)
                    {
                        throw new InvalidDataException("PNG contains more than one IHDR chunk.");
                    }

                    if (length != 13)
                    {
                        throw new InvalidDataException($"PNG IHDR chunk must be 13 bytes, got {length}.");
                    }

                    ParseHeader(data, out width, out height, out bitDepth, out colorType, out compression,
                        out filterMethod, out interlace);
                    ValidateHeader(bitDepth, colorType, compression, filterMethod, interlace);
                    sawHeader = true;
                    break;

                case ChunkPlte:
                    if (!sawHeader)
                    {
                        throw new InvalidDataException("PNG PLTE chunk appears before IHDR.");
                    }

                    if (palette is not null)
                    {
                        throw new InvalidDataException("PNG contains more than one PLTE chunk.");
                    }

                    if (length == 0 || length % 3 != 0 || length > 256 * 3)
                    {
                        throw new InvalidDataException(
                            $"PNG PLTE chunk length {length} is not a valid palette (1..256 RGB entries, 3 bytes each).");
                    }

                    palette = data.ToArray();
                    break;

                case ChunkTrns:
                    if (!sawHeader)
                    {
                        throw new InvalidDataException("PNG tRNS chunk appears before IHDR.");
                    }

                    if (trns is not null)
                    {
                        throw new InvalidDataException("PNG contains more than one tRNS chunk.");
                    }

                    trns = data.ToArray();
                    break;

                case ChunkIdat:
                    if (!sawHeader)
                    {
                        throw new InvalidDataException("PNG IDAT chunk appears before IHDR.");
                    }

                    idat.Write(data);
                    sawImageData = true;
                    break;

                case ChunkIend:
                    sawEnd = true;
                    break;

                default:
                    if ((type & 0x20000000u) == 0)
                    {
                        throw new NotSupportedException($"PNG critical chunk '{ChunkTypeName(type)}' is not supported.");
                    }

                    // Ancillary chunk: ignored (sRGB, gAMA, pHYs, iCCP, tEXt, acTL, ...).
                    break;
            }

            if (sawEnd)
            {
                break;
            }
        }

        if (!sawHeader)
        {
            throw new InvalidDataException("PNG is missing its IHDR chunk.");
        }

        if (!sawEnd)
        {
            throw new InvalidDataException("PNG is truncated: missing IEND chunk.");
        }

        if (!sawImageData)
        {
            throw new InvalidDataException("PNG has no IDAT image data.");
        }

        var header = new Header(width, height, bitDepth, colorType, interlace);

        if (colorType == ColorTypePalette)
        {
            if (palette is null)
            {
                throw new InvalidDataException("PNG colour type 3 (indexed) requires a PLTE chunk.");
            }

            if (palette.Length / 3 > 1 << bitDepth)
            {
                throw new InvalidDataException(
                    $"PNG PLTE has {palette.Length / 3} entries, more than the {1 << bitDepth} the {bitDepth}-bit palette indices can address.");
            }
        }

        var transparency = ReadTransparency(header, palette, trns);

        var expectedRawLength = ExpectedRawLength(header);
        if (expectedRawLength > Array.MaxLength
            || (long)width * height * TextureImage.BytesPerPixel > Array.MaxLength)
        {
            throw new NotSupportedException(
                $"PNG image {width}x{height} is too large for an in-memory RGBA32 buffer (limitation).");
        }

        var raw = InflateExact(idat.ToArray(), (int)expectedRawLength);
        var image = new TextureImage(width, height);

        if (interlace == 0)
        {
            var pass = new Pass(width, height, 0, 1, 0, 1);
            DecodePass(raw, 0, pass, header, palette, transparency, image);
        }
        else
        {
            var readOffset = 0;
            for (var i = 0; i < 7; i++)
            {
                var passWidth = PassSize(width, Adam7XStart[i], Adam7XStep[i]);
                var passHeight = PassSize(height, Adam7YStart[i], Adam7YStep[i]);
                if (passWidth == 0 || passHeight == 0)
                {
                    continue; // empty pass: no scanlines in the stream
                }

                var pass = new Pass(passWidth, passHeight, Adam7XStart[i], Adam7XStep[i], Adam7YStart[i], Adam7YStep[i]);
                DecodePass(raw, readOffset, pass, header, palette, transparency, image);
                readOffset += (int)((PassStride(passWidth, header) + 1) * passHeight);
            }
        }

        return image;
    }

    /// <summary>Encodes an RGBA32 image as a valid 8-bit RGBA (colour type 6) PNG.</summary>
    public static byte[] Encode(TextureImage image)
    {
        ArgumentNullException.ThrowIfNull(image);

        var width = image.Width;
        var height = image.Height;
        var stride = checked(width * TextureImage.BytesPerPixel);
        var raw = new byte[checked(height * (stride + 1))];
        for (var y = 0; y < height; y++)
        {
            var rowStart = y * (stride + 1);
            raw[rowStart] = 0; // filter type: None
            Buffer.BlockCopy(image.Rgba32, y * stride, raw, rowStart + 1, stride);
        }

        return EncodeWithHeader(image, raw, ColorTypeRgba);
    }

    /// <summary>
    /// Encodes an opaque grayscale image as an 8-bit grayscale (colour type 0) PNG: one sample per pixel
    /// instead of four. Every pixel must satisfy R == G == B and A == 255, otherwise ArgumentException.
    /// </summary>
    public static byte[] EncodeGrayscale(TextureImage image)
    {
        ArgumentNullException.ThrowIfNull(image);

        var width = image.Width;
        var height = image.Height;
        var stride = width;
        var raw = new byte[checked(height * (stride + 1))];
        var rgba = image.Rgba32;
        for (var y = 0; y < height; y++)
        {
            var rowStart = y * (stride + 1);
            raw[rowStart] = 0; // filter type: None
            for (var x = 0; x < width; x++)
            {
                var source = (y * width + x) * TextureImage.BytesPerPixel;
                var r = rgba[source];
                if (r != rgba[source + 1] || r != rgba[source + 2] || rgba[source + 3] != 255)
                {
                    throw new ArgumentException(
                        $"EncodeGrayscale requires R == G == B and A == 255; pixel ({x},{y}) is "
                        + $"({rgba[source]},{rgba[source + 1]},{rgba[source + 2]},{rgba[source + 3]}).",
                        nameof(image));
                }

                raw[rowStart + 1 + x] = r;
            }
        }

        return EncodeWithHeader(image, raw, ColorTypeGray);
    }

    private static byte[] EncodeWithHeader(TextureImage image, byte[] raw, int colorType)
    {
        byte[] compressed;
        using (var buffer = new MemoryStream())
        {
            using (var zlib = new ZLibStream(buffer, CompressionLevel.Optimal, leaveOpen: true))
            {
                zlib.Write(raw, 0, raw.Length);
            }

            compressed = buffer.ToArray();
        }

        using var output = new MemoryStream();
        output.Write(SignatureBytes, 0, SignatureBytes.Length);

        Span<byte> ihdr = stackalloc byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(ihdr.Slice(0, 4), (uint)image.Width);
        BinaryPrimitives.WriteUInt32BigEndian(ihdr.Slice(4, 4), (uint)image.Height);
        ihdr[8] = 8;             // bit depth
        ihdr[9] = (byte)colorType;
        ihdr[10] = 0;            // compression method (deflate)
        ihdr[11] = 0;            // filter method (adaptive)
        ihdr[12] = 0;            // interlace: none
        WriteChunk(output, ChunkIhdr, ihdr);
        WriteChunk(output, ChunkIdat, compressed);
        WriteChunk(output, ChunkIend, ReadOnlySpan<byte>.Empty);
        return output.ToArray();
    }

    // ---------- header ----------

    private readonly record struct Header(int Width, int Height, int BitDepth, int ColorType, int Interlace)
    {
        public int Channels => ColorType switch
        {
            ColorTypeGray => 1,
            ColorTypeRgb => 3,
            ColorTypePalette => 1,
            ColorTypeGrayAlpha => 2,
            ColorTypeRgba => 4,
            _ => 0,
        };

        /// <summary>Bytes per complete pixel, rounded up to 1 — the PNG filter "bpp" for Sub/Average/Paeth.</summary>
        public int FilterBytesPerPixel => Math.Max(1, Channels * BitDepth / 8);
    }

    private readonly record struct Pass(int Width, int Height, int XStart, int XStep, int YStart, int YStep);

    /// <summary>tRNS transparency data, interpreted for the image's colour type.</summary>
    private readonly struct Transparency
    {
        public static readonly Transparency None = default;

        /// <summary>Alpha per palette index (colour type 3); missing entries are opaque.</summary>
        public byte[]? PaletteAlpha { get; init; }

        public bool HasGrayKey { get; init; }

        /// <summary>Raw grayscale sample value that is fully transparent (colour type 0).</summary>
        public int GrayKey { get; init; }

        public bool HasRgbKey { get; init; }

        /// <summary>Raw R, G, B sample values that are fully transparent (colour type 2).</summary>
        public int RedKey { get; init; }

        public int GreenKey { get; init; }

        public int BlueKey { get; init; }
    }

    private static void ParseHeader(
        ReadOnlySpan<byte> data,
        out int width,
        out int height,
        out int bitDepth,
        out int colorType,
        out int compression,
        out int filterMethod,
        out int interlace)
    {
        var w = BinaryPrimitives.ReadUInt32BigEndian(data.Slice(0, 4));
        var h = BinaryPrimitives.ReadUInt32BigEndian(data.Slice(4, 4));
        if (w == 0 || h == 0 || w > int.MaxValue || h > int.MaxValue)
        {
            throw new InvalidDataException($"PNG IHDR has invalid dimensions {w}x{h}.");
        }

        width = (int)w;
        height = (int)h;
        bitDepth = data[8];
        colorType = data[9];
        compression = data[10];
        filterMethod = data[11];
        interlace = data[12];
    }

    private static void ValidateHeader(int bitDepth, int colorType, int compression, int filterMethod, int interlace)
    {
        if (compression != 0)
        {
            throw new InvalidDataException($"PNG IHDR compression method {compression} is invalid (the PNG spec only defines 0).");
        }

        if (filterMethod != 0)
        {
            throw new InvalidDataException($"PNG IHDR filter method {filterMethod} is invalid (the PNG spec only defines 0).");
        }

        if (interlace != 0 && interlace != 1)
        {
            throw new InvalidDataException($"PNG IHDR interlace method {interlace} is invalid (0 = none, 1 = Adam7).");
        }

        var depthAllowed = colorType switch
        {
            ColorTypeGray => bitDepth is 1 or 2 or 4 or 8 or 16,
            ColorTypeRgb => bitDepth is 8 or 16,
            ColorTypePalette => bitDepth is 1 or 2 or 4 or 8,
            ColorTypeGrayAlpha => bitDepth is 8 or 16,
            ColorTypeRgba => bitDepth is 8 or 16,
            _ => throw new InvalidDataException($"PNG IHDR colour type {colorType} is invalid."),
        };

        if (!depthAllowed)
        {
            throw new InvalidDataException(
                $"PNG bit depth {bitDepth} is not allowed for colour type {colorType} ({ColorTypeName(colorType)}).");
        }
    }

    private static Transparency ReadTransparency(Header header, byte[]? palette, byte[]? trns)
    {
        if (trns is null)
        {
            return Transparency.None;
        }

        switch (header.ColorType)
        {
            case ColorTypePalette:
            {
                var entries = (palette?.Length ?? 0) / 3;
                if (trns.Length > entries)
                {
                    throw new InvalidDataException(
                        $"PNG tRNS chunk has {trns.Length} alpha values but the palette has only {entries} entries.");
                }

                return new Transparency { PaletteAlpha = trns };
            }

            case ColorTypeGray:
                if (trns.Length != 2)
                {
                    throw new InvalidDataException($"PNG tRNS chunk for grayscale must be 2 bytes, got {trns.Length}.");
                }

                return new Transparency
                {
                    HasGrayKey = true,
                    GrayKey = BinaryPrimitives.ReadUInt16BigEndian(trns),
                };

            case ColorTypeRgb:
                if (trns.Length != 6)
                {
                    throw new InvalidDataException($"PNG tRNS chunk for truecolour must be 6 bytes, got {trns.Length}.");
                }

                return new Transparency
                {
                    HasRgbKey = true,
                    RedKey = BinaryPrimitives.ReadUInt16BigEndian(trns.AsSpan(0, 2)),
                    GreenKey = BinaryPrimitives.ReadUInt16BigEndian(trns.AsSpan(2, 2)),
                    BlueKey = BinaryPrimitives.ReadUInt16BigEndian(trns.AsSpan(4, 2)),
                };

            default:
                throw new InvalidDataException(
                    $"PNG tRNS chunk is not allowed for colour type {header.ColorType} ({ColorTypeName(header.ColorType)}).");
        }
    }

    // ---------- raw stream size ----------

    private static long PassStride(int passWidth, in Header header) =>
        ((long)passWidth * header.Channels * header.BitDepth + 7) / 8;

    private static int PassSize(int size, int start, int step) =>
        size <= start ? 0 : (size - start + step - 1) / step;

    private static long ExpectedRawLength(in Header header)
    {
        if (header.Interlace == 0)
        {
            return (PassStride(header.Width, header) + 1) * header.Height;
        }

        long total = 0;
        for (var i = 0; i < 7; i++)
        {
            var passWidth = PassSize(header.Width, Adam7XStart[i], Adam7XStep[i]);
            var passHeight = PassSize(header.Height, Adam7YStart[i], Adam7YStep[i]);
            if (passWidth == 0 || passHeight == 0)
            {
                continue;
            }

            total += (PassStride(passWidth, header) + 1) * passHeight;
        }

        return total;
    }

    private static byte[] InflateExact(byte[] compressed, int expectedLength)
    {
        var raw = new byte[expectedLength];
        try
        {
            using var input = new MemoryStream(compressed, writable: false);
            using var zlib = new ZLibStream(input, CompressionMode.Decompress);
            var read = 0;
            while (read < expectedLength)
            {
                var n = zlib.Read(raw, read, expectedLength - read);
                if (n == 0)
                {
                    throw new InvalidDataException(
                        $"PNG IDAT stream decompressed to {read} bytes; expected {expectedLength}.");
                }

                read += n;
            }

            if (zlib.ReadByte() >= 0)
            {
                throw new InvalidDataException(
                    $"PNG IDAT stream decompressed to more than the expected {expectedLength} bytes.");
            }
        }
        catch (InvalidDataException)
        {
            throw;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            throw new InvalidDataException($"PNG IDAT zlib stream is invalid: {ex.Message}", ex);
        }

        return raw;
    }

    // ---------- scanline decoding ----------

    /// <summary>
    /// Unfilters the scanlines of one (full image or Adam7) pass in place and expands them into RGBA32
    /// pixels of <paramref name="image"/> at the pass' pixel positions.
    /// </summary>
    private static void DecodePass(
        byte[] raw,
        int rawOffset,
        in Pass pass,
        in Header header,
        byte[]? palette,
        in Transparency transparency,
        TextureImage image)
    {
        var stride = (int)PassStride(pass.Width, header);
        var bpp = header.FilterBytesPerPixel;
        var rowLength = stride + 1;
        var row = rawOffset;

        for (var py = 0; py < pass.Height; py++, row += rowLength)
        {
            var pixels = row + 1;
            UnfilterRow(raw, row, pixels, stride, bpp, py > 0 ? pixels - rowLength : -1);
            EmitRow(raw, pixels, pass, header, palette, transparency, image.Rgba32, image.Width,
                pass.YStart + py * pass.YStep);
        }
    }

    /// <summary>Reverses one PNG scanline filter in place; the previous row is already unfiltered.</summary>
    private static void UnfilterRow(byte[] raw, int filterRow, int pixels, int stride, int bpp, int previousPixels)
    {
        var filter = raw[filterRow];
        switch (filter)
        {
            case 0: // None
                break;

            case 1: // Sub
                for (var i = bpp; i < stride; i++)
                {
                    raw[pixels + i] = (byte)(raw[pixels + i] + raw[pixels + i - bpp]);
                }

                break;

            case 2: // Up
                if (previousPixels >= 0)
                {
                    for (var i = 0; i < stride; i++)
                    {
                        raw[pixels + i] = (byte)(raw[pixels + i] + raw[previousPixels + i]);
                    }
                }

                break;

            case 3: // Average
                for (var i = 0; i < stride; i++)
                {
                    var left = i >= bpp ? raw[pixels + i - bpp] : 0;
                    var up = previousPixels >= 0 ? raw[previousPixels + i] : 0;
                    raw[pixels + i] = (byte)(raw[pixels + i] + ((left + up) >> 1));
                }

                break;

            case 4: // Paeth
                for (var i = 0; i < stride; i++)
                {
                    var left = i >= bpp ? raw[pixels + i - bpp] : 0;
                    var up = previousPixels >= 0 ? raw[previousPixels + i] : 0;
                    var upLeft = previousPixels >= 0 && i >= bpp ? raw[previousPixels + i - bpp] : 0;
                    raw[pixels + i] = (byte)(raw[pixels + i] + PaethPredictor(left, up, upLeft));
                }

                break;

            default:
                throw new InvalidDataException($"Unsupported PNG scanline filter type {filter}.");
        }
    }

    /// <summary>Expands one unfiltered pass scanline into RGBA32 pixels (colour type aware).</summary>
    private static void EmitRow(
        byte[] raw,
        int pixels,
        in Pass pass,
        in Header header,
        byte[]? palette,
        in Transparency transparency,
        byte[] rgba,
        int imageWidth,
        int destY)
    {
        var bitDepth = header.BitDepth;
        var xStart = pass.XStart;
        var xStep = pass.XStep;

        switch (header.ColorType)
        {
            case ColorTypeGray:
            {
                var scale = bitDepth < 8 ? 255 / ((1 << bitDepth) - 1) : 1;
                for (var x = 0; x < pass.Width; x++)
                {
                    int sample;
                    byte gray;
                    if (bitDepth == 16)
                    {
                        sample = (raw[pixels + x * 2] << 8) | raw[pixels + x * 2 + 1];
                        gray = To8Bit(sample);
                    }
                    else if (bitDepth == 8)
                    {
                        sample = raw[pixels + x];
                        gray = (byte)sample;
                    }
                    else
                    {
                        sample = ReadPackedSample(raw, pixels, x, bitDepth);
                        gray = (byte)(sample * scale);
                    }

                    var alpha = transparency.HasGrayKey && sample == transparency.GrayKey ? (byte)0 : (byte)255;
                    WritePixel(rgba, imageWidth, destY, xStart + x * xStep, gray, gray, gray, alpha);
                }

                break;
            }

            case ColorTypeRgb:
            {
                if (bitDepth == 8)
                {
                    for (var x = 0; x < pass.Width; x++)
                    {
                        var s = pixels + x * 3;
                        var r = raw[s];
                        var g = raw[s + 1];
                        var b = raw[s + 2];
                        var alpha = transparency.HasRgbKey && r == transparency.RedKey
                            && g == transparency.GreenKey && b == transparency.BlueKey
                            ? (byte)0
                            : (byte)255;
                        WritePixel(rgba, imageWidth, destY, xStart + x * xStep, r, g, b, alpha);
                    }
                }
                else
                {
                    for (var x = 0; x < pass.Width; x++)
                    {
                        var s = pixels + x * 6;
                        var r16 = (raw[s] << 8) | raw[s + 1];
                        var g16 = (raw[s + 2] << 8) | raw[s + 3];
                        var b16 = (raw[s + 4] << 8) | raw[s + 5];
                        var alpha = transparency.HasRgbKey && r16 == transparency.RedKey
                            && g16 == transparency.GreenKey && b16 == transparency.BlueKey
                            ? (byte)0
                            : (byte)255;
                        WritePixel(rgba, imageWidth, destY, xStart + x * xStep,
                            To8Bit(r16), To8Bit(g16), To8Bit(b16), alpha);
                    }
                }

                break;
            }

            case ColorTypePalette:
            {
                var colors = palette!;
                var entries = colors.Length / 3;
                var paletteAlpha = transparency.PaletteAlpha;
                for (var x = 0; x < pass.Width; x++)
                {
                    var index = bitDepth == 8 ? raw[pixels + x] : ReadPackedSample(raw, pixels, x, bitDepth);
                    if (index >= entries)
                    {
                        throw new InvalidDataException(
                            $"PNG palette index {index} is out of range (the PLTE chunk has {entries} entries).");
                    }

                    var c = index * 3;
                    var alpha = paletteAlpha is not null && index < paletteAlpha.Length
                        ? paletteAlpha[index]
                        : (byte)255;
                    WritePixel(rgba, imageWidth, destY, xStart + x * xStep,
                        colors[c], colors[c + 1], colors[c + 2], alpha);
                }

                break;
            }

            case ColorTypeGrayAlpha:
            {
                if (bitDepth == 8)
                {
                    for (var x = 0; x < pass.Width; x++)
                    {
                        var s = pixels + x * 2;
                        var gray = raw[s];
                        WritePixel(rgba, imageWidth, destY, xStart + x * xStep, gray, gray, gray, raw[s + 1]);
                    }
                }
                else
                {
                    for (var x = 0; x < pass.Width; x++)
                    {
                        var s = pixels + x * 4;
                        var gray = To8Bit((raw[s] << 8) | raw[s + 1]);
                        var alpha = To8Bit((raw[s + 2] << 8) | raw[s + 3]);
                        WritePixel(rgba, imageWidth, destY, xStart + x * xStep, gray, gray, gray, alpha);
                    }
                }

                break;
            }

            default: // ColorTypeRgba
            {
                if (bitDepth == 8)
                {
                    for (var x = 0; x < pass.Width; x++)
                    {
                        var s = pixels + x * 4;
                        WritePixel(rgba, imageWidth, destY, xStart + x * xStep,
                            raw[s], raw[s + 1], raw[s + 2], raw[s + 3]);
                    }
                }
                else
                {
                    for (var x = 0; x < pass.Width; x++)
                    {
                        var s = pixels + x * 8;
                        WritePixel(rgba, imageWidth, destY, xStart + x * xStep,
                            To8Bit((raw[s] << 8) | raw[s + 1]),
                            To8Bit((raw[s + 2] << 8) | raw[s + 3]),
                            To8Bit((raw[s + 4] << 8) | raw[s + 5]),
                            To8Bit((raw[s + 6] << 8) | raw[s + 7]));
                    }
                }

                break;
            }
        }
    }

    /// <summary>
    /// 16-bit PNG sample → 8-bit: take the high-order byte (v >> 8). This is the libpng
    /// (<c>png_set_strip_16</c>) and Pillow convention for reducing 16-bit samples to 8-bit.
    /// </summary>
    private static byte To8Bit(int raw16) => (byte)(raw16 >> 8);

    /// <summary>Reads sample number <paramref name="x"/> of a sub-byte (1/2/4 bit) MSB-first packed row.</summary>
    private static int ReadPackedSample(byte[] raw, int pixels, int x, int bitDepth)
    {
        var bitOffset = x * bitDepth;
        var value = raw[pixels + (bitOffset >> 3)];
        var shift = 8 - bitDepth - (bitOffset & 7);
        return (value >> shift) & ((1 << bitDepth) - 1);
    }

    private static void WritePixel(byte[] rgba, int imageWidth, int y, int x, byte r, byte g, byte b, byte a)
    {
        var d = (y * imageWidth + x) * TextureImage.BytesPerPixel;
        rgba[d] = r;
        rgba[d + 1] = g;
        rgba[d + 2] = b;
        rgba[d + 3] = a;
    }

    private static int PaethPredictor(int left, int up, int upLeft)
    {
        var p = left + up - upLeft;
        var pa = Math.Abs(p - left);
        var pb = Math.Abs(p - up);
        var pc = Math.Abs(p - upLeft);
        if (pa <= pb && pa <= pc)
        {
            return left;
        }

        return pb <= pc ? up : upLeft;
    }

    // ---------- chunk writing / CRC ----------

    private static void WriteChunk(Stream output, uint type, ReadOnlySpan<byte> data)
    {
        Span<byte> length = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(length, (uint)data.Length);
        output.Write(length);

        Span<byte> typeBytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(typeBytes, type);
        output.Write(typeBytes);

        output.Write(data);

        var crc = 0xFFFFFFFFu;
        crc = UpdateCrc32(crc, typeBytes);
        crc = UpdateCrc32(crc, data);
        crc ^= 0xFFFFFFFFu;

        Span<byte> crcBytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(crcBytes, crc);
        output.Write(crcBytes);
    }

    private static uint ComputeCrc32(ReadOnlySpan<byte> data) => UpdateCrc32(0xFFFFFFFFu, data) ^ 0xFFFFFFFFu;

    private static uint UpdateCrc32(uint crc, ReadOnlySpan<byte> data)
    {
        foreach (var b in data)
        {
            crc = CrcTable[(int)((crc ^ b) & 0xFF)] ^ (crc >> 8);
        }

        return crc;
    }

    private static uint[] BuildCrcTable()
    {
        var table = new uint[256];
        for (var n = 0; n < 256; n++)
        {
            var c = (uint)n;
            for (var k = 0; k < 8; k++)
            {
                c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            }

            table[n] = c;
        }

        return table;
    }

    private static string ChunkTypeName(uint type)
    {
        Span<byte> bytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, type);
        var chars = new char[4];
        for (var i = 0; i < 4; i++)
        {
            chars[i] = bytes[i] is >= 0x20 and < 0x7F ? (char)bytes[i] : '?';
        }

        return new string(chars);
    }

    private static string ColorTypeName(int colorType) => colorType switch
    {
        0 => "grayscale",
        2 => "truecolour RGB",
        3 => "indexed / palette",
        4 => "grayscale + alpha",
        6 => "truecolour RGBA",
        _ => "invalid",
    };
}

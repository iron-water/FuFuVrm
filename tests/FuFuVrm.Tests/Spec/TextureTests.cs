using System.Buffers.Binary;
using System.IO.Compression;
using System.Numerics;
using System.Text;
using System.Text.Json;

using FuFuVrm;
using FuFuVrm.Animator;
using FuFuVrm.Cli;
using FuFuVrm.Export;
using FuFuVrm.FirstPerson;
using FuFuVrm.Humanoid;
using FuFuVrm.MeshData;
using FuFuVrm.MToon;
using FuFuVrm.Spec;
using FuFuVrm.SpringBone;
using FuFuVrm.Textures;
using FuFuVrm.Vrma;
using VrmExpression = FuFuVrm.Spec.VrmExpression;

namespace FuFuVrm.Tests.Spec;

/// <summary>
/// Tests for the texture slice: PNG codec (8-bit RGB/RGBA, scanline filters 0..4), the
/// ImageConversion equivalent (Load / SavePng) and glTF texture semantics
/// (mimeType recognition, KHR_texture_transform UV data).
/// </summary>
internal static class TextureTests
{
    private const float Eps = 1e-4f;

    // 2x2 RGBA8 PNG written by GDI+ (also carries sRGB/gAMA/pHYs ancillary chunks):
    // row0 (255,0,0,255) (0,255,0,128) / row1 (0,0,255,255) (10,20,30,40)
    private const string Png2x2RgbaBase64 =
        "iVBORw0KGgoAAAANSUhEUgAAAAIAAAACCAYAAABytg0kAAAAAXNSR0IArs4c6QAAAARnQU1BAACxjwv8YQUAAAAJcEhZcwAADsMAAA7DAcdvqGQAAAAaSURBVBhXY/jPwPCf4T9DAwMDw///XCJyGgA7pAXg4ryBQAAAAABJRU5ErkJggg==";

    // The same 2x2 RGBA pixels split across two IDAT chunks.
    private const string PngSplitIdatBase64 =
        "iVBORw0KGgoAAAANSUhEUgAAAAIAAAACCAYAAABytg0kAAAACklEQVR4nGP4z8Dwn+E/aIo6kgAAABBJREFUQwMDA8P//1wichoAO6QF4NO+rs8AAAAASUVORK5CYII=";

    // 4x5 RGB8 (colour type 2) exercising one scanline filter per row:
    // row0 None, row1 Sub, row2 Up, row3 Average, row4 Paeth.
    private const string Png4x5RgbFiltersBase64 =
        "iVBORw0KGgoAAAANSUhEUgAAAAQAAAAFCAIAAADtz9qMAAAAQUlEQVR4nGP4z8DAAMYNDQ2MXCJyRjDA9PX1wyO7NkzuaoxyM2J+Ku7J8PHRelc+TbdvLCurvXcfPGmuo/itiQkA7FsZFsX9UXsAAAAASUVORK5CYII=";

    // Valid 1x1 PNGs outside the implemented slice: 8-bit grayscale, 8-bit palette,
    // 16-bit RGBA and Adam7 interlaced RGBA.
    private const string PngGray8Base64 =
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAAAAAA6fptVAAAACklEQVR4nGNoAAAAggCBd81ytgAAAABJRU5ErkJggg==";
    private const string PngPalette8Base64 =
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAMAAAAoyzS7AAAAA1BMVEX/AAAZ4gk3AAAACklEQVR4nGNgAAAAAgABSK+kcQAAAABJRU5ErkJggg==";
    private const string PngRgba16Base64 =
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABEAYAAABPhRjKAAAAEUlEQVR4nGMQMgmrmLXn3gcADakEOVMAyboAAAAASUVORK5CYII=";
    private const string PngInterlaced8Base64 =
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAFoEvQfAAAADUlEQVR4nGPgEpHTAAAAzQBlapmEQgAAAABJRU5ErkJggg==";

    private static readonly byte[] Expected2x2Rgba =
    {
        255, 0, 0, 255,
        0, 255, 0, 128,
        0, 0, 255, 255,
        10, 20, 30, 40,
    };

    public static void RunAll(Action<string, Action> run)
    {
        run("TX-01 PNG decode RGBA8 (ancillary chunks skipped, split IDAT)", Test_DecodeRgba);
        run("TX-02 PNG decode RGB8 with scanline filters 0..4", Test_DecodeRgbAllFilters);
        run("TX-03 PNG encode → decode roundtrip + RGBA8 IHDR layout", Test_EncodeRoundtrip);
        run("TX-04 ImageConversion.Load(byte[]/Stream), format + mime detection", Test_LoadAndDetect);
        run("TX-05 invalid / unsupported image data throws", Test_InvalidAndUnsupported);
        run("TX-06 glTF image mimeType recognition (declared / data URI / extension)", Test_GltfImageMime);
        run("TX-07 KHR_texture_transform UV data + vertical-flip numbers", Test_TextureTransform);
    }

    // ---------- helpers ----------

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new Exception(message);
        }
    }

    private static void Near(float actual, float expected, string what, float eps = Eps) =>
        Check(MathF.Abs(actual - expected) <= eps, $"{what}: expected {expected}, got {actual}");

    private static void NearVec(Vector2 actual, Vector2 expected, string what, float eps = Eps) =>
        Check(MathF.Abs(actual.X - expected.X) <= eps && MathF.Abs(actual.Y - expected.Y) <= eps,
            $"{what}: expected {expected}, got {actual}");

    private static void CheckPixel(TextureImage image, int x, int y, byte r, byte g, byte b, byte a, string what)
    {
        var p = image.GetPixel(x, y);
        Check(p.R == r && p.G == g && p.B == b && p.A == a,
            $"{what}: expected ({r},{g},{b},{a}), got ({p.R},{p.G},{p.B},{p.A})");
    }

    /// <summary>Asserts that the action throws exactly <typeparamref name="TException"/>.</summary>
    private static void Expect<TException>(Action action, string what) where TException : Exception
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            if (ex.GetType() == typeof(TException))
            {
                return;
            }

            throw new Exception($"{what}: expected {typeof(TException).Name}, got {ex.GetType().Name}: {ex.Message}");
        }

        throw new Exception($"{what}: expected {typeof(TException).Name}, but nothing was thrown");
    }

    // ---------- TX-01 ----------

    private static void Test_DecodeRgba()
    {
        var image = ImageConversion.Load(Convert.FromBase64String(Png2x2RgbaBase64));

        Check(image.Width == 2 && image.Height == 2, $"dimensions: {image.Width}x{image.Height}");
        Check(image.Rgba32.Length == 16, $"byte length: {image.Rgba32.Length}");
        Check(image.Rgba32.SequenceEqual(Expected2x2Rgba), "RGBA pixels: " + Convert.ToHexString(image.Rgba32));
        CheckPixel(image, 0, 0, 255, 0, 0, 255, "pixel (0,0)");
        CheckPixel(image, 1, 0, 0, 255, 0, 128, "pixel (1,0) semi-transparent green");
        CheckPixel(image, 0, 1, 0, 0, 255, 255, "pixel (0,1)");
        CheckPixel(image, 1, 1, 10, 20, 30, 40, "pixel (1,1)");

        var split = ImageConversion.Load(Convert.FromBase64String(PngSplitIdatBase64));
        Check(split.Width == 2 && split.Height == 2, "split-IDAT dimensions");
        Check(split.Rgba32.SequenceEqual(Expected2x2Rgba), "split IDAT chunks must concatenate to the same pixels");
    }

    // ---------- TX-02 ----------

    private static void Test_DecodeRgbAllFilters()
    {
        var image = ImageConversion.Load(Convert.FromBase64String(Png4x5RgbFiltersBase64));

        Check(image.Width == 4 && image.Height == 5, $"dimensions: {image.Width}x{image.Height}");

        var expected = new byte[]
        {
            255, 0, 0, 255, 0, 255, 0, 255, 0, 0, 255, 255, 128, 128, 128, 255,
            10, 20, 30, 255, 60, 70, 80, 255, 110, 120, 130, 255, 160, 170, 180, 255,
            255, 255, 255, 255, 0, 0, 0, 255, 1, 2, 3, 255, 250, 240, 230, 255,
            100, 150, 200, 255, 50, 60, 70, 255, 200, 100, 50, 255, 10, 240, 130, 255,
            13, 17, 19, 255, 200, 210, 220, 255, 255, 254, 253, 255, 0, 128, 255, 255,
        };
        Check(image.Rgba32.SequenceEqual(expected), "RGB8 pixels: " + Convert.ToHexString(image.Rgba32));

        CheckPixel(image, 0, 0, 255, 0, 0, 255, "row 0 (filter None)");
        CheckPixel(image, 3, 1, 160, 170, 180, 255, "row 1 (filter Sub)");
        CheckPixel(image, 0, 2, 255, 255, 255, 255, "row 2 (filter Up)");
        CheckPixel(image, 2, 3, 200, 100, 50, 255, "row 3 (filter Average)");
        CheckPixel(image, 3, 4, 0, 128, 255, 255, "row 4 (filter Paeth)");
    }

    // ---------- TX-03 ----------

    private static void Test_EncodeRoundtrip()
    {
        var pixels = new byte[]
        {
            255, 0, 0, 255, 0, 255, 0, 128, 0, 0, 255, 0,
            12, 34, 56, 78, 200, 210, 220, 230, 255, 255, 255, 255,
        };
        var image = new TextureImage(3, 2, pixels);

        var png = image.SavePng();
        Check(ImageConversion.IsPng(png), "encoded bytes must start with the PNG signature");
        Check(ImageConversion.DetectFormat(png) == ImageFileFormat.Png, "DetectFormat(encoded) == Png");
        Check(ImageConversion.DetectMimeType(png) == "image/png", "DetectMimeType(encoded) == image/png");

        // bytes 24..28 after the 8-byte signature + 8-byte IHDR chunk header: bitDepth, colourType, compression, filter, interlace.
        Check(png[24] == 8 && png[25] == 6 && png[26] == 0 && png[27] == 0 && png[28] == 0,
            $"IHDR must be 8-bit RGBA non-interlaced, got depth={png[24]} colorType={png[25]}");

        var chunkNames = ReadChunkTypeNames(png);
        Check(chunkNames.SequenceEqual(new[] { "IHDR", "IDAT", "IEND" }),
            "encoded chunk sequence: " + string.Join(",", chunkNames));

        var decoded = ImageConversion.Load(png);
        Check(decoded.Width == 3 && decoded.Height == 2, $"roundtrip dimensions: {decoded.Width}x{decoded.Height}");
        Check(decoded.Rgba32.SequenceEqual(pixels), "roundtrip pixels: " + Convert.ToHexString(decoded.Rgba32));

        Check(ImageConversion.SavePng(image).SequenceEqual(png), "ImageConversion.SavePng equals TextureImage.SavePng");

        var single = new TextureImage(1, 1);
        single.SetPixel(0, 0, 7, 8, 9, 10);
        var singleDecoded = PngCodec.Decode(single.SavePng());
        Check(singleDecoded.Width == 1 && singleDecoded.Height == 1, "1x1 roundtrip dimensions");
        Check(singleDecoded.GetPixel(0, 0) == single.GetPixel(0, 0), "1x1 roundtrip pixel");
    }

    private static List<string> ReadChunkTypeNames(byte[] png)
    {
        var names = new List<string>();
        var offset = 8;
        while (offset + 12 <= png.Length)
        {
            var length = BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(offset, 4));
            names.Add(Encoding.ASCII.GetString(png, offset + 4, 4));
            offset += 12 + (int)length;
        }

        Check(offset == png.Length, $"chunk walk ended at {offset}, PNG length {png.Length}");
        return names;
    }

    // ---------- TX-04 ----------

    private static void Test_LoadAndDetect()
    {
        var png = Convert.FromBase64String(Png2x2RgbaBase64);

        var fromArray = ImageConversion.Load(png);
        var fromStream = ImageConversion.Load(new MemoryStream(png));
        Check(fromArray.Rgba32.SequenceEqual(fromStream.Rgba32), "byte[] and Stream loads must match");
        Check(fromStream.Width == 2 && fromStream.Height == 2, "stream load dimensions");

        var jpeg = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46 };
        var ktx2 = new byte[] { 0xAB, 0x4B, 0x54, 0x58, 0x20, 0x32, 0x30, 0xBB, 0x0D, 0x0A, 0x1A, 0x0A, 0x00 };

        Check(ImageConversion.DetectFormat(png) == ImageFileFormat.Png, "PNG detected by signature");
        Check(ImageConversion.DetectFormat(jpeg) == ImageFileFormat.Jpeg, "JPEG SOI detected");
        Check(ImageConversion.DetectFormat(ktx2) == ImageFileFormat.Ktx2, "KTX2 identifier detected");
        Check(ImageConversion.DetectFormat(Encoding.ASCII.GetBytes("plain text")) == ImageFileFormat.Unknown, "text is Unknown");
        Check(ImageConversion.DetectFormat(Array.Empty<byte>()) == ImageFileFormat.Unknown, "empty is Unknown");

        Check(ImageConversion.DetectMimeType(png) == "image/png", "mime png");
        Check(ImageConversion.DetectMimeType(jpeg) == "image/jpeg", "mime jpeg");
        Check(ImageConversion.DetectMimeType(ktx2) == "image/ktx2", "mime ktx2");
        Check(ImageConversion.DetectMimeType(new byte[] { 1, 2, 3 }) is null, "mime unknown → null");
        Check(ImageConversion.IsPng(png), "IsPng(png)");
        Check(!ImageConversion.IsPng(png.AsSpan(1)), "IsPng false when shifted by one byte");

        // ImportedTextureReadability → ToMarkNonReadable (UniGLTF TextureReadableParamExtensions).
        Check(ImportedTextureReadability.Auto.ToMarkNonReadable(applicationIsPlaying: true), "Auto + playing → non-readable");
        Check(!ImportedTextureReadability.Auto.ToMarkNonReadable(applicationIsPlaying: false), "Auto + editor → readable");
        Check(!ImportedTextureReadability.Readable.ToMarkNonReadable(applicationIsPlaying: true), "Readable → readable");
        Check(ImportedTextureReadability.NonReadable.ToMarkNonReadable(applicationIsPlaying: false), "NonReadable → non-readable");

        Expect<ArgumentNullException>(() => ImageConversion.Load((byte[])null!), "Load((byte[])null)");
        Expect<ArgumentNullException>(() => ImageConversion.Load((Stream)null!), "Load((Stream)null)");
    }

    // ---------- TX-05 ----------

    private static void Test_InvalidAndUnsupported()
    {
        var png = Convert.FromBase64String(Png2x2RgbaBase64);

        Expect<InvalidDataException>(() => ImageConversion.Load(Array.Empty<byte>()), "empty data");
        Expect<InvalidDataException>(() => ImageConversion.Load(Encoding.UTF8.GetBytes("not an image")), "garbage text");
        Expect<InvalidDataException>(() => ImageConversion.Load(new byte[] { 0xFF, 0xD8, 0xFF, 0xE0 }), "truncated JPEG (JPEG decoding is now supported → InvalidDataException)");
        Expect<NotSupportedException>(() => ImageConversion.Load(new byte[] { 0xAB, 0x4B, 0x54, 0x58, 0x20, 0x32, 0x30, 0xBB, 0x0D, 0x0A, 0x1A, 0x0A }), "KTX2 is recognised but unsupported");

        // Structural corruption.
        Expect<InvalidDataException>(() => PngCodec.Decode(png.AsSpan(0, 8)), "signature-only PNG");
        Expect<InvalidDataException>(() => PngCodec.Decode(png.AsSpan(0, 60)), "PNG cut inside a chunk");
        Expect<InvalidDataException>(() => PngCodec.Decode(png.AsSpan(0, png.Length - 12)), "PNG without IEND");

        var badCrc = (byte[])png.Clone();
        badCrc[16] ^= 0x01; // IHDR width byte
        Expect<InvalidDataException>(() => PngCodec.Decode(badCrc), "IHDR CRC mismatch");

        // Valid PNGs whose header is outside the old implemented slice: now supported by the round-3 codec.
        Check(ImageConversion.Load(Convert.FromBase64String(PngGray8Base64)).Width > 0, "8-bit grayscale decoded");
        Check(ImageConversion.Load(Convert.FromBase64String(PngPalette8Base64)).Width > 0, "8-bit palette decoded");
        Check(ImageConversion.Load(Convert.FromBase64String(PngRgba16Base64)).Width > 0, "16-bit RGBA decoded");
        Check(ImageConversion.Load(Convert.FromBase64String(PngInterlaced8Base64)).Width > 0, "Adam7 interlaced decoded");

        // Malformed IDAT streams (valid headers / CRCs, built at runtime).
        var badFilter = BuildTestPng(1, 1, 6, new byte[] { 9, 1, 2, 3, 4 });
        Expect<InvalidDataException>(() => PngCodec.Decode(badFilter), "scanline filter type 9");

        var shortRaw = BuildTestPng(2, 2, 6, new byte[] { 0, 1, 2, 3, 4 });
        Expect<InvalidDataException>(() => PngCodec.Decode(shortRaw), "decompressed data shorter than expected");

        var longRaw = BuildTestPng(1, 1, 6, new byte[] { 0, 1, 2, 3, 4, 5 });
        Expect<InvalidDataException>(() => PngCodec.Decode(longRaw), "decompressed data longer than expected");

        var notZlib = BuildTestPng(1, 1, 6, null, Encoding.ASCII.GetBytes("this is not a zlib stream"));
        Expect<InvalidDataException>(() => PngCodec.Decode(notZlib), "IDAT payload is not zlib");

        // TextureImage guards.
        Expect<ArgumentOutOfRangeException>(() => new TextureImage(0, 1), "zero width");
        Expect<ArgumentException>(() => new TextureImage(2, 2, new byte[3]), "wrong RGBA buffer length");
        var image = new TextureImage(2, 2);
        Expect<ArgumentOutOfRangeException>(() => image.GetPixel(2, 0), "GetPixel x out of range");
        Expect<ArgumentOutOfRangeException>(() => image.SetPixel(0, -1, 0, 0, 0, 0), "SetPixel y out of range");
    }

    /// <summary>Builds a minimal valid-chunk PNG (8-bit, non-interlaced) so malformed IDAT payloads can be tested.</summary>
    private static byte[] BuildTestPng(int width, int height, byte colorType, byte[]? rawScanlines, byte[]? compressedOverride = null)
    {
        using var output = new MemoryStream();
        output.Write(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }, 0, 8);

        var ihdr = new byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(ihdr.AsSpan(0, 4), (uint)width);
        BinaryPrimitives.WriteUInt32BigEndian(ihdr.AsSpan(4, 4), (uint)height);
        ihdr[8] = 8;
        ihdr[9] = colorType;
        WriteTestChunk(output, "IHDR", ihdr);

        byte[] idat;
        if (compressedOverride is not null)
        {
            idat = compressedOverride;
        }
        else
        {
            using var compressed = new MemoryStream();
            using (var zlib = new ZLibStream(compressed, CompressionLevel.Optimal, leaveOpen: true))
            {
                zlib.Write(rawScanlines!, 0, rawScanlines!.Length);
            }

            idat = compressed.ToArray();
        }

        WriteTestChunk(output, "IDAT", idat);
        WriteTestChunk(output, "IEND", Array.Empty<byte>());
        return output.ToArray();
    }

    private static void WriteTestChunk(Stream output, string type, byte[] data)
    {
        Span<byte> header = stackalloc byte[8];
        BinaryPrimitives.WriteUInt32BigEndian(header, (uint)data.Length);
        Encoding.ASCII.GetBytes(type, header[4..]);
        output.Write(header);
        output.Write(data, 0, data.Length);

        var crcInput = new byte[4 + data.Length];
        header[4..].CopyTo(crcInput);
        data.CopyTo(crcInput, 4);
        Span<byte> crc = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(crc, TestCrc32(crcInput));
        output.Write(crc);
    }

    private static uint TestCrc32(byte[] data)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var b in data)
        {
            crc ^= b;
            for (var k = 0; k < 8; k++)
            {
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
            }
        }

        return crc ^ 0xFFFFFFFFu;
    }

    // ---------- TX-06 ----------

    private static void Test_GltfImageMime()
    {
        Check(GltfImageMime.Classify("image/png") == GltfImageKind.Png, "image/png");
        Check(GltfImageMime.Classify("IMAGE/JPEG") == GltfImageKind.Jpeg, "case-insensitive image/jpeg");
        Check(GltfImageMime.Classify("image/ktx2") == GltfImageKind.Ktx2, "image/ktx2");
        Check(GltfImageMime.Classify("image/webp") == GltfImageKind.Unknown, "image/webp unknown");
        Check(GltfImageMime.Classify(null) == GltfImageKind.Unknown, "null unknown");
        Check(GltfImageMime.Classify("") == GltfImageKind.Unknown, "empty unknown");

        Check(GltfImageMime.IsDecodable("image/png"), "png is decodable");
        Check(GltfImageMime.IsDecodable("image/jpeg") && !GltfImageMime.IsDecodable("image/ktx2"), "jpeg decodable (now), ktx2 not");

        Check(GltfImageMime.GuessFromUri("data:image/png;base64,iVBORw0KGgo=") == "image/png", "data URI png");
        Check(GltfImageMime.GuessFromUri("data:image/jpeg;charset=utf-8;base64,/9j/") == "image/jpeg", "data URI jpeg with parameters");
        Check(GltfImageMime.GuessFromUri("data:image/webp;base64,UklGRg==") is null, "data URI webp unsupported");
        Check(GltfImageMime.GuessFromUri("data:,") is null, "data URI without media type");
        Check(GltfImageMime.GuessFromUri("textures/face.png") == "image/png", "png extension");
        Check(GltfImageMime.GuessFromUri("textures/face.JPG") == "image/jpeg", "jpg extension case-insensitive");
        Check(GltfImageMime.GuessFromUri("textures/face.jpeg") == "image/jpeg", "jpeg extension");
        Check(GltfImageMime.GuessFromUri("textures/face.ktx2") is null, "ktx2 extension not guessed (UniGLTF parity)");
        Check(GltfImageMime.GuessFromUri(null) is null, "null uri");
        Check(GltfImageMime.GuessFromUri("") is null, "empty uri");

        Check(GltfImageMime.Resolve(null, "textures/face.png") == "image/png", "resolve falls back to uri");
        Check(GltfImageMime.Resolve("image/jpeg", "textures/face.png") == "image/jpeg", "declared mimeType wins");
        Check(GltfImageMime.Resolve("", "textures/face.png") == "image/png", "empty declared mimeType falls back to uri");
    }

    // ---------- TX-07 ----------

    private static void Test_TextureTransform()
    {
        Check(TextureTransform.ExtensionName == "KHR_texture_transform", "extension name");

        using (var doc = JsonDocument.Parse("""
        {
          "index": 0,
          "texCoord": 1,
          "extensions": {
            "KHR_texture_transform": {
              "offset": [0.25, 0.5],
              "rotation": 0.5,
              "scale": [0.5, 0.25],
              "texCoord": 2
            }
          }
        }
        """))
        {
            var data = TextureTransform.ReadTextureInfo(doc.RootElement);
            NearVec(data.Offset, new Vector2(0.25f, 0.5f), "offset");
            NearVec(data.Scale, new Vector2(0.5f, 0.25f), "scale");
            Near(data.Rotation, 0.5f, "rotation");
            Check(data.TexCoord == 2, $"extension texCoord override: {data.TexCoord}");

            var (offset, scale) = data.ToUnityOffsetAndScale();
            NearVec(offset, new Vector2(0.25f, 0.25f), "vertical flip: offset.y = 1 - 0.5 - 0.25");
            NearVec(scale, new Vector2(0.5f, 0.25f), "vertical flip keeps scale");

            var (gltfOffset, gltfScale) = TextureTransform.GetOffsetAndScale(doc.RootElement);
            NearVec(gltfOffset, new Vector2(0.25f, 0.25f), "GetOffsetAndScale offset");
            NearVec(gltfScale, new Vector2(0.5f, 0.25f), "GetOffsetAndScale scale");
        }

        using (var doc = JsonDocument.Parse("""{"index": 0, "texCoord": 3}"""))
        {
            var data = TextureTransform.ReadTextureInfo(doc.RootElement);
            NearVec(data.Offset, Vector2.Zero, "no extension → offset 0");
            NearVec(data.Scale, Vector2.One, "no extension → scale 1");
            Near(data.Rotation, 0f, "no extension → rotation 0");
            Check(data.TexCoord == 3, "texCoord inherited from textureInfo");

            var (offset, scale) = TextureTransform.GetOffsetAndScale(doc.RootElement);
            NearVec(offset, Vector2.Zero, "identity offset");
            NearVec(scale, Vector2.One, "identity scale");
        }

        using (var doc = JsonDocument.Parse("""{"index": 0, "texCoord": 1, "extensions": {"KHR_texture_transform": {}}}"""))
        {
            var data = TextureTransform.ReadTextureInfo(doc.RootElement);
            NearVec(data.Offset, Vector2.Zero, "default offset");
            NearVec(data.Scale, Vector2.One, "default scale");
            Near(data.Rotation, 0f, "default rotation");
            Check(data.TexCoord == 1, "extension without texCoord falls back to textureInfo.texCoord");
        }

        var flipped = TextureTransform.VerticalFlipScaleOffset(new Vector2(2f, 3f), new Vector2(0.25f, 0.5f));
        NearVec(flipped.Scale, new Vector2(2f, 3f), "VerticalFlipScaleOffset scale");
        NearVec(flipped.Offset, new Vector2(0.25f, -2.5f), "VerticalFlipScaleOffset offset.y = 1 - 0.5 - 3");

        var other = new TextureTransformData(new Vector2(0.1f, 0.2f), new Vector2(2f, 3f), 0f, 0);
        var (otherOffset, otherScale) = other.ToUnityOffsetAndScale();
        NearVec(otherOffset, new Vector2(0.1f, -2.2f), "offset (0.1, 0.2) → (0.1, 1 - 0.2 - 3)");
        NearVec(otherScale, new Vector2(2f, 3f), "scale unchanged");
        NearVec(TextureTransformData.Identity.Offset, Vector2.Zero, "Identity offset");
        NearVec(TextureTransformData.Identity.Scale, Vector2.One, "Identity scale");
    }
}

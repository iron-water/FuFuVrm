using System.Buffers.Binary;

using FuFuVrm;

namespace FuFuVrm.Textures;

/// <summary>
/// Pure managed JPEG decoder for the baseline sequential DCT process (SOF0, 8-bit samples,
/// Huffman coding) — the JPEG flavour glTF 2.0 allows for <c>image/jpeg</c> and that
/// UnityEngine.ImageConversion.LoadImage accepts for ordinary JPEG textures.
///
/// Supported: 1 component (grayscale) and 3 components (YCbCr, converted to RGB; component ids
/// 'R','G','B' are passed through untransformed); arbitrary sampling factors (4:4:4, 4:2:2,
/// 4:2:0, ...) with nearest-neighbour chroma upsampling; 8-bit and 16-bit quantization tables;
/// restart intervals (DRI / RSTn); multiple scans; byte stuffing.
/// The decoder rests on the textbook pipeline: canonical Huffman tables → dequantized 8x8 DCT
/// coefficients → separable inverse DCT → level shift (+128) → component planes → colour
/// conversion → 8-bit RGBA32.
///
/// Explicit limitations (NotSupportedException): progressive (SOF2), extended sequential (SOF1),
/// lossless (SOF3), differential and arithmetic-coded frames, 12-bit precision, 4-component
/// (CMYK / YCCK) images and DNL-defined dimensions.
/// </summary>
public static class JpegCodec
{
    private const byte MarkerSoi = 0xD8;
    private const byte MarkerEoi = 0xD9;
    private const byte MarkerSos = 0xDA;
    private const byte MarkerDqt = 0xDB;
    private const byte MarkerDri = 0xDD;
    private const byte MarkerDht = 0xC4;
    private const byte MarkerSof0 = 0xC0;

    /// <summary>Zigzag index → natural (row-major, v * 8 + u) index of an 8x8 DCT block.</summary>
    private static readonly byte[] Zigzag =
    {
        0, 1, 8, 16, 9, 2, 3, 10,
        17, 24, 32, 25, 18, 11, 4, 5,
        12, 19, 26, 33, 40, 48, 41, 34,
        27, 20, 13, 6, 7, 14, 21, 28,
        35, 42, 49, 56, 57, 50, 43, 36,
        29, 22, 15, 23, 30, 37, 44, 51,
        58, 59, 52, 45, 38, 31, 39, 46,
        53, 60, 61, 54, 47, 55, 62, 63,
    };

    /// <summary>IdctCos[x * 8 + u] = C(u) * cos((2x + 1) * u * pi / 16), C(0) = 1/sqrt(2), C(u) = 1.</summary>
    private static readonly float[] IdctCos = BuildIdctCos();

    public static bool HasJpegSignature(ReadOnlySpan<byte> data) =>
        data.Length >= 3 && data[0] == 0xFF && data[1] == 0xD8 && data[2] == 0xFF;

    /// <summary>Decodes a baseline (SOF0) JPEG into an RGBA32 image (alpha is always 255).</summary>
    public static TextureImage Decode(ReadOnlySpan<byte> jpeg)
    {
        if (!HasJpegSignature(jpeg))
        {
            throw new InvalidDataException("Not a JPEG: missing the SOI marker (FF D8 FF).");
        }

        var data = jpeg.ToArray();
        var quantTables = new ushort[]?[4];
        var dcTables = new HuffmanTable?[4];
        var acTables = new HuffmanTable?[4];
        var restartInterval = 0;
        Frame? frame = null;
        var scanCount = 0;
        var pos = 2;

        while (pos < data.Length)
        {
            if (data[pos] != 0xFF)
            {
                throw new InvalidDataException($"JPEG: expected a marker at offset {pos}, found 0x{data[pos]:X2}.");
            }

            while (pos < data.Length && data[pos] == 0xFF)
            {
                pos++; // fill bytes
            }

            if (pos >= data.Length)
            {
                throw new InvalidDataException("JPEG is truncated: the marker code is missing after the 0xFF fill byte.");
            }

            var marker = data[pos++];
            if (marker == MarkerEoi)
            {
                break;
            }

            if (marker == MarkerSoi)
            {
                throw new InvalidDataException("JPEG contains a second SOI marker inside the stream.");
            }

            if (marker == 0x01 || (marker >= 0xD0 && marker <= 0xD7))
            {
                continue; // standalone markers: TEM, or RSTn outside entropy-coded data
            }

            if (pos + 2 > data.Length)
            {
                throw new InvalidDataException($"JPEG segment FF {marker:X2} is truncated (length field missing).");
            }

            var length = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(pos, 2));
            if (length < 2 || pos + length > data.Length)
            {
                throw new InvalidDataException($"JPEG segment FF {marker:X2} declares an invalid length {length}.");
            }

            var body = data.AsSpan(pos + 2, length - 2);
            pos += length;

            switch (marker)
            {
                case MarkerDqt:
                    ReadQuantizationTables(body, quantTables);
                    break;

                case MarkerDht:
                    ReadHuffmanTables(body, dcTables, acTables);
                    break;

                case MarkerDri:
                    if (body.Length != 2)
                    {
                        throw new InvalidDataException($"JPEG DRI segment must be 2 bytes, got {body.Length}.");
                    }

                    restartInterval = BinaryPrimitives.ReadUInt16BigEndian(body);
                    break;

                case MarkerSof0:
                    if (frame is not null)
                    {
                        throw new InvalidDataException("JPEG contains more than one frame header (SOF).");
                    }

                    frame = ReadFrame(body);
                    break;

                case MarkerSos:
                    if (frame is null)
                    {
                        throw new InvalidDataException("JPEG SOS segment appears before the frame header (SOF).");
                    }

                    pos = DecodeScan(data, pos, body, frame, quantTables, dcTables, acTables, restartInterval);
                    scanCount++;
                    break;

                case 0xC1:
                    throw new NotSupportedException(
                        "JPEG SOF1 (extended sequential) is not supported (limitation: baseline SOF0 only).");

                case 0xC2:
                    throw new NotSupportedException(
                        "Progressive JPEG (SOF2) is not supported (limitation: baseline SOF0 only).");

                case 0xC3:
                    throw new NotSupportedException(
                        "Lossless JPEG (SOF3) is not supported (limitation: baseline SOF0 only).");

                case 0xC5:
                case 0xC6:
                case 0xC7:
                    throw new NotSupportedException(
                        $"Differential JPEG (SOF{marker - 0xC0}) is not supported (limitation: baseline SOF0 only).");

                case 0xC9:
                case 0xCA:
                case 0xCB:
                case 0xCD:
                case 0xCE:
                case 0xCF:
                    throw new NotSupportedException(
                        $"Arithmetic-coded JPEG (SOF{marker - 0xC0}) is not supported (limitation: baseline Huffman SOF0 only).");

                case 0xCC:
                    throw new NotSupportedException(
                        "JPEG arithmetic coding conditioning (DAC) is not supported (limitation: Huffman coding only).");

                default:
                    break; // APPn, COM, DNL, ...: skipped
            }
        }

        if (frame is null)
        {
            throw new InvalidDataException("JPEG has no frame header (SOF).");
        }

        if (scanCount == 0)
        {
            throw new InvalidDataException("JPEG has no scan data (SOS).");
        }

        return frame.ToTextureImage();
    }

    // ---------- segment readers ----------

    private static void ReadQuantizationTables(ReadOnlySpan<byte> body, ushort[]?[] tables)
    {
        var p = 0;
        while (p < body.Length)
        {
            var precision = body[p] >> 4; // 0: 8-bit values, 1: 16-bit values
            var id = body[p] & 0x0F;
            if (id > 3)
            {
                throw new InvalidDataException($"JPEG DQT quantization table id {id} is invalid (valid: 0..3).");
            }

            p++;
            var table = new ushort[64];
            if (precision == 0)
            {
                if (p + 64 > body.Length)
                {
                    throw new InvalidDataException("JPEG DQT segment is truncated.");
                }

                for (var k = 0; k < 64; k++)
                {
                    table[Zigzag[k]] = body[p + k];
                }

                p += 64;
            }
            else if (precision == 1)
            {
                if (p + 128 > body.Length)
                {
                    throw new InvalidDataException("JPEG DQT segment is truncated.");
                }

                for (var k = 0; k < 64; k++)
                {
                    table[Zigzag[k]] = BinaryPrimitives.ReadUInt16BigEndian(body.Slice(p + k * 2, 2));
                }

                p += 128;
            }
            else
            {
                throw new InvalidDataException($"JPEG DQT precision code {precision} is invalid (0 = 8-bit, 1 = 16-bit).");
            }

            tables[id] = table;
        }
    }

    private static void ReadHuffmanTables(ReadOnlySpan<byte> body, HuffmanTable?[] dcTables, HuffmanTable?[] acTables)
    {
        var p = 0;
        while (p < body.Length)
        {
            if (p + 17 > body.Length)
            {
                throw new InvalidDataException("JPEG DHT segment is truncated.");
            }

            var tableClass = body[p] >> 4; // 0: DC, 1: AC
            var id = body[p] & 0x0F;
            if (tableClass > 1 || id > 3)
            {
                throw new InvalidDataException($"JPEG DHT table class/id {tableClass}/{id} is invalid.");
            }

            var counts = body.Slice(p + 1, 16);
            var total = 0;
            for (var i = 0; i < 16; i++)
            {
                total += counts[i];
            }

            if (total == 0 || total > 256)
            {
                throw new InvalidDataException($"JPEG DHT table declares {total} symbols (valid: 1..256).");
            }

            if (p + 17 + total > body.Length)
            {
                throw new InvalidDataException("JPEG DHT segment is truncated (symbol list).");
            }

            var table = new HuffmanTable(counts, body.Slice(p + 17, total));
            if (tableClass == 0)
            {
                dcTables[id] = table;
            }
            else
            {
                acTables[id] = table;
            }

            p += 17 + total;
        }
    }

    private static Frame ReadFrame(ReadOnlySpan<byte> body)
    {
        if (body.Length < 6)
        {
            throw new InvalidDataException("JPEG SOF segment is truncated.");
        }

        var precision = body[0];
        var height = BinaryPrimitives.ReadUInt16BigEndian(body.Slice(1, 2));
        var width = BinaryPrimitives.ReadUInt16BigEndian(body.Slice(3, 2));
        var count = body[5];

        if (precision != 8)
        {
            throw new NotSupportedException(
                $"JPEG sample precision {precision} is not supported (limitation: 8-bit baseline only).");
        }

        if (width == 0 || height == 0)
        {
            throw new NotSupportedException(
                $"JPEG frame with dimension {width}x{height} is not supported (limitation: the height must be in the SOF header, not DNL).");
        }

        if (count != 1 && count != 3)
        {
            throw new NotSupportedException(
                $"JPEG with {count} colour components is not supported (limitation: 1 grayscale or 3 YCbCr/RGB components only).");
        }

        if (body.Length < 6 + count * 3)
        {
            throw new InvalidDataException("JPEG SOF segment is truncated (component list).");
        }

        var components = new FrameComponent[count];
        for (var i = 0; i < count; i++)
        {
            var o = 6 + i * 3;
            var id = body[o];
            var sampling = body[o + 1];
            var h = sampling >> 4;
            var v = sampling & 0x0F;
            var quantTable = body[o + 2];
            if (h < 1 || h > 4 || v < 1 || v > 4)
            {
                throw new InvalidDataException($"JPEG component {id} has invalid sampling factors {h}x{v} (valid: 1..4).");
            }

            if (quantTable > 3)
            {
                throw new InvalidDataException($"JPEG component {id} references quantization table {quantTable} (valid: 0..3).");
            }

            components[i] = new FrameComponent
            {
                Id = id,
                HSampling = h,
                VSampling = v,
                QuantTableId = quantTable,
            };
        }

        return new Frame(width, height, components);
    }

    // ---------- entropy-coded scan ----------

    private static int DecodeScan(
        byte[] data,
        int pos,
        ReadOnlySpan<byte> sos,
        Frame frame,
        ushort[]?[] quantTables,
        HuffmanTable?[] dcTables,
        HuffmanTable?[] acTables,
        int restartInterval)
    {
        if (sos.Length < 1)
        {
            throw new InvalidDataException("JPEG SOS segment is empty.");
        }

        var count = sos[0];
        if (count < 1 || count > 4)
        {
            throw new InvalidDataException($"JPEG SOS declares {count} scan components (valid: 1..4).");
        }

        if (sos.Length < 1 + count * 2 + 3)
        {
            throw new InvalidDataException("JPEG SOS segment is truncated.");
        }

        var scan = new ScanState[count];
        for (var i = 0; i < count; i++)
        {
            var id = sos[1 + i * 2];
            var selector = sos[2 + i * 2];
            var dcId = selector >> 4;
            var acId = selector & 0x0F;
            var component = frame.Find(id)
                ?? throw new InvalidDataException($"JPEG SOS references component id {id}, which is not part of the frame.");
            var dc = dcTables[dcId]
                ?? throw new InvalidDataException($"JPEG component {id} selects DC Huffman table {dcId}, which is not defined (DHT).");
            var ac = acTables[acId]
                ?? throw new InvalidDataException($"JPEG component {id} selects AC Huffman table {acId}, which is not defined (DHT).");
            var quant = quantTables[component.QuantTableId]
                ?? throw new InvalidDataException(
                    $"JPEG component {id} selects quantization table {component.QuantTableId}, which is not defined (DQT).");
            scan[i] = new ScanState { Component = component, Dc = dc, Ac = ac, Quant = quant };
        }

        var spectralStart = sos[1 + count * 2];
        var spectralEnd = sos[2 + count * 2];
        var approximation = sos[3 + count * 2];
        if (spectralStart != 0 || spectralEnd != 63 || approximation != 0)
        {
            throw new NotSupportedException(
                $"JPEG scan with spectral selection {spectralStart}..{spectralEnd} and successive approximation {approximation} is not supported "
                + "(limitation: sequential baseline scans only).");
        }

        var end = FindEntropyEnd(data, pos);
        var reader = new BitReader(data, pos, end);
        var coefficients = new float[64];

        // DC predictions are differential and restart at every scan boundary.
        foreach (var s in scan)
        {
            s.Component.DcPrediction = 0;
        }

        int mcuCountX, mcuCountY;
        if (count == 1)
        {
            // Non-interleaved: one block per MCU, covering the component's own sample grid.
            var c = scan[0].Component;
            var compWidth = (frame.Width * c.HSampling + frame.HMax - 1) / frame.HMax;
            var compHeight = (frame.Height * c.VSampling + frame.VMax - 1) / frame.VMax;
            mcuCountX = (compWidth + 7) / 8;
            mcuCountY = (compHeight + 7) / 8;
        }
        else
        {
            mcuCountX = frame.McuCountX;
            mcuCountY = frame.McuCountY;
        }

        var totalMcus = mcuCountX * mcuCountY;
        var restartIndex = 0;
        for (var mcu = 0; mcu < totalMcus; mcu++)
        {
            if (restartInterval > 0 && mcu > 0 && mcu % restartInterval == 0)
            {
                reader.ReadRestart(restartIndex++);
                foreach (var s in scan)
                {
                    s.Component.DcPrediction = 0;
                }
            }

            var mcuX = mcu % mcuCountX;
            var mcuY = mcu / mcuCountX;
            if (count == 1)
            {
                DecodeBlock(reader, scan[0], mcuX * 8, mcuY * 8, coefficients);
            }
            else
            {
                foreach (var s in scan)
                {
                    var c = s.Component;
                    for (var v = 0; v < c.VSampling; v++)
                    {
                        for (var h = 0; h < c.HSampling; h++)
                        {
                            DecodeBlock(reader, s, (mcuX * c.HSampling + h) * 8, (mcuY * c.VSampling + v) * 8, coefficients);
                        }
                    }
                }
            }
        }

        return end;
    }

    /// <summary>Finds the offset of the first marker after the entropy-coded data (RSTn and stuffed bytes stay inside).</summary>
    private static int FindEntropyEnd(byte[] data, int start)
    {
        var i = start;
        while (i < data.Length)
        {
            if (data[i] != 0xFF)
            {
                i++;
                continue;
            }

            var j = i + 1;
            while (j < data.Length && data[j] == 0xFF)
            {
                j++; // fill bytes preceding a marker
            }

            if (j >= data.Length)
            {
                return data.Length; // truncated: the bit reader reports it
            }

            var m = data[j];
            if (m == 0x00)
            {
                i = j + 1; // byte-stuffed 0xFF data byte
                continue;
            }

            if (m >= 0xD0 && m <= 0xD7)
            {
                i = j + 1; // restart marker belongs to the entropy-coded data
                continue;
            }

            return i;
        }

        return data.Length;
    }

    private static void DecodeBlock(BitReader reader, ScanState scan, int blockX, int blockY, float[] coefficients)
    {
        Array.Clear(coefficients);
        var component = scan.Component;

        var dcSize = scan.Dc.Decode(reader);
        if (dcSize > 15)
        {
            throw new InvalidDataException($"JPEG DC coefficient category {dcSize} is invalid.");
        }

        component.DcPrediction += ReceiveExtend(reader, dcSize);
        coefficients[0] = component.DcPrediction * scan.Quant[0];

        var k = 1;
        while (k < 64)
        {
            var rs = scan.Ac.Decode(reader);
            var size = rs & 0x0F;
            var run = rs >> 4;
            if (size == 0)
            {
                if (run == 15)
                {
                    k += 16; // ZRL: sixteen zero coefficients
                    continue;
                }

                break; // EOB: rest of the block is zero
            }

            k += run;
            if (k > 63)
            {
                throw new InvalidDataException("JPEG AC coefficient run overshoots the end of the 8x8 block.");
            }

            var natural = Zigzag[k];
            coefficients[natural] = ReceiveExtend(reader, size) * scan.Quant[natural];
            k++;
        }

        Span<byte> pixels = stackalloc byte[64];
        InverseDct(coefficients, pixels);
        WriteBlock(component, blockX, blockY, pixels);
    }

    private static int ReceiveExtend(BitReader reader, int size)
    {
        if (size == 0)
        {
            return 0;
        }

        var value = reader.ReadBits(size);
        return value < 1 << (size - 1) ? value - (1 << size) + 1 : value;
    }

    private static void WriteBlock(FrameComponent component, int blockX, int blockY, ReadOnlySpan<byte> pixels)
    {
        var stride = component.Stride;
        var maxX = Math.Min(8, stride - blockX);
        var maxY = Math.Min(8, component.PlaneHeight - blockY);
        if (maxX < 8 || maxY < 8)
        {
            throw new InvalidDataException(
                $"JPEG block at ({blockX},{blockY}) exceeds the component plane ({stride}x{component.PlaneHeight}).");
        }

        for (var y = 0; y < 8; y++)
        {
            var row = pixels.Slice(y * 8, 8);
            row.CopyTo(component.Plane.AsSpan((blockY + y) * stride + blockX, 8));
        }
    }

    // ---------- inverse DCT ----------

    private static float[] BuildIdctCos()
    {
        var table = new float[64];
        for (var u = 0; u < 8; u++)
        {
            var c = u == 0 ? 1f / MathF.Sqrt(2f) : 1f;
            for (var x = 0; x < 8; x++)
            {
                table[x * 8 + u] = c * MathF.Cos((2 * x + 1) * u * MathF.PI / 16f);
            }
        }

        return table;
    }

    /// <summary>
    /// Separable 8x8 inverse DCT: f(x,y) = 1/4 * sum_v sum_u C(u) C(v) F(v,u) cos((2x+1)u pi/16) cos((2y+1)v pi/16),
    /// followed by the +128 level shift and clamping to 0..255.
    /// </summary>
    private static void InverseDct(ReadOnlySpan<float> block, Span<byte> output)
    {
        Span<float> intermediate = stackalloc float[64];

        // Pass 1: horizontal (u → x) for every frequency row v.
        for (var v = 0; v < 8; v++)
        {
            var row = block.Slice(v * 8, 8);
            for (var x = 0; x < 8; x++)
            {
                var cos = IdctCos.AsSpan(x * 8, 8);
                var sum = 0f;
                for (var u = 0; u < 8; u++)
                {
                    sum += cos[u] * row[u];
                }

                intermediate[v * 8 + x] = sum;
            }
        }

        // Pass 2: vertical (v → y) for every column x.
        for (var x = 0; x < 8; x++)
        {
            for (var y = 0; y < 8; y++)
            {
                var cos = IdctCos.AsSpan(y * 8, 8);
                var sum = 0f;
                for (var v = 0; v < 8; v++)
                {
                    sum += cos[v] * intermediate[v * 8 + x];
                }

                var value = (int)MathF.Round(0.25f * sum + 128f);
                output[y * 8 + x] = (byte)(value < 0 ? 0 : value > 255 ? 255 : value);
            }
        }
    }

    // ---------- colour conversion ----------

    private static byte ClampToByte(float value)
    {
        var i = (int)MathF.Round(value);
        return (byte)(i < 0 ? 0 : i > 255 ? 255 : i);
    }

    private static void YCbCrToRgb(int luma, int cb, int cr, out byte r, out byte g, out byte b)
    {
        var blue = cb - 128f;
        var red = cr - 128f;
        r = ClampToByte(luma + 1.402f * red);
        g = ClampToByte(luma - 0.344136f * blue - 0.714136f * red);
        b = ClampToByte(luma + 1.772f * blue);
    }

    // ---------- data structures ----------

    private sealed class FrameComponent
    {
        public int Id;
        public int HSampling = 1;
        public int VSampling = 1;
        public int QuantTableId;

        /// <summary>Block-aligned, zero-padded sample plane (8 samples per block, stride = blocksWide * 8).</summary>
        public byte[] Plane = Array.Empty<byte>();
        public int Stride;
        public int PlaneHeight;
        public int DcPrediction;
    }

    private sealed class ScanState
    {
        public FrameComponent Component = null!;
        public HuffmanTable Dc = null!;
        public HuffmanTable Ac = null!;
        public ushort[] Quant = null!;
    }

    private sealed class Frame
    {
        public Frame(int width, int height, FrameComponent[] components)
        {
            Width = width;
            Height = height;
            Components = components;

            foreach (var c in components)
            {
                HMax = Math.Max(HMax, c.HSampling);
                VMax = Math.Max(VMax, c.VSampling);
            }

            McuCountX = (width + 8 * HMax - 1) / (8 * HMax);
            McuCountY = (height + 8 * VMax - 1) / (8 * VMax);

            if ((long)width * height * TextureImage.BytesPerPixel > Array.MaxLength)
            {
                throw new NotSupportedException(
                    $"JPEG image {width}x{height} is too large for an in-memory RGBA32 buffer (limitation).");
            }

            foreach (var c in components)
            {
                c.Stride = McuCountX * c.HSampling * 8;
                c.PlaneHeight = McuCountY * c.VSampling * 8;
                var size = (long)c.Stride * c.PlaneHeight;
                if (size > Array.MaxLength)
                {
                    throw new NotSupportedException(
                        $"JPEG image {width}x{height} is too large for an in-memory RGBA32 buffer (limitation).");
                }

                c.Plane = new byte[(int)size];
            }
        }

        public int Width { get; }

        public int Height { get; }

        public FrameComponent[] Components { get; }

        public int HMax { get; }

        public int VMax { get; }

        public int McuCountX { get; }

        public int McuCountY { get; }

        public FrameComponent? Find(int id)
        {
            foreach (var c in Components)
            {
                if (c.Id == id)
                {
                    return c;
                }
            }

            return null;
        }

        public TextureImage ToTextureImage()
        {
            var image = new TextureImage(Width, Height);
            var rgba = image.Rgba32;

            // Adobe / TIFF convention: component ids 'R','G','B' mean the three components are already RGB.
            var directRgb = Components.Length == 3
                && Components[0].Id == (byte)'R'
                && Components[1].Id == (byte)'G'
                && Components[2].Id == (byte)'B';

            for (var y = 0; y < Height; y++)
            {
                for (var x = 0; x < Width; x++)
                {
                    var d = (y * Width + x) * TextureImage.BytesPerPixel;
                    if (Components.Length == 1)
                    {
                        var gray = Sample(Components[0], x, y);
                        rgba[d] = gray;
                        rgba[d + 1] = gray;
                        rgba[d + 2] = gray;
                    }
                    else
                    {
                        var c0 = Sample(Components[0], x, y);
                        var c1 = Sample(Components[1], x, y);
                        var c2 = Sample(Components[2], x, y);
                        if (directRgb)
                        {
                            rgba[d] = c0;
                            rgba[d + 1] = c1;
                            rgba[d + 2] = c2;
                        }
                        else
                        {
                            YCbCrToRgb(c0, c1, c2, out var r, out var g, out var b);
                            rgba[d] = r;
                            rgba[d + 1] = g;
                            rgba[d + 2] = b;
                        }
                    }

                    rgba[d + 3] = 255;
                }
            }

            return image;
        }

        /// <summary>Reads a component sample with nearest-neighbour upsampling to the full image grid.</summary>
        private byte Sample(FrameComponent component, int x, int y)
        {
            var sx = x * component.HSampling / HMax;
            var sy = y * component.VSampling / VMax;
            return component.Plane[sy * component.Stride + sx];
        }
    }

    /// <summary>Canonical (JPEG Annex C) Huffman table: bit-by-bit decode using per-length code ranges.</summary>
    private sealed class HuffmanTable
    {
        private readonly int[] _maxCode = new int[17];
        private readonly int[] _minCode = new int[17];
        private readonly int[] _valueOffset = new int[17];
        private readonly byte[] _values;

        public HuffmanTable(ReadOnlySpan<byte> counts, ReadOnlySpan<byte> values)
        {
            _values = values.ToArray();
            var code = 0;
            var index = 0;
            for (var length = 1; length <= 16; length++)
            {
                var n = counts[length - 1];
                if (n == 0)
                {
                    _maxCode[length] = -1;
                    _minCode[length] = 0;
                    _valueOffset[length] = 0;
                }
                else
                {
                    _minCode[length] = code;
                    _valueOffset[length] = index;
                    code += n;
                    _maxCode[length] = code - 1;
                    index += n;
                }

                code <<= 1;
            }
        }

        public int Decode(BitReader reader)
        {
            var code = 0;
            for (var length = 1; length <= 16; length++)
            {
                code = (code << 1) | reader.ReadBit();
                if (code <= _maxCode[length])
                {
                    var index = _valueOffset[length] + code - _minCode[length];
                    if ((uint)index < (uint)_values.Length)
                    {
                        return _values[index];
                    }

                    break;
                }
            }

            throw new InvalidDataException("JPEG Huffman code is invalid: no symbol matches the decoded bits.");
        }
    }

    /// <summary>MSB-first bit reader over an entropy-coded segment with 0xFF00 byte unstuffing.</summary>
    private sealed class BitReader
    {
        private readonly byte[] _data;
        private readonly int _end;
        private int _pos;
        private int _buffer;
        private int _bitsInBuffer;

        public BitReader(byte[] data, int start, int end)
        {
            _data = data;
            _pos = start;
            _end = end;
        }

        public int ReadBit()
        {
            if (_bitsInBuffer == 0)
            {
                _buffer = NextEntropyByte();
                _bitsInBuffer = 8;
            }

            _bitsInBuffer--;
            return (_buffer >> _bitsInBuffer) & 1;
        }

        public int ReadBits(int count)
        {
            var value = 0;
            for (var i = 0; i < count; i++)
            {
                value = (value << 1) | ReadBit();
            }

            return value;
        }

        /// <summary>Discards the remaining bits of the current byte and consumes the expected RSTn marker.</summary>
        public void ReadRestart(int expectedIndex)
        {
            _bitsInBuffer = 0;

            while (_pos + 1 < _end && _data[_pos] == 0xFF && _data[_pos + 1] == 0xFF)
            {
                _pos++; // fill byte before the marker
            }

            if (_pos + 1 >= _end || _data[_pos] != 0xFF)
            {
                throw new InvalidDataException("JPEG restart marker (RSTn) is missing in the entropy-coded data.");
            }

            var marker = _data[_pos + 1];
            if (marker < 0xD0 || marker > 0xD7)
            {
                throw new InvalidDataException(
                    $"JPEG restart position holds marker FF {marker:X2} instead of an RSTn marker.");
            }

            var actual = marker - 0xD0;
            if (actual != (expectedIndex & 7))
            {
                throw new InvalidDataException($"JPEG restart marker RST{expectedIndex & 7} expected, found RST{actual}.");
            }

            _pos += 2;
        }

        private int NextEntropyByte()
        {
            if (_pos >= _end)
            {
                throw new InvalidDataException("JPEG entropy-coded data is truncated.");
            }

            var b = _data[_pos++];
            if (b != 0xFF)
            {
                return b;
            }

            if (_pos >= _end || _data[_pos] != 0x00)
            {
                throw new InvalidDataException("JPEG entropy-coded data ends unexpectedly at a marker (truncated scan).");
            }

            _pos++;
            return 0xFF;
        }
    }
}

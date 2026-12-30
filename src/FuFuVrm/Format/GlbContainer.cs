using System.Buffers.Binary;
using System.Text;

namespace FuFuVrm;

/// <summary>
/// Binary glTF 2.0 container (.glb / .vrm / .vrma) reader and writer.
/// Zero third-party dependencies.
/// </summary>
public static class GlbContainer
{
    public const uint MagicGlTf = 0x46546C67; // "glTF"
    public const uint SupportedVersion = 2;
    public const uint ChunkTypeJson = 0x4E4F534A; // "JSON"
    public const uint ChunkTypeBin = 0x004E4942;  // "BIN\0"
    public const int DefaultMaxStreamBytes = 512 * 1024 * 1024; // 512 MiB safety cap

    public sealed record GlbChunks(byte[] JsonUtf8, byte[] BinaryBuffer)
    {
        public string Json => Encoding.UTF8.GetString(JsonUtf8).TrimEnd('\0', ' ');
    }

    public static bool HasGlbMagic(ReadOnlySpan<byte> data) =>
        data.Length >= 4 && BinaryPrimitives.ReadUInt32LittleEndian(data[0..4]) == MagicGlTf;

    public static GlbChunks Read(ReadOnlySpan<byte> data)
    {
        if (data.Length < 12)
            throw new InvalidDataException("GLB stream is shorter than the 12-byte header.");

        var magic = BinaryPrimitives.ReadUInt32LittleEndian(data[0..4]);
        if (magic != MagicGlTf)
            throw new InvalidDataException($"Invalid GLB magic 0x{magic:X8}; expected 'glTF'.");

        var version = BinaryPrimitives.ReadUInt32LittleEndian(data[4..8]);
        if (version != SupportedVersion)
            throw new NotSupportedException($"Unsupported glTF version {version}; expected 2.");

        var declaredLength = BinaryPrimitives.ReadUInt32LittleEndian(data[8..12]);
        if (declaredLength > (uint)data.Length || declaredLength < 20)
            throw new InvalidDataException($"Invalid GLB total length {declaredLength} (actual {data.Length}).");

        byte[]? jsonChunk = null;
        byte[] binChunk = [];
        var offset = 12;
        var chunkIndex = 0;
        var limit = (int)declaredLength;

        while (offset + 8 <= limit)
        {
            var chunkLength = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset, 4));
            var chunkType = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset + 4, 4));
            offset += 8;

            if (chunkLength > (uint)(limit - offset))
                throw new InvalidDataException($"GLB chunk overflows file bounds (len={chunkLength}, remaining={limit - offset}).");

            // Per glTF 2.0 §4.4.2.1, chunk 0 must be JSON.
            if (chunkIndex == 0 && chunkType != ChunkTypeJson)
                throw new InvalidDataException($"GLB chunk 0 must be JSON (got 0x{chunkType:X8}).");

            var slice = data.Slice(offset, (int)chunkLength);
            if (chunkType == ChunkTypeJson && jsonChunk is null)
                jsonChunk = slice.ToArray();
            else if (chunkType == ChunkTypeBin && binChunk.Length == 0)
                binChunk = slice.ToArray();

            offset += (int)chunkLength;
            // Advance past unaligned chunk tail if any non-conforming writer omitted padding.
            if ((chunkLength & 3u) != 0)
            {
                var padded = (offset + 3) & ~3;
                if (padded <= limit)
                    offset = padded;
            }
            chunkIndex++;
        }

        if (jsonChunk is null || jsonChunk.Length == 0)
            throw new InvalidDataException("GLB container is missing its mandatory JSON chunk.");

        return new GlbChunks(jsonChunk, binChunk);
    }

    public static GlbChunks Read(Stream stream, int maxBytes = DefaultMaxStreamBytes)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (maxBytes <= 0)
            throw new ArgumentOutOfRangeException(nameof(maxBytes));

        using var ms = new MemoryStream();
        var buffer = new byte[81920];
        long total = 0;
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            total += read;
            if (total > maxBytes)
                throw new InvalidDataException($"GLB stream exceeds maximum allowed size ({maxBytes} bytes).");
            ms.Write(buffer, 0, read);
        }

        return Read(ms.GetBuffer().AsSpan(0, (int)ms.Length));
    }

    public static byte[] Write(string jsonText, ReadOnlySpan<byte> binaryBuffer)
    {
        ArgumentNullException.ThrowIfNull(jsonText);
        var jsonRaw = Encoding.UTF8.GetBytes(jsonText);
        var jsonPad = (4 - (jsonRaw.Length % 4)) % 4;
        var jsonPaddedLen = checked(jsonRaw.Length + jsonPad);

        var hasBin = binaryBuffer.Length > 0;
        var binPad = hasBin ? (4 - (binaryBuffer.Length % 4)) % 4 : 0;
        var binPaddedLen = hasBin ? checked(binaryBuffer.Length + binPad) : 0;

        var totalLength = checked(12 + 8 + jsonPaddedLen + (hasBin ? 8 + binPaddedLen : 0));
        var output = new byte[totalLength];
        var span = output.AsSpan();

        BinaryPrimitives.WriteUInt32LittleEndian(span[0..4], MagicGlTf);
        BinaryPrimitives.WriteUInt32LittleEndian(span[4..8], SupportedVersion);
        BinaryPrimitives.WriteUInt32LittleEndian(span[8..12], (uint)totalLength);

        var offset = 12;
        BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(offset, 4), (uint)jsonPaddedLen);
        BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(offset + 4, 4), ChunkTypeJson);
        offset += 8;
        jsonRaw.CopyTo(span.Slice(offset, jsonRaw.Length));
        for (var i = 0; i < jsonPad; i++)
            span[offset + jsonRaw.Length + i] = (byte)' ';
        offset += jsonPaddedLen;

        if (hasBin)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(offset, 4), (uint)binPaddedLen);
            BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(offset + 4, 4), ChunkTypeBin);
            offset += 8;
            binaryBuffer.CopyTo(span.Slice(offset, binaryBuffer.Length));
        }

        return output;
    }
}

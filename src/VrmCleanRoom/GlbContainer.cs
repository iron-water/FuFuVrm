using System.Buffers.Binary;
using System.Text;

namespace VrmCleanRoom;

/// <summary>GLB container (glTF binary) reader: header + JSON chunk + optional BIN chunk.</summary>
public sealed record GlbContainer(string Json, byte[]? Binary)
{
    private const uint GlbMagic = 0x46546C67; // "glTF"
    private const uint ChunkJson = 0x4E4F534A; // "JSON"
    private const uint ChunkBin = 0x004E4942;  // "BIN\0"

    public static GlbContainer Parse(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 12)
        {
            throw new InvalidDataException("GLB header is truncated.");
        }

        var magic = BinaryPrimitives.ReadUInt32LittleEndian(bytes);
        if (magic != GlbMagic)
        {
            throw new InvalidDataException("Not a GLB container (bad magic).");
        }

        var version = BinaryPrimitives.ReadUInt32LittleEndian(bytes[4..]);
        if (version != 2)
        {
            throw new InvalidDataException($"Unsupported GLB version {version}.");
        }

        var declaredLength = BinaryPrimitives.ReadUInt32LittleEndian(bytes[8..]);
        if (declaredLength > bytes.Length)
        {
            throw new InvalidDataException("GLB length field exceeds the buffer.");
        }

        string? json = null;
        byte[]? bin = null;
        var offset = 12;
        var end = (int)declaredLength;
        while (offset + 8 <= end)
        {
            var chunkLength = (int)BinaryPrimitives.ReadUInt32LittleEndian(bytes[offset..]);
            var chunkType = BinaryPrimitives.ReadUInt32LittleEndian(bytes[(offset + 4)..]);
            offset += 8;
            if (chunkLength < 0 || offset + chunkLength > end)
            {
                throw new InvalidDataException("GLB chunk is truncated.");
            }

            var chunk = bytes.Slice(offset, chunkLength);
            if (chunkType == ChunkJson)
            {
                json = Encoding.UTF8.GetString(chunk).TrimEnd('\0', ' ');
            }
            else if (chunkType == ChunkBin)
            {
                bin = chunk.ToArray();
            }

            offset += chunkLength;
            offset = (offset + 3) & ~3; // chunks are 4-byte aligned
        }

        if (json is null)
        {
            throw new InvalidDataException("GLB has no JSON chunk.");
        }

        return new GlbContainer(json, bin);
    }
}

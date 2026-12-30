using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using System.Text.Json;

using FuFuVrm;
using FuFuVrm.SpringBone;

namespace FuFuVrm.Spec;

/// <summary>
/// Minimal glTF 2.0 accessor reader (float vec2/vec3/vec4, normalised integer components, indices).
/// Works on plain JSON glTF with data-URI buffers or a GLB binary chunk for buffer 0.
/// </summary>
public sealed class GltfAccessors : IDisposable
{
    private const int ComponentByte = 5120;
    private const int ComponentUnsignedByte = 5121;
    private const int ComponentShort = 5122;
    private const int ComponentUnsignedShort = 5123;
    private const int ComponentUnsignedInt = 5125;
    private const int ComponentFloat = 5126;

    private readonly JsonDocument _document;
    private readonly JsonElement _root;
    private readonly byte[]? _bin;

    public GltfAccessors(string json, byte[]? bin)
    {
        _document = JsonDocument.Parse(json);
        _root = _document.RootElement;
        _bin = bin;
    }

    public void Dispose() => _document.Dispose();

    public float[] ReadFloats(int accessorIndex)
    {
        var accessor = GetAccessor(accessorIndex);
        var components = ComponentCount(accessor);
        var componentType = accessor.GetProperty("componentType").GetInt32();
        var count = accessor.GetProperty("count").GetInt32();
        var normalized = accessor.TryGetProperty("normalized", out var n) && n.ValueKind == JsonValueKind.True;

        var (buffer, baseOffset, stride) = ResolveBuffer(accessor, components * ComponentSize(componentType));
        var result = new float[count * components];
        for (var i = 0; i < count; i++)
        {
            var elementOffset = baseOffset + i * stride;
            for (var c = 0; c < components; c++)
            {
                result[i * components + c] = ReadComponentAsFloat(buffer, elementOffset + c * ComponentSize(componentType), componentType, normalized);
            }
        }

        return result;
    }

    public Vector2[] ReadVec2(int accessorIndex)
    {
        var floats = ReadFloats(accessorIndex);
        var result = new Vector2[floats.Length / 2];
        for (var i = 0; i < result.Length; i++)
        {
            result[i] = new Vector2(floats[i * 2], floats[i * 2 + 1]);
        }

        return result;
    }

    public Vector3[] ReadVec3(int accessorIndex)
    {
        var floats = ReadFloats(accessorIndex);
        var result = new Vector3[floats.Length / 3];
        for (var i = 0; i < result.Length; i++)
        {
            result[i] = new Vector3(floats[i * 3], floats[i * 3 + 1], floats[i * 3 + 2]);
        }

        return result;
    }

    public Vector4[] ReadVec4(int accessorIndex)
    {
        var floats = ReadFloats(accessorIndex);
        var result = new Vector4[floats.Length / 4];
        for (var i = 0; i < result.Length; i++)
        {
            result[i] = new Vector4(floats[i * 4], floats[i * 4 + 1], floats[i * 4 + 2], floats[i * 4 + 3]);
        }

        return result;
    }

    public uint[] ReadIndices(int accessorIndex)
    {
        var accessor = GetAccessor(accessorIndex);
        var componentType = accessor.GetProperty("componentType").GetInt32();
        if (componentType is not (ComponentUnsignedByte or ComponentUnsignedShort or ComponentUnsignedInt))
        {
            throw new InvalidDataException($"Accessor {accessorIndex} is not an index accessor (componentType={componentType}).");
        }

        var count = accessor.GetProperty("count").GetInt32();
        var (buffer, baseOffset, stride) = ResolveBuffer(accessor, ComponentSize(componentType));
        var result = new uint[count];
        for (var i = 0; i < count; i++)
        {
            var offset = baseOffset + i * stride;
            result[i] = componentType switch
            {
                ComponentUnsignedByte => buffer[offset],
                ComponentUnsignedShort => BinaryPrimitives.ReadUInt16LittleEndian(buffer.AsSpan(offset)),
                _ => BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(offset)),
            };
        }

        return result;
    }

    private JsonElement GetAccessor(int accessorIndex)
    {
        if (!_root.TryGetProperty("accessors", out var accessors) || accessors.ValueKind != JsonValueKind.Array
            || accessorIndex < 0 || accessorIndex >= accessors.GetArrayLength())
        {
            throw new InvalidDataException($"Accessor {accessorIndex} not found.");
        }

        return accessors[accessorIndex];
    }

    private (byte[] Buffer, int BaseOffset, int Stride) ResolveBuffer(JsonElement accessor, int elementSize)
    {
        if (!accessor.TryGetProperty("bufferView", out var viewIndexElement) || viewIndexElement.ValueKind != JsonValueKind.Number)
        {
            throw new InvalidDataException("Sparse / bufferView-less accessors are not supported.");
        }

        var viewIndex = viewIndexElement.GetInt32();
        var views = _root.GetProperty("bufferViews");
        var view = views[viewIndex];
        var bufferIndex = view.TryGetProperty("buffer", out var b) ? b.GetInt32() : 0;
        var buffer = ResolveBufferBytes(bufferIndex);
        var viewOffset = view.TryGetProperty("byteOffset", out var vo) ? vo.GetInt32() : 0;
        var accessorOffset = accessor.TryGetProperty("byteOffset", out var ao) ? ao.GetInt32() : 0;
        var stride = view.TryGetProperty("byteStride", out var s) && s.GetInt32() > 0 ? s.GetInt32() : elementSize;
        return (buffer, viewOffset + accessorOffset, stride);
    }

    private byte[] ResolveBufferBytes(int bufferIndex)
    {
        if (!_root.TryGetProperty("buffers", out var buffers) || buffers.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException("glTF has no buffers.");
        }

        var buffer = buffers[bufferIndex];
        if (buffer.TryGetProperty("uri", out var uriElement) && uriElement.GetString() is { Length: > 0 } uri)
        {
            const string prefix = "data:";
            var comma = uri.IndexOf(',');
            if (!uri.StartsWith(prefix, StringComparison.Ordinal) || comma < 0)
            {
                throw new InvalidDataException("Only data-URI buffers are supported.");
            }

            var payload = uri[(comma + 1)..];
            if (!uri[..comma].EndsWith(";base64", StringComparison.OrdinalIgnoreCase))
            {
                return Encoding.UTF8.GetBytes(Uri.UnescapeDataString(payload));
            }

            return Convert.FromBase64String(payload);
        }

        return bufferIndex == 0 && _bin is not null
            ? _bin
            : throw new InvalidDataException($"Buffer {bufferIndex} has no data (no uri, no GLB BIN chunk).");
    }

    private static int ComponentCount(JsonElement accessor)
    {
        var type = accessor.GetProperty("type").GetString();
        return type switch
        {
            "SCALAR" => 1,
            "VEC2" => 2,
            "VEC3" => 3,
            "VEC4" => 4,
            "MAT2" => 4,
            "MAT3" => 9,
            "MAT4" => 16,
            _ => throw new InvalidDataException($"Unknown accessor type '{type}'."),
        };
    }

    private static int ComponentSize(int componentType) => componentType switch
    {
        ComponentByte or ComponentUnsignedByte => 1,
        ComponentShort or ComponentUnsignedShort => 2,
        ComponentUnsignedInt or ComponentFloat => 4,
        _ => throw new InvalidDataException($"Unsupported componentType {componentType}."),
    };

    private static float ReadComponentAsFloat(byte[] buffer, int offset, int componentType, bool normalized)
    {
        switch (componentType)
        {
            case ComponentFloat:
                return BinaryPrimitives.ReadSingleLittleEndian(buffer.AsSpan(offset));
            case ComponentByte:
                return normalized ? MathF.Max(buffer[offset] / 127f, -1f) : (sbyte)buffer[offset];
            case ComponentUnsignedByte:
                return normalized ? buffer[offset] / 255f : buffer[offset];
            case ComponentShort:
                return normalized ? MathF.Max((short)BinaryPrimitives.ReadUInt16LittleEndian(buffer.AsSpan(offset)) / 32767f, -1f)
                    : (short)BinaryPrimitives.ReadUInt16LittleEndian(buffer.AsSpan(offset));
            case ComponentUnsignedShort:
                return normalized ? BinaryPrimitives.ReadUInt16LittleEndian(buffer.AsSpan(offset)) / 65535f
                    : BinaryPrimitives.ReadUInt16LittleEndian(buffer.AsSpan(offset));
            case ComponentUnsignedInt:
                return BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(offset));
            default:
                throw new InvalidDataException($"Unsupported componentType {componentType}.");
        }
    }
}

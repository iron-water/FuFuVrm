using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

using FuFuVrm;
using FuFuVrm.Spec;

namespace FuFuVrm.Export;

/// <summary>
/// Deterministic glTF 2.0 accessor writer for the export path: float arrays (SCALAR/VEC2/VEC3/VEC4)
/// and uint index buffers become one bufferView + one accessor each, packed into a single buffer
/// that is emitted as a base64 data URI.
///
/// Layout contract (equal input always produces byte-identical output):
///   · buffer 0 is a <c>data:application/octet-stream;base64,...</c> URI — no external .bin file;
///   · one bufferView per accessor, tightly packed (no byteStride), every view starts 4-byte aligned;
///   · float data is componentType 5126 (FLOAT), little-endian, accessor.min/max filled per component;
///   · indices use the smallest of UNSIGNED_BYTE (5121) / UNSIGNED_SHORT (5123) / UNSIGNED_INT (5125)
///     that fits the largest index, and carry no min/max.
/// The produced JSON is readable by <see cref="GltfAccessors"/> (it takes the data-URI buffer path).
/// Things glTF cannot express are rejected instead of being silently dropped: an empty array
/// (accessor.count must be >= 1) and non-finite floats (NaN / ±Infinity).
/// </summary>
public sealed class GltfAccessorWriter
{
    public const string Generator = "VrmCleanRoom GltfAccessorWriter";

    private const int ComponentUnsignedByte = 5121;
    private const int ComponentUnsignedShort = 5123;
    private const int ComponentUnsignedInt = 5125;
    private const int ComponentFloat = 5126;

    private static readonly JsonWriterOptions Options = new()
    {
        Indented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly MemoryStream _buffer = new();
    private readonly List<ViewRecord> _views = new();
    private readonly List<AccessorRecord> _accessors = new();

    /// <summary>Number of accessors written so far (== number of bufferViews).</summary>
    public int AccessorCount => _accessors.Count;

    /// <summary>Number of bufferViews written so far (one per accessor).</summary>
    public int BufferViewCount => _views.Count;

    /// <summary>Current buffer size in bytes (always a multiple of 4).</summary>
    public int BufferLength => (int)_buffer.Length;

    /// <summary>Writes a SCALAR float accessor (one float per element) and returns its index.</summary>
    public int AddFloats(ReadOnlySpan<float> values) => AddFloatAccessor(values, 1, "SCALAR");

    /// <summary>Writes a VEC2 float accessor and returns its index.</summary>
    public int AddVec2(ReadOnlySpan<Vector2> values)
    {
        var flat = new float[values.Length * 2];
        for (var i = 0; i < values.Length; i++)
        {
            flat[i * 2] = values[i].X;
            flat[i * 2 + 1] = values[i].Y;
        }

        return AddFloatAccessor(flat, 2, "VEC2");
    }

    /// <summary>Writes a VEC3 float accessor and returns its index.</summary>
    public int AddVec3(ReadOnlySpan<Vector3> values)
    {
        var flat = new float[values.Length * 3];
        for (var i = 0; i < values.Length; i++)
        {
            flat[i * 3] = values[i].X;
            flat[i * 3 + 1] = values[i].Y;
            flat[i * 3 + 2] = values[i].Z;
        }

        return AddFloatAccessor(flat, 3, "VEC3");
    }

    /// <summary>Writes a VEC4 float accessor and returns its index.</summary>
    public int AddVec4(ReadOnlySpan<Vector4> values)
    {
        var flat = new float[values.Length * 4];
        for (var i = 0; i < values.Length; i++)
        {
            flat[i * 4] = values[i].X;
            flat[i * 4 + 1] = values[i].Y;
            flat[i * 4 + 2] = values[i].Z;
            flat[i * 4 + 3] = values[i].W;
        }

        return AddFloatAccessor(flat, 4, "VEC4");
    }

    /// <summary>
    /// Writes a SCALAR index accessor (glTF primitive.indices) and returns its index.
    /// The component type is the smallest unsigned type that fits the largest index.
    /// </summary>
    public int AddIndices(ReadOnlySpan<uint> indices)
    {
        if (indices.Length == 0)
        {
            throw new ArgumentException(
                "glTF accessor.count must be >= 1: an empty index buffer has no accessor representation.", nameof(indices));
        }

        var maxIndex = 0u;
        for (var i = 0; i < indices.Length; i++)
        {
            if (indices[i] > maxIndex)
            {
                maxIndex = indices[i];
            }
        }

        var componentType = maxIndex <= byte.MaxValue ? ComponentUnsignedByte
            : maxIndex <= ushort.MaxValue ? ComponentUnsignedShort
            : ComponentUnsignedInt;
        var componentSize = componentType == ComponentUnsignedByte ? 1
            : componentType == ComponentUnsignedShort ? 2
            : 4;

        var byteOffset = (int)_buffer.Length;
        var scratch = new byte[sizeof(uint)];
        for (var i = 0; i < indices.Length; i++)
        {
            switch (componentSize)
            {
                case 1:
                    _buffer.WriteByte((byte)indices[i]);
                    break;
                case 2:
                    BinaryPrimitives.WriteUInt16LittleEndian(scratch, (ushort)indices[i]);
                    _buffer.Write(scratch, 0, 2);
                    break;
                default:
                    BinaryPrimitives.WriteUInt32LittleEndian(scratch, indices[i]);
                    _buffer.Write(scratch, 0, 4);
                    break;
            }
        }

        var byteLength = indices.Length * componentSize;
        PadTo4();
        _views.Add(new ViewRecord(byteOffset, byteLength));
        _accessors.Add(new AccessorRecord(_views.Count - 1, componentType, indices.Length, "SCALAR", null, null));
        return _accessors.Count - 1;
    }

    /// <summary>Raw buffer bytes (4-byte padded).</summary>
    public byte[] ToBuffer() => _buffer.ToArray();

    /// <summary>The buffer as a base64 data URI (application/octet-stream).</summary>
    public string ToDataUri() => "data:application/octet-stream;base64," + Convert.ToBase64String(ToBuffer());

    /// <summary>
    /// A minimal glTF 2.0 document (asset + buffers + bufferViews + accessors).
    /// With no accessors written, only <c>asset</c> is emitted (an empty buffer is not valid glTF).
    /// </summary>
    public string ToJson()
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, Options))
        {
            writer.WriteStartObject();

            writer.WritePropertyName("asset");
            writer.WriteStartObject();
            writer.WriteString("version", "2.0");
            writer.WriteString("generator", Generator);
            writer.WriteEndObject();

            if (_accessors.Count > 0)
            {
                writer.WritePropertyName("buffers");
                writer.WriteStartArray();
                writer.WriteStartObject();
                writer.WriteNumber("byteLength", _buffer.Length);
                writer.WriteString("uri", ToDataUri());
                writer.WriteEndObject();
                writer.WriteEndArray();

                writer.WritePropertyName("bufferViews");
                writer.WriteStartArray();
                foreach (var view in _views)
                {
                    writer.WriteStartObject();
                    writer.WriteNumber("buffer", 0);
                    writer.WriteNumber("byteOffset", view.ByteOffset);
                    writer.WriteNumber("byteLength", view.ByteLength);
                    writer.WriteEndObject();
                }

                writer.WriteEndArray();

                writer.WritePropertyName("accessors");
                writer.WriteStartArray();
                foreach (var accessor in _accessors)
                {
                    writer.WriteStartObject();
                    writer.WriteNumber("bufferView", accessor.BufferView);
                    writer.WriteNumber("componentType", accessor.ComponentType);
                    writer.WriteNumber("count", accessor.Count);
                    writer.WriteString("type", accessor.Type);
                    if (accessor.Min is not null && accessor.Max is not null)
                    {
                        writer.WritePropertyName("min");
                        WriteFloatArray(writer, accessor.Min);
                        writer.WritePropertyName("max");
                        WriteFloatArray(writer, accessor.Max);
                    }

                    writer.WriteEndObject();
                }

                writer.WriteEndArray();
            }

            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private int AddFloatAccessor(ReadOnlySpan<float> values, int components, string type)
    {
        if (values.Length == 0)
        {
            throw new ArgumentException(
                "glTF accessor.count must be >= 1: an empty array has no accessor representation (omit the attribute instead).",
                nameof(values));
        }

        if (values.Length % components != 0)
        {
            throw new ArgumentException($"{values.Length} floats is not a multiple of {components} components.", nameof(values));
        }

        var min = new float[components];
        var max = new float[components];
        for (var c = 0; c < components; c++)
        {
            min[c] = float.PositiveInfinity;
            max[c] = float.NegativeInfinity;
        }

        for (var i = 0; i < values.Length; i++)
        {
            var value = values[i];
            if (!float.IsFinite(value))
            {
                throw new ArgumentException(
                    $"Accessor data contains a non-finite float ({value}) at component {i}; glTF floats must be finite.",
                    nameof(values));
            }

            var c = i % components;
            if (value < min[c])
            {
                min[c] = value;
            }

            if (value > max[c])
            {
                max[c] = value;
            }
        }

        var byteOffset = (int)_buffer.Length;
        Span<byte> scratch = stackalloc byte[sizeof(float)];
        for (var i = 0; i < values.Length; i++)
        {
            BinaryPrimitives.WriteSingleLittleEndian(scratch, values[i]);
            _buffer.Write(scratch);
        }

        var byteLength = values.Length * sizeof(float);
        PadTo4();
        _views.Add(new ViewRecord(byteOffset, byteLength));
        _accessors.Add(new AccessorRecord(_views.Count - 1, ComponentFloat, values.Length / components, type, min, max));
        return _accessors.Count - 1;
    }

    private void PadTo4()
    {
        while ((_buffer.Length & 3) != 0)
        {
            _buffer.WriteByte(0);
        }
    }

    private static void WriteFloatArray(Utf8JsonWriter writer, float[] values)
    {
        writer.WriteStartArray();
        foreach (var value in values)
        {
            writer.WriteNumberValue(value);
        }

        writer.WriteEndArray();
    }

    private readonly record struct ViewRecord(int ByteOffset, int ByteLength);

    private readonly record struct AccessorRecord(
        int BufferView, int ComponentType, int Count, string Type, float[]? Min, float[]? Max);
}

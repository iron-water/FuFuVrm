using System.Globalization;
using System.Numerics;
using System.Text.Json;

using FuFuVrm;
using FuFuVrm.Spec;
using FuFuVrm.SpringBone;

namespace FuFuVrm.MeshData;

/// <summary>Result of reading glTF meshes and skins: parallel lists in glTF index order.</summary>
public sealed class VrmMeshSet
{
    public List<VrmMesh> Meshes { get; } = new();

    public List<VrmSkin> Skins { get; } = new();
}

/// <summary>
/// Builds <see cref="VrmMesh"/> / <see cref="VrmSkin"/> from glTF 2.0 JSON + BIN bytes
/// (the clean-room counterpart of UniVRM's MeshReader / ModelReader per-primitive part).
/// Supported: primitive attributes POSITION / NORMAL / TEXCOORD_0 / COLOR_0 / JOINTS_0 / WEIGHTS_0,
/// primitive.indices, primitive.targets (POSITION / NORMAL deltas), mesh.weights,
/// mesh.extras.targetNames and skins[].joints / inverseBindMatrices / skeleton.
/// </summary>
public static class VrmMeshReader
{
    public static VrmMeshSet ReadFromGlb(ReadOnlySpan<byte> glb)
    {
        var container = GlbContainer.Read(glb);
        return Read(container.Json, container.BinaryBuffer);
    }

    public static VrmMeshSet Read(string json, byte[]? bin = null)
    {
        ArgumentNullException.ThrowIfNull(json);
        using var document = JsonDocument.Parse(json);
        using var accessors = new GltfAccessors(json, bin);
        var root = document.RootElement;
        var result = new VrmMeshSet();

        if (root.TryGetProperty("meshes", out var meshes) && meshes.ValueKind == JsonValueKind.Array)
        {
            foreach (var mesh in meshes.EnumerateArray())
            {
                result.Meshes.Add(ReadMesh(mesh, accessors));
            }
        }

        if (root.TryGetProperty("skins", out var skins) && skins.ValueKind == JsonValueKind.Array)
        {
            foreach (var skin in skins.EnumerateArray())
            {
                result.Skins.Add(ReadSkin(skin, accessors));
            }
        }

        return result;
    }

    // ---------- meshes ----------

    private static VrmMesh ReadMesh(JsonElement mesh, GltfAccessors accessors)
    {
        var result = new VrmMesh { Name = Str(mesh, "name") };
        if (mesh.TryGetProperty("primitives", out var primitives) && primitives.ValueKind == JsonValueKind.Array)
        {
            foreach (var primitive in primitives.EnumerateArray())
            {
                result.Primitives.Add(ReadPrimitive(primitive, accessors));
            }

            ReadMorphTargets(mesh, primitives, result, accessors);
        }

        result.Weights = ReadWeights(mesh, result.MorphTargets.Count);
        return result;
    }

    private static VrmPrimitive ReadPrimitive(JsonElement primitive, GltfAccessors accessors)
    {
        if (!primitive.TryGetProperty("attributes", out var attributes) || attributes.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException("glTF primitive has no attributes object.");
        }

        if (!TryAccessorIndex(attributes, "POSITION", out var positionAccessor))
        {
            throw new InvalidDataException("glTF primitive has no POSITION attribute.");
        }

        var result = new VrmPrimitive { Positions = accessors.ReadVec3(positionAccessor) };
        var vertexCount = result.Positions.Length;

        if (TryAccessorIndex(attributes, "NORMAL", out var normalAccessor))
        {
            var normals = accessors.ReadVec3(normalAccessor);
            RequireCount(normals.Length, vertexCount, "NORMAL");
            result.Normals = normals;
        }

        if (TryAccessorIndex(attributes, "TEXCOORD_0", out var uvAccessor))
        {
            var uvs = accessors.ReadVec2(uvAccessor);
            RequireCount(uvs.Length, vertexCount, "TEXCOORD_0");
            result.Uvs = uvs;
        }

        if (TryAccessorIndex(attributes, "COLOR_0", out var colorAccessor))
        {
            result.Colors = ReadColors(accessors, colorAccessor, vertexCount);
        }

        if (TryAccessorIndex(attributes, "JOINTS_0", out var jointsAccessor))
        {
            result.Joints4 = ReadJoints(accessors, jointsAccessor, vertexCount);
        }

        if (TryAccessorIndex(attributes, "WEIGHTS_0", out var weightsAccessor))
        {
            var weights = accessors.ReadVec4(weightsAccessor);
            RequireCount(weights.Length, vertexCount, "WEIGHTS_0");
            result.Weights4 = weights;
        }

        if (primitive.TryGetProperty("indices", out var indices) && indices.ValueKind == JsonValueKind.Number)
        {
            result.Indices = accessors.ReadIndices(indices.GetInt32());
        }
        else
        {
            // VrmLib: a primitive without indices is drawn as the implicit 0..count-1 sequence.
            result.Indices = new uint[vertexCount];
            for (var i = 0; i < vertexCount; i++)
            {
                result.Indices[i] = (uint)i;
            }
        }

        if (primitive.TryGetProperty("material", out var material) && material.ValueKind == JsonValueKind.Number)
        {
            result.MaterialIndex = material.GetInt32();
        }

        return result;
    }

    private static void ReadMorphTargets(JsonElement mesh, JsonElement primitives, VrmMesh result, GltfAccessors accessors)
    {
        JsonElement source = default;
        JsonElement targetsArray = default;
        var vertexCount = 0;
        var found = false;
        for (var i = 0; i < result.Primitives.Count; i++)
        {
            var primitive = primitives[i];
            if (primitive.TryGetProperty("targets", out var targets)
                && targets.ValueKind == JsonValueKind.Array
                && targets.GetArrayLength() > 0)
            {
                source = primitive;
                targetsArray = targets;
                vertexCount = result.Primitives[i].VertexCount;
                found = true;
                break;
            }
        }

        if (!found)
        {
            return;
        }

        var names = ReadTargetNames(mesh, source);
        var targetIndex = 0;
        foreach (var target in targetsArray.EnumerateArray())
        {
            var morph = new VrmMorphTarget
            {
                Name = targetIndex < names.Count ? names[targetIndex] : targetIndex.ToString(CultureInfo.InvariantCulture),
                PositionDeltas = new Vector3[vertexCount],
            };

            if (target.ValueKind == JsonValueKind.Object)
            {
                if (TryAccessorIndex(target, "POSITION", out var targetPositionAccessor))
                {
                    var deltas = accessors.ReadVec3(targetPositionAccessor);
                    RequireCount(deltas.Length, vertexCount, "target POSITION");
                    morph.PositionDeltas = deltas;
                }

                if (TryAccessorIndex(target, "NORMAL", out var targetNormalAccessor))
                {
                    var normalDeltas = accessors.ReadVec3(targetNormalAccessor);
                    RequireCount(normalDeltas.Length, vertexCount, "target NORMAL");
                    morph.NormalDeltas = normalDeltas;
                }
            }

            result.MorphTargets.Add(morph);
            targetIndex++;
        }
    }

    private static float[] ReadWeights(JsonElement mesh, int morphTargetCount)
    {
        if (mesh.TryGetProperty("weights", out var weights) && weights.ValueKind == JsonValueKind.Array)
        {
            var result = new float[weights.GetArrayLength()];
            for (var i = 0; i < result.Length; i++)
            {
                result[i] = weights[i].GetSingle();
            }

            return result;
        }

        // glTF: every morph target defaults to weight 0 when mesh.weights is absent.
        return morphTargetCount > 0 ? new float[morphTargetCount] : Array.Empty<float>();
    }

    private static List<string> ReadTargetNames(JsonElement mesh, JsonElement sourcePrimitive)
    {
        if (TryTargetNames(mesh, out var names) || TryTargetNames(sourcePrimitive, out names))
        {
            return names;
        }

        // No extras: VrmLib falls back to "0", "1", ... (handled by the caller's index fallback).
        return new List<string>();
    }

    private static bool TryTargetNames(JsonElement element, out List<string> names)
    {
        names = new List<string>();
        if (element.ValueKind == JsonValueKind.Object
            && element.TryGetProperty("extras", out var extras)
            && extras.ValueKind == JsonValueKind.Object
            && extras.TryGetProperty("targetNames", out var array)
            && array.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in array.EnumerateArray())
            {
                names.Add(item.ValueKind == JsonValueKind.String ? item.GetString() ?? string.Empty : string.Empty);
            }

            return true;
        }

        return false;
    }

    private static Vector4[] ReadColors(GltfAccessors accessors, int accessorIndex, int vertexCount)
    {
        var floats = accessors.ReadFloats(accessorIndex);
        if (vertexCount == 0)
        {
            return Array.Empty<Vector4>();
        }

        if (floats.Length % vertexCount != 0)
        {
            throw new InvalidDataException($"COLOR_0 has {floats.Length} components for {vertexCount} vertices.");
        }

        var components = floats.Length / vertexCount;
        if (components is not (3 or 4))
        {
            throw new InvalidDataException($"COLOR_0 must be VEC3 or VEC4, got {components} components per vertex.");
        }

        var result = new Vector4[vertexCount];
        for (var i = 0; i < vertexCount; i++)
        {
            var offset = i * components;
            result[i] = components == 4
                ? new Vector4(floats[offset], floats[offset + 1], floats[offset + 2], floats[offset + 3])
                : new Vector4(floats[offset], floats[offset + 1], floats[offset + 2], 1f);
        }

        return result;
    }

    private static VrmSkinJoints[] ReadJoints(GltfAccessors accessors, int accessorIndex, int vertexCount)
    {
        var floats = accessors.ReadFloats(accessorIndex);
        RequireCount(floats.Length, vertexCount * 4, "JOINTS_0");
        var result = new VrmSkinJoints[vertexCount];
        for (var i = 0; i < vertexCount; i++)
        {
            var offset = i * 4;
            result[i] = new VrmSkinJoints(
                ToJoint(floats[offset]), ToJoint(floats[offset + 1]), ToJoint(floats[offset + 2]), ToJoint(floats[offset + 3]));
        }

        return result;
    }

    private static ushort ToJoint(float value)
    {
        if (value < 0f || value > VrmSkinJoints.NoJoint)
        {
            throw new InvalidDataException($"JOINTS_0 component {value} is out of the 0..{VrmSkinJoints.NoJoint} range.");
        }

        return (ushort)MathF.Round(value);
    }

    // ---------- skins ----------

    private static VrmSkin ReadSkin(JsonElement skin, GltfAccessors accessors)
    {
        var result = new VrmSkin { Name = Str(skin, "name") };

        if (skin.TryGetProperty("joints", out var joints) && joints.ValueKind == JsonValueKind.Array)
        {
            result.Joints = new int[joints.GetArrayLength()];
            for (var i = 0; i < result.Joints.Length; i++)
            {
                result.Joints[i] = joints[i].GetInt32();
            }
        }

        result.InverseBindMatrices = skin.TryGetProperty("inverseBindMatrices", out var ibm) && ibm.ValueKind == JsonValueKind.Number
            ? ReadMatrices(accessors, ibm.GetInt32(), result.Joints.Length)
            : IdentityMatrices(result.Joints.Length); // glTF: undefined inverseBindMatrices = identity per joint

        if (skin.TryGetProperty("skeleton", out var skeletonNode) && skeletonNode.ValueKind == JsonValueKind.Number)
        {
            result.SkeletonNode = skeletonNode.GetInt32();
        }

        return result;
    }

    private static Matrix4x4[] ReadMatrices(GltfAccessors accessors, int accessorIndex, int jointCount)
    {
        var floats = accessors.ReadFloats(accessorIndex);
        if (floats.Length % 16 != 0)
        {
            throw new InvalidDataException($"inverseBindMatrices accessor {accessorIndex} has {floats.Length} floats (not a multiple of 16).");
        }

        var available = floats.Length / 16;
        if (available < jointCount)
        {
            throw new InvalidDataException($"inverseBindMatrices has {available} matrices for {jointCount} joints.");
        }

        var result = new Matrix4x4[jointCount];
        for (var i = 0; i < jointCount; i++)
        {
            result[i] = ReadMatrix(floats, i * 16);
        }

        return result;
    }

    /// <summary>
    /// glTF stores a matrix column-major for column vectors; reading the 16 floats in order into the
    /// System.Numerics row-major row-vector layout yields the transpose, which is exactly the matrix
    /// <see cref="Vector3.Transform(Vector3, Matrix4x4)"/> expects.
    /// </summary>
    private static Matrix4x4 ReadMatrix(float[] floats, int offset) => new(
        floats[offset], floats[offset + 1], floats[offset + 2], floats[offset + 3],
        floats[offset + 4], floats[offset + 5], floats[offset + 6], floats[offset + 7],
        floats[offset + 8], floats[offset + 9], floats[offset + 10], floats[offset + 11],
        floats[offset + 12], floats[offset + 13], floats[offset + 14], floats[offset + 15]);

    private static Matrix4x4[] IdentityMatrices(int count)
    {
        var result = new Matrix4x4[count];
        for (var i = 0; i < count; i++)
        {
            result[i] = Matrix4x4.Identity;
        }

        return result;
    }

    // ---------- helpers ----------

    private static bool TryAccessorIndex(JsonElement element, string name, out int accessorIndex)
    {
        accessorIndex = -1;
        if (element.ValueKind == JsonValueKind.Object
            && element.TryGetProperty(name, out var value)
            && value.ValueKind == JsonValueKind.Number)
        {
            accessorIndex = value.GetInt32();
            return true;
        }

        return false;
    }

    private static string Str(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object
        && element.TryGetProperty(name, out var value)
        && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty
            : string.Empty;

    private static void RequireCount(int actual, int expected, string attribute)
    {
        if (actual != expected)
        {
            throw new InvalidDataException($"{attribute} has {actual} elements, expected {expected}.");
        }
    }
}

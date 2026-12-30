using System.Numerics;

using FuFuVrm;
using FuFuVrm.Spec;
using FuFuVrm.SpringBone;

namespace FuFuVrm.MeshData;

/// <summary>
/// Skinning joints of one vertex (glTF JOINTS_0). <see cref="NoJoint"/> marks an unused slot
/// (VrmLib's SkinJoints uses ushort.MaxValue the same way: its weight is ignored).
/// </summary>
public readonly record struct VrmSkinJoints(ushort Joint0, ushort Joint1, ushort Joint2, ushort Joint3)
{
    public const ushort NoJoint = ushort.MaxValue;
}

/// <summary>
/// One glTF primitive of a mesh (one material / one index range). Pure data, no Unity types.
/// </summary>
public sealed class VrmPrimitive
{
    /// <summary>Vertex positions (glTF POSITION).</summary>
    public Vector3[] Positions { get; set; } = Array.Empty<Vector3>();

    /// <summary>Vertex normals (glTF NORMAL); null when the primitive has none.</summary>
    public Vector3[]? Normals { get; set; }

    /// <summary>Primary texture coordinates (glTF TEXCOORD_0); null when absent.</summary>
    public Vector2[]? Uvs { get; set; }

    /// <summary>Vertex colors (glTF COLOR_0), expanded to RGBA; null when absent.</summary>
    public Vector4[]? Colors { get; set; }

    /// <summary>Four skin joint indices per vertex (glTF JOINTS_0); null for an unskinned primitive.</summary>
    public VrmSkinJoints[]? Joints4 { get; set; }

    /// <summary>Four skin weights per vertex (glTF WEIGHTS_0); null for an unskinned primitive.</summary>
    public Vector4[]? Weights4 { get; set; }

    /// <summary>Index buffer (glTF primitive.indices; 0..n-1 when the file omits it, like VrmLib).</summary>
    public uint[] Indices { get; set; } = Array.Empty<uint>();

    /// <summary>glTF material index; null when the primitive has no material.</summary>
    public int? MaterialIndex { get; set; }

    public int VertexCount => Positions.Length;

    public int TriangleCount => Indices.Length / 3;
}

/// <summary>One morph target: per-vertex deltas (glTF primitive.targets entry, POSITION + NORMAL).</summary>
public sealed class VrmMorphTarget
{
    /// <summary>Target name (glTF extras.targetNames) or the target index as text.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Per-vertex position deltas (glTF target POSITION); zero-filled when the target omits it.</summary>
    public Vector3[] PositionDeltas { get; set; } = Array.Empty<Vector3>();

    /// <summary>Per-vertex normal deltas (glTF target NORMAL); null when the target omits it.</summary>
    public Vector3[]? NormalDeltas { get; set; }

    public int Count => PositionDeltas.Length;
}

/// <summary>
/// One glTF mesh: primitives + morph targets + default morph weights.
/// (The VrmLib counterpart is a MeshGroup / Mesh pair; here one object carries both levels.)
/// </summary>
public sealed class VrmMesh
{
    public string Name { get; set; } = string.Empty;

    public List<VrmPrimitive> Primitives { get; } = new();

    /// <summary>
    /// Morph targets. glTF attaches targets to every primitive; the clean-room model keeps a
    /// single mesh-level list, read from the first primitive that declares targets.
    /// </summary>
    public List<VrmMorphTarget> MorphTargets { get; } = new();

    /// <summary>Default morph weights (glTF mesh.weights); zero-filled to MorphTargets.Count when absent.</summary>
    public float[] Weights { get; set; } = Array.Empty<float>();

    /// <summary>
    /// Positions of the first primitive with the morph deltas applied:
    /// position += sum(target.PositionDeltas * weight). Missing trailing weights count as 0;
    /// <paramref name="weights"/> defaults to <see cref="Weights"/>.
    /// </summary>
    public Vector3[] ComputeMorphedPositions(float[]? weights = null)
    {
        if (Primitives.Count == 0)
        {
            return Array.Empty<Vector3>();
        }

        var positions = (Vector3[])Primitives[0].Positions.Clone();
        weights ??= Weights;
        var targetCount = Math.Min(MorphTargets.Count, weights.Length);
        for (var t = 0; t < targetCount; t++)
        {
            var weight = weights[t];
            if (weight == 0f)
            {
                continue;
            }

            var deltas = MorphTargets[t].PositionDeltas;
            var count = Math.Min(positions.Length, deltas.Length);
            for (var v = 0; v < count; v++)
            {
                positions[v] += deltas[v] * weight;
            }
        }

        return positions;
    }
}

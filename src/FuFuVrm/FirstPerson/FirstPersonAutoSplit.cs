using FuFuVrm;
using FuFuVrm.Spec;
using FuFuVrm.SpringBone;

namespace FuFuVrm.FirstPerson;

/// <summary>Four bone influences of one skinned vertex (Unity BoneWeight / glTF JOINTS_0+WEIGHTS_0 analogue).</summary>
public readonly record struct SkinnedVertexWeights(
    int Bone0, float Weight0,
    int Bone1, float Weight1,
    int Bone2, float Weight2,
    int Bone3, float Weight3)
{
    public static SkinnedVertexWeights None => default;

    public static SkinnedVertexWeights FromBone(int bone, float weight = 1f) => new(bone, weight, 0, 0f, 0, 0f, 0, 0f);
}

/// <summary>
/// The mesh-splitting half of the <see cref="VrmFirstPersonFlag.Auto"/> rule: find the bone indices at or
/// below the first-person bone, then erase every triangle that touches a vertex bound to them.
/// Mirrors VRM 0.x CreateHeadlessModel(SkinnedMeshRenderer) / VRM 1.0 CreateErasedMeshAsync + BoneMeshEraser.
/// </summary>
public static class FirstPersonAutoSplit
{
    /// <summary>
    /// Indices into <paramref name="boneNodes"/> whose node is the first-person bone itself or a descendant.
    /// Transform.Ancestors() includes the transform itself, so skin weights on the head bone are erased too.
    /// </summary>
    public static int[] GetEraseBoneIndices(Skeleton skeleton, IReadOnlyList<int> boneNodes, int firstPersonBoneNode)
    {
        ArgumentNullException.ThrowIfNull(skeleton);
        ArgumentNullException.ThrowIfNull(boneNodes);

        var result = new List<int>();
        for (var i = 0; i < boneNodes.Count; i++)
        {
            if (FirstPersonHierarchy.IsSelfOrDescendant(skeleton, boneNodes[i], firstPersonBoneNode))
            {
                result.Add(i);
            }
        }

        return result.ToArray();
    }

    /// <summary>True when any influence with a positive weight references an erased bone index.</summary>
    public static bool IsVertexErased(SkinnedVertexWeights weights, IReadOnlySet<int> eraseBoneIndices)
    {
        ArgumentNullException.ThrowIfNull(eraseBoneIndices);
        return (weights.Weight0 > 0f && eraseBoneIndices.Contains(weights.Bone0))
            || (weights.Weight1 > 0f && eraseBoneIndices.Contains(weights.Bone1))
            || (weights.Weight2 > 0f && eraseBoneIndices.Contains(weights.Bone2))
            || (weights.Weight3 > 0f && eraseBoneIndices.Contains(weights.Bone3));
    }

    /// <summary>
    /// Keeps the triangles of one submesh that touch no erased vertex. Vertices are not compacted or
    /// re-indexed (the erased mesh copies the source vertex buffer and only filters indices).
    /// A triangle is erased when any of its three vertices is erased.
    /// An empty weight buffer erases every triangle (BoneMeshEraser.ExcludeTriangles leaves the result
    /// empty when boneWeights is missing/empty).
    /// </summary>
    public static int[] EraseTriangles(
        IReadOnlyList<int> triangles,
        IReadOnlyList<SkinnedVertexWeights> vertexWeights,
        IReadOnlySet<int> eraseBoneIndices)
    {
        ArgumentNullException.ThrowIfNull(triangles);
        ArgumentNullException.ThrowIfNull(vertexWeights);
        ArgumentNullException.ThrowIfNull(eraseBoneIndices);

        if (triangles.Count % 3 != 0)
        {
            throw new ArgumentException("Triangle index count must be a multiple of three.", nameof(triangles));
        }

        var kept = new List<int>();
        if (vertexWeights.Count == 0)
        {
            return kept.ToArray();
        }

        for (var i = 0; i < triangles.Count; i += 3)
        {
            var a = triangles[i];
            var b = triangles[i + 1];
            var c = triangles[i + 2];
            if (IsVertexErased(vertexWeights[a], eraseBoneIndices)
                || IsVertexErased(vertexWeights[b], eraseBoneIndices)
                || IsVertexErased(vertexWeights[c], eraseBoneIndices))
            {
                continue;
            }

            kept.Add(a);
            kept.Add(b);
            kept.Add(c);
        }

        return kept.ToArray();
    }

    /// <summary>
    /// Erases submesh by submesh, the way <c>BoneMeshEraser.CreateErasedMeshAsync</c> builds the erased mesh:
    /// <code>while (i &lt; src.subMeshCount) { var srcIndices = src.GetIndices(i);
    ///   mesh.SetIndices(GetExcludedIndices(srcIndices, mesh.boneWeights, eraseBoneIndices), Triangles, i); ++i; }</code>
    /// The erased mesh copies vertices/normals/uv/tangents/boneWeights/bindposes from the source (colors and
    /// blend shapes are NOT copied) and only filters indices — submesh count and triangle order are preserved,
    /// vertices are never compacted or re-indexed.
    /// </summary>
    public static int[][] EraseSubmeshes(
        IReadOnlyList<IReadOnlyList<int>> submeshes,
        IReadOnlyList<SkinnedVertexWeights> vertexWeights,
        IReadOnlySet<int> eraseBoneIndices)
    {
        ArgumentNullException.ThrowIfNull(submeshes);
        ArgumentNullException.ThrowIfNull(vertexWeights);
        ArgumentNullException.ThrowIfNull(eraseBoneIndices);

        var result = new int[submeshes.Count][];
        for (var i = 0; i < submeshes.Count; i++)
        {
            var triangles = submeshes[i];
            result[i] = triangles is null
                ? Array.Empty<int>()
                : EraseTriangles(triangles, vertexWeights, eraseBoneIndices);
        }

        return result;
    }

    /// <summary>
    /// The VRM 0.x "did the erased mesh survive?" gate: <c>CreateHeadlessModelForSkinnedMeshRenderer</c>
    /// does <c>if (val.triangles.Length == 0) { Object.Destroy(val); return null; }</c>.
    /// <c>Mesh.triangles</c> is the concatenation of every submesh's indices, so the erased mesh is dropped
    /// only when ALL submeshes lost every triangle. VRM 1.0 has no such gate (the headless renderer is always
    /// created once <c>eraseBones.Any()</c>); pass the result straight into
    /// <see cref="FirstPersonRendererInfo.KeptTriangles"/> for the VRM 0.x path.
    /// </summary>
    public static bool KeptAnyTriangle(IReadOnlyList<int[]> erasedSubmeshes)
    {
        ArgumentNullException.ThrowIfNull(erasedSubmeshes);
        for (var i = 0; i < erasedSubmeshes.Count; i++)
        {
            if (erasedSubmeshes[i] is { Length: > 0 })
            {
                return true;
            }
        }

        return false;
    }
}

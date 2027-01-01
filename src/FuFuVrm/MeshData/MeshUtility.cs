using System.Numerics;
using FuFuVrm.FirstPerson;

namespace FuFuVrm;

public sealed record MeshUtilityStats(
    int MeshCount,
    int PrimitiveCount,
    long VertexCount,
    long TriangleCount,
    int MorphTargetCount,
    int SkinCount,
    int TotalSkinJoints,
    int UnusedSkinJoints,
    int HeadBoundTriangles);

public sealed record MeshUtilityOperationResult(
    VrmDocument Document,
    MeshUtilityStats Before,
    MeshUtilityStats After,
    int RemappedExpressionBindings,
    string Summary);

/// <summary>
/// UniGLTF / VRM10 <c>MeshUtility</c> + <c>Vrm10ExpressionUpdater</c> equivalent:
/// inspects mesh/skin topology, combines meshes into a single draw-efficient mesh while preserving
/// morph targets &amp; remapping <see cref="VrmExpression.MorphBindings"/>, strips unused skin joints,
/// and splits head-weighted triangles for VRM FirstPerson auto-split optimization.
/// </summary>
public static class MeshUtility
{
    public static MeshUtilityStats Analyze(VrmDocument doc)
    {
        ArgumentNullException.ThrowIfNull(doc);
        var primCount = 0;
        long verts = 0;
        long tris = 0;
        var morphs = 0;
        foreach (var mesh in doc.Meshes)
        {
            primCount += mesh.Primitives.Count;
            foreach (var p in mesh.Primitives)
            {
                verts += p.Positions.Length;
                tris += p.Indices.Length / 3L;
                morphs += p.MorphTargets.Count;
            }
        }

        var totalJoints = 0;
        var unusedJoints = 0;
        var usedJointsBySkin = ComputeUsedSkinJoints(doc);
        for (var s = 0; s < doc.Skins.Count; s++)
        {
            var count = doc.Skins[s].JointNodeIndices.Length;
            totalJoints += count;
            unusedJoints += Math.Max(0, count - usedJointsBySkin[s].Count);
        }

        var headTris = CountHeadBoundTriangles(doc);
        return new MeshUtilityStats(
            doc.Meshes.Count,
            primCount,
            verts,
            tris,
            morphs,
            doc.Skins.Count,
            totalJoints,
            unusedJoints,
            headTris);
    }

    /// <summary>
    /// Combines all mesh primitives sharing a skin (or unskinned) into a merged <see cref="VrmDocument"/>,
    /// unifying morph targets by name and remapping every <see cref="VrmExpression.MorphBindings"/> entry.
    /// </summary>
    public static MeshUtilityOperationResult CombineMeshes(VrmDocument doc)
    {
        ArgumentNullException.ThrowIfNull(doc);
        var before = Analyze(doc);
        if (doc.Meshes.Count <= 1)
            return new MeshUtilityOperationResult(doc, before, before, 0, "当前模型只有 1 个网格，无需合并。");

        // Group mesh nodes by skin index (-1 = rigid).
        var groups = new Dictionary<int, List<VrmNode>>();
        foreach (var node in doc.Nodes)
        {
            if ((uint)node.MeshIndex >= (uint)doc.Meshes.Count) continue;
            if (!groups.TryGetValue(node.SkinIndex, out var list))
            {
                list = [];
                groups[node.SkinIndex] = list;
            }
            list.Add(node);
        }

        var newMeshes = new List<VrmMesh>();
        // (oldMeshIdx, oldMorphIdx) -> (newMeshIdx, newMorphIdx)
        var morphMap = new Dictionary<(int Mesh, int Morph), (int Mesh, int Morph)>();
        var nodeMeshOverride = new Dictionary<int, int>();

        foreach (var (skinIdx, meshNodes) in groups.OrderBy(g => g.Key))
        {
            var targetMeshIdx = newMeshes.Count;
            // Collect union of morph target names across meshes in this group.
            var unifiedMorphNames = new List<string>();
            var morphNameToIdx = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var n in meshNodes)
            {
                var srcMesh = doc.Meshes[n.MeshIndex];
                var maxMt = srcMesh.Primitives.Count > 0 ? srcMesh.Primitives.Max(p => p.MorphTargets.Count) : 0;
                for (var t = 0; t < maxMt; t++)
                {
                    var name = srcMesh.Primitives.Select(p => t < p.MorphTargets.Count ? p.MorphTargets[t].Name : string.Empty)
                        .FirstOrDefault(s => !string.IsNullOrWhiteSpace(s)) ?? $"morph_{n.MeshIndex}_{t}";
                    if (!morphNameToIdx.TryGetValue(name, out var unifiedIdx))
                    {
                        unifiedIdx = unifiedMorphNames.Count;
                        unifiedMorphNames.Add(name);
                        morphNameToIdx[name] = unifiedIdx;
                    }
                    morphMap[(n.MeshIndex, t)] = (targetMeshIdx, unifiedIdx);
                }
            }

            // Combine primitives by material index inside this skin group.
            var combinedPrimitives = new List<VrmPrimitive>();
            var byMat = new Dictionary<int, List<VrmPrimitive>>();
            foreach (var n in meshNodes)
            {
                var srcMesh = doc.Meshes[n.MeshIndex];
                foreach (var p in srcMesh.Primitives)
                {
                    if (!byMat.TryGetValue(p.MaterialIndex, out var list))
                    {
                        list = [];
                        byMat[p.MaterialIndex] = list;
                    }
                    list.Add(p);
                }
            }

            foreach (var (matIdx, prims) in byMat.OrderBy(kv => kv.Key))
            {
                var totalV = prims.Sum(p => p.Positions.Length);
                var totalI = prims.Sum(p => p.Indices.Length);
                var positions = new Vector3[totalV];
                var normals = new Vector3[totalV];
                var uvs = new Vector2[totalV];
                var joints = new ushort[totalV * 4];
                var weights = new Vector4[totalV];
                var indices = new uint[totalI];
                var hasColors = prims.Any(p => p.Colors is not null);
                var colors = hasColors ? new Vector4[totalV] : null;
                var morphPos = unifiedMorphNames.Select(_ => new Vector3[totalV]).ToArray();

                var vOff = 0;
                var iOff = 0;
                foreach (var p in prims)
                {
                    var vc = p.Positions.Length;
                    Array.Copy(p.Positions, 0, positions, vOff, vc);
                    Array.Copy(p.Normals, 0, normals, vOff, Math.Min(vc, p.Normals.Length));
                    Array.Copy(p.TexCoords, 0, uvs, vOff, Math.Min(vc, p.TexCoords.Length));
                    Array.Copy(p.JointIndices, 0, joints, vOff * 4, Math.Min(vc * 4, p.JointIndices.Length));
                    Array.Copy(p.JointWeights, 0, weights, vOff, Math.Min(vc, p.JointWeights.Length));
                    if (colors is not null)
                    {
                        if (p.Colors is not null) Array.Copy(p.Colors, 0, colors, vOff, Math.Min(vc, p.Colors.Length));
                        else Array.Fill(colors, Vector4.One, vOff, vc);
                    }
                    for (var k = 0; k < p.Indices.Length; k++)
                        indices[iOff + k] = p.Indices[k] + (uint)vOff;

                    for (var mt = 0; mt < p.MorphTargets.Count; mt++)
                    {
                        var mtName = string.IsNullOrWhiteSpace(p.MorphTargets[mt].Name)
                            ? unifiedMorphNames.FirstOrDefault() ?? string.Empty
                            : p.MorphTargets[mt].Name;
                        if (morphNameToIdx.TryGetValue(mtName, out var dstIdx))
                            Array.Copy(p.MorphTargets[mt].PositionDeltas, 0, morphPos[dstIdx], vOff,
                                Math.Min(vc, p.MorphTargets[mt].PositionDeltas.Length));
                    }

                    vOff += vc;
                    iOff += p.Indices.Length;
                }

                var outMorphs = new VrmMorphTarget[unifiedMorphNames.Count];
                for (var t = 0; t < unifiedMorphNames.Count; t++)
                    outMorphs[t] = new VrmMorphTarget { Name = unifiedMorphNames[t], PositionDeltas = morphPos[t] };

                combinedPrimitives.Add(new VrmPrimitive
                {
                    Positions = positions,
                    Normals = normals,
                    TexCoords = uvs,
                    Colors = colors,
                    JointIndices = joints,
                    JointWeights = weights,
                    Indices = indices,
                    MaterialIndex = matIdx,
                    MorphTargets = outMorphs
                });
            }

            newMeshes.Add(new VrmMesh
            {
                Name = skinIdx >= 0 ? $"Combined_Skin{skinIdx}" : "Combined_Static",
                Primitives = combinedPrimitives,
                DefaultMorphWeights = new float[unifiedMorphNames.Count]
            });

            // Anchor merged mesh on the first node of the group, clear mesh from merged siblings.
            nodeMeshOverride[meshNodes[0].Index] = targetMeshIdx;
            for (var k = 1; k < meshNodes.Count; k++)
                nodeMeshOverride[meshNodes[k].Index] = -1;
        }

        var newNodes = doc.Nodes.Select(n => nodeMeshOverride.TryGetValue(n.Index, out var mIdx)
            ? new VrmNode
            {
                Index = n.Index,
                Name = n.Name,
                ParentIndex = n.ParentIndex,
                Children = n.Children,
                LocalTranslation = n.LocalTranslation,
                LocalRotation = n.LocalRotation,
                LocalScale = n.LocalScale,
                MeshIndex = mIdx,
                SkinIndex = mIdx >= 0 ? n.SkinIndex : -1
            }
            : n).ToList();

        var remappedCount = 0;
        var newExpressions = new Dictionary<string, VrmExpression>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, expr) in doc.Expressions)
        {
            var binds = new List<VrmMorphBinding>(expr.MorphBindings.Count);
            foreach (var b in expr.MorphBindings)
            {
                if (morphMap.TryGetValue((b.MeshIndex, b.MorphTargetIndex), out var mapped))
                {
                    binds.Add(new VrmMorphBinding(mapped.Mesh, mapped.Morph, b.Weight));
                    remappedCount++;
                }
            }
            newExpressions[key] = new VrmExpression
            {
                Name = expr.Name,
                IsBinary = expr.IsBinary,
                OverrideBlink = expr.OverrideBlink,
                OverrideLookAt = expr.OverrideLookAt,
                OverrideMouth = expr.OverrideMouth,
                MorphBindings = binds,
                MaterialBindings = expr.MaterialBindings
            };
        }

        var updated = CloneWith(doc, nodes: newNodes, meshes: newMeshes, expressions: newExpressions);
        var after = Analyze(updated);
        return new MeshUtilityOperationResult(
            updated,
            before,
            after,
            remappedCount,
            $"合并网格 {before.MeshCount} → {after.MeshCount}，图元 {before.PrimitiveCount} → {after.PrimitiveCount}，重映射表情绑定 {remappedCount} 条。");
    }

    /// <summary>Removes unused joints from all skins and remaps primitive JOINTS_0 indices compactly.</summary>
    public static MeshUtilityOperationResult StripUnusedSkinJoints(VrmDocument doc)
    {
        ArgumentNullException.ThrowIfNull(doc);
        var before = Analyze(doc);
        if (before.UnusedSkinJoints == 0)
            return new MeshUtilityOperationResult(doc, before, before, 0, "没有未被引用的蒙皮骨骼关节。");

        var usedBySkin = ComputeUsedSkinJoints(doc);
        var newSkins = new List<VrmSkin>(doc.Skins.Count);
        var remapPerSkin = new Dictionary<int, int>[doc.Skins.Count];

        for (var s = 0; s < doc.Skins.Count; s++)
        {
            var src = doc.Skins[s];
            var used = usedBySkin[s].OrderBy(i => i).ToArray();
            if (used.Length == 0 || used.Length == src.JointNodeIndices.Length)
            {
                newSkins.Add(src);
                remapPerSkin[s] = [];
                continue;
            }
            var map = new Dictionary<int, int>(used.Length);
            var joints = new int[used.Length];
            var ibms = new Matrix4x4[used.Length];
            for (var k = 0; k < used.Length; k++)
            {
                var oldIdx = used[k];
                map[oldIdx] = k;
                joints[k] = src.JointNodeIndices[oldIdx];
                ibms[k] = oldIdx < src.InverseBindMatrices.Length ? src.InverseBindMatrices[oldIdx] : Matrix4x4.Identity;
            }
            remapPerSkin[s] = map;
            newSkins.Add(new VrmSkin
            {
                Name = src.Name,
                SkeletonRootNodeIndex = src.SkeletonRootNodeIndex,
                JointNodeIndices = joints,
                InverseBindMatrices = ibms
            });
        }

        // Remap mesh primitive joint indices per skin.
        var meshSkin = new Dictionary<int, int>();
        foreach (var n in doc.Nodes)
            if (n.MeshIndex >= 0 && n.SkinIndex >= 0) meshSkin.TryAdd(n.MeshIndex, n.SkinIndex);

        var newMeshes = new List<VrmMesh>(doc.Meshes.Count);
        for (var mi = 0; mi < doc.Meshes.Count; mi++)
        {
            var mesh = doc.Meshes[mi];
            if (!meshSkin.TryGetValue(mi, out var si) || remapPerSkin[si].Count == 0)
            {
                newMeshes.Add(mesh);
                continue;
            }
            var map = remapPerSkin[si];
            var prims = new List<VrmPrimitive>(mesh.Primitives.Count);
            foreach (var p in mesh.Primitives)
            {
                var newJ = new ushort[p.JointIndices.Length];
                for (var i = 0; i < p.JointIndices.Length; i++)
                    newJ[i] = (ushort)map.GetValueOrDefault(p.JointIndices[i], 0);
                prims.Add(new VrmPrimitive
                {
                    Positions = p.Positions,
                    Normals = p.Normals,
                    TexCoords = p.TexCoords,
                    TexCoords1 = p.TexCoords1,
                    Tangents = p.Tangents,
                    Colors = p.Colors,
                    JointIndices = newJ,
                    JointWeights = p.JointWeights,
                    Indices = p.Indices,
                    TopologyMode = p.TopologyMode,
                    MaterialIndex = p.MaterialIndex,
                    MorphTargets = p.MorphTargets
                });
            }
            newMeshes.Add(new VrmMesh { Name = mesh.Name, Primitives = prims, DefaultMorphWeights = mesh.DefaultMorphWeights });
        }

        var updated = CloneWith(doc, meshes: newMeshes, skins: newSkins);
        var after = Analyze(updated);
        return new MeshUtilityOperationResult(
            updated,
            before,
            after,
            0,
            $"已精简未引用蒙皮关节 {before.TotalSkinJoints} → {after.TotalSkinJoints}（移除 {before.TotalSkinJoints - after.TotalSkinJoints} 个）。");
    }

    /// <summary>
    /// Creates a headless (first-person erased) variant using <see cref="FirstPersonAutoSplit"/>
    /// by erasing triangles bound to the Head bone and its descendants.
    /// </summary>
    public static MeshUtilityOperationResult CreateFirstPersonHeadlessVariant(VrmDocument doc)
    {
        ArgumentNullException.ThrowIfNull(doc);
        var before = Analyze(doc);
        var headNode = doc.FirstPersonBoneIndex >= 0
            ? doc.FirstPersonBoneIndex
            : (doc.TryGetHumanoidNode(HumanoidBone.Head, out var h) ? h : -1);
        if (headNode < 0)
            return new MeshUtilityOperationResult(doc, before, before, 0, "未找到 Head 骨骼，无法执行第一人称头骨裁切。");

        var meshSkin = new Dictionary<int, int>();
        foreach (var n in doc.Nodes)
            if (n.MeshIndex >= 0 && n.SkinIndex >= 0) meshSkin.TryAdd(n.MeshIndex, n.SkinIndex);

        var newMeshes = new List<VrmMesh>(doc.Meshes.Count);
        for (var mi = 0; mi < doc.Meshes.Count; mi++)
        {
            var mesh = doc.Meshes[mi];
            if (!meshSkin.TryGetValue(mi, out var si) || (uint)si >= (uint)doc.Skins.Count)
            {
                newMeshes.Add(mesh);
                continue;
            }
            var skin = doc.Skins[si];
            var eraseSet = GetHeadDescendantJointIndices(doc.Nodes, skin.JointNodeIndices, headNode);
            if (eraseSet.Count == 0)
            {
                newMeshes.Add(mesh);
                continue;
            }

            var prims = new List<VrmPrimitive>(mesh.Primitives.Count);
            foreach (var p in mesh.Primitives)
            {
                var sw = new SkinnedVertexWeights[p.Positions.Length];
                for (var v = 0; v < p.Positions.Length && v < p.JointWeights.Length && v * 4 + 3 < p.JointIndices.Length; v++)
                {
                    var wv = p.JointWeights[v];
                    sw[v] = new SkinnedVertexWeights(
                        p.JointIndices[v * 4 + 0], wv.X,
                        p.JointIndices[v * 4 + 1], wv.Y,
                        p.JointIndices[v * 4 + 2], wv.Z,
                        p.JointIndices[v * 4 + 3], wv.W);
                }
                var intIndices = new int[p.Indices.Length];
                for (var k = 0; k < p.Indices.Length; k++) intIndices[k] = (int)p.Indices[k];
                var kept = FirstPersonAutoSplit.EraseTriangles(intIndices, sw, eraseSet);
                var keptU = new uint[kept.Length];
                for (var k = 0; k < kept.Length; k++) keptU[k] = (uint)kept[k];
                prims.Add(new VrmPrimitive
                {
                    Positions = p.Positions,
                    Normals = p.Normals,
                    TexCoords = p.TexCoords,
                    TexCoords1 = p.TexCoords1,
                    Tangents = p.Tangents,
                    Colors = p.Colors,
                    JointIndices = p.JointIndices,
                    JointWeights = p.JointWeights,
                    Indices = keptU,
                    TopologyMode = p.TopologyMode,
                    MaterialIndex = p.MaterialIndex,
                    MorphTargets = p.MorphTargets
                });
            }
            newMeshes.Add(new VrmMesh { Name = mesh.Name, Primitives = prims, DefaultMorphWeights = mesh.DefaultMorphWeights });
        }

        var updated = CloneWith(doc, meshes: newMeshes);
        var after = Analyze(updated);
        return new MeshUtilityOperationResult(
            updated,
            before,
            after,
            0,
            $"已生成第一人称去头网格：三角面 {before.TriangleCount:N0} → {after.TriangleCount:N0}（裁切头骨关联三角面 {before.TriangleCount - after.TriangleCount:N0}）。");
    }

    private static HashSet<int>[] ComputeUsedSkinJoints(VrmDocument doc)
    {
        var used = new HashSet<int>[doc.Skins.Count];
        for (var s = 0; s < used.Length; s++) used[s] = [];

        foreach (var node in doc.Nodes)
        {
            if ((uint)node.MeshIndex >= (uint)doc.Meshes.Count || (uint)node.SkinIndex >= (uint)doc.Skins.Count) continue;
            var set = used[node.SkinIndex];
            foreach (var p in doc.Meshes[node.MeshIndex].Primitives)
            {
                for (var v = 0; v < p.JointWeights.Length && v * 4 + 3 < p.JointIndices.Length; v++)
                {
                    var w = p.JointWeights[v];
                    if (w.X > 1e-6f) set.Add(p.JointIndices[v * 4 + 0]);
                    if (w.Y > 1e-6f) set.Add(p.JointIndices[v * 4 + 1]);
                    if (w.Z > 1e-6f) set.Add(p.JointIndices[v * 4 + 2]);
                    if (w.W > 1e-6f) set.Add(p.JointIndices[v * 4 + 3]);
                }
            }
        }
        return used;
    }

    private static int CountHeadBoundTriangles(VrmDocument doc)
    {
        var headNode = doc.FirstPersonBoneIndex >= 0
            ? doc.FirstPersonBoneIndex
            : (doc.TryGetHumanoidNode(HumanoidBone.Head, out var h) ? h : -1);
        if (headNode < 0 || doc.Skins.Count == 0) return 0;

        var meshSkin = new Dictionary<int, int>();
        foreach (var n in doc.Nodes)
            if (n.MeshIndex >= 0 && n.SkinIndex >= 0) meshSkin.TryAdd(n.MeshIndex, n.SkinIndex);

        var erasedTotal = 0;
        for (var mi = 0; mi < doc.Meshes.Count; mi++)
        {
            if (!meshSkin.TryGetValue(mi, out var si) || (uint)si >= (uint)doc.Skins.Count) continue;
            var eraseSet = GetHeadDescendantJointIndices(doc.Nodes, doc.Skins[si].JointNodeIndices, headNode);
            if (eraseSet.Count == 0) continue;
            foreach (var p in doc.Meshes[mi].Primitives)
            {
                var sw = new SkinnedVertexWeights[p.Positions.Length];
                for (var v = 0; v < p.Positions.Length && v < p.JointWeights.Length && v * 4 + 3 < p.JointIndices.Length; v++)
                {
                    var wv = p.JointWeights[v];
                    sw[v] = new SkinnedVertexWeights(
                        p.JointIndices[v * 4 + 0], wv.X,
                        p.JointIndices[v * 4 + 1], wv.Y,
                        p.JointIndices[v * 4 + 2], wv.Z,
                        p.JointIndices[v * 4 + 3], wv.W);
                }
                for (var i = 0; i + 2 < p.Indices.Length; i += 3)
                {
                    var i0 = (int)p.Indices[i];
                    var i1 = (int)p.Indices[i + 1];
                    var i2 = (int)p.Indices[i + 2];
                    if ((uint)i0 < sw.Length && FirstPersonAutoSplit.IsVertexErased(sw[i0], eraseSet) ||
                        (uint)i1 < sw.Length && FirstPersonAutoSplit.IsVertexErased(sw[i1], eraseSet) ||
                        (uint)i2 < sw.Length && FirstPersonAutoSplit.IsVertexErased(sw[i2], eraseSet))
                        erasedTotal++;
                }
            }
        }
        return erasedTotal;
    }

    private static HashSet<int> GetHeadDescendantJointIndices(IReadOnlyList<VrmNode> nodes, int[] jointNodes, int headNode)
    {
        var set = new HashSet<int>();
        for (var i = 0; i < jointNodes.Length; i++)
        {
            if (IsSelfOrDescendant(nodes, jointNodes[i], headNode))
                set.Add(i);
        }
        return set;
    }

    private static bool IsSelfOrDescendant(IReadOnlyList<VrmNode> nodes, int nodeIdx, int ancestor)
    {
        var cur = nodeIdx;
        var guard = nodes.Count;
        while ((uint)cur < (uint)nodes.Count && guard-- > 0)
        {
            if (cur == ancestor) return true;
            cur = nodes[cur].ParentIndex;
        }
        return false;
    }

    private static VrmDocument CloneWith(
        VrmDocument doc,
        IReadOnlyList<VrmNode>? nodes = null,
        IReadOnlyList<VrmMesh>? meshes = null,
        IReadOnlyList<VrmSkin>? skins = null,
        IReadOnlyDictionary<string, VrmExpression>? expressions = null) => new()
    {
        Metadata = doc.Metadata,
        Nodes = nodes ?? doc.Nodes,
        RootNodeIndices = doc.RootNodeIndices,
        Meshes = meshes ?? doc.Meshes,
        Skins = skins ?? doc.Skins,
        Materials = doc.Materials,
        Textures = doc.Textures,
        HumanoidBones = doc.HumanoidBones,
        Expressions = expressions ?? doc.Expressions,
        Colliders = doc.Colliders,
        SpringBoneChains = doc.SpringBoneChains,
        LookAt = doc.LookAt,
        Animations = doc.Animations,
        NodeConstraints = doc.NodeConstraints,
        FirstPersonMeshAnnotations = doc.FirstPersonMeshAnnotations,
        FirstPersonBoneIndex = doc.FirstPersonBoneIndex,
        FirstPersonBoneOffset = doc.FirstPersonBoneOffset,
        Diagnostics = doc.Diagnostics,
        VrmaLookAtNodeIndex = doc.VrmaLookAtNodeIndex,
        VrmaLookAtOffsetFromHeadBone = doc.VrmaLookAtOffsetFromHeadBone
    };
}

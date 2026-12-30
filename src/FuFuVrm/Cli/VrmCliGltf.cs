using System.Numerics;
using System.Text.Json;

using FuFuVrm;
using FuFuVrm.Spec;
using FuFuVrm.Humanoid;
using FuFuVrm.SpringBone;

namespace FuFuVrm.Cli;

/// <summary>
/// Builds a <see cref="Skeleton"/> from the glTF <c>nodes</c> array (parent = the node that lists it in
/// <c>children</c>) so the CLI can run <see cref="HumanoidRig.Validate"/> on a document.
///
/// glTF does not require parents to precede children, while <see cref="Skeleton"/> does; nodes are therefore
/// re-indexed in preorder from the roots and <see cref="SkeletonBuild.OldToNew"/> maps the document's node
/// indices onto the rebuilt ones. <c>translation</c> / <c>rotation</c> (xyzw) are read when present; scale,
/// matrices, meshes and skins are not (validation only needs the hierarchy).
/// </summary>
internal static class VrmCliGltf
{
    public readonly record struct SkeletonBuild(Skeleton Skeleton, Dictionary<int, int> OldToNew, int RootNode);

    public static SkeletonBuild BuildSkeleton(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("nodes", out var nodes)
            || nodes.ValueKind != JsonValueKind.Array)
        {
            return new SkeletonBuild(new Skeleton(Array.Empty<SkeletonNode>()), new Dictionary<int, int>(), 0);
        }

        var count = nodes.GetArrayLength();
        var parent = new int[count];
        Array.Fill(parent, -1);
        var children = new List<int>[count];
        for (var i = 0; i < count; i++)
        {
            children[i] = new List<int>();
        }

        for (var i = 0; i < count; i++)
        {
            if (nodes[i].ValueKind != JsonValueKind.Object
                || !nodes[i].TryGetProperty("children", out var childArray)
                || childArray.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            foreach (var entry in childArray.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Number)
                {
                    continue;
                }

                var child = entry.GetInt32();
                if (child < 0 || child >= count || child == i || parent[child] != -1)
                {
                    continue;
                }

                parent[child] = i;
                children[i].Add(child);
            }
        }

        var oldToNew = new Dictionary<int, int>(count);
        var skeletonNodes = new List<SkeletonNode>(count);
        var rootOld = -1;

        void Visit(int start)
        {
            var stack = new Stack<(int Old, int NewParent)>();
            stack.Push((start, -1));
            while (stack.Count > 0)
            {
                var (old, newParent) = stack.Pop();
                if (oldToNew.ContainsKey(old))
                {
                    continue;
                }

                var newIndex = skeletonNodes.Count;
                oldToNew[old] = newIndex;
                skeletonNodes.Add(new SkeletonNode
                {
                    ParentIndex = newParent,
                    LocalPosition = ReadVec3(nodes[old], "translation"),
                    LocalRotation = ReadQuaternion(nodes[old], "rotation"),
                });

                // Push children in reverse so the first listed child is visited first (natural preorder).
                for (var c = children[old].Count - 1; c >= 0; c--)
                {
                    stack.Push((children[old][c], newIndex));
                }
            }
        }

        for (var i = 0; i < count; i++)
        {
            if (parent[i] != -1)
            {
                continue;
            }

            if (rootOld < 0)
            {
                rootOld = i;
            }

            Visit(i);
        }

        // Nodes caught in a parent cycle never reach a root; re-attach them as extra roots so they still exist.
        for (var i = 0; i < count; i++)
        {
            if (oldToNew.ContainsKey(i))
            {
                continue;
            }

            if (rootOld < 0)
            {
                rootOld = i;
            }

            Visit(i);
        }

        var rootNode = rootOld >= 0 && oldToNew.TryGetValue(rootOld, out var mappedRoot) ? mappedRoot : 0;
        return new SkeletonBuild(new Skeleton(skeletonNodes), oldToNew, rootNode);
    }

    private static Vector3 ReadVec3(JsonElement node, string property)
    {
        if (node.ValueKind == JsonValueKind.Object
            && node.TryGetProperty(property, out var arr)
            && arr.ValueKind == JsonValueKind.Array
            && arr.GetArrayLength() >= 3
            && arr[0].ValueKind == JsonValueKind.Number
            && arr[1].ValueKind == JsonValueKind.Number
            && arr[2].ValueKind == JsonValueKind.Number)
        {
            return new Vector3(arr[0].GetSingle(), arr[1].GetSingle(), arr[2].GetSingle());
        }

        return Vector3.Zero;
    }

    private static Quaternion ReadQuaternion(JsonElement node, string property)
    {
        if (node.ValueKind == JsonValueKind.Object
            && node.TryGetProperty(property, out var arr)
            && arr.ValueKind == JsonValueKind.Array
            && arr.GetArrayLength() >= 4
            && arr[0].ValueKind == JsonValueKind.Number
            && arr[1].ValueKind == JsonValueKind.Number
            && arr[2].ValueKind == JsonValueKind.Number
            && arr[3].ValueKind == JsonValueKind.Number)
        {
            return VrmMath.NormalizeSafe(new Quaternion(arr[0].GetSingle(), arr[1].GetSingle(), arr[2].GetSingle(), arr[3].GetSingle()));
        }

        return Quaternion.Identity;
    }
}

using System.Numerics;

namespace FuFuVrm;

/// <summary>
/// Mutable runtime pose of a <see cref="VrmDocument"/>: local node TRS, evaluated world matrices,
/// GPU skinning matrix palettes, and resolved expression/morph weights.
/// </summary>
public sealed class AvatarPose
{
    private readonly int[] _topologicalOrder;
    private readonly Quaternion[] _restWorldRotations;
    private readonly Quaternion[] _restParentWorldRotations;
    private readonly Dictionary<string, float> _expressionWeights = new(StringComparer.OrdinalIgnoreCase);
    private readonly float[][] _meshMorphWeights;
    private readonly float[][] _animatedMorphWeights;

    public AvatarPose(VrmDocument document)
    {
        Document = document ?? throw new ArgumentNullException(nameof(document));
        var count = document.Nodes.Count;
        LocalTranslations = new Vector3[count];
        LocalRotations = new Quaternion[count];
        LocalScales = new Vector3[count];
        WorldMatrices = new Matrix4x4[count];
        _topologicalOrder = BuildTopologicalOrder(document.Nodes);
        _restWorldRotations = new Quaternion[count];
        _restParentWorldRotations = new Quaternion[count];
        ComputeLocalRestRotations(document.Nodes, _topologicalOrder, _restWorldRotations, _restParentWorldRotations);

        _meshMorphWeights = new float[document.Meshes.Count][];
        _animatedMorphWeights = new float[document.Meshes.Count][];
        for (var i = 0; i < document.Meshes.Count; i++)
        {
            var maxTargets = document.Meshes[i].Primitives.Count > 0
                ? document.Meshes[i].Primitives.Max(p => p.MorphTargets.Count)
                : 0;
            var len = Math.Max(maxTargets, document.Meshes[i].DefaultMorphWeights.Length);
            _meshMorphWeights[i] = new float[len];
            _animatedMorphWeights[i] = new float[len];
        }

        RootYawRadians = document.DefaultForwardYawRadians;
        ResetToRestPose();
        EvaluateWorldMatrices();
        RestHipsHeight = TryGetHumanoidWorldPosition(HumanoidBone.Hips, out var hipsWorld)
            ? MathF.Abs(hipsWorld.Y)
            : 0f;
    }

    public float RestHipsHeight { get; }

    public Quaternion GetRestWorldRotation(int nodeIndex) =>
        nodeIndex >= 0 && nodeIndex < _restWorldRotations.Length ? _restWorldRotations[nodeIndex] : Quaternion.Identity;

    public Quaternion GetRestParentWorldRotation(int nodeIndex) =>
        nodeIndex >= 0 && nodeIndex < _restParentWorldRotations.Length ? _restParentWorldRotations[nodeIndex] : Quaternion.Identity;

    public void SetAnimatedMorphWeights(int meshIndex, ReadOnlySpan<float> weights, float blendWeight)
    {
        if (meshIndex < 0 || meshIndex >= _animatedMorphWeights.Length) return;
        var dst = _animatedMorphWeights[meshIndex];
        var len = Math.Min(dst.Length, weights.Length);
        for (var i = 0; i < len; i++)
            dst[i] = Math.Clamp(dst[i] + (weights[i] - dst[i]) * blendWeight, 0f, 1f);
    }

    public VrmDocument Document { get; }
    public Vector3[] LocalTranslations { get; }
    public Quaternion[] LocalRotations { get; }
    public Vector3[] LocalScales { get; }
    public Matrix4x4[] WorldMatrices { get; }

    public Vector3 RootPosition { get; set; } = Vector3.Zero;
    public float RootYawRadians { get; set; }
    public float RootScale { get; set; } = 1f;

    public Matrix4x4 RootTransform =>
        Matrix4x4.CreateScale(RootScale)
        * Matrix4x4.CreateRotationY(RootYawRadians)
        * Matrix4x4.CreateTranslation(RootPosition);

    public void ResetToRestPose()
    {
        for (var i = 0; i < Document.Nodes.Count; i++)
        {
            var n = Document.Nodes[i];
            LocalTranslations[i] = n.LocalTranslation;
            LocalRotations[i] = n.LocalRotation;
            LocalScales[i] = n.LocalScale;
        }
        for (var m = 0; m < _animatedMorphWeights.Length; m++)
            Array.Clear(_animatedMorphWeights[m]);
    }

    public void SetExpressionWeight(string expressionName, float weight)
    {
        if (string.IsNullOrWhiteSpace(expressionName)) return;
        var clamped = Math.Clamp(weight, 0f, 1f);
        if (clamped <= 1e-5f)
            _expressionWeights.Remove(expressionName);
        else
            _expressionWeights[expressionName] = clamped;
    }

    public float GetExpressionWeight(string expressionName) =>
        _expressionWeights.TryGetValue(expressionName, out var w) ? w : 0f;

    public void ClearExpressions() => _expressionWeights.Clear();

    public void EvaluateWorldMatrices()
    {
        var root = RootTransform;
        foreach (var nodeIndex in _topologicalOrder)
        {
            var local = VrmMath.ComposeTrs(
                LocalTranslations[nodeIndex],
                LocalRotations[nodeIndex],
                LocalScales[nodeIndex]);
            var parent = Document.Nodes[nodeIndex].ParentIndex;
            WorldMatrices[nodeIndex] = parent >= 0 ? local * WorldMatrices[parent] : local * root;
        }
    }

    public void EvaluateSubtreeWorldMatrices(int startNodeIndex)
    {
        if (startNodeIndex < 0 || startNodeIndex >= Document.Nodes.Count) return;
        var stack = new Stack<int>();
        stack.Push(startNodeIndex);
        var root = RootTransform;
        while (stack.Count > 0)
        {
            var idx = stack.Pop();
            var local = VrmMath.ComposeTrs(LocalTranslations[idx], LocalRotations[idx], LocalScales[idx]);
            var parent = Document.Nodes[idx].ParentIndex;
            WorldMatrices[idx] = parent >= 0 ? local * WorldMatrices[parent] : local * root;
            var children = Document.Nodes[idx].Children;
            for (var c = children.Length - 1; c >= 0; c--)
                stack.Push(children[c]);
        }
    }

    public void ComputeSkinningMatrices(int skinIndex, Span<Matrix4x4> destination)
    {
        if (skinIndex < 0 || skinIndex >= Document.Skins.Count) return;
        var skin = Document.Skins[skinIndex];
        var count = Math.Min(skin.JointNodeIndices.Length, destination.Length);
        for (var i = 0; i < count; i++)
        {
            var jointNode = skin.JointNodeIndices[i];
            var ibm = i < skin.InverseBindMatrices.Length ? skin.InverseBindMatrices[i] : Matrix4x4.Identity;
            destination[i] = jointNode >= 0 && jointNode < WorldMatrices.Length
                ? ibm * WorldMatrices[jointNode]
                : Matrix4x4.Identity;
        }
    }

    public void ResolveMorphWeights()
    {
        for (var m = 0; m < _meshMorphWeights.Length; m++)
        {
            var target = _meshMorphWeights[m];
            var defaults = Document.Meshes[m].DefaultMorphWeights;
            var animated = _animatedMorphWeights[m];
            for (var i = 0; i < target.Length; i++)
            {
                var baseW = i < defaults.Length ? defaults[i] : 0f;
                target[i] = Math.Clamp(baseW + animated[i], 0f, 1f);
            }
        }

        foreach (var (name, rawWeight) in _expressionWeights)
        {
            if (!Document.Expressions.TryGetValue(name, out var expr)) continue;
            var effective = expr.IsBinary ? (rawWeight >= 0.5f ? 1f : 0f) : rawWeight;
            foreach (var bind in expr.MorphBindings)
            {
                if (bind.MeshIndex < 0 || bind.MeshIndex >= _meshMorphWeights.Length) continue;
                var weights = _meshMorphWeights[bind.MeshIndex];
                if (bind.MorphTargetIndex < 0 || bind.MorphTargetIndex >= weights.Length) continue;
                weights[bind.MorphTargetIndex] = Math.Clamp(weights[bind.MorphTargetIndex] + bind.Weight * effective, 0f, 1f);
            }
        }
    }

    public ReadOnlySpan<float> GetResolvedMorphWeights(int meshIndex) =>
        meshIndex >= 0 && meshIndex < _meshMorphWeights.Length
            ? _meshMorphWeights[meshIndex]
            : ReadOnlySpan<float>.Empty;

    public Vector3 GetNodeWorldPosition(int nodeIndex) =>
        nodeIndex >= 0 && nodeIndex < WorldMatrices.Length
            ? VrmMath.ExtractTranslation(WorldMatrices[nodeIndex])
            : Vector3.Zero;

    public bool TryGetHumanoidWorldPosition(HumanoidBone bone, out Vector3 position)
    {
        if (Document.TryGetHumanoidNode(bone, out var idx))
        {
            position = GetNodeWorldPosition(idx);
            return true;
        }
        position = Vector3.Zero;
        return false;
    }

    private static void ComputeLocalRestRotations(
        IReadOnlyList<VrmNode> nodes,
        int[] topoOrder,
        Quaternion[] worldRots,
        Quaternion[] parentRots)
    {
        foreach (var idx in topoOrder)
        {
            var parent = nodes[idx].ParentIndex;
            var pRot = parent >= 0 ? worldRots[parent] : Quaternion.Identity;
            parentRots[idx] = pRot;
            worldRots[idx] = VrmMath.SafeNormalize(pRot * nodes[idx].LocalRotation);
        }
    }

    private static int[] BuildTopologicalOrder(IReadOnlyList<VrmNode> nodes)
    {
        var visited = new byte[nodes.Count]; // 0=unvisited, 1=visiting, 2=done
        var order = new List<int>(nodes.Count);

        void Visit(int index)
        {
            if (index < 0 || index >= nodes.Count || visited[index] == 2) return;
            if (visited[index] == 1) return; // break accidental cycle safely
            visited[index] = 1;
            var parent = nodes[index].ParentIndex;
            if (parent >= 0) Visit(parent);
            visited[index] = 2;
            order.Add(index);
        }

        for (var i = 0; i < nodes.Count; i++)
            Visit(i);

        return order.ToArray();
    }
}

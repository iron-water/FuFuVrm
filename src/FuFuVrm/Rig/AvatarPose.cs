using System.Numerics;
using FuFuVrm.Spec;

namespace FuFuVrm;

/// <summary>Runtime-editable expression rule override (mirrors UniVRM VRM10Viewer EmotionElement).</summary>
public readonly record struct ExpressionRuleOverride(
    bool IsBinary,
    VrmExpressionOverride OverrideBlink,
    VrmExpressionOverride OverrideLookAt,
    VrmExpressionOverride OverrideMouth)
{
    public static ExpressionRuleOverride FromExpression(VrmExpression expr) =>
        new(expr.IsBinary, expr.OverrideBlink, expr.OverrideLookAt, expr.OverrideMouth);
}

/// <summary>
/// Mutable runtime pose of a <see cref="VrmDocument"/>: local node TRS, evaluated world matrices,
/// GPU skinning matrix palettes, and resolved expression/morph weights.
/// </summary>
public sealed class AvatarPose
{
    private readonly int[] _topologicalOrder;
    private readonly int[] _constraintOrder;
    private readonly Stack<int> _subtreeStack = new();
    private readonly Dictionary<int, float[]> _animationMorphPool = new();
    private readonly Quaternion[] _restWorldRotations;
    private readonly Quaternion[] _restParentWorldRotations;
    private readonly Dictionary<string, float> _expressionWeights = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, float> _animationExpressionWeights = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<int, float[]> _animationMorphWeights = new();
    private readonly float[][] _meshMorphWeights;
    private readonly VrmMaterialState[] _materials;
    private readonly Dictionary<int, VrmMaterial> _materialOverrides = [];
    private readonly Dictionary<string, ExpressionRuleOverride> _expressionRuleOverrides = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<int, VrmFirstPersonFlag> _firstPersonOverrides = [];
    private readonly Dictionary<string, float> _driveWeights = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, float> _effectiveWeights = new(StringComparer.OrdinalIgnoreCase);
    private float _lookAtOverrideFactor = 1f;
    private Vector3 _rootPosition;
    private float _rootYawRadians;
    private float _rootScale = 1f;

    public AvatarPose(VrmDocument document)
    {
        Document = document ?? throw new ArgumentNullException(nameof(document));
        var count = document.Nodes.Count;
        LocalTranslations = new Vector3[count];
        LocalRotations = new Quaternion[count];
        LocalScales = new Vector3[count];
        WorldMatrices = new Matrix4x4[count];
        _topologicalOrder = BuildTopologicalOrder(document.Nodes);
        _constraintOrder = BuildConstraintOrder(document.NodeConstraints);
        _restWorldRotations = new Quaternion[count];
        _restParentWorldRotations = new Quaternion[count];
        ComputeLocalRestRotations(document.Nodes, _topologicalOrder, _restWorldRotations, _restParentWorldRotations);

        _materials = document.Materials.Select(VrmMaterialState.Rest).ToArray();
        _meshMorphWeights = new float[document.Meshes.Count][];
        for (var i = 0; i < document.Meshes.Count; i++)
        {
            var maxTargets = document.Meshes[i].Primitives.Count > 0
                ? document.Meshes[i].Primitives.Max(p => p.MorphTargets.Count)
                : 0;
            var len = Math.Max(maxTargets, document.Meshes[i].DefaultMorphWeights.Length);
            _meshMorphWeights[i] = new float[len];
        }

        RootYawRadians = document.DefaultForwardYawRadians;
        ResetToRestPose();
        EvaluateWorldMatrices();
        if (document.TryGetHumanoidNode(HumanoidBone.Hips, out var hips) && (uint)hips < count)
        {
            var parent = VrmMath.RestParentTransform(document.Nodes, hips);
            RestHipsHeight = MathF.Abs(Vector3.Transform(document.Nodes[hips].LocalTranslation, parent).Y);
            if (Matrix4x4.Invert(parent, out var inverse)) InverseRestHipsParent = inverse;
        }
    }

    public float RestHipsHeight { get; }
    internal Matrix4x4? InverseRestHipsParent { get; }

    public Quaternion GetRestWorldRotation(int nodeIndex) =>
        nodeIndex >= 0 && nodeIndex < _restWorldRotations.Length ? _restWorldRotations[nodeIndex] : Quaternion.Identity;

    public Quaternion GetRestParentWorldRotation(int nodeIndex) =>
        nodeIndex >= 0 && nodeIndex < _restParentWorldRotations.Length ? _restParentWorldRotations[nodeIndex] : Quaternion.Identity;

    // Compatibility name for callers using the original animation API. Both paths feed the
    // same layer, so authored defaults are not added to absolute glTF weights a second time.
    public void SetAnimatedMorphWeights(int meshIndex, ReadOnlySpan<float> weights, float blendWeight) =>
        SetAnimationMorphWeights(meshIndex, weights, blendWeight);

    public VrmDocument Document { get; }
    public Vector3[] LocalTranslations { get; }
    public Quaternion[] LocalRotations { get; }
    public Vector3[] LocalScales { get; }
    public Matrix4x4[] WorldMatrices { get; }

    public Vector3 RootPosition
    {
        get => _rootPosition;
        set
        {
            if (VrmMath.IsFinite(value)) _rootPosition = value;
        }
    }

    public float RootYawRadians
    {
        get => _rootYawRadians;
        set
        {
            if (float.IsFinite(value)) _rootYawRadians = value;
        }
    }

    public float RootScale
    {
        get => _rootScale;
        set
        {
            if (float.IsFinite(value) && value > 0f) _rootScale = value;
        }
    }

    /// <summary>Semantic gaze direction sampled from a VRMA <c>lookAt</c> node channel, in degrees (yaw around +Y, pitch up positive).</summary>
    public float AnimationLookAtYawDegrees { get; private set; }
    public float AnimationLookAtPitchDegrees { get; private set; }
    public bool HasAnimationLookAt { get; private set; }

    /// <summary>
    /// VRM 1.0 <c>overrideLookAt</c> attenuation factor computed from the current expression weights
    /// (1 = no override, 0 = fully blocked). Callers that drive host LookAt can multiply by this.
    /// </summary>
    public float LookAtOverrideFactor => _lookAtOverrideFactor;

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

        // Animation layers are per-frame sample output; the host expression layer is persistent.
        _driveWeights.Clear();
        _animationExpressionWeights.Clear();
        _animationMorphWeights.Clear();
        HasAnimationLookAt = false;
        AnimationLookAtYawDegrees = 0f;
        AnimationLookAtPitchDegrees = 0f;
        _lookAtOverrideFactor = ComputeLookAtOverrideFactor();
    }

    public void SetExpressionWeight(string expressionName, float weight)
    {
        if (string.IsNullOrWhiteSpace(expressionName) || !float.IsFinite(weight)) return;
        var clamped = Math.Clamp(weight, 0f, 1f);
        if (clamped <= 1e-5f)
            _expressionWeights.Remove(expressionName);
        else
            _expressionWeights[expressionName] = clamped;
    }

    /// <summary>
    /// Combined input expression weight: the host layer (<see cref="SetExpressionWeight"/>) and the
    /// animation layer (<see cref="SetAnimationExpressionWeight"/>) merge per name with max().
    /// </summary>
    public float GetExpressionWeight(string expressionName)
    {
        if (string.IsNullOrWhiteSpace(expressionName)) return 0f;
        if (_driveWeights.TryGetValue(expressionName, out var v)) return v;
        var host = _expressionWeights.TryGetValue(expressionName, out var h) && float.IsFinite(h) ? h : 0f;
        var anim = _animationExpressionWeights.TryGetValue(expressionName, out var a) && float.IsFinite(a) ? a : 0f;
        return MathF.Max(host, anim);
    }

    /// <summary>Writes one expression weight into the per-frame animation layer (VRMA expression channels).</summary>
    public void SetAnimationExpressionWeight(string expressionName, float weight)
    {
        if (string.IsNullOrWhiteSpace(expressionName) || !float.IsFinite(weight)) return;
        var clamped = Math.Clamp(weight, 0f, 1f);
        if (clamped <= 1e-5f)
            _animationExpressionWeights.Remove(expressionName);
        else
            _animationExpressionWeights[expressionName] = clamped;
    }

    public float GetAnimationExpressionWeight(string expressionName) =>
        !string.IsNullOrWhiteSpace(expressionName) && _animationExpressionWeights.TryGetValue(expressionName, out var w) && float.IsFinite(w) ? w : 0f;

    public void ClearAnimationExpressionWeights() => _animationExpressionWeights.Clear();
    internal void OverrideDriveWeight(string key, float value) => _driveWeights[key] = Math.Clamp(value, 0, 1);
    internal void RefreshGazeOverride() => _lookAtOverrideFactor = ComputeLookAtOverrideFactor();

    public VrmMaterialState GetMaterial(int index, VrmMaterial fallback) =>
        (uint)index < _materials.Length ? _materials[index] : VrmMaterialState.Rest(fallback);

    public VrmMaterial GetEffectiveMaterial(int index) =>
        _materialOverrides.TryGetValue(index, out var overridden)
            ? overridden
            : ((uint)index < (uint)Document.Materials.Count ? Document.Materials[index] : new VrmMaterial { Name = "Fallback" });

    public void SetMaterialOverride(int index, VrmMaterial? material)
    {
        if ((uint)index >= (uint)Document.Materials.Count) return;
        if (material is null) _materialOverrides.Remove(index);
        else _materialOverrides[index] = material;
        ResolveMorphWeights();
    }

    public bool HasMaterialOverride(int index) => _materialOverrides.ContainsKey(index);
    public void ClearMaterialOverrides() { _materialOverrides.Clear(); ResolveMorphWeights(); }

    public ExpressionRuleOverride GetEffectiveExpressionRule(VrmExpression expr) =>
        _expressionRuleOverrides.TryGetValue(expr.Name, out var rule)
            ? rule
            : ExpressionRuleOverride.FromExpression(expr);

    public void SetExpressionRuleOverride(string expressionName, ExpressionRuleOverride? rule)
    {
        if (string.IsNullOrWhiteSpace(expressionName)) return;
        if (rule is null) _expressionRuleOverrides.Remove(expressionName);
        else _expressionRuleOverrides[expressionName] = rule.Value;
        _lookAtOverrideFactor = ComputeLookAtOverrideFactor();
    }

    public void ClearExpressionRuleOverrides()
    {
        _expressionRuleOverrides.Clear();
        _lookAtOverrideFactor = ComputeLookAtOverrideFactor();
    }

    public VrmFirstPersonFlag GetEffectiveFirstPersonFlag(int nodeIndex, VrmFirstPersonFlag authoredDefault = VrmFirstPersonFlag.Auto)
    {
        if (_firstPersonOverrides.TryGetValue(nodeIndex, out var flag)) return flag;
        foreach (var ann in Document.FirstPersonMeshAnnotations)
            if (ann.Node == nodeIndex) return ann.Flag;
        return authoredDefault;
    }

    public void SetFirstPersonFlagOverride(int nodeIndex, VrmFirstPersonFlag? flag)
    {
        if (flag is null) _firstPersonOverrides.Remove(nodeIndex);
        else _firstPersonOverrides[nodeIndex] = flag.Value;
    }

    public void ClearFirstPersonFlagOverrides() => _firstPersonOverrides.Clear();

    /// <summary>Clears all expression weights, including per-frame animation channels.</summary>
    public void ClearExpressions()
    {
        _expressionWeights.Clear();
        _driveWeights.Clear();
        _animationExpressionWeights.Clear();
    }

    /// <summary>Clears only the persistent host layer (used by ExpressionController per frame).</summary>
    public void ClearHostExpressionWeights() => _expressionWeights.Clear();

    /// <summary>
    /// Expression weight after VRM 1.0 binary quantisation and overrideBlink / overrideLookAt /
    /// overrideMouth validation. Names not declared on the document fall back to the raw input weight.
    /// </summary>
    public float GetResolvedExpressionWeight(string expressionName)
    {
        if (string.IsNullOrWhiteSpace(expressionName)) return 0f;
        var effective = ComputeEffectiveExpressionWeights();
        return effective.TryGetValue(expressionName, out var weight)
            ? weight
            : Math.Clamp(GetExpressionWeight(expressionName), 0f, 1f);
    }

    /// <summary>
    /// Writes per-mesh morph weights sampled from a plain glTF <c>weights</c> channel. Stored in the
    /// per-frame animation layer and cleared by <see cref="ResetToRestPose"/>.
    /// </summary>
    internal int[] GetConstraintOrder() => _constraintOrder;

    private static int[] BuildConstraintOrder(IReadOnlyList<VrmNodeConstraint> constraints)
    {
        var count = constraints.Count;
        if (count <= 1) return count == 1 ? [0] : [];

        // Kahn topological sort so A -> B -> C always evaluates source before dependent target.
        var producers = new Dictionary<int, List<int>>();
        for (var i = 0; i < count; i++)
        {
            var t = constraints[i].TargetNodeIndex;
            if (!producers.TryGetValue(t, out var list))
            {
                list = [];
                producers[t] = list;
            }
            list.Add(i);
        }

        var inDegree = new int[count];
        var adj = new List<int>[count];
        for (var i = 0; i < count; i++)
        {
            adj[i] = [];
            if (producers.TryGetValue(constraints[i].SourceNodeIndex, out var deps))
            {
                foreach (var dep in deps)
                {
                    if (dep == i) continue;
                    adj[dep].Add(i);
                    inDegree[i]++;
                }
            }
        }

        var order = new List<int>(count);
        var queue = new Queue<int>();
        for (var i = 0; i < count; i++)
            if (inDegree[i] == 0) queue.Enqueue(i);

        while (queue.Count > 0)
        {
            var u = queue.Dequeue();
            order.Add(u);
            foreach (var v in adj[u])
                if (--inDegree[v] == 0) queue.Enqueue(v);
        }

        // Cycles (invalid per spec) append remaining entries in authored order so we never drop them silently.
        if (order.Count < count)
        {
            var seen = new bool[count];
            foreach (var idx in order) seen[idx] = true;
            for (var i = 0; i < count; i++)
                if (!seen[i]) order.Add(i);
        }
        return order.ToArray();
    }

    public void SetAnimationMorphWeights(int meshIndex, ReadOnlySpan<float> weights, float blendWeight)
    {
        if (meshIndex < 0 || meshIndex >= _meshMorphWeights.Length || weights.IsEmpty || !float.IsFinite(blendWeight)) return;
        var target = _meshMorphWeights[meshIndex];
        if (!_animationMorphWeights.TryGetValue(meshIndex, out var anim))
        {
            if (!_animationMorphPool.TryGetValue(meshIndex, out anim!))
            {
                anim = new float[target.Length];
                _animationMorphPool[meshIndex] = anim;
            }
            Array.Clear(anim);
            var defaults = Document.Meshes[meshIndex].DefaultMorphWeights;
            for (var i = 0; i < Math.Min(anim.Length, defaults.Length); i++)
            {
                var value = defaults[i];
                anim[i] = float.IsFinite(value) ? value : 0f;
            }
            _animationMorphWeights[meshIndex] = anim;
        }

        var blend = Math.Clamp(blendWeight, 0f, 1f);
        var count = Math.Min(anim.Length, weights.Length);
        for (var i = 0; i < count; i++)
        {
            var sampled = weights[i];
            if (!float.IsFinite(sampled)) continue;
            var blended = anim[i] + (sampled - anim[i]) * blend;
            if (float.IsFinite(blended)) anim[i] = blended;
        }
    }

    public ReadOnlySpan<float> GetAnimationMorphWeights(int meshIndex) =>
        _animationMorphWeights.TryGetValue(meshIndex, out var weights) ? weights : ReadOnlySpan<float>.Empty;

    public void ClearAnimationMorphWeights() => _animationMorphWeights.Clear();

    /// <summary>
    /// Applies semantic VRMA gaze using the document's bone or expression range maps.
    /// Without an authored map, uses the procedural eye/neck/head split.
    /// </summary>
    public void ApplyAnimationLookAtDegrees(float yawDegrees, float pitchDegrees, float weight = 1f)
    {
        if (!float.IsFinite(weight) || !float.IsFinite(yawDegrees) || !float.IsFinite(pitchDegrees))
            return;
        weight = Math.Clamp(weight, 0f, 1f);
        if (weight <= 1e-4f)
            return;

        HasAnimationLookAt = true;
        AnimationLookAtYawDegrees = yawDegrees;
        AnimationLookAtPitchDegrees = pitchDegrees;
        _lookAtOverrideFactor = ComputeLookAtOverrideFactor();
        var scale = weight * _lookAtOverrideFactor;
        var spec = Document.LookAt;
        if (scale <= 1e-5f && !spec.ExpressionMode) return;
        // A recorded humanoid clip already supplies neck and head rotations. For an authored VRM
        // range map, applying the procedural head-follow distribution again displaces eyes and jaw.
        if (TryApplyMappedGaze(yawDegrees, pitchDegrees, weight)) return;
        var yaw = Math.Clamp(yawDegrees * scale, -spec.HeadMaxYawDegrees, spec.HeadMaxYawDegrees);
        var pitch = Math.Clamp(pitchDegrees * scale, -spec.HeadMaxPitchDegrees, spec.HeadMaxPitchDegrees);
        var forwardSign = Document.Metadata.SpecVersion == VrmSpecVersion.Vrm0 ? -1f : 1f;

        // Mirror LookAtSolver default distribution so clip gaze and host LookAt look consistent.
        const float headFollowWeight = 0.65f;
        const float eyeFollowWeight = 0.85f;
        var headYawRad = yaw * headFollowWeight * VrmMath.DegToRad;
        var headPitchRad = -pitch * headFollowWeight * VrmMath.DegToRad * forwardSign;

        if (Document.TryGetHumanoidNode(HumanoidBone.Neck, out var neckIdx))
        {
            var qNeck = Quaternion.CreateFromYawPitchRoll(headYawRad * 0.35f, headPitchRad * 0.35f, 0f);
            LocalRotations[neckIdx] = VrmMath.SafeNormalize(LocalRotations[neckIdx] * qNeck);
        }

        if (Document.TryGetHumanoidNode(HumanoidBone.Head, out var headIdx))
        {
            var qHead = Quaternion.CreateFromYawPitchRoll(headYawRad * 0.65f, headPitchRad * 0.65f, 0f);
            LocalRotations[headIdx] = VrmMath.SafeNormalize(LocalRotations[headIdx] * qHead);
        }

        var eyeYawMax = MathF.Min(spec.HorizontalInnerMaxDegrees, spec.HorizontalOuterMaxDegrees);
        var eyePitchUp = spec.VerticalUpMaxDegrees;
        var eyePitchDown = spec.VerticalDownMaxDegrees;
        var clampedEyeYaw = Math.Clamp(yaw * eyeFollowWeight, -eyeYawMax, eyeYawMax) * VrmMath.DegToRad;
        var clampedEyePitch = -Math.Clamp(pitch * eyeFollowWeight, -eyePitchDown, eyePitchUp) * VrmMath.DegToRad * forwardSign;
        var qEye = Quaternion.CreateFromYawPitchRoll(clampedEyeYaw, clampedEyePitch, 0f);

        if (Document.TryGetHumanoidNode(HumanoidBone.LeftEye, out var leftEye))
            LocalRotations[leftEye] = VrmMath.SafeNormalize(LocalRotations[leftEye] * qEye);
        if (Document.TryGetHumanoidNode(HumanoidBone.RightEye, out var rightEye))
            LocalRotations[rightEye] = VrmMath.SafeNormalize(LocalRotations[rightEye] * qEye);
    }

    internal bool TryApplyMappedGaze(float yawDegrees, float pitchDegrees, float weight)
    {
        var spec = Document.LookAt;
        if (spec.InputMaxDegrees is not { } limits) return false;
        static float Map(float degrees, float input, float output) => Math.Clamp(degrees / MathF.Max(.0001f, input), -1f, 1f) * output;
        var inner = Map(yawDegrees, limits.X, spec.HorizontalInnerMaxDegrees);
        var outer = Map(yawDegrees, limits.Y, spec.HorizontalOuterMaxDegrees);
        var vertical = pitchDegrees > 0 ? Map(pitchDegrees, limits.Z, spec.VerticalUpMaxDegrees)
            : Map(pitchDegrees, limits.W, spec.VerticalDownMaxDegrees);
        if (spec.ExpressionMode)
        {
            // Never put clip output in the host layer: ExpressionController refreshes it
            // after sampling. ResolveMorphWeights applies the group override exactly once.
            void SetDirection(string name, float target) => SetAnimationExpressionWeight(name,
                float.Lerp(GetAnimationExpressionWeight(name), Math.Clamp(target, 0f, 1f), weight));
            SetDirection("lookLeft", outer);
            SetDirection("lookRight", -outer);
            SetDirection("lookUp", vertical);
            SetDirection("lookDown", -vertical);
        }
        else
        {
            var scale = weight * _lookAtOverrideFactor * VrmMath.DegToRad;
            // Pitch is positive up, while the rig's forward axis is -Z in VRM 0.x and +Z in 1.0.
            var pitch = (Document.Metadata.SpecVersion == VrmSpecVersion.Vrm0 ? vertical : -vertical) * scale;
            void RotateEye(HumanoidBone bone, float horizontal)
            {
                if (!Document.TryGetHumanoidNode(bone, out var index)) return;
                var q = Quaternion.CreateFromYawPitchRoll(horizontal * scale, pitch, 0);
                var parent = GetRestParentWorldRotation(index);
                var localDelta = Quaternion.Inverse(parent) * q * parent;
                LocalRotations[index] = VrmMath.SafeNormalize(localDelta * LocalRotations[index]);
            }
            RotateEye(HumanoidBone.LeftEye, yawDegrees > 0 ? outer : inner);
            RotateEye(HumanoidBone.RightEye, yawDegrees > 0 ? inner : outer);
        }
        return true;
    }

    public void EvaluateWorldMatrices()
    {
        EvaluateWorldMatricesCore();
        if (Document.NodeConstraints.Count > 0)
            NodeConstraintSolver.ApplyConstraints(this);
    }

    internal void EvaluateWorldMatricesCore()
    {
        var root = RootTransform;
        foreach (var nodeIndex in _topologicalOrder)
        {
            SanitizeLocalTransform(nodeIndex);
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
        var count = Document.Nodes.Count;
        if ((uint)startNodeIndex >= (uint)count) return;
        var stack = _subtreeStack;
        stack.Clear();
        stack.Push(startNodeIndex);
        var root = RootTransform;
        var steps = 0;
        while (stack.Count > 0 && steps++ < count)
        {
            var idx = stack.Pop();
            if ((uint)idx >= (uint)count) continue;
            SanitizeLocalTransform(idx);
            var local = VrmMath.ComposeTrs(LocalTranslations[idx], LocalRotations[idx], LocalScales[idx]);
            var parent = Document.Nodes[idx].ParentIndex;
            WorldMatrices[idx] = parent >= 0 ? local * WorldMatrices[parent] : local * root;
            var children = Document.Nodes[idx].Children;
            for (var c = children.Length - 1; c >= 0; c--)
            {
                var child = children[c];
                if ((uint)child < (uint)count && Document.Nodes[child].ParentIndex == idx)
                    stack.Push(child);
            }
        }
    }

    private void SanitizeLocalTransform(int nodeIndex)
    {
        var node = Document.Nodes[nodeIndex];
        var translation = LocalTranslations[nodeIndex];
        if (!VrmMath.IsFinite(translation))
        {
            var rest = node.LocalTranslation;
            LocalTranslations[nodeIndex] = VrmMath.IsFinite(rest) ? rest : Vector3.Zero;
        }

        var rotation = LocalRotations[nodeIndex];
        if (!VrmMath.IsRotation(rotation))
        {
            var rest = node.LocalRotation;
            LocalRotations[nodeIndex] = VrmMath.IsRotation(rest) ? VrmMath.SafeNormalize(rest) : Quaternion.Identity;
        }
        else if (MathF.Abs(rotation.LengthSquared() - 1f) > 1e-4f)
        {
            LocalRotations[nodeIndex] = VrmMath.SafeNormalize(rotation);
        }

        var scale = LocalScales[nodeIndex];
        if (!VrmMath.IsFinite(scale))
        {
            var rest = node.LocalScale;
            LocalScales[nodeIndex] = VrmMath.IsFinite(rest) ? rest : Vector3.One;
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
            Array.Clear(target);
            var defaults = Document.Meshes[m].DefaultMorphWeights;
            for (var i = 0; i < Math.Min(target.Length, defaults.Length); i++)
            {
                var value = defaults[i];
                target[i] = float.IsFinite(value) ? value : 0f;
            }

            if (_animationMorphWeights.TryGetValue(m, out var animated))
            {
                var count = Math.Min(target.Length, animated.Length);
                for (var i = 0; i < count; i++)
                {
                    var value = animated[i];
                    if (float.IsFinite(value)) target[i] = value;
                }
            }
        }

        for (int i = 0; i < _materials.Length; i++) _materials[i] = VrmMaterialState.Rest(GetEffectiveMaterial(i));
        var effective = ComputeEffectiveExpressionWeights();
        foreach (var (name, rawWeight) in effective)
        {
            if (!float.IsFinite(rawWeight) || rawWeight <= 1e-6f) continue;
            if (!Document.Expressions.TryGetValue(name, out var expr)) continue;
            foreach (var material in expr.MaterialBindings)
            {
                var index = material.MaterialIndex;
                if ((uint)index < _materials.Length)
                    _materials[index] = _materials[index].Apply(GetEffectiveMaterial(index), material, rawWeight);
            }
            foreach (var bind in expr.MorphBindings)
            {
                if (bind.MeshIndex < 0 || bind.MeshIndex >= _meshMorphWeights.Length) continue;
                var weights = _meshMorphWeights[bind.MeshIndex];
                if (bind.MorphTargetIndex < 0 || bind.MorphTargetIndex >= weights.Length) continue;
                if (!float.IsFinite(bind.Weight)) continue;
                var addition = bind.Weight * rawWeight;
                if (!float.IsFinite(addition)) continue;
                var current = weights[bind.MorphTargetIndex];
                if (!float.IsFinite(current)) current = 0f;
                var next = current + addition;
                weights[bind.MorphTargetIndex] = Math.Clamp(float.IsFinite(next) ? next : current, 0f, 1f);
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
            var pRot = (uint)parent < worldRots.Length ? worldRots[parent] : Quaternion.Identity;
            parentRots[idx] = pRot;
            worldRots[idx] = VrmMath.SafeNormalize(pRot * nodes[idx].LocalRotation);
        }
    }

    private Dictionary<string, float> ComputeEffectiveExpressionWeights()
    {
        var effective = _effectiveWeights;
        effective.Clear();
        float blinkRate = 0f, lookAtRate = 0f, mouthRate = 0f;

        foreach (var (name, expr) in Document.Expressions)
        {
            var rule = GetEffectiveExpressionRule(expr);
            var rawInput = GetExpressionWeight(name);
            var input = float.IsFinite(rawInput) ? Math.Clamp(rawInput, 0f, 1f) : 0f;
            var weight = rule.IsBinary ? (input >= 0.5f ? 1f : 0f) : input;
            effective[name] = weight;

            if (!VrmExpressionKinds.IsBlink(name))
                blinkRate += OverrideRate(rule.OverrideBlink, weight);
            if (!VrmExpressionKinds.IsLookAt(name))
                lookAtRate += OverrideRate(rule.OverrideLookAt, weight);
            if (!VrmExpressionKinds.IsMouth(name))
                mouthRate += OverrideRate(rule.OverrideMouth, weight);
        }

        blinkRate = Math.Clamp(blinkRate, 0f, 1f);
        lookAtRate = Math.Clamp(lookAtRate, 0f, 1f);
        mouthRate = Math.Clamp(mouthRate, 0f, 1f);
        _lookAtOverrideFactor = 1f - lookAtRate;

        if (blinkRate <= 1e-6f && lookAtRate <= 1e-6f && mouthRate <= 1e-6f)
            return effective;

        var blinkFactor = 1f - blinkRate;
        var lookAtFactor = 1f - lookAtRate;
        var mouthFactor = 1f - mouthRate;
        foreach (var name in Document.Expressions.Keys)
        {
            if (!Document.Expressions.TryGetValue(name, out var expr)) continue;
            var rule = GetEffectiveExpressionRule(expr);
            float factor;
            if (VrmExpressionKinds.IsBlink(name))
                factor = blinkFactor;
            else if (VrmExpressionKinds.IsLookAt(name))
                factor = lookAtFactor;
            else if (VrmExpressionKinds.IsMouth(name))
                factor = mouthFactor;
            else
                continue;

            if (factor >= 1f - 1e-6f) continue;
            if (rule.IsBinary)
            {
                effective[name] = 0f;
            }
            else
            {
                var scaled = effective[name] * factor;
                effective[name] = float.IsFinite(scaled) ? scaled : 0f;
            }
        }

        return effective;
    }

    private float ComputeLookAtOverrideFactor()
    {
        var lookAtRate = 0f;
        foreach (var (name, expr) in Document.Expressions)
        {
            if (VrmExpressionKinds.IsLookAt(name)) continue;
            var rule = GetEffectiveExpressionRule(expr);
            var rawInput = GetExpressionWeight(name);
            var input = float.IsFinite(rawInput) ? Math.Clamp(rawInput, 0f, 1f) : 0f;
            var weight = rule.IsBinary ? (input >= 0.5f ? 1f : 0f) : input;
            var rate = OverrideRate(rule.OverrideLookAt, weight);
            if (float.IsFinite(rate)) lookAtRate += rate;
        }
        return 1f - Math.Clamp(lookAtRate, 0f, 1f);
    }

    private static float OverrideRate(VrmExpressionOverride kind, float weight) => kind switch
    {
        VrmExpressionOverride.Block => weight > 0f ? 1f : 0f,
        VrmExpressionOverride.Blend => weight,
        _ => 0f
    };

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

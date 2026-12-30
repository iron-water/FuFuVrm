using System.Numerics;

using FuFuVrm;

namespace FuFuVrm.SpringBone;

/// <summary>
/// Names and shape of the FastSpringBone per-frame pipeline.
///
/// Observed in UniVRM's <c>FastSpringBoneScheduler.Schedule</c> (study/decompiled/SpringBoneJobs):
///   1. buffer reconstruction (only when the buffer set changed): backup tails → rebuild the combined buffer →
///      PullTransform → LoadSprings / LoadColliders / OffsetLogics per source → InitCurrentTails;
///   2. PullTransformJob      — IJobParallelForTransform over every flattened transform;
///   3. combined.FlipBuffer() — host call between the jobs: prev ← current, current ← next, next ← old prev;
///   4. UpdateFastSpringBoneJob — IJobParallelFor over springs (inner loop batch size 1), writes NextTails;
///   5. PushTransformJob      — IJobParallelForTransform over every flattened transform.
///
/// The clean-room batch models the steady-state frame (2..5): the buffer set is fixed at Create time.
/// </summary>
public static class FastSpringBonePipeline
{
    /// <summary>Phase 1: gather transform state (PullTransformJob).</summary>
    public const string PullPhase = "pull";

    /// <summary>Phase 2: rotate the tail triple buffer and solve every spring (FlipBuffer + UpdateFastSpringBoneJob).</summary>
    public const string UpdatePhase = "update";

    /// <summary>Phase 3: commit / observe the solved rotations (PushTransformJob).</summary>
    public const string PushPhase = "push";

    public const string PullTransformsStep = "PullTransforms";
    public const string FlipTailsStep = "FlipTails";
    public const string UpdateSpringsStep = "UpdateSprings";
    public const string PushTransformsStep = "PushTransforms";

    /// <summary>Phases in execution order.</summary>
    public static IReadOnlyList<string> Phases { get; } = new[] { PullPhase, UpdatePhase, PushPhase };

    /// <summary>Steps in execution order (phase by phase).</summary>
    public static IReadOnlyList<string> Steps { get; } = new[]
    {
        PullTransformsStep,
        FlipTailsStep,
        UpdateSpringsStep,
        PushTransformsStep,
    };
}

/// <summary>
/// One spring chain of the flattened transform list: (start, count) with the same meaning as UniVRM's
/// <c>BlittableSpan</c> (start index into the combined array, count).
/// </summary>
public readonly record struct SpringBatchSpan(int Start, int Count)
{
    public int End => Start + Count;

    public bool Contains(int index) => index >= Start && index < End;
}

/// <summary>One model's spring input: a skeleton, its chains (one chain = one spring) and the model-level settings.</summary>
public sealed class FastSpringBoneModel
{
    public required string Name { get; init; }

    public required Skeleton Skeleton { get; init; }

    /// <summary>Springs of this model. Each chain is bound to its own <see cref="SpringBoneSimulator"/> (one spring = one solver).</summary>
    public required IReadOnlyList<SpringChain> Chains { get; init; }

    public ModelLevelSettings ModelLevel { get; init; }

    /// <summary>Center node index (tails are stored in center-local space), or -1.</summary>
    public int CenterNodeIndex { get; init; } = -1;
}

/// <summary>
/// The clean-room analogue of <c>BlittableSpring</c>: where one spring's joints and colliders live in the
/// combined arrays, plus the offsets that map its model-local transform indices into the flattened list.
/// </summary>
public sealed class SpringBatchSpring
{
    public required int GlobalSpringIndex { get; init; }

    public required int ModelIndex { get; init; }

    /// <summary>Chain index inside its model.</summary>
    public required int ChainIndex { get; init; }

    /// <summary>Joint range in the combined joint array (the "logic span").</summary>
    public required SpringBatchSpan LogicSpan { get; init; }

    /// <summary>Collider range in the combined collider array.</summary>
    public required SpringBatchSpan ColliderSpan { get; init; }

    /// <summary>Added to every model-local transform index of this spring to get the combined transform index.</summary>
    public required int TransformIndexOffset { get; init; }

    /// <summary>Center node as a model-local transform index, or -1.</summary>
    public required int CenterTransformIndex { get; init; }
}

/// <summary>
/// The clean-room analogue of <c>BlittableJointImmutable</c>: one joint of a spring.
/// Transform indices are model-local; add <see cref="SpringBatchSpring.TransformIndexOffset"/> to reach the
/// combined transform list (that is what <c>UpdateFastSpringBoneJob</c> does with <c>transformIndexOffset</c>).
/// </summary>
public readonly record struct SpringBatchJoint(
    int SpringIndex,
    int HeadTransformIndex,
    int ParentTransformIndex,
    int TailTransformIndex,
    Quaternion RestLocalRotation,
    Vector3 BoneAxis,
    float Length);

/// <summary>
/// The clean-room analogue of <c>FastSpringBoneCombinedBuffer</c> + <c>FastSpringBoneScheduler</c>:
/// merges several models' springs into one flattened layout (spans / offsets / counts) and runs the
/// three-phase Pull → Update → Push pipeline on top of per-spring <see cref="SpringBoneSimulator"/> instances.
///
/// Differences from the original (documented, not hidden):
///   · the solver is the single-threaded <see cref="SpringBoneSimulator"/>; "parallel" here is the job
///     description and the per-index bookkeeping, not threads;
///   · the solver keeps the authoritative tails. <see cref="PrevTails"/>/<see cref="CurrentTails"/>/<see cref="NextTails"/>
///     are a flattened, world-space mirror refreshed by the pipeline (same triple-buffer rotation as
///     <c>FlipBuffer</c>) so that the merge arithmetic can be checked from the outside;
///   · <see cref="SpringBoneSimulator"/> writes localRotation back to the skeleton itself, so the Push step
///     re-reads the committed rotations into <see cref="TransformRotations"/> instead of writing them;
///   · the flattened transform list is built in deterministic insertion order (joints, parents, colliders,
///     center, de-duplicated) — the original uses a HashSet whose order is unspecified.
/// </summary>
public sealed class FastSpringBoneBatch
{
    private readonly FastSpringBoneModel[] _models;
    private readonly SpringBoneSimulator[] _springSimulators;
    private readonly SpringBatchSpring[] _springs;
    private readonly SpringBatchJoint[] _joints;
    private readonly int[] _modelTransformOffsets;
    private readonly int[] _modelTransformCounts;
    private readonly int[][] _modelTransformNodes;
    private readonly (int ModelIndex, int NodeIndex)[] _transformRefs;
    private readonly Vector3[] _transformPositions;
    private readonly Quaternion[] _transformRotations;
    private Vector3[] _prevTails;
    private Vector3[] _currentTails;
    private Vector3[] _nextTails;

    private FastSpringBoneBatch(
        FastSpringBoneModel[] models,
        SpringBoneSimulator[] springSimulators,
        SpringBatchSpring[] springs,
        SpringBatchJoint[] joints,
        int colliderCount,
        int[] modelTransformOffsets,
        int[] modelTransformCounts,
        int[][] modelTransformNodes,
        (int ModelIndex, int NodeIndex)[] transformRefs,
        Vector3[] prevTails,
        Vector3[] currentTails,
        Vector3[] nextTails)
    {
        _models = models;
        _springSimulators = springSimulators;
        _springs = springs;
        _joints = joints;
        ColliderCount = colliderCount;
        _modelTransformOffsets = modelTransformOffsets;
        _modelTransformCounts = modelTransformCounts;
        _modelTransformNodes = modelTransformNodes;
        _transformRefs = transformRefs;
        _transformPositions = new Vector3[transformRefs.Length];
        _transformRotations = new Quaternion[transformRefs.Length];
        _prevTails = prevTails;
        _currentTails = currentTails;
        _nextTails = nextTails;
    }

    public int ModelCount => _models.Length;

    /// <summary>Number of springs in the combined buffer (one per chain).</summary>
    public int SpringCount => _springs.Length;

    /// <summary>Number of joints in the combined joint array (the "logics" count).</summary>
    public int LogicCount => _joints.Length;

    public int ColliderCount { get; }

    /// <summary>Number of entries in the flattened, de-duplicated transform list across all models.</summary>
    public int TransformCount => _transformRefs.Length;

    /// <summary>World-space mirror of the previous tails (same layout as the combined joint array).</summary>
    public IReadOnlyList<Vector3> PrevTails => _prevTails;

    /// <summary>World-space mirror of the current tails (one frame behind <see cref="NextTails"/> because of the flip).</summary>
    public IReadOnlyList<Vector3> CurrentTails => _currentTails;

    /// <summary>World-space mirror of the tails produced by the last update.</summary>
    public IReadOnlyList<Vector3> NextTails => _nextTails;

    /// <summary>World position of every flattened transform as gathered by the last Pull step.</summary>
    public IReadOnlyList<Vector3> TransformPositions => _transformPositions;

    /// <summary>World rotation of every flattened transform (Pull, then re-read by the Push step).</summary>
    public IReadOnlyList<Quaternion> TransformRotations => _transformRotations;

    public SpringBatchSpring Spring(int springIndex) => _springs[springIndex];

    public SpringBatchJoint Joint(int jointIndex) => _joints[jointIndex];

    public SpringBoneSimulator Simulator(int springIndex) => _springSimulators[springIndex];

    public int ModelTransformOffset(int modelIndex) => _modelTransformOffsets[modelIndex];

    public int ModelTransformCount(int modelIndex) => _modelTransformCounts[modelIndex];

    /// <summary>Skeleton node index of a model-local transform slot.</summary>
    public int ModelNodeIndex(int modelIndex, int localTransformIndex) => _modelTransformNodes[modelIndex][localTransformIndex];

    /// <summary>Which model / skeleton node a combined transform slot belongs to.</summary>
    public (int ModelIndex, int NodeIndex) TransformRef(int combinedTransformIndex) => _transformRefs[combinedTransformIndex];

    /// <summary>Combined index of joint <paramref name="jointIndex"/> of <paramref name="springIndex"/>.</summary>
    public int CombinedJointIndex(int springIndex, int jointIndex) => _springs[springIndex].LogicSpan.Start + jointIndex;

    /// <summary>Combined index of a model-local transform index used by <paramref name="springIndex"/>.</summary>
    public int CombinedTransformIndex(int springIndex, int localTransformIndex) =>
        _springs[springIndex].TransformIndexOffset + localTransformIndex;

    /// <summary>
    /// Merges the models into one flattened layout. The result is immutable: the buffer set never changes
    /// afterwards (UniVRM rebuilds on change; this batch models the steady state, so rebuild = Create again).
    /// </summary>
    public static FastSpringBoneBatch Create(IEnumerable<FastSpringBoneModel> models)
    {
        ArgumentNullException.ThrowIfNull(models);
        var modelArray = models.ToArray();
        var simulators = new List<SpringBoneSimulator>();
        var springs = new List<SpringBatchSpring>();
        var joints = new List<SpringBatchJoint>();
        var modelOffsets = new int[modelArray.Length];
        var modelCounts = new int[modelArray.Length];
        var modelNodes = new int[modelArray.Length][];
        var transformRefs = new List<(int ModelIndex, int NodeIndex)>();
        var logicCursor = 0;
        var colliderCursor = 0;

        for (var modelIndex = 0; modelIndex < modelArray.Length; modelIndex++)
        {
            var model = modelArray[modelIndex]
                ?? throw new ArgumentException($"Model {modelIndex} is null.", nameof(models));
            if (model.Skeleton is null)
            {
                throw new ArgumentException($"Model '{model.Name}' has no skeleton.", nameof(models));
            }

            if (model.Chains is null)
            {
                throw new ArgumentException($"Model '{model.Name}' has no chain list.", nameof(models));
            }

            var nodes = BuildTransformList(model);
            var localIndex = new Dictionary<int, int>(nodes.Length);
            for (var t = 0; t < nodes.Length; t++)
            {
                localIndex[nodes[t]] = t;
            }

            modelOffsets[modelIndex] = transformRefs.Count;
            modelCounts[modelIndex] = nodes.Length;
            modelNodes[modelIndex] = nodes;
            foreach (var node in nodes)
            {
                transformRefs.Add((modelIndex, node));
            }

            var centerTransformIndex = model.CenterNodeIndex >= 0 ? localIndex[model.CenterNodeIndex] : -1;

            for (var chainIndex = 0; chainIndex < model.Chains.Count; chainIndex++)
            {
                var chain = model.Chains[chainIndex]
                    ?? throw new ArgumentException($"Model '{model.Name}' chain {chainIndex} is null.", nameof(models));

                // One simulator per spring: that is what makes the per-spring parallel-for body identical to
                // stepping a single chain (see SpringBoneSimulator's per-chain loop).
                var simulator = new SpringBoneSimulator(model.Skeleton, new[] { chain }, model.ModelLevel, model.CenterNodeIndex);
                var springIndex = simulators.Count;
                simulators.Add(simulator);

                springs.Add(new SpringBatchSpring
                {
                    GlobalSpringIndex = springIndex,
                    ModelIndex = modelIndex,
                    ChainIndex = chainIndex,
                    LogicSpan = new SpringBatchSpan(logicCursor, chain.Joints.Length),
                    ColliderSpan = new SpringBatchSpan(colliderCursor, chain.Colliders.Count),
                    TransformIndexOffset = modelOffsets[modelIndex],
                    CenterTransformIndex = centerTransformIndex,
                });

                // Joint data, computed exactly like FastSpringBoneBuffer.LogicFromTransform:
                // length = |tail.localPosition ⊙ tail.lossyScale|, boneAxis = normalize(that), rest = head.localRotation.
                for (var j = 0; j < chain.Nodes.Length - 1; j++)
                {
                    var headNode = chain.Nodes[j];
                    var tailNode = chain.Nodes[j + 1];
                    var parentNode = model.Skeleton.Node(headNode).ParentIndex;
                    var tailLocalPosition = model.Skeleton.Node(tailNode).LocalPosition;
                    var tailScale = model.Skeleton.GetLossyScale(tailNode);
                    var scaledChild = new Vector3(
                        tailLocalPosition.X * tailScale.X,
                        tailLocalPosition.Y * tailScale.Y,
                        tailLocalPosition.Z * tailScale.Z);

                    joints.Add(new SpringBatchJoint(
                        SpringIndex: springIndex,
                        HeadTransformIndex: localIndex[headNode],
                        ParentTransformIndex: parentNode >= 0 ? localIndex[parentNode] : -1,
                        TailTransformIndex: localIndex[tailNode],
                        RestLocalRotation: model.Skeleton.Node(headNode).LocalRotation,
                        BoneAxis: VrmMath.NormalizeSafe(scaledChild),
                        Length: scaledChild.Length()));
                }

                logicCursor += chain.Joints.Length;
                colliderCursor += chain.Colliders.Count;
            }
        }

        // Tail mirrors start equal to the bind-time tails (the analogue of InitCurrentTailsJob filling
        // current = prev = next from the tail transform position).
        var prevTails = new Vector3[logicCursor];
        var currentTails = new Vector3[logicCursor];
        var nextTails = new Vector3[logicCursor];
        for (var s = 0; s < springs.Count; s++)
        {
            var span = springs[s].LogicSpan;
            for (var j = 0; j < span.Count; j++)
            {
                var tail = simulators[s].GetCurrentTailWorld(0, j);
                prevTails[span.Start + j] = tail;
                currentTails[span.Start + j] = tail;
                nextTails[span.Start + j] = tail;
            }
        }

        return new FastSpringBoneBatch(
            modelArray,
            simulators.ToArray(),
            springs.ToArray(),
            joints.ToArray(),
            colliderCursor,
            modelOffsets,
            modelCounts,
            modelNodes,
            transformRefs.ToArray(),
            prevTails,
            currentTails,
            nextTails);
    }

    /// <summary>
    /// Builds (but does not run) the per-frame job graph:
    /// pull[PullTransforms(n = TransformCount)] → update[FlipTails, UpdateSprings(n = SpringCount)] →
    /// push[PushTransforms(n = TransformCount)].
    /// </summary>
    public JobGraph CreateFrameGraph(float deltaTime)
    {
        var graph = new JobGraph();
        graph.AddPhase(FastSpringBonePipeline.PullPhase);
        graph.AddPhase(FastSpringBonePipeline.UpdatePhase, FastSpringBonePipeline.PullPhase);
        graph.AddPhase(FastSpringBonePipeline.PushPhase, FastSpringBonePipeline.UpdatePhase);

        var pull = graph.AddParallelFor(
            FastSpringBonePipeline.PullTransformsStep,
            FastSpringBonePipeline.PullPhase,
            _transformRefs.Length,
            PullTransform);

        var flip = graph.AddStep(
            FastSpringBonePipeline.FlipTailsStep,
            FastSpringBonePipeline.UpdatePhase,
            FlipTails,
            pull);

        var update = graph.AddParallelFor(
            FastSpringBonePipeline.UpdateSpringsStep,
            FastSpringBonePipeline.UpdatePhase,
            _springSimulators.Length,
            index => UpdateSpring(index, deltaTime),
            flip);

        graph.AddParallelFor(
            FastSpringBonePipeline.PushTransformsStep,
            FastSpringBonePipeline.PushPhase,
            _transformRefs.Length,
            PushTransform,
            update);

        return graph;
    }

    /// <summary>Runs one frame of the Pull → Flip → Update → Push pipeline and returns the job report.</summary>
    public JobRunReport RunFrame(float deltaTime) => CreateFrameGraph(deltaTime).Run();

    /// <summary>PullTransformJob: copy every flattened transform's world state.</summary>
    private void PullTransform(int index)
    {
        var (modelIndex, nodeIndex) = _transformRefs[index];
        var skeleton = _models[modelIndex].Skeleton;
        _transformPositions[index] = skeleton.GetWorldPosition(nodeIndex);
        _transformRotations[index] = skeleton.GetWorldRotation(nodeIndex);
    }

    /// <summary>FlipBuffer: prev ← current, current ← next, next ← old prev.</summary>
    private void FlipTails() => (_prevTails, _currentTails, _nextTails) = (_currentTails, _nextTails, _prevTails);

    /// <summary>One iteration of UpdateFastSpringBoneJob: solve one spring and publish its tails as "next".</summary>
    private void UpdateSpring(int springIndex, float deltaTime)
    {
        var simulator = _springSimulators[springIndex];
        simulator.Step(deltaTime);

        var span = _springs[springIndex].LogicSpan;
        for (var j = 0; j < span.Count; j++)
        {
            _nextTails[span.Start + j] = simulator.GetCurrentTailWorld(0, j);
        }
    }

    /// <summary>
    /// PushTransformJob. The clean-room solver already wrote every localRotation back to the skeleton,
    /// so this pass re-reads the committed world rotations (and positions) into the flattened mirror.
    /// </summary>
    private void PushTransform(int index)
    {
        var (modelIndex, nodeIndex) = _transformRefs[index];
        var skeleton = _models[modelIndex].Skeleton;
        _transformRotations[index] = skeleton.GetWorldRotation(nodeIndex);
        _transformPositions[index] = skeleton.GetWorldPosition(nodeIndex);
    }

    /// <summary>
    /// MakeFlattenTransformList: joint transforms, their parents, collider transforms and the center,
    /// de-duplicated. Deterministic insertion order (see the class remarks).
    /// </summary>
    private static int[] BuildTransformList(FastSpringBoneModel model)
    {
        var seen = new HashSet<int>();
        var list = new List<int>();

        void Add(int node)
        {
            if (node < 0)
            {
                return;
            }

            if (seen.Add(node))
            {
                list.Add(node);
            }
        }

        foreach (var chain in model.Chains)
        {
            foreach (var node in chain.Nodes)
            {
                Add(node);
                Add(model.Skeleton.Node(node).ParentIndex);
            }

            foreach (var collider in chain.Colliders)
            {
                Add(collider.NodeIndex);
            }
        }

        Add(model.CenterNodeIndex);
        return list.ToArray();
    }
}

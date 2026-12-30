using FuFuVrm;

namespace FuFuVrm.SpringBone;

/// <summary>Kind of a scheduled step.</summary>
public enum JobStepKind
{
    /// <summary>One invocation (the clean-room analogue of <c>IJob</c> / <c>IJobParallelForTransform</c> with no index).</summary>
    Single = 0,

    /// <summary>An index-parallel loop (the clean-room analogue of <c>IJobParallelFor</c>).</summary>
    ParallelFor = 1,
}

/// <summary>
/// One registered step. Returned by <see cref="JobGraph.AddStep"/> / <see cref="JobGraph.AddParallelFor"/>
/// and used as the dependency handle of later steps.
/// </summary>
public sealed class JobStep
{
    private readonly Action<int> _body;
    private readonly List<JobStep> _dependsOn = new();

    internal JobStep(string name, string phase, JobStepKind kind, int indexCount, int innerLoopBatchCount, Action<int> body)
    {
        Name = name;
        Phase = phase;
        Kind = kind;
        IndexCount = indexCount;
        InnerLoopBatchCount = innerLoopBatchCount;
        _body = body;
    }

    public string Name { get; }

    /// <summary>Name of the phase this step belongs to.</summary>
    public string Phase { get; }

    public JobStepKind Kind { get; }

    /// <summary>Number of indices visited (a single step always has 1).</summary>
    public int IndexCount { get; }

    /// <summary>
    /// Indices per inner-loop batch. Mirrors the <c>innerloopBatchCount</c> argument Unity's
    /// <c>IJobParallelForExtensions.Schedule</c> takes (UniVRM schedules its jobs with batch size 1).
    /// </summary>
    public int InnerLoopBatchCount { get; }

    /// <summary>Explicit step dependencies declared at registration time.</summary>
    public IReadOnlyList<JobStep> DependsOn => _dependsOn;

    /// <summary>Position in the owning graph's registration order (the tie-break for the deterministic run order).</summary>
    internal int RegistrationIndex { get; set; } = -1;

    internal void AddDependency(JobStep step) => _dependsOn.Add(step);

    internal void Invoke(int index) => _body(index);
}

/// <summary>A named group of steps. All steps of a phase run before any step of every phase that depends on it.</summary>
public sealed class JobPhase
{
    internal JobPhase(string name, string[] dependsOnPhases, int registrationIndex)
    {
        Name = name;
        DependsOnPhases = dependsOnPhases;
        RegistrationIndex = registrationIndex;
    }

    public string Name { get; }

    public IReadOnlyList<string> DependsOnPhases { get; }

    /// <summary>Order in which the phase was registered (tie-break for the deterministic phase order).</summary>
    public int RegistrationIndex { get; }
}

/// <summary>What happened to one step during a run.</summary>
public sealed record JobStepResult(
    int Ordinal,
    string Name,
    string Phase,
    JobStepKind Kind,
    int IndexCount,
    int InnerLoopBatchCount,
    int BatchCount,
    int Executions,
    int MaxIndexExecutions,
    int DistinctIndices,
    int FirstIndex,
    int LastIndex,
    bool ExactlyOnce);

/// <summary>The result of one <see cref="JobGraph.Run"/>: the steps in execution order with their counters.</summary>
public sealed class JobRunReport
{
    internal JobRunReport(IReadOnlyList<JobStepResult> steps) => Steps = steps;

    /// <summary>Steps in the order they actually executed.</summary>
    public IReadOnlyList<JobStepResult> Steps { get; }

    public int StepCount => Steps.Count;

    /// <summary>Sum of every body invocation of every step.</summary>
    public int TotalExecutions
    {
        get
        {
            var total = 0;
            foreach (var step in Steps)
            {
                total += step.Executions;
            }

            return total;
        }
    }

    /// <summary>Step names in execution order.</summary>
    public IReadOnlyList<string> StepOrder => Steps.Select(static s => s.Name).ToArray();

    /// <summary>Distinct phases in the order they were first entered.</summary>
    public IReadOnlyList<string> PhaseSequence
    {
        get
        {
            var sequence = new List<string>();
            foreach (var step in Steps)
            {
                if (sequence.Count == 0 || !string.Equals(sequence[^1], step.Phase, StringComparison.Ordinal))
                {
                    sequence.Add(step.Phase);
                }
            }

            return sequence;
        }
    }

    /// <summary>Result of a step by name, or <c>null</c> when the step never ran.</summary>
    public JobStepResult? Find(string stepName) =>
        Steps.FirstOrDefault(s => string.Equals(s.Name, stepName, StringComparison.Ordinal));

    public int ExecutionsOf(string stepName) =>
        Find(stepName)?.Executions
        ?? throw new ArgumentException($"No step named '{stepName}' executed in this run.", nameof(stepName));
}

/// <summary>
/// Deterministic single-threaded job scheduler (the clean-room stand-in for Unity's JobHandle graph).
///
/// What it reproduces from the observed behaviour of UniVRM's Burst job scheduling:
///   · a run is an ordered list of steps; a step is either a single body or an index-parallel loop;
///   · phases carry the coarse ordering (a phase's steps all run before the steps of any phase that
///     depends on it — the analogue of passing a JobHandle from one Schedule call as the next one's dependency);
///   · individual steps may additionally depend on other steps;
///   · parallel-for steps visit every index in [0, IndexCount) exactly once. Real Unity may run them in
///     any order on any worker; this simulator fixes the observable order to ascending index and in
///     addition partitions them into inner-loop batches so the batching arithmetic can be checked.
///
/// What it does not reproduce: threads, JobHandle completion/CombineDependencies timing, Burst codegen,
/// safety-system checks. A body that throws propagates out of <see cref="Run"/>.
/// </summary>
public sealed class JobGraph
{
    private readonly List<JobPhase> _phases = new();
    private readonly Dictionary<string, JobPhase> _phaseByName = new(StringComparer.Ordinal);
    private readonly List<JobStep> _steps = new();
    private readonly Dictionary<string, JobStep> _stepByName = new(StringComparer.Ordinal);

    public IReadOnlyList<JobPhase> Phases => _phases;

    public IReadOnlyList<JobStep> Steps => _steps;

    /// <summary>
    /// Registers a phase. <paramref name="dependsOnPhases"/> must name phases that are already registered;
    /// every step of a dependency phase is then guaranteed to run before every step of this phase.
    /// </summary>
    public JobPhase AddPhase(string name, params string[] dependsOnPhases)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("Phase name must be non-empty.", nameof(name));
        }

        if (_phaseByName.ContainsKey(name))
        {
            throw new ArgumentException($"Phase '{name}' is already registered.", nameof(name));
        }

        var dependencies = dependsOnPhases ?? Array.Empty<string>();
        foreach (var dependency in dependencies)
        {
            if (!_phaseByName.ContainsKey(dependency))
            {
                throw new ArgumentException(
                    $"Phase '{name}' depends on '{dependency}', which is not registered (yet).",
                    nameof(dependsOnPhases));
            }
        }

        var phase = new JobPhase(name, dependencies, _phases.Count);
        _phases.Add(phase);
        _phaseByName.Add(name, phase);
        return phase;
    }

    /// <summary>Registers a single-shot step in <paramref name="phase"/>.</summary>
    public JobStep AddStep(string name, string phase, Action body, params JobStep[] dependsOn)
    {
        ArgumentNullException.ThrowIfNull(body);
        return AddStepCore(name, phase, JobStepKind.Single, 1, 1, _ => body(), dependsOn);
    }

    /// <summary>Registers an index-parallel step (one index per inner-loop batch).</summary>
    public JobStep AddParallelFor(string name, string phase, int indexCount, Action<int> body, params JobStep[] dependsOn) =>
        AddParallelFor(name, phase, indexCount, 1, body, dependsOn);

    /// <summary>Registers an index-parallel step with an explicit inner-loop batch size.</summary>
    public JobStep AddParallelFor(
        string name,
        string phase,
        int indexCount,
        int innerLoopBatchCount,
        Action<int> body,
        params JobStep[] dependsOn)
    {
        ArgumentNullException.ThrowIfNull(body);
        if (innerLoopBatchCount < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(innerLoopBatchCount), innerLoopBatchCount, "Batch size must be >= 1.");
        }

        return AddStepCore(name, phase, JobStepKind.ParallelFor, indexCount, innerLoopBatchCount, body, dependsOn);
    }

    /// <summary>
    /// Runs the graph once and returns the report. The graph is reusable: every <see cref="Run"/> recomputes
    /// the order and re-executes every body with fresh counters.
    /// </summary>
    public JobRunReport Run()
    {
        var order = ResolveExecutionOrder();
        var results = new List<JobStepResult>(order.Count);
        for (var ordinal = 0; ordinal < order.Count; ordinal++)
        {
            results.Add(ExecuteStep(_steps[order[ordinal]], ordinal));
        }

        return new JobRunReport(results);
    }

    private JobStep AddStepCore(
        string name,
        string phase,
        JobStepKind kind,
        int indexCount,
        int innerLoopBatchCount,
        Action<int> body,
        JobStep[]? dependsOn)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("Step name must be non-empty.", nameof(name));
        }

        if (!_phaseByName.ContainsKey(phase))
        {
            throw new ArgumentException($"Unknown phase '{phase}'. Register it with AddPhase first.", nameof(phase));
        }

        if (_stepByName.ContainsKey(name))
        {
            throw new ArgumentException($"Step '{name}' is already registered.", nameof(name));
        }

        if (indexCount < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(indexCount), indexCount, "Index count must be >= 0.");
        }

        var step = new JobStep(name, phase, kind, indexCount, innerLoopBatchCount, body);
        if (dependsOn is not null)
        {
            foreach (var dependency in dependsOn)
            {
                ArgumentNullException.ThrowIfNull(dependency, nameof(dependsOn));
                if (!_stepByName.TryGetValue(dependency.Name, out var registered) || !ReferenceEquals(registered, dependency))
                {
                    throw new ArgumentException(
                        $"Step '{name}' depends on '{dependency.Name}', which is not registered in this graph (yet).",
                        nameof(dependsOn));
                }

                step.AddDependency(dependency);
            }
        }

        step.RegistrationIndex = _steps.Count;
        _steps.Add(step);
        _stepByName.Add(name, step);
        return step;
    }

    private static JobStepResult ExecuteStep(JobStep step, int ordinal)
    {
        var indexCount = step.Kind == JobStepKind.Single ? 1 : step.IndexCount;
        var perIndex = new int[indexCount];
        var executions = 0;

        if (step.Kind == JobStepKind.Single)
        {
            step.Invoke(0);
            perIndex[0] = 1;
            executions = 1;
        }
        else
        {
            // Single-threaded simulation of IJobParallelFor: indices batched by the inner-loop batch size,
            // batches and indices both visited in ascending order (deterministic).
            var batchSize = step.InnerLoopBatchCount;
            for (var start = 0; start < indexCount; start += batchSize)
            {
                var end = Math.Min(indexCount, start + batchSize);
                for (var index = start; index < end; index++)
                {
                    step.Invoke(index);
                    perIndex[index]++;
                    executions++;
                }
            }
        }

        var maxIndexExecutions = 0;
        var distinct = 0;
        var first = -1;
        var last = -1;
        for (var i = 0; i < perIndex.Length; i++)
        {
            var count = perIndex[i];
            if (count > maxIndexExecutions)
            {
                maxIndexExecutions = count;
            }

            if (count > 0)
            {
                distinct++;
                if (first < 0)
                {
                    first = i;
                }

                last = i;
            }
        }

        var batchCount = step.Kind == JobStepKind.Single
            ? 1
            : indexCount == 0
                ? 0
                : (indexCount + step.InnerLoopBatchCount - 1) / step.InnerLoopBatchCount;

        return new JobStepResult(
            Ordinal: ordinal,
            Name: step.Name,
            Phase: step.Phase,
            Kind: step.Kind,
            IndexCount: indexCount,
            InnerLoopBatchCount: step.InnerLoopBatchCount,
            BatchCount: batchCount,
            Executions: executions,
            MaxIndexExecutions: maxIndexExecutions,
            DistinctIndices: distinct,
            FirstIndex: first,
            LastIndex: last,
            ExactlyOnce: executions == indexCount && maxIndexExecutions <= 1);
    }

    private List<int> ResolveExecutionOrder()
    {
        var phaseRanks = ResolvePhaseRanks();

        // Candidate priority: phase rank first, then registration order (stable and deterministic).
        var candidates = Enumerable.Range(0, _steps.Count)
            .OrderBy(i => phaseRanks[_phaseByName[_steps[i].Phase].RegistrationIndex])
            .ThenBy(static i => i)
            .ToArray();

        var prerequisites = BuildPrerequisites();

        var done = new bool[_steps.Count];
        var order = new List<int>(_steps.Count);
        for (var slot = 0; slot < _steps.Count; slot++)
        {
            var picked = -1;
            foreach (var candidate in candidates)
            {
                if (done[candidate])
                {
                    continue;
                }

                var ready = true;
                foreach (var prerequisite in prerequisites[candidate])
                {
                    if (!done[prerequisite])
                    {
                        ready = false;
                        break;
                    }
                }

                if (ready)
                {
                    picked = candidate;
                    break;
                }
            }

            if (picked < 0)
            {
                var stuck = Enumerable.Range(0, _steps.Count).Where(i => !done[i]).Select(i => _steps[i].Name);
                throw new InvalidOperationException(
                    $"JobGraph dependencies contain a cycle among: {string.Join(", ", stuck)}.");
            }

            done[picked] = true;
            order.Add(picked);
        }

        return order;
    }

    /// <summary>Rank of every phase in the (deterministic) phase order: dependencies first, then registration order.</summary>
    private int[] ResolvePhaseRanks()
    {
        var count = _phases.Count;
        var ranks = new int[count];
        Array.Fill(ranks, -1);
        var done = new bool[count];

        for (var slot = 0; slot < count; slot++)
        {
            var picked = -1;
            for (var i = 0; i < count; i++)
            {
                if (done[i])
                {
                    continue;
                }

                var ready = true;
                foreach (var dependency in _phases[i].DependsOnPhases)
                {
                    if (!done[_phaseByName[dependency].RegistrationIndex])
                    {
                        ready = false;
                        break;
                    }
                }

                if (ready)
                {
                    picked = i;
                    break;
                }
            }

            if (picked < 0)
            {
                throw new InvalidOperationException("JobGraph phase dependencies contain a cycle.");
            }

            done[picked] = true;
            ranks[picked] = slot;
        }

        return ranks;
    }

    /// <summary>Prerequisite step indices per step: explicit dependencies plus every (transitive) phase dependency.</summary>
    private List<int>[] BuildPrerequisites()
    {
        var prerequisites = new List<int>[_steps.Count];
        for (var i = 0; i < prerequisites.Length; i++)
        {
            prerequisites[i] = new List<int>();
        }

        for (var i = 0; i < _steps.Count; i++)
        {
            foreach (var dependency in _steps[i].DependsOn)
            {
                prerequisites[i].Add(dependency.RegistrationIndex);
            }
        }

        // Transitive closure of the phase dependency relation.
        var phaseCount = _phases.Count;
        var reaches = new bool[phaseCount, phaseCount];
        for (var i = 0; i < phaseCount; i++)
        {
            foreach (var dependency in _phases[i].DependsOnPhases)
            {
                reaches[i, _phaseByName[dependency].RegistrationIndex] = true;
            }
        }

        for (var k = 0; k < phaseCount; k++)
        {
            for (var i = 0; i < phaseCount; i++)
            {
                if (!reaches[i, k])
                {
                    continue;
                }

                for (var j = 0; j < phaseCount; j++)
                {
                    if (reaches[k, j])
                    {
                        reaches[i, j] = true;
                    }
                }
            }
        }

        var stepsByPhase = new List<int>[phaseCount];
        for (var p = 0; p < phaseCount; p++)
        {
            stepsByPhase[p] = new List<int>();
        }

        for (var i = 0; i < _steps.Count; i++)
        {
            stepsByPhase[_phaseByName[_steps[i].Phase].RegistrationIndex].Add(i);
        }

        for (var phase = 0; phase < phaseCount; phase++)
        {
            for (var dependency = 0; dependency < phaseCount; dependency++)
            {
                if (!reaches[phase, dependency])
                {
                    continue;
                }

                foreach (var step in stepsByPhase[phase])
                {
                    foreach (var prerequisite in stepsByPhase[dependency])
                    {
                        prerequisites[step].Add(prerequisite);
                    }
                }
            }
        }

        return prerequisites;
    }
}

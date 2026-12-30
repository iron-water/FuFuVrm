using System.Numerics;

using FuFuVrm;
using FuFuVrm.Animator;
using FuFuVrm.Cli;
using FuFuVrm.Export;
using FuFuVrm.FirstPerson;
using FuFuVrm.Humanoid;
using FuFuVrm.MeshData;
using FuFuVrm.MToon;
using FuFuVrm.Spec;
using FuFuVrm.SpringBone;
using FuFuVrm.Textures;
using FuFuVrm.Vrma;
using VrmExpression = FuFuVrm.Spec.VrmExpression;

namespace FuFuVrm.Tests.Spec;

/// <summary>Tests for the third clean-room slice: deterministic job scheduling + FastSpringBone batching + MToon10 render semantics.</summary>
internal static class JobsRenderingTests
{
    private const float Eps = 1e-4f;

    public static void RunAll(Action<string, Action> run)
    {
        run("JR-01 JobGraph: phase dependencies + registration order + cycle rejection", Test_JobGraphOrder);
        run("JR-02 JobGraph: parallel-for index order / exactly-once / batch count / zero index", Test_ParallelForSemantics);
        run("JR-03 FastSpringBone batch: merged counts + span offsets across two models", Test_BatchMergeCounts);
        run("JR-04 FastSpringBone frame: Pull → Flip → Update → Push order and execution counts", Test_FramePipeline);
        run("JR-05 FastSpringBone batch: tail flip mirror + equals a single simulator", Test_TailMirrorAndEquivalence);
        run("JR-06 MToon: outline width conversion (world / screen / VRM0 migration / none)", Test_OutlineWidthConversion);
        run("JR-07 MToon: alphaMode → renderQueue / ZWrite / keywords", Test_AlphaModeRenderQueue);
        run("JR-08 MToon: outline pass descriptor (opaque vs transparent bucket)", Test_OutlinePassDescriptor);
    }

    // ---------- helpers ----------

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new Exception(message);
        }
    }

    private static void Near(float actual, float expected, string what, float eps = Eps) =>
        Check(MathF.Abs(actual - expected) <= eps, $"{what}: expected {expected}, got {actual}");

    private static void NearVec(Vector3 actual, Vector3 expected, string what, float eps = Eps) =>
        Check(Vector3.Distance(actual, expected) <= eps, $"{what}: expected {expected}, got {actual}");

    private static void SequenceEqual(IReadOnlyList<string> actual, string[] expected, string what) =>
        Check(actual.Count == expected.Length && actual.SequenceEqual(expected),
            $"{what}: expected [{string.Join(", ", expected)}], got [{string.Join(", ", actual)}]");

    private static void Throws<TException>(Action body, string what)
        where TException : Exception
    {
        try
        {
            body();
        }
        catch (TException)
        {
            return;
        }
        catch (Exception ex)
        {
            throw new Exception($"{what}: expected {typeof(TException).Name}, got {ex.GetType().Name}: {ex.Message}");
        }

        throw new Exception($"{what}: expected {typeof(TException).Name}, nothing was thrown");
    }

    // ---------- skeletons ----------

    /** root(0) -> head(1) -> tail(2, at (1,0,0)) */
    private static Skeleton SingleChainSkeleton() => new(new[]
    {
        new SkeletonNode(),
        new SkeletonNode { ParentIndex = 0 },
        new SkeletonNode { ParentIndex = 1, LocalPosition = new Vector3(1, 0, 0) },
    });

    /** root(0) -> {1 -> 2 (0,1,0)} and {3 (0.2,0,0) -> 4 (1,0,0)} : two independent chains */
    private static Skeleton TwoChainSkeleton() => new(new[]
    {
        new SkeletonNode(),
        new SkeletonNode { ParentIndex = 0 },
        new SkeletonNode { ParentIndex = 1, LocalPosition = new Vector3(0, 1, 0) },
        new SkeletonNode { ParentIndex = 0, LocalPosition = new Vector3(0.2f, 0f, 0f) },
        new SkeletonNode { ParentIndex = 3, LocalPosition = new Vector3(1, 0, 0) },
    });

    private static SpringChain[] TwoChains() => new[]
    {
        new SpringChain
        {
            Nodes = new[] { 1, 2 },
            Joints = new[]
            {
                new SpringJointSettings
                {
                    GravityPower = 1f, GravityDir = -Vector3.UnitY, DragForce = 0.1f, StiffnessForce = 0.5f, Radius = 0.02f,
                },
            },
        },
        new SpringChain
        {
            Nodes = new[] { 3, 4 },
            Joints = new[]
            {
                new SpringJointSettings
                {
                    GravityPower = 0.5f,
                    GravityDir = Vector3.Normalize(new Vector3(0.2f, -1f, 0f)),
                    DragForce = 0.3f,
                    StiffnessForce = 1f,
                },
            },
        },
    };

    // ---------- JR-01 ----------

    private static void Test_JobGraphOrder()
    {
        var log = new List<string>();
        var graph = new JobGraph();
        graph.AddPhase("load");
        graph.AddPhase("solve", "load");
        graph.AddPhase("commit", "solve");

        // Registered FIRST, but its phase depends on "solve" ⇒ it has to run last.
        graph.AddStep("Commit", "commit", () => log.Add("Commit"));
        graph.AddParallelFor("Update", "solve", 3, i => log.Add($"Update[{i}]"));
        graph.AddParallelFor("Load", "load", 2, i => log.Add($"Load[{i}]"));

        var report = graph.Run();

        SequenceEqual(report.StepOrder, new[] { "Load", "Update", "Commit" }, "execution order");
        SequenceEqual(report.PhaseSequence, new[] { "load", "solve", "commit" }, "phase sequence");
        Check(log.SequenceEqual(new[] { "Load[0]", "Load[1]", "Update[0]", "Update[1]", "Update[2]", "Commit" }),
            $"body order: [{string.Join(", ", log)}]");
        Check(report.TotalExecutions == 6, $"total executions: {report.TotalExecutions}");
        Check(report.ExecutionsOf("Update") == 3, "Update executions");

        var update = report.Find("Update")!;
        Check(update.Kind == JobStepKind.ParallelFor, "Update is a parallel-for step");
        Check(update.ExactlyOnce && update.MaxIndexExecutions == 1, "every Update index ran exactly once");
        Check(update.FirstIndex == 0 && update.LastIndex == 2 && update.DistinctIndices == 3, "Update index coverage");
        Check(update.BatchCount == 3, $"Update batch count for batch size 1: {update.BatchCount}");
        Check(update.Ordinal == 1, $"Update is the second step (ordinal {update.Ordinal})");

        var commit = report.Find("Commit")!;
        Check(commit.Kind == JobStepKind.Single && commit.Executions == 1 && commit.Ordinal == 2, "Commit ran once, last");

        // Determinism: the same graph run again reproduces the order and the counters, and re-executes the bodies.
        var second = graph.Run();
        SequenceEqual(second.StepOrder, report.StepOrder.ToArray(), "second run order");
        Check(second.TotalExecutions == report.TotalExecutions, "second run total");
        Check(log.Count == 12, $"bodies ran again: {log.Count}");

        // Registration guards.
        var guarded = new JobGraph();
        guarded.AddPhase("p");
        guarded.AddStep("S", "p", () => { });
        Throws<ArgumentException>(() => guarded.AddStep("S", "p", () => { }), "duplicate step name");
        Throws<ArgumentException>(() => guarded.AddStep("T", "nope", () => { }), "unknown phase");
        Throws<ArgumentException>(() => guarded.AddPhase("p"), "duplicate phase name");
        Throws<ArgumentException>(() => guarded.AddPhase("late", "missing"), "unknown phase dependency");

        // A step dependency that points backwards across a phase dependency is a cycle: rejected at Run.
        var cyclic = new JobGraph();
        cyclic.AddPhase("p");
        cyclic.AddPhase("q", "p");
        var qStep = cyclic.AddStep("Q", "q", () => { });
        cyclic.AddStep("P", "p", () => { }, qStep);
        Throws<InvalidOperationException>(() => cyclic.Run(), "phase dependency vs step dependency cycle");
    }

    // ---------- JR-02 ----------

    private static void Test_ParallelForSemantics()
    {
        var visited = new List<int>();
        var graph = new JobGraph();
        graph.AddPhase("p");
        var work = graph.AddParallelFor("Work", "p", 5, 2, i => visited.Add(i));
        graph.AddParallelFor("Nothing", "p", 0, _ => throw new Exception("a zero-index parallel-for must not invoke its body"));
        graph.AddStep("Once", "p", () => visited.Add(-1));

        var report = graph.Run();

        Check(work.Kind == JobStepKind.ParallelFor && work.InnerLoopBatchCount == 2, "Work step shape");
        Check(visited.SequenceEqual(new[] { 0, 1, 2, 3, 4, -1 }),
            $"indices ascending, then the single step: [{string.Join(", ", visited)}]");

        var workResult = report.Find("Work")!;
        Check(workResult.Executions == 5 && workResult.ExactlyOnce, "Work: 5 executions, each index once");
        Check(workResult.MaxIndexExecutions == 1 && workResult.DistinctIndices == 5, "Work: per-index counts");
        Check(workResult.BatchCount == 3, $"Work: 5 indices / batch size 2 → 3 batches, got {workResult.BatchCount}");
        Check(workResult.FirstIndex == 0 && workResult.LastIndex == 4, "Work: first/last index");

        var emptyResult = report.Find("Nothing")!;
        Check(emptyResult.Executions == 0 && emptyResult.BatchCount == 0, "zero-index step runs nothing");
        Check(emptyResult.IndexCount == 0 && emptyResult.FirstIndex == -1 && emptyResult.LastIndex == -1, "zero-index step has no indices");
        Check(emptyResult.ExactlyOnce, "zero-index step is vacuously exactly-once");

        var singleResult = report.Find("Once")!;
        Check(singleResult.Kind == JobStepKind.Single && singleResult.Executions == 1 && singleResult.IndexCount == 1, "single step counters");

        Throws<ArgumentOutOfRangeException>(() => graph.AddParallelFor("BadBatch", "p", 2, 0, _ => { }), "batch size 0 rejected");
        Throws<ArgumentOutOfRangeException>(() => graph.AddParallelFor("BadCount", "p", -1, _ => { }), "negative index count rejected");
    }

    // ---------- JR-03 ----------

    private static Skeleton ModelASkeleton() => new(new[]
    {
        new SkeletonNode(),                                                              // 0 root
        new SkeletonNode { ParentIndex = 0 },                                            // 1 hips
        new SkeletonNode { ParentIndex = 1 },                                            // 2 spring root
        new SkeletonNode { ParentIndex = 2, LocalPosition = new Vector3(0, 1, 0) },      // 3
        new SkeletonNode { ParentIndex = 3, LocalPosition = new Vector3(0, 1, 0) },      // 4
        new SkeletonNode { ParentIndex = 0, LocalPosition = new Vector3(0.5f, 0.5f, 0) }, // 5 collider
    });

    private static Skeleton ModelBSkeleton() => new(new[]
    {
        new SkeletonNode(),                                                          // 0 root
        new SkeletonNode { ParentIndex = 0 },                                        // 1 spring root
        new SkeletonNode { ParentIndex = 1, LocalPosition = new Vector3(0, 1, 0) },  // 2 tail
        new SkeletonNode { ParentIndex = 0 },                                        // 3 collider
    });

    private static void Test_BatchMergeCounts()
    {
        var chainA1 = new SpringChain
        {
            Nodes = new[] { 2, 3, 4 },
            Joints = new[] { new SpringJointSettings(), new SpringJointSettings() },
        };
        chainA1.Colliders.Add(new SpringCollider { NodeIndex = 5, Kind = SpringColliderKind.Sphere, Radius = 0.2f });

        var chainA2 = new SpringChain
        {
            Nodes = new[] { 3, 4 },
            Joints = new[] { new SpringJointSettings() },
        };
        // Same collider node as chainA1: it must be de-duplicated in the flattened transform list.
        chainA2.Colliders.Add(new SpringCollider { NodeIndex = 5, Kind = SpringColliderKind.Sphere, Radius = 0.2f });

        var chainB = new SpringChain
        {
            Nodes = new[] { 1, 2 },
            Joints = new[] { new SpringJointSettings() },
        };
        chainB.Colliders.Add(new SpringCollider { NodeIndex = 3, Kind = SpringColliderKind.Sphere, Radius = 0.3f });

        var batch = FastSpringBoneBatch.Create(new[]
        {
            new FastSpringBoneModel { Name = "avatarA", Skeleton = ModelASkeleton(), Chains = new[] { chainA1, chainA2 } },
            new FastSpringBoneModel { Name = "avatarB", Skeleton = ModelBSkeleton(), Chains = new[] { chainB } },
        });

        Check(batch.ModelCount == 2, $"models: {batch.ModelCount}");
        Check(batch.SpringCount == 3, $"springs = 2 + 1: {batch.SpringCount}");
        Check(batch.LogicCount == 4, $"joints = 2 + 1 + 1: {batch.LogicCount}");
        Check(batch.ColliderCount == 3, $"colliders = 1 + 1 + 1: {batch.ColliderCount}");
        Check(batch.TransformCount == 9, $"distinct transforms = 5 + 4: {batch.TransformCount}");

        // Model offsets chain: the second model starts where the first one ends.
        Check(batch.ModelTransformOffset(0) == 0 && batch.ModelTransformCount(0) == 5, "model A transform range");
        Check(batch.ModelTransformOffset(1) == 5 && batch.ModelTransformCount(1) == 4, "model B transform range");
        Check(batch.ModelTransformOffset(1) == batch.ModelTransformOffset(0) + batch.ModelTransformCount(0), "offsets are cumulative");

        // De-duplication: 6 node references (3,4 and collider 5 twice) collapse into 5 distinct transforms.
        Check(batch.ModelNodeIndex(0, 0) == 2 && batch.ModelNodeIndex(0, 1) == 1 && batch.ModelNodeIndex(0, 2) == 3, "model A transform order (joints then parents)");
        Check(batch.ModelNodeIndex(0, 3) == 4 && batch.ModelNodeIndex(0, 4) == 5, "model A transform order (tail then collider)");
        Check(batch.ModelNodeIndex(1, 0) == 1 && batch.ModelNodeIndex(1, 1) == 0 && batch.ModelNodeIndex(1, 2) == 2, "model B transform order");

        // Spans: contiguous and cumulative, exactly like BlittableSpan.
        var spring0 = batch.Spring(0);
        var spring1 = batch.Spring(1);
        var spring2 = batch.Spring(2);

        Check(spring0.ModelIndex == 0 && spring0.ChainIndex == 0 && spring0.GlobalSpringIndex == 0, "spring 0 identity");
        Check(spring1.ModelIndex == 0 && spring1.ChainIndex == 1 && spring1.GlobalSpringIndex == 1, "spring 1 identity");
        Check(spring2.ModelIndex == 1 && spring2.ChainIndex == 0 && spring2.GlobalSpringIndex == 2, "spring 2 identity");

        Check(spring0.LogicSpan == new SpringBatchSpan(0, 2), $"spring 0 logic span: {spring0.LogicSpan}");
        Check(spring1.LogicSpan == new SpringBatchSpan(2, 1), $"spring 1 logic span: {spring1.LogicSpan}");
        Check(spring2.LogicSpan == new SpringBatchSpan(3, 1), $"spring 2 logic span: {spring2.LogicSpan}");
        Check(spring0.ColliderSpan == new SpringBatchSpan(0, 1), $"spring 0 collider span: {spring0.ColliderSpan}");
        Check(spring1.ColliderSpan == new SpringBatchSpan(1, 1), $"spring 1 collider span: {spring1.ColliderSpan}");
        Check(spring2.ColliderSpan == new SpringBatchSpan(2, 1), $"spring 2 collider span: {spring2.ColliderSpan}");

        Check(spring0.LogicSpan.End == spring1.LogicSpan.Start && spring1.LogicSpan.End == spring2.LogicSpan.Start, "logic spans are contiguous");
        Check(spring2.LogicSpan.End == batch.LogicCount, "logic spans cover the whole joint array");
        Check(spring0.ColliderSpan.End == spring1.ColliderSpan.Start && spring2.ColliderSpan.End == batch.ColliderCount, "collider spans cover the collider array");

        Check(spring0.TransformIndexOffset == 0 && spring1.TransformIndexOffset == 0 && spring2.TransformIndexOffset == 5, "per-spring transform index offsets");
        Check(spring0.CenterTransformIndex == -1 && spring2.CenterTransformIndex == -1, "no center node → -1");
        Check(batch.CombinedJointIndex(1, 0) == 2, "combined joint index");

        // Joint ("logic") data, model-local transform indices.
        var joint0 = batch.Joint(0);
        Check(joint0.SpringIndex == 0 && joint0.HeadTransformIndex == 0 && joint0.ParentTransformIndex == 1 && joint0.TailTransformIndex == 2, $"joint 0 indices: {joint0}");
        Near(joint0.Length, 1f, "joint 0 length");
        NearVec(joint0.BoneAxis, new Vector3(0, 1, 0), "joint 0 bone axis");

        var joint1 = batch.Joint(1);
        Check(joint1.SpringIndex == 0 && joint1.HeadTransformIndex == 2 && joint1.ParentTransformIndex == 0 && joint1.TailTransformIndex == 3, $"joint 1 indices: {joint1}");
        var joint2 = batch.Joint(2);
        Check(joint2.SpringIndex == 1 && joint2.HeadTransformIndex == 2 && joint2.TailTransformIndex == 3, $"joint 2 indices: {joint2}");

        var joint3 = batch.Joint(3);
        Check(joint3.SpringIndex == 2 && joint3.HeadTransformIndex == 0 && joint3.ParentTransformIndex == 1 && joint3.TailTransformIndex == 2, $"joint 3 indices: {joint3}");
        Near(joint3.Length, 1f, "joint 3 length");

        // transformIndexOffset: joint 3's head is model B's node 1 → combined slot 5.
        Check(batch.CombinedTransformIndex(2, joint3.HeadTransformIndex) == 5, "combined transform index = offset + local index");
        Check(batch.TransformRef(5) == (1, 1), $"combined transform 5 resolves to model 1 / node 1: {batch.TransformRef(5)}");
        Check(batch.TransformRef(0) == (0, 2), $"combined transform 0 resolves to model 0 / node 2: {batch.TransformRef(0)}");
    }

    // ---------- JR-04 ----------

    private static void Test_FramePipeline()
    {
        var skeleton = new Skeleton(new[]
        {
            new SkeletonNode(),
            new SkeletonNode { ParentIndex = 0 },
            new SkeletonNode { ParentIndex = 1, LocalPosition = new Vector3(0, 1, 0) },
            new SkeletonNode { ParentIndex = 0 },
            new SkeletonNode { ParentIndex = 3, LocalPosition = new Vector3(1, 0, 0) },
        });
        var chains = new[]
        {
            new SpringChain
            {
                Nodes = new[] { 1, 2 },
                Joints = new[] { new SpringJointSettings { GravityPower = 1f, GravityDir = -Vector3.UnitY } },
            },
            new SpringChain
            {
                Nodes = new[] { 3, 4 },
                Joints = new[] { new SpringJointSettings { GravityPower = 1f, GravityDir = -Vector3.UnitY } },
            },
        };

        var batch = FastSpringBoneBatch.Create(new[]
        {
            new FastSpringBoneModel { Name = "avatar", Skeleton = skeleton, Chains = chains },
        });

        Check(batch.TransformCount == 5, $"flattened transforms [1, 0, 2, 3, 4]: {batch.TransformCount}");
        Check(batch.SpringCount == 2 && batch.LogicCount == 2, "spring / logic counts");

        var report = batch.RunFrame(0.1f);

        SequenceEqual(report.StepOrder, new[] { "PullTransforms", "FlipTails", "UpdateSprings", "PushTransforms" }, "step order");
        SequenceEqual(report.PhaseSequence, new[] { "pull", "update", "push" }, "phase sequence");
        Check(report.ExecutionsOf("PullTransforms") == 5, "PullTransforms executions == transform count");
        Check(report.ExecutionsOf("FlipTails") == 1, "FlipTails runs once");
        Check(report.ExecutionsOf("UpdateSprings") == 2, "UpdateSprings executions == spring count");
        Check(report.ExecutionsOf("PushTransforms") == 5, "PushTransforms executions == transform count");
        Check(report.Steps.All(s => s.ExactlyOnce), "every step visits each of its indices exactly once");

        var update = report.Find("UpdateSprings")!;
        Check(update.Kind == JobStepKind.ParallelFor && update.BatchCount == 2, $"UpdateSprings scheduled per spring (batch size 1): {update.BatchCount}");
        var flip = report.Find("FlipTails")!;
        Check(flip.Kind == JobStepKind.Single && flip.Ordinal == 1 && update.Ordinal == 2, "FlipTails sits between Pull and Update");
        Check(report.Find("PushTransforms")!.Ordinal == 3, "PushTransforms is last");

        // Frame after frame the same description and the same counts come out.
        var second = batch.RunFrame(0.1f);
        SequenceEqual(second.StepOrder, report.StepOrder.ToArray(), "second frame order");
        Check(second.ExecutionsOf("PullTransforms") == 5 && second.ExecutionsOf("UpdateSprings") == 2, "second frame counts");

        // The pipeline description itself is exposed as data.
        SequenceEqual(FastSpringBonePipeline.Phases.ToArray(), new[] { "pull", "update", "push" }, "pipeline phases");
        SequenceEqual(FastSpringBonePipeline.Steps.ToArray(), new[] { "PullTransforms", "FlipTails", "UpdateSprings", "PushTransforms" }, "pipeline steps");
    }

    // ---------- JR-05 ----------

    private static void Test_TailMirrorAndEquivalence()
    {
        // --- part 1: the tail mirror uses the same triple-buffer rotation as FlipBuffer ---
        var chain = new SpringChain
        {
            Nodes = new[] { 1, 2 },
            Joints = new[] { new SpringJointSettings { GravityPower = 1f, GravityDir = -Vector3.UnitY, DragForce = 0f } },
        };
        var batch = FastSpringBoneBatch.Create(new[]
        {
            new FastSpringBoneModel { Name = "m", Skeleton = SingleChainSkeleton(), Chains = new[] { chain } },
        });

        var initial = new Vector3(1, 0, 0);
        NearVec(batch.NextTails[0], initial, "bind-time tail → next");
        NearVec(batch.CurrentTails[0], initial, "bind-time tail → current");
        NearVec(batch.PrevTails[0], initial, "bind-time tail → prev");

        var simulator = batch.Simulator(0);
        batch.RunFrame(0.1f);
        var t1 = simulator.GetCurrentTailWorld(0, 0);
        Check(t1.Y < -1e-3f, $"gravity moved the tail: {t1}");
        NearVec(batch.NextTails[0], t1, "next = tail produced by this update");
        NearVec(batch.CurrentTails[0], initial, "current still holds the bind-time tail after frame 1");
        NearVec(batch.PrevTails[0], initial, "prev still holds the bind-time tail after frame 1");

        batch.RunFrame(0.1f);
        NearVec(batch.PrevTails[0], initial, "prev after frame 2 = bind-time tail");
        NearVec(batch.CurrentTails[0], t1, "current after frame 2 = frame 1's tail (flip)");
        NearVec(batch.NextTails[0], simulator.GetCurrentTailWorld(0, 0), "next after frame 2 = solver's current tail");
        NearVec(batch.CurrentTails[0], simulator.GetPrevTailWorld(0, 0), "current == solver's prev tail");

        // --- part 2: one simulator per spring == one simulator holding every chain ---
        var reference = new SpringBoneSimulator(TwoChainSkeleton(), TwoChains());
        var batched = FastSpringBoneBatch.Create(new[]
        {
            new FastSpringBoneModel { Name = "two", Skeleton = TwoChainSkeleton(), Chains = TwoChains() },
        });

        for (var frame = 0; frame < 4; frame++)
        {
            reference.Step(0.1f);
            batched.RunFrame(0.1f);
        }

        for (var chainIndex = 0; chainIndex < 2; chainIndex++)
        {
            var spring = batched.Spring(chainIndex);
            Check(spring.LogicSpan.Count == 1, "both chains have one joint");
            var expected = reference.GetCurrentTailWorld(chainIndex, 0);
            var actual = batched.Simulator(chainIndex).GetCurrentTailWorld(0, 0);
            NearVec(actual, expected, $"chain {chainIndex}: per-spring batch == single simulator", 1e-6f);
            NearVec(batched.NextTails[spring.LogicSpan.Start], expected, $"chain {chainIndex}: mirrored tail == reference", 1e-6f);
        }
    }

    // ---------- JR-06 ----------

    private static void Test_OutlineWidthConversion()
    {
        const float fov = MathF.PI / 3f;

        // worldCoordinates: the factor is metres.
        var world = new MToonOutlineWidth(MToonOutlineWidthMode.WorldCoordinates, 0.01f);
        Check(world.HasOutline, "world outline is drawn");
        Near(world.WorldWidthMetres, 0.01f, "world width in metres");
        Check(world.ScreenWidthFactor == 0f && world.ScreenPixelWidth(1080f) == 0f, "world mode has no screen width");
        var expectedPixels = 0.01f / (2f * 2f * MathF.Tan(fov * 0.5f)) * 1080f;
        Near(world.WorldPixelWidth(2f, fov, 1080f), expectedPixels, "world width → pixels at 2 m", 1e-3f);
        Check(world.WorldPixelWidth(0f, fov, 1080f) == 0f, "invalid distance → 0 px");

        // screenCoordinates: factor is clip-space relative; 1.0 = half the viewport height.
        var screen = new MToonOutlineWidth(MToonOutlineWidthMode.ScreenCoordinates, 0.05f);
        Check(screen.HasOutline, "screen outline is drawn");
        Check(screen.WorldWidthMetres == 0f && screen.WorldPixelWidth(2f, fov, 1080f) == 0f, "screen mode has no world width");
        Near(screen.ScreenPixelWidth(1080f), 27f, "screen width → pixels at 1080p");
        Near(screen.ScreenPixelWidth(720f), 18f, "screen width → pixels at 720p");

        // none: nothing to draw, whatever the factor says.
        var none = new MToonOutlineWidth(MToonOutlineWidthMode.None, 0.02f);
        Check(!none.HasOutline, "none mode never draws an outline");
        Check(none.WorldWidthMetres == 0f && none.ScreenPixelWidth(1080f) == 0f, "none mode has no width");
        Check(!new MToonOutlineWidth(MToonOutlineWidthMode.WorldCoordinates, 0f).HasOutline, "zero factor draws nothing");

        // VRM 0.x → MToon10 width conversion (MToonMaterialMigrator.TryMigrate).
        Near(MToonOutlineWidth.FromVrm0(MToonOutlineWidthMode.WorldCoordinates, 5f).WorldWidthMetres, 0.05f, "0.x world width × 0.01");
        Near(MToonOutlineWidth.FromVrm0(MToonOutlineWidthMode.ScreenCoordinates, 5f).ScreenWidthFactor, 0.025f, "0.x screen width × 0.01 × 0.5");
        Check(!MToonOutlineWidth.FromVrm0(MToonOutlineWidthMode.None, 5f).HasOutline, "0.x none mode → no outline");

        // VRM 1.0 path: outlineWidthFactor is used verbatim.
        var state = MToonRenderSemantics.Resolve(
            "Skin",
            new MToonData
            {
                OutlineWidthMode = "worldCoordinates",
                OutlineWidthFactor = 0.01f,
                OutlineColorFactor = new Vector3(0.1f, 0.2f, 0.3f),
                OutlineLightingMixFactor = 0.25f,
            },
            "OPAQUE");
        Near(state.OutlineWidth.WorldWidthMetres, 0.01f, "VRM1 world factor verbatim");
        NearVec(state.OutlineColor, new Vector3(0.1f, 0.2f, 0.3f), "outline colour from data");
        Near(state.OutlineLightingMix, 0.25f, "outline lighting mix from data");
        Check(state.Keywords.Contains("_MTOON_OUTLINE_WORLD") && !state.Keywords.Contains("_MTOON_OUTLINE_SCREEN"), "world outline keyword");

        var screenState = MToonRenderSemantics.Resolve(
            "Face",
            new MToonData { OutlineWidthMode = "screenCoordinates", OutlineWidthFactor = 0.05f },
            "OPAQUE");
        Near(screenState.OutlineWidth.ScreenPixelWidth(1080f), 27f, "resolved screen width → pixels");
        Check(screenState.Keywords.Contains("_MTOON_OUTLINE_SCREEN"), "screen outline keyword");

        var noneState = MToonRenderSemantics.Resolve(
            "Body",
            new MToonData { OutlineWidthMode = "none", OutlineWidthFactor = 0.05f },
            "OPAQUE");
        Check(!noneState.HasOutline, "none mode → no outline");
        Check(!noneState.Keywords.Contains("_MTOON_OUTLINE_WORLD") && !noneState.Keywords.Contains("_MTOON_OUTLINE_SCREEN"), "none mode → no outline keyword");
        Check(!MToonOutlinePassDescriptor.Describe(new[] { noneState }).AnyPass, "none mode → no outline pass");

        var absentState = MToonRenderSemantics.Resolve("NoExtension", null, "OPAQUE");
        Check(!absentState.HasOutline, "missing extension → no outline");
        Check(absentState.Diagnostics.Count == 0, $"clean material has no diagnostics: [{string.Join("; ", absentState.Diagnostics)}]");

        var bogusMode = MToonRenderSemantics.Resolve("Bogus", new MToonData { OutlineWidthMode = "WorldCoordinates" }, "OPAQUE");
        Check(!bogusMode.HasOutline && bogusMode.Diagnostics.Count == 1, "unknown outlineWidthMode → none + diagnostic");
    }

    // ---------- JR-07 ----------

    private static void Test_AlphaModeRenderQueue()
    {
        // OPAQUE: queue 2000, the offset is discarded.
        var opaque = MToonRenderSemantics.Resolve("Skin", new MToonData { RenderQueueOffsetNumber = 5 }, "OPAQUE");
        Check(opaque.AlphaMode == MToonAlphaMode.Opaque && opaque.RenderQueue == 2000, $"opaque queue: {opaque.RenderQueue}");
        Check(opaque.RequestedRenderQueueOffset == 5 && opaque.RenderQueueOffset == 0, "opaque discards the requested offset");
        Check(opaque.ZWrite && !opaque.AlphaToMask && opaque.RenderType == "Opaque", "opaque pass state");
        Check(opaque.SrcBlend == 1 && opaque.DstBlend == 0, "opaque blend One/Zero");
        Check(opaque.CullMode == 2 && !opaque.DoubleSided, "single sided → Cull Back");
        Check(opaque.Keywords.Count == 0, $"opaque has no keyword: [{string.Join(", ", opaque.Keywords)}]");

        // MASK → cutout: queue 2450, alpha-to-mask on.
        var cutout = MToonRenderSemantics.Resolve("Hair", new MToonData { RenderQueueOffsetNumber = -3 }, "MASK");
        Check(cutout.AlphaMode == MToonAlphaMode.Cutout && cutout.RenderQueue == 2450, $"cutout queue: {cutout.RenderQueue}");
        Check(cutout.RenderQueueOffset == 0, "cutout discards the requested offset");
        Check(cutout.ZWrite && cutout.AlphaToMask && cutout.RenderType == "TransparentCutout", "cutout pass state");
        Check(cutout.Keywords.SequenceEqual(new[] { "_ALPHATEST_ON" }), $"cutout keywords: [{string.Join(", ", cutout.Keywords)}]");

        // BLEND without transparentWithZWrite: 3000 + clamp(offset, -9, 0).
        var blend = MToonRenderSemantics.Resolve("Coat", new MToonData { RenderQueueOffsetNumber = -3 }, "BLEND");
        Check(blend.AlphaMode == MToonAlphaMode.Transparent && blend.RenderQueue == 2997 && blend.RenderQueueOffset == -3, $"blend queue: {blend.RenderQueue}");
        Check(!blend.ZWrite && !blend.AlphaToMask && blend.RenderType == "Transparent", "blend pass state");
        Check(blend.SrcBlend == 5 && blend.DstBlend == 10, "blend SrcAlpha/OneMinusSrcAlpha");
        Check(blend.Keywords.SequenceEqual(new[] { "_ALPHABLEND_ON" }), "blend keyword");

        var blendPositive = MToonRenderSemantics.Resolve("Coat", new MToonData { RenderQueueOffsetNumber = 5 }, "BLEND");
        Check(blendPositive.RenderQueueOffset == 0 && blendPositive.RenderQueue == 3000, "blend clamps a positive offset to 0");
        var blendFloor = MToonRenderSemantics.Resolve("Coat", new MToonData { RenderQueueOffsetNumber = -42 }, "BLEND");
        Check(blendFloor.RenderQueueOffset == -9 && blendFloor.RenderQueue == 2991, "blend clamps at -9");

        // BLEND + transparentWithZWrite: 2501 + clamp(offset, 0, 9), ZWrite on.
        var zWrite = MToonRenderSemantics.Resolve("Coat", new MToonData { TransparentWithZWrite = true, RenderQueueOffsetNumber = 5 }, "BLEND");
        Check(zWrite.TransparentWithZWriteMode == MToonTransparentWithZWriteMode.On && zWrite.ZWrite, "transparentWithZWrite → ZWrite on");
        Check(zWrite.RenderQueueOffset == 5 && zWrite.RenderQueue == 2506, $"zwrite queue: {zWrite.RenderQueue}");
        Check(zWrite.RenderType == "Transparent" && !zWrite.AlphaToMask, "zwrite pass state");
        Check(zWrite.Keywords.SequenceEqual(new[] { "_ALPHABLEND_ON" }), "zwrite still blends");

        var zWriteNegative = MToonRenderSemantics.Resolve("Coat", new MToonData { TransparentWithZWrite = true, RenderQueueOffsetNumber = -5 }, "BLEND");
        Check(zWriteNegative.RenderQueueOffset == 0 && zWriteNegative.RenderQueue == 2501, "zwrite clamps a negative offset to 0");
        var zWriteCeiling = MToonRenderSemantics.Resolve("Coat", new MToonData { TransparentWithZWrite = true, RenderQueueOffsetNumber = 42 }, "BLEND");
        Check(zWriteCeiling.RenderQueueOffset == 9 && zWriteCeiling.RenderQueue == 2510, "zwrite clamps at +9");

        // transparentWithZWrite is ignored outside Transparent.
        var opaqueWithZWriteFlag = MToonRenderSemantics.Resolve("Skin", new MToonData { TransparentWithZWrite = true }, "OPAQUE");
        Check(opaqueWithZWriteFlag.TransparentWithZWriteMode == MToonTransparentWithZWriteMode.On
              && opaqueWithZWriteFlag.ZWrite
              && opaqueWithZWriteFlag.RenderQueue == 2000, "opaque ignores transparentWithZWrite");

        // alphaMode null → OPAQUE; unknown → OPAQUE + diagnostic; doubleSided → Cull Off.
        var nullMode = MToonRenderSemantics.Resolve("Default", new MToonData(), null);
        Check(nullMode.AlphaMode == MToonAlphaMode.Opaque && nullMode.RenderQueue == 2000, "null alphaMode → opaque");
        var unknown = MToonRenderSemantics.Resolve("Unknown", new MToonData(), "blend");
        Check(unknown.AlphaMode == MToonAlphaMode.Opaque && unknown.Diagnostics.Count == 1, "unknown alphaMode falls back to opaque and is reported");
        var doubleSided = MToonRenderSemantics.Resolve("Hair", new MToonData(), "OPAQUE", doubleSided: true);
        Check(doubleSided.DoubleSided && doubleSided.CullMode == 0, "double sided → Cull Off");
    }

    // ---------- JR-08 ----------

    private static void Test_OutlinePassDescriptor()
    {
        Check(MToonOutlinePassDescriptor.PassTag == "MToonOutline", "outline pass tag");
        Check(MToonOutlinePassDescriptor.OpaqueRenderPassEvent == 300, "opaque outline pass event");
        Check(MToonOutlinePassDescriptor.TransparentRenderPassEvent == 450, "transparent outline pass event");
        Check(MToonOutlinePassDescriptor.OpaqueQueueUpperBound == 2500, "opaque queue upper bound");

        var noOutline = MToonRenderSemantics.Resolve("Body", new MToonData { OutlineWidthMode = "none" }, "OPAQUE");
        var cutoutOutline = MToonRenderSemantics.Resolve(
            "Hair", new MToonData { OutlineWidthMode = "worldCoordinates", OutlineWidthFactor = 0.01f }, "MASK");
        var transparentZWrite = MToonRenderSemantics.Resolve(
            "Coat",
            new MToonData { TransparentWithZWrite = true, OutlineWidthMode = "screenCoordinates", OutlineWidthFactor = 0.05f },
            "BLEND");
        var transparent = MToonRenderSemantics.Resolve(
            "Cape", new MToonData { OutlineWidthMode = "worldCoordinates", OutlineWidthFactor = 0.02f }, "BLEND");

        var descriptor = MToonOutlinePassDescriptor.Describe(new[] { noOutline, cutoutOutline, transparentZWrite, transparent });

        Check(descriptor.AnyPass, "outline passes are generated");
        Check(descriptor.OutlineMaterialCount == 3, $"materials with an outline: {descriptor.OutlineMaterialCount}");
        SequenceEqual(descriptor.OpaqueOutlineMaterials.Select(m => m.MaterialName).ToArray(), new[] { "Hair" }, "opaque bucket");
        SequenceEqual(descriptor.TransparentOutlineMaterials.Select(m => m.MaterialName).ToArray(), new[] { "Coat", "Cape" }, "transparent bucket");
        Check(descriptor.OpaqueOutlineMaterials[0].RenderQueue == 2450, "cutout outline sits in the opaque queue");
        Check(descriptor.TransparentOutlineMaterials[0].RenderQueue == 2501, "transparent-with-zwrite outline is 2501 → transparent bucket");
        Check(descriptor.TransparentOutlineMaterials[1].RenderQueue == 3000, "transparent outline is 3000 → transparent bucket");
        Near(descriptor.TransparentOutlineMaterials[0].OutlineWidth.ScreenPixelWidth(1080f), 27f, "bucketed outline keeps its width");

        var onlyTransparent = MToonOutlinePassDescriptor.Describe(new[] { transparentZWrite });
        Check(!onlyTransparent.GenerateOpaquePass && onlyTransparent.GenerateTransparentPass, "transparent-only → transparent pass only");

        var onlyOpaque = MToonOutlinePassDescriptor.Describe(new[] { cutoutOutline });
        Check(onlyOpaque.GenerateOpaquePass && !onlyOpaque.GenerateTransparentPass, "opaque-only → opaque pass only");

        var nothing = MToonOutlinePassDescriptor.Describe(new[] { noOutline });
        Check(!nothing.AnyPass && nothing.OutlineMaterialCount == 0, "no outline materials → no pass");
    }
}

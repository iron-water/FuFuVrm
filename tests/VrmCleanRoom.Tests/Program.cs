using System.Numerics;
using VrmCleanRoom;

namespace VrmCleanRoom.Tests;

internal static class Program
{
    private const float Tolerance = 1e-4f;

    private static int _passed;
    private static int _failed;

    private static int Main()
    {
        Run("SB-01 gravity moves tail and keeps bone length", Test_GravityAndLength);
        Run("SB-02 drag scales the Verlet inertia", Test_DragScalesInertia);
        Run("SB-03 stiffness pulls toward the authored bone axis", Test_StiffnessPullsTowardAuthoredAxis);
        Run("SB-04 model ExternalForce acts like gravity", Test_ExternalForce);
        Run("SB-05 cone limit keeps tail inside the cone (simulated)", Test_ConeLimitSimulated);
        Run("SB-06 angle limit clamps: cone / hinge / spherical", Test_AngleLimitClamps);
        Run("SB-07 sphere collider pushes the tail out", Test_SphereCollider);
        Run("SB-08 capsule collider resolves at the closest segment point", Test_CapsuleCollider);
        Run("SB-09 plane / inside colliders", Test_PlaneAndInsideColliders);
        Run("SB-10 rotation write-back aligns authored axis with tail", Test_WriteBack);
        Run("SB-11 StopSpringBoneWriteback leaves transforms untouched", Test_StopWriteBack);
        Run("SB-12 center node stores tails in center-local space", Test_CenterNode);
        Run("NC-01 rotation constraint", Test_RotationConstraint);
        Run("NC-02 rotation constraint with weight 0.5", Test_RotationConstraintWeight);
        Run("NC-03 roll constraint", Test_RollConstraint);
        Run("NC-04 aim constraint", Test_AimConstraint);

        RemainingTests.RunAll(Run);
        HumanoidTests.RunAll(Run);
        AnimationTests.RunAll(Run);
        FirstPersonTests.RunAll(Run);
        TextureTests.RunAll(Run);
        JobsRenderingTests.RunAll(Run);
        MeshSkinTests.RunAll(Run);
        ExportTests.RunAll(Run);
        CliShadingAnimatorTests.RunAll(Run);
        FirstPersonFixTests.RunAll(Run);
        HumanoidRootTests.RunAll(Run);
        TextureCodecTests.RunAll(Run);
        UnityDiffTests.RunAll(Run);

        Console.WriteLine($"{_passed}/{_passed + _failed} passed");
        return _failed == 0 ? 0 : 1;
    }

    private static void Run(string name, Action body)
    {
        try
        {
            body();
            _passed++;
            Console.WriteLine($"PASS  {name}");
        }
        catch (Exception ex)
        {
            _failed++;
            Console.WriteLine($"FAIL  {name}: {ex.Message}");
        }
    }

    // ---------- helpers ----------

    private static void AssertTrue(bool condition, string message)
    {
        if (!condition)
        {
            throw new Exception(message);
        }
    }

    private static void AssertNear(float actual, float expected, float tolerance, string message) =>
        AssertTrue(MathF.Abs(actual - expected) <= tolerance, $"{message}: expected {expected}, got {actual}");

    private static void AssertVec(Vector3 actual, Vector3 expected, float tolerance, string message) =>
        AssertTrue(System.Numerics.Vector3.Distance(actual, expected) <= tolerance,
            $"{message}: expected {expected}, got {actual}");

    private static void AssertQuat(Quaternion actual, Quaternion expected, float tolerance, string message)
    {
        var dot = MathF.Abs(Quaternion.Dot(Quaternion.Normalize(actual), Quaternion.Normalize(expected)));
        AssertTrue(1f - dot <= tolerance, $"{message}: expected {expected}, got {actual} (1-|dot|={1f - dot})");
    }

    /** root(0) -> head(1, at origin) -> tail(2, tailLocal) */
    private static Skeleton TwoNodeSkeleton(Vector3 tailLocal) => new(new[]
    {
        new SkeletonNode(),
        new SkeletonNode { ParentIndex = 0 },
        new SkeletonNode { ParentIndex = 1, LocalPosition = tailLocal },
    });

    private static SpringChain TwoNodeChain(SpringJointSettings joint) => new()
    {
        Nodes = new[] { 1, 2 },
        Joints = new[] { joint },
    };

    // ---------- spring bone tests ----------

    private static void Test_GravityAndLength()
    {
        var skeleton = TwoNodeSkeleton(new Vector3(1, 0, 0));
        var sim = new SpringBoneSimulator(skeleton, new[]
        {
            TwoNodeChain(new SpringJointSettings { GravityPower = 1f, GravityDir = -Vector3.UnitY, DragForce = 0f }),
        });

        sim.Step(0.1f);

        var tail = sim.GetCurrentTailWorld(0, 0);
        var expected = Vector3.Normalize(new Vector3(1f, -0.1f, 0f));
        AssertVec(tail, expected, 1e-5f, "gravity step");
        AssertNear(System.Numerics.Vector3.Distance(tail, skeleton.GetWorldPosition(1)), 1f, 1e-5f, "bone length");
    }

    private static void Test_DragScalesInertia()
    {
        foreach (var drag in new[] { 0f, 0.75f })
        {
            var skeleton = TwoNodeSkeleton(new Vector3(1, 0, 0));
            var joint = new SpringJointSettings { GravityPower = 1f, GravityDir = -Vector3.UnitY, DragForce = drag };
            var sim = new SpringBoneSimulator(skeleton, new[] { TwoNodeChain(joint) });
            var a0 = new Vector3(1, 0, 0);

            sim.Step(0.1f);
            var a1 = sim.GetCurrentTailWorld(0, 0);

            joint.GravityPower = 0f;
            sim.SetJointSettings(0, 0, joint);
            sim.Step(0.1f);
            var actual = sim.GetCurrentTailWorld(0, 0);

            var expected = Vector3.Normalize(a1 + (a1 - a0) * (1f - drag));
            AssertVec(actual, expected, 1e-5f, $"drag={drag}");
        }
    }

    private static void Test_StiffnessPullsTowardAuthoredAxis()
    {
        var skeleton = TwoNodeSkeleton(new Vector3(0, 1, 0));
        var joint = new SpringJointSettings { GravityPower = 1f, GravityDir = Vector3.UnitX, DragForce = 0f };
        var sim = new SpringBoneSimulator(skeleton, new[] { TwoNodeChain(joint) });
        var a0 = new Vector3(0, 1, 0);

        sim.Step(0.1f);
        var a1 = sim.GetCurrentTailWorld(0, 0);

        joint.GravityPower = 0f;
        joint.StiffnessForce = 2f;
        sim.SetJointSettings(0, 0, joint);
        sim.Step(0.1f);
        var actual = sim.GetCurrentTailWorld(0, 0);

        var authoredAxisWorld = new Vector3(0, 1, 0);
        var expected = Vector3.Normalize(a1 + (a1 - a0) + authoredAxisWorld * (2f * 0.1f));
        AssertVec(actual, expected, 1e-5f, "stiffness");
    }

    private static void Test_ExternalForce()
    {
        var skeleton = TwoNodeSkeleton(new Vector3(1, 0, 0));
        var sim = new SpringBoneSimulator(
            skeleton,
            new[] { TwoNodeChain(new SpringJointSettings()) },
            new ModelLevelSettings { ExternalForce = new Vector3(0, 0, -1f) });

        sim.Step(0.1f);

        var expected = Vector3.Normalize(new Vector3(1f, 0f, -0.1f));
        AssertVec(sim.GetCurrentTailWorld(0, 0), expected, 1e-5f, "external force");
    }

    private static void Test_ConeLimitSimulated()
    {
        var skeleton = TwoNodeSkeleton(new Vector3(0, 1, 0));
        var joint = new SpringJointSettings
        {
            GravityPower = 100f,
            GravityDir = Vector3.UnitX,
            DragForce = 0f,
            AngleLimit = new AngleLimitSettings { Kind = AngleLimitKind.Cone, Limit1 = 0.5f },
        };
        var sim = new SpringBoneSimulator(skeleton, new[] { TwoNodeChain(joint) });
        sim.Step(0.1f);

        var direction = Vector3.Normalize(sim.GetCurrentTailWorld(0, 0));
        var angleFromAxis = MathF.Acos(Math.Clamp(Vector3.Dot(direction, Vector3.UnitY), -1f, 1f));
        AssertNear(angleFromAxis, 0.5f, 1e-3f, "cone boundary");
    }

    private static void Test_AngleLimitClamps()
    {
        var cone = AngleLimitMath.ClampCone(new Vector3(0, 0, 1), 0.5f);
        AssertNear(cone.Y, MathF.Cos(0.5f), 1e-6f, "cone Y");
        AssertNear(cone.Length(), 1f, 1e-6f, "cone unit length");

        var hinge = AngleLimitMath.ClampHinge(Vector3.Normalize(new Vector3(0.6f, 0.3f, 0.2f)), 0.4f);
        AssertNear(hinge.X, 0f, 1e-6f, "hinge X");
        AssertTrue(Vector3.Dot(Vector3.Normalize(hinge), Vector3.UnitY) >= MathF.Cos(0.4f) - 1e-6f, "hinge angle");
        AssertTrue(hinge.Z >= 0f, "hinge sign kept");

        var spherical = AngleLimitMath.ClampSpherical(Vector3.Normalize(new Vector3(0.9f, 0.4f, 0.2f)), 0.3f, 0.1f);
        AssertNear(spherical.Length(), 1f, 1e-6f, "spherical unit length");
        AssertTrue(MathF.Abs(MathF.Asin(Math.Clamp(spherical.X, -1f, 1f))) <= 0.1f + 1e-5f, "spherical yaw");
        var pitch = MathF.Abs(MathF.Atan2(spherical.Z, spherical.Y));
        AssertTrue(pitch <= 0.3f + 1e-5f, "spherical pitch");
    }

    private static void Test_SphereCollider()
    {
        var skeleton = new Skeleton(new[]
        {
            new SkeletonNode(),
            new SkeletonNode { ParentIndex = 0 },
            new SkeletonNode { ParentIndex = 1, LocalPosition = new Vector3(0, 1, 0) },
            new SkeletonNode { ParentIndex = 0, LocalPosition = new Vector3(0.3f, 0.65f, 0) },
        });
        var chain = TwoNodeChain(new SpringJointSettings { Radius = 0.1f });
        chain.Colliders.Add(new SpringCollider { NodeIndex = 3, Kind = SpringColliderKind.Sphere, Radius = 0.4f });
        var sim = new SpringBoneSimulator(skeleton, new[] { chain });

        sim.Step(0.1f);

        var tail = sim.GetCurrentTailWorld(0, 0);
        var center = skeleton.GetWorldPosition(3);
        var candidate = new Vector3(0, 1, 0);
        var pushed = center + Vector3.Normalize(candidate - center) * 0.5f;
        var expected = Vector3.Normalize(pushed);
        AssertVec(tail, expected, 1e-4f, "sphere push result");
        AssertNear(tail.Length(), 1f, 1e-5f, "bone length after collision");
    }

    private static void Test_CapsuleCollider()
    {
        var head = new Vector3(0.5f, 0f, 0.3f);
        var start = new Vector3(0f, 0.5f, 0f);
        var end = new Vector3(1f, 0.5f, 0f);
        var candidate = head + new Vector3(0, 1, 0);

        var hit = SpringBoneCollisionMath.TryResolveCapsuleOutside(
            head, 1f, 0.1f, 0.5f, 1f, start, end, candidate, out var resolved);

        AssertTrue(hit, "capsule should collide");
        var closestCenter = new Vector3(0.5f, 0.5f, 0f); // interior projection of head
        var pushed = closestCenter + Vector3.Normalize(candidate - closestCenter) * 0.6f;
        var expected = head + Vector3.Normalize(pushed - head);
        AssertVec(resolved, expected, 1e-4f, "capsule result");
    }

    private static void Test_PlaneAndInsideColliders()
    {
        AssertTrue(
            SpringBoneCollisionMath.TryResolvePlane(Vector3.Zero, Vector3.UnitY, 0.1f, new Vector3(0, -0.3f, 0), out var plane),
            "plane should collide");
        AssertVec(plane, new Vector3(0, 0.1f, 0), 1e-6f, "plane push");

        AssertTrue(
            SpringBoneCollisionMath.TryResolveSphereInside(Vector3.Zero, 0.1f, 1f, new Vector3(0, 1.2f, 0), out var inside),
            "sphere inside should collide");
        AssertVec(inside, new Vector3(0, 0.9f, 0), 1e-6f, "sphere inside push");

        AssertTrue(
            SpringBoneCollisionMath.TryResolveCapsuleInside(
                new Vector3(0, 0, 0), new Vector3(0, 0, 2), 0.1f, 1f, new Vector3(0.95f, 0, 1f), out var capsuleInside),
            "capsule inside should collide");
        AssertVec(capsuleInside, new Vector3(0.9f, 0, 1f), 1e-5f, "capsule inside push");
    }

    private static void Test_WriteBack()
    {
        var skeleton = TwoNodeSkeleton(new Vector3(1, 0, 0));
        var sim = new SpringBoneSimulator(skeleton, new[]
        {
            TwoNodeChain(new SpringJointSettings { GravityPower = 1f, GravityDir = -Vector3.UnitY, DragForce = 0f }),
        });

        sim.Step(0.1f);

        var tail = sim.GetCurrentTailWorld(0, 0);
        var headRotation = skeleton.GetWorldRotation(1);
        var authoredAxisWorld = Vector3.Transform(Vector3.UnitX, headRotation);
        var tailDirection = Vector3.Normalize(tail - skeleton.GetWorldPosition(1));
        AssertVec(authoredAxisWorld, tailDirection, 1e-5f, "authored axis matches tail");
    }

    private static void Test_StopWriteBack()
    {
        var skeleton = TwoNodeSkeleton(new Vector3(1, 0, 0));
        var sim = new SpringBoneSimulator(
            skeleton,
            new[] { TwoNodeChain(new SpringJointSettings { GravityPower = 1f, GravityDir = -Vector3.UnitY }) },
            new ModelLevelSettings { StopSpringBoneWriteback = true });

        sim.Step(0.1f);

        AssertQuat(skeleton.LocalRotation(1), Quaternion.Identity, 1e-6f, "local rotation untouched");
    }

    private static void Test_CenterNode()
    {
        var skeleton = new Skeleton(new[]
        {
            new SkeletonNode(),
            new SkeletonNode { ParentIndex = 0 }, // 1 center
            new SkeletonNode { ParentIndex = 1 }, // 2 head
            new SkeletonNode { ParentIndex = 2, LocalPosition = new Vector3(1, 0, 0) }, // 3 tail
        });
        var chain = new SpringChain
        {
            Nodes = new[] { 2, 3 },
            Joints = new[] { new SpringJointSettings { GravityPower = 1f, GravityDir = -Vector3.UnitY, DragForce = 0f } },
        };
        var sim = new SpringBoneSimulator(skeleton, new[] { chain }, default, centerNodeIndex: 1);

        sim.Step(0.1f);
        var before = sim.GetCurrentTailWorld(0, 0);

        skeleton.Node(1).LocalPosition = new Vector3(5, 0, 0);
        skeleton.MarkDirty();
        var after = sim.GetCurrentTailWorld(0, 0);

        AssertVec(after - before, new Vector3(5, 0, 0), 1e-4f, "tail follows center");
    }

    // ---------- node constraint tests ----------

    private static Skeleton ConstraintSkeleton(out int target, out int source)
    {
        target = 1;
        source = 2;
        return new Skeleton(new[]
        {
            new SkeletonNode(),
            new SkeletonNode { ParentIndex = 0 },
            new SkeletonNode { ParentIndex = 0 },
        });
    }

    private static TransformState[] CaptureAll(Skeleton skeleton)
    {
        var states = new TransformState[skeleton.Count];
        for (var i = 0; i < states.Length; i++)
        {
            states[i] = TransformState.Capture(skeleton, i);
        }

        return states;
    }

    private static void Test_RotationConstraint()
    {
        var skeleton = ConstraintSkeleton(out var target, out var source);
        var initialPose = CaptureAll(skeleton);
        var rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 6f);
        skeleton.SetLocalRotation(source, rotation);

        NodeConstraintSolver.Apply(skeleton, initialPose, new NodeConstraint
        {
            Kind = NodeConstraintKind.Rotation,
            TargetNode = target,
            SourceNode = source,
            Weight = 1f,
        });

        AssertQuat(skeleton.LocalRotation(target), rotation, 1e-5f, "rotation constraint");
    }

    private static void Test_RotationConstraintWeight()
    {
        var skeleton = ConstraintSkeleton(out var target, out var source);
        var initialPose = CaptureAll(skeleton);
        var rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 6f);
        skeleton.SetLocalRotation(source, rotation);

        NodeConstraintSolver.Apply(skeleton, initialPose, new NodeConstraint
        {
            Kind = NodeConstraintKind.Rotation,
            TargetNode = target,
            SourceNode = source,
            Weight = 0.5f,
        });

        var expected = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 12f);
        AssertQuat(skeleton.LocalRotation(target), expected, 1e-4f, "half-weight rotation constraint");
    }

    private static void Test_RollConstraint()
    {
        var skeleton = ConstraintSkeleton(out var target, out var source);
        var initialPose = CaptureAll(skeleton);
        var rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 4f);
        skeleton.SetLocalRotation(source, rotation);

        NodeConstraintSolver.Apply(skeleton, initialPose, new NodeConstraint
        {
            Kind = NodeConstraintKind.Roll,
            TargetNode = target,
            SourceNode = source,
            Weight = 1f,
            RollAxis = RollAxis.X,
        });

        AssertQuat(skeleton.LocalRotation(target), rotation, 1e-4f, "roll constraint (axis X)");
    }

    private static void Test_AimConstraint()
    {
        var skeleton = new Skeleton(new[]
        {
            new SkeletonNode(),
            new SkeletonNode { ParentIndex = 0 }, // 1 target at origin
            new SkeletonNode { ParentIndex = 0, LocalPosition = new Vector3(1, 0, 0) }, // 2 source at +X
        });
        var initialPose = CaptureAll(skeleton);

        NodeConstraintSolver.Apply(skeleton, initialPose, new NodeConstraint
        {
            Kind = NodeConstraintKind.Aim,
            TargetNode = 1,
            SourceNode = 2,
            Weight = 1f,
            AimAxis = AimAxis.PositiveZ,
        });

        var worldRotation = skeleton.GetWorldRotation(1);
        var aimed = Vector3.Transform(Vector3.UnitZ, worldRotation);
        AssertVec(aimed, new Vector3(1, 0, 0), 1e-4f, "aim +Z toward source");
    }
}

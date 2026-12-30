using System.Numerics;

namespace FuFuVrm;

public readonly record struct CharacterHitResult(
    bool Hit,
    CharacterHitPart Part,
    Vector3 WorldPoint,
    float RayDistance)
{
    public static readonly CharacterHitResult Miss = new(false, CharacterHitPart.None, Vector3.Zero, float.PositiveInfinity);
}

/// <summary>
/// Microsecond-speed, zero-GPU-stall ray hit-tester against the live evaluated humanoid skeleton
/// and SpringBone chains. Powers both Win32 WM_NCHITTEST transparent click-through for desktop pets
/// and part-specific reactions (head pat, face poke, hand grab, body drag).
/// </summary>
public static class CharacterHitTester
{
    public static CharacterHitResult HitTestRay(AvatarPose pose, Vector3 rayOrigin, Vector3 rayDirection, float paddingScale = 1.12f)
    {
        var dir = VrmMath.SafeNormalize(rayDirection, -Vector3.UnitZ);
        var best = CharacterHitResult.Miss;
        var scale = MathF.Max(0.1f, pose.RootScale * paddingScale);

        void TestSphere(Vector3 center, float radius, CharacterHitPart part)
        {
            if (TryIntersectSphere(rayOrigin, dir, center, radius * scale, out var dist, out var hitPt) && dist < best.RayDistance)
                best = new CharacterHitResult(true, part, hitPt, dist);
        }

        void TestCapsule(Vector3 a, Vector3 b, float radius, CharacterHitPart part)
        {
            if (TryIntersectCapsule(rayOrigin, dir, a, b, radius * scale, out var dist, out var hitPt) && dist < best.RayDistance)
                best = new CharacterHitResult(true, part, hitPt, dist);
        }

        var doc = pose.Document;

        // Head & Face (front hemisphere of head distinguishes Face poke vs top/side Head pat).
        if (pose.Document.TryGetHumanoidNode(HumanoidBone.Head, out var headNode))
        {
            var headPos = pose.GetNodeWorldPosition(headNode);
            var headCenter = headPos + new Vector3(0f, 0.06f * pose.RootScale, 0f);
            // Subtract DefaultForwardYawRadians so VRM 0.x faces toward the camera (+Z),
            // and apply live head delta relative to rest world orientation.
            var facingYaw = pose.RootYawRadians - doc.DefaultForwardYawRadians;
            var baseForward = Vector3.Transform(Vector3.UnitZ, Quaternion.CreateFromAxisAngle(Vector3.UnitY, facingYaw));
            var headRot = VrmMath.ExtractRotation(pose.WorldMatrices[headNode]);
            var restHeadRot = Quaternion.CreateFromAxisAngle(Vector3.UnitY, pose.RootYawRadians) * pose.GetRestWorldRotation(headNode);
            var headDelta = VrmMath.SafeNormalize(headRot * Quaternion.Inverse(restHeadRot));
            var forward = VrmMath.SafeNormalize(Vector3.Transform(baseForward, headDelta), baseForward);
            TestSphere(headCenter + forward * (0.055f * pose.RootScale), 0.095f, CharacterHitPart.Face);
            TestSphere(headCenter, 0.14f, CharacterHitPart.Head);
        }

        // Torso & Skirt.
        if (pose.TryGetHumanoidWorldPosition(HumanoidBone.Hips, out var hipsPos) &&
            (pose.TryGetHumanoidWorldPosition(HumanoidBone.UpperChest, out var chestPos) ||
             pose.TryGetHumanoidWorldPosition(HumanoidBone.Chest, out chestPos)))
        {
            TestCapsule(hipsPos - new Vector3(0f, 0.14f * pose.RootScale, 0f), chestPos + new Vector3(0f, 0.07f * pose.RootScale, 0f), 0.145f, CharacterHitPart.Torso);
        }
        else if (pose.TryGetHumanoidWorldPosition(HumanoidBone.Hips, out var onlyHips))
        {
            TestSphere(onlyHips + new Vector3(0f, 0.18f * pose.RootScale, 0f), 0.22f, CharacterHitPart.Torso);
        }

        // Arms & Hands.
        TestLimb(pose, HumanoidBone.LeftUpperArm, HumanoidBone.LeftLowerArm, HumanoidBone.LeftHand, CharacterHitPart.LeftArm, CharacterHitPart.LeftHand, TestCapsule, TestSphere);
        TestLimb(pose, HumanoidBone.RightUpperArm, HumanoidBone.RightLowerArm, HumanoidBone.RightHand, CharacterHitPart.RightArm, CharacterHitPart.RightHand, TestCapsule, TestSphere);

        // Legs.
        if (pose.TryGetHumanoidWorldPosition(HumanoidBone.LeftUpperLeg, out var lul) &&
            pose.TryGetHumanoidWorldPosition(HumanoidBone.LeftFoot, out var lf))
            TestCapsule(lul, lf, 0.075f, CharacterHitPart.Legs);
        if (pose.TryGetHumanoidWorldPosition(HumanoidBone.RightUpperLeg, out var rul) &&
            pose.TryGetHumanoidWorldPosition(HumanoidBone.RightFoot, out var rf))
            TestCapsule(rul, rf, 0.075f, CharacterHitPart.Legs);

        // SpringBone hair / twin-tails (use per-joint radius when authored).
        foreach (var chain in doc.SpringBoneChains)
        {
            for (var i = 0; i < chain.JointNodeIndices.Length - 1; i++)
            {
                var jointRadius = i < chain.Joints.Length ? chain.Joints[i].HitRadius : chain.HitRadius;
                var r = MathF.Max(0.045f, jointRadius * 1.45f);
                var a = pose.GetNodeWorldPosition(chain.JointNodeIndices[i]);
                var b = pose.GetNodeWorldPosition(chain.JointNodeIndices[i + 1]);
                TestCapsule(a, b, r, CharacterHitPart.Hair);
            }
        }

        return best;
    }

    /// <summary>
    /// Computes axis-aligned world bounds of the evaluated humanoid skeleton (plus SpringBones)
    /// for automatic FullBody / UpperBody / Bust camera framing.
    /// </summary>
    public static (Vector3 Min, Vector3 Max) ComputeSkeletonWorldBounds(AvatarPose pose)
    {
        var min = new Vector3(float.PositiveInfinity);
        var max = new Vector3(float.NegativeInfinity);
        var count = 0;

        foreach (var nodeIdx in pose.Document.HumanoidBones.Values)
        {
            var p = pose.GetNodeWorldPosition(nodeIdx);
            min = Vector3.Min(min, p);
            max = Vector3.Max(max, p);
            count++;
        }

        foreach (var chain in pose.Document.SpringBoneChains)
        {
            foreach (var nodeIdx in chain.JointNodeIndices)
            {
                var p = pose.GetNodeWorldPosition(nodeIdx);
                min = Vector3.Min(min, p);
                max = Vector3.Max(max, p);
                count++;
            }
        }

        if (count == 0)
            return (new Vector3(-0.35f, 0f, -0.25f), new Vector3(0.35f, 1.6f, 0.25f));

        // Expand slightly to account for head crown, feet soles, and shoulder width.
        var pad = new Vector3(0.18f, 0.14f, 0.18f) * pose.RootScale;
        return (min - new Vector3(pad.X, 0.08f * pose.RootScale, pad.Z), max + new Vector3(pad.X, 0.22f * pose.RootScale, pad.Z));
    }

    private delegate void CapsuleTester(Vector3 a, Vector3 b, float r, CharacterHitPart part);
    private delegate void SphereTester(Vector3 c, float r, CharacterHitPart part);

    private static void TestLimb(
        AvatarPose pose,
        HumanoidBone upper,
        HumanoidBone lower,
        HumanoidBone hand,
        CharacterHitPart armPart,
        CharacterHitPart handPart,
        CapsuleTester testCapsule,
        SphereTester testSphere)
    {
        if (pose.TryGetHumanoidWorldPosition(upper, out var a) &&
            pose.TryGetHumanoidWorldPosition(lower, out var b))
        {
            testCapsule(a, b, 0.055f, armPart);
            if (pose.TryGetHumanoidWorldPosition(hand, out var c))
            {
                testCapsule(b, c, 0.060f, armPart);
                testSphere(c, 0.065f, handPart);
            }
        }
    }

    private static bool TryIntersectSphere(Vector3 ro, Vector3 rd, Vector3 center, float radius, out float dist, out Vector3 hit)
    {
        var oc = ro - center;
        var b = Vector3.Dot(oc, rd);
        var c = Vector3.Dot(oc, oc) - radius * radius;
        var disc = b * b - c;
        if (disc < 0f)
        {
            dist = float.PositiveInfinity;
            hit = Vector3.Zero;
            return false;
        }
        var t = -b - MathF.Sqrt(disc);
        if (t < 0f) t = -b + MathF.Sqrt(disc);
        if (t < 0f)
        {
            dist = float.PositiveInfinity;
            hit = Vector3.Zero;
            return false;
        }
        dist = t;
        hit = ro + rd * t;
        return true;
    }

    private static bool TryIntersectCapsule(Vector3 ro, Vector3 rd, Vector3 a, Vector3 b, float radius, out float dist, out Vector3 hit)
    {
        dist = float.PositiveInfinity;
        hit = Vector3.Zero;
        var ab = b - a;
        var abLenSq = ab.LengthSquared();
        if (abLenSq < 1e-8f)
            return TryIntersectSphere(ro, rd, a, radius, out dist, out hit);

        var abLen = MathF.Sqrt(abLenSq);
        var axis = ab / abLen;
        var bestT = float.PositiveInfinity;

        // Exact infinite cylinder intersection clipped to segment [0, abLen].
        var oa = ro - a;
        var dPerp = rd - axis * Vector3.Dot(rd, axis);
        var oPerp = oa - axis * Vector3.Dot(oa, axis);
        var A = Vector3.Dot(dPerp, dPerp);
        if (A > 1e-8f)
        {
            var B = Vector3.Dot(oPerp, dPerp);
            var C = Vector3.Dot(oPerp, oPerp) - radius * radius;
            var disc = B * B - A * C;
            if (disc >= 0f)
            {
                var sqrtDisc = MathF.Sqrt(disc);
                var t0 = (-B - sqrtDisc) / A;
                if (t0 >= 0f)
                {
                    var proj = Vector3.Dot((ro + rd * t0) - a, axis);
                    if (proj >= 0f && proj <= abLen) bestT = MathF.Min(bestT, t0);
                }
                var t1 = (-B + sqrtDisc) / A;
                if (t1 >= 0f && bestT == float.PositiveInfinity)
                {
                    var proj = Vector3.Dot((ro + rd * t1) - a, axis);
                    if (proj >= 0f && proj <= abLen) bestT = MathF.Min(bestT, t1);
                }
            }
        }

        // Exact hemisphere endcap spheres at a and b.
        if (TryIntersectSphere(ro, rd, a, radius, out var ta, out _) && ta < bestT) bestT = ta;
        if (TryIntersectSphere(ro, rd, b, radius, out var tb, out _) && tb < bestT) bestT = tb;

        if (!float.IsFinite(bestT)) return false;
        dist = bestT;
        hit = ro + rd * bestT;
        return true;
    }
}

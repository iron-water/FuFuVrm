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
        if (pose.TryGetHumanoidWorldPosition(HumanoidBone.Head, out var headPos))
        {
            var headCenter = headPos + new Vector3(0f, 0.06f * pose.RootScale, 0f);
            var forward = Vector3.Transform(Vector3.UnitZ, Quaternion.CreateFromAxisAngle(Vector3.UnitY, pose.RootYawRadians));
            TestSphere(headCenter + forward * (0.055f * pose.RootScale), 0.095f, CharacterHitPart.Face);
            TestSphere(headCenter, 0.14f, CharacterHitPart.Head);
        }

        // Torso & Skirt.
        if (pose.TryGetHumanoidWorldPosition(HumanoidBone.Hips, out var hipsPos) &&
            pose.TryGetHumanoidWorldPosition(HumanoidBone.UpperChest, out var chestPos))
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

        // SpringBone hair / twin-tails.
        foreach (var chain in doc.SpringBoneChains)
        {
            var r = MathF.Max(0.045f, chain.HitRadius * 1.45f);
            for (var i = 0; i < chain.JointNodeIndices.Length - 1; i++)
            {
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
        // Fast closest-approach distance between ray (ro + t*rd) and segment [a, b].
        var u = rd;
        var v = b - a;
        var w = ro - a;
        var uu = Vector3.Dot(u, u);
        var uv = Vector3.Dot(u, v);
        var vv = Vector3.Dot(v, v);
        var uw = Vector3.Dot(u, w);
        var vw = Vector3.Dot(v, w);
        var denom = uu * vv - uv * uv;

        float sc, tc;
        if (denom < 1e-6f)
        {
            sc = 0f;
            tc = vv > 1e-6f ? Math.Clamp(vw / vv, 0f, 1f) : 0f;
        }
        else
        {
            sc = (uv * vw - vv * uw) / denom;
            tc = (uu * vw - uv * uw) / denom;
            if (tc < 0f)
            {
                tc = 0f;
                sc = MathF.Max(0f, -uw / uu);
            }
            else if (tc > 1f)
            {
                tc = 1f;
                sc = MathF.Max(0f, (uv - uw) / uu);
            }
            else if (sc < 0f)
            {
                sc = 0f;
                tc = vv > 1e-6f ? Math.Clamp(vw / vv, 0f, 1f) : 0f;
            }
        }

        var rayPt = ro + u * sc;
        var segPt = a + v * tc;
        var sqDist = Vector3.DistanceSquared(rayPt, segPt);
        if (sqDist > radius * radius)
        {
            dist = float.PositiveInfinity;
            hit = Vector3.Zero;
            return false;
        }

        var backOffset = MathF.Sqrt(MathF.Max(0f, radius * radius - sqDist));
        dist = MathF.Max(0f, sc - backOffset);
        hit = ro + u * dist;
        return true;
    }
}

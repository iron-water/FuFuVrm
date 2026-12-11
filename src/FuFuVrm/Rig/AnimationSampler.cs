using System.Numerics;

namespace FuFuVrm;

/// <summary>
/// Keyframe animation sampler supporting standard glTF 2.0 and VRMA humanoid-retargeted clips
/// (STEP, LINEAR, CUBICSPLINE) with smooth blending.
/// </summary>
public static class AnimationSampler
{
    public static void SampleInto(AvatarPose pose, VrmAnimationClip clip, float timeSeconds, bool loop = true, float blendWeight = 1f)
    {
        blendWeight = Math.Clamp(blendWeight, 0f, 1f);
        if (blendWeight <= 1e-4f || clip.Channels.Count == 0) return;

        var t = clip.Duration > 1e-5f
            ? (loop ? ((timeSeconds % clip.Duration) + clip.Duration) % clip.Duration : Math.Clamp(timeSeconds, 0f, clip.Duration))
            : 0f;

        foreach (var ch in clip.Channels)
        {
            var nodeIdx = ResolveTargetNode(pose.Document, ch);
            if (nodeIdx < 0 || nodeIdx >= pose.Document.Nodes.Count) continue;
            if (ch.InputTimes.Length == 0 || ch.OutputValues.Length == 0) continue;

            FindKeyframeSpan(ch.InputTimes, t, out var i0, out var i1, out var alpha, out var dt);
            var stride = ch.ComponentStride;

            switch (ch.Path)
            {
                case VrmAnimationPath.Translation when stride >= 3:
                {
                    var v = SampleVec3(ch, i0, i1, alpha, dt);
                    pose.LocalTranslations[nodeIdx] = Vector3.Lerp(pose.LocalTranslations[nodeIdx], v, blendWeight);
                    break;
                }
                case VrmAnimationPath.Scale when stride >= 3:
                {
                    var v = SampleVec3(ch, i0, i1, alpha, dt);
                    pose.LocalScales[nodeIdx] = Vector3.Lerp(pose.LocalScales[nodeIdx], v, blendWeight);
                    break;
                }
                case VrmAnimationPath.Rotation when stride >= 4:
                {
                    var q = SampleQuaternion(ch, i0, i1, alpha, dt);
                    pose.LocalRotations[nodeIdx] = VrmMath.SafeNormalize(
                        Quaternion.Slerp(pose.LocalRotations[nodeIdx], q, blendWeight));
                    break;
                }
            }
        }
    }

    private static int ResolveTargetNode(VrmDocument document, VrmAnimationChannel ch)
    {
        if (ch.TargetHumanoidBone is { } bone && document.TryGetHumanoidNode(bone, out var mapped))
            return mapped;
        return ch.TargetNodeIndex;
    }

    private static void FindKeyframeSpan(float[] times, float t, out int i0, out int i1, out float alpha, out float dt)
    {
        if (times.Length == 1 || t <= times[0])
        {
            i0 = 0; i1 = 0; alpha = 0f; dt = 0f;
            return;
        }
        if (t >= times[^1])
        {
            i0 = times.Length - 1; i1 = i0; alpha = 0f; dt = 0f;
            return;
        }

        var lo = 0;
        var hi = times.Length - 1;
        while (lo + 1 < hi)
        {
            var mid = (lo + hi) >> 1;
            if (times[mid] <= t) lo = mid;
            else hi = mid;
        }
        i0 = lo;
        i1 = hi;
        dt = MathF.Max(1e-6f, times[i1] - times[i0]);
        alpha = Math.Clamp((t - times[i0]) / dt, 0f, 1f);
    }

    private static Vector3 SampleVec3(VrmAnimationChannel ch, int i0, int i1, float alpha, float dt)
    {
        var vals = ch.OutputValues;
        if (ch.Interpolation == VrmAnimationInterpolation.CubicSpline)
        {
            var o0 = i0 * 9;
            var o1 = i1 * 9;
            if (o1 + 8 >= vals.Length) return ReadVec3(vals, Math.Min(i0 * 3, vals.Length - 3));
            var v0 = ReadVec3(vals, o0 + 3);
            var outTan0 = ReadVec3(vals, o0 + 6);
            var inTan1 = ReadVec3(vals, o1 + 0);
            var v1 = ReadVec3(vals, o1 + 3);
            return Hermite(v0, outTan0, v1, inTan1, alpha, dt);
        }

        var a = ReadVec3(vals, i0 * 3);
        if (ch.Interpolation == VrmAnimationInterpolation.Step || i0 == i1) return a;
        var b = ReadVec3(vals, i1 * 3);
        return Vector3.Lerp(a, b, alpha);
    }

    private static Quaternion SampleQuaternion(VrmAnimationChannel ch, int i0, int i1, float alpha, float dt)
    {
        var vals = ch.OutputValues;
        if (ch.Interpolation == VrmAnimationInterpolation.CubicSpline)
        {
            var o0 = i0 * 12;
            var o1 = i1 * 12;
            if (o1 + 11 >= vals.Length) return ReadQuat(vals, Math.Min(i0 * 4, vals.Length - 4));
            var v0 = ReadVec4(vals, o0 + 4);
            var outTan0 = ReadVec4(vals, o0 + 8);
            var inTan1 = ReadVec4(vals, o1 + 0);
            var v1 = ReadVec4(vals, o1 + 4);
            var h = Hermite(v0, outTan0, v1, inTan1, alpha, dt);
            return VrmMath.SafeNormalize(new Quaternion(h.X, h.Y, h.Z, h.W));
        }

        var qa = ReadQuat(vals, i0 * 4);
        if (ch.Interpolation == VrmAnimationInterpolation.Step || i0 == i1) return qa;
        var qb = ReadQuat(vals, i1 * 4);
        return VrmMath.SafeNormalize(Quaternion.Slerp(qa, qb, alpha));
    }

    private static Vector3 ReadVec3(float[] vals, int offset) =>
        offset + 2 < vals.Length ? new Vector3(vals[offset], vals[offset + 1], vals[offset + 2]) : Vector3.Zero;

    private static Vector4 ReadVec4(float[] vals, int offset) =>
        offset + 3 < vals.Length ? new Vector4(vals[offset], vals[offset + 1], vals[offset + 2], vals[offset + 3]) : Vector4.UnitW;

    private static Quaternion ReadQuat(float[] vals, int offset) =>
        offset + 3 < vals.Length
            ? VrmMath.SafeNormalize(new Quaternion(vals[offset], vals[offset + 1], vals[offset + 2], vals[offset + 3]))
            : Quaternion.Identity;

    private static Vector3 Hermite(Vector3 v0, Vector3 b0, Vector3 v1, Vector3 a1, float t, float dt)
    {
        var t2 = t * t;
        var t3 = t2 * t;
        var h00 = 2f * t3 - 3f * t2 + 1f;
        var h10 = t3 - 2f * t2 + t;
        var h01 = -2f * t3 + 3f * t2;
        var h11 = t3 - t2;
        return h00 * v0 + h10 * (dt * b0) + h01 * v1 + h11 * (dt * a1);
    }

    private static Vector4 Hermite(Vector4 v0, Vector4 b0, Vector4 v1, Vector4 a1, float t, float dt)
    {
        var t2 = t * t;
        var t3 = t2 * t;
        var h00 = 2f * t3 - 3f * t2 + 1f;
        var h10 = t3 - 2f * t2 + t;
        var h01 = -2f * t3 + 3f * t2;
        var h11 = t3 - t2;
        return h00 * v0 + h10 * (dt * b0) + h01 * v1 + h11 * (dt * a1);
    }
}

using System.Buffers;
using System.Numerics;

namespace FuFuVrm;

/// <summary>
/// Keyframe animation sampler supporting standard glTF 2.0 node channels (TRS and morph weights)
/// and VRMC_vrm_animation semantic channels: humanoid retargeting, expression weights
/// (<c>translation.x</c> of expression nodes), and lookAt direction (local rotation of the lookAt node).
/// </summary>
public static class AnimationSampler
{
    /// <summary>
    /// Samples <paramref name="clip"/> into <paramref name="pose"/>.
    /// </summary>
    /// <param name="diagnostics">
    /// Optional sink for skipped-channel diagnostics (missing humanoid bone, missing expression,
    /// cross-character raw node binding in a VRMA clip, ...). Passing null keeps the fast path allocation-free.
    /// </param>
    public static void SampleInto(
        AvatarPose pose,
        VrmAnimationClip clip,
        float timeSeconds,
        bool loop = true,
        float blendWeight = 1f,
        ICollection<VrmDiagnostic>? diagnostics = null)
    {
        ArgumentNullException.ThrowIfNull(pose);
        ArgumentNullException.ThrowIfNull(clip);
        if (!float.IsFinite(timeSeconds) || !float.IsFinite(blendWeight)) return;
        blendWeight = Math.Clamp(blendWeight, 0f, 1f);
        if (blendWeight <= 1e-4f || clip.Channels.Count == 0) return;

        var t = clip.Duration > 1e-5f
            ? (loop ? ((timeSeconds % clip.Duration) + clip.Duration) % clip.Duration : Math.Clamp(timeSeconds, 0f, clip.Duration))
            : 0f;

        var hasLookAt = false;
        var lookAtYaw = 0f;
        var lookAtPitch = 0f;

        foreach (var ch in clip.Channels)
        {
            if (ch.InputTimes.Length == 0 || ch.OutputValues.Length == 0)
            {
                Report(diagnostics, "anim_empty_sampler", $"Channel for node {ch.TargetNodeIndex} has no keyframes.", ch.TargetNodeIndex);
                continue;
            }

            var stride = ch.ComponentStride;
            var factor = ch.Interpolation == VrmAnimationInterpolation.CubicSpline ? 3 : 1;
            if (stride <= 0 || (long)stride * ch.InputTimes.Length * factor != ch.OutputValues.Length)
            {
                Report(diagnostics, "invalid_animation_layout", "Sampler output size does not match times and stride.", ch.TargetNodeIndex);
                continue;
            }
            FindKeyframeSpan(ch.InputTimes, t, out var i0, out var i1, out var alpha, out var dt);

            var kind = ch.Kind;
            if (kind == VrmAnimationChannelKind.Node && ch.TargetHumanoidBone is not null)
                kind = VrmAnimationChannelKind.Humanoid;

            switch (kind)
            {
                case VrmAnimationChannelKind.Expression:
                {
                    if (string.IsNullOrWhiteSpace(ch.ExpressionName))
                    {
                        Report(diagnostics, "expression_channel_without_name", "Expression channel has no target expression name.", ch.TargetNodeIndex);
                        break;
                    }

                    if (!pose.Document.Expressions.ContainsKey(ch.ExpressionName))
                    {
                        Report(diagnostics, "unmapped_expression",
                            $"Expression '{ch.ExpressionName}' is not declared by the target document; channel skipped.", ch.TargetNodeIndex);
                        break;
                    }

                    var sampled = SampleTranslationX(ch, i0, i1, alpha, dt);
                    if (!float.IsFinite(sampled)) break;
                    var value = Math.Clamp(sampled, 0f, 1f);
                    var current = pose.GetAnimationExpressionWeight(ch.ExpressionName);
                    if (!float.IsFinite(current)) current = 0f;
                    var nextWeight = current + (value - current) * blendWeight;
                    if (float.IsFinite(nextWeight))
                        pose.SetAnimationExpressionWeight(ch.ExpressionName, nextWeight);
                    break;
                }

                case VrmAnimationChannelKind.LookAt:
                {
                    if (ch.Path != VrmAnimationPath.Rotation || stride < 4)
                    {
                        Report(diagnostics, "lookat_channel_not_rotation",
                            "VRMA lookAt channel must be a rotation channel; channel skipped.", ch.TargetNodeIndex);
                        break;
                    }

                    var q = SampleQuaternion(ch, i0, i1, alpha, dt);
                    if (!VrmMath.IsRotation(q)) break;
                    var direction = Vector3.Transform(Vector3.UnitZ, q);
                    if (!VrmMath.IsFinite(direction)) break;
                    lookAtYaw = MathF.Atan2(direction.X, direction.Z) * VrmMath.RadToDeg;
                    lookAtPitch = MathF.Atan2(direction.Y, MathF.Sqrt(direction.X * direction.X + direction.Z * direction.Z)) * VrmMath.RadToDeg;
                    if (!float.IsFinite(lookAtYaw) || !float.IsFinite(lookAtPitch)) break;
                    hasLookAt = true;
                    break;
                }

                case VrmAnimationChannelKind.Humanoid:
                {
                    if (ch.TargetHumanoidBone is not { } bone)
                    {
                        Report(diagnostics, "humanoid_channel_without_bone",
                            "Humanoid channel has no bone tag; channel skipped.", ch.TargetNodeIndex);
                        break;
                    }

                    if (!pose.Document.TryGetHumanoidNode(bone, out var mappedNode))
                    {
                        Report(diagnostics, "unmapped_humanoid",
                            $"Target document has no {bone} humanoid binding; channel '{ch.Path}' from source node '{ch.SourceNodeName}' (#{ch.TargetNodeIndex}) skipped.",
                            ch.TargetNodeIndex);
                        break;
                    }

                    if (mappedNode < 0 || mappedNode >= pose.Document.Nodes.Count) break;
                    if (clip.IsVrma && ch.Path != VrmAnimationPath.Rotation &&
                        !(ch.Path == VrmAnimationPath.Translation && bone == HumanoidBone.Hips))
                    {
                        Report(diagnostics, "unsupported_vrma_humanoid_path", $"Ignored {ch.Path} on {bone}.", ch.TargetNodeIndex);
                        break;
                    }
                    // Embedded tracks already use the target's local space. Across rigs use the
                    // rest metadata baked into each humanoid track, including standalone clips.
                    var source = ReferenceEquals(clip.SourceDocument, pose.Document) ? null : clip;
                    ApplyNodeChannel(pose, ch, mappedNode, i0, i1, alpha, dt, stride, blendWeight, diagnostics, source);
                    break;
                }

                default:
                {
                    var nodeIdx = ch.TargetNodeIndex;
                    if (nodeIdx < 0 || nodeIdx >= pose.Document.Nodes.Count)
                    {
                        Report(diagnostics, "node_channel_out_of_range",
                            $"Channel targets node {nodeIdx}, outside the target document's {pose.Document.Nodes.Count} nodes; channel skipped.",
                            nodeIdx);
                        break;
                    }

                    // A VRMA node index belongs to the clip's source skeleton. Never apply it as a bare
                    // index to another character; these channels need humanoid/expression/lookAt semantics.
                    if (clip.IsVrma && !ReferenceEquals(clip.SourceDocument, pose.Document))
                    {
                        Report(diagnostics, "cross_character_node_channel",
                            $"VRMA raw node channel (node #{nodeIdx} '{ch.SourceNodeName}', path {ch.Path}) has no semantic binding for the target document; skipped to avoid naked-index misbinding.",
                            nodeIdx);
                        break;
                    }

                    ApplyNodeChannel(pose, ch, nodeIdx, i0, i1, alpha, dt, stride, blendWeight, diagnostics);
                    break;
                }
            }
        }

        if (hasLookAt)
            pose.ApplyAnimationLookAtDegrees(lookAtYaw, lookAtPitch, blendWeight);
    }

    private static void ApplyNodeChannel(
        AvatarPose pose,
        VrmAnimationChannel ch,
        int nodeIdx,
        int i0,
        int i1,
        float alpha,
        float dt,
        int stride,
        float blendWeight,
        ICollection<VrmDiagnostic>? diagnostics,
        VrmAnimationClip? source = null)
    {
        var flipForward = (ch.SourceSpecVersion == VrmSpecVersion.Vrm0) != (pose.Document.Metadata.SpecVersion == VrmSpecVersion.Vrm0);
        switch (ch.Path)
        {
            case VrmAnimationPath.Translation when stride >= 3:
            {
                var v = SampleVec3(ch, i0, i1, alpha, dt);
                if (!VrmMath.IsFinite(v)) break;
                if (source is not null && ch.TargetHumanoidBone == HumanoidBone.Hips)
                {
                    var hasHeight = ch.SourceHipsHeight > 1e-3f && pose.RestHipsHeight > 1e-3f;
                    var ratio = hasHeight ? pose.RestHipsHeight / ch.SourceHipsHeight : 1f;
                    var axis = flipForward ? new Vector3(-1, 1, -1) : Vector3.One;
                    if (hasHeight && source.SourceHipsParent is { } fromParent && pose.InverseRestHipsParent is { } intoParent)
                    {
                        // A file VRMA track drives the normalized hips position, not a displacement
                        // on top of the target's rest X/Z. Exclude live root transforms on both sides.
                        var position = Vector3.Transform(v, fromParent) * axis * ratio;
                        v = Vector3.Transform(position, intoParent);
                    }
                    else
                    {
                        // Standalone channels and degenerate rigs only have rest-relative metadata.
                        var delta = Vector3.Transform(v - ch.SourceRestLocalTranslation, ch.SourceRestParentWorldRotation);
                        var inverse = Quaternion.Inverse(pose.GetRestParentWorldRotation(nodeIdx));
                        v = pose.Document.Nodes[nodeIdx].LocalTranslation + Vector3.Transform(delta * axis * ratio, inverse);
                    }
                }
                var current = pose.LocalTranslations[nodeIdx];
                var blended = VrmMath.IsFinite(current) ? Vector3.Lerp(current, v, blendWeight) : v;
                if (VrmMath.IsFinite(blended)) pose.LocalTranslations[nodeIdx] = blended;
                break;
            }
            case VrmAnimationPath.Scale when stride >= 3:
            {
                var v = SampleVec3(ch, i0, i1, alpha, dt);
                if (!VrmMath.IsFinite(v)) break;
                var current = pose.LocalScales[nodeIdx];
                var blended = VrmMath.IsFinite(current) ? Vector3.Lerp(current, v, blendWeight) : v;
                if (VrmMath.IsFinite(blended)) pose.LocalScales[nodeIdx] = blended;
                break;
            }
            case VrmAnimationPath.Rotation when stride >= 4:
            {
                var q = SampleQuaternion(ch, i0, i1, alpha, dt);
                if (!VrmMath.IsRotation(q)) break;
                if (source is not null)
                {
                    var delta = VrmMath.SafeNormalize(ch.SourceRestParentWorldRotation * q * Quaternion.Inverse(ch.SourceRestWorldRotation));
                    if (flipForward) delta = new Quaternion(-delta.X, delta.Y, -delta.Z, delta.W);
                    q = VrmMath.SafeNormalize(Quaternion.Inverse(pose.GetRestParentWorldRotation(nodeIdx)) *
                        delta * pose.GetRestWorldRotation(nodeIdx));
                }
                var current = pose.LocalRotations[nodeIdx];
                var blended = VrmMath.IsRotation(current)
                    ? VrmMath.SafeNormalize(Quaternion.Slerp(current, q, blendWeight))
                    : q;
                if (VrmMath.IsRotation(blended)) pose.LocalRotations[nodeIdx] = blended;
                break;
            }
            case VrmAnimationPath.Weights:
            {
                var meshIndex = pose.Document.Nodes[nodeIdx].MeshIndex;
                if (meshIndex < 0 || meshIndex >= pose.Document.Meshes.Count)
                {
                    Report(diagnostics, "weights_channel_without_mesh",
                        $"Weights channel targets node {nodeIdx} which has no mesh; channel skipped.", nodeIdx);
                    break;
                }

                if (stride <= 0)
                {
                    Report(diagnostics, "weights_channel_invalid_stride",
                        $"Weights channel for mesh {meshIndex} has an invalid component stride ({stride}); channel skipped.", nodeIdx);
                    break;
                }

                float[]? pooled = null;
                Span<float> sampled = stride <= 128 ? stackalloc float[stride] : (pooled = ArrayPool<float>.Shared.Rent(stride)).AsSpan(0, stride);
                try
                {
                    SampleWeights(ch, i0, i1, alpha, dt, sampled);
                    pose.SetAnimationMorphWeights(meshIndex, sampled, blendWeight);
                }
                finally
                {
                    if (pooled is not null) ArrayPool<float>.Shared.Return(pooled);
                }
                break;
            }
            default:
                Report(diagnostics, "channel_invalid_stride",
                    $"Channel path {ch.Path} has stride {stride}; channel skipped.", nodeIdx);
                break;
        }
    }

    private static void Report(ICollection<VrmDiagnostic>? diagnostics, string code, string message, int nodeIndex)
    {
        diagnostics?.Add(new VrmDiagnostic(code, message, VrmDiagnosticLevel.Warning, nodeIndex));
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
            if (o1 + 8 >= vals.Length) return ReadVec3(vals, Math.Min(o0 + 3, Math.Max(0, vals.Length - 3)));
            var v0 = ReadVec3(vals, o0 + 3);
            var outTan0 = ReadVec3(vals, o0 + 6);
            var inTan1 = ReadVec3(vals, o1 + 0);
            var v1 = ReadVec3(vals, o1 + 3);
            return Hermite(v0, outTan0, v1, inTan1, alpha, dt);
        }

        var a = ReadVec3(vals, i0 * 3);
        if (ch.Interpolation == VrmAnimationInterpolation.Step || i0 == i1) return a;
        var b = ReadVec3(vals, i1 * 3);
        return Vector3.Lerp(a, b, float.IsFinite(alpha) ? alpha : 0f);
    }

    private static Quaternion SampleQuaternion(VrmAnimationChannel ch, int i0, int i1, float alpha, float dt)
    {
        var vals = ch.OutputValues;
        if (ch.Interpolation == VrmAnimationInterpolation.CubicSpline)
        {
            var o0 = i0 * 12;
            var o1 = i1 * 12;
            if (o1 + 11 >= vals.Length) return ReadQuat(vals, Math.Min(o0 + 4, Math.Max(0, vals.Length - 4)));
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
        return VrmMath.SafeNormalize(Quaternion.Slerp(qa, qb, float.IsFinite(alpha) ? alpha : 0f));
    }

    /// <summary>VRMA expression weight channel: samples <c>translation.x</c> component-wise.</summary>
    private static float SampleTranslationX(VrmAnimationChannel ch, int i0, int i1, float alpha, float dt)
    {
        var vals = ch.OutputValues;
        var components = ch.ComponentStride > 0 ? ch.ComponentStride : 3;
        if (ch.Interpolation == VrmAnimationInterpolation.CubicSpline)
        {
            var keyStride = components * 3;
            var o0 = i0 * keyStride;
            var o1 = i1 * keyStride;
            if (o1 + keyStride - 1 >= vals.Length)
            {
                var fallback = Math.Min(o0 + components, vals.Length - 1);
                return fallback >= 0 ? vals[fallback] : 0f;
            }
            var p0 = vals[o0 + components];
            var outTan0 = vals[o0 + components * 2];
            var inTan1 = vals[o1];
            var p1 = vals[o1 + components];
            return HermiteScalar(p0, outTan0, p1, inTan1, alpha, dt);
        }

        var a = i0 * components < vals.Length ? vals[i0 * components] : 0f;
        if (ch.Interpolation == VrmAnimationInterpolation.Step || i0 == i1) return a;
        var b = i1 * components < vals.Length ? vals[i1 * components] : a;
        return a + (b - a) * (float.IsFinite(alpha) ? alpha : 0f);
    }

    private static void SampleWeights(VrmAnimationChannel ch, int i0, int i1, float alpha, float dt, Span<float> dst)
    {
        var vals = ch.OutputValues;
        var stride = dst.Length;
        if (ch.Interpolation == VrmAnimationInterpolation.CubicSpline)
        {
            var o0 = i0 * stride * 3;
            var o1 = i1 * stride * 3;
            if (o1 + stride * 3 - 1 >= vals.Length)
            {
                for (var k = 0; k < stride; k++)
                {
                    var idx = o0 + stride + k;
                    var raw = idx < vals.Length ? vals[idx] : 0f;
                    dst[k] = float.IsFinite(raw) ? raw : 0f;
                }
                return;
            }
            var t2 = alpha * alpha;
            var t3 = t2 * alpha;
            var h00 = 2f * t3 - 3f * t2 + 1f;
            var h10 = t3 - 2f * t2 + alpha;
            var h01 = -2f * t3 + 3f * t2;
            var h11 = t3 - t2;
            for (var k = 0; k < stride; k++)
            {
                var v0 = vals[o0 + stride + k];
                var b0 = vals[o0 + stride * 2 + k];
                var a1 = vals[o1 + k];
                var v1 = vals[o1 + stride + k];
                dst[k] = h00 * v0 + h10 * (dt * b0) + h01 * v1 + h11 * (dt * a1);
            }
            return;
        }

        var base0 = i0 * stride;
        var base1 = i1 * stride;
        for (var k = 0; k < stride; k++)
        {
            var a = base0 + k < vals.Length ? vals[base0 + k] : 0f;
            if (ch.Interpolation == VrmAnimationInterpolation.Step || i0 == i1)
            {
                dst[k] = a;
            }
            else
            {
                var b = base1 + k < vals.Length ? vals[base1 + k] : a;
                dst[k] = a + (b - a) * alpha;
            }
        }
    }

    private static Vector3 ReadVec3(float[] vals, int offset) =>
        offset >= 0 && offset + 2 < vals.Length ? new Vector3(vals[offset], vals[offset + 1], vals[offset + 2]) : Vector3.Zero;

    private static Vector4 ReadVec4(float[] vals, int offset) =>
        offset >= 0 && offset + 3 < vals.Length ? new Vector4(vals[offset], vals[offset + 1], vals[offset + 2], vals[offset + 3]) : Vector4.UnitW;

    private static Quaternion ReadQuat(float[] vals, int offset) =>
        offset >= 0 && offset + 3 < vals.Length
            ? VrmMath.SafeNormalize(new Quaternion(vals[offset], vals[offset + 1], vals[offset + 2], vals[offset + 3]))
            : Quaternion.Identity;

    private static float HermiteScalar(float v0, float b0, float v1, float a1, float t, float dt)
    {
        var t2 = t * t;
        var t3 = t2 * t;
        var h00 = 2f * t3 - 3f * t2 + 1f;
        var h10 = t3 - 2f * t2 + t;
        var h01 = -2f * t3 + 3f * t2;
        var h11 = t3 - t2;
        return h00 * v0 + h10 * (dt * b0) + h01 * v1 + h11 * (dt * a1);
    }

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

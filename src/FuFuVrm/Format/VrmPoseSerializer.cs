using System.Numerics;
using System.Text.Json;

namespace FuFuVrm;

/// <summary>
/// Serializes and parses VRM humanoid poses as JSON (compatible with UniVRM's VRM10Viewer PastePose
/// <c>Vrm10PoseLoader</c> JSON and simple bone-quaternion dictionaries).
/// </summary>
public static class VrmPoseSerializer
{
    public static string ExportPoseJson(AvatarPose pose)
    {
        ArgumentNullException.ThrowIfNull(pose);
        var rotations = new SortedDictionary<string, float[]>(StringComparer.Ordinal);
        float[]? hipsPos = null;
        foreach (var (bone, nodeIdx) in pose.Document.HumanoidBones)
        {
            if ((uint)nodeIdx >= (uint)pose.LocalRotations.Length) continue;
            var key = HumanoidBoneNames.ToVrmCamelCase(bone);
            // Export normalized world delta relative to rest pose so pose pastes across different rigs.
            var restLocal = pose.Document.Nodes[nodeIdx].LocalRotation;
            var delta = VrmMath.SafeNormalize(Quaternion.Inverse(restLocal) * pose.LocalRotations[nodeIdx]);
            rotations[key] = [delta.X, delta.Y, delta.Z, delta.W];
            if (bone == HumanoidBone.Hips)
            {
                var t = pose.LocalTranslations[nodeIdx];
                hipsPos = [t.X, t.Y, t.Z];
            }
        }

        var expressions = new SortedDictionary<string, float>(StringComparer.Ordinal);
        foreach (var key in pose.Document.Expressions.Keys)
        {
            var w = pose.GetResolvedExpressionWeight(key);
            if (w > 1e-3f) expressions[key] = w;
        }

        return JsonSerializer.Serialize(new
        {
            format = "vrm-pose-v1",
            humanoid = new
            {
                rotations,
                hipsPosition = hipsPos
            },
            expressions
        }, new JsonSerializerOptions { WriteIndented = true });
    }

    /// <summary>
    /// Parses a pose JSON (UniVRM <c>Vrm10PoseLoader</c> style or simple <c>{ "bone": [x,y,z,w] }</c>)
    /// into a single-frame retargetable <see cref="VrmAnimationClip"/>.
    /// </summary>
    public static VrmAnimationClip ParsePoseClip(string json, string clipName = "Pasted Pose")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("Pose JSON root must be an object.");

        var channels = new List<VrmAnimationChannel>();
        float[] zeroTime = [0f];

        JsonElement rotSource = root;
        if (root.TryGetProperty("humanoid", out var humanoid) && humanoid.ValueKind == JsonValueKind.Object)
        {
            if (humanoid.TryGetProperty("rotations", out var rots) && rots.ValueKind == JsonValueKind.Object)
                rotSource = rots;
            else if (humanoid.TryGetProperty("bones", out var bones) && bones.ValueKind == JsonValueKind.Object)
                rotSource = bones;
            else
                rotSource = humanoid;
        }
        else if (root.TryGetProperty("rotations", out var topRots) && topRots.ValueKind == JsonValueKind.Object)
        {
            rotSource = topRots;
        }

        foreach (var prop in rotSource.EnumerateObject())
        {
            if (!HumanoidBoneNames.TryParse(prop.Name, out var bone)) continue;
            if (!TryReadQuaternion(prop.Value, out var q)) continue;
            q = VrmMath.SafeNormalize(q);
            channels.Add(new VrmAnimationChannel
            {
                TargetHumanoidBone = bone,
                Kind = VrmAnimationChannelKind.Humanoid,
                SourceNodeName = prop.Name,
                Path = VrmAnimationPath.Rotation,
                Interpolation = VrmAnimationInterpolation.Step,
                InputTimes = zeroTime,
                OutputValues = [q.X, q.Y, q.Z, q.W],
                ComponentStride = 4,
                SourceRestLocalRotation = Quaternion.Identity,
                SourceRestWorldRotation = Quaternion.Identity,
                SourceRestParentWorldRotation = Quaternion.Identity,
                SourceSpecVersion = VrmSpecVersion.Vrm1
            });
        }

        if (root.TryGetProperty("expressions", out var exprs) && exprs.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in exprs.EnumerateObject())
            {
                if (prop.Value.ValueKind == JsonValueKind.Number && prop.Value.TryGetSingle(out var w) && float.IsFinite(w))
                {
                    channels.Add(new VrmAnimationChannel
                    {
                        Kind = VrmAnimationChannelKind.Expression,
                        ExpressionName = prop.Name,
                        SourceNodeName = prop.Name,
                        Path = VrmAnimationPath.Translation,
                        Interpolation = VrmAnimationInterpolation.Step,
                        InputTimes = zeroTime,
                        OutputValues = [Math.Clamp(w, 0f, 1f), 0f, 0f],
                        ComponentStride = 3
                    });
                }
            }
        }

        if (channels.Count == 0)
            throw new InvalidDataException("Pose JSON did not contain any recognized humanoid bone rotations or expressions.");

        return new VrmAnimationClip
        {
            Name = clipName,
            Duration = 0.01f,
            Channels = channels,
            IsVrma = true
        };
    }

    private static bool TryReadQuaternion(JsonElement el, out Quaternion q)
    {
        q = Quaternion.Identity;
        if (el.ValueKind == JsonValueKind.Array && el.GetArrayLength() == 4)
        {
            if (el[0].TryGetSingle(out var x) && el[1].TryGetSingle(out var y) &&
                el[2].TryGetSingle(out var z) && el[3].TryGetSingle(out var w) &&
                float.IsFinite(x) && float.IsFinite(y) && float.IsFinite(z) && float.IsFinite(w))
            {
                q = new Quaternion(x, y, z, w);
                return true;
            }
            return false;
        }

        if (el.ValueKind == JsonValueKind.Object)
        {
            if (el.TryGetProperty("rotation", out var nested))
                return TryReadQuaternion(nested, out q);
            if (el.TryGetProperty("x", out var ex) && el.TryGetProperty("y", out var ey) &&
                el.TryGetProperty("z", out var ez) && el.TryGetProperty("w", out var ew) &&
                ex.TryGetSingle(out var x) && ey.TryGetSingle(out var y) &&
                ez.TryGetSingle(out var z) && ew.TryGetSingle(out var w))
            {
                q = new Quaternion(x, y, z, w);
                return true;
            }
        }
        return false;
    }
}

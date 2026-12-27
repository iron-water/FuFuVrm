using System.Numerics;
using FuFuVrm.Avalonia;

namespace FuFuVrm.Preview;

/// <summary>Viewer-only choices. None of these are added to a character's authored slots or saved.</summary>
internal sealed record Motion(string Label, VrmAnimationClip? Clip, bool Idle = false);

internal static class Showcase
{
    internal static readonly Motion Original = new("原始姿态", null);

    internal static (string? Model, string? Motion) SelectFiles(IEnumerable<string> paths)
    {
        string? model = null, motion = null;
        foreach (var path in paths)
        {
            switch (Path.GetExtension(path).ToLowerInvariant())
            {
                case ".vrm" or ".glb" or ".json" when model is null: model = Path.GetFullPath(path); break;
                case ".vrma" when motion is null: motion = Path.GetFullPath(path); break;
                default: throw new InvalidDataException("请选择一个角色（VRM、GLB 或 JSON），可同时附带一个 VRMA 动作。");
            }
        }
        if (model is null && motion is null) throw new InvalidDataException("未找到可读取的本地文件。");
        return (model, motion);
    }

    // Keep full loader diagnostics in the capture CLI. Projected windows should never display
    // stack traces, account names, local paths or error text supplied by a malformed document.
    internal static string OpenError(Exception error) => error switch
    {
        FileNotFoundException or DirectoryNotFoundException => "找不到文件，请检查文件位置。",
        UnauthorizedAccessException => "没有读取此文件的权限。",
        IOException => "文件暂时无法读取，请检查文件是否完整。",
        _ => "无法读取角色或动作，请检查文件格式和角色兼容性。"
    };

    internal static (CharacterController Character, ViewLoadReport Report) LoadModel(string path)
    {
        var source = Path.GetExtension(path).Equals(".json", StringComparison.OrdinalIgnoreCase)
            ? new PreviewSource(null, path) : new PreviewSource(path, null);
        if (!File.Exists(path)) throw new FileNotFoundException();
        if (!source.TryLoad(out var character, out var report, out var error))
            throw new InvalidDataException(error);
        return (character!, report);
    }

    internal static Motion LoadMotion(string path, VrmDocument target)
    {
        var clips = VrmLoader.LoadAnimationsFromFile(path);
        // A renamed GLB must not silently bind its raw node indices to the displayed character.
        var clip = clips.FirstOrDefault(c => c.IsVrma && c.Channels.Any(ch => ch.Kind switch
        {
            VrmAnimationChannelKind.Humanoid => ch.TargetHumanoidBone is { } bone && target.HumanoidBones.ContainsKey(bone),
            VrmAnimationChannelKind.Expression => target.Expressions.ContainsKey(ch.ExpressionName),
            VrmAnimationChannelKind.LookAt => target.HumanoidBones.ContainsKey(HumanoidBone.Head) || target.LookAt.ExpressionMode,
            _ => false
        }));
        if (clip is null) throw new InvalidDataException("此文件没有适用于当前角色的 VRMA 轨道。");
        return new Motion(Path.GetFileNameWithoutExtension(path), clip);
    }

    internal static Motion[] Motions(CharacterController character)
    {
        var choices = new List<Motion>();
        if (RelaxedPose(character.Runtime.Document) is { } pose) choices.Add(new("自然站姿", pose, Idle: true));
        choices.Add(Original);
        foreach (var (name, clip) in character.RegisteredSlots)
            if (clip.Channels.Count > 0) choices.Add(new(name, clip));
        return choices.ToArray();
    }

    internal static void Start(CharacterController character, Motion motion, float yaw)
    {
        var runtime = character.Runtime;
        var pose = runtime.Pose;
        runtime.Locomotion.Reset();
        pose.RootPosition = Vector3.Zero;
        character.SetFacingYawDegrees(yaw, immediate: true);
        // A recorded animation owns the face and torso. Clear the previous output and sample
        // frame zero without advancing a second clock or freezing an old blink on the rest pose.
        runtime.EnableAutoBlink = motion.Idle;
        runtime.EnableSubtleBreathing = motion.Idle;
        character.MotionMixer.Clear();
        character.MotionMixer.CrossFadeBase(motion.Clip, 0);
        pose.ClearExpressions();
        pose.ResetToRestPose();
        character.MotionMixer.StepAndApply(pose, 0);
        pose.ResolveMorphWeights();
        runtime.SpringBones.Initialize(pose);
    }

    // Point each upper arm down in the default front-facing pose. Work in the parent frame, not
    // around a hard-coded local axis: exporters can roll bones and VRM 0/1 face opposite ways.
    private static VrmAnimationClip? RelaxedPose(VrmDocument document)
    {
        var pose = new AvatarPose(document);
        var channels = new List<VrmAnimationChannel>(4);
        void Lower(HumanoidBone joint, HumanoidBone end, float side, float forward)
        {
            if (!document.TryGetHumanoidNode(joint, out var index) || !pose.TryGetHumanoidWorldPosition(end, out var tip)) return;
            var parent = document.Nodes[index].ParentIndex;
            if (!Matrix4x4.Invert(parent < 0 ? pose.RootTransform : pose.WorldMatrices[parent], out var inv)) return;
            var axis = tip - pose.GetNodeWorldPosition(index);
            if (axis.LengthSquared() < 1e-8f) return;
            var oldAxis = Vector3.TransformNormal(axis, inv);
            var newAxis = Vector3.TransformNormal(new Vector3(side, -1f, forward), inv);
            var q = VrmMath.SafeNormalize(VrmMath.FromToRotation(oldAxis, newAxis) * pose.LocalRotations[index]);
            channels.Add(new VrmAnimationChannel
            {
                TargetNodeIndex = index, Path = VrmAnimationPath.Rotation, ComponentStride = 4,
                InputTimes = [0], OutputValues = [q.X, q.Y, q.Z, q.W]
            });
            pose.LocalRotations[index] = q;
            pose.EvaluateWorldMatrices();
        }
        Lower(HumanoidBone.LeftUpperArm, HumanoidBone.LeftLowerArm, .30f, -.08f);
        Lower(HumanoidBone.RightUpperArm, HumanoidBone.RightLowerArm, -.30f, -.08f);
        Lower(HumanoidBone.LeftLowerArm, HumanoidBone.LeftHand, .17f, .32f);
        Lower(HumanoidBone.RightLowerArm, HumanoidBone.RightHand, -.17f, .32f);
        return channels.Count == 4 ? new VrmAnimationClip { Name = "Display stance", Channels = channels } : null;
    }
}

/// <summary>Measure the visible character at a change of subject or pose, never on each frame.
/// Shoes, hats, hair and non-humanoid GLBs do not have reliable skeleton bounds.</summary>
internal readonly record struct DisplayBounds(Vector3 Min, Vector3 Max)
{
    internal static DisplayBounds Measure(AvatarPose pose)
    {
        var doc = pose.Document;
        var min = new Vector3(float.PositiveInfinity);
        var max = new Vector3(float.NegativeInfinity);
        foreach (var node in doc.Nodes)
        {
            if ((uint)node.MeshIndex >= doc.Meshes.Count) continue;
            var world = pose.WorldMatrices[node.Index];
            Matrix4x4[]? palette = null;
            if ((uint)node.SkinIndex < doc.Skins.Count)
            {
                palette = new Matrix4x4[doc.Skins[node.SkinIndex].JointNodeIndices.Length];
                pose.ComputeSkinningMatrices(node.SkinIndex, palette);
            }
            foreach (var primitive in doc.Meshes[node.MeshIndex].Primitives)
            for (var i = 0; i < primitive.Positions.Length; i++)
            {
                var p = primitive.Positions[i];
                var point = Vector3.Transform(p, world);
                if (palette is not null && i < primitive.JointWeights.Length && i < primitive.JointIndices.Length / 4)
                {
                    var sum = Vector3.Zero;
                    var weight = 0f;
                    for (var j = 0; j < 4; j++)
                    {
                        var w = primitive.JointWeights[i][j];
                        var index = primitive.JointIndices[4 * i + j];
                        if (w <= 0 || index >= palette.Length) continue;
                        sum += Vector3.Transform(p, palette[index]) * w;
                        weight += w;
                    }
                    if (weight > 0) point = sum / weight;
                }
                if (!VrmMath.IsFinite(point)) continue;
                min = Vector3.Min(min, point);
                max = Vector3.Max(max, point);
            }
        }
        if (max.Y - min.Y < .001f) (min, max) = CharacterHitTester.ComputeSkeletonWorldBounds(pose);
        return new(min, max);
    }

    internal void Frame(StageCamera camera, AvatarPose pose, AvatarFramingMode framing, float aspect)
    {
        aspect = Math.Max(.1f, aspect);
        var size = Max - Min;
        var target = (Min + Max) * .5f;
        var span = 1.18f * Math.Max(size.Y, size.X / aspect);
        var depth = MathF.Max(0f, size.Z * .30f);
        if (framing != AvatarFramingMode.FullBody)
        {
            // Keep the crown in view. Use the head's depth rather than centring on long hair.
            if (pose.TryGetHumanoidWorldPosition(HumanoidBone.Head, out var head))
            {
                target.X = head.X;
                target.Z = head.Z;
            }
            span = Math.Max(.325f / aspect, framing == AvatarFramingMode.Bust ? .345f : .62f) * size.Y;
            target.Y = Max.Y - span * .405f;
            depth = 0;
        }
        var distance = span * .5f / MathF.Tan(camera.FieldOfViewDegrees * VrmMath.DegToRad * .5f) + depth;
        camera.SetView(target + new Vector3(0, size.Y * .016f, Math.Clamp(distance, .25f, 15)), target);
    }
}

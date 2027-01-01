using System.Numerics;
using FuFuVrm.Avalonia;

namespace FuFuVrm.Preview;

/// <summary>Viewer-only choices. None of these are added to a character's authored slots or saved.</summary>
internal sealed record Motion(string Label, VrmAnimationClip? Clip = null, CharacterAction? Action = null);

internal static class Showcase
{
    internal static readonly Motion Original = new("原始姿态");

    internal static string Label(CharacterAction action) => action switch
    {
        CharacterAction.Idle => "自然待机",
        CharacterAction.Wave => "挥手",
        CharacterAction.Nod => "点头",
        CharacterAction.ShakeHead => "摇头",
        CharacterAction.Bow => "鞠躬",
        CharacterAction.Think => "思考",
        CharacterAction.Cheer => "欢呼",
        CharacterAction.Shy => "害羞",
        CharacterAction.Present => "介绍",
        CharacterAction.Shrug => "耸肩",
        CharacterAction.Stretch => "伸懒腰",
        CharacterAction.Listen => "倾听",
        CharacterAction.Sit => "坐下",
        _ => action.ToString()
    };

    internal static (string? Model, string? Motion) SelectFiles(IEnumerable<string> paths)
    {
        string? model = null, motion = null;
        foreach (var path in paths)
        {
            switch (Path.GetExtension(path).ToLowerInvariant())
            {
                case ".vrm" or ".glb" or ".gltf" or ".zip" or ".json" when model is null: model = Path.GetFullPath(path); break;
                case ".vrma" or ".bvh" when motion is null: motion = Path.GetFullPath(path); break;
                default: throw new InvalidDataException("请选择一个角色（VRM、GLB、glTF、ZIP 或 JSON），可同时附带一个 VRMA / BVH 动作。");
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
        if (Path.GetExtension(path).Equals(".bvh", StringComparison.OrdinalIgnoreCase))
        {
            var bvhClip = BvhLoader.LoadFromFile(path);
            if (bvhClip.Channels.Count == 0)
                throw new InvalidDataException("此 BVH 文件没有可映射的人形骨骼动作轨道。");
            return new Motion(Path.GetFileNameWithoutExtension(path) + " (BVH)", bvhClip);
        }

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
        var choices = character.Actions.Available.Select(action => new Motion(Label(action), Action: action)).ToList();
        choices.Add(Original);
        foreach (var (name, clip) in character.RegisteredSlots)
            if (clip.Channels.Count > 0) choices.Add(new(name, clip));
        return choices.ToArray();
    }

    internal static bool PlayAll(CharacterController character)
    {
        var actions = character.Actions.Available.Where(action => action != CharacterAction.Idle).ToArray();
        if (!character.Actions.TryPlaySequence(actions)) return false;
        character.Runtime.Locomotion.Stop();
        character.Runtime.EnableAutoBlink = character.Runtime.EnableSubtleBreathing = true;
        return true;
    }

    internal static bool Start(CharacterController character, Motion motion, bool repeat = false, bool initial = false)
    {
        var runtime = character.Runtime;
        var mixer = character.MotionMixer;
        if (motion.Action is { } action)
        {
            if (!character.Actions.TryPlay(action, initial ? 0 : .28f, repeat: repeat)) return false;
            // Cancel any pending input now; let an existing stride settle rather than snapping the legs.
            if (action == CharacterAction.Sit) runtime.Locomotion.Stop();
        }
        else
        {
            if (motion == Original || ReferenceEquals(mixer.ActiveBaseClip, motion.Clip)) mixer.Clear();
            if (motion.Clip is not null) mixer.CrossFadeBase(motion.Clip, initial ? 0 : .28f);
            else runtime.Locomotion.Stop();
        }
        runtime.EnableAutoBlink = runtime.EnableSubtleBreathing = motion.Action.HasValue;

        // Only the first image and the paused rest pose need an immediate sample. All live
        // transitions (including interruptions) continue on the viewport's single clock.
        if (initial || motion == Original)
        {
            var pose = runtime.Pose;
            pose.ClearExpressions();
            pose.ResetToRestPose();
            mixer.StepAndApply(pose, 0);
            pose.EvaluateWorldMatrices();
            pose.ResolveMorphWeights();
            if (initial) runtime.SpringBones.Initialize(pose);
        }
        return true;
    }
}

/// <summary>Measure the subject once at load, before playing any animation. The head and
/// arm reach then provide inexpensive framing anchors for the entire session.</summary>
internal readonly record struct DisplayBounds(Vector3 Min, Vector3 Max, Vector3? RestHead, float ReachTop)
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
        // Include both arm segments plus space for fingers even on rigs without finger bones.
        var top = max.Y;
        void IncludeReach(HumanoidBone upper, HumanoidBone lower, HumanoidBone hand)
        {
            if (!pose.TryGetHumanoidWorldPosition(upper, out var shoulder) ||
                !pose.TryGetHumanoidWorldPosition(lower, out var elbow) ||
                !pose.TryGetHumanoidWorldPosition(hand, out var wrist)) return;
            var y = shoulder.Y + Vector3.Distance(shoulder, elbow) + Vector3.Distance(elbow, wrist) + .09f * (max.Y - min.Y);
            if (float.IsFinite(y)) top = Math.Max(top, y);
        }
        IncludeReach(HumanoidBone.LeftUpperArm, HumanoidBone.LeftLowerArm, HumanoidBone.LeftHand);
        IncludeReach(HumanoidBone.RightUpperArm, HumanoidBone.RightLowerArm, HumanoidBone.RightHand);
        return new(min, max, pose.TryGetHumanoidWorldPosition(HumanoidBone.Head, out var head) ? head : null, top);
    }

    internal void Frame(StageCamera camera, AvatarPose pose, AvatarFramingMode framing, float aspect)
    {
        aspect = Math.Max(.1f, aspect);
        var size = Max - Min;
        var target = (Min + Max) * .5f;
        target.Y = (Min.Y + ReachTop) * .5f;
        var span = 1.12f * Math.Max(ReachTop - Min.Y, size.X / aspect);
        var depth = MathF.Max(0f, size.Z * .30f);
        if (framing != AvatarFramingMode.FullBody)
        {
            span = PortraitSpan(framing, aspect);
            target = PortraitTarget(pose, span);
            depth = 0;
        }
        var distance = span * .5f / MathF.Tan(camera.FieldOfViewDegrees * VrmMath.DegToRad * .5f) + depth;
        camera.SetView(target + new Vector3(0, size.Y * .016f, Math.Clamp(distance, .25f, 15)), target);
    }

    private float PortraitSpan(AvatarFramingMode mode, float aspect) =>
        Math.Max(.325f / aspect, mode == AvatarFramingMode.Bust ? .345f : .62f) * (Max.Y - Min.Y);

    private Vector3 PortraitTarget(AvatarPose pose, float span)
    {
        var target = RestHead ?? (Min + Max) * .5f;
        target.Y = Max.Y - span * .405f;
        if (RestHead is not { } rest || !pose.TryGetHumanoidWorldPosition(HumanoidBone.Head, out var head)) return target;
        // Let small nods and breathing read as movement. Follow larger excursions (bow, sit).
        var delta = head - rest;
        var length = delta.Length();
        var slack = span * .07f;
        return length > slack ? target + delta * (1 - slack / length) : target;
    }

    internal void FollowHead(StageCamera camera, AvatarPose pose, AvatarFramingMode mode, float aspect)
    {
        if (mode == AvatarFramingMode.FullBody || RestHead is null) return;
        var target = PortraitTarget(pose, PortraitSpan(mode, Math.Max(.1f, aspect)));
        var offset = target - camera.Target;
        if (offset.LengthSquared() < 1e-10f) return;
        // Translate the orbit centre and its home by the same amount, keeping the user's zoom and rotation.
        var eye = camera.Eye + offset;
        camera.SetView(camera.HomeEye + offset, target);
        camera.SetView(eye, target, makeHome: false);
    }
}

using System.Numerics;

using FuFuVrm;
using FuFuVrm.Spec;
using FuFuVrm.Humanoid;
using FuFuVrm.SpringBone;

namespace FuFuVrm.Vrma;

/// <summary>Sampled local TRS of one node. A null member means "this clip does not animate that property".</summary>
public readonly record struct VrmaNodePose(Vector3? Translation, Quaternion? Rotation, Vector3? Scale);

/// <summary>
/// Sampled look-at state: <c>VRMC_vrm_animation.lookAt</c> (node + offsetFromHeadBone) plus the raw
/// translation / rotation the clip animates on that node.
/// </summary>
public readonly record struct VrmaLookAtSample(int Node, Vector3 OffsetFromHeadBone, Vector3? Translation, Quaternion? Rotation);

/// <summary>Everything a VRMA clip produces at one point in time.</summary>
public sealed class VrmaPose
{
    private static readonly Dictionary<string, int> EmptyBones = new();

    /// <summary>Sampled (clamped or wrapped) time in seconds.</summary>
    public required double Time { get; init; }

    /// <summary>node index → sampled local TRS, for every node the clip animates.</summary>
    public required IReadOnlyDictionary<int, VrmaNodePose> Nodes { get; init; }

    /// <summary>VRM 1.0 expression key → weight (1:1 with the keys of <see cref="VrmDoc.Expressions"/>).</summary>
    public required IReadOnlyDictionary<string, float> ExpressionWeights { get; init; }

    /// <summary>VRM 1.0 humanoid bone name → node index (shared with the document, may be empty).</summary>
    public IReadOnlyDictionary<string, int> HumanBones { get; init; } = EmptyBones;

    /// <summary>Look-at sample when the document declares <c>lookAt</c>.</summary>
    public VrmaLookAtSample? LookAt { get; init; }

    public bool TryGetNode(int nodeIndex, out VrmaNodePose pose) => Nodes.TryGetValue(nodeIndex, out pose);

    /// <summary>Resolves a humanoid bone name to its node and returns that node's sampled pose.</summary>
    public bool TryGetBone(string boneName, out VrmaNodePose pose)
    {
        ArgumentNullException.ThrowIfNull(boneName);
        pose = default;
        return HumanBones.TryGetValue(boneName, out var node) && Nodes.TryGetValue(node, out pose);
    }

    /// <summary>
    /// Writes every animated property into the skeleton (channels replace the local value, as glTF
    /// defines them as absolute local TRS) and marks the world cache dirty.
    /// </summary>
    public void ApplyTo(Skeleton skeleton)
    {
        ArgumentNullException.ThrowIfNull(skeleton);
        foreach (var (nodeIndex, pose) in Nodes)
        {
            if (nodeIndex < 0 || nodeIndex >= skeleton.Count)
            {
                continue;
            }

            var node = skeleton.Node(nodeIndex);
            if (pose.Translation is { } translation)
            {
                node.LocalPosition = translation;
            }

            if (pose.Rotation is { } rotation)
            {
                node.LocalRotation = rotation;
            }

            if (pose.Scale is { } scale)
            {
                node.LocalScale = scale;
            }
        }

        skeleton.MarkDirty();
    }
}

/// <summary>
/// A sampled VRMA clip: one glTF animation of a <see cref="VrmaDocument"/> plus the expression tracks
/// declared by <c>VRMC_vrm_animation.expressions</c>.
/// <para>
/// Sampling is a pure function of time (no state), so equal times give equal poses.
/// </para>
/// </summary>
public sealed class VrmaClip
{
    private readonly VrmaDocument _document;
    private readonly VrmaAnimation _animation;
    private readonly Dictionary<int, NodeTrack> _nodeTracks = new();
    private readonly List<ExpressionTrack> _expressionTracks = new();

    public VrmaClip(VrmaDocument document, int animationIndex = 0)
    {
        ArgumentNullException.ThrowIfNull(document);
        _document = document;

        if (document.Animations.Count == 0)
        {
            if (animationIndex != 0)
            {
                throw new ArgumentOutOfRangeException(nameof(animationIndex));
            }

            _animation = new VrmaAnimation();
        }
        else
        {
            if (animationIndex < 0 || animationIndex >= document.Animations.Count)
            {
                throw new ArgumentOutOfRangeException(nameof(animationIndex));
            }

            _animation = document.Animations[animationIndex];
        }

        BuildTracks();
    }

    public VrmaDocument Document => _document;

    public VrmaAnimation Animation => _animation;

    public string Name => _animation.Name;

    /// <summary>Seconds: the largest sampler input time of the clip.</summary>
    public double Duration => _animation.Duration;

    /// <summary>Humanoid bone name → node index, taken from the extension.</summary>
    public IReadOnlyDictionary<string, int> HumanBones => _document.HumanBones;

    /// <summary>Expression bindings (presets first, then custom entries) as declared by the extension.</summary>
    public IReadOnlyList<VrmaExpressionBinding> Expressions => _document.Expressions;

    /// <summary>Clamps <paramref name="time"/> into [0, Duration].</summary>
    public double ClampTime(double time) => Duration <= 0.0 ? 0.0 : Math.Clamp(time, 0.0, Duration);

    /// <summary>Wraps <paramref name="time"/> into [0, Duration) — used for looping playback.</summary>
    public double LoopTime(double time)
    {
        var duration = Duration;
        if (duration <= 0.0)
        {
            return 0.0;
        }

        var wrapped = time % duration;
        return wrapped < 0.0 ? wrapped + duration : wrapped;
    }

    /// <summary>Samples the clip at <paramref name="time"/> (clamped to the clip range).</summary>
    public VrmaPose Sample(double time) => SampleCore(ClampTime(time));

    /// <summary>Samples the clip at <paramref name="time"/>, wrapped modulo the duration.</summary>
    public VrmaPose SampleLoop(double time) => SampleCore(LoopTime(time));

    /// <summary>
    /// Key → weight getter view, mirroring UniVRM's Vrm10AnimationInstance.ExpressionMap
    /// (preset keys + custom names; the getter reads the weight at <paramref name="timeProvider"/>).
    /// </summary>
    public IReadOnlyDictionary<VrmaExpressionKey, Func<float>> CreateExpressionMap(Func<double> timeProvider)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        var map = new Dictionary<VrmaExpressionKey, Func<float>>();
        foreach (var track in _expressionTracks)
        {
            var sampler = track.Sampler;
            map[track.Binding.ExpressionKey] = () => sampler.SampleComponent(ClampTime(timeProvider()), 0);
        }

        return map;
    }

    private void BuildTracks()
    {
        // 1) Expression tracks: the first channel whose target node equals expression.node
        //    (VrmAnimationImporter.GetExpression scans animation.channels in order and ignores the path).
        //    That channel is consumed here exactly as the importer removes it from the clip.
        var consumed = new HashSet<int>();
        foreach (var binding in _document.Expressions)
        {
            for (var i = 0; i < _animation.Channels.Count; i++)
            {
                if (_animation.Channels[i].Node != binding.Node)
                {
                    continue;
                }

                _expressionTracks.Add(new ExpressionTrack(binding, _animation.Channels[i].Sampler));
                consumed.Add(i);
                break;
            }
        }

        // 2) Node TRS tracks: first channel per (node, path) wins (glTF: node+path is unique per animation).
        for (var i = 0; i < _animation.Channels.Count; i++)
        {
            if (consumed.Contains(i))
            {
                continue;
            }

            var channel = _animation.Channels[i];
            if (!_nodeTracks.TryGetValue(channel.Node, out var track))
            {
                track = new NodeTrack();
                _nodeTracks[channel.Node] = track;
            }

            switch (channel.Path)
            {
                case VrmaChannelPath.Translation:
                    track.Translation ??= channel.Sampler;
                    break;
                case VrmaChannelPath.Rotation:
                    track.Rotation ??= channel.Sampler;
                    break;
                case VrmaChannelPath.Scale:
                    track.Scale ??= channel.Sampler;
                    break;
            }
        }
    }

    private VrmaPose SampleCore(double time)
    {
        var nodes = new Dictionary<int, VrmaNodePose>(_nodeTracks.Count);
        foreach (var (nodeIndex, track) in _nodeTracks)
        {
            nodes[nodeIndex] = new VrmaNodePose(
                track.Translation?.SampleVector3(time),
                track.Rotation?.SampleRotation(time),
                track.Scale?.SampleVector3(time));
        }

        var weights = new Dictionary<string, float>(_expressionTracks.Count, StringComparer.Ordinal);
        foreach (var track in _expressionTracks)
        {
            weights[track.Binding.Key] = track.Sampler.SampleComponent(time, 0);
        }

        VrmaLookAtSample? lookAt = null;
        if (_document.LookAt is { } lookAtInfo)
        {
            nodes.TryGetValue(lookAtInfo.Node, out var lookAtPose);
            lookAt = new VrmaLookAtSample(lookAtInfo.Node, lookAtInfo.OffsetFromHeadBone, lookAtPose.Translation, lookAtPose.Rotation);
        }

        return new VrmaPose
        {
            Time = time,
            Nodes = nodes,
            ExpressionWeights = weights,
            HumanBones = _document.HumanBones,
            LookAt = lookAt,
        };
    }

    private sealed class NodeTrack
    {
        public VrmaSampler? Translation;
        public VrmaSampler? Rotation;
        public VrmaSampler? Scale;
    }

    private readonly record struct ExpressionTrack(VrmaExpressionBinding Binding, VrmaSampler Sampler);
}

using System.Numerics;

namespace FuFuVrm;

public sealed partial class AvatarDrive
{
    private enum Kind { Bone, Expression, Root, Yaw, Gaze, Contact, Walk }
    private static readonly Channel Walk = new(Kind.Walk, DrivePart.Root);
    private bool _streamWalking;
    private readonly record struct Channel(Kind Kind, DrivePart Part, int Node = -1, string Name = "");
    private readonly record struct Signal(string Source, int Priority, long AtUs, long UntilUs, float Weight, Vector4 Value);
    private static readonly Channel Root = new(Kind.Root, DrivePart.Root);
    private static readonly Channel Yaw = new(Kind.Yaw, DrivePart.Root);
    private static readonly Channel Gaze = new(Kind.Gaze, DrivePart.Gaze);
    private static readonly Channel Left = new(Kind.Contact, DrivePart.LeftLeg);
    private static readonly Channel Right = new(Kind.Contact, DrivePart.RightLeg);
    private Vector3? _leftAnchor, _rightAnchor;

    public static DrivePart RegionOf(HumanoidBone bone) => bone switch
    {
        HumanoidBone.Hips or HumanoidBone.Spine or HumanoidBone.Chest or HumanoidBone.UpperChest => DrivePart.Torso,
        HumanoidBone.Neck or HumanoidBone.Head => DrivePart.Head,
        HumanoidBone.LeftEye or HumanoidBone.RightEye or HumanoidBone.Jaw => DrivePart.Face,
        >= HumanoidBone.LeftShoulder and <= HumanoidBone.LeftHand or
            >= HumanoidBone.LeftThumbMetacarpal and <= HumanoidBone.LeftLittleDistal => DrivePart.LeftArm,
        >= HumanoidBone.RightShoulder and <= HumanoidBone.RightHand or
            >= HumanoidBone.RightThumbMetacarpal and <= HumanoidBone.RightLittleDistal => DrivePart.RightArm,
        >= HumanoidBone.LeftUpperLeg and <= HumanoidBone.LeftToes => DrivePart.LeftLeg,
        >= HumanoidBone.RightUpperLeg and <= HumanoidBone.RightToes => DrivePart.RightLeg,
        _ => DrivePart.None
    };

    private int Route(DriveFrame f)
    {
        var skipped = 0;
        var doc = _runtime.Document;
        if (f.Release != DrivePart.None)
            foreach (var (key, layer) in _layers)
                if ((key.Part & f.Release) != 0) layer.Remove(f.Source);

        void Put(Channel key, Vector4 value)
        {
            if ((key.Part & f.Parts) == 0) { skipped++; return; }
            if (!_layers.TryGetValue(key, out var layer))
            {
                if (_layers.Count >= 256) { skipped++; return; }
                _layers[key] = layer = new Layer();
            }
            layer.Set(new(f.Source, f.Priority, f.AtUs, f.AtUs + f.HoldUs, f.Weight, value));
        }

        foreach (var (bone, rotation) in f.Bones)
        {
            if (!doc.TryGetHumanoidNode(bone, out var index) || (uint)index >= doc.Nodes.Count) { skipped++; continue; }
            var q = Quaternion.Normalize(rotation);
            Put(new(Kind.Bone, RegionOf(bone), index), new(q.X, q.Y, q.Z, q.W));
        }
        foreach (var (name, weight) in f.Expressions)
        {
            if (!doc.Expressions.TryGetValue(name, out var expression)) { skipped++; continue; }
            Put(new(Kind.Expression, DrivePart.Face, Name: expression.Name), new(weight));
        }
        if (f.Walk is { } walk) Put(Walk, new(walk.Velocity, walk.FacingDegrees % 360f));
        if (f.RootWorld is { } r) Put(Root, new(r, 0));
        if (f.YawDegrees is { } yaw) Put(Yaw, new((yaw % 360f) * VrmMath.DegToRad));
        if (f.GazeWorld is { } g) Put(Gaze, new(g, 0));
        if (f.LeftContact is { } l) Put(Left, new(l));
        if (f.RightContact is { } t) Put(Right, new(t));
        return skipped;
    }

    private void ApplyWalking()
    {
        if (_layers.TryGetValue(Walk, out var gait) && gait.HasOwner &&
            (!_layers.TryGetValue(Root, out var root) || gait.Priority > root.Priority) &&
            (!_layers.TryGetValue(Yaw, out var yaw) || gait.Priority > yaw.Priority))
        {
            // Locomotion provides its own acceleration and shortest-arc turn interpolation.
            _streamWalking = true;
            var v = gait.WalkCommand;
            _runtime.Locomotion.SetTarget(new(v.X, 0, v.Z), v.W);
        }
        else if (_streamWalking)
        {
            _runtime.Locomotion.Stop();
            _streamWalking = false;
        }
    }

    internal void ApplyRootAndGaze()
    {
        if (_layers.Count == 0) return;
        var pose = _runtime.Pose;
        if (!_streamWalking && _layers.TryGetValue(Root, out var root))
        {
            // World translation is persistent, not an offset to accumulate on each step or snap back on timeout.
            var v = root.Mix(new(pose.RootPosition, 0), Kind.Root);
            pose.RootPosition = new(v.X, v.Y, v.Z);
        }
        if (!_streamWalking && _layers.TryGetValue(Yaw, out var yaw))
        {
            var forward = _runtime.Document.DefaultForwardYawRadians;
            pose.RootYawRadians = forward + yaw.Mix(new(pose.RootYawRadians - forward), Kind.Yaw).X;
        }
        if (_layers.TryGetValue(Gaze, out var gaze))
        {
            if (!gaze.HasOwner) { _runtime.LookAt.Release(); return; }
            pose.EvaluateWorldMatrices();
            pose.TryGetHumanoidWorldPosition(HumanoidBone.Head, out var head);
            var n = Vector3.Transform(Vector3.UnitZ, Quaternion.CreateFromAxisAngle(Vector3.UnitY, pose.RootYawRadians - pose.Document.DefaultForwardYawRadians));
            var v = gaze.Mix(new(head + n, 0), Kind.Gaze);
            _runtime.LookAt.SetWorldTarget(pose, new(v.X, v.Y, v.Z));
        }
    }

    internal void ApplySkeleton()
    {
        if (_layers.Count == 0) { _leftAnchor = _rightAnchor = null; return; }
        var pose = _runtime.Pose;
        var dirty = false;
        foreach (var (key, layer) in _layers)
        {
            if (key.Kind != Kind.Bone) continue;
            var q = pose.LocalRotations[key.Node];
            var v = layer.Mix(new(q.X, q.Y, q.Z, q.W), key.Kind);
            pose.LocalRotations[key.Node] = VrmMath.SafeNormalize(new(v.X, v.Y, v.Z, v.W));
            dirty = true;
        }
        if (dirty) pose.EvaluateWorldMatrices();
        Contact(Left, ref _leftAnchor, HumanoidBone.LeftUpperLeg, HumanoidBone.LeftLowerLeg, HumanoidBone.LeftFoot);
        Contact(Right, ref _rightAnchor, HumanoidBone.RightUpperLeg, HumanoidBone.RightLowerLeg, HumanoidBone.RightFoot);
    }

    private void Contact(Channel key, ref Vector3? anchor, HumanoidBone thigh, HumanoidBone shin, HumanoidBone foot)
    {
        var doc = _runtime.Document;
        var pose = _runtime.Pose;
        if (!_layers.TryGetValue(key, out var layer) || !doc.TryGetHumanoidNode(thigh, out var a) ||
            !doc.TryGetHumanoidNode(shin, out var b) || !doc.TryGetHumanoidNode(foot, out var c))
        { anchor = null; return; }
        var weight = layer.Mix(Vector4.Zero, Kind.Contact).X;
        if (weight < 0.01f) { anchor = null; return; }
        anchor ??= pose.GetNodeWorldPosition(c);
        var forward = Vector3.Transform(Vector3.UnitZ, Quaternion.CreateFromAxisAngle(Vector3.UnitY, pose.RootYawRadians - pose.Document.DefaultForwardYawRadians));
        TwoBoneIkSolver.SolveChain(pose, a, b, c, anchor.Value, weight,
            key == Left ? ArmSide.Left : ArmSide.Right, pose.GetNodeWorldPosition(a) + forward);
    }

    internal void ApplyExpressions()
    {
        var pose = _runtime.Pose;
        foreach (var (key, layer) in _layers)
            if (key.Kind == Kind.Expression)
                pose.OverrideDriveWeight(key.Name, layer.Mix(new(pose.GetExpressionWeight(key.Name)), key.Kind).X);
    }

    // A separate lease per source and channel lets a high-priority reflex borrow one arm without
    // erasing the lower-priority target. On change of owner, fade from the last displayed sample.
    private sealed class Layer
    {
        private readonly Dictionary<string, Signal> _leases = new(StringComparer.Ordinal);
        private Signal _owner;
        private float _progress;
        private bool _sampled;
        private Vector4 _from, _last, _rootBaseline;
        public bool HasOwner => _owner.Source is not null;
        public int Priority => HasOwner ? _owner.Priority : -1;
        public Vector4 WalkCommand => new(_owner.Value.X * _owner.Weight, 0, _owner.Value.Z * _owner.Weight, _owner.Value.W);
        public void Set(Signal signal) => _leases[signal.Source] = signal;
        public void Remove(string source) => _leases.Remove(source);
        public void Clear()
        {
            _leases.Clear();
            // The next turn may reuse the same source before another simulation step. It is a
            // new owner even then, so blend from the last visible value, not from its next target.
            if (!HasOwner) return;
            _from = _last;
            _owner = default;
            _progress = 0;
            _rootBaseline = _last;
        }
        public bool ExpiredBefore(long deadlineUs, float gap)
        {
            foreach (var lease in _leases.Values)
                if (lease.UntilUs > deadlineUs) return false;
            return gap >= ReleaseSeconds;
        }

        public bool Select(long timeUs, float dt)
        {
            Signal best = default;
            foreach (var (source, value) in _leases)
            {
                if (value.UntilUs <= timeUs) { _leases.Remove(source); continue; }
                if (best.Source is null || value.Priority > best.Priority ||
                    (value.Priority == best.Priority && (value.AtUs > best.AtUs ||
                    (value.AtUs == best.AtUs && string.CompareOrdinal(source, best.Source) > 0)))) best = value;
            }
            if (best.Source != _owner.Source)
            {
                _from = _last;
                _progress = 0;
            }
            _owner = best;
            // Reflex traffic at priority 192+ has one-step attack, still with a soft return.
            var seconds = !HasOwner ? ReleaseSeconds : best.Priority >= 192 ? MathF.Max(dt, 1e-6f) : 0.08f;
            _progress = Math.Min(1f, _progress + MathF.Max(0f, dt) / seconds);
            return HasOwner || _progress < 1f;
        }

        public Vector4 Mix(Vector4 local, Kind kind)
        {
            if (!_sampled) { _rootBaseline = _from = local; _sampled = true; }
            // Unlike local joints, world position survives ResetToRestPose. Reusing the previous
            // blended result as the base would silently turn a constant 0.5 weight into 1.0.
            var basis = kind == Kind.Root ? _rootBaseline : local;
            var target = HasOwner ? Blend(basis, _owner.Value, _owner.Weight, kind) : local;
            _last = Blend(_from, target, VrmMath.SmoothStep(0f, 1f, _progress), kind);
            return _last;
        }

        private static Vector4 Blend(Vector4 a, Vector4 b, float t, Kind kind)
        {
            if (kind == Kind.Yaw) return new(a.X + MathF.IEEERemainder(b.X - a.X, MathF.Tau) * t);
            if (kind != Kind.Bone) return Vector4.Lerp(a, b, t);
            var q = Quaternion.Slerp(new(a.X, a.Y, a.Z, a.W), new(b.X, b.Y, b.Z, b.W), t);
            return new(q.X, q.Y, q.Z, q.W);
        }
    }
}

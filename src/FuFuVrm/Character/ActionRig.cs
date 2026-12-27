using System.Numerics;
using static FuFuVrm.HumanoidBone;

namespace FuFuVrm;

/// <summary>
/// Bakes a score once into ordinary local tracks for this document. Bind axes, not node names
/// or a presumed T pose, determine the retargeting. No mesh reads or per-frame IK for gestures.
/// </summary>
internal sealed class ActionRig
{
    private readonly AvatarPose _pose;
    private readonly Arm? _left, _right;
    internal SeatedPose? Seat { get; }
    private readonly Joint? _spine, _chest, _neck, _head, _leftShoulder, _rightShoulder;

    public ActionRig(VrmDocument document)
    {
        _pose = new AvatarPose(document);
        _spine = Joint.Find(_pose, Spine);
        _chest = Joint.Find(_pose, Chest) ?? Joint.Find(_pose, UpperChest);
        _neck = Joint.Find(_pose, Neck);
        _head = Joint.Find(_pose, Head);
        _left = Arm.Create(_pose, left: true);
        _right = Arm.Create(_pose, left: false);
        _leftShoulder = Joint.Find(_pose, LeftShoulder);
        _rightShoulder = Joint.Find(_pose, RightShoulder);
        Seat = SeatedPose.TryCreate(_pose);
    }

    internal static bool Below(VrmDocument document, int child, int ancestor)
    {
        var nodes = document.Nodes;
        for (int depth = 0; depth < nodes.Count && (uint)child < nodes.Count; ++depth)
        {
            child = nodes[child].ParentIndex;
            if (child == ancestor) return true;
        }
        return false;
    }

    public bool Supports(CharacterAction action)
    {
        var anyArm = _left is not null || _right is not null;
        var bothArms = _left is not null && _right is not null;
        return action switch
        {
            CharacterAction.Idle => anyArm || _head.HasValue || _spine.HasValue || _chest.HasValue,
            CharacterAction.Nod or CharacterAction.ShakeHead => _head.HasValue,
            CharacterAction.Bow => _spine.HasValue || _chest.HasValue,
            CharacterAction.Wave or CharacterAction.Present => anyArm,
            CharacterAction.Think or CharacterAction.Listen => _head.HasValue && anyArm,
            CharacterAction.Cheer or CharacterAction.Shrug or CharacterAction.Stretch => bothArms,
            CharacterAction.Shy => bothArms && _head.HasValue,
            CharacterAction.Sit => Seat is not null && (_spine.HasValue || _chest.HasValue),
            _ => false
        };
    }

    public VrmAnimationClip Bake(CharacterAction action)
    {
        var doc = _pose.Document;
        var duration = ActionScore.Duration(action);
        var steps = (int)MathF.Ceiling(duration * (action == CharacterAction.Idle ? 10 : 24));
        var times = new float[steps + 1];
        var channels = new List<VrmAnimationChannel>();
        var rotations = new Dictionary<int, float[]>();
        foreach (var (bone, index) in doc.HumanoidBones)
        {
            if ((uint)index >= doc.Nodes.Count || bone is Hips or LeftEye or RightEye or Jaw) continue;
            if (action != CharacterAction.Sit && bone is >= LeftUpperLeg and <= RightToes) continue;
            rotations.TryAdd(index, new float[times.Length * 4]);
        }
        var hips = action == CharacterAction.Sit ? doc.HumanoidBones[Hips] : -1;
        var positions = hips < 0 ? null : new float[times.Length * 3];
        var happy = new float[times.Length * 3];
        var relaxed = new float[happy.Length];
        var blink = new float[happy.Length];
        // A single usable arm can take the lead on either side.
        var mirror = action == CharacterAction.Present ? _left is null : _right is null;
        for (var i = 0; i <= steps; ++i)
        {
            var t = (float)i / steps;
            times[i] = t * duration;
            var score = ActionScore.At(action, t);
            _pose.ResetToRestPose();
            if (positions is not null)
            {
                Seat!.Apply(_pose, score.Seat);
                _pose.LocalTranslations[hips].CopyTo(positions, i * 3);
            }
            ApplyTorso(_spine, _chest, score.Body, .58f);
            ApplyTorso(_neck, _head, score.Head, .32f);
            if (score.ShoulderLift > 0)
            {
                var lift = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, score.ShoulderLift * VrmMath.DegToRad);
                _leftShoulder?.Set(_pose, lift);
                _rightShoulder?.Set(_pose, Quaternion.Conjugate(lift));
            }
            _left?.Apply(_pose, mirror ? score.Right : score.Left);
            _right?.Apply(_pose, mirror ? score.Left : score.Right);
            foreach (var (index, track) in rotations)
            {
                var rotation = _pose.LocalRotations[index];
                track[i * 4] = rotation.X;
                track[i * 4 + 1] = rotation.Y;
                track[i * 4 + 2] = rotation.Z;
                track[i * 4 + 3] = rotation.W;
            }
            happy[i * 3] = score.Happy;
            relaxed[i * 3] = score.Relaxed;
            blink[i * 3] = score.Blink;
        }

        // Never key unrelated joints; a sparse character or a missing expression is normal.
        foreach (var (index, values) in rotations)
        {
            var first = new Quaternion(values[0], values[1], values[2], values[3]);
            var constant = true;
            for (var i = 4; i < values.Length; i += 4)
                if (!values.AsSpan(i, 4).SequenceEqual(values.AsSpan(0, 4))) { constant = false; break; }
            if (constant && first == doc.Nodes[index].LocalRotation) continue;
            channels.Add(new VrmAnimationChannel { TargetNodeIndex = index, Path = VrmAnimationPath.Rotation,
                ComponentStride = 4, InputTimes = constant ? [0] : times, OutputValues = constant ? values[..4] : values });
        }
        if (positions is not null)
            channels.Add(new VrmAnimationChannel { TargetNodeIndex = hips, Path = VrmAnimationPath.Translation,
                ComponentStride = 3, InputTimes = times, OutputValues = positions });
        void Face(string key, float[] values)
        {
            if (doc.Expressions.ContainsKey(key) && values.Any(v => v > 0))
                channels.Add(new VrmAnimationChannel { Kind = VrmAnimationChannelKind.Expression, ExpressionName = key,
                    Path = VrmAnimationPath.Translation, ComponentStride = 3, InputTimes = times, OutputValues = values });
        }
        Face("happy", happy);
        Face("relaxed", relaxed);
        Face("blink", blink);
        return new VrmAnimationClip { Name = action.ToString(), SourceDocument = doc, Duration = duration, Channels = channels };
    }

    private void ApplyTorso(Joint? lower, Joint? upper, Vector3 angles, float share)
    {
        if (angles == Vector3.Zero) return;
        var radians = angles * VrmMath.DegToRad;
        var q = Quaternion.CreateFromYawPitchRoll(radians.Y, radians.X, radians.Z);
        if (lower is { } a) a.Set(_pose, upper.HasValue ? Quaternion.Slerp(Quaternion.Identity, q, share) : q);
        if (upper is { } b) b.Set(_pose, lower.HasValue ? Quaternion.Slerp(Quaternion.Identity, q, 1 - share) : q);
    }

    // Rotations are authored in a common, viewer-facing frame (+Z). Conjugate each
    // delta back to its bind parent's axes; this also handles rolled bones and VRM 0.x.
    private readonly record struct Joint(int Index, Quaternion ParentInverse, Quaternion World)
    {
        public static Joint? Find(AvatarPose pose, HumanoidBone bone)
        {
            if (!pose.Document.TryGetHumanoidNode(bone, out var index) || (uint)index >= pose.LocalRotations.Length) return null;
            var front = Quaternion.CreateFromAxisAngle(Vector3.UnitY, pose.Document.DefaultForwardYawRadians);
            return new(index, Quaternion.Inverse(front * pose.GetRestParentWorldRotation(index)),
                front * pose.GetRestWorldRotation(index));
        }

        public void Set(AvatarPose pose, Quaternion delta) =>
            pose.LocalRotations[Index] = VrmMath.SafeNormalize(ParentInverse * delta * World);
    }

    private sealed class Arm(float side, Joint upper, Joint lower, Joint hand,
        Quaternion upperBind, Quaternion lowerBind, Quaternion handBind, (Joint Joint, float Curl)[] fingers)
    {
        private const float Rad = VrmMath.DegToRad;
        private static Quaternion X(float angle) => Quaternion.CreateFromAxisAngle(Vector3.UnitX, angle * Rad);
        private static Quaternion Y(float angle) => Quaternion.CreateFromAxisAngle(Vector3.UnitY, angle * Rad);
        private static Quaternion Z(float angle) => Quaternion.CreateFromAxisAngle(Vector3.UnitZ, angle * Rad);
        private Quaternion Mirror(Quaternion q) => new(q.X, side * q.Y, side * q.Z, q.W);

        public static Arm? Create(AvatarPose pose, bool left)
        {
            if (Joint.Find(pose, left ? LeftUpperArm : RightUpperArm) is not { } upper ||
                Joint.Find(pose, left ? LeftLowerArm : RightLowerArm) is not { } lower ||
                Joint.Find(pose, left ? LeftHand : RightHand) is not { } hand) return null;
            if (!Below(pose.Document, lower.Index, upper.Index) || !Below(pose.Document, hand.Index, lower.Index)) return null;
            var side = left ? 1f : -1f;
            Vector3 From(Joint a, Joint b)
            {
                var d = pose.GetNodeWorldPosition(b.Index) - pose.GetNodeWorldPosition(a.Index);
                return VrmMath.SafeNormalize(new(side * d.X, d.Y, d.Z), Vector3.Zero);
            }
            var u = From(upper, lower);
            var l = From(lower, hand);
            if (u == Vector3.Zero || l == Vector3.Zero) return null;
            var upperBind = VrmMath.FromToRotation(Vector3.UnitX, u);
            var lowerBind = VrmMath.FromToRotation(Vector3.UnitX, l);
            var palm = lowerBind;
            if (Joint.Find(pose, left ? LeftMiddleProximal : RightMiddleProximal) is { } middle &&
                Joint.Find(pose, left ? LeftIndexProximal : RightIndexProximal) is { } index &&
                Joint.Find(pose, left ? LeftLittleProximal : RightLittleProximal) is { } little)
            {
                var along = From(hand, middle);
                var normal = VrmMath.SafeNormalize(Vector3.Cross(From(little, index), along), Vector3.Zero);
                if (normal != Vector3.Zero)
                {
                    var across = Vector3.Cross(along, normal);
                    palm = Quaternion.CreateFromRotationMatrix(new Matrix4x4(
                        along.X, along.Y, along.Z, 0, normal.X, normal.Y, normal.Z, 0,
                        across.X, across.Y, across.Z, 0, 0, 0, 0, 1));
                }
            }
            var digits = new List<(Joint, float)>();
            var start = left ? LeftIndexProximal : RightIndexProximal;
            // Four non-thumb digits, three phalanges each, from index to little finger.
            for (var i = 0; i < 12; i++)
                if (Joint.Find(pose, start + i) is { } joint)
                    digits.Add((joint, ((i % 3) switch { 0 => 54, 1 => 72, _ => 38 }) * (.85f + .05f * (i / 3))));
            return new Arm(side, upper, lower, hand, upperBind, lowerBind, palm, digits.ToArray());
        }

        public void Apply(AvatarPose pose, ArmPose arm)
        {
            var shoulder = Y(-arm.Forward) * Z(arm.Elevation) * X(-arm.Roll);
            var forearm = shoulder * Y(-arm.Flex);
            // Distribute pronation between forearm and wrist, leaving the elbow hinge stable.
            var u = shoulder * Quaternion.Inverse(upperBind);
            var l = forearm * X(-arm.Turn * .6f) * Quaternion.Inverse(lowerBind);
            var h = forearm * X(-arm.Turn) * Y(-arm.Wrist) * Quaternion.Inverse(handBind);
            upper.Set(pose, Mirror(u));
            lower.Set(pose, Mirror(Quaternion.Inverse(u) * l));
            hand.Set(pose, Mirror(Quaternion.Inverse(l) * h));
            foreach (var (joint, curl) in fingers)
                joint.Set(pose, Mirror(handBind * Z(-curl * arm.Curl) * Quaternion.Inverse(handBind)));
        }
    }
}

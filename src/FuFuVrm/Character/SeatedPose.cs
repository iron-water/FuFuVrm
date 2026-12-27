using System.Numerics;

namespace FuFuVrm;

/// <summary>Builds reversible lower-body keys from a standing pose facing world +Z.</summary>
internal sealed class SeatedPose
{
    private readonly int _hips;
    private readonly Matrix4x4 _inverseParent;
    private readonly Leg _left, _right;

    private readonly Vector3 _footCenter;

    private SeatedPose(int hips, Matrix4x4 inverseParent, Leg left, Leg right, AvatarPose rest)
    {
        (_hips, _inverseParent, _left, _right) = (hips, inverseParent, left, right);
        _footCenter = FootCenter(rest, inverseParent);
    }

    internal static SeatedPose? TryCreate(AvatarPose rest)
    {
        var nodes = rest.Document.Nodes;
        if (!rest.Document.TryGetHumanoidNode(HumanoidBone.Hips, out var hips) || (uint)hips >= nodes.Count)
            return null;
        var parent = nodes[hips].ParentIndex;
        if (parent >= nodes.Count) return null;
        var parentMatrix = parent < 0 ? rest.RootTransform : rest.WorldMatrices[parent];
        if (!Matrix4x4.Invert(parentMatrix, out var inverse)) return null;

        bool Below(int child, int ancestor) => ActionRig.Below(rest.Document, child, ancestor);

        Leg? Bind(HumanoidBone upper, HumanoidBone lower, HumanoidBone foot)
        {
            if (!rest.Document.TryGetHumanoidNode(upper, out var a) || !Below(a, hips) ||
                !rest.Document.TryGetHumanoidNode(lower, out var b) || !Below(b, a) ||
                !rest.Document.TryGetHumanoidNode(foot, out var c) || !Below(c, b)) return null;
            var thigh = rest.GetNodeWorldPosition(b) - rest.GetNodeWorldPosition(a);
            var shin = rest.GetNodeWorldPosition(c) - rest.GetNodeWorldPosition(b);
            if (!VrmMath.IsFinite(thigh) || !VrmMath.IsFinite(shin) || thigh.Y >= -1e-5f || shin.Y >= -1e-5f ||
                !Matrix4x4.Invert(rest.WorldMatrices[c], out _)) return null;
            Joint JointAt(int i) => new(i, VrmMath.ExtractRotation(rest.WorldMatrices[nodes[i].ParentIndex]));
            return new Leg(JointAt(a), JointAt(b), JointAt(c), thigh, shin);
        }

        var left = Bind(HumanoidBone.LeftUpperLeg, HumanoidBone.LeftLowerLeg, HumanoidBone.LeftFoot);
        var right = Bind(HumanoidBone.RightUpperLeg, HumanoidBone.RightLowerLeg, HumanoidBone.RightFoot);
        if (left == null || right == null || left.Upper == right.Upper ||
            Below(left.Upper, right.Upper) || Below(right.Upper, left.Upper)) return null;
        return new SeatedPose(hips, inverse, left, right, rest);
    }

    private Vector3 FootCenter(AvatarPose pose, Matrix4x4 inverseParent) => Vector3.Transform(
        .5f * (pose.GetNodeWorldPosition(_left.Foot) + pose.GetNodeWorldPosition(_right.Foot)), inverseParent);

    // Mixing a seated pose directly with a standing one interpolates the hip along a chord,
    // but the feet travel on arcs. Keep their midpoint anchored in the current root frame.
    internal void PlantDuringFade(AvatarPose pose)
    {
        pose.EvaluateWorldMatricesCore();
        var parent = pose.Document.Nodes[_hips].ParentIndex;
        var frame = parent < 0 ? pose.RootTransform : pose.WorldMatrices[parent];
        if (Matrix4x4.Invert(frame, out var inverse))
        {
            var offset = _footCenter - FootCenter(pose, inverse);
            if (VrmMath.IsFinite(offset)) pose.LocalTranslations[_hips] += offset;
        }
    }

    // Called on fresh local transforms. Both legs share one pelvis, even on asymmetric rigs.
    internal void Apply(AvatarPose pose, float amount)
    {
        if (!float.IsFinite(amount) || amount <= 0f) return;
        amount = Math.Min(amount, 1f);
        var thigh = Quaternion.CreateFromAxisAngle(Vector3.UnitX, -86f * amount * VrmMath.DegToRad);
        // Let the knees travel over the toes during the weight transfer, then settle the shins upright.
        var lean = 6f * amount + 13f * MathF.Sin(MathF.PI * amount);
        var shin = Quaternion.CreateFromAxisAngle(Vector3.UnitX, lean * VrmMath.DegToRad);
        var shift = (_left.HipShift(thigh, shin) + _right.HipShift(thigh, shin)) * .5f;
        shift.Y = Math.Min(shift.Y, Math.Min(_left.ReachLimit(shift.Z), _right.ReachLimit(shift.Z)));
        pose.LocalTranslations[_hips] += Vector3.TransformNormal(shift, _inverseParent);
        _left.Solve(pose, shift, thigh);
        _right.Solve(pose, shift, thigh);
    }

    private readonly record struct Joint(int Index, Quaternion ParentFrame)
    {
        // Cancel inherited swing in the joint's actual parent frame, including any helper nodes.
        internal void Rotate(AvatarPose pose, Quaternion inherited, Quaternion delta) =>
            pose.LocalRotations[Index] = VrmMath.SafeNormalize(Quaternion.Inverse(inherited * ParentFrame) *
                delta * ParentFrame * pose.LocalRotations[Index]);
    }

    private sealed class Leg(Joint upper, Joint lower, Joint foot, Vector3 thigh, Vector3 shin)
    {
        internal int Upper => upper.Index;
        internal int Foot => foot.Index;
        private readonly float _reach = thigh.Length() + shin.Length();
        private readonly Vector3 _ankle = thigh + shin;

        internal Vector3 HipShift(Quaternion swing, Quaternion lean) =>
            _ankle - (Vector3.Transform(thigh, swing) + Vector3.Transform(shin, lean));

        internal float ReachLimit(float back)
        {
            var z = _ankle.Z - back;
            return _ankle.Y + MathF.Sqrt(Math.Max(0f, _reach * _reach - _ankle.X * _ankle.X - z * z));
        }

        internal void Solve(AvatarPose pose, Vector3 shift, Quaternion swing)
        {
            // Project the preferred knee onto the two-bone IK circle. Allow full extension at stand.
            var target = _ankle - shift;
            var distance = target.Length();
            if (!float.IsFinite(distance) || distance < 1e-6f) return;
            var axis = target / distance;
            var along = (thigh.LengthSquared() - shin.LengthSquared() + target.LengthSquared()) / (2f * distance);
            var radius = MathF.Sqrt(Math.Max(0f, thigh.LengthSquared() - along * along));
            var pole = Vector3.Transform(thigh, swing);
            var bend = VrmMath.SafeNormalize(pole - axis * Vector3.Dot(axis, pole), Vector3.UnitZ);
            var knee = along * axis + radius * bend;
            var upperDelta = Align(thigh, knee);
            var lowerDelta = Align(shin, target - knee);
            upper.Rotate(pose, Quaternion.Identity, upperDelta);
            lower.Rotate(pose, upperDelta, lowerDelta);
            foot.Rotate(pose, lowerDelta, Quaternion.Identity);
        }

        // Keep sub-milliradian corrections near full extension so the planted sole stays still.
        private static Quaternion Align(Vector3 from, Vector3 to)
        {
            var a = Vector3.Normalize(from);
            var b = Vector3.Normalize(to);
            return VrmMath.SafeNormalize(new Quaternion(Vector3.Cross(a, b), 1f + Vector3.Dot(a, b)));
        }
    }
}

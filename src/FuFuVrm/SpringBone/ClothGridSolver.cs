using System.Numerics;

namespace FuFuVrm.SpringBone;

/// <summary>
/// Pure-.NET Verlet cloth-sheet simulator inspired by UniVRM <c>ClothSample / ClothWarp</c>.
/// Supports attaching a skirt/cape ribbon grid to the character's Hips bone (or world origin),
/// structural + shear + bend distance constraints, external wind, and collision against the
/// avatar's VRM SpringBone colliders + automatic humanoid upper-leg capsules.
/// </summary>
public sealed class ClothGridSolver
{
    public const int DefaultRows = 6;
    public const int DefaultCols = 9;

    private readonly Vector3[] _positions;
    private readonly Vector3[] _prevPositions;
    private readonly Vector3[] _localPins;
    private readonly (int A, int B, float RestLength, float Stiffness)[] _constraints;
    private bool _initialized;

    public ClothGridSolver(int rows = DefaultRows, int cols = DefaultCols, float width = 0.44f, float height = 0.42f)
    {
        Rows = Math.Clamp(rows, 2, 16);
        Cols = Math.Clamp(cols, 2, 24);
        Width = MathF.Max(0.1f, width);
        Height = MathF.Max(0.1f, height);

        var count = Rows * Cols;
        _positions = new Vector3[count];
        _prevPositions = new Vector3[count];
        _localPins = new Vector3[Cols];

        var dx = Width / (Cols - 1);
        var dy = Height / (Rows - 1);
        for (var c = 0; c < Cols; c++)
        {
            var angle = ((c / (float)(Cols - 1)) - 0.5f) * MathF.PI * 1.15f;
            var radius = Width * 0.34f;
            // Curved skirt/cape waist arc behind and around hips.
            _localPins[c] = new Vector3(MathF.Sin(angle) * radius, -0.02f, -MathF.Cos(angle) * radius);
        }

        var list = new List<(int, int, float, float)>();
        for (var r = 0; r < Rows; r++)
        {
            for (var c = 0; c < Cols; c++)
            {
                var i = r * Cols + c;
                if (c + 1 < Cols)
                {
                    var restH = r == 0 ? Vector3.Distance(_localPins[c], _localPins[c + 1]) : dx * (1f + r * 0.08f);
                    list.Add((i, i + 1, restH, 0.9f));
                }
                if (r + 1 < Rows)
                    list.Add((i, (r + 1) * Cols + c, dy, 1.0f));
                if (r + 1 < Rows && c + 1 < Cols)
                {
                    var diag = MathF.Sqrt(dx * dx + dy * dy);
                    list.Add((i, (r + 1) * Cols + (c + 1), diag, 0.45f));
                    list.Add((i + 1, (r + 1) * Cols + c, diag, 0.45f));
                }
                if (r + 2 < Rows)
                    list.Add((i, (r + 2) * Cols + c, dy * 2f, 0.25f));
            }
        }
        _constraints = list.ToArray();
    }

    public int Rows { get; }
    public int Cols { get; }
    public float Width { get; }
    public float Height { get; }
    public bool Enabled { get; set; }
    public bool AttachToHips { get; set; } = true;
    public float Drag { get; set; } = 0.06f;
    public float Gravity { get; set; } = 4.2f;
    public float ParticleRadius { get; set; } = 0.025f;
    public int ConstraintIterations { get; set; } = 4;

    public ReadOnlySpan<Vector3> WorldPositions => _positions;
    public bool IsInitialized => _initialized;

    public void Reset(AvatarPose pose)
    {
        ArgumentNullException.ThrowIfNull(pose);
        var anchor = ComputeAnchorMatrix(pose);
        var dy = Height / (Rows - 1);
        for (var r = 0; r < Rows; r++)
        {
            for (var c = 0; c < Cols; c++)
            {
                var pin = _localPins[c];
                var flare = 1f + r * 0.08f;
                var local = new Vector3(pin.X * flare, pin.Y - r * dy, pin.Z * flare);
                var world = Vector3.Transform(local, anchor);
                var idx = r * Cols + c;
                _positions[idx] = world;
                _prevPositions[idx] = world;
            }
        }
        _initialized = true;
    }

    public void Step(AvatarPose pose, float deltaSeconds, Vector3 externalForce)
    {
        ArgumentNullException.ThrowIfNull(pose);
        if (!Enabled) return;
        if (!float.IsFinite(deltaSeconds) || deltaSeconds <= 0f) return;
        if (!_initialized) Reset(pose);

        var dt = Math.Clamp(deltaSeconds, 1f / 240f, 1f / 20f);
        var dt2 = dt * dt;
        var damping = Math.Clamp(1f - Drag, 0.5f, 0.999f);
        var accel = new Vector3(0f, -Gravity, 0f) + (VrmMath.IsFinite(externalForce) ? externalForce * 0.65f : Vector3.Zero);
        var anchor = ComputeAnchorMatrix(pose);

        // Pin top row to anchor; Verlet-integrate rows 1..Rows-1.
        for (var c = 0; c < Cols; c++)
        {
            var pinWorld = Vector3.Transform(_localPins[c], anchor);
            _positions[c] = pinWorld;
            _prevPositions[c] = pinWorld;
        }

        for (var i = Cols; i < _positions.Length; i++)
        {
            var cur = _positions[i];
            var prev = _prevPositions[i];
            if (!VrmMath.IsFinite(cur) || !VrmMath.IsFinite(prev))
            {
                Reset(pose);
                return;
            }
            var next = cur + (cur - prev) * damping + accel * dt2;
            _prevPositions[i] = cur;
            _positions[i] = next;
        }

        // Solve distance constraints + humanoid/VRM collider pushes.
        var iters = Math.Clamp(ConstraintIterations, 1, 10);
        for (var iter = 0; iter < iters; iter++)
        {
            foreach (var (a, b, rest, stiff) in _constraints)
            {
                var pa = _positions[a];
                var pb = _positions[b];
                var delta = pb - pa;
                var dist = delta.Length();
                if (dist < 1e-6f) continue;
                var diff = (dist - rest) / dist * stiff;
                var corr = delta * diff;
                var pinA = a < Cols;
                var pinB = b < Cols;
                if (pinA && pinB) continue;
                if (pinA) _positions[b] -= corr;
                else if (pinB) _positions[a] += corr;
                else
                {
                    _positions[a] += corr * 0.5f;
                    _positions[b] -= corr * 0.5f;
                }
            }

            ResolveCollisions(pose);
        }
    }

    private void ResolveCollisions(AvatarPose pose)
    {
        var doc = pose.Document;
        // 1. Collide against humanoid upper legs automatically (matching ClothViewer/HumanoidCollider.cs).
        TryPushLegCapsule(pose, HumanoidBone.LeftUpperLeg, HumanoidBone.LeftLowerLeg, 0.085f * pose.RootScale);
        TryPushLegCapsule(pose, HumanoidBone.RightUpperLeg, HumanoidBone.RightLowerLeg, 0.085f * pose.RootScale);

        // 2. Collide against VRM sphere/capsule colliders.
        foreach (var col in doc.Colliders)
        {
            if ((uint)col.NodeIndex >= (uint)pose.WorldMatrices.Length) continue;
            var world = pose.WorldMatrices[col.NodeIndex];
            var p0 = Vector3.Transform(col.Offset, world);
            if (!VrmMath.IsFinite(p0)) continue;
            var colRadius = col.Radius * pose.RootScale;
            if (col.Shape == VrmColliderShape.Sphere)
            {
                var minDist = colRadius + ParticleRadius;
                var minDistSq = minDist * minDist;
                for (var i = Cols; i < _positions.Length; i++)
                {
                    var d = _positions[i] - p0;
                    var lenSq = d.LengthSquared();
                    if (lenSq < minDistSq && lenSq > 1e-10f)
                        _positions[i] = p0 + d * (minDist / MathF.Sqrt(lenSq));
                }
            }
            else if (col.Shape == VrmColliderShape.Capsule)
            {
                var p1 = Vector3.Transform(col.Tail, world);
                if (!VrmMath.IsFinite(p1)) continue;
                PushFromCapsule(p0, p1, colRadius + ParticleRadius);
            }
        }
    }

    private void TryPushLegCapsule(AvatarPose pose, HumanoidBone upper, HumanoidBone lower, float radius)
    {
        if (!pose.TryGetHumanoidWorldPosition(upper, out var p0) ||
            !pose.TryGetHumanoidWorldPosition(lower, out var p1)) return;
        PushFromCapsule(p0, p1, radius + ParticleRadius);
    }

    private void PushFromCapsule(Vector3 a, Vector3 b, float minDist)
    {
        var ab = b - a;
        var abLenSq = ab.LengthSquared();
        var minDistSq = minDist * minDist;
        for (var i = Cols; i < _positions.Length; i++)
        {
            var p = _positions[i];
            var t = abLenSq > 1e-8f ? Math.Clamp(Vector3.Dot(p - a, ab) / abLenSq, 0f, 1f) : 0f;
            var closest = a + ab * t;
            var d = p - closest;
            var lenSq = d.LengthSquared();
            if (lenSq < minDistSq && lenSq > 1e-10f)
                _positions[i] = closest + d * (minDist / MathF.Sqrt(lenSq));
        }
    }

    private Matrix4x4 ComputeAnchorMatrix(AvatarPose pose)
    {
        if (AttachToHips && pose.Document.TryGetHumanoidNode(HumanoidBone.Hips, out var hipsIdx)
            && (uint)hipsIdx < (uint)pose.WorldMatrices.Length)
        {
            return pose.WorldMatrices[hipsIdx];
        }
        return Matrix4x4.CreateTranslation(new Vector3(0f, 0.95f * pose.RootScale, 0f)) * pose.RootTransform;
    }
}

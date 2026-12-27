using System.Numerics;

namespace VrmCleanRoom;

/// <summary>
/// Pure managed math helpers used by the clean-room reimplementation.
/// No Unity dependency: all values are System.Numerics float vectors / quaternions (xyzw).
/// </summary>
public static class VrmMath
{
    public const float SingularityEpsilon = 1e-8f;

    private const float NormalizeLengthSquaredEpsilon = 1e-12f;

    public static Vector3 NormalizeSafe(Vector3 value, Vector3 fallback)
    {
        var lengthSquared = value.LengthSquared();
        return lengthSquared > NormalizeLengthSquaredEpsilon ? value / MathF.Sqrt(lengthSquared) : fallback;
    }

    public static Vector3 NormalizeSafe(Vector3 value) => NormalizeSafe(value, Vector3.Zero);

    public static Quaternion NormalizeSafe(Quaternion value, Quaternion? fallback = null)
    {
        var lengthSquared = value.LengthSquared();
        if (lengthSquared <= NormalizeLengthSquaredEpsilon)
        {
            return fallback ?? Quaternion.Identity;
        }

        return Quaternion.Normalize(value);
    }

    public static float MaxAbsComponent(Vector3 value) =>
        MathF.Max(MathF.Abs(value.X), MathF.Max(MathF.Abs(value.Y), MathF.Abs(value.Z)));

    /// <summary>
    /// Shortest arc rotation that takes <paramref name="from"/> to <paramref name="to"/>.
    /// Degenerate (zero) inputs produce the identity rotation.
    /// </summary>
    public static Quaternion FromToRotation(Vector3 from, Vector3 to)
    {
        from = NormalizeSafe(from);
        to = NormalizeSafe(to);
        if (from.LengthSquared() <= NormalizeLengthSquaredEpsilon || to.LengthSquared() <= NormalizeLengthSquaredEpsilon)
        {
            return Quaternion.Identity;
        }

        var dot = Vector3.Dot(from, to);
        if (dot >= 1f - 1e-7f)
        {
            return Quaternion.Identity;
        }

        if (dot <= -1f + 1e-7f)
        {
            // 180 degrees: any axis orthogonal to 'from' works.
            var axis = Vector3.Cross(from, MathF.Abs(from.X) < 0.999f ? Vector3.UnitX : Vector3.UnitY);
            axis = NormalizeSafe(axis, Vector3.UnitZ);
            return Quaternion.CreateFromAxisAngle(axis, MathF.PI);
        }

        var cross = Vector3.Cross(from, to);
        return Quaternion.Normalize(new Quaternion(cross.X, cross.Y, cross.Z, 1f + dot));
    }

    /// <summary>Slerp that allows t outside [0,1] (mirrors Quaternion.SlerpUnclamped).</summary>
    public static Quaternion SlerpUnclamped(Quaternion a, Quaternion b, float t)
    {
        var dot = Quaternion.Dot(a, b);
        if (dot < 0f)
        {
            b = new Quaternion(-b.X, -b.Y, -b.Z, -b.W);
            dot = -dot;
        }

        if (dot > 0.9995f)
        {
            var lerped = new Quaternion(
                a.X + (b.X - a.X) * t,
                a.Y + (b.Y - a.Y) * t,
                a.Z + (b.Z - a.Z) * t,
                a.W + (b.W - a.W) * t);
            return NormalizeSafe(lerped, a);
        }

        var theta = MathF.Acos(Math.Clamp(dot, -1f, 1f));
        var sinTheta = MathF.Sin(theta);
        var scaleA = MathF.Sin((1f - t) * theta) / sinTheta;
        var scaleB = MathF.Sin(t * theta) / sinTheta;
        return NormalizeSafe(new Quaternion(
            scaleA * a.X + scaleB * b.X,
            scaleA * a.Y + scaleB * b.Y,
            scaleA * a.Z + scaleB * b.Z,
            scaleA * a.W + scaleB * b.W), a);
    }

    /// <summary>
    /// Quaternion that rotates +Y onto <paramref name="boneAxis"/> (the "axis rotation" used
    /// to build angle-limit space).
    /// </summary>
    public static Quaternion GetAxisRotation(Vector3 boneAxis)
    {
        if (boneAxis.Y <= -1f + SingularityEpsilon)
        {
            // Unity's quaternion (1,0,0,0): 180 degrees about X (NOT identity).
            return new Quaternion(1f, 0f, 0f, 0f);
        }

        return NormalizeSafe(new Quaternion(boneAxis.Z, 0f, -boneAxis.X, boneAxis.Y + 1f), Quaternion.Identity);
    }

    public static Vector3 Rotate(Quaternion rotation, Vector3 value) => Vector3.Transform(value, rotation);
}

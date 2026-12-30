using System.Numerics;

namespace FuFuVrm;

/// <summary>
/// Right-handed Y-up 3D math helpers aligned with glTF 2.0, VRM, and OpenGL NDC [-1, 1].
/// Matrices follow <see cref="Matrix4x4"/> row-vector convention so uploading with transpose=false
/// maps directly to OpenGL column-major matrices.
/// </summary>
public static class VrmMath
{
    public const float DegToRad = MathF.PI / 180f;
    public const float RadToDeg = 180f / MathF.PI;
    public const float SingularityEpsilon = 1e-8f;
    private const float NormalizeLengthSquaredEpsilon = 1e-12f;

    // Reject values whose squared length overflows too: IK and normalization use dot products.
    public static bool IsFinite(Vector3 value) => float.IsFinite(value.LengthSquared());
    public static bool IsRotation(Quaternion value) => value.LengthSquared() is > 1e-12f and < float.PositiveInfinity;
    public static float MaxAbsComponent(Vector3 value) =>
        MathF.Max(MathF.Abs(value.X), MathF.Max(MathF.Abs(value.Y), MathF.Abs(value.Z)));
    public static Vector3 Rotate(Quaternion rotation, Vector3 value) => Vector3.Transform(value, rotation);

    /// <summary>Normalizes a vector, returning <see cref="Vector3.Zero"/> when degenerate or non-finite.</summary>
    public static Vector3 NormalizeSafe(Vector3 value) => SafeNormalize(value, Vector3.Zero);
    public static Vector3 NormalizeSafe(Vector3 value, Vector3 fallback) => SafeNormalize(value, fallback);
    public static Quaternion NormalizeSafe(Quaternion value, Quaternion? fallback = null)
    {
        var lenSq = value.LengthSquared();
        if (lenSq <= NormalizeLengthSquaredEpsilon || !float.IsFinite(lenSq))
            return fallback ?? Quaternion.Identity;
        return Quaternion.Normalize(value);
    }

    /// <summary>Slerp allowing extrapolation when t is outside [0, 1].</summary>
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
    /// Quaternion rotating +Y onto <paramref name="boneAxis"/> for spring-bone angle-limit space.
    /// Matches UniVRM FastSpringBone GetAxisRotation (including the -Y antiparallel case).
    /// </summary>
    public static Quaternion GetAxisRotation(Vector3 boneAxis)
    {
        if (boneAxis.Y <= -1f + SingularityEpsilon)
            return new Quaternion(1f, 0f, 0f, 0f);
        return NormalizeSafe(new Quaternion(boneAxis.Z, 0f, -boneAxis.X, boneAxis.Y + 1f), Quaternion.Identity);
    }

    /// <summary>Extracts non-negative column-length approximation of lossy scale from a world TRS matrix.</summary>
    public static Vector3 ExtractLossyScale(in Matrix4x4 m) => new(
        new Vector3(m.M11, m.M12, m.M13).Length(),
        new Vector3(m.M21, m.M22, m.M23).Length(),
        new Vector3(m.M31, m.M32, m.M33).Length());

    public static Matrix4x4 ComposeTrs(Vector3 translation, Quaternion rotation, Vector3 scale)
    {
        var q = SafeNormalize(rotation);
        return Matrix4x4.CreateScale(scale)
            * Matrix4x4.CreateFromQuaternion(q)
            * Matrix4x4.CreateTranslation(translation);
    }

    // Bind-space only: do not include the viewer's root yaw, scale, or live locomotion.
    internal static Matrix4x4 RestParentTransform(IReadOnlyList<VrmNode> nodes, int nodeIndex)
    {
        var transform = Matrix4x4.Identity;
        var parent = nodes[nodeIndex].ParentIndex;
        for (var depth = 0; (uint)parent < nodes.Count && depth < nodes.Count; depth++)
        {
            var node = nodes[parent];
            transform *= ComposeTrs(node.LocalTranslation, node.LocalRotation, node.LocalScale);
            parent = node.ParentIndex;
        }
        return transform;
    }

    public static Quaternion SafeNormalize(Quaternion q)
    {
        var lenSq = q.LengthSquared();
        if (lenSq < 1e-12f || !float.IsFinite(lenSq))
            return Quaternion.Identity;
        return Quaternion.Normalize(q);
    }

    public static Vector3 SafeNormalize(Vector3 v, Vector3 fallback)
    {
        var lenSq = v.LengthSquared();
        if (lenSq < 1e-12f || !float.IsFinite(lenSq))
            return fallback;
        return v / MathF.Sqrt(lenSq);
    }

    public static Quaternion FromToRotation(Vector3 fromDirection, Vector3 toDirection)
    {
        var from = SafeNormalize(fromDirection, Vector3.UnitZ);
        var to = SafeNormalize(toDirection, Vector3.UnitZ);
        var dot = Math.Clamp(Vector3.Dot(from, to), -1f, 1f);
        if (dot > 0.999999f)
            return Quaternion.Identity;
        if (dot < -0.999999f)
        {
            var ortho = Vector3.Cross(Vector3.UnitX, from);
            if (ortho.LengthSquared() < 1e-6f)
                ortho = Vector3.Cross(Vector3.UnitY, from);
            return Quaternion.CreateFromAxisAngle(Vector3.Normalize(ortho), MathF.PI);
        }

        var axis = Vector3.Cross(from, to);
        var s = MathF.Sqrt((1f + dot) * 2f);
        var invS = 1f / s;
        return SafeNormalize(new Quaternion(axis.X * invS, axis.Y * invS, axis.Z * invS, s * 0.5f));
    }

    /// <summary>
    /// Creates a right-handed perspective projection matrix for OpenGL NDC depth [-1, +1].
    /// </summary>
    public static Matrix4x4 CreateOpenGlPerspective(float fovYRadians, float aspect, float nearPlane, float farPlane)
    {
        if (fovYRadians <= 0f || fovYRadians >= MathF.PI)
            throw new ArgumentOutOfRangeException(nameof(fovYRadians));
        if (aspect <= 0f)
            throw new ArgumentOutOfRangeException(nameof(aspect));
        if (nearPlane <= 0f || farPlane <= nearPlane)
            throw new ArgumentOutOfRangeException(nameof(nearPlane));

        var yScale = 1f / MathF.Tan(fovYRadians * 0.5f);
        var xScale = yScale / aspect;
        var depth = farPlane - nearPlane;

        return new Matrix4x4(
            xScale, 0f, 0f, 0f,
            0f, yScale, 0f, 0f,
            0f, 0f, -(farPlane + nearPlane) / depth, -1f,
            0f, 0f, -(2f * farPlane * nearPlane) / depth, 0f);
    }

    /// <summary>
    /// Creates a right-handed look-at view matrix.
    /// </summary>
    public static Matrix4x4 CreateLookAt(Vector3 eye, Vector3 target, Vector3 up)
    {
        var zAxis = SafeNormalize(eye - target, Vector3.UnitZ);
        var xAxis = SafeNormalize(Vector3.Cross(up, zAxis), Vector3.UnitX);
        var yAxis = Vector3.Cross(zAxis, xAxis);

        return new Matrix4x4(
            xAxis.X, yAxis.X, zAxis.X, 0f,
            xAxis.Y, yAxis.Y, zAxis.Y, 0f,
            xAxis.Z, yAxis.Z, zAxis.Z, 0f,
            -Vector3.Dot(xAxis, eye),
            -Vector3.Dot(yAxis, eye),
            -Vector3.Dot(zAxis, eye),
            1f);
    }

    public static Vector3 ExtractTranslation(in Matrix4x4 m) => new(m.M41, m.M42, m.M43);

    public static Quaternion ExtractRotation(in Matrix4x4 m)
    {
        if (Matrix4x4.Decompose(m, out _, out var rot, out _) && IsRotation(rot))
            return Quaternion.Normalize(rot);

        // Fallback for sheared or degenerate-scale matrices: orthonormalize the row-vector basis.
        var ex = SafeNormalize(new Vector3(m.M11, m.M12, m.M13), Vector3.UnitX);
        var eyRaw = new Vector3(m.M21, m.M22, m.M23);
        var ey = SafeNormalize(eyRaw - ex * Vector3.Dot(ex, eyRaw), Vector3.UnitY);
        var ez = SafeNormalize(Vector3.Cross(ex, ey), Vector3.UnitZ);
        ey = SafeNormalize(Vector3.Cross(ez, ex), Vector3.UnitY);
        var ortho = new Matrix4x4(
            ex.X, ex.Y, ex.Z, 0f,
            ey.X, ey.Y, ey.Z, 0f,
            ez.X, ez.Y, ez.Z, 0f,
            0f, 0f, 0f, 1f);
        return SafeNormalize(Quaternion.CreateFromRotationMatrix(ortho));
    }

    public static float ExpDampFactor(float sharpness, float deltaSeconds)
    {
        if (deltaSeconds <= 0f) return 0f;
        if (sharpness <= 0f) return 1f;
        return 1f - MathF.Exp(-sharpness * deltaSeconds);
    }

    /// <summary>
    /// Unprojects normalized device coordinates (ndcX in [-1,1], ndcY in [-1,1] bottom-to-top)
    /// into a world-space ray.
    /// </summary>
    public static bool TryUnprojectRay(
        float ndcX,
        float ndcY,
        in Matrix4x4 viewProjection,
        out Vector3 origin,
        out Vector3 direction)
    {
        origin = Vector3.Zero;
        direction = -Vector3.UnitZ;
        if (!Matrix4x4.Invert(viewProjection, out var invVp))
            return false;

        var nearClip = Vector4.Transform(new Vector4(ndcX, ndcY, -1f, 1f), invVp);
        var farClip = Vector4.Transform(new Vector4(ndcX, ndcY, 1f, 1f), invVp);
        if (MathF.Abs(nearClip.W) < 1e-6f || MathF.Abs(farClip.W) < 1e-6f)
            return false;

        var nearWorld = new Vector3(nearClip.X, nearClip.Y, nearClip.Z) / nearClip.W;
        var farWorld = new Vector3(farClip.X, farClip.Y, farClip.Z) / farClip.W;
        origin = nearWorld;
        direction = SafeNormalize(farWorld - nearWorld, -Vector3.UnitZ);
        return true;
    }

    public static bool TryIntersectPlane(
        Vector3 rayOrigin,
        Vector3 rayDirection,
        Vector3 planePoint,
        Vector3 planeNormal,
        out Vector3 hitPoint)
    {
        hitPoint = planePoint;
        var denom = Vector3.Dot(rayDirection, planeNormal);
        if (MathF.Abs(denom) < 1e-6f)
            return false;

        var t = Vector3.Dot(planePoint - rayOrigin, planeNormal) / denom;
        if (t < 0f)
            return false;

        hitPoint = rayOrigin + rayDirection * t;
        return true;
    }

    public static float SmoothStep(float edge0, float edge1, float x)
    {
        if (MathF.Abs(edge1 - edge0) < 1e-6f)
            return x >= edge1 ? 1f : 0f;
        var t = Math.Clamp((x - edge0) / (edge1 - edge0), 0f, 1f);
        return t * t * (3f - 2f * t);
    }
}

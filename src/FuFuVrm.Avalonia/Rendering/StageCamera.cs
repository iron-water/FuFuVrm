using System.Numerics;

namespace FuFuVrm.Avalonia;

/// <summary>
/// Stage camera with OpenGL NDC projection and screen-to-world ray intersection helpers
/// so upper layers (Fufucode installer, FuFu, etc.) can project any Avalonia UI control
/// directly into 3D space for LookAt and 2-Bone IK hand targeting.
/// </summary>
public sealed class StageCamera
{
    public Vector3 Eye { get; set; } = new(0f, 1.30f, 2.35f);
    public Vector3 Target { get; set; } = new(0f, 1.18f, 0f);
    public Vector3 Up { get; set; } = Vector3.UnitY;
    public float FieldOfViewDegrees { get; set; } = 32f;
    public float NearPlane { get; set; } = 0.08f;
    public float FarPlane { get; set; } = 40f;

    /// <summary>
    /// Automatically computes camera Eye and Target from the avatar's evaluated skeleton bounds
    /// so models of any stature frame cleanly for FullBody desktop pets, UpperBody stages, or Bust portraits.
    /// </summary>
    public void AutoFrame(AvatarPose pose, AvatarFramingMode mode, float horizontalOffset = 0f, float aspect = 1f)
    {
        if (mode == AvatarFramingMode.Custom) return;

        pose.EvaluateWorldMatrices();
        var (min, max) = CharacterHitTester.ComputeSkeletonWorldBounds(pose);
        var centerX = (min.X + max.X) * 0.5f + horizontalOffset;
        var centerZ = (min.Z + max.Z) * 0.5f;
        var totalH = MathF.Max(0.4f, max.Y - min.Y);

        var (focusY, desiredSpanY) = mode switch
        {
            AvatarFramingMode.FullBody => (min.Y + totalH * 0.50f, totalH * 1.12f),
            AvatarFramingMode.UpperBody => (min.Y + totalH * 0.72f, totalH * 0.58f),
            AvatarFramingMode.Bust => (min.Y + totalH * 0.84f, totalH * 0.34f),
            _ => (min.Y + totalH * 0.50f, totalH * 1.12f)
        };

        var halfFovRad = Math.Clamp(FieldOfViewDegrees, 12f, 75f) * 0.5f * VrmMath.DegToRad;
        var dist = (desiredSpanY * 0.5f) / MathF.Tan(halfFovRad);
        if (aspect < 0.9f)
            dist /= MathF.Max(0.45f, aspect);

        Target = new Vector3(centerX, focusY, centerZ);
        Eye = new Vector3(centerX, focusY + totalH * 0.04f, centerZ + Math.Clamp(dist, 0.75f, 8f));
    }

    public Matrix4x4 ViewMatrix => VrmMath.CreateLookAt(Eye, Target, Up);

    public Matrix4x4 CreateProjection(float aspect)
    {
        var safeAspect = Math.Clamp(aspect, 0.1f, 10f);
        return VrmMath.CreateOpenGlPerspective(FieldOfViewDegrees * VrmMath.DegToRad, safeAspect, NearPlane, FarPlane);
    }

    public Matrix4x4 CreateViewProjection(float aspect) => ViewMatrix * CreateProjection(aspect);

    /// <summary>
    /// Converts a viewport-local point (top-left origin) to OpenGL NDC ([-1..1], bottom-to-top Y).
    /// </summary>
    public static (float NdcX, float NdcY) ScreenToNdc(double x, double y, double viewportWidth, double viewportHeight)
    {
        var w = Math.Max(1.0, viewportWidth);
        var h = Math.Max(1.0, viewportHeight);
        var ndcX = (float)((x / w) * 2.0 - 1.0);
        var ndcY = (float)(1.0 - (y / h) * 2.0);
        return (ndcX, ndcY);
    }

    /// <summary>
    /// Projects a world-space point into viewport-local 2D coordinates (top-left origin).
    /// Returns false if behind the camera.
    /// </summary>
    public bool TryProjectToScreen(Vector3 worldPoint, double viewportWidth, double viewportHeight, out Vector2 screenPoint)
    {
        screenPoint = Vector2.Zero;
        if (viewportWidth <= 0 || viewportHeight <= 0) return false;
        var vp = CreateViewProjection((float)(viewportWidth / viewportHeight));
        var clip = Vector4.Transform(new Vector4(worldPoint, 1f), vp);
        if (clip.W <= 1e-5f) return false;

        var ndcX = clip.X / clip.W;
        var ndcY = clip.Y / clip.W;
        screenPoint = new Vector2(
            (float)((ndcX + 1f) * 0.5f * viewportWidth),
            (float)((1f - ndcY) * 0.5f * viewportHeight));
        return true;
    }

    /// <summary>
    /// Intersects a screen-space ray with a camera-facing or arbitrary interaction plane in world space.
    /// </summary>
    public bool TryScreenToWorldOnPlane(
        double x,
        double y,
        double viewportWidth,
        double viewportHeight,
        Vector3 planePoint,
        Vector3 planeNormal,
        out Vector3 hitWorld)
    {
        hitWorld = planePoint;
        if (viewportWidth <= 0 || viewportHeight <= 0) return false;
        var (ndcX, ndcY) = ScreenToNdc(x, y, viewportWidth, viewportHeight);
        var vp = CreateViewProjection((float)(viewportWidth / viewportHeight));
        if (!VrmMath.TryUnprojectRay(ndcX, ndcY, vp, out var origin, out var dir))
            return false;
        return VrmMath.TryIntersectPlane(origin, dir, planePoint, planeNormal, out hitWorld);
    }
}

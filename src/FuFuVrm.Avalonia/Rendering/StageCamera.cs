using System.Numerics;

namespace FuFuVrm.Avalonia;

/// <summary>
/// Read-only snapshot of <see cref="StageCamera"/> used by acceptance tests and capture reports.
/// </summary>
public readonly record struct StageCameraSnapshot(
    Vector3 Eye,
    Vector3 Target,
    Vector3 Up,
    float FieldOfViewDegrees,
    float NearPlane,
    float FarPlane,
    Vector3 HomeEye,
    Vector3 HomeTarget,
    float DistanceToTarget,
    float ZoomScale,
    float OrbitYawDegrees,
    float OrbitPitchDegrees,
    bool IsViewModified);

/// <summary>
/// Stage camera with OpenGL NDC projection and screen-to-world ray intersection helpers
/// so a host can project any Avalonia UI control
/// directly into 3D space for LookAt and 2-Bone IK hand targeting.
/// Supports manual orbit/zoom around the auto-framed home view and deterministic reset.
/// </summary>
public sealed class StageCamera
{
    public const float MinOrbitPitchDegrees = -85f;
    public const float MaxOrbitPitchDegrees = 85f;
    public const float MinZoomDistance = 0.25f;
    public const float MaxZoomDistance = 15f;

    private const float Epsilon = 1e-5f;

    public Vector3 Eye { get; set; } = new(0f, 1.30f, 2.35f);
    public Vector3 Target { get; set; } = new(0f, 1.18f, 0f);
    public Vector3 Up { get; set; } = Vector3.UnitY;
    public float FieldOfViewDegrees { get; set; } = 32f;
    public float NearPlane { get; set; } = 0.08f;
    public float FarPlane { get; set; } = 40f;

    /// <summary>Eye position restored by <see cref="ResetView"/> (last auto-frame or explicit home).</summary>
    public Vector3 HomeEye { get; private set; }

    /// <summary>Target position restored by <see cref="ResetView"/> (last auto-frame or explicit home).</summary>
    public Vector3 HomeTarget { get; private set; }

    public StageCamera()
    {
        HomeEye = Eye;
        HomeTarget = Target;
    }

    public float DistanceToTarget => Vector3.Distance(Eye, Target);
    public float HomeDistance => Vector3.Distance(HomeEye, HomeTarget);

    /// <summary>Current target distance divided by the home distance (1 = auto-framed zoom).</summary>
    public float ZoomScale => HomeDistance > Epsilon ? DistanceToTarget / HomeDistance : 1f;

    /// <summary>True when Eye or Target differs from the captured home view.</summary>
    public bool IsViewModified =>
        Vector3.DistanceSquared(Eye, HomeEye) > 1e-10f
        || Vector3.DistanceSquared(Target, HomeTarget) > 1e-10f;

    /// <summary>Horizontal orbit offset relative to the home view, in degrees.</summary>
    public float OrbitYawDegrees
    {
        get
        {
            if (!TryGetSpherical(Eye, Target, out var yaw, out _, out _) ||
                !TryGetSpherical(HomeEye, HomeTarget, out var homeYaw, out _, out _))
                return 0f;
            return NormalizeDegrees((yaw - homeYaw) * VrmMath.RadToDeg);
        }
    }

    /// <summary>Vertical orbit offset relative to the home view, in degrees.</summary>
    public float OrbitPitchDegrees
    {
        get
        {
            if (!TryGetSpherical(Eye, Target, out _, out var pitch, out _) ||
                !TryGetSpherical(HomeEye, HomeTarget, out _, out var homePitch, out _))
                return 0f;
            return (pitch - homePitch) * VrmMath.RadToDeg;
        }
    }

    /// <summary>
    /// Automatically computes camera Eye and Target from the avatar's evaluated skeleton bounds
    /// so models of any stature frame cleanly for FullBody desktop pets, UpperBody stages, or Bust portraits.
    /// The computed view becomes the home pose restored by <see cref="ResetView"/>.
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
        CaptureHomeView();
    }

    /// <summary>Sets an explicit view and, by default, makes it the home pose for <see cref="ResetView"/>.</summary>
    public bool SetView(Vector3 eye, Vector3 target, bool makeHome = true)
    {
        if (!IsFinite(eye) || !IsFinite(target)) return false;
        Eye = eye;
        Target = target;
        if (makeHome)
            CaptureHomeView();
        return true;
    }

    /// <summary>Makes the current finite Eye/Target the pose restored by <see cref="ResetView"/>.</summary>
    public void CaptureHomeView()
    {
        if (!IsFinite(Eye) || !IsFinite(Target)) return;
        HomeEye = Eye;
        HomeTarget = Target;
    }

    /// <summary>
    /// Orbits the camera around <see cref="Target"/> by degrees. Yaw rotates around world +Y;
    /// pitch is clamped to <see cref="MinOrbitPitchDegrees"/>..<see cref="MaxOrbitPitchDegrees"/>.
    /// Returns true when the view changed.
    /// </summary>
    public bool Orbit(float deltaYawDegrees, float deltaPitchDegrees)
    {
        if (!float.IsFinite(deltaYawDegrees) || !float.IsFinite(deltaPitchDegrees)) return false;
        if (MathF.Abs(deltaYawDegrees) < 1e-6f && MathF.Abs(deltaPitchDegrees) < 1e-6f) return false;
        if (!TryGetSpherical(Eye, Target, out var yaw, out var pitch, out var distance)) return false;

        var newYaw = yaw + deltaYawDegrees * VrmMath.DegToRad;
        var minPitch = MinOrbitPitchDegrees * VrmMath.DegToRad;
        var maxPitch = MaxOrbitPitchDegrees * VrmMath.DegToRad;
        var newPitch = Math.Clamp(pitch + deltaPitchDegrees * VrmMath.DegToRad, minPitch, maxPitch);
        var cosPitch = MathF.Cos(newPitch);
        var offset = new Vector3(
            MathF.Sin(newYaw) * cosPitch,
            MathF.Sin(newPitch),
            MathF.Cos(newYaw) * cosPitch) * distance;
        var newEye = Target + offset;
        if (!IsFinite(newEye)) return false;

        var changed = Vector3.DistanceSquared(newEye, Eye) > 1e-12f;
        Eye = newEye;
        return changed;
    }

    /// <summary>
    /// Scales the orbit distance by <paramref name="factor"/>. Values below 1 zoom in (closer),
    /// above 1 zoom out. Distance is clamped to <see cref="MinZoomDistance"/>..<see cref="MaxZoomDistance"/>.
    /// </summary>
    public bool ZoomByFactor(float factor)
    {
        if (!float.IsFinite(factor) || factor <= 0f) return false;
        if (!TryGetSpherical(Eye, Target, out _, out _, out var distance)) return false;

        var newDistance = Math.Clamp(distance * factor, MinZoomDistance, MaxZoomDistance);
        if (MathF.Abs(newDistance - distance) < 1e-6f) return false;

        var direction = (Eye - Target) / distance;
        var newEye = Target + direction * newDistance;
        if (!IsFinite(newEye)) return false;
        Eye = newEye;
        return true;
    }

    /// <summary>
    /// Pans both Eye and Target in the camera's local right/up plane (matches UniVRM VRM10RokuroCamera middle-drag grab).
    /// </summary>
    public bool Pan(float deltaRightNormalized, float deltaUpNormalized)
    {
        if (!float.IsFinite(deltaRightNormalized) || !float.IsFinite(deltaUpNormalized)) return false;
        if (MathF.Abs(deltaRightNormalized) < 1e-6f && MathF.Abs(deltaUpNormalized) < 1e-6f) return false;
        var dist = DistanceToTarget;
        if (dist <= Epsilon) return false;
        var forward = VrmMath.SafeNormalize(Target - Eye, -Vector3.UnitZ);
        var right = VrmMath.SafeNormalize(Vector3.Cross(forward, Up), Vector3.UnitX);
        var camUp = VrmMath.SafeNormalize(Vector3.Cross(right, forward), Vector3.UnitY);
        var shift = (right * deltaRightNormalized + camUp * deltaUpNormalized) * dist;
        if (!IsFinite(shift)) return false;
        Eye += shift;
        Target += shift;
        return true;
    }

    /// <summary>
    /// Builds a face-tracking camera positioned in front of the avatar's Head bone (matches VRM10Viewer FaceCameraTarget).
    /// </summary>
    public static StageCamera CreateFaceCamera(AvatarPose pose)
    {
        ArgumentNullException.ThrowIfNull(pose);
        var cam = new StageCamera { FieldOfViewDegrees = 26f, NearPlane = 0.04f, FarPlane = 12f };
        if (pose.Document.TryGetHumanoidNode(HumanoidBone.Head, out var headIdx) &&
            (uint)headIdx < (uint)pose.WorldMatrices.Length)
        {
            var headWorld = pose.WorldMatrices[headIdx];
            var headPos = VrmMath.ExtractTranslation(headWorld);
            var headRot = VrmMath.ExtractRotation(headWorld);
            var restWorld = pose.GetRestWorldRotation(headIdx);
            var deltaRot = VrmMath.SafeNormalize(headRot * Quaternion.Inverse(restWorld));
            var forwardAxis = pose.Document.Metadata.SpecVersion == VrmSpecVersion.Vrm0 ? -Vector3.UnitZ : Vector3.UnitZ;
            var rootRot = Quaternion.CreateFromAxisAngle(Vector3.UnitY, pose.RootYawRadians);
            var headFwd = VrmMath.SafeNormalize(Vector3.Transform(forwardAxis, deltaRot * rootRot), Vector3.UnitZ);
            var headUp = VrmMath.SafeNormalize(Vector3.Transform(Vector3.UnitY, deltaRot * rootRot), Vector3.UnitY);
            var target = headPos + headUp * (0.06f * pose.RootScale);
            var eye = target + headFwd * (0.62f * pose.RootScale);
            cam.SetView(eye, target);
        }
        return cam;
    }

    /// <summary>
    /// Builds a first-person POV camera anchored at the VRM FirstPerson bone + offset (matches VRM10FirstPersonSample).
    /// </summary>
    public static StageCamera CreateFirstPersonCamera(AvatarPose pose)
    {
        ArgumentNullException.ThrowIfNull(pose);
        var cam = new StageCamera { FieldOfViewDegrees = 62f, NearPlane = 0.03f, FarPlane = 40f };
        var doc = pose.Document;
        var anchorIdx = doc.FirstPersonBoneIndex >= 0
            ? doc.FirstPersonBoneIndex
            : (doc.TryGetHumanoidNode(HumanoidBone.Head, out var h) ? h : -1);
        if ((uint)anchorIdx < (uint)pose.WorldMatrices.Length)
        {
            var world = pose.WorldMatrices[anchorIdx];
            var offset = doc.FirstPersonBoneOffset != Vector3.Zero ? doc.FirstPersonBoneOffset : doc.LookAt.OffsetFromHeadBone;
            if (offset == Vector3.Zero) offset = new Vector3(0f, 0.06f, 0f);
            var eye = Vector3.Transform(offset, world);
            var headRot = VrmMath.ExtractRotation(world);
            var restWorld = pose.GetRestWorldRotation(anchorIdx);
            var deltaRot = VrmMath.SafeNormalize(headRot * Quaternion.Inverse(restWorld));
            var forwardAxis = doc.Metadata.SpecVersion == VrmSpecVersion.Vrm0 ? -Vector3.UnitZ : Vector3.UnitZ;
            var rootRot = Quaternion.CreateFromAxisAngle(Vector3.UnitY, pose.RootYawRadians);
            var fwd = VrmMath.SafeNormalize(Vector3.Transform(forwardAxis, deltaRot * rootRot), Vector3.UnitZ);
            cam.SetView(eye, eye + fwd * 2.0f);
        }
        return cam;
    }

    /// <summary>Restores the last captured home view (auto-frame or explicit SetView).</summary>
    public bool ResetView()
    {
        var changed = Vector3.DistanceSquared(Eye, HomeEye) > 1e-12f
            || Vector3.DistanceSquared(Target, HomeTarget) > 1e-12f
            || Vector3.DistanceSquared(Up, Vector3.UnitY) > 1e-12f;
        Eye = HomeEye;
        Target = HomeTarget;
        Up = Vector3.UnitY;
        return changed;
    }

    public StageCameraSnapshot Snapshot()
    {
        var distance = DistanceToTarget;
        return new StageCameraSnapshot(
            Eye,
            Target,
            Up,
            FieldOfViewDegrees,
            NearPlane,
            FarPlane,
            HomeEye,
            HomeTarget,
            distance,
            ZoomScale,
            OrbitYawDegrees,
            OrbitPitchDegrees,
            IsViewModified);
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

    private static bool TryGetSpherical(Vector3 eye, Vector3 target, out float yawRad, out float pitchRad, out float distance)
    {
        yawRad = 0f;
        pitchRad = 0f;
        distance = 0f;
        if (!IsFinite(eye) || !IsFinite(target)) return false;
        var offset = eye - target;
        distance = offset.Length();
        if (!float.IsFinite(distance) || distance <= Epsilon) return false;
        yawRad = MathF.Atan2(offset.X, offset.Z);
        pitchRad = MathF.Asin(Math.Clamp(offset.Y / distance, -1f, 1f));
        return true;
    }

    private static bool IsFinite(Vector3 value) =>
        float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);

    private static float NormalizeDegrees(float degrees)
    {
        if (!float.IsFinite(degrees)) return 0f;
        var wrapped = degrees % 360f;
        if (wrapped > 180f) wrapped -= 360f;
        if (wrapped <= -180f) wrapped += 360f;
        return wrapped;
    }
}

using System.Numerics;

using FuFuVrm;

namespace FuFuVrm.SpringBone;

/// <summary>
/// Clean-room collision primitives for spring bones. All functions take a candidate tail position
/// and return whether it was inside a collider, plus the resolved tail position.
/// </summary>
public static class SpringBoneCollisionMath
{
    /// <summary>Outside sphere: push the tail out to jointRadius + colliderRadius*scale, then re-project to bone length.</summary>
    public static bool TryResolveSphereOutside(
        Vector3 headPosition,
        float length,
        float jointRadius,
        float colliderRadius,
        float colliderScale,
        Vector3 colliderCenter,
        Vector3 nextTail,
        out Vector3 resolvedTail)
    {
        var minimumDistance = jointRadius + colliderRadius * colliderScale;
        if ((nextTail - colliderCenter).LengthSquared() <= minimumDistance * minimumDistance)
        {
            var direction = VrmMath.NormalizeSafe(nextTail - colliderCenter);
            var pushed = colliderCenter + direction * minimumDistance;
            resolvedTail = headPosition + VrmMath.NormalizeSafe(pushed - headPosition) * length;
            return true;
        }

        resolvedTail = default;
        return false;
    }

    /// <summary>
    /// Outside capsule: project the head onto the capsule segment and resolve as a sphere at that point
    /// (clamped to the segment's end points).
    /// </summary>
    public static bool TryResolveCapsuleOutside(
        Vector3 headPosition,
        float length,
        float jointRadius,
        float colliderRadius,
        float colliderScale,
        Vector3 capsuleStart,
        Vector3 capsuleEnd,
        Vector3 nextTail,
        out Vector3 resolvedTail)
    {
        var axis = capsuleEnd - capsuleStart;
        var axisLengthSquared = axis.LengthSquared();
        if (axisLengthSquared == 0f)
        {
            return TryResolveSphereOutside(
                headPosition, length, jointRadius, colliderRadius, colliderScale,
                capsuleStart, nextTail, out resolvedTail);
        }

        var direction = VrmMath.NormalizeSafe(axis);
        var projection = Vector3.Dot(direction, headPosition - capsuleStart);
        Vector3 sphereCenter;
        if (projection <= 0f)
        {
            sphereCenter = capsuleStart;
        }
        else if (projection >= MathF.Sqrt(axisLengthSquared))
        {
            sphereCenter = capsuleEnd;
        }
        else
        {
            sphereCenter = capsuleStart + direction * projection;
        }

        return TryResolveSphereOutside(
            headPosition, length, jointRadius, colliderRadius, colliderScale,
            sphereCenter, nextTail, out resolvedTail);
    }

    /// <summary>Plane: keep the tail at least jointRadius above the plane (normal is normalized internally).</summary>
    public static bool TryResolvePlane(
        Vector3 planePoint,
        Vector3 planeNormal,
        float jointRadius,
        Vector3 nextTail,
        out Vector3 resolvedTail)
    {
        var normal = VrmMath.NormalizeSafe(planeNormal);
        var distance = Vector3.Dot(nextTail - planePoint, normal) - jointRadius;
        if (distance < 0f)
        {
            resolvedTail = nextTail - normal * distance;
            return true;
        }

        resolvedTail = default;
        return false;
    }

    /// <summary>Inside sphere: keep the tail within (colliderRadius - jointRadius) of the center.</summary>
    public static bool TryResolveSphereInside(
        Vector3 center,
        float jointRadius,
        float colliderRadius,
        Vector3 nextTail,
        out Vector3 resolvedTail)
    {
        var offset = nextTail - center;
        var distance = colliderRadius - jointRadius - offset.Length();
        if (distance < 0f)
        {
            var normal = -VrmMath.NormalizeSafe(offset);
            resolvedTail = nextTail - normal * distance;
            return true;
        }

        resolvedTail = default;
        return false;
    }

    /// <summary>Inside capsule: keep the tail within (colliderRadius - jointRadius) of the capsule segment.</summary>
    public static bool TryResolveCapsuleInside(
        Vector3 capsuleStart,
        Vector3 capsuleEnd,
        float jointRadius,
        float colliderRadius,
        Vector3 nextTail,
        out Vector3 resolvedTail)
    {
        var axis = capsuleEnd - capsuleStart;
        var axisLengthSquared = axis.LengthSquared();
        if (axisLengthSquared == 0f)
        {
            return TryResolveSphereInside(capsuleStart, jointRadius, colliderRadius, nextTail, out resolvedTail);
        }

        var offset = nextTail - capsuleStart;
        var projection = Vector3.Dot(axis, offset);
        if (projection > axisLengthSquared)
        {
            offset -= axis;
        }
        else if (projection > 0f)
        {
            offset -= axis * (projection / axisLengthSquared);
        }

        var distance = colliderRadius - jointRadius - offset.Length();
        if (distance < 0f)
        {
            var normal = -VrmMath.NormalizeSafe(offset);
            resolvedTail = nextTail - normal * distance;
            return true;
        }

        resolvedTail = default;
        return false;
    }
}

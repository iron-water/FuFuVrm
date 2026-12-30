using System.Numerics;

using FuFuVrm;

namespace FuFuVrm.SpringBone;

/// <summary>
/// Direction clamps for the three VRM 1.0 spring-bone angle-limit shapes.
/// Input and output are unit "tail directions" expressed in the joint's limit space
/// (+Y is the authored bone axis, built by <see cref="VrmMath.GetAxisRotation"/>).
/// </summary>
public static class AngleLimitMath
{
    public static Vector3 Apply(AngleLimitSettings limit, Vector3 localDirection)
    {
        return limit.Kind switch
        {
            AngleLimitKind.Cone => ClampCone(localDirection, limit.Limit1),
            AngleLimitKind.Hinge => ClampHinge(localDirection, limit.Limit1),
            AngleLimitKind.Spherical => ClampSpherical(localDirection, limit.Limit1, limit.Limit2),
            _ => localDirection,
        };
    }

    /// <summary>Clamp into a cone around +Y: result.Y &gt;= cos(angle).</summary>
    public static Vector3 ClampCone(Vector3 tailDir, float limitAngle)
    {
        limitAngle = Math.Clamp(limitAngle, 0f, MathF.PI);
        var cos = MathF.Cos(limitAngle);
        if (tailDir.Y < cos)
        {
            var sinSquared = 1f - tailDir.Y * tailDir.Y;
            if (sinSquared <= VrmMath.SingularityEpsilon)
            {
                tailDir.X = 0f;
                tailDir.Z = MathF.Sqrt(1f - cos * cos);
            }
            else
            {
                var scale = MathF.Sqrt((1f - cos * cos) / sinSquared);
                tailDir.X *= scale;
                tailDir.Z *= scale;
            }

            tailDir.Y = cos;
        }

        return tailDir;
    }

    /// <summary>Hinge: keep the tail in the YZ plane (X = 0) and inside the half angle around +Y.</summary>
    public static Vector3 ClampHinge(Vector3 tailDir, float limitAngle)
    {
        limitAngle = Math.Clamp(limitAngle, 0f, MathF.PI);
        var yzLengthSquared = tailDir.Y * tailDir.Y + tailDir.Z * tailDir.Z;
        if (yzLengthSquared <= VrmMath.SingularityEpsilon)
        {
            return new Vector3(0f, 1f, 0f);
        }

        var yzLength = MathF.Sqrt(yzLengthSquared);
        var result = new Vector3(0f, tailDir.Y / yzLength, tailDir.Z / yzLength);
        var cos = MathF.Cos(limitAngle);
        if (result.Y < cos)
        {
            var sin = MathF.Sqrt(1f - cos * cos);
            var sign = result.Z < 0f ? -1f : 1f;
            result.Y = cos;
            result.Z = sin * sign;
        }

        return result;
    }

    /// <summary>Spherical: clamp pitch (YZ plane angle from +Y) and yaw (asin of X).</summary>
    public static Vector3 ClampSpherical(Vector3 tailDir, float limitPitch, float limitYaw)
    {
        limitPitch = Math.Clamp(limitPitch, 0f, MathF.PI);
        limitYaw = Math.Clamp(limitYaw, 0f, MathF.PI / 2f);

        float pitch;
        if (tailDir.Y <= -1f + VrmMath.SingularityEpsilon)
        {
            pitch = MathF.PI;
        }
        else if (MathF.Abs(tailDir.X) >= 1f - VrmMath.SingularityEpsilon)
        {
            pitch = 0f;
        }
        else
        {
            pitch = MathF.Atan2(tailDir.Z, tailDir.Y);
        }

        var yaw = MathF.Asin(Math.Clamp(tailDir.X, -1f, 1f));
        if (MathF.Abs(pitch) > limitPitch)
        {
            pitch = limitPitch * MathF.Sign(pitch);
        }

        if (MathF.Abs(yaw) > limitYaw)
        {
            yaw = limitYaw * MathF.Sign(yaw);
        }

        return new Vector3(
            MathF.Sin(yaw),
            MathF.Cos(yaw) * MathF.Cos(pitch),
            MathF.Cos(yaw) * MathF.Sin(pitch));
    }
}

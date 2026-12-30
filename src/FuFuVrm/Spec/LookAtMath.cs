using System.Numerics;

using FuFuVrm;
using FuFuVrm.SpringBone;

namespace FuFuVrm.Spec;

public readonly record struct LookAtEyeDirection(float Yaw, float Pitch)
{
    public static LookAtEyeDirection Multiply(LookAtEyeDirection direction, float scale) =>
        new(direction.Yaw * scale, direction.Pitch * scale);
}

/// <summary>
/// VRM 1.0 look-at math (pure degrees; yaw around +Y, pitch around +X in the look-at-origin frame).
/// </summary>
public static class LookAtMath
{
    private const float Rad2Deg = 180f / MathF.PI;

    /// <summary>
    /// Yaw / pitch (degrees) of a target expressed in the look-at origin space
    /// (+Z forward, +Y up, +X right). Mirrors Matrix4x4.CalcYawPitch on an identity matrix.
    /// </summary>
    public static LookAtEyeDirection CalcYawPitch(Vector3 localTarget)
    {
        var yaw = MathF.Atan2(localTarget.X, localTarget.Z) * Rad2Deg;
        var pitch = MathF.Atan2(localTarget.Y, MathF.Sqrt(localTarget.X * localTarget.X + localTarget.Z * localTarget.Z)) * Rad2Deg;
        return new LookAtEyeDirection(yaw, pitch);
    }

    public readonly record struct EyeBoneAngles(float Pitch, float LeftYaw, float RightYaw);

    /// <summary>
    /// LookAtType.bone: yaw/pitch mapped through the four curve mappers to left/right eye yaw and pitch
    /// (degrees). Sign conventions match UniVRM: positive yaw → +Y rotation, positive pitch → negative X.
    /// </summary>
    public static EyeBoneAngles ToBoneAngles(LookAtEyeDirection direction, VrmLookAt lookAt)
    {
        float leftYaw, rightYaw;
        if (direction.Yaw < 0f)
        {
            leftYaw = -lookAt.HorizontalOuter.Map(-direction.Yaw);
            rightYaw = -lookAt.HorizontalInner.Map(-direction.Yaw);
        }
        else
        {
            leftYaw = lookAt.HorizontalInner.Map(direction.Yaw);
            rightYaw = lookAt.HorizontalOuter.Map(direction.Yaw);
        }

        var pitch = direction.Pitch < 0f
            ? lookAt.VerticalDown.Map(-direction.Pitch)
            : -lookAt.VerticalUp.Map(direction.Pitch);

        return new EyeBoneAngles(pitch, leftYaw, rightYaw);
    }

    /// <summary>
    /// LookAtType.expression: weight dictionary for the four procedural look-at expressions
    /// (values clamped to [0,1]).
    /// </summary>
    public static Dictionary<string, float> ToExpressionWeights(LookAtEyeDirection direction, VrmLookAt lookAt)
    {
        var result = new Dictionary<string, float>(StringComparer.Ordinal)
        {
            ["lookRight"] = 0f,
            ["lookLeft"] = 0f,
            ["lookUp"] = 0f,
            ["lookDown"] = 0f,
        };

        if (direction.Yaw < 0f)
        {
            result["lookLeft"] = Math.Clamp(lookAt.HorizontalOuter.Map(MathF.Abs(direction.Yaw)), 0f, 1f);
        }
        else
        {
            result["lookRight"] = Math.Clamp(lookAt.HorizontalOuter.Map(MathF.Abs(direction.Yaw)), 0f, 1f);
        }

        if (direction.Pitch < 0f)
        {
            result["lookDown"] = Math.Clamp(lookAt.VerticalDown.Map(MathF.Abs(direction.Pitch)), 0f, 1f);
        }
        else
        {
            result["lookUp"] = Math.Clamp(lookAt.VerticalUp.Map(MathF.Abs(direction.Pitch)), 0f, 1f);
        }

        return result;
    }
}

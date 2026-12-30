using System.Numerics;

using FuFuVrm;
using FuFuVrm.Spec;
using FuFuVrm.SpringBone;

namespace FuFuVrm.MeshData;

/// <summary>
/// Skinning matrices from a <see cref="Skeleton"/> and a <see cref="VrmSkin"/>:
///   skinning[i] = InverseBindMatrices[i] * skeleton.GetWorldMatrix(Joints[i])
/// (System.Numerics row-vector order; VrmLib Skin.Skinning computes InverseMatrices[i] * Joints[i].Matrix
/// the same way). At the bind pose every skinning matrix is identity.
/// </summary>
public static class VrmSkinning
{
    /// <summary>Tolerance of <see cref="IsIdentity"/> / <see cref="CountNonIdentity"/> (VrmLib's Skin.IsIdentity checks translation against 1e-5).</summary>
    public const float IdentityTolerance = 1e-5f;

    public static Matrix4x4[] ComputeSkinningMatrices(Skeleton skeleton, VrmSkin skin)
    {
        ArgumentNullException.ThrowIfNull(skeleton);
        ArgumentNullException.ThrowIfNull(skin);
        if (skin.InverseBindMatrices.Length != skin.Joints.Length)
        {
            throw new InvalidOperationException(
                $"Skin '{skin.Name}': {skin.InverseBindMatrices.Length} inverse bind matrices for {skin.Joints.Length} joints.");
        }

        skeleton.UpdateWorld();
        var matrices = new Matrix4x4[skin.Joints.Length];
        for (var i = 0; i < matrices.Length; i++)
        {
            var joint = skin.Joints[i];
            if ((uint)joint >= (uint)skeleton.Count)
            {
                throw new InvalidOperationException(
                    $"Skin '{skin.Name}': joint node {joint} is outside the skeleton ({skeleton.Count} nodes).");
            }

            matrices[i] = skin.InverseBindMatrices[i] * skeleton.GetWorldMatrix(joint);
        }

        return matrices;
    }

    /// <summary>
    /// True when every entry of <paramref name="m"/> is within <paramref name="tolerance"/> of the identity.
    /// Deviation: VrmLib's Skin.IsIdentity requires bit-exact 0/1 in the 3x3 block and only tolerates
    /// translation within 1e-5; the clean-room version applies the uniform tolerance to all 16 entries.
    /// </summary>
    public static bool IsIdentity(in Matrix4x4 m, float tolerance = IdentityTolerance)
    {
        static bool Near(float value, float expected, float eps) => MathF.Abs(value - expected) <= eps;

        return Near(m.M11, 1f, tolerance) && Near(m.M12, 0f, tolerance) && Near(m.M13, 0f, tolerance) && Near(m.M14, 0f, tolerance)
            && Near(m.M21, 0f, tolerance) && Near(m.M22, 1f, tolerance) && Near(m.M23, 0f, tolerance) && Near(m.M24, 0f, tolerance)
            && Near(m.M31, 0f, tolerance) && Near(m.M32, 0f, tolerance) && Near(m.M33, 1f, tolerance) && Near(m.M34, 0f, tolerance)
            && Near(m.M41, 0f, tolerance) && Near(m.M42, 0f, tolerance) && Near(m.M43, 0f, tolerance) && Near(m.M44, 1f, tolerance);
    }

    /// <summary>How many skinning matrices are not identity (VrmLib's "not normalized" count).</summary>
    public static int CountNonIdentity(IReadOnlyList<Matrix4x4> skinningMatrices, float tolerance = IdentityTolerance)
    {
        ArgumentNullException.ThrowIfNull(skinningMatrices);
        var count = 0;
        for (var i = 0; i < skinningMatrices.Count; i++)
        {
            var matrix = skinningMatrices[i];
            if (!IsIdentity(in matrix, tolerance))
            {
                count++;
            }
        }

        return count;
    }
}

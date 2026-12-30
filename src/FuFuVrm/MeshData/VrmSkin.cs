using System.Numerics;

using FuFuVrm;
using FuFuVrm.Spec;
using FuFuVrm.SpringBone;

namespace FuFuVrm.MeshData;

/// <summary>
/// glTF skin: joint node indices + per-joint inverse bind matrices.
/// The matrices are stored in System.Numerics (row-vector) convention so that
/// skinning[i] = InverseBindMatrices[i] * skeleton.GetWorldMatrix(Joints[i]).
/// </summary>
public sealed class VrmSkin
{
    public string Name { get; set; } = string.Empty;

    /// <summary>Joint node indices (glTF skins[].joints), in skinning-matrix order.</summary>
    public int[] Joints { get; set; } = Array.Empty<int>();

    /// <summary>Inverse bind matrices (glTF skins[].inverseBindMatrices), aligned with <see cref="Joints"/>.</summary>
    public Matrix4x4[] InverseBindMatrices { get; set; } = Array.Empty<Matrix4x4>();

    /// <summary>Optional skeleton root node index (glTF skins[].skeleton); -1 when absent.</summary>
    public int SkeletonNode { get; set; } = -1;
}

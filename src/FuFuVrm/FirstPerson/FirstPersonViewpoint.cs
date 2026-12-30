using System.Numerics;

using FuFuVrm;
using FuFuVrm.Spec;
using FuFuVrm.SpringBone;

namespace FuFuVrm.FirstPerson;

/// <summary>
/// The first-person viewpoint — where the avatar owner's eye sits — and the offset that places it:
/// VRM 0.x <c>firstPerson.firstPersonBoneOffset</c> ≡ VRM 1.0 <c>lookAt.offsetFromHeadBone</c>
/// (MigrationVrmLookAtAndFirstPerson copies the former straight into the latter).
/// <para>The offset is expressed in the FIRST-PERSON BONE'S local space (not root space):</para>
/// <list type="bullet">
/// <item>VRM 0.x editor: <c>head.localToWorldMatrix.MultiplyPoint(FirstPersonOffset)</c>
/// (VRMFirstPersonEditor.OnSceneGUI moves the handle with it and stores it back through
/// <c>head.worldToLocalMatrix.MultiplyPoint(...)</c>).</item>
/// <item>VRM 1.0 runtime: <c>transform.position = humanoid.Head.TransformPoint(eyeOffsetValue)</c>
/// (Vrm10RuntimeLookAt.InitializeLookAtOriginTransform) — same head-local meaning, so the 0.x → 1.0
/// migration keeps the eye where it was.</item>
/// </list>
/// <para>Deviation inside UniVRM itself: <c>VRMFirstPerson</c>'s backup helper
/// (VrmGeometryBackup) instead treats <c>FirstPersonOffset</c> as ROOT space
/// (<c>((Component)_firstPerson).transform.TransformPoint(_firstPerson.FirstPersonOffset)</c>, restored through
/// <c>root.worldToLocalMatrix</c>) — only that round-trip is affected, and it restores the very same vector,
/// so this clean-room follows the head-local meaning (editor + look-at origin).</para>
/// </summary>
public static class FirstPersonViewpoint
{
    /// <summary>
    /// <c>HumanBodyBones.Head == 10</c> — the bone <c>VRMFirstPerson.SetDefault()</c> picks with
    /// <c>Animator.GetBoneTransform((HumanBodyBones)10)</c> (the magic 10 in the decompiled code).
    /// VRM 1.0 has no such lookup: <c>SetupAsync</c> always uses <c>vrmInstance.Humanoid.Head</c>.
    /// </summary>
    public const int HumanBodyBonesHead = 10;

    /// <summary>
    /// <c>VRMFirstPerson.SetDefault()</c>: <c>FirstPersonOffset = new Vector3(0f, 0.06f, 0f);</c>.
    /// The same (0, 0.06, 0) is the inspector default of <c>VRM10ObjectLookAt.OffsetFromHead</c>.
    /// <para>Caveat (documented, not modelled): on IMPORT the 0.x loader always overwrites the offset with the
    /// file value (<c>firstPerson.FirstPersonOffset = gltfFirstPerson.firstPersonBoneOffset;</c> in both the
    /// <c>firstPersonBone != -1</c> and the <c>SetDefault()</c> branch), so the 0.06 default only applies to a
    /// hand-authored component, never to a loaded VRM 0.x file that omits the key (that yields 0).
    /// <see cref="VrmDoc.LookAt"/> keeps the 0.06 initializer when the key is absent, which is right for
    /// VRM 1.0 (<c>if (src2.OffsetFromHeadBone != null)</c> only assigns when present) but is a known
    /// approximation for VRM 0.x files without <c>firstPersonBoneOffset</c>.</para>
    /// </summary>
    public static Vector3 DefaultOffset => new(0f, 0.06f, 0f);

    /// <summary>
    /// The eye point of the owner: <c>firstPersonBone.TransformPoint(offset)</c>, i.e. the offset scaled /
    /// rotated / translated by the first-person bone's world matrix (System.Numerics' row-vector
    /// <see cref="Vector3.Transform(Vector3, Matrix4x4)"/> is Unity's <c>TransformPoint</c>).
    /// </summary>
    public static Vector3 EyePoint(Skeleton skeleton, int firstPersonBoneNode, Vector3 offset)
    {
        ArgumentNullException.ThrowIfNull(skeleton);
        if (firstPersonBoneNode < 0 || firstPersonBoneNode >= skeleton.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(firstPersonBoneNode), firstPersonBoneNode,
                "First-person bone node index is outside the skeleton.");
        }

        return Vector3.Transform(offset, skeleton.GetWorldMatrix(firstPersonBoneNode));
    }

    /// <summary>
    /// The eye point straight from a document: VRM 0.x <c>firstPersonBoneOffset</c> and VRM 1.0
    /// <c>lookAt.offsetFromHeadBone</c> are both normalized into <see cref="VrmLookAt.OffsetFromHead"/>
    /// by the reader, so the same call serves both versions.
    /// </summary>
    public static Vector3 EyePoint(Skeleton skeleton, int firstPersonBoneNode, VrmDoc doc)
    {
        ArgumentNullException.ThrowIfNull(skeleton);
        ArgumentNullException.ThrowIfNull(doc);
        return EyePoint(skeleton, firstPersonBoneNode, doc.LookAt.OffsetFromHead);
    }
}

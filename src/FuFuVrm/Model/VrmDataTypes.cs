using System.Numerics;
using FuFuVrm.MToon;
using FuFuVrm.Spec;
using FuFuVrm.SpringBone;
using FuFuVrm.Textures;

namespace FuFuVrm;

public enum VrmSpecVersion
{
    GltfOnly = 0,
    Vrm0 = 1,
    Vrm1 = 2
}

public enum VrmAlphaMode
{
    Opaque = 0,
    Mask = 1,
    Blend = 2
}

public enum VrmColliderShape
{
    Sphere = 0,
    Capsule = 1,
    Plane = 2,
    SphereInside = 3,
    CapsuleInside = 4
}

public enum VrmAnimationInterpolation
{
    Step = 0,
    Linear = 1,
    CubicSpline = 2
}

public enum VrmAnimationPath
{
    Translation = 0,
    Rotation = 1,
    Scale = 2,
    Weights = 3
}

public sealed record VrmMetadata(
    string Title,
    string Version,
    string Author,
    string License,
    VrmSpecVersion SpecVersion)
{
    public int ThumbnailImageIndex { get; init; } = -1;
    public IReadOnlyList<string> Authors { get; init; } = [];
    public string CopyrightInformation { get; init; } = string.Empty;
    public string ContactInformation { get; init; } = string.Empty;
    public IReadOnlyList<string> References { get; init; } = [];
    public string ThirdPartyLicenses { get; init; } = string.Empty;
    public string AvatarPermission { get; init; } = string.Empty;
    public string AllowExcessivelyViolentUsage { get; init; } = string.Empty;
    public string AllowExcessivelySexualUsage { get; init; } = string.Empty;
    public string CommercialUsage { get; init; } = string.Empty;
    public string AllowPoliticalOrReligiousUsage { get; init; } = string.Empty;
    public string AllowAntisocialOrHateUsage { get; init; } = string.Empty;
    public string CreditNotation { get; init; } = string.Empty;
    public string AllowRedistribution { get; init; } = string.Empty;
    public string Modification { get; init; } = string.Empty;
    public string LicenseUrl { get; init; } = string.Empty;
    public string OtherLicenseUrl { get; init; } = string.Empty;
    public string OtherPermissionUrl { get; init; } = string.Empty;
    public string RawLicenseName { get; init; } = string.Empty;
}

public readonly record struct VrmTextureSampler(
    int WrapS = 10497,      // GL_REPEAT
    int WrapT = 10497,      // GL_REPEAT
    int MinFilter = 9987,   // GL_LINEAR_MIPMAP_LINEAR
    int MagFilter = 9729);  // GL_LINEAR

public sealed class VrmTextureImage
{
    public required string Name { get; init; }
    public required string MimeType { get; init; }
    public required byte[] EncodedBytes { get; init; }
    /// <summary>Source glTF images[] index so multiple textures sharing one image decode/upload once.</summary>
    public int ImageIndex { get; init; } = -1;
    public VrmTextureSampler Sampler { get; init; } = new();
}

public sealed class VrmMaterial
{
    public required string Name { get; init; }
    public Vector4 BaseColorFactor { get; init; } = Vector4.One;
    public Vector3 ShadeColorFactor { get; init; } = Vector3.One;
    public Vector3 EmissiveFactor { get; init; } = Vector3.Zero;
    public float EmissiveStrength { get; init; } = 1f;
    public Vector3 MatcapFactor { get; init; } = Vector3.Zero;
    public Vector3 RimColorFactor { get; init; } = Vector3.Zero;
    public float RimPower { get; init; } = 5.0f;
    public float ParametricRimLiftFactor { get; init; } = 0f;
    public float RimLightingMixFactor { get; init; } = 0f;
    public float ShadingShiftFactor { get; init; } = 0f;
    public float ShadingShiftTextureScale { get; init; } = 1f;
    public float ShadingToonyFactor { get; init; } = 0.9f;
    public float GiEqualizationFactor { get; init; } = 0.9f;
    public MToonOutlineWidthMode OutlineWidthMode { get; init; } = MToonOutlineWidthMode.None;
    /// <summary>Spec-accurate outline width factor (metres for worldCoordinates, half-viewport factor for screenCoordinates).</summary>
    public float OutlineWidth { get; init; } = 0f;
    public Vector3 OutlineColor { get; init; } = Vector3.Zero;
    public float OutlineLightingMixFactor { get; init; } = 0f;
    public int BaseColorTextureIndex { get; init; } = -1;
    public int ShadeTextureIndex { get; init; } = -1;
    public int NormalTextureIndex { get; init; } = -1;
    public float NormalScale { get; init; } = 1f;
    public int EmissiveTextureIndex { get; init; } = -1;
    public int MatcapTextureIndex { get; init; } = -1;
    public int RimMultiplyTextureIndex { get; init; } = -1;
    public int ShadingShiftTextureIndex { get; init; } = -1;
    public int OutlineWidthMultiplyTextureIndex { get; init; } = -1;
    public int UvAnimationMaskTextureIndex { get; init; } = -1;
    public float UvAnimationScrollXSpeed { get; init; } = 0f;
    public float UvAnimationScrollYSpeed { get; init; } = 0f;
    public float UvAnimationRotationSpeed { get; init; } = 0f;
    public TextureTransformData BaseTextureTransform { get; init; } = TextureTransformData.Identity;
    public TextureTransformData ShadeTextureTransform { get; init; } = TextureTransformData.Identity;
    public VrmAlphaMode AlphaMode { get; init; } = VrmAlphaMode.Opaque;
    public float AlphaCutoff { get; init; } = 0.5f;
    /// <summary>MToon transparent surfaces may still occlude later fragments. Does not imply a cutout.</summary>
    public bool TransparentWithZWrite { get; init; }
    /// <summary>Explicit transparent draw queue, or -1 for the mode's default.</summary>
    public int RenderQueue { get; init; } = -1;
    public bool DoubleSided { get; init; }
    /// <summary>Cull mode: 0 = Off, 1 = Front, 2 = Back (derived from DoubleSided when absent).</summary>
    public int CullMode { get; init; } = 2;
    public bool IsUnlit { get; init; }
    public bool IsMToon { get; init; }
    public float ReceiveShadowRate { get; init; } = 1f;
    public float ShadingGradeRate { get; init; } = 1f;
    public float LightColorAttenuation { get; init; } = 0f;
    public float IndirectLightIntensity { get; init; } = 0f;
}

public sealed class VrmMorphTarget
{
    public string Name { get; init; } = string.Empty;
    public Vector3[] PositionDeltas { get; init; } = [];
    public Vector3[]? NormalDeltas { get; init; }
    public Vector3[]? TangentDeltas { get; init; }
}

public sealed class VrmPrimitive
{
    public required Vector3[] Positions { get; init; }
    public required Vector3[] Normals { get; init; }
    public required Vector2[] TexCoords { get; init; }
    public Vector2[]? TexCoords1 { get; init; }
    public Vector4[]? Tangents { get; init; }
    public Vector4[]? Colors { get; init; }
    public required ushort[] JointIndices { get; init; } // 4 per vertex
    public required Vector4[] JointWeights { get; init; }
    public required uint[] Indices { get; init; }
    /// <summary>glTF primitive topology mode (default 4 = TRIANGLES).</summary>
    public int TopologyMode { get; init; } = 4;
    public int MaterialIndex { get; init; } = -1;
    public IReadOnlyList<VrmMorphTarget> MorphTargets { get; init; } = [];
}

public sealed class VrmMesh
{
    public required string Name { get; init; }
    public required IReadOnlyList<VrmPrimitive> Primitives { get; init; }
    public float[] DefaultMorphWeights { get; init; } = [];
}

public sealed class VrmNode
{
    public int Index { get; init; }
    public string Name { get; init; } = string.Empty;
    public int ParentIndex { get; set; } = -1;
    public int[] Children { get; init; } = [];
    public Vector3 LocalTranslation { get; init; } = Vector3.Zero;
    public Quaternion LocalRotation { get; init; } = Quaternion.Identity;
    public Vector3 LocalScale { get; init; } = Vector3.One;
    public int MeshIndex { get; init; } = -1;
    public int SkinIndex { get; init; } = -1;
}

public sealed class VrmSkin
{
    public string Name { get; init; } = string.Empty;
    public int SkeletonRootNodeIndex { get; init; } = -1;
    public required int[] JointNodeIndices { get; init; }
    public required Matrix4x4[] InverseBindMatrices { get; init; }
}

public sealed record VrmMorphBinding(int MeshIndex, int MorphTargetIndex, float Weight);

public enum VrmExpressionOverride
{
    None = 0,
    Block = 1,
    Blend = 2
}

public sealed class VrmExpression
{
    public required string Name { get; init; }
    public bool IsBinary { get; init; }
    public VrmExpressionOverride OverrideBlink { get; init; } = VrmExpressionOverride.None;
    public VrmExpressionOverride OverrideLookAt { get; init; } = VrmExpressionOverride.None;
    public VrmExpressionOverride OverrideMouth { get; init; } = VrmExpressionOverride.None;
    public IReadOnlyList<VrmMorphBinding> MorphBindings { get; init; } = [];
    public IReadOnlyList<VrmMaterialBinding> MaterialBindings { get; init; } = [];
}

/// <summary>VRM expression preset category helpers used by VRM 1.0 override validation.</summary>
public static class VrmExpressionKinds
{
    public static bool IsBlink(string? name) =>
        name is not null &&
        (name.Equals("blink", StringComparison.OrdinalIgnoreCase)
         || name.Equals("blinkLeft", StringComparison.OrdinalIgnoreCase)
         || name.Equals("blinkRight", StringComparison.OrdinalIgnoreCase));

    public static bool IsLookAt(string? name) =>
        name is not null &&
        (name.Equals("lookUp", StringComparison.OrdinalIgnoreCase)
         || name.Equals("lookDown", StringComparison.OrdinalIgnoreCase)
         || name.Equals("lookLeft", StringComparison.OrdinalIgnoreCase)
         || name.Equals("lookRight", StringComparison.OrdinalIgnoreCase));

    public static bool IsMouth(string? name) =>
        name is not null &&
        (name.Equals("aa", StringComparison.OrdinalIgnoreCase)
         || name.Equals("ih", StringComparison.OrdinalIgnoreCase)
         || name.Equals("ou", StringComparison.OrdinalIgnoreCase)
         || name.Equals("ee", StringComparison.OrdinalIgnoreCase)
         || name.Equals("oh", StringComparison.OrdinalIgnoreCase));
}

public enum VrmDiagnosticLevel
{
    Info = 0,
    Warning = 1,
    Error = 2
}

/// <summary>Structured loader/sampler diagnostic (code is stable; message is human readable).</summary>
public sealed record VrmDiagnostic(
    string Code,
    string Message,
    VrmDiagnosticLevel Level = VrmDiagnosticLevel.Warning,
    int NodeIndex = -1);

public sealed record VrmCollider(
    int NodeIndex,
    VrmColliderShape Shape,
    Vector3 Offset,
    Vector3 Tail,
    float Radius);

public sealed record VrmSpringJoint(
    float Stiffness,
    float GravityPower,
    Vector3 GravityDirection,
    float DragForce,
    float HitRadius)
{
    public AngleLimitSettings AngleLimit { get; init; }
}

public sealed class VrmSpringBoneChain
{
    /// <summary>VRM 1.0 overrides indexed like JointNodeIndices; VRM 0.x falls back to chain values.</summary>
    public VrmSpringJoint[] Joints { get; init; } = [];
    public int CenterNodeIndex { get; init; } = -1;
    public string Name { get; init; } = string.Empty;
    public required int[] JointNodeIndices { get; init; }
    public float Stiffness { get; init; } = 0.8f;
    public float GravityPower { get; init; } = 0.35f;
    public Vector3 GravityDirection { get; init; } = new(0f, -1f, 0f);
    public float DragForce { get; init; } = 0.38f;
    public float HitRadius { get; init; } = 0.03f;
    public int[] ColliderIndices { get; init; } = [];
}

public sealed record VrmLookAtSpec(
    float HorizontalInnerMaxDegrees = 18f,
    float HorizontalOuterMaxDegrees = 22f,
    float VerticalUpMaxDegrees = 14f,
    float VerticalDownMaxDegrees = 14f,
    float HeadMaxYawDegrees = 28f,
    float HeadMaxPitchDegrees = 18f)
{
    /// <summary>Explicit file range maps. Absent on procedural avatars retaining the host head-follow policy.</summary>
    public Vector4? InputMaxDegrees { get; init; }
    public bool ExpressionMode { get; init; }
    /// <summary>Offset from the head bone in local rig metres (VRM 1.0 lookAt.offsetFromHeadBone / 0.x firstPersonBoneOffset).</summary>
    public Vector3 OffsetFromHeadBone { get; init; } = Vector3.Zero;
}

/// <summary>
/// Semantic interpretation of an animation channel. <see cref="Node"/> is plain glTF node TRS/weights,
/// <see cref="Humanoid"/> retargets by humanoid bone, <see cref="Expression"/> samples translation.x
/// as an expression weight, and <see cref="LookAt"/> samples a local rotation as a gaze direction.
/// </summary>
public enum VrmAnimationChannelKind
{
    Node = 0,
    Humanoid = 1,
    Expression = 2,
    LookAt = 3
}

public sealed class VrmAnimationChannel
{
    public int TargetNodeIndex { get; init; } = -1;
    public HumanoidBone? TargetHumanoidBone { get; init; }
    public VrmAnimationChannelKind Kind { get; init; } = VrmAnimationChannelKind.Node;
    /// <summary>Target expression key when <see cref="Kind"/> is <see cref="VrmAnimationChannelKind.Expression"/>.</summary>
    public string ExpressionName { get; init; } = string.Empty;
    /// <summary>Source node name in the clip document (diagnostics only).</summary>
    public string SourceNodeName { get; init; } = string.Empty;
    public VrmAnimationPath Path { get; init; }
    public VrmAnimationInterpolation Interpolation { get; init; } = VrmAnimationInterpolation.Linear;
    public required float[] InputTimes { get; init; }
    public required float[] OutputValues { get; init; }
    public int ComponentStride { get; init; }
    public Quaternion SourceRestLocalRotation { get; init; } = Quaternion.Identity;
    public Quaternion SourceRestWorldRotation { get; init; } = Quaternion.Identity;
    public Quaternion SourceRestParentWorldRotation { get; init; } = Quaternion.Identity;
    public Vector3 SourceRestLocalTranslation { get; init; } = Vector3.Zero;
    public float SourceHipsHeight { get; init; }
    public VrmSpecVersion SourceSpecVersion { get; init; } = VrmSpecVersion.Vrm1;
}

public sealed class VrmAnimationClip
{
    public required string Name { get; init; }
    public float Duration { get; init; }
    public required IReadOnlyList<VrmAnimationChannel> Channels { get; init; }
    /// <summary>True when the source document declared <c>VRMC_vrm_animation</c>.</summary>
    public bool IsVrma { get; init; }
    // Authored VRMA translation keys are positions in the source hips parent's frame.
    internal Matrix4x4? SourceHipsParent { get; init; }
    /// <summary>Diagnostics collected while parsing this clip.</summary>
    public IReadOnlyList<VrmDiagnostic> Diagnostics { get; init; } = [];
    /// <summary>
    /// Document the clip was parsed from. Plain glTF clips keep bare node-index binding for
    /// compatibility; VRMA clips only allow bare node channels when the target is this same document.
    /// </summary>
    public VrmDocument? SourceDocument { get; internal set; }
}

public sealed class VrmDocument
{
    public required VrmMetadata Metadata { get; init; }
    public required IReadOnlyList<VrmNode> Nodes { get; init; }
    public required int[] RootNodeIndices { get; init; }
    public required IReadOnlyList<VrmMesh> Meshes { get; init; }
    public required IReadOnlyList<VrmSkin> Skins { get; init; }
    public required IReadOnlyList<VrmMaterial> Materials { get; init; }
    public required IReadOnlyList<VrmTextureImage> Textures { get; init; }
    public required IReadOnlyDictionary<HumanoidBone, int> HumanoidBones { get; init; }
    public required IReadOnlyDictionary<string, VrmExpression> Expressions { get; init; }
    public required IReadOnlyList<VrmCollider> Colliders { get; init; }
    public required IReadOnlyList<VrmSpringBoneChain> SpringBoneChains { get; init; }
    public VrmLookAtSpec LookAt { get; init; } = new();
    public IReadOnlyList<VrmAnimationClip> Animations { get; init; } = [];
    public IReadOnlyList<VrmNodeConstraint> NodeConstraints { get; init; } = [];
    public IReadOnlyList<VrmMeshAnnotation> FirstPersonMeshAnnotations { get; init; } = [];
    public int FirstPersonBoneIndex { get; init; } = -1;
    public Vector3 FirstPersonBoneOffset { get; init; } = Vector3.Zero;
    public IReadOnlyList<VrmDiagnostic> Diagnostics { get; init; } = [];
    /// <summary>VRMA <c>lookAt.node</c> source index, or -1 when not declared.</summary>
    public int VrmaLookAtNodeIndex { get; init; } = -1;
    public Vector3 VrmaLookAtOffsetFromHeadBone { get; init; } = Vector3.Zero;

    /// <summary>
    /// VRM 0.x models face -Z while VRM 1.0 / glTF models face +Z.
    /// Applying this root yaw aligns both specs toward the camera (+Z).
    /// </summary>
    public float DefaultForwardYawRadians => Metadata.SpecVersion == VrmSpecVersion.Vrm0 ? MathF.PI : 0f;

    public bool TryGetHumanoidNode(HumanoidBone bone, out int nodeIndex) =>
        HumanoidBones.TryGetValue(bone, out nodeIndex);
}

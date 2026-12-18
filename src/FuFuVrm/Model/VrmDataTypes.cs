using System.Numerics;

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
    Capsule = 1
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
    VrmSpecVersion SpecVersion);

public sealed class VrmTextureImage
{
    public required string Name { get; init; }
    public required string MimeType { get; init; }
    public required byte[] EncodedBytes { get; init; }
}

public sealed class VrmMaterial
{
    public required string Name { get; init; }
    public Vector4 BaseColorFactor { get; init; } = Vector4.One;
    public Vector3 ShadeColorFactor { get; init; } = new(0.62f, 0.70f, 0.84f);
    public Vector3 EmissiveFactor { get; init; } = Vector3.Zero;
    public Vector3 RimColorFactor { get; init; } = new(0.224f, 0.773f, 0.733f);
    public float RimPower { get; init; } = 3.2f;
    public float OutlineWidth { get; init; } = 1.0f;
    public Vector3 OutlineColor { get; init; } = new(0.04f, 0.06f, 0.11f);
    public int BaseColorTextureIndex { get; init; } = -1;
    public int ShadeTextureIndex { get; init; } = -1;
    public VrmAlphaMode AlphaMode { get; init; } = VrmAlphaMode.Opaque;
    public float AlphaCutoff { get; init; } = 0.5f;
    public bool DoubleSided { get; init; }
    public bool IsUnlit { get; init; }
}

public sealed class VrmMorphTarget
{
    public string Name { get; init; } = string.Empty;
    public Vector3[] PositionDeltas { get; init; } = [];
    public Vector3[]? NormalDeltas { get; init; }
}

public sealed class VrmPrimitive
{
    public required Vector3[] Positions { get; init; }
    public required Vector3[] Normals { get; init; }
    public required Vector2[] TexCoords { get; init; }
    public Vector4[]? Colors { get; init; }
    public required ushort[] JointIndices { get; init; } // 4 per vertex
    public required Vector4[] JointWeights { get; init; }
    public required uint[] Indices { get; init; }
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

public sealed class VrmExpression
{
    public required string Name { get; init; }
    public bool IsBinary { get; init; }
    public IReadOnlyList<VrmMorphBinding> MorphBindings { get; init; } = [];
}

public sealed record VrmCollider(
    int NodeIndex,
    VrmColliderShape Shape,
    Vector3 Offset,
    Vector3 Tail,
    float Radius);

public sealed class VrmSpringBoneChain
{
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
    float HeadMaxPitchDegrees = 18f);

public sealed class VrmAnimationChannel
{
    public int TargetNodeIndex { get; init; } = -1;
    public HumanoidBone? TargetHumanoidBone { get; init; }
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

    /// <summary>
    /// VRM 0.x models face -Z while VRM 1.0 / glTF models face +Z.
    /// Applying this root yaw aligns both specs toward the camera (+Z).
    /// </summary>
    public float DefaultForwardYawRadians => Metadata.SpecVersion == VrmSpecVersion.Vrm0 ? MathF.PI : 0f;

    public bool TryGetHumanoidNode(HumanoidBone bone, out int nodeIndex) =>
        HumanoidBones.TryGetValue(bone, out nodeIndex);
}

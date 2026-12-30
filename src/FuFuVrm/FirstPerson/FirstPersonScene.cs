using FuFuVrm;
using FuFuVrm.Spec;
using FuFuVrm.SpringBone;

namespace FuFuVrm.FirstPerson;

/// <summary>Description of one renderer node needed to apply first-person flags.</summary>
public sealed class FirstPersonRendererInfo
{
    public required int Node { get; init; }

    public string Name { get; init; } = string.Empty;

    public FirstPersonRendererKind Kind { get; init; } = FirstPersonRendererKind.Other;

    /// <summary>Skinned mesh bone node indices (ignored for other kinds).</summary>
    public IReadOnlyList<int> Bones { get; init; } = Array.Empty<int>();

    /// <summary>
    /// Skinned mesh only: whether the erased Auto mesh keeps at least one triangle.
    /// Only the VRM 0.x path consults this (an erased mesh with zero triangles is not instantiated there).
    /// </summary>
    public bool KeptTriangles { get; init; } = true;
}

/// <summary>One scene renderer after the first-person flags of a <see cref="VrmDoc"/> were resolved.</summary>
public sealed class FirstPersonAppliedRenderer
{
    public required int Node { get; init; }

    public required string Name { get; init; }

    public required VrmFirstPersonFlag Flag { get; init; }

    /// <summary>True when the flag came from VrmDoc.FirstPersonMeshAnnotations; false when it defaulted to Auto.</summary>
    public required bool Annotated { get; init; }

    public required FirstPersonDecision Decision { get; init; }

    /// <summary>Setup path this resolution was produced for (VRM 0.x / VRM 1.0).</summary>
    public VrmSpecVersion Version { get; init; } = VrmSpecVersion.Vrm1;

    /// <summary>Owner pass (isSelf) action for the original renderer.</summary>
    public FirstPersonVisibilityAction PrimaryAction => FirstPersonSemantics.GetAction(Decision.Primary);

    /// <summary>Owner pass (isSelf) action for the generated erased renderer (Keep when none is generated).</summary>
    public FirstPersonVisibilityAction HeadlessAction => FirstPersonSemantics.GetAction(Decision.Headless);

    /// <summary>
    /// Other-viewer pass (isSelf == false) action. Deliberately not <c>GetAction(Decision.Primary)</c>:
    /// for other viewers UniVRM only disables FirstPersonOnly and leaves every other flag — including
    /// ThirdPersonOnly — exactly as it was (<see cref="FirstPersonSemantics.GetOtherViewerAction"/>).
    /// </summary>
    public FirstPersonVisibilityAction ViewerAction => FirstPersonSemantics.GetOtherViewerAction(Flag);

    /// <summary>
    /// When the Auto split generates a headless renderer: whether it is enabled at creation.
    /// VRM 0.x → true; VRM 1.0 → false (created disabled, turned on by RuntimeGltfInstance.ShowMeshes()).
    /// </summary>
    public bool HeadlessStartsEnabled => Decision.GeneratesHeadlessMesh
        && FirstPersonSemantics.HeadlessRendererStartsEnabled(Version);

    /// <summary>"_headless_&lt;name&gt;" when the Auto split generates an erased renderer, otherwise null.</summary>
    public string? HeadlessName => Decision.GeneratesHeadlessMesh
        ? FirstPersonSemantics.GetHeadlessRendererName(Name)
        : null;
}

/// <summary>Result of applying VrmDoc.FirstPersonMeshAnnotations to a scene.</summary>
public sealed class FirstPersonResolution
{
    /// <summary>Every renderer of the scene, in scene order (annotated ones keep their flag, the rest default to Auto).</summary>
    public required IReadOnlyList<FirstPersonAppliedRenderer> Renderers { get; init; }

    /// <summary>Annotations whose node is not a renderer in this scene (ignored, reported for evidence).</summary>
    public required IReadOnlyList<VrmMeshAnnotation> Unresolved { get; init; }
}

/// <summary>
/// Scene-level first-person evaluation. Takes <c>VrmDoc.FirstPersonMeshAnnotations</c> plus minimal
/// renderer + skeleton facts and produces, per renderer, what UniVRM's first-person setup would do.
/// Renderers without an annotation default to <see cref="VrmFirstPersonFlag.Auto"/> (the VRM 1.0 importer
/// fills every unannotated renderer with auto; the VRM 0.x importer falls back to Auto when no
/// annotation matches the renderer's mesh).
/// </summary>
public sealed class FirstPersonScene
{
    private readonly Dictionary<int, FirstPersonRendererInfo> _byNode;
    private readonly List<FirstPersonRendererInfo> _ordered;

    public FirstPersonScene(
        Skeleton skeleton,
        int firstPersonBoneNode,
        IEnumerable<FirstPersonRendererInfo> renderers,
        VrmSpecVersion version = VrmSpecVersion.Vrm1)
    {
        ArgumentNullException.ThrowIfNull(skeleton);
        ArgumentNullException.ThrowIfNull(renderers);

        Skeleton = skeleton;
        FirstPersonBoneNode = firstPersonBoneNode;
        Version = version;
        _byNode = new Dictionary<int, FirstPersonRendererInfo>();
        _ordered = new List<FirstPersonRendererInfo>();
        foreach (var renderer in renderers)
        {
            if (!_byNode.TryAdd(renderer.Node, renderer))
            {
                throw new ArgumentException($"Duplicate renderer node {renderer.Node}.", nameof(renderers));
            }

            _ordered.Add(renderer);
        }
    }

    public Skeleton Skeleton { get; }

    /// <summary>The first-person bone (usually the head node; VRM 0.x keeps a separate firstPersonBone).</summary>
    public int FirstPersonBoneNode { get; }

    public VrmSpecVersion Version { get; }

    /// <summary>
    /// Whether the Auto rule treats this renderer as attached to the first-person bone:
    /// skinned mesh → any bone is the first-person bone or below it;
    /// mesh → the node itself is the first-person bone or below it.
    /// </summary>
    public bool IsHeadAffected(FirstPersonRendererInfo renderer)
    {
        ArgumentNullException.ThrowIfNull(renderer);
        return renderer.Kind switch
        {
            FirstPersonRendererKind.SkinnedMesh => renderer.Bones.Any(bone =>
                FirstPersonHierarchy.IsSelfOrDescendant(Skeleton, bone, FirstPersonBoneNode)),
            FirstPersonRendererKind.Mesh => FirstPersonHierarchy.IsSelfOrDescendant(Skeleton, renderer.Node, FirstPersonBoneNode),
            _ => false,
        };
    }

    /// <summary>Resolves every scene renderer for the owner (isSelf) or for other viewers.</summary>
    public FirstPersonResolution Resolve(VrmDoc doc, bool isSelf)
    {
        ArgumentNullException.ThrowIfNull(doc);

        var annotated = new Dictionary<int, VrmFirstPersonFlag>();
        var unresolved = new List<VrmMeshAnnotation>();
        foreach (var annotation in doc.FirstPersonMeshAnnotations)
        {
            if (!_byNode.ContainsKey(annotation.Node))
            {
                unresolved.Add(annotation);
                continue;
            }

            // Duplicate annotations for one renderer: the first entry wins
            // (VRM10ObjectFirstPerson.SetupAsync skips duplicated renderer paths).
            annotated.TryAdd(annotation.Node, annotation.Flag);
        }

        var applied = new List<FirstPersonAppliedRenderer>(_ordered.Count);
        foreach (var renderer in _ordered)
        {
            var annotatedFlag = annotated.TryGetValue(renderer.Node, out var flag);
            if (!annotatedFlag)
            {
                flag = VrmFirstPersonFlag.Auto;
            }

            var decision = FirstPersonSemantics.Resolve(
                flag,
                isSelf,
                renderer.Kind,
                IsHeadAffected(renderer),
                Version,
                renderer.KeptTriangles);

            applied.Add(new FirstPersonAppliedRenderer
            {
                Node = renderer.Node,
                Name = renderer.Name,
                Flag = flag,
                Annotated = annotatedFlag,
                Decision = decision,
                Version = Version,
            });
        }

        return new FirstPersonResolution { Renderers = applied, Unresolved = unresolved };
    }
}

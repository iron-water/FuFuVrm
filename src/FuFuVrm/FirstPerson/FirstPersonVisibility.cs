using FuFuVrm;
using FuFuVrm.Spec;
using FuFuVrm.SpringBone;

namespace FuFuVrm.FirstPerson;

/// <summary>Which renderer flavour a first-person mesh annotation points at.</summary>
public enum FirstPersonRendererKind
{
    /// <summary>Skinned mesh with a bone list (Unity SkinnedMeshRenderer).</summary>
    SkinnedMesh,

    /// <summary>Static mesh renderer (Unity MeshRenderer).</summary>
    Mesh,

    /// <summary>Any other renderer type (neither SkinnedMeshRenderer nor MeshRenderer).</summary>
    Other,
}

/// <summary>
/// The two visibility contexts a renderer can be shown in: for the avatar owner (first person)
/// and for everybody else (third person).
/// </summary>
public readonly record struct FirstPersonVisibility(bool FirstPerson, bool ThirdPerson)
{
    public static FirstPersonVisibility Both => new(true, true);
    public static FirstPersonVisibility None => new(false, false);
    public static FirstPersonVisibility FirstPersonOnly => new(true, false);
    public static FirstPersonVisibility ThirdPersonOnly => new(false, true);

    public bool IsVisible => FirstPerson || ThirdPerson;
}

/// <summary>What VRMFirstPerson.SetVisibility performs for a pair of visibility booleans.</summary>
public enum FirstPersonVisibilityAction
{
    /// <summary>Shown in both views: leave the renderer untouched.</summary>
    Keep,

    /// <summary>First-person only: move the renderer to the first-person-only layer.</summary>
    SetFirstPersonLayer,

    /// <summary>Third-person only: move the renderer to the third-person-only layer.</summary>
    SetThirdPersonLayer,

    /// <summary>Shown in neither view: renderer.enabled = false (layer unchanged).</summary>
    Disable,
}

/// <summary>
/// Resolved visibility for one annotated renderer: the original renderer (Primary) and, when the
/// Auto head split happens, the generated erased headless mesh (Headless).
/// </summary>
public readonly record struct FirstPersonDecision(
    FirstPersonVisibility Primary,
    FirstPersonVisibility Headless,
    bool GeneratesHeadlessMesh)
{
    public static FirstPersonDecision Single(FirstPersonVisibility primary) =>
        new(primary, FirstPersonVisibility.None, false);
}

/// <summary>
/// First-person flag semantics shared by UniVRM's VRM 0.x (VRMFirstPerson) and VRM 1.0
/// (VRM10ObjectFirstPerson) setup paths.
/// </summary>
public static class FirstPersonSemantics
{
    /// <summary>
    /// Visibility of a renderer for its flag, without the head split that
    /// <see cref="VrmFirstPersonFlag.Auto"/> performs for the owner.
    /// Only <see cref="VrmFirstPersonFlag.FirstPersonOnly"/> differs for other viewers:
    /// both UniVRM paths disable that renderer when isSelf == false, while everything else stays visible.
    /// </summary>
    public static FirstPersonVisibility GetVisibility(VrmFirstPersonFlag flag, bool isSelf) => flag switch
    {
        VrmFirstPersonFlag.Both => FirstPersonVisibility.Both,
        VrmFirstPersonFlag.FirstPersonOnly => isSelf ? FirstPersonVisibility.FirstPersonOnly : FirstPersonVisibility.None,
        VrmFirstPersonFlag.ThirdPersonOnly => FirstPersonVisibility.ThirdPersonOnly,
        VrmFirstPersonFlag.Auto => FirstPersonVisibility.Both,
        _ => throw new ArgumentOutOfRangeException(nameof(flag), flag, null),
    };

    /// <summary>Maps a visibility pair to the operation SetVisibility applies (layer move or disable).</summary>
    public static FirstPersonVisibilityAction GetAction(FirstPersonVisibility visibility) => visibility switch
    {
        { FirstPerson: true, ThirdPerson: true } => FirstPersonVisibilityAction.Keep,
        { FirstPerson: true, ThirdPerson: false } => FirstPersonVisibilityAction.SetFirstPersonLayer,
        { FirstPerson: false, ThirdPerson: true } => FirstPersonVisibilityAction.SetThirdPersonLayer,
        _ => FirstPersonVisibilityAction.Disable,
    };

    /// <summary>
    /// The other-viewer pass (isSelf == false) is NOT <c>GetAction(GetVisibility(flag, false))</c>.
    /// Both UniVRM paths only ever touch FirstPersonOnly there:
    /// <list type="bullet">
    /// <item>VRM 0.x <c>VRMFirstPerson.Setup(isSelf: false, setVisibility)</c>:
    /// FirstPersonOnly → <c>setVisibility(r, false, false)</c> (disable); Auto / Both / ThirdPersonOnly →
    /// <c>setVisibility(r, true, true)</c> (keep — SetVisibility leaves both-true renderers untouched).</item>
    /// <item>VRM 1.0 <c>VRM10ObjectFirstPerson.SetupAsync(isSelf: false)</c>: only
    /// <c>firstPersonOnly</c> is disabled (and removed from VisibleRenderers); no other flag has a branch.</item>
    /// </list>
    /// So a ThirdPersonOnly renderer keeps its layer for other viewers: it is already invisible in the
    /// first-person view through the layer culling mask, moving it again would be a no-op at best.
    /// </summary>
    public static FirstPersonVisibilityAction GetOtherViewerAction(VrmFirstPersonFlag flag) => flag switch
    {
        VrmFirstPersonFlag.FirstPersonOnly => FirstPersonVisibilityAction.Disable,
        VrmFirstPersonFlag.Both => FirstPersonVisibilityAction.Keep,
        VrmFirstPersonFlag.ThirdPersonOnly => FirstPersonVisibilityAction.Keep,
        VrmFirstPersonFlag.Auto => FirstPersonVisibilityAction.Keep,
        _ => throw new ArgumentOutOfRangeException(nameof(flag), flag, null),
    };

    /// <summary>Name of the generated erased-mesh renderer ("_headless_" + renderer name).</summary>
    public static string GetHeadlessRendererName(string rendererName) => "_headless_" + rendererName;

    /// <summary>
    /// Whether the generated erased ("_headless_…") renderer is <c>enabled</c> the moment it is created.
    /// <para>VRM 0.x (<c>VRMFirstPerson.CreateHeadlessModelForSkinnedMeshRenderer</c>): the headless
    /// GameObject gets <c>AddComponent&lt;SkinnedMeshRenderer&gt;()</c> and is never touched again →
    /// enabled (the Unity default) right away.</para>
    /// <para>VRM 1.0 (<c>VRM10ObjectFirstPerson.CreateHeadlessMeshAsync</c>): <c>((Renderer)erased).enabled = false</c>.
    /// It only becomes visible through <c>RuntimeGltfInstance.ShowMeshes()</c>, which enables every renderer
    /// still in VisibleRenderers — and SetupSelfRendererAsync did <c>runtime.AddRenderer(headless)</c>.
    /// That is why the VRM 1.0 first-person sample calls SetupAsync(…) BEFORE ShowMeshes():
    /// <c>LoadPathAsync(showMeshes: false)</c> → <c>Vrm.FirstPerson.SetupAsync(…)</c> → <c>ShowMeshes()</c>.</para>
    /// </summary>
    public static bool HeadlessRendererStartsEnabled(VrmSpecVersion version) => version switch
    {
        VrmSpecVersion.Vrm0 => true,
        VrmSpecVersion.Vrm1 => false,
        _ => throw new ArgumentOutOfRangeException(nameof(version), version, null),
    };

    /// <summary>
    /// Resolves one renderer's flag into actual visibility.
    /// </summary>
    /// <param name="flag">Authored first-person flag.</param>
    /// <param name="isSelf">true = own avatar (Auto split applies); false = other viewers.</param>
    /// <param name="kind">Renderer kind (only consulted for Auto).</param>
    /// <param name="headAffected">
    /// Auto only: for a SkinnedMeshRenderer whether at least one bone is the first-person bone itself
    /// or below it; for a MeshRenderer whether its node is the first-person bone or below it.
    /// </param>
    /// <param name="version">VRM 0.x / 1.0 setup path (only differs for the Auto edge cases below).</param>
    /// <param name="keptTriangles">VRM 0.x Auto only: whether the erased headless mesh keeps any triangle.</param>
    public static FirstPersonDecision Resolve(
        VrmFirstPersonFlag flag,
        bool isSelf,
        FirstPersonRendererKind kind = FirstPersonRendererKind.SkinnedMesh,
        bool headAffected = false,
        VrmSpecVersion version = VrmSpecVersion.Vrm1,
        bool keptTriangles = true)
    {
        if (flag != VrmFirstPersonFlag.Auto)
        {
            return FirstPersonDecision.Single(GetVisibility(flag, isSelf));
        }

        // The Auto split is an owner-only operation: other viewers see the original renderer in both views.
        if (!isSelf)
        {
            return FirstPersonDecision.Single(FirstPersonVisibility.Both);
        }

        switch (kind)
        {
            case FirstPersonRendererKind.SkinnedMesh when headAffected:
                // Original renderer → third-person-only layer, erased "_headless_" mesh → first-person-only layer.
                if (version == VrmSpecVersion.Vrm0 && !keptTriangles)
                {
                    // VRM 0.x destroys an erased mesh that has no triangles: the original still moves to third person only.
                    return new FirstPersonDecision(FirstPersonVisibility.ThirdPersonOnly, FirstPersonVisibility.None, false);
                }

                return new FirstPersonDecision(
                    FirstPersonVisibility.ThirdPersonOnly,
                    FirstPersonVisibility.FirstPersonOnly,
                    true);

            case FirstPersonRendererKind.SkinnedMesh:
                // No bone under the first-person bone: nothing is erased, the renderer stays visible in both views.
                return FirstPersonDecision.Single(FirstPersonVisibility.Both);

            case FirstPersonRendererKind.Mesh:
                // MeshRenderer is static geometry: only one attached under the first-person bone is hidden in first person.
                return FirstPersonDecision.Single(headAffected ? FirstPersonVisibility.ThirdPersonOnly : FirstPersonVisibility.Both);

            default:
                // VRM 1.0 throws NotImplementedException() for any other renderer kind; VRM 0.x silently leaves it visible.
                if (version == VrmSpecVersion.Vrm1)
                {
                    throw new NotSupportedException("VRM 1.0 auto first-person expects a SkinnedMeshRenderer or MeshRenderer.");
                }

                return FirstPersonDecision.Single(FirstPersonVisibility.Both);
        }
    }
}

/// <summary>
/// Hierarchy queries on the clean-room <see cref="Skeleton"/>.
/// Mirrors UniGLTF's Transform.Ancestors(), which yields the transform itself first.
/// </summary>
public static class FirstPersonHierarchy
{
    /// <summary>True when <paramref name="node"/> is <paramref name="ancestor"/> itself or one of its descendants.</summary>
    public static bool IsSelfOrDescendant(Skeleton skeleton, int node, int ancestor)
    {
        ArgumentNullException.ThrowIfNull(skeleton);
        if (node < 0 || node >= skeleton.Count || ancestor < 0 || ancestor >= skeleton.Count)
        {
            return false;
        }

        var current = node;
        while (current >= 0)
        {
            if (current == ancestor)
            {
                return true;
            }

            current = skeleton.Node(current).ParentIndex;
        }

        return false;
    }
}

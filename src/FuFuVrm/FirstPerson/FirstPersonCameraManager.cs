using FuFuVrm;
using FuFuVrm.Spec;
using FuFuVrm.SpringBone;

namespace FuFuVrm.FirstPerson;

/// <summary>
/// One camera + RawImage preview slot (VRMFirstPersonCameraManager.CameraWithRawImage).
/// TextureId 0 means "no render texture yet"; every new render texture gets a fresh id.
/// </summary>
public sealed class FirstPersonCameraSlot
{
    public bool HasCamera { get; set; }
    public bool HasImage { get; set; }

    /// <summary>Identity of the slot's RenderTexture (0 = null).</summary>
    public int TextureId { get; private set; }
    public int TextureWidth { get; private set; }
    public int TextureHeight { get; private set; }
    public int TextureDepth { get; private set; }

    /// <summary>Identity of the texture currently assigned to Camera.targetTexture (0 = none).</summary>
    public int CameraTargetTextureId { get; private set; }

    /// <summary>Identity of the texture currently assigned to RawImage.texture (0 = none).</summary>
    public int ImageTextureId { get; private set; }

    public int TextureAllocationCount { get; private set; }

    internal void AllocateAndBind(int width, int height, int depth)
    {
        TextureAllocationCount++;
        TextureId = TextureAllocationCount;
        TextureWidth = width;
        TextureHeight = height;
        TextureDepth = depth;
        CameraTargetTextureId = TextureId;
        ImageTextureId = TextureId;
    }
}

/// <summary>
/// VRM 0.x VRMFirstPersonCameraManager: with the main camera acting as the first-person view, the
/// other cameras are previewed in three quarter-screen render textures (top-left, top-right,
/// bottom-right). Pure data; no Unity Camera / RenderTexture / RawImage.
/// </summary>
public sealed class FirstPersonCameraManager
{
    private readonly List<int> _thirdPersonCameraIds = new();

    public FirstPersonCameraSlot TopLeft { get; } = new();
    public FirstPersonCameraSlot TopRight { get; } = new();
    public FirstPersonCameraSlot BottomRight { get; } = new();

    /// <summary>Camera.main when Reset ran (null when the scene has no main camera).</summary>
    public int? FirstPersonCameraId { get; private set; }

    /// <summary>Every other scene camera, in the order given to Reset.</summary>
    public IReadOnlyList<int> ThirdPersonCameraIds => _thirdPersonCameraIds;

    /// <summary>
    /// Reset(): Camera.main becomes the first-person camera and every other camera in the scene is
    /// collected as a third-person camera.
    /// </summary>
    public void Reset(IReadOnlyList<int> allCameraIds, int? mainCameraId)
    {
        ArgumentNullException.ThrowIfNull(allCameraIds);
        FirstPersonCameraId = mainCameraId;
        _thirdPersonCameraIds.Clear();
        foreach (var id in allCameraIds)
        {
            if (mainCameraId.HasValue && id == mainCameraId.Value)
            {
                continue;
            }

            _thirdPersonCameraIds.Add(id);
        }
    }

    /// <summary>Update(): the three preview slots target half the screen size (integer division).</summary>
    public void Update(int screenWidth, int screenHeight)
    {
        var width = screenWidth / 2;
        var height = screenHeight / 2;
        SetupRenderTarget(TopLeft, width, height);
        SetupRenderTarget(TopRight, width, height);
        SetupRenderTarget(BottomRight, width, height);
    }

    /// <summary>
    /// SetupRenderTarget(): a slot that has both a camera and an image gets a new depth-16 render
    /// texture when it has none or its size differs from width × height, and the camera's target
    /// texture plus the image's texture are re-bound to it. Slots missing either the camera or the
    /// image are skipped. Returns true when a new render texture was allocated.
    /// </summary>
    public static bool SetupRenderTarget(FirstPersonCameraSlot slot, int width, int height)
    {
        ArgumentNullException.ThrowIfNull(slot);
        if (!slot.HasCamera || !slot.HasImage)
        {
            return false;
        }

        if (slot.TextureId != 0 && slot.TextureWidth == width && slot.TextureHeight == height)
        {
            return false;
        }

        slot.AllocateAndBind(width, height, depth: 16);
        return true;
    }
}

/// <summary>Which camera of UniVRM's first-person sample rig a profile describes.</summary>
public enum FirstPersonCameraRole
{
    /// <summary>"FirstPerson" — the avatar owner's view (Camera.main).</summary>
    FirstPerson,

    /// <summary>"OutPov" — a third-person camera looking at the avatar.</summary>
    ThirdPerson,

    /// <summary>"OutFace" — the tightly clipped face close-up camera (third-person camera flavour).</summary>
    FaceCloseup,
}

/// <summary>Culling mask + clip planes of one first-person rig camera.</summary>
public readonly record struct FirstPersonCameraProfile(int CullingMask, float NearClipPlane, float FarClipPlane)
{
    /// <summary>True when a renderer on <paramref name="layer"/> is drawn through this profile.</summary>
    public bool Renders(int layer) => FirstPersonCameraCulling.Renders(CullingMask, layer);
}

/// <summary>
/// The layer side of the first-person rig: which layers each camera must cull.
/// <para>Evidence 1 — the (ilspy-stripped) class comment of VRMFirstPersonCameraManager.cs in the package source:</para>
/// <code>
/// * Default LayerをFirstPersonレイヤーとして使う / * 9番にThirdPerson Layerを追加する
/// * FirstPersonCameraはCullingMaskでThirdPerson Layerを除外
/// * ThirdPersonCameraはCullingMaskでDefault Layerを除外
/// * 首無しモデルはDefault Layerのみに所属するべし / * 首有りモデルはThirdPerson Layerのみに所属するべし
/// </code>
/// <para>The first half of that comment is stale: the code moved to two dedicated layers
/// (FIRSTPERSON_ONLY_LAYER = 9, THIRDPERSON_ONLY_LAYER = 10, names "VRMFirstPersonOnly"/"VRMThirdPersonOnly"),
/// so "Default Layer" is no longer the first-person layer.</para>
/// <para>Evidence 2 — both shipped first-person sample scenes (VRM/Samples~/FirstPersonSample and
/// VRM10/Samples~/VRM10FirstPersonSample) serialise the three cameras as:</para>
/// <list type="table">
/// <item><term>FirstPerson</term><description>near 0.3, far 1000, m_Bits 4294966271 = ~(1 &lt;&lt; 10) → culls VRMThirdPersonOnly</description></item>
/// <item><term>OutPov</term><description>near 0.3, far 1000, m_Bits 4294966783 = ~(1 &lt;&lt; 9) → culls VRMFirstPersonOnly</description></item>
/// <item><term>OutFace</term><description>near 0.01, far 2, m_Bits 4294966783 = ~(1 &lt;&lt; 9) → culls VRMFirstPersonOnly</description></item>
/// </list>
/// <para>So the samples confirm the code's layer numbers (9 = first-person-only, 10 = third-person-only) and
/// contradict the stale comment's "Default Layer". The culling masks are NOT set by any runtime code in the
/// package (the comment is the whole design note; the sample scene is where the masks actually live) — this
/// clean-room models them because they are what makes the layer moves visible at all: without the mask the
/// head (layer 10) would still be drawn by the first-person camera and the near plane would cut through it.</para>
/// </summary>
public static class FirstPersonCameraCulling
{
    /// <summary>Every layer (Unity's default culling mask, m_Bits = 4294967295).</summary>
    public const int AllLayers = ~0;

    public const float DefaultNearClipPlane = 0.3f;
    public const float DefaultFarClipPlane = 1000f;
    public const float FaceCloseupNearClipPlane = 0.01f;
    public const float FaceCloseupFarClipPlane = 2f;

    /// <summary>All layers except <paramref name="layer"/>: <c>~(1 &lt;&lt; layer)</c>. Throws outside 0..31.</summary>
    public static int MaskExcluding(int layer)
    {
        if (layer is < 0 or > 31)
        {
            throw new ArgumentOutOfRangeException(nameof(layer), layer, "Unity layers are 0..31.");
        }

        return ~(1 << layer);
    }

    /// <summary>Whether a renderer on <paramref name="layer"/> passes <paramref name="cullingMask"/>.</summary>
    public static bool Renders(int cullingMask, int layer) => (cullingMask & (1 << layer)) != 0;

    /// <summary>
    /// The culling mask of one rig camera: the first-person camera culls the third-person-only layer,
    /// every other (third-person) camera culls the first-person-only layer — which includes the
    /// Auto-split headless mesh, so the "防穿头" hiding survives the layer move at the culling level.
    /// </summary>
    public static int MaskFor(FirstPersonCameraRole role, FirstPersonLayerPair layers) => role switch
    {
        FirstPersonCameraRole.FirstPerson => MaskExcluding(layers.ThirdPersonOnly),
        FirstPersonCameraRole.ThirdPerson => MaskExcluding(layers.FirstPersonOnly),
        FirstPersonCameraRole.FaceCloseup => MaskExcluding(layers.FirstPersonOnly),
        _ => throw new ArgumentOutOfRangeException(nameof(role), role, null),
    };

    /// <summary>Mask + clip planes of one rig camera (values from the two shipped sample scenes).</summary>
    public static FirstPersonCameraProfile ProfileFor(FirstPersonCameraRole role, FirstPersonLayerPair layers) => role switch
    {
        FirstPersonCameraRole.FirstPerson => new(MaskFor(role, layers), DefaultNearClipPlane, DefaultFarClipPlane),
        FirstPersonCameraRole.ThirdPerson => new(MaskFor(role, layers), DefaultNearClipPlane, DefaultFarClipPlane),
        FirstPersonCameraRole.FaceCloseup => new(MaskFor(role, layers), FaceCloseupNearClipPlane, FaceCloseupFarClipPlane),
        _ => throw new ArgumentOutOfRangeException(nameof(role), role, null),
    };
}

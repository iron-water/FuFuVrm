using System.Numerics;

namespace FuFuVrm.Avalonia;

/// <summary>Viewport camera &amp; visibility mode for VRM FirstPerson evaluation.</summary>
public enum FirstPersonViewMode
{
    ThirdPerson = 0,
    FirstPerson = 1,
    Both = 2
}

/// <summary>
/// Runtime debug overlay &amp; UniVRM-aligned viewport gizmo options for <see cref="VrmCharacterView"/>.
/// All flags default to false/ThirdPerson so default character viewing remains visually clean.
/// </summary>
public sealed class VrmDebugOverlayOptions
{
    public bool ShowSkeleton { get; set; }
    public bool ShowBoxMan { get; set; }
    public bool ShowSpringBones { get; set; }
    public bool ShowColliders { get; set; }
    public bool ShowLookAt { get; set; }
    public bool ShowCloth { get; set; }
    public bool ShowFaceCameraPiP { get; set; }
    public bool EnableTargetMover { get; set; }
    public FirstPersonViewMode FirstPersonMode { get; set; } = FirstPersonViewMode.ThirdPerson;
    public HumanoidBone? SelectedBone { get; set; }
    public int SelectedSpringChainIndex { get; set; } = -1;
    public Vector3 TargetMoverWorldPosition { get; set; } = new(0f, 1.35f, 1.8f);
    public int FaceCameraSizeDip { get; set; } = 176;

    public bool AnyOverlayVisible =>
        ShowSkeleton || ShowBoxMan || ShowSpringBones || ShowColliders || ShowLookAt || ShowCloth || ShowFaceCameraPiP;
}

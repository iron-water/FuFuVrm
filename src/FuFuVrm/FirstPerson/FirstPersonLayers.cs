using FuFuVrm;
using FuFuVrm.Spec;
using FuFuVrm.SpringBone;

namespace FuFuVrm.FirstPerson;

/// <summary>The two layer indices first-person visibility moves renderers onto.</summary>
public readonly record struct FirstPersonLayerPair(int FirstPersonOnly, int ThirdPersonOnly);

/// <summary>
/// VRM 1.0 layer allocation (Vrm10FirstPersonLayerSettings): an explicit argument wins; otherwise the
/// project-defined named layer is used when it exists; otherwise the fixed default (9 / 10).
/// </summary>
public static class FirstPersonLayerSettings
{
    public const int DefaultFirstPersonOnlyLayer = 9;
    public const int DefaultThirdPersonOnlyLayer = 10;
    public const string FirstPersonOnlyLayerName = "VRMFirstPersonOnly";
    public const string ThirdPersonOnlyLayerName = "VRMThirdPersonOnly";

    /// <summary>
    /// GetLayer: explicit value → named layer (when the table knows it, i.e. != -1) → fallback.
    /// The layer-name lookup is not performed at all when an explicit layer is supplied.
    /// </summary>
    public static int ResolveLayer(int? explicitLayer, string layerName, int fallback, Func<string, int>? nameToLayer = null)
    {
        if (explicitLayer.HasValue)
        {
            return explicitLayer.Value;
        }

        var named = nameToLayer?.Invoke(layerName) ?? -1;
        return named != -1 ? named : fallback;
    }

    public static FirstPersonLayerPair ResolveVrm1(
        int? firstPersonOnlyLayer = null,
        int? thirdPersonOnlyLayer = null,
        Func<string, int>? nameToLayer = null) => new(
            ResolveLayer(firstPersonOnlyLayer, FirstPersonOnlyLayerName, DefaultFirstPersonOnlyLayer, nameToLayer),
            ResolveLayer(thirdPersonOnlyLayer, ThirdPersonOnlyLayerName, DefaultThirdPersonOnlyLayer, nameToLayer));
}

/// <summary>
/// VRM 0.x layer resolution (VRMFirstPerson.SetupLayers): a process-wide one-shot guarded by
/// TriedSetupLayer. The first call looks up "VRMFirstPersonOnly" / "VRMThirdPersonOnly"; a missing
/// name keeps the previous value (initially 9 / 10). Later calls return the cached pair without
/// touching the layer table again.
/// </summary>
public sealed class FirstPersonLayerBootstrap
{
    private bool _triedSetup;

    public FirstPersonLayerPair Layers { get; private set; } = new(
        FirstPersonLayerSettings.DefaultFirstPersonOnlyLayer,
        FirstPersonLayerSettings.DefaultThirdPersonOnlyLayer);

    public bool HasResolved => _triedSetup;

    public FirstPersonLayerPair EnsureLayers(Func<string, int>? nameToLayer = null)
    {
        if (_triedSetup)
        {
            return Layers;
        }

        _triedSetup = true;
        var first = nameToLayer?.Invoke(FirstPersonLayerSettings.FirstPersonOnlyLayerName) ?? -1;
        if (first != -1)
        {
            Layers = Layers with { FirstPersonOnly = first };
        }

        var third = nameToLayer?.Invoke(FirstPersonLayerSettings.ThirdPersonOnlyLayerName) ?? -1;
        if (third != -1)
        {
            Layers = Layers with { ThirdPersonOnly = third };
        }

        return Layers;
    }
}

/// <summary>Mutable stand-in for the renderer fields first-person setup touches (layer + enabled).</summary>
public sealed class FirstPersonRendererState
{
    public int Layer { get; set; }
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Whether the renderer is still registered in RuntimeGltfInstance.VisibleRenderers.
    /// <para>VRM 1.0 <c>SetupAsync(isSelf: false)</c> does <c>r.enabled = false; runtime.VisibleRenderers.Remove(r);</c>
    /// for FirstPersonOnly — so the later <c>ShowMeshes()</c> (which enables every renderer still in that list)
    /// cannot bring it back.</para>
    /// <para>VRM 0.x <c>SetVisibility(false, false)</c> only writes <c>renderer.enabled = false</c>; the renderer
    /// stays registered (there is no VisibleRenderers bookkeeping in VRMFirstPerson).</para>
    /// </summary>
    public bool InVisibleRenderers { get; set; } = true;

    /// <summary>Applies one SetVisibility action; Keep leaves both fields untouched.</summary>
    public void Apply(FirstPersonVisibilityAction action, FirstPersonLayerPair layers)
    {
        switch (action)
        {
            case FirstPersonVisibilityAction.Keep:
                break;
            case FirstPersonVisibilityAction.SetFirstPersonLayer:
                Layer = layers.FirstPersonOnly;
                break;
            case FirstPersonVisibilityAction.SetThirdPersonLayer:
                Layer = layers.ThirdPersonOnly;
                break;
            case FirstPersonVisibilityAction.Disable:
                Enabled = false;
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(action), action, null);
        }
    }

    /// <summary>
    /// Applies the other-viewer pass (isSelf == false) for one flag:
    /// <see cref="FirstPersonSemantics.GetOtherViewerAction"/>; VRM 1.0 also drops a disabled renderer
    /// from VisibleRenderers (<c>runtime.VisibleRenderers.Remove(r)</c>), VRM 0.x does not.
    /// Returns the action that was applied.
    /// </summary>
    public FirstPersonVisibilityAction ApplyOtherViewer(VrmFirstPersonFlag flag, VrmSpecVersion version)
    {
        var action = FirstPersonSemantics.GetOtherViewerAction(flag);
        if (action == FirstPersonVisibilityAction.Disable)
        {
            Enabled = false;
            if (version == VrmSpecVersion.Vrm1)
            {
                InVisibleRenderers = false;
            }
        }

        return action;
    }

    /// <summary>
    /// RuntimeGltfInstance.ShowMeshes(): <c>foreach (var r in VisibleRenderers) r.enabled = true;</c>
    /// — revives everything still registered, including the VRM 1.0 headless renderer
    /// (added by <c>runtime.AddRenderer(headless)</c>) and the VRM 0.x FirstPersonOnly renderers,
    /// but not the VRM 1.0 other-viewer FirstPersonOnly renderer that was removed from the list.
    /// </summary>
    public void ShowMeshes()
    {
        if (InVisibleRenderers)
        {
            Enabled = true;
        }
    }

    /// <summary>
    /// State of the erased renderer generated by an Auto split, the way UniVRM creates it:
    /// first-person-only layer in both versions, enabled right away for VRM 0.x
    /// (<c>AddComponent&lt;SkinnedMeshRenderer&gt;()</c>) and created disabled for VRM 1.0
    /// (<c>((Renderer)erased).enabled = false;</c> — it is afterwards <c>runtime.AddRenderer</c>'d, so
    /// <see cref="ShowMeshes"/> turns it on).
    /// </summary>
    public static FirstPersonRendererState ForHeadless(FirstPersonAppliedRenderer applied, FirstPersonLayerPair layers)
    {
        ArgumentNullException.ThrowIfNull(applied);
        if (!applied.Decision.GeneratesHeadlessMesh)
        {
            throw new InvalidOperationException($"Renderer '{applied.Name}' does not generate a headless renderer.");
        }

        return new FirstPersonRendererState
        {
            Layer = layers.FirstPersonOnly,
            Enabled = applied.HeadlessStartsEnabled,
        };
    }
}

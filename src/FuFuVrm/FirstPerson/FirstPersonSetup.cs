using FuFuVrm;
using FuFuVrm.Spec;
using FuFuVrm.SpringBone;

namespace FuFuVrm.FirstPerson;

/// <summary>
/// The one-shot <c>m_done</c> guard that both UniVRM first-person setup entry points carry, plus the
/// ordering difference around it:
/// <list type="bullet">
/// <item>VRM 0.x <c>VRMFirstPerson.Setup(bool isSelf, SetVisibilityFunc)</c>:
/// <code>if (m_done) return; m_done = true; …</code> — nothing runs before the guard, and
/// <c>SetupLayers()</c> is reached indirectly: the first <c>setVisibility</c> call inside the loop
/// calls <c>SetupLayers()</c> (the process-wide <c>TriedSetupLayer</c> bootstrap), i.e. a guarded
/// second call touches neither the layer table nor anything else.</item>
/// <item>VRM 1.0 <c>VRM10ObjectFirstPerson.SetupAsync(go, awaitCaller, isSelf, firstPersonOnlyLayer, thirdPersonOnlyLayer)</c>:
/// <code>layer = (GetFirstPersonOnlyLayer(firstPersonOnlyLayer), GetThirdPersonOnlyLayer(thirdPersonOnlyLayer));</code>
/// is evaluated <b>before</b> <code>if (m_done) return;</code> — so every call (including the guarded
/// ones) resolves the layer pair, including the LayerMask.NameToLayer lookups when no explicit layer
/// was passed, even though nothing is applied.</item>
/// </list>
/// The guard is per-component (one instance per VRMFirstPerson / VRM10ObjectFirstPerson), so the
/// second call is a no-op even when it asks for the other isSelf pass.
/// </summary>
public sealed class FirstPersonSetupGuard
{
    private bool _done;

    /// <summary>True once the setup pass has been claimed.</summary>
    public bool Done => _done;

    /// <summary>
    /// VRM 1.0 <c>SetupAsync</c>: resolve the layer pair first (every call), then claim the one-shot.
    /// Returns false when the pass was already done (nothing must be applied).
    /// </summary>
    public bool TryBeginVrm1(Func<FirstPersonLayerPair> resolveLayers, out FirstPersonLayerPair layers)
    {
        ArgumentNullException.ThrowIfNull(resolveLayers);
        layers = resolveLayers();
        return Claim();
    }

    /// <summary>
    /// VRM 0.x <c>Setup()</c>: <c>SetupLayers()</c> first (which is itself a one-shot bootstrap),
    /// then claim the one-shot.
    /// </summary>
    public bool TryBeginVrm0(FirstPersonLayerBootstrap bootstrap, Func<string, int>? nameToLayer, out FirstPersonLayerPair layers)
    {
        ArgumentNullException.ThrowIfNull(bootstrap);
        layers = bootstrap.EnsureLayers(nameToLayer);
        return Claim();
    }

    private bool Claim()
    {
        if (_done)
        {
            return false;
        }

        _done = true;
        return true;
    }
}

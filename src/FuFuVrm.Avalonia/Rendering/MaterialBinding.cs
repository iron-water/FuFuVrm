namespace FuFuVrm.Avalonia;

/// <summary>Render bucket a material is drawn in. Opaque covers glTF OPAQUE and MASK (cutout) modes.</summary>
public enum MaterialPass
{
    Opaque = 0,
    Blend = 1
}

/// <summary>
/// Result of resolving one texture index of a material against the document's probed textures.
/// <see cref="IsBound"/> is true when the renderer binds the decoded texture; a referenced but
/// unusable index sets <see cref="UsesWhiteFallback"/> and carries the <see cref="Issue"/>.
/// </summary>
public readonly record struct MaterialTextureSlot(
    int TextureIndex,
    bool IsBound,
    bool UsesWhiteFallback,
    MaterialTextureIssue Issue);

/// <summary>
/// Renderer-independent material plan: which pass draws the material, which outline pass applies,
/// and how its base/shade texture slots resolve. The GL renderer consumes this plan directly so
/// headless tests can verify the exact routing (including MToon <c>ShadeTextureIndex</c>).
/// </summary>
public sealed record MaterialRenderPlan(
    int MaterialIndex,
    string MaterialName,
    VrmAlphaMode AlphaMode,
    MaterialPass Pass,
    bool DoubleSided,
    bool IsUnlit,
    bool DrawsOutline,
    bool UsesShadeTexture,
    MaterialTextureSlot BaseColor,
    MaterialTextureSlot Shade)
{
    public bool WritesDepth { get; init; } = Pass == MaterialPass.Opaque;
    public int RenderQueue { get; init; } = Pass == MaterialPass.Blend ? 3000 : 2000;
}

public static class MaterialPlan
{
    /// <summary>Texture unit of the glTF base-color / MToon base texture.</summary>
    public const int BaseColorTextureUnit = 0;

    /// <summary>Texture unit of the MToon <c>shadeMultiplyTexture</c> (<see cref="VrmMaterial.ShadeTextureIndex"/>).</summary>
    public const int ShadeTextureUnit = 1;

    public const int MatcapTextureUnit = 2;
    public const int NormalTextureUnit = 3;
    public const int EmissiveTextureUnit = 4;

    public static MaterialPass ResolvePass(VrmAlphaMode alphaMode) =>
        alphaMode == VrmAlphaMode.Blend ? MaterialPass.Blend : MaterialPass.Opaque;

    public static bool WritesDepth(VrmMaterial material) =>
        material.AlphaMode != VrmAlphaMode.Blend || material.TransparentWithZWrite;

    public static int ResolveQueue(VrmMaterial material) => material.AlphaMode switch
    {
        VrmAlphaMode.Mask => 2450,
        VrmAlphaMode.Blend when material.RenderQueue is >= 2501 and <= 5000 => material.RenderQueue,
        VrmAlphaMode.Blend => material.TransparentWithZWrite ? 2501 : 3000,
        _ => 2000
    };

    /// <summary>
    /// Inverted-hull outlines are only drawn for opaque/masked materials with a non-zero outline factor;
    /// alpha-blended materials are skipped because the hull would expose a solid silhouette.
    /// </summary>
    public static bool ShouldDrawOutline(VrmMaterial material)
    {
        ArgumentNullException.ThrowIfNull(material);
        return material.AlphaMode != VrmAlphaMode.Blend && material.OutlineWidth > 1e-4f;
    }

    /// <summary>Convenience overload; decodes every texture payload once per call.</summary>
    public static MaterialRenderPlan Resolve(VrmMaterial material, int materialIndex, VrmDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return Resolve(material, materialIndex, MaterialDiagnostics.ProbeTextures(document));
    }

    public static MaterialRenderPlan Resolve(
        VrmMaterial material,
        int materialIndex,
        IReadOnlyList<MaterialTextureProbe> textureProbes)
    {
        ArgumentNullException.ThrowIfNull(material);
        ArgumentNullException.ThrowIfNull(textureProbes);

        var baseSlot = ResolveSlot(material.BaseColorTextureIndex, textureProbes);
        var shadeSlot = ResolveSlot(material.ShadeTextureIndex, textureProbes);
        var usesShadeTexture = !material.IsUnlit && shadeSlot.IsBound;
        if (shadeSlot.IsBound && !usesShadeTexture)
            shadeSlot = shadeSlot with { IsBound = false };

        return new MaterialRenderPlan(
            materialIndex,
            material.Name,
            material.AlphaMode,
            ResolvePass(material.AlphaMode),
            material.DoubleSided,
            material.IsUnlit,
            ShouldDrawOutline(material),
            usesShadeTexture,
            baseSlot,
            shadeSlot)
        {
            WritesDepth = WritesDepth(material),
            RenderQueue = ResolveQueue(material)
        };
    }

    private static MaterialTextureSlot ResolveSlot(int textureIndex, IReadOnlyList<MaterialTextureProbe> probes)
    {
        if (textureIndex < 0)
            return new MaterialTextureSlot(textureIndex, false, false, MaterialTextureIssue.None);
        if (textureIndex >= probes.Count)
            return new MaterialTextureSlot(textureIndex, false, true, MaterialTextureIssue.IndexOutOfRange);
        var probe = probes[textureIndex];
        if (!probe.IsUsable)
            return new MaterialTextureSlot(textureIndex, false, true, probe.Issue);
        return new MaterialTextureSlot(textureIndex, true, false, MaterialTextureIssue.None);
    }
}

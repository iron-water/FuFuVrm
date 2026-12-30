using FuFuVrm;
using FuFuVrm.Spec;

namespace FuFuVrm.MToon;

/// <summary>One material that actually draws an outline, with the bucket it lands in.</summary>
public sealed class MToonOutlinePassMaterial
{
    public required string MaterialName { get; init; }

    /// <summary><c>material.renderQueue</c> of the material (its opaque/transparent split decides the bucket).</summary>
    public required int RenderQueue { get; init; }

    public required MToonOutlineWidth OutlineWidth { get; init; }
}

/// <summary>
/// When does MToon10 need an outline pass, and in which URP pass does a material's outline end up?
///
/// Observed in MToonOutlineRenderFeature (VRM10.MToon10):
///   two RenderObjectsPass instances are created with the shader tag "MToonOutline":
///     · opaque      — RenderPassEvent 300 (AfterRenderingOpaques), RenderQueueType.Opaque (0)
///     · transparent — RenderPassEvent 450 (BeforeRenderingTransparents), RenderQueueType.Transparent (1)
///   both are enqueued on every renderer that mounts the feature; they only draw objects whose shader has a
///   pass tagged "MToonOutline", which MToon10 enables through the _MTOON_OUTLINE_WORLD / _MTOON_OUTLINE_SCREEN
///   keywords (i.e. outlineWidthMode != none with a positive width).
///
/// So "an outline pass is needed" = at least one material has <see cref="MToonOutlineWidth.HasOutline"/>; which of
/// the two passes it needs follows from its render queue (Unity's RenderQueueRange.opaque = 0..2500,
/// transparent = 2501..5000): Opaque (2000) and Cutout (2450) outlines land in the opaque pass, while
/// Transparent (3000 ± offset) and TransparentWithZWrite (2501 + offset) outlines land in the transparent pass.
/// </summary>
public sealed class MToonOutlinePassDescriptor
{
    public const string FeatureName = "MToonOutlineRenderFeature";
    public const string PassTag = "MToonOutline";

    /// <summary>URP RenderPassEvent.AfterRenderingOpaques — the pass that draws opaque-queue outlines.</summary>
    public const int OpaqueRenderPassEvent = 300;

    /// <summary>URP RenderPassEvent.BeforeRenderingTransparents — the pass that draws transparent-queue outlines.</summary>
    public const int TransparentRenderPassEvent = 450;

    /// <summary>Upper bound of Unity's opaque render queue range (RenderQueueRange.opaque).</summary>
    public const int OpaqueQueueUpperBound = 2500;

    public required bool GenerateOpaquePass { get; init; }

    public required bool GenerateTransparentPass { get; init; }

    public required IReadOnlyList<MToonOutlinePassMaterial> OpaqueOutlineMaterials { get; init; }

    public required IReadOnlyList<MToonOutlinePassMaterial> TransparentOutlineMaterials { get; init; }

    /// <summary>True when at least one outline pass has something to draw.</summary>
    public bool AnyPass => GenerateOpaquePass || GenerateTransparentPass;

    public int OutlineMaterialCount => OpaqueOutlineMaterials.Count + TransparentOutlineMaterials.Count;

    /// <summary>Builds the descriptor from resolved material states. Input order is preserved inside each bucket.</summary>
    public static MToonOutlinePassDescriptor Describe(IEnumerable<MToonRenderState> materials)
    {
        ArgumentNullException.ThrowIfNull(materials);

        var opaque = new List<MToonOutlinePassMaterial>();
        var transparent = new List<MToonOutlinePassMaterial>();

        foreach (var material in materials)
        {
            ArgumentNullException.ThrowIfNull(material);
            if (!material.HasOutline)
            {
                continue;
            }

            var entry = new MToonOutlinePassMaterial
            {
                MaterialName = material.MaterialName,
                RenderQueue = material.RenderQueue,
                OutlineWidth = material.OutlineWidth,
            };

            if (material.RenderQueue <= OpaqueQueueUpperBound)
            {
                opaque.Add(entry);
            }
            else
            {
                transparent.Add(entry);
            }
        }

        return new MToonOutlinePassDescriptor
        {
            GenerateOpaquePass = opaque.Count > 0,
            GenerateTransparentPass = transparent.Count > 0,
            OpaqueOutlineMaterials = opaque,
            TransparentOutlineMaterials = transparent,
        };
    }
}

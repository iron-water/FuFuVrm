using System.Numerics;

using FuFuVrm;
using FuFuVrm.Spec;

namespace FuFuVrm.MToon;

/// <summary>The glTF <c>material.alphaMode</c> as MToon10 sees it (UniVRM: <c>MToon10AlphaMode</c>).</summary>
public enum MToonAlphaMode
{
    Opaque = 0,
    Cutout = 1,
    Transparent = 2,
}

/// <summary>The validated <c>_TransparentWithZWrite</c> property (UniVRM: <c>MToon10TransparentWithZWriteMode</c>).</summary>
public enum MToonTransparentWithZWriteMode
{
    Off = 0,
    On = 1,
}

/// <summary>
/// <c>_OutlineWidthMode</c>. The numeric values are the VRMC_materials_mtoon enum
/// (none = 0 / worldCoordinates = 1 / screenCoordinates = 2) and double as the shader keyword selector
/// (1 → <c>_MTOON_OUTLINE_WORLD</c>, 2 → <c>_MTOON_OUTLINE_SCREEN</c>).
/// </summary>
public enum MToonOutlineWidthMode
{
    None = 0,
    WorldCoordinates = 1,
    ScreenCoordinates = 2,
}

/// <summary>
/// Outline width resolved for rendering: the width mode plus the mode-specific width value
/// (<c>outlineWidthFactor</c> for VRM 1.0, <c>_OutlineWidth</c> for the material).
///
/// Units (from UniVRM's own VRM 0.x → MToon10 migration, MToonMaterialMigrator):
///   · worldCoordinates — metres (0.x "outlineWidth" was scaled by 0.01 to become MToon10's factor);
///   · screenCoordinates — clip-space relative (0.x value was scaled by 0.01 × 0.5, see
///     <see cref="FromVrm0"/>). <see cref="ScreenPixelWidth"/> further assumes the factor is in
///     clip-space half-viewport units (NDC spans -1..1, so 1.0 = half the viewport height).
///     That last step is a derived model — the shader consuming <c>_OutlineWidth</c> was not decompiled.
/// </summary>
public readonly record struct MToonOutlineWidth(MToonOutlineWidthMode Mode, float Factor)
{
    /// <summary>An outline is actually drawn: the mode is not <c>none</c> and the width is positive.</summary>
    public bool HasOutline => Mode != MToonOutlineWidthMode.None && Factor > 0f;

    /// <summary>World-coordinate width in metres (0 for every other mode).</summary>
    public float WorldWidthMetres => Mode == MToonOutlineWidthMode.WorldCoordinates ? Factor : 0f;

    /// <summary>Screen-coordinate width factor (0 for every other mode).</summary>
    public float ScreenWidthFactor => Mode == MToonOutlineWidthMode.ScreenCoordinates ? Factor : 0f;

    /// <summary>
    /// World-coordinate outline width converted to pixels:
    /// the viewport height covers <c>2 · distance · tan(fov/2)</c> world units at that distance.
    /// Returns 0 when the mode is not <see cref="MToonOutlineWidthMode.WorldCoordinates"/> or an input is out of range.
    /// </summary>
    public float WorldPixelWidth(float distanceFromCamera, float verticalFovRadians, float viewportHeightPixels)
    {
        if (Mode != MToonOutlineWidthMode.WorldCoordinates || !(Factor > 0f))
        {
            return 0f;
        }

        if (!(distanceFromCamera > 0f) || !(viewportHeightPixels > 0f) || !(verticalFovRadians > 0f) || !(verticalFovRadians < MathF.PI))
        {
            return 0f;
        }

        var visibleHeight = 2f * distanceFromCamera * MathF.Tan(verticalFovRadians * 0.5f);
        return Factor / visibleHeight * viewportHeightPixels;
    }

    /// <summary>
    /// Screen-coordinate outline width converted to pixels under the half-viewport model
    /// (factor × viewportHeight / 2). Returns 0 when the mode is not
    /// <see cref="MToonOutlineWidthMode.ScreenCoordinates"/>.
    /// </summary>
    public float ScreenPixelWidth(float viewportHeightPixels)
    {
        if (Mode != MToonOutlineWidthMode.ScreenCoordinates || !(Factor > 0f) || !(viewportHeightPixels > 0f))
        {
            return 0f;
        }

        return Factor * viewportHeightPixels * 0.5f;
    }

    /// <summary>
    /// The VRM 0.x → MToon10 width conversion observed in MToonMaterialMigrator.TryMigrate:
    /// <c>None → 0</c>, <c>World → value × 0.01</c>, <c>Screen → value × 0.01 × 0.5</c>.
    /// (VRM 1.0 files are imported verbatim: <c>outlineWidthFactor</c> is already in MToon10 units.)
    /// </summary>
    public static MToonOutlineWidth FromVrm0(MToonOutlineWidthMode mode, float vrm0OutlineWidth) => mode switch
    {
        MToonOutlineWidthMode.None => new MToonOutlineWidth(mode, 0f),
        MToonOutlineWidthMode.WorldCoordinates => new MToonOutlineWidth(mode, vrm0OutlineWidth * 0.01f),
        MToonOutlineWidthMode.ScreenCoordinates => new MToonOutlineWidth(mode, vrm0OutlineWidth * 0.01f * 0.5f),
        _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, "Unknown outline width mode."),
    };
}

/// <summary>
/// Everything MToon10's validator resolves out of one material: pass state, render queue, keywords and
/// the outline width.
/// </summary>
public sealed class MToonRenderState
{
    public required string MaterialName { get; init; }

    public required MToonAlphaMode AlphaMode { get; init; }

    /// <summary>The <c>_TransparentWithZWrite</c> property value. Only meaningful for
    /// <see cref="MToonAlphaMode.Transparent"/>: opaque / cutout materials ignore it.</summary>
    public required MToonTransparentWithZWriteMode TransparentWithZWriteMode { get; init; }

    public required bool DoubleSided { get; init; }

    /// <summary>Unity cull mode: 0 = Off (double sided), 2 = Back.</summary>
    public required int CullMode { get; init; }

    /// <summary><c>renderQueueOffsetNumber</c> exactly as authored (0 when absent).</summary>
    public required int RequestedRenderQueueOffset { get; init; }

    /// <summary>The offset after MToon10's per-mode rules (forced to 0 for opaque/cutout, clamped to -9..0 or 0..9 for transparent).</summary>
    public required int RenderQueueOffset { get; init; }

    /// <summary><c>material.renderQueue</c>: 2000 opaque, 2450 cutout, 3000 + offset transparent, 2501 + offset transparent-with-zwrite.</summary>
    public required int RenderQueue { get; init; }

    /// <summary>Override tag "RenderType": Opaque / TransparentCutout / Transparent.</summary>
    public required string RenderType { get; init; }

    /// <summary>Unity BlendMode for <c>_M_SrcBlend</c> (1 One or 5 SrcAlpha).</summary>
    public required int SrcBlend { get; init; }

    /// <summary>Unity BlendMode for <c>_M_DstBlend</c> (0 Zero or 10 OneMinusSrcAlpha).</summary>
    public required int DstBlend { get; init; }

    /// <summary>Effective <c>_M_ZWrite</c>.</summary>
    public required bool ZWrite { get; init; }

    /// <summary>Effective <c>_M_AlphaToMask</c> (only cutout enables it).</summary>
    public required bool AlphaToMask { get; init; }

    /// <summary>Mode-derived shader keywords only (<c>_ALPHATEST_ON</c>, <c>_ALPHABLEND_ON</c>, <c>_MTOON_OUTLINE_*</c>);
    /// texture-derived keywords (_NORMALMAP, _MTOON_EMISSIVEMAP, …) are not modelled.</summary>
    public required IReadOnlyList<string> Keywords { get; init; }

    public required MToonOutlineWidth OutlineWidth { get; init; }

    /// <summary>Outline colour, as authored (glTF linear RGB; black when absent).</summary>
    public required Vector3 OutlineColor { get; init; }

    /// <summary>0 = fixed unlit outline colour, 1 = fully lit (absent = 0).</summary>
    public required float OutlineLightingMix { get; init; }

    /// <summary>Non-fatal notes (unknown alphaMode / outlineWidthMode / unmapped inputs).</summary>
    public required IReadOnlyList<string> Diagnostics { get; init; }

    public MToonOutlineWidthMode OutlineWidthMode => OutlineWidth.Mode;

    public bool HasOutline => OutlineWidth.HasOutline;
}

/// <summary>
/// Clean-room MToon10 pass state resolution (pure data, no Unity types).
///
/// Reproduces MToonValidator.SetUnityShaderPassSettings / SetUnityShaderVariants and the import mapping of
/// BuiltInVrm10MToonMaterialImporter:
///   OPAQUE  → RenderType Opaque,           One/Zero,          ZWrite 1, AlphaToMask 0, offset forced 0, queue 2000
///   MASK    → RenderType TransparentCutout, One/Zero,          ZWrite 1, AlphaToMask 1, offset forced 0, queue 2450
///   BLEND   → RenderType Transparent,       SrcAlpha/OneMinus, ZWrite 0, AlphaToMask 0, offset clamp(-9, 0), queue 3000 + offset
///   BLEND + transparentWithZWrite
///           → RenderType Transparent,       SrcAlpha/OneMinus, ZWrite 1, AlphaToMask 0, offset clamp(0, 9),  queue 2501 + offset
/// </summary>
public static class MToonRenderSemantics
{
    // UnityEngine.Rendering.BlendMode
    public const int BlendZero = 0;
    public const int BlendOne = 1;
    public const int BlendSrcAlpha = 5;
    public const int BlendOneMinusSrcAlpha = 10;

    // UnityEngine.Rendering.CullMode
    public const int CullOff = 0;
    public const int CullBack = 2;

    // Render queue anchors from MToonValidator.
    public const int OpaqueRenderQueue = 2000;
    public const int CutoutRenderQueue = 2450;
    public const int TransparentRenderQueue = 3000;
    public const int TransparentWithZWriteRenderQueue = 2501;
    public const int MinRenderQueueOffset = -9;
    public const int MaxRenderQueueOffset = 9;

    // RenderType override tag values (UnityRenderTag).
    public const string RenderTypeOpaque = "Opaque";
    public const string RenderTypeTransparentCutout = "TransparentCutout";
    public const string RenderTypeTransparent = "Transparent";

    // UnityAlphaModeKeyword / MToon10OutlineModeKeyword
    public const string AlphaTestKeyword = "_ALPHATEST_ON";
    public const string AlphaBlendKeyword = "_ALPHABLEND_ON";
    public const string AlphaPremultiplyKeyword = "_ALPHAPREMULTIPLY_ON";
    public const string OutlineWorldKeyword = "_MTOON_OUTLINE_WORLD";
    public const string OutlineScreenKeyword = "_MTOON_OUTLINE_SCREEN";

    /// <summary>
    /// Resolves one material from its <see cref="MToonData"/> (VRMC_materials_mtoon) plus the two values that
    /// live outside the extension: the glTF <paramref name="alphaMode"/> string and <c>doubleSided</c>.
    /// </summary>
    public static MToonRenderState Resolve(string materialName, MToonData? mtoon, string? alphaMode = null, bool doubleSided = false)
    {
        ArgumentNullException.ThrowIfNull(materialName);
        var diagnostics = new List<string>();

        var mode = ParseAlphaMode(alphaMode, diagnostics);
        var requestedOffset = mtoon?.RenderQueueOffsetNumber ?? 0;
        var zWriteMode = mtoon?.TransparentWithZWrite == true
            ? MToonTransparentWithZWriteMode.On
            : MToonTransparentWithZWriteMode.Off;

        string renderType;
        int srcBlend;
        int dstBlend;
        bool zWrite;
        bool alphaToMask;
        int effectiveOffset;
        int renderQueue;

        switch (mode)
        {
            case MToonAlphaMode.Opaque:
                renderType = RenderTypeOpaque;
                srcBlend = BlendOne;
                dstBlend = BlendZero;
                zWrite = true;
                alphaToMask = false;
                effectiveOffset = 0;
                renderQueue = OpaqueRenderQueue;
                break;

            case MToonAlphaMode.Cutout:
                renderType = RenderTypeTransparentCutout;
                srcBlend = BlendOne;
                dstBlend = BlendZero;
                zWrite = true;
                alphaToMask = true;
                effectiveOffset = 0;
                renderQueue = CutoutRenderQueue;
                break;

            case MToonAlphaMode.Transparent when zWriteMode == MToonTransparentWithZWriteMode.Off:
                renderType = RenderTypeTransparent;
                srcBlend = BlendSrcAlpha;
                dstBlend = BlendOneMinusSrcAlpha;
                zWrite = false;
                alphaToMask = false;
                effectiveOffset = Math.Clamp(requestedOffset, MinRenderQueueOffset, 0);
                renderQueue = TransparentRenderQueue + effectiveOffset;
                break;

            case MToonAlphaMode.Transparent:
                renderType = RenderTypeTransparent;
                srcBlend = BlendSrcAlpha;
                dstBlend = BlendOneMinusSrcAlpha;
                zWrite = true;
                alphaToMask = false;
                effectiveOffset = Math.Clamp(requestedOffset, 0, MaxRenderQueueOffset);
                renderQueue = TransparentWithZWriteRenderQueue + effectiveOffset;
                break;

            default:
                throw new ArgumentOutOfRangeException(nameof(alphaMode), mode, "Unhandled alpha mode.");
        }

        var outlineMode = ParseOutlineWidthMode(mtoon?.OutlineWidthMode, diagnostics);
        var outlineWidth = new MToonOutlineWidth(outlineMode, mtoon?.OutlineWidthFactor ?? 0f);

        var keywords = new List<string>();
        switch (mode)
        {
            case MToonAlphaMode.Cutout:
                keywords.Add(AlphaTestKeyword);
                break;
            case MToonAlphaMode.Transparent:
                keywords.Add(AlphaBlendKeyword);
                break;
        }

        switch (outlineMode)
        {
            case MToonOutlineWidthMode.WorldCoordinates:
                keywords.Add(OutlineWorldKeyword);
                break;
            case MToonOutlineWidthMode.ScreenCoordinates:
                keywords.Add(OutlineScreenKeyword);
                break;
        }

        return new MToonRenderState
        {
            MaterialName = materialName,
            AlphaMode = mode,
            TransparentWithZWriteMode = zWriteMode,
            DoubleSided = doubleSided,
            CullMode = doubleSided ? CullOff : CullBack,
            RequestedRenderQueueOffset = requestedOffset,
            RenderQueueOffset = effectiveOffset,
            RenderQueue = renderQueue,
            RenderType = renderType,
            SrcBlend = srcBlend,
            DstBlend = dstBlend,
            ZWrite = zWrite,
            AlphaToMask = alphaToMask,
            Keywords = keywords,
            OutlineWidth = outlineWidth,
            OutlineColor = mtoon?.OutlineColorFactor ?? Vector3.Zero,
            OutlineLightingMix = mtoon?.OutlineLightingMixFactor ?? 0f,
            Diagnostics = diagnostics,
        };
    }

    /// <summary>glTF alphaMode string → MToon10 alpha mode. Anything unrecognised falls back to Opaque (and is reported).</summary>
    public static MToonAlphaMode ParseAlphaMode(string? alphaMode, List<string>? diagnostics = null)
    {
        switch (alphaMode)
        {
            case null:
            case "OPAQUE":
                return MToonAlphaMode.Opaque;
            case "MASK":
                return MToonAlphaMode.Cutout;
            case "BLEND":
                return MToonAlphaMode.Transparent;
            default:
                diagnostics?.Add($"Unknown glTF alphaMode '{alphaMode}'; treated as OPAQUE.");
                return MToonAlphaMode.Opaque;
        }
    }

    /// <summary>VRMC_materials_mtoon <c>outlineWidthMode</c> → MToon10 outline mode. Absent or unknown → none.</summary>
    public static MToonOutlineWidthMode ParseOutlineWidthMode(string? outlineWidthMode, List<string>? diagnostics = null)
    {
        switch (outlineWidthMode)
        {
            case null:
            case "none":
                return MToonOutlineWidthMode.None;
            case "worldCoordinates":
                return MToonOutlineWidthMode.WorldCoordinates;
            case "screenCoordinates":
                return MToonOutlineWidthMode.ScreenCoordinates;
            default:
                diagnostics?.Add($"Unknown outlineWidthMode '{outlineWidthMode}'; treated as none.");
                return MToonOutlineWidthMode.None;
        }
    }
}

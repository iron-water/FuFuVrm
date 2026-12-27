using System.Text.Json;
using System.Text.Json.Serialization;

namespace FuFuVrm.Avalonia;

/// <summary>
/// Result of a <see cref="VrmCharacterView.CaptureFrameAsync"/> request.
/// <see cref="Success"/> is true only after a real OpenGL render and successful glReadPixels readback;
/// <see cref="IsPlaceholder"/> and <see cref="Scene"/> record whether the loaded asset was the procedural
/// placeholder (a placeholder capture never pretends to be a real model).
/// </summary>
public sealed class FrameCaptureResult
{
    public bool Success { get; init; }
    public bool VerifiedGlReadback { get; init; }
    public string Status { get; init; } = "unknown";
    public string Error { get; init; } = string.Empty;
    public int Width { get; init; }
    public int Height { get; init; }
    public string PixelSha256 { get; init; } = string.Empty;
    public string PngSha256 { get; init; } = string.Empty;
    public bool IsPlaceholder { get; init; }
    public FrameCaptureSceneInfo Scene { get; init; } = new();

    [JsonIgnore]
    public byte[]? PngBytes { get; init; }

    public string ToJson(bool indented = true) => FrameCaptureJson.Serialize(this, indented);
}

public static class FrameCaptureJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    public static string Serialize<T>(T value, bool indented = true)
    {
        var options = indented
            ? Options
            : new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = false };
        return JsonSerializer.Serialize(value, options);
    }
}

/// <summary>Scene/backend/asset/camera/lighting metadata captured together with the GL pixels.</summary>
public sealed class FrameCaptureSceneInfo
{
    public string Library { get; init; } = "FuFuVrm.Avalonia";
    public string LibraryVersion { get; init; } = string.Empty;
    public string CoreLibraryVersion { get; init; } = string.Empty;
    public string ColorSpace { get; init; } =
        "RGBA8 premultiplied alpha framebuffer readback; shader math in linear floats; no explicit sRGB transfer in renderer";
    public string Background { get; init; } = "transparent (glClearColor 0,0,0,0)";
    public FrameCaptureBackendInfo Backend { get; init; } = new();
    public FrameCaptureAssetInfo Asset { get; init; } = new();
    public FrameCaptureCameraInfo Camera { get; init; } = new();
    public FrameCaptureLightingInfo Lighting { get; init; } = new();
    public FrameCaptureMaterialsInfo Materials { get; init; } = new();
    public FrameCaptureSimulationInfo Simulation { get; init; } = new();
}

public sealed class FrameCaptureBackendInfo
{
    public string Kind { get; init; } = "Uninitialized";
    public string ApiVersion { get; init; } = string.Empty;
    public string GlVersionString { get; init; } = string.Empty;
    public string Vendor { get; init; } = string.Empty;
    public string Renderer { get; init; } = string.Empty;
    public string RendererDiagnostics { get; init; } = string.Empty;
    public bool GlInitAttempted { get; init; }
    public bool GlAvailable { get; init; }
    public bool IsFallback2D { get; init; }
    public bool IsForced2D { get; init; }
    public string Readback { get; init; } = "not performed";
    public int FramebufferId { get; init; } = -1;
    public string MaterialDiagnostics { get; init; } = string.Empty;
}

public sealed class FrameCaptureAssetInfo
{
    public bool LoadSucceeded { get; init; }
    public string Source { get; init; } = "none";
    public string RequestedPath { get; init; } = string.Empty;
    public string ManifestPath { get; init; } = string.Empty;
    public string ManifestSha256 { get; init; } = string.Empty;
    public string ModelPath { get; init; } = string.Empty;
    public string ModelSha256 { get; init; } = string.Empty;
    public bool IsPlaceholder { get; init; }
    public string Message { get; init; } = string.Empty;
    public List<string> Warnings { get; init; } = [];
    public string DocumentTitle { get; init; } = string.Empty;
    public string DocumentVersion { get; init; } = string.Empty;
    public string DocumentAuthor { get; init; } = string.Empty;
    public string DocumentLicense { get; init; } = string.Empty;
    public string DocumentSpecVersion { get; init; } = string.Empty;
    public int NodeCount { get; init; }
    public int MeshCount { get; init; }
    public int PrimitiveCount { get; init; }
    public int SkinCount { get; init; }
    public int MaterialCount { get; init; }
    public int TextureCount { get; init; }
    public int AnimationCount { get; init; }
    public int ExpressionCount { get; init; }
    public int SpringBoneChainCount { get; init; }
    public float RootScale { get; init; }
    public string DocumentStructureSha256 { get; init; } = string.Empty;
}

public sealed class FrameCaptureCameraInfo
{
    public float[] Eye { get; init; } = [];
    public float[] Target { get; init; } = [];
    public float[] Up { get; init; } = [];
    public float[] HomeEye { get; init; } = [];
    public float[] HomeTarget { get; init; } = [];
    public float FieldOfViewDegrees { get; init; }
    public float NearPlane { get; init; }
    public float FarPlane { get; init; }
    public int ViewportWidth { get; init; }
    public int ViewportHeight { get; init; }
    public float AspectRatio { get; init; }
    public float DistanceToTarget { get; init; }
    public float ZoomScale { get; init; }
    public float OrbitYawDegrees { get; init; }
    public float OrbitPitchDegrees { get; init; }
    public bool IsViewModified { get; init; }
}

public sealed class FrameCaptureLightingInfo
{
    public string Model { get; init; } = "inverted-hull outline + cel/pop-art NPR fill";
    public float[] LightDirection { get; init; } = [];
    public float ShadowThreshold { get; init; }
    public float ShadowSmoothness { get; init; }
    public float ShadowTintStrength { get; init; }
    public float[] RimColor { get; init; } = [];
    public float RimIntensity { get; init; }
    public float RimPower { get; init; }
    public float[] SecondaryRimColor { get; init; } = [];
    public float SecondaryRimIntensity { get; init; }
    public bool OutlineEnabled { get; init; }
    public float OutlineWidth { get; init; }
    public float[] OutlineColor { get; init; } = [];
    public float HalftoneStrength { get; init; }
    public float HalftoneScale { get; init; }
    public float ScanlineStrength { get; init; }
    public float SaturationBoost { get; init; }
    public bool AlphaToCoverage { get; init; }
    public bool GroundShadowEnabled { get; init; }
    public float GroundShadowOpacity { get; init; }
    public float[] GroundShadowColor { get; init; } = [];
}

public sealed class FrameCaptureMaterialsInfo
{
    public int Count { get; init; }
    public int TextureCount { get; init; }
    public List<FrameCaptureMaterialInfo> Items { get; init; } = [];
}

public sealed class FrameCaptureMaterialInfo
{
    public string Name { get; init; } = string.Empty;
    public float[] BaseColorFactor { get; init; } = [];
    public float[] ShadeColorFactor { get; init; } = [];
    public float[] EmissiveFactor { get; init; } = [];
    public float[] RimColorFactor { get; init; } = [];
    public float RimPower { get; init; }
    public float OutlineWidth { get; init; }
    public float[] OutlineColor { get; init; } = [];
    public int BaseColorTextureIndex { get; init; }
    public int ShadeTextureIndex { get; init; }
    public string AlphaMode { get; init; } = string.Empty;
    public float AlphaCutoff { get; init; }
    public bool WritesDepth { get; init; }
    public int RenderQueue { get; init; }
    public bool DoubleSided { get; init; }
    public bool IsUnlit { get; init; }
}

public sealed class FrameCaptureSimulationInfo
{
    public bool AutoStepping { get; init; }
    public bool Paused { get; init; }
    public long FixedSteps { get; init; }
    public double SimulatedSeconds { get; init; }
    public double DroppedSeconds { get; init; }
    public double ClearedBacklogSeconds { get; init; }
    public float AccumulatorSeconds { get; init; }
    public int AdvanceCalls { get; init; }
    public int MaxStepsInOneAdvance { get; init; }
    public int BacklogClears { get; init; }
    public long RejectedExternalAdvances { get; init; }
    public long SuppressedAutoAdvances { get; init; }
    public float StepSeconds { get; init; }
    public int MaxCatchUpSteps { get; init; }
    public float RuntimeElapsedSeconds { get; init; }
    public int TargetFps { get; init; }
    public bool TrackPointerWithLookAt { get; init; }
    public bool CameraInteractionEnabled { get; init; }
}

using System.Numerics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SkiaSharp;

namespace FuFuVrm.Avalonia;

internal readonly record struct FrameCaptureLiveGlInfo(
    string Kind,
    string ApiVersion,
    string GlVersionString,
    string Vendor,
    string Renderer,
    string RendererDiagnostics,
    bool GlInitAttempted,
    bool GlAvailable,
    bool IsFallback2D,
    bool IsForced2D,
    int FramebufferId);

internal static class FrameCapture
{
    public static bool TryEncodePng(byte[] rgbaTopDown, int width, int height, out byte[] png, out string error)
    {
        png = [];
        error = string.Empty;
        try
        {
            var info = new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul);
            using var bitmap = new SKBitmap(info);
            if (bitmap.GetPixels() == IntPtr.Zero)
            {
                error = "SkiaSharp returned a null pixel pointer for PNG encoding.";
                return false;
            }

            Marshal.Copy(rgbaTopDown, 0, bitmap.GetPixels(), rgbaTopDown.Length);
            using var image = SKImage.FromBitmap(bitmap);
            using var data = image.Encode(SKEncodedImageFormat.Png, 100);
            if (data is null || data.Size == 0)
            {
                error = "SkiaSharp PNG encoder returned no data.";
                return false;
            }

            png = data.ToArray();
            return true;
        }
        catch (Exception ex)
        {
            error = $"{ex.GetType().Name}: {ex.Message}";
            return false;
        }
    }
}

internal static class FrameCaptureResultFactory
{
    public static FrameCaptureResult CreateFailure(string status, string error, FrameCaptureSceneInfo scene)
    {
        return new FrameCaptureResult
        {
            Success = false,
            VerifiedGlReadback = false,
            Status = status,
            Error = error,
            Width = scene.Camera.ViewportWidth,
            Height = scene.Camera.ViewportHeight,
            IsPlaceholder = scene.Asset.IsPlaceholder,
            Scene = scene
        };
    }
}

/// <summary>
/// Builds the full capture annotation set: backend identity, actual loaded asset path and SHA-256,
/// camera pose, lighting/style parameters, material parameters and simulation telemetry.
/// </summary>
internal static class FrameCaptureSceneBuilder
{
    public static FrameCaptureSceneInfo Build(VrmCharacterView view, FrameCaptureLiveGlInfo? live, int width, int height)
    {
        ArgumentNullException.ThrowIfNull(view);
        var snapshot = view.GetDiagnostics();
        var document = view.Controller.Runtime.Document;
        var style = view.ShaderStyle;
        var camera = view.Camera.Snapshot();

        var materials = BuildMaterials(document);
        var structureSha = ComputeStructureSha(document, materials);

        var asset = new FrameCaptureAssetInfo
        {
            LoadSucceeded = snapshot.LoadedAsset.Succeeded,
            Source = snapshot.LoadedAsset.SourceName,
            RequestedPath = snapshot.LoadedAsset.RequestedPath,
            ManifestPath = snapshot.LoadedAsset.ManifestPath,
            ManifestSha256 = snapshot.LoadedAsset.ManifestSha256,
            ModelPath = snapshot.LoadedAsset.ModelPath,
            ModelSha256 = snapshot.LoadedAsset.ModelSha256,
            IsPlaceholder = snapshot.IsPlaceholderAvatar,
            Message = snapshot.LoadedAsset.Message,
            Warnings = snapshot.LoadedAsset.Warnings.ToList(),
            DocumentTitle = document.Metadata.Title,
            DocumentVersion = document.Metadata.Version,
            DocumentAuthor = document.Metadata.Author,
            DocumentLicense = document.Metadata.License,
            DocumentSpecVersion = document.Metadata.SpecVersion.ToString(),
            NodeCount = document.Nodes.Count,
            MeshCount = document.Meshes.Count,
            PrimitiveCount = document.Meshes.Sum(m => m.Primitives.Count),
            SkinCount = document.Skins.Count,
            MaterialCount = document.Materials.Count,
            TextureCount = document.Textures.Count,
            AnimationCount = document.Animations.Count,
            ExpressionCount = document.Expressions.Count,
            SpringBoneChainCount = document.SpringBoneChains.Count,
            RootScale = view.Runtime.Pose.RootScale,
            DocumentStructureSha256 = structureSha
        };

        FrameCaptureBackendInfo backend;
        if (live is { } gl)
        {
            backend = new FrameCaptureBackendInfo
            {
                Kind = gl.Kind,
                ApiVersion = gl.ApiVersion,
                GlVersionString = gl.GlVersionString,
                Vendor = gl.Vendor,
                Renderer = gl.Renderer,
                RendererDiagnostics = gl.RendererDiagnostics,
                GlInitAttempted = gl.GlInitAttempted,
                GlAvailable = gl.GlAvailable,
                IsFallback2D = gl.IsFallback2D,
                IsForced2D = gl.IsForced2D,
                Readback = "glReadPixels(GL_RGBA, GL_UNSIGNED_BYTE) from bound framebuffer",
                FramebufferId = gl.FramebufferId,
                MaterialDiagnostics = snapshot.MaterialDiagnostics
            };
        }
        else
        {
            backend = new FrameCaptureBackendInfo
            {
                Kind = snapshot.BackendKind,
                ApiVersion = snapshot.GlApiVersion,
                GlVersionString = snapshot.GlVersionString,
                Vendor = snapshot.GlVendor,
                Renderer = snapshot.GlRenderer,
                RendererDiagnostics = snapshot.BackendDetail,
                GlInitAttempted = snapshot.GlInitAttempted,
                GlAvailable = snapshot.GlAvailable,
                IsFallback2D = snapshot.IsUsing2DFallback,
                IsForced2D = snapshot.Force2DFallback,
                Readback = "not performed (no GL readback)",
                FramebufferId = -1,
                MaterialDiagnostics = snapshot.MaterialDiagnostics
            };
        }

        var cameraInfo = new FrameCaptureCameraInfo
        {
            Eye = ToArray(camera.Eye),
            Target = ToArray(camera.Target),
            Up = ToArray(camera.Up),
            HomeEye = ToArray(camera.HomeEye),
            HomeTarget = ToArray(camera.HomeTarget),
            FieldOfViewDegrees = camera.FieldOfViewDegrees,
            NearPlane = camera.NearPlane,
            FarPlane = camera.FarPlane,
            ViewportWidth = Math.Max(0, width),
            ViewportHeight = Math.Max(0, height),
            AspectRatio = width > 0 && height > 0 ? width / (float)height : 0f,
            DistanceToTarget = camera.DistanceToTarget,
            ZoomScale = camera.ZoomScale,
            OrbitYawDegrees = camera.OrbitYawDegrees,
            OrbitPitchDegrees = camera.OrbitPitchDegrees,
            IsViewModified = camera.IsViewModified
        };

        var lighting = new FrameCaptureLightingInfo
        {
            LightDirection = ToArray(style.LightDirection),
            ShadowThreshold = style.ShadowThreshold,
            ShadowSmoothness = style.ShadowSmoothness,
            ShadowTintStrength = style.ShadowTintStrength,
            RimColor = ToArray(style.RimColor),
            RimIntensity = style.RimIntensity,
            RimPower = style.RimPower,
            SecondaryRimColor = ToArray(style.SecondaryRimColor),
            SecondaryRimIntensity = style.SecondaryRimIntensity,
            OutlineEnabled = style.OutlineEnabled,
            OutlineWidth = style.OutlineWidth,
            OutlineColor = ToArray(style.OutlineColor),
            HalftoneStrength = style.HalftoneStrength,
            HalftoneScale = style.HalftoneScale,
            ScanlineStrength = style.ScanlineStrength,
            SaturationBoost = style.SaturationBoost,
            AlphaToCoverage = style.AlphaToCoverage,
            GroundShadowEnabled = style.GroundShadowEnabled,
            GroundShadowOpacity = style.GroundShadowOpacity,
            GroundShadowColor = ToArray(style.GroundShadowColor)
        };

        var stats = snapshot.Simulation;
        var simulation = new FrameCaptureSimulationInfo
        {
            AutoStepping = snapshot.AutoSimulationStepping,
            Paused = snapshot.IsPaused,
            FixedSteps = stats.FixedSteps,
            SimulatedSeconds = stats.SimulatedSeconds,
            DroppedSeconds = stats.DroppedSeconds,
            ClearedBacklogSeconds = stats.ClearedBacklogSeconds,
            AccumulatorSeconds = stats.AccumulatorSeconds,
            AdvanceCalls = stats.AdvanceCalls,
            MaxStepsInOneAdvance = stats.MaxStepsInOneAdvance,
            BacklogClears = stats.BacklogClears,
            RejectedExternalAdvances = stats.RejectedExternalAdvances,
            SuppressedAutoAdvances = stats.SuppressedAutoAdvances,
            StepSeconds = stats.StepSeconds,
            MaxCatchUpSteps = stats.MaxCatchUpSteps,
            RuntimeElapsedSeconds = view.Runtime.ElapsedSeconds,
            TargetFps = snapshot.TargetFps,
            TrackPointerWithLookAt = view.TrackPointerWithLookAt,
            CameraInteractionEnabled = snapshot.CameraInteractionEnabled
        };

        return new FrameCaptureSceneInfo
        {
            LibraryVersion = typeof(VrmCharacterView).Assembly.GetName().Version?.ToString() ?? string.Empty,
            CoreLibraryVersion = typeof(CharacterController).Assembly.GetName().Version?.ToString() ?? string.Empty,
            Backend = backend,
            Asset = asset,
            Camera = cameraInfo,
            Lighting = lighting,
            Materials = materials,
            Simulation = simulation
        };
    }

    private static FrameCaptureMaterialsInfo BuildMaterials(VrmDocument document)
    {
        var items = new List<FrameCaptureMaterialInfo>(document.Materials.Count);
        foreach (var material in document.Materials)
        {
            items.Add(new FrameCaptureMaterialInfo
            {
                Name = material.Name,
                BaseColorFactor = ToArray(material.BaseColorFactor),
                ShadeColorFactor = ToArray(material.ShadeColorFactor),
                EmissiveFactor = ToArray(material.EmissiveFactor),
                RimColorFactor = ToArray(material.RimColorFactor),
                RimPower = material.RimPower,
                OutlineWidth = material.OutlineWidth,
                OutlineColor = ToArray(material.OutlineColor),
                BaseColorTextureIndex = material.BaseColorTextureIndex,
                ShadeTextureIndex = material.ShadeTextureIndex,
                AlphaMode = material.AlphaMode.ToString(),
                AlphaCutoff = material.AlphaCutoff,
                WritesDepth = MaterialPlan.WritesDepth(material),
                RenderQueue = MaterialPlan.ResolveQueue(material),
                DoubleSided = material.DoubleSided,
                IsUnlit = material.IsUnlit
            });
        }
        return new FrameCaptureMaterialsInfo
        {
            Count = items.Count,
            TextureCount = document.Textures.Count,
            Items = items
        };
    }

    private static string ComputeStructureSha(VrmDocument document, FrameCaptureMaterialsInfo materials)
    {
        var payload = new
        {
            metadata = new
            {
                title = document.Metadata.Title,
                version = document.Metadata.Version,
                author = document.Metadata.Author,
                license = document.Metadata.License,
                specVersion = document.Metadata.SpecVersion.ToString()
            },
            counts = new
            {
                nodes = document.Nodes.Count,
                meshes = document.Meshes.Count,
                skins = document.Skins.Count,
                materials = document.Materials.Count,
                textures = document.Textures.Count,
                animations = document.Animations.Count,
                expressions = document.Expressions.Count,
                springBoneChains = document.SpringBoneChains.Count
            },
            expressions = document.Expressions.Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray(),
            humanoidBones = document.HumanoidBones
                .OrderBy(kv => kv.Key.ToString(), StringComparer.Ordinal)
                .Select(kv => new { bone = kv.Key.ToString(), node = kv.Value })
                .ToArray(),
            materials
        };
        var json = FrameCaptureJson.Serialize(payload, indented: false);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(json)));
    }

    private static float[] ToArray(Vector3 value) => [value.X, value.Y, value.Z];
    private static float[] ToArray(Vector4 value) => [value.X, value.Y, value.Z, value.W];
}

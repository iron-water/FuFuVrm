using System.Globalization;

using System.Text.Json;
using System.Text.Json.Serialization;
using Avalonia;
using FuFuVrm;
using FuFuVrm.Avalonia;

namespace FuFuVrm.Preview;

internal sealed record CaptureOptions(
    string PngPath,
    string ReportPath,
    string? ManifestPath,
    string? VrmPath,
    bool AllowPlaceholder,
    int Width,
    int Height,
    AvatarFramingMode Framing,
    string FramingName,
    string StylePreset,
    float YawDegrees,
    int Steps,
    float OrbitYawDegrees,
    float OrbitPitchDegrees,
    float ZoomFactor,
    int Repeat,
    int TimeoutSeconds,
    string? ExpectPixelSha256,
    string? ExpectPngSha256,
    string? ReferencePath,
    string? AnimationPath,
    float? SampleTime)
{
    public PoseComparison? Comparison { get; set; }
}

internal sealed class CaptureCliReport
{
    public int SchemaVersion { get; init; } = 1;
    public string Command { get; init; } = "capture";
    public string GeneratedAtUtc { get; init; } = string.Empty;
    public string Outcome { get; init; } = string.Empty;
    public bool Success { get; init; }
    public bool IsRealModelCapture { get; init; }
    public int ExitCode { get; init; }
    public string Error { get; init; } = string.Empty;
    public string[] Args { get; init; } = [];
    public string PngPath { get; init; } = string.Empty;
    public string ReportPath { get; init; } = string.Empty;
    public int RequestedWidth { get; init; }
    public int RequestedHeight { get; init; }
    public int ActualWidth { get; init; }
    public int ActualHeight { get; init; }
    public string Framing { get; init; } = string.Empty;
    public string Style { get; init; } = string.Empty;
    public float YawDegrees { get; init; }
    public int Steps { get; init; }
    public float OrbitYawDegrees { get; init; }
    public float OrbitPitchDegrees { get; init; }
    public float ZoomFactor { get; init; }
    public int Repeat { get; init; }
    public bool? RepeatIdentical { get; init; }
    public List<string> RepeatPixelSha256 { get; init; } = [];
    public string ExpectPixelSha256 { get; init; } = string.Empty;
    public string ExpectPngSha256 { get; init; } = string.Empty;
    public string ExpectedHashCheck { get; init; } = "not-requested";
    public ViewLoadReport? AssetAttempt { get; init; }
    public FrameCaptureResult? Capture { get; init; }
    public PoseComparison? Comparison { get; init; }
}

internal static class CaptureCli
{
    private static readonly JsonSerializerOptions ReportJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static string UsageText =>
        """
        FuFuVrm.Preview usage:

          FuFuVrm.Preview [--vrm <file.vrm|file.glb|manifest.json>] [--vrma <clip.vrma> | --action <name>]
              Standalone viewer. Open or drop a local model and optionally a VRMA motion.
              --action all plays the available gestures once in order, then returns to idle.
              --action followed by a single action loops that action, e.g. --action wave or --action shakehead.
              Names (case-insensitive): idle, wave, nod, shakehead, bow, think, cheer, shy, present,
              shrug, stretch, listen, sit. Chinese display names also work. Availability depends on the rig.
              Sit includes sitting down, resting and standing up. Walking is disabled during this action.
              I opens character info to set or clear the startup model. --vrm overrides it for this launch.
              T switches light/dark. The appearance menu also offers system theme. Both settings are per-user.
              Capture, drive and headless modes ignore the interactive viewer's saved settings.
              Ctrl+O opens a model. Ctrl+M opens a VRMA. M opens the action panel. Left/Right switch gestures.
              P replays the last action. L toggles once/loop. One-shots return to idle. Space pauses/resumes.
              1/2/3 frame the subject. R resets camera and position. F11 presents. Esc exits presentation first,
              then interrupts playback and returns to idle (or the original pose if unavailable).
              Right/middle drag orbits; wheel zooms; double-click right/middle resets the camera.

          FuFuVrm.Preview --drive-stdio|--drive-window [--vrm <model.vrm|manifest.json>]
              Read UTF-8 JSON lines on stdin, write replies on stdout. No network listener.
              --drive-stdio: caller supplies ticks; --drive-window: live view supplies ticks. EOF ends both.

          FuFuVrm.Preview --selftest-headless
              Headless smoke test (temporary settings, procedural avatar, built-in actions, camera and Skia 2D).
              It does not open a window and does not prove OpenGL or real-model rendering.

          FuFuVrm.Preview --capture <out.png> [options]
              Real OpenGL frame capture CLI. Requires a live GL context and reads the rendered
              framebuffer with glReadPixels. A 2D Skia fallback or a procedural placeholder is
              NEVER reported as a real-model capture.

              Asset (choose one unless --allow-placeholder):
                --manifest <character.json>   Strict manifest load (missing model/slot fails)
                --vrm <model.vrm|model.glb>   Strict VRM/GLB file load
                --allow-placeholder           Explicitly allow the procedural placeholder
              Output:
                --capture <out.png>           Required output PNG path
                --report <out.json>           Metadata report path (default: <out>.json)
              Scene/framing:
                --width <px>                  Render width in pixels (default 640)
                --height <px>                 Render height in pixels (default 640)
                --framing fullbody|upperbody|bust   Auto-frame preset (default fullbody)
                --style popart|classic|hologram     Toon shader preset (default popart)
                --yaw <deg>                   Immediate facing yaw (default 0)
                --reference <capture.json>     Use assetcheck reference front camera, compare matching raw bones
                --vrma <clip.vrma> --sample <s>   Sample clip directly (instead of --steps), in seconds
                --steps <n>                   Fixed 60 Hz external steps before capture (default 30)
                --orbit-yaw <deg>             Camera orbit yaw offset after framing
                --orbit-pitch <deg>           Camera orbit pitch offset after framing
                --zoom <factor>               Camera distance multiplier after framing (default 1)
              Repeatability/idle handling:
                --repeat <n>                  Capture n times with identical state (default 1)
                --timeout <seconds>           Capture timeout (default 20)
                --expect-pixel-sha256 <hex>   Fail if raw RGBA pixel hash differs
                --expect-png-sha256 <hex>     Fail if PNG file hash differs

              Capture exit codes:
                0  real-model GL capture OK (or placeholder with --allow-placeholder)
                2  argument/capture failure (including 2D fallback, timeout, size mismatch, GL readback/render failure)
                3  asset load failure (missing/invalid manifest, model, or strict slot failure)
                4  procedural placeholder captured but --allow-placeholder was not passed
                5  --repeat captures produced different hashes
                6  --expect-pixel-sha256 / --expect-png-sha256 mismatch
        """;

    public static int Run(string[] args)
    {
        CaptureOptions options;
        try
        {
            options = Parse(args);
        }
        catch (ArgumentException ex)
        {
            Console.Error.WriteLine($"Capture argument error: {ex.Message}");
            Console.Error.WriteLine(UsageText);
            return 2;
        }

        var generatedAt = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture);

        var source = new PreviewSource(options.VrmPath, options.ManifestPath, options.AllowPlaceholder);
        if (!source.TryLoad(out var controller, out var assetReport, out var loadError, options.PngPath, options.ReportPath))
        {
            if (loadError.Contains("Capture outputs conflict", StringComparison.Ordinal))
            {
                Console.Error.WriteLine(loadError);
                return 2;
            }
            var failed = new CaptureCliReport
            {
                GeneratedAtUtc = generatedAt,
                Outcome = "load-failed",
                Success = false,
                ExitCode = 3,
                Error = loadError,
                Args = args,
                PngPath = options.PngPath,
                ReportPath = options.ReportPath,
                RequestedWidth = options.Width,
                RequestedHeight = options.Height,
                Framing = options.FramingName,
                Style = options.StylePreset,
                YawDegrees = options.YawDegrees,
                Steps = options.Steps,
                OrbitYawDegrees = options.OrbitYawDegrees,
                OrbitPitchDegrees = options.OrbitPitchDegrees,
                ZoomFactor = options.ZoomFactor,
                Repeat = options.Repeat,
                ExpectPixelSha256 = options.ExpectPixelSha256 ?? string.Empty,
                ExpectPngSha256 = options.ExpectPngSha256 ?? string.Empty,
                AssetAttempt = assetReport
            };
            WriteReport(options.ReportPath, failed);
            Console.Error.WriteLine($"Capture load failed: {loadError}");
            Console.Error.WriteLine($"  report={options.ReportPath}");
            return 3;
        }

        var session = new CaptureSession
        {
            Options = options,
            Controller = controller!,
            AssetReport = assetReport,
            RawArgs = args
        };

        try
        {
            AppBuilder.Configure(() => new CaptureApp(session))
                .UsePlatformDetect()
                .LogToTrace()
                .StartWithClassicDesktopLifetime([]);
        }
        catch (Exception ex)
        {
            session.FatalError = $"{ex.GetType().Name}: {ex.Message}";
        }

        var first = session.Results.Count > 0 ? session.Results[0] : null;

        if (session.FatalError is not null || first is null)
        {
            var fatalError = session.FatalError ?? "No capture result was produced by the capture window.";
            var fatalOutcome = fatalError.Contains("match requested capture size", StringComparison.Ordinal)
                ? "size-mismatch"
                : "capture-failed";
            var failed = BuildReport(options, args, generatedAt, fatalOutcome, 2, fatalError, assetReport, first);
            WriteReport(options.ReportPath, failed);
            Console.Error.WriteLine($"Capture failed: {fatalError}");
            Console.Error.WriteLine($"  report={options.ReportPath}");
            return 2;
        }

        if (first.Success && (first.Width != options.Width || first.Height != options.Height))
        {
            first = new FrameCaptureResult
            {
                Success = false,
                VerifiedGlReadback = first.VerifiedGlReadback,
                Status = "size-mismatch",
                Error = $"Capture size mismatch: requested {options.Width}x{options.Height} pixels, produced {first.Width}x{first.Height} pixels.",
                Width = first.Width,
                Height = first.Height,
                PixelSha256 = first.PixelSha256,
                PngSha256 = first.PngSha256,
                IsPlaceholder = first.IsPlaceholder,
                Scene = first.Scene
            };
        }

        if (!first.Success)
        {
            var failureOutcome = first.Status switch
            {
                "fallback-2d" => "fallback-2d",
                "cancelled" => "cancelled-or-timeout",
                "size-mismatch" => "size-mismatch",
                _ => "capture-failed"
            };
            var failed = BuildReport(options, args, generatedAt, failureOutcome, 2, first.Error, assetReport, first);
            WriteReport(options.ReportPath, failed);
            Console.Error.WriteLine($"Capture failed [{failureOutcome}] status={first.Status}: {first.Error}");
            Console.Error.WriteLine($"  report={options.ReportPath}");
            return 2;
        }

        var pngWriteError = string.Empty;
        if (first.PngBytes is { Length: > 0 })
        {
            try
            {
                EnsureParentDirectory(options.PngPath);
                File.WriteAllBytes(options.PngPath, first.PngBytes);
            }
            catch (Exception ex)
            {
                pngWriteError = $"{ex.GetType().Name}: {ex.Message}";
            }
        }
        else
        {
            pngWriteError = "Capture reported success but produced no PNG bytes.";
        }

        if (pngWriteError.Length > 0)
        {
            var failed = BuildReport(options, args, generatedAt, "png-write-failed", 2, pngWriteError, assetReport, first);
            WriteReport(options.ReportPath, failed);
            Console.Error.WriteLine($"Capture PNG write failed: {pngWriteError}");
            Console.Error.WriteLine($"  report={options.ReportPath}");
            return 2;
        }

        var repeatHashes = session.Results.Where(r => r.Success).Select(r => r.PixelSha256).ToList();
        bool? repeatIdentical = options.Repeat > 1
            ? session.Results.Count == options.Repeat
                && session.Results.All(r => r.Success)
                && session.Results.All(r =>
                    string.Equals(r.PixelSha256, first.PixelSha256, StringComparison.Ordinal)
                    && string.Equals(r.PngSha256, first.PngSha256, StringComparison.Ordinal))
            : null;

        var expectedCheck = "not-requested";
        var expectedErrorParts = new List<string>();
        if (!string.IsNullOrEmpty(options.ExpectPixelSha256))
        {
            if (string.Equals(first.PixelSha256, options.ExpectPixelSha256.Trim(), StringComparison.OrdinalIgnoreCase))
                expectedCheck = "matched";
            else
            {
                expectedCheck = "mismatch";
                expectedErrorParts.Add($"pixel sha256 expected {options.ExpectPixelSha256}, got {first.PixelSha256}");
            }
        }
        if (!string.IsNullOrEmpty(options.ExpectPngSha256))
        {
            if (string.Equals(first.PngSha256, options.ExpectPngSha256.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                if (expectedCheck != "mismatch")
                    expectedCheck = "matched";
            }
            else
            {
                expectedCheck = "mismatch";
                expectedErrorParts.Add($"png sha256 expected {options.ExpectPngSha256}, got {first.PngSha256}");
            }
        }

        string outcome;
        int exitCode;
        var error = string.Empty;
        if (repeatIdentical == false)
        {
            exitCode = 5;
            outcome = "repeat-mismatch";
            error = "Repeated captures did not produce identical pixel/png hashes.";
        }
        else if (expectedCheck == "mismatch")
        {
            exitCode = 6;
            outcome = "expectation-mismatch";
            error = string.Join("; ", expectedErrorParts);
        }
        else if (first.IsPlaceholder && !options.AllowPlaceholder)
        {
            exitCode = 4;
            outcome = "placeholder-rejected";
            error = "Captured the procedural placeholder; pass --allow-placeholder to accept placeholder evidence (never reported as a real model).";
        }
        else if (first.IsPlaceholder)
        {
            exitCode = 0;
            outcome = "placeholder-allowed";
        }
        else
        {
            exitCode = 0;
            outcome = "real-model-captured";
        }

        var report = BuildReport(
            options,
            args,
            generatedAt,
            outcome,
            exitCode,
            error,
            assetReport,
            first,
            repeatIdentical,
            repeatHashes,
            expectedCheck,
            exitCode == 0);
        WriteReport(options.ReportPath, report);

        if (exitCode == 0)
        {
            Console.WriteLine(
                $"Capture OK [{outcome}] {first.Width}x{first.Height} backend={first.Scene.Backend.Kind} {first.Scene.Backend.ApiVersion} " +
                $"renderer=\"{first.Scene.Backend.Renderer}\"");
            Console.WriteLine(
                $"  assetSource={first.Scene.Asset.Source} placeholder={first.IsPlaceholder} " +
                $"model={first.Scene.Asset.ModelPath} sha256={first.Scene.Asset.ModelSha256}");
            Console.WriteLine($"  pixelSha256={first.PixelSha256}");
            Console.WriteLine($"  pngSha256={first.PngSha256}");
            Console.WriteLine($"  png={options.PngPath}");
            Console.WriteLine($"  report={options.ReportPath}");
        }
        else
        {
            Console.Error.WriteLine($"Capture rejected [{outcome}] exit={exitCode}: {error}");
            Console.Error.WriteLine($"  png={options.PngPath}");
            Console.Error.WriteLine($"  report={options.ReportPath}");
        }
        return exitCode;
    }

    public static ToonShaderStyle CreateStyle(string preset) => preset.ToLowerInvariant() switch
    {
        "popart" or "pop-art" => ToonShaderStyle.CreatePopArtAnime(),
        "classic" or "cel" or "classic-cel" => ToonShaderStyle.CreateClassicCel(),
        "hologram" or "holo" => ToonShaderStyle.CreateHologramCyber(),
        _ => throw new ArgumentException($"Unknown style preset '{preset}'. Use popart|classic|hologram.")
    };

    private static CaptureCliReport BuildReport(
        CaptureOptions options,
        string[] args,
        string generatedAt,
        string outcome,
        int exitCode,
        string error,
        ViewLoadReport assetReport,
        FrameCaptureResult? capture,
        bool? repeatIdentical = null,
        List<string>? repeatHashes = null,
        string expectedCheck = "not-requested",
        bool success = false)
    {
        return new CaptureCliReport
        {
            GeneratedAtUtc = generatedAt,
            Outcome = outcome,
            Success = success,
            IsRealModelCapture = success && capture is not null && capture.Success && capture.VerifiedGlReadback && !capture.IsPlaceholder,
            ExitCode = exitCode,
            Error = error,
            Args = args,
            PngPath = options.PngPath,
            ReportPath = options.ReportPath,
            RequestedWidth = options.Width,
            RequestedHeight = options.Height,
            ActualWidth = capture?.Width ?? 0,
            ActualHeight = capture?.Height ?? 0,
            Framing = options.FramingName,
            Style = options.StylePreset,
            YawDegrees = options.YawDegrees,
            Steps = options.Steps,
            OrbitYawDegrees = options.OrbitYawDegrees,
            OrbitPitchDegrees = options.OrbitPitchDegrees,
            ZoomFactor = options.ZoomFactor,
            Repeat = options.Repeat,
            RepeatIdentical = repeatIdentical,
            RepeatPixelSha256 = repeatHashes ?? [],
            ExpectPixelSha256 = options.ExpectPixelSha256 ?? string.Empty,
            ExpectPngSha256 = options.ExpectPngSha256 ?? string.Empty,
            ExpectedHashCheck = expectedCheck,
            AssetAttempt = assetReport,
            Capture = capture,
            Comparison = options.Comparison
        };
    }

    private static CaptureOptions Parse(string[] args)
    {
        string? capture = null;
        string? report = null;
        string? manifest = null;
        string? vrm = null;
        var allowPlaceholder = false;
        var width = 640;
        var height = 640;
        var steps = 30;
        var repeat = 1;
        var timeout = 20;
        var yaw = 0f;
        var orbitYaw = 0f;
        var orbitPitch = 0f;
        var zoom = 1f;
        var framingName = "fullbody";
        var style = "popart";
        string? reference = null, animation = null;
        float? sample = null;
        string? expectPixel = null;
        string? expectPng = null;

        for (var i = 0; i < args.Length; i++)
        {
            var raw = args[i];
            if (!raw.StartsWith("--", StringComparison.Ordinal))
                throw new ArgumentException($"Unexpected positional argument '{raw}'.");

            string key;
            string? inlineValue = null;
            var eq = raw.IndexOf('=');
            if (eq > 2)
            {
                key = raw[..eq];
                inlineValue = raw[(eq + 1)..];
            }
            else
            {
                key = raw;
            }

            string TakeValue()
            {
                if (inlineValue is not null)
                    return inlineValue;
                if (i + 1 >= args.Length)
                    throw new ArgumentException($"Option {key} requires a value.");
                return args[++i];
            }

            switch (key.ToLowerInvariant())
            {
                case "--capture":
                    capture = TakeValue();
                    if (string.IsNullOrWhiteSpace(capture))
                        throw new ArgumentException("--capture requires a non-empty PNG path.");
                    break;
                case "--report":
                    report = TakeValue();
                    if (string.IsNullOrWhiteSpace(report))
                        throw new ArgumentException("--report requires a non-empty JSON path.");
                    break;
                case "--manifest":
                    manifest = TakeValue();
                    if (string.IsNullOrWhiteSpace(manifest))
                        throw new ArgumentException("--manifest requires a non-empty path.");
                    break;
                case "--reference": reference = Path.GetFullPath(TakeValue()); break;
                case "--vrma": animation = Path.GetFullPath(TakeValue()); break;
                case "--sample": sample = ParseFloat(TakeValue(), key); break;
                case "--vrm":
                    vrm = TakeValue();
                    if (string.IsNullOrWhiteSpace(vrm))
                        throw new ArgumentException("--vrm requires a non-empty path.");
                    break;
                case "--allow-placeholder":
                    if (inlineValue is not null)
                        throw new ArgumentException("--allow-placeholder does not take a value.");
                    allowPlaceholder = true;
                    break;
                case "--width":
                    width = ParseInt(TakeValue(), "--width", 64, 4096);
                    break;
                case "--height":
                    height = ParseInt(TakeValue(), "--height", 64, 4096);
                    break;
                case "--framing":
                    framingName = TakeValue().Trim().ToLowerInvariant();
                    if (framingName is not ("fullbody" or "upperbody" or "bust"))
                        throw new ArgumentException($"Unknown --framing '{framingName}'. Use fullbody|upperbody|bust.");
                    break;
                case "--style":
                    style = TakeValue().Trim().ToLowerInvariant() switch
                    {
                        "popart" or "pop-art" => "popart",
                        "classic" or "cel" or "classic-cel" => "classic",
                        "hologram" or "holo" => "hologram",
                        var other => throw new ArgumentException($"Unknown --style '{other}'. Use popart|classic|hologram.")
                    };
                    break;
                case "--yaw":
                    yaw = ParseFloat(TakeValue(), "--yaw");
                    break;
                case "--steps":
                    steps = ParseInt(TakeValue(), "--steps", 0, 3600);
                    break;
                case "--orbit-yaw":
                    orbitYaw = ParseFloat(TakeValue(), "--orbit-yaw");
                    break;
                case "--orbit-pitch":
                    orbitPitch = ParseFloat(TakeValue(), "--orbit-pitch");
                    break;
                case "--zoom":
                    zoom = ParseFloat(TakeValue(), "--zoom");
                    if (zoom is <= 0.05f or > 20f)
                        throw new ArgumentException("--zoom must be in (0.05, 20].");
                    break;
                case "--repeat":
                    repeat = ParseInt(TakeValue(), "--repeat", 1, 10);
                    break;
                case "--timeout":
                    timeout = ParseInt(TakeValue(), "--timeout", 1, 600);
                    break;
                case "--expect-pixel-sha256":
                    expectPixel = TakeValue().Trim();
                    break;
                case "--expect-png-sha256":
                    expectPng = TakeValue().Trim();
                    break;
                default:
                    throw new ArgumentException($"Unknown option '{key}'.");
            }
        }

        if (capture is null)
            throw new ArgumentException("--capture <out.png> is required.");
        if (manifest is not null && vrm is not null)
            throw new ArgumentException("Specify only one of --manifest or --vrm.");

        var framing = framingName switch
        {
            "fullbody" => AvatarFramingMode.FullBody,
            "upperbody" => AvatarFramingMode.UpperBody,
            "bust" => AvatarFramingMode.Bust,
            _ => throw new ArgumentException($"Unknown --framing '{framingName}'.")
        };

        var pngPath = Path.GetFullPath(capture);
        var reportPath = report is null ? Path.ChangeExtension(pngPath, ".json") : Path.GetFullPath(report);
        var manifestPath = manifest is null ? null : Path.GetFullPath(manifest);
        var vrmPath = vrm is null ? null : Path.GetFullPath(vrm);

        if ((sample is null) != (animation is null) || sample < 0)
            throw new ArgumentException("--vrma and non-negative --sample must be provided together.");
        if (reference is not null && (zoom != 1 || orbitYaw != 0 || orbitPitch != 0 || yaw != 0 || vrm is null))
            throw new ArgumentException("--reference requires --vrm and the unmodified front view.");
        if (reference is not null || animation is not null) steps = 0;
        var outputs = new[] { pngPath, reportPath };
        if (string.Equals(pngPath, reportPath, StringComparison.OrdinalIgnoreCase) ||
            new[] { manifestPath, vrmPath, reference, animation }.Any(p => outputs.Contains(p, StringComparer.OrdinalIgnoreCase)))
            throw new ArgumentException("Inputs, screenshot and report must be distinct files.");
        if (!pngPath.EndsWith(".png", StringComparison.OrdinalIgnoreCase) || !reportPath.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Use a PNG output and a separate JSON report.");
        return new CaptureOptions(
            pngPath,
            reportPath,
            manifestPath,
            vrmPath,
            allowPlaceholder,
            width,
            height,
            framing,
            framingName,
            style,
            yaw,
            steps,
            orbitYaw,
            orbitPitch,
            zoom,
            repeat,
            timeout,
            expectPixel,
            expectPng,
            reference,
            animation,
            sample);
    }

    private static int ParseInt(string value, string option, int min, int max)
    {
        if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) || parsed < min || parsed > max)
            throw new ArgumentException($"{option} must be an integer in [{min}, {max}], got '{value}'.");
        return parsed;
    }

    private static float ParseFloat(string value, string option)
    {
        if (!float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) || !float.IsFinite(parsed))
            throw new ArgumentException($"{option} must be a finite number, got '{value}'.");
        return parsed;
    }

    private static void WriteReport(string reportPath, CaptureCliReport report)
    {
        try
        {
            EnsureParentDirectory(reportPath);
            File.WriteAllText(reportPath, JsonSerializer.Serialize(report, ReportJsonOptions));
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Failed to write capture report '{reportPath}': {ex.Message}");
        }
    }

    private static void EnsureParentDirectory(string filePath)
    {
        var directory = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);
    }
}

using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using Avalonia.Threading;
using SkiaSharp;

namespace FuFuVrm.Stage;

/// <summary>
/// 100% pure-code Skia + SkSL pixel-stepped cyber-neon frameless stage backdrop inspired by
/// Image-1: chamfered obsidian frame with dual teal/magenta pixel-stepped luminous border,
/// rotating radial circular EQ spectrum behind the character anchor, dithered cyber corners,
/// faint CRT scanlines, and drifting pixel music-note sparkles.
/// </summary>
public sealed class PixelNeonStageCanvas : Control
{
    private const string StageAuroraSksl = """
        uniform float2 uRes;
        uniform float uTime;
        uniform float3 uPrimary;
        uniform float3 uSecondary;
        uniform float uEnergy;
        uniform float uScanline;

        half4 main(float2 fragCoord) {
            float2 uv = fragCoord / max(uRes, float2(1.0));
            float wave1 = sin(uv.x * 5.0 + uTime * 0.9) * cos(uv.y * 4.0 - uTime * 0.6);
            float wave2 = sin((uv.x + uv.y) * 7.0 - uTime * 1.3);
            float aurora = smoothstep(-0.3, 0.9, 0.5 * wave1 + 0.5 * wave2);

            float3 tint = mix(uPrimary, uSecondary, smoothstep(0.15, 0.88, uv.x + 0.12 * sin(uTime * 0.5)));
            float glow = (0.07 + 0.08 * uEnergy) * aurora;
            float scan = 1.0 - uScanline * (0.5 + 0.5 * sin(fragCoord.y * 2.1));
            float3 col = tint * glow * scan;
            return half4(col, 0.24 * aurora);
        }
        """;

    private static readonly Lazy<SKRuntimeEffect?> AuroraEffect = new(() =>
    {
        var effect = SKRuntimeEffect.CreateShader(StageAuroraSksl, out _);
        return effect;
    });

    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private DispatcherTimer? _timer;
    private StageThemePalette _currentPalette = StageThemePalette.ForMood(StageMood.DeepSpace);
    private StageThemePalette _targetPalette = StageThemePalette.ForMood(StageMood.DeepSpace);
    private double _lastTick;
    private float _elapsed;

    public PixelNeonStageCanvas()
    {
        IsHitTestVisible = false;
    }

    /// <summary>Inset from window edges allowing outer neon bloom and 3D character twin-tails to overflow.</summary>
    public float FrameInset { get; set; } = 36f;

    /// <summary>Normalized X position (0..1) of the circular radial EQ spectrum behind the character.</summary>
    public float SpectrumAnchorX { get; set; } = 0.29f;

    /// <summary>Normalized Y position (0..1) of the circular radial EQ spectrum behind the character.</summary>
    public float SpectrumAnchorY { get; set; } = 0.53f;

    private bool _reducedMotion;
    public bool ReducedMotion
    {
        get => _reducedMotion;
        set
        {
            if (_reducedMotion == value) return;
            _reducedMotion = value;
            if (value)
                _currentPalette = _targetPalette;
            SyncTimer();
            InvalidateVisual();
        }
    }
    public float ExternalPulse { get; set; }

    public StageMood Mood
    {
        get => _mood;
        set
        {
            _mood = value;
            _targetPalette = StageThemePalette.ForMood(value);
            if (_reducedMotion)
                _currentPalette = _targetPalette;
            InvalidateVisual();
        }
    }
    private StageMood _mood = StageMood.DeepSpace;

    public StageThemePalette CurrentPalette => _currentPalette;

    public static bool CanCompileAuroraShader() => AuroraEffect.Value is not null;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _lastTick = _clock.Elapsed.TotalSeconds;
        if (_timer is null)
        {
            _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
            _timer.Tick += OnTick;
        }
        SyncTimer();
    }

    private void SyncTimer()
    {
        if (_timer is null) return;
        if (!_reducedMotion && VisualRoot is not null)
            _timer.Start();
        else
            _timer.Stop();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _timer?.Stop();
        base.OnDetachedFromVisualTree(e);
    }

    private void OnTick(object? sender, EventArgs e)
    {
        var now = _clock.Elapsed.TotalSeconds;
        var dt = (float)(now - _lastTick);
        _lastTick = now;

        if (_reducedMotion || !IsEffectivelyVisible)
            return;

        _elapsed += Math.Clamp(dt, 0f, 0.05f);
        ExternalPulse = MathF.Max(0f, ExternalPulse - dt * 2.2f);
        _currentPalette = StageThemePalette.Lerp(_currentPalette, _targetPalette, Math.Clamp(dt * 4.5f, 0f, 1f));
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        context.Custom(new StageDrawOp(
            new Rect(Bounds.Size),
            _currentPalette,
            FrameInset,
            SpectrumAnchorX,
            SpectrumAnchorY,
            _elapsed,
            ExternalPulse,
            ReducedMotion));
    }

    private sealed class StageDrawOp(
        Rect bounds,
        StageThemePalette palette,
        float inset,
        float anchorX,
        float anchorY,
        float time,
        float pulse,
        bool reducedMotion) : ICustomDrawOperation
    {
        public Rect Bounds { get; } = bounds;
        public bool Equals(ICustomDrawOperation? other) => false;
        public bool HitTest(Point p) => false;
        public void Dispose() { }

        public void Render(ImmediateDrawingContext context)
        {
            var leaseFeature = context.TryGetFeature<ISkiaSharpApiLeaseFeature>();
            if (leaseFeature is null) return;
            using var lease = leaseFeature.Lease();
            DrawStage(lease.SkCanvas, (float)Bounds.Width, (float)Bounds.Height, palette, inset, anchorX, anchorY, time, pulse, reducedMotion);
        }
    }

    internal static void DrawStage(
        SKCanvas canvas,
        float w,
        float h,
        StageThemePalette p,
        float inset,
        float anchorX,
        float anchorY,
        float time,
        float pulse,
        bool reducedMotion)
    {
        if (w < 120 || h < 90) return;

        var pad = Math.Clamp(inset, 8f, MathF.Min(w, h) * 0.16f);
        var frame = new SKRect(pad, pad, w - pad, h - pad);
        const float px = 6f; // crisp pixel-stepped grid unit

        using var clipPath = BuildChamferedPixelFrame(frame, px);

        // 1. Soft outer neon glow outside the chamfered frame.
        using (var glowPaint = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 10f,
            MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 11f),
            Shader = SKShader.CreateLinearGradient(
                new SKPoint(frame.Left, frame.Top),
                new SKPoint(frame.Right, frame.Bottom),
                [p.PrimaryNeon.WithAlpha((byte)(155 * p.GlowIntensity)), p.SecondaryNeon.WithAlpha((byte)(155 * p.GlowIntensity))],
                SKShaderTileMode.Clamp)
        })
        {
            canvas.DrawPath(clipPath, glowPaint);
        }

        // 2. Clipped interior backdrop + SkSL aurora + dithered cyber corners + radial EQ ring + CRT scanlines.
        canvas.Save();
        canvas.ClipPath(clipPath, SKClipOperation.Intersect, antialias: false);

        using (var bgPaint = new SKPaint
        {
            Shader = SKShader.CreateLinearGradient(
                new SKPoint(frame.Left, frame.Top),
                new SKPoint(frame.Right, frame.Bottom),
                [p.BackdropTop, p.BackdropBottom],
                SKShaderTileMode.Clamp)
        })
        {
            canvas.DrawRect(frame, bgPaint);
        }

        // Optional SkSL shader stage glow (skips cleanly if reducedMotion or shader unavailable).
        if (!reducedMotion && AuroraEffect.Value is { } effect)
        {
            var uniforms = new SKRuntimeEffectUniforms(effect)
            {
                ["uRes"] = new[] { frame.Width, frame.Height },
                ["uTime"] = time,
                ["uPrimary"] = new[] { p.PrimaryNeon.Red / 255f, p.PrimaryNeon.Green / 255f, p.PrimaryNeon.Blue / 255f },
                ["uSecondary"] = new[] { p.SecondaryNeon.Red / 255f, p.SecondaryNeon.Green / 255f, p.SecondaryNeon.Blue / 255f },
                ["uEnergy"] = p.SpectrumEnergy + pulse * 0.5f,
                ["uScanline"] = p.ScanlineOpacity
            };
            using var shader = effect.ToShader(uniforms);
            if (shader is not null)
            {
                canvas.Save();
                canvas.Translate(frame.Left, frame.Top);
                using var auroraPaint = new SKPaint { Shader = shader };
                canvas.DrawRect(0, 0, frame.Width, frame.Height, auroraPaint);
                canvas.Restore();
            }
        }

        // Subtle pixel grid + Bayer-like dithered glow corners (Image-1 signature).
        DrawDitherCorners(canvas, frame, p, px);

        // Rotating radial circular EQ spectrum behind character.
        var ringCenter = new SKPoint(frame.Left + frame.Width * anchorX, frame.Top + frame.Height * anchorY);
        var ringRadius = MathF.Min(frame.Width * 0.23f, frame.Height * 0.34f);
        DrawCircularSpectrum(canvas, ringCenter, ringRadius, p, time, p.SpectrumEnergy + pulse * 0.55f);

        // Faint CRT horizontal scanlines.
        if (p.ScanlineOpacity > 0.01f)
        {
            using var scanPaint = new SKPaint { Color = new SKColor(0, 0, 0, (byte)(255 * p.ScanlineOpacity * 0.55f)) };
            for (var y = frame.Top; y < frame.Bottom; y += 4f)
                canvas.DrawRect(frame.Left, y, frame.Width, 1.2f, scanPaint);
        }

        canvas.Restore();

        // 3. Crisp pixel-stepped neon border segments + top/bottom diagonal cyber vents.
        DrawPixelSteppedNeonBorder(canvas, frame, p, px);

        // 4. Drifting pixel music notes & sparkles (slightly extending past the frame for depth!).
        DrawPixelSparklesAndNotes(canvas, frame, p, time, reducedMotion);
    }

    private static SKPath BuildChamferedPixelFrame(SKRect r, float px)
    {
        var c = px * 5f;
        var path = new SKPath();
        // Stepped chamfered polygon matching Image-1's mecha-pixel silhouette.
        path.MoveTo(r.Left + c, r.Top);
        path.LineTo(r.Left + r.Width * 0.52f, r.Top);
        path.LineTo(r.Left + r.Width * 0.55f, r.Top + px * 2f);
        path.LineTo(r.Left + r.Width * 0.72f, r.Top + px * 2f);
        path.LineTo(r.Left + r.Width * 0.75f, r.Top);
        path.LineTo(r.Right - c, r.Top);
        path.LineTo(r.Right, r.Top + c);
        path.LineTo(r.Right, r.Bottom - c);
        path.LineTo(r.Right - c, r.Bottom);
        path.LineTo(r.Left + r.Width * 0.72f, r.Bottom);
        path.LineTo(r.Left + r.Width * 0.69f, r.Bottom - px * 2f);
        path.LineTo(r.Left + r.Width * 0.54f, r.Bottom - px * 2f);
        path.LineTo(r.Left + r.Width * 0.51f, r.Bottom);
        path.LineTo(r.Left + c, r.Bottom);
        path.LineTo(r.Left, r.Bottom - c);
        path.LineTo(r.Left, r.Top + c);
        path.Close();
        return path;
    }

    private static void DrawPixelSteppedNeonBorder(SKCanvas canvas, SKRect r, StageThemePalette p, float px)
    {
        using var borderPath = BuildChamferedPixelFrame(r, px);
        using var stroke = new SKPaint
        {
            IsAntialias = false,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 3.5f,
            Shader = SKShader.CreateLinearGradient(
                new SKPoint(r.Left, r.Top),
                new SKPoint(r.Right, r.Bottom),
                [p.PrimaryNeon, p.SecondaryNeon, p.PrimaryNeon, p.SecondaryNeon],
                [0f, 0.38f, 0.68f, 1f],
                SKShaderTileMode.Clamp)
        };
        canvas.DrawPath(borderPath, stroke);

        // Stepped pixel corner brackets (top-left cyan, bottom-right cyan, top-right magenta, bottom-left magenta).
        using var pxPaint = new SKPaint { IsAntialias = false, Style = SKPaintStyle.Fill };
        for (var i = 0; i < 5; i++)
        {
            var step = i * px;
            pxPaint.Color = p.PrimaryNeon;
            canvas.DrawRect(r.Left + (4 - i) * px, r.Top + step, px, px, pxPaint);
            canvas.DrawRect(r.Right - (5 - i) * px, r.Bottom - px - step, px, px, pxPaint);

            pxPaint.Color = p.SecondaryNeon;
            canvas.DrawRect(r.Right - (5 - i) * px, r.Top + step, px, px, pxPaint);
            canvas.DrawRect(r.Left + (4 - i) * px, r.Bottom - px - step, px, px, pxPaint);
        }

        // Top & bottom diagonal mecha-vent chevrons (like Image-1).
        for (var k = 0; k < 3; k++)
        {
            var vxTop = r.Left + r.Width * 0.76f + k * (px * 2.2f);
            pxPaint.Color = p.PrimaryNeon;
            DrawChevron(canvas, vxTop, r.Top + px * 0.5f, px * 1.3f, px * 1.8f, pxPaint);

            var vxBot = r.Left + r.Width * 0.74f + k * (px * 2.2f);
            pxPaint.Color = p.SecondaryNeon;
            DrawChevron(canvas, vxBot, r.Bottom - px * 2.3f, px * 1.3f, px * 1.8f, pxPaint);
        }
    }

    private static void DrawChevron(SKCanvas canvas, float x, float y, float w, float h, SKPaint paint)
    {
        using var path = new SKPath();
        path.MoveTo(x + w * 0.5f, y);
        path.LineTo(x + w * 1.3f, y);
        path.LineTo(x + w * 0.8f, y + h);
        path.LineTo(x, y + h);
        path.Close();
        canvas.DrawPath(path, paint);
    }

    private static void DrawDitherCorners(SKCanvas canvas, SKRect r, StageThemePalette p, float px)
    {
        using var paint = new SKPaint { IsAntialias = false, Style = SKPaintStyle.Fill };
        const int cols = 10;
        const int rows = 8;
        for (var gx = 0; gx < cols; gx++)
        {
            for (var gy = 0; gy < rows; gy++)
            {
                if (((gx + gy) & 1) != 0) continue;
                var falloff = 1f - (gx / (float)cols * 0.6f + gy / (float)rows * 0.6f);
                if (falloff <= 0.1f) continue;
                var alpha = (byte)(falloff * 55f);

                paint.Color = p.PrimaryNeon.WithAlpha(alpha);
                canvas.DrawRect(r.Left + px * 2 + gx * px, r.Top + px * 2 + gy * px, px - 1f, px - 1f, paint);

                paint.Color = p.SecondaryNeon.WithAlpha(alpha);
                canvas.DrawRect(r.Right - px * 3 - gx * px, r.Bottom - px * 3 - gy * px, px - 1f, px - 1f, paint);
            }
        }
    }

    private static void DrawCircularSpectrum(SKCanvas canvas, SKPoint center, float radius, StageThemePalette p, float time, float energy)
    {
        const int barCount = 48;
        using var barPaint = new SKPaint { IsAntialias = false, Style = SKPaintStyle.Stroke, StrokeWidth = 4f };
        using var ringPaint = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 2f,
            Color = p.PrimaryNeon.WithAlpha(110)
        };

        canvas.DrawCircle(center, radius * 0.84f, ringPaint);
        ringPaint.Color = p.SecondaryNeon.WithAlpha(75);
        canvas.DrawCircle(center, radius * 1.18f, ringPaint);

        var rotOffset = time * 0.25f;
        for (var i = 0; i < barCount; i++)
        {
            var angle = rotOffset + (i / (float)barCount) * MathF.PI * 2f;
            var wave = 0.5f + 0.5f * MathF.Sin(i * 0.65f + time * 4.2f) * MathF.Cos(i * 0.28f - time * 2.1f);
            var barLen = (8f + wave * 34f * Math.Clamp(energy, 0.2f, 1.5f));
            var dir = new SKPoint(MathF.Cos(angle), MathF.Sin(angle));

            var start = new SKPoint(center.X + dir.X * radius, center.Y + dir.Y * radius);
            var end = new SKPoint(center.X + dir.X * (radius + barLen), center.Y + dir.Y * (radius + barLen));

            var colorT = 0.5f + 0.5f * MathF.Sin(angle * 2f + time * 0.6f);
            barPaint.Color = colorT > 0.52f ? p.SecondaryNeon.WithAlpha(210) : p.PrimaryNeon.WithAlpha(220);
            canvas.DrawLine(start, end, barPaint);
        }
    }

    private static void DrawPixelSparklesAndNotes(SKCanvas canvas, SKRect r, StageThemePalette p, float time, bool reducedMotion)
    {
        using var paint = new SKPaint { IsAntialias = false, Style = SKPaintStyle.Fill };
        var anchors = new (float X, float Y, bool IsPink, float Phase)[]
        {
            (0.05f, 0.22f, false, 0.2f),
            (0.11f, 0.14f, true, 1.4f),
            (0.47f, 0.16f, false, 2.3f),
            (0.51f, 0.72f, false, 3.6f),
            (0.76f, 0.82f, true, 0.9f),
            (0.87f, 0.85f, false, 4.1f),
            (0.95f, 0.18f, true, 2.8f)
        };

        for (var i = 0; i < anchors.Length; i++)
        {
            var a = anchors[i];
            var bob = reducedMotion ? 0f : MathF.Sin(time * 2.1f + a.Phase) * 6f;
            var px = r.Left + r.Width * a.X;
            var py = r.Top + r.Height * a.Y + bob;
            paint.Color = (a.IsPink ? p.SecondaryNeon : p.PrimaryNeon).WithAlpha(215);

            if (i % 2 == 0)
            {
                // Crisp 5-pixel eighth-note silhouette.
                canvas.DrawRect(px, py + 8f, 6f, 4f, paint);
                canvas.DrawRect(px + 4f, py, 3f, 10f, paint);
                canvas.DrawRect(px + 4f, py, 8f, 3f, paint);
            }
            else
            {
                // Pixel cross sparkle.
                canvas.DrawRect(px + 3f, py, 3f, 9f, paint);
                canvas.DrawRect(px, py + 3f, 9f, 3f, paint);
            }
        }
    }
}


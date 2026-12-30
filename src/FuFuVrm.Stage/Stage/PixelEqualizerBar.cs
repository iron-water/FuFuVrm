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
/// Image-1 inspired stepped pixel EQ spectrum visualizer paired with a luminous cyan progress bar.
/// </summary>
public sealed class PixelEqualizerBar : Control
{
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private DispatcherTimer? _timer;
    private float _elapsed;

    public double Progress { get; set; } = 0.65;
    public float Energy { get; set; } = 0.85f;
    private bool _reducedMotion;
    public bool ReducedMotion
    {
        get => _reducedMotion;
        set
        {
            if (_reducedMotion == value) return;
            _reducedMotion = value;
            SyncTimer();
            InvalidateVisual();
        }
    }
    public SKColor PrimaryColor { get; set; } = new(0x39, 0xC5, 0xBB);
    public SKColor SecondaryColor { get; set; } = new(0xFF, 0x2A, 0x85);

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (_timer is null)
        {
            _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(24) };
            _timer.Tick += (_, _) =>
            {
                if (!_reducedMotion && IsEffectivelyVisible)
                {
                    _elapsed = (float)_clock.Elapsed.TotalSeconds;
                    InvalidateVisual();
                }
            };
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

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        context.Custom(new EqDrawOp(
            new Rect(Bounds.Size),
            (float)Math.Clamp(Progress, 0.0, 1.0),
            Energy,
            _elapsed,
            PrimaryColor,
            SecondaryColor));
    }

    private sealed class EqDrawOp(
        Rect bounds,
        float progress,
        float energy,
        float time,
        SKColor primary,
        SKColor secondary) : ICustomDrawOperation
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
            var canvas = lease.SkCanvas;
            var w = (float)Bounds.Width;
            var h = (float)Bounds.Height;
            if (w < 40 || h < 24) return;

            var panel = new SKRect(2, 2, w - 2, h - 2);
            using var bgPaint = new SKPaint { IsAntialias = true, Color = new SKColor(0x0B, 0x13, 0x24, 0xD8) };
            using var borderPaint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1.6f, Color = primary.WithAlpha(160) };
            canvas.DrawRoundRect(panel, 8, 8, bgPaint);
            canvas.DrawRoundRect(panel, 8, 8, borderPaint);

            var eqArea = new SKRect(panel.Left + 12, panel.Top + 8, panel.Right - 12, panel.Bottom - 22);
            var barTrack = new SKRect(panel.Left + 12, panel.Bottom - 16, panel.Right - 12, panel.Bottom - 7);

            // Stepped pixel equalizer columns.
            const int cols = 28;
            var colStep = eqArea.Width / cols;
            var barW = MathF.Max(3f, colStep - 3f);
            using var blockPaint = new SKPaint { IsAntialias = false, Style = SKPaintStyle.Fill };

            for (var i = 0; i < cols; i++)
            {
                var u = i / (float)(cols - 1);
                var wave = 0.32f + 0.68f * MathF.Abs(MathF.Sin(i * 0.55f + time * 4.5f) * MathF.Cos(i * 0.23f - time * 2.7f));
                var level = Math.Clamp(wave * energy, 0.12f, 1f);
                var blocks = Math.Max(1, (int)MathF.Round(level * MathF.Max(3f, eqArea.Height / 5f)));
                blockPaint.Color = u > 0.58f ? secondary : primary;

                for (var b = 0; b < blocks; b++)
                {
                    var y = eqArea.Bottom - (b + 1) * 5f;
                    if (y < eqArea.Top) break;
                    canvas.DrawRect(eqArea.Left + i * colStep, y, barW, 3.4f, blockPaint);
                }
            }

            // Progress pill track + luminous cyan fill.
            using var trackPaint = new SKPaint { IsAntialias = true, Color = new SKColor(0x1B, 0x27, 0x3D) };
            canvas.DrawRoundRect(barTrack, 4, 4, trackPaint);

            var fillW = MathF.Max(barTrack.Height, barTrack.Width * progress);
            var fillRect = new SKRect(barTrack.Left, barTrack.Top, barTrack.Left + fillW, barTrack.Bottom);
            using var glow = new SKPaint
            {
                IsAntialias = true,
                Color = primary.WithAlpha(135),
                MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 5f)
            };
            canvas.DrawRoundRect(fillRect, 4, 4, glow);

            using var fillPaint = new SKPaint
            {
                IsAntialias = true,
                Shader = SKShader.CreateLinearGradient(
                    new SKPoint(fillRect.Left, fillRect.Top),
                    new SKPoint(fillRect.Right, fillRect.Top),
                    [primary, new SKColor(0x78, 0xFF, 0xF5)],
                    SKShaderTileMode.Clamp)
            };
            canvas.DrawRoundRect(fillRect, 4, 4, fillPaint);
        }
    }
}


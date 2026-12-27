using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media;
using Avalonia.Threading;
using FuFuVrm;
using FuFuVrm.Avalonia;

namespace FuFuVrm.Preview;

internal sealed class CaptureSession
{
    public required CaptureOptions Options { get; init; }
    public required CharacterController Controller { get; init; }
    public required ViewLoadReport AssetReport { get; init; }
    public string[] RawArgs { get; init; } = [];
    public List<FrameCaptureResult> Results { get; } = [];
    public string? FatalError { get; set; }
    public int ActualWidth { get; set; }
    public int ActualHeight { get; set; }
}

internal sealed class CaptureApp(CaptureSession session) : Application
{
    public override void Initialize()
    {
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.MainWindow = new CaptureWindow(session);
        base.OnFrameworkInitializationCompleted();
    }
}

/// <summary>
/// Dedicated clean capture window: full-surface <see cref="VrmCharacterView"/>, no chrome,
/// external fixed stepping only (AutoSimulationStepping = false), GL readback required.
/// </summary>
internal sealed class CaptureWindow : Window
{
    private readonly CaptureSession _session;
    private readonly VrmCharacterView _view;

    public CaptureWindow(CaptureSession session)
    {
        _session = session;
        Title = "FuFuVrm capture";
        ShowInTaskbar = false;
        CanResize = false;
        WindowDecorations = WindowDecorations.None;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Position = new PixelPoint(32, 32);
        Background = Brushes.Transparent;

        var options = session.Options;
        SizeToContent = SizeToContent.Manual;
        // Initial logical size guess (1:1 DIP); OnOpened corrects it using the actual RenderScaling.
        Width = options.Width;
        Height = options.Height;
        _view = new VrmCharacterView
        {
            TrackPointerWithLookAt = false,
            PauseWhenHidden = false,
            AutoSimulationStepping = false,
            TargetFps = 60,
            CameraInteractionEnabled = false
        };
        _view.ShaderStyle = CaptureCli.CreateStyle(options.StylePreset);
        _view.LoadController(session.Controller, session.AssetReport);
        Content = _view;
        Opened += OnOpened;
    }

    private async void OnOpened(object? sender, EventArgs e)
    {
        Opened -= OnOpened;
        try
        {
            await RunCaptureAsync();
        }
        catch (Exception ex)
        {
            _session.FatalError = $"{ex.GetType().Name}: {ex.Message}";
        }
        finally
        {
            CloseWindow();
        }
    }

    private async Task RunCaptureAsync()
    {
        var options = _session.Options;

        await EnsureRequestedPixelSizeAsync(options);

        for (var i = 0; i < 40 && (_view.Bounds.Width < 1 || _view.Bounds.Height < 1); i++)
            await Task.Delay(25);

        _view.AutoFrame(options.Framing, 0f);
        if (options.OrbitYawDegrees != 0f || options.OrbitPitchDegrees != 0f)
            _view.Camera.Orbit(options.OrbitYawDegrees, options.OrbitPitchDegrees);
        if (MathF.Abs(options.ZoomFactor - 1f) > 1e-6f)
            _view.Camera.ZoomByFactor(options.ZoomFactor);

        _session.Controller.SetFacingYawDegrees(options.YawDegrees, immediate: true);

        for (var i = 0; i < options.Steps; i++)
        {
            var step = _view.AdvanceSimulation(_view.SimulationDriver.StepSeconds);
            if (!step.Accepted || step.Steps != 1)
            {
                throw new InvalidOperationException(
                    $"External fixed-step advance failed at step {i}: accepted={step.Accepted}, reason={step.Rejection}, steps={step.Steps}.");
            }
        }

        if (options.ReferencePath is not null || options.AnimationPath is not null)
            options.Comparison = PoseComparison.Prepare(_session, _view.Camera);
        else if (options.Steps == 0)
            _session.Controller.Runtime.Pose.EvaluateWorldMatrices();

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(Math.Clamp(options.TimeoutSeconds, 1, 600)));
        for (var captureIndex = 0; captureIndex < options.Repeat; captureIndex++)
        {
            var result = await _view.CaptureFrameAsync(cts.Token);
            _session.ActualWidth = result.Width;
            _session.ActualHeight = result.Height;

            if (result.Success && (result.Width != options.Width || result.Height != options.Height))
            {
                _session.Results.Add(new FrameCaptureResult
                {
                    Success = false,
                    VerifiedGlReadback = result.VerifiedGlReadback,
                    Status = "size-mismatch",
                    Error = $"Capture size mismatch: requested {options.Width}x{options.Height} pixels, produced {result.Width}x{result.Height} pixels.",
                    Width = result.Width,
                    Height = result.Height,
                    PixelSha256 = result.PixelSha256,
                    PngSha256 = result.PngSha256,
                    IsPlaceholder = result.IsPlaceholder,
                    Scene = result.Scene
                });
                break;
            }

            _session.Results.Add(result);
            if (!result.Success)
                break;
        }
    }

    private async Task EnsureRequestedPixelSizeAsync(CaptureOptions options)
    {
        // Window Width/Height are DIPs, while the view renders at (Bounds * RenderScaling) physical pixels.
        // Correct the DPI scaling after Opened, verify the actual pixel size, and fail instead of capturing a wrong size.
        var lastScaling = -1.0;
        for (var attempt = 0; attempt < 12; attempt++)
        {
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render);
            var scaling = RenderScaling > 0 && double.IsFinite(RenderScaling) ? RenderScaling : 1.0;
            var bounds = _view.Bounds;
            var actualW = bounds.Width > 0 ? (int)(bounds.Width * scaling) : 0;
            var actualH = bounds.Height > 0 ? (int)(bounds.Height * scaling) : 0;
            if (actualW == options.Width && actualH == options.Height)
            {
                _session.ActualWidth = actualW;
                _session.ActualHeight = actualH;
                return;
            }

            double targetLogicalW;
            double targetLogicalH;
            var scalingChanged = Math.Abs(scaling - lastScaling) > 1e-6;
            if (attempt == 0 || scalingChanged || bounds.Width <= 0 || bounds.Height <= 0
                || !double.IsFinite(bounds.Width) || !double.IsFinite(bounds.Height))
            {
                // Direct DIP target from the requested physical pixels for the current render scaling.
                targetLogicalW = options.Width / scaling;
                targetLogicalH = options.Height / scaling;
                lastScaling = scaling;
            }
            else
            {
                // Small residual correction (client/chrome rounding) applied to the current logical size.
                var currentLogicalW = double.IsFinite(Width) && Width > 0 ? Width : bounds.Width;
                var currentLogicalH = double.IsFinite(Height) && Height > 0 ? Height : bounds.Height;
                targetLogicalW = currentLogicalW + (options.Width - actualW) / scaling;
                targetLogicalH = currentLogicalH + (options.Height - actualH) / scaling;
            }

            Width = Math.Max(16.0, targetLogicalW);
            Height = Math.Max(16.0, targetLogicalH);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            await Task.Delay(70);
        }

        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render);
        var finalScaling = RenderScaling > 0 && double.IsFinite(RenderScaling) ? RenderScaling : 1.0;
        var finalW = _view.Bounds.Width > 0 ? (int)(_view.Bounds.Width * finalScaling) : 0;
        var finalH = _view.Bounds.Height > 0 ? (int)(_view.Bounds.Height * finalScaling) : 0;
        if (finalW != options.Width || finalH != options.Height)
        {
            throw new InvalidOperationException(
                $"Unable to match requested capture size {options.Width}x{options.Height} pixels: view is {finalW}x{finalH} px " +
                $"({_view.Bounds.Width:0.##}x{_view.Bounds.Height:0.##} DIP at render scaling {finalScaling:0.###}).");
        }
    }

    private void CloseWindow()
    {
        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.Shutdown(0);
        else
            Close();
    }
}

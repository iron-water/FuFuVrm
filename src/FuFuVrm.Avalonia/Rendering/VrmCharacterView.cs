using System.Diagnostics;
using System.Numerics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.OpenGL;
using Avalonia.OpenGL.Controls;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using Avalonia.Threading;

namespace FuFuVrm.Avalonia;

/// <summary>
/// Pure, host-agnostic Avalonia 12 3D VRM character host control built for desktop pets (e.g. FUFU),
/// interactive AI bots, launchers, and installers.
/// Provides native OpenGL NPR cel/pop-art rendering with automatic 2D Skia fallback, microsecond
/// part-aware hit-testing for transparent click-through windows, auto framing, and resident power throttling.
/// </summary>
public sealed class VrmCharacterView : Panel
{
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly GlViewport _glViewport;
    private readonly Fallback2DViewport _fallbackViewport;
    private double _lastTimestamp;
    private double _lastRenderTimestamp;
    private bool _glAvailable;
    private bool _glInitAttempted;
    private bool _force2DFallback;
    private bool _isPaused;
    private int _targetFps = 60;
    private DispatcherTimer? _fallbackTimer;
    private string _diagnostics = "Initializing...";

    public VrmCharacterView()
    {
        Controller = new CharacterController(ProceduralAvatarBuilder.CreateCyberIdolTestAvatar());
        ClipToBounds = false;
        Background = Brushes.Transparent;

        _glViewport = new GlViewport(this);
        _fallbackViewport = new Fallback2DViewport(this) { IsVisible = false };
        Children.Add(_glViewport);
        Children.Add(_fallbackViewport);
    }

    public CharacterController Controller { get; private set; }
    public AvatarRuntime Runtime => Controller.Runtime;
    public StageCamera Camera { get; } = new();
    public ToonShaderStyle ShaderStyle { get; set; } = ToonShaderStyle.CreatePopArtAnime();

    /// <summary>When true, moving the pointer over the control smoothly updates eye/head LookAt gaze.</summary>
    public bool TrackPointerWithLookAt { get; set; } = true;

    /// <summary>Automatically pauses simulation & GPU redraw when the control is hidden or detached.</summary>
    public bool PauseWhenHidden { get; set; } = true;

    /// <summary>Optional target frame-rate cap (1..120) so resident desktop pets can drop to 24–30fps while resting.</summary>
    public int TargetFps
    {
        get => _targetFps;
        set
        {
            _targetFps = Math.Clamp(value, 1, 120);
            if (_fallbackTimer is not null)
                _fallbackTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(8, 1000.0 / _targetFps));
        }
    }

    public bool IsPaused
    {
        get => _isPaused;
        set
        {
            if (_isPaused == value) return;
            _isPaused = value;
            if (!_isPaused)
            {
                _lastTimestamp = _clock.Elapsed.TotalSeconds;
                RequestRedraw();
            }
            SyncViewportMode();
        }
    }

    /// <summary>Forces the lightweight 2D Skia fallback path (e.g., for software-rendering or reduced-motion profiles).</summary>
    public bool Force2DFallback
    {
        get => _force2DFallback;
        set
        {
            if (_force2DFallback == value) return;
            _force2DFallback = value;
            SyncViewportMode();
            DiagnosticsChanged?.Invoke(RendererDiagnostics);
        }
    }

    public bool IsUsing2DFallback => _force2DFallback || (_glInitAttempted && !_glAvailable);

    public string RendererDiagnostics => _force2DFallback
        ? $"2D Skia Fallback (forced; GPU={_diagnostics})"
        : _glAvailable ? _diagnostics : $"2D Skia Fallback ({_diagnostics})";

    public event Action<string>? DiagnosticsChanged;
    public event Action<CharacterController>? CharacterLoaded;
    public event Action<CharacterHitResult>? PartClicked;

    public void LoadController(CharacterController controller)
    {
        ArgumentNullException.ThrowIfNull(controller);
        Controller = controller;
        CharacterLoaded?.Invoke(Controller);
        RequestRedraw();
    }

    public void LoadAvatar(VrmDocument document) =>
        LoadController(new CharacterController(document));

    public void LoadAvatarFromFile(string vrmPath) =>
        LoadAvatar(VrmLoader.LoadFromFile(vrmPath));

    public void LoadFromManifest(string manifestPath) =>
        LoadController(CharacterController.LoadFromManifest(manifestPath));

    public void LoadProceduralPlaceholder() =>
        LoadAvatar(ProceduralAvatarBuilder.CreateCyberIdolTestAvatar());

    public void AutoFrame(AvatarFramingMode mode = AvatarFramingMode.FullBody, float horizontalOffset = 0f)
    {
        var aspect = Bounds.Width > 1 && Bounds.Height > 1 ? (float)(Bounds.Width / Bounds.Height) : 1f;
        Camera.AutoFrame(Runtime.Pose, mode, horizontalOffset, aspect);
        RequestRedraw();
    }

    /// <summary>
    /// Microsecond skeleton-ray hit-test returning whether a client point (DIP) hits the character solid body.
    /// Designed to wire directly into desktop-pet Win32 WM_NCHITTEST transparent click-through handlers.
    /// </summary>
    public bool HitTestCharacter(Point clientPoint, double scale = 1.0) =>
        HitTestPart(clientPoint, scale).Hit;

    /// <summary>
    /// Returns the exact hit body region (<see cref="CharacterHitPart"/>) and 3D world intersection point.
    /// </summary>
    public CharacterHitResult HitTestPart(Point clientPoint, double scale = 1.0)
    {
        var safeScale = Math.Max(0.1, scale);
        var w = Bounds.Width > 1 ? Bounds.Width : Width;
        var h = Bounds.Height > 1 ? Bounds.Height : Height;
        if (double.IsNaN(w) || double.IsNaN(h) || w <= 1 || h <= 1)
            return CharacterHitResult.Miss;

        var localX = clientPoint.X / safeScale;
        var localY = clientPoint.Y / safeScale;
        if (localX < 0 || localY < 0 || localX > w || localY > h)
            return CharacterHitResult.Miss;

        var (ndcX, ndcY) = StageCamera.ScreenToNdc(localX, localY, w, h);
        var vp = Camera.CreateViewProjection((float)(w / h));
        if (!VrmMath.TryUnprojectRay(ndcX, ndcY, vp, out var origin, out var dir))
            return CharacterHitResult.Miss;

        return CharacterHitTester.HitTestRay(Runtime.Pose, origin, dir);
    }

    /// <summary>
    /// Projects the center of any Avalonia <see cref="Control"/> in the same visual tree into
    /// a 3D world point on the character's front interaction plane for 2-Bone IK or LookAt targeting.
    /// </summary>
    public bool TryProjectControlToWorld(Control targetControl, out Vector3 worldPoint, float planeZOffset = 0.24f)
    {
        worldPoint = Vector3.Zero;
        if (targetControl is null || Bounds.Width <= 1 || Bounds.Height <= 1)
            return false;

        var center = new Point(targetControl.Bounds.Width * 0.5, targetControl.Bounds.Height * 0.5);
        var mapped = targetControl.TranslatePoint(center, this);
        if (mapped is null) return false;

        return TryProjectViewportPointToWorld(mapped.Value, out worldPoint, planeZOffset);
    }

    public bool TryProjectViewportPointToWorld(Point point, out Vector3 worldPoint, float planeZOffset = 0.24f)
    {
        var anchor = Runtime.Pose.TryGetHumanoidWorldPosition(HumanoidBone.Chest, out var chest)
            ? chest
            : new Vector3(0f, 1.18f, 0f);
        var forward = Vector3.Transform(Vector3.UnitZ, Quaternion.CreateFromAxisAngle(Vector3.UnitY, Runtime.Pose.RootYawRadians));
        var planePoint = anchor + forward * planeZOffset;
        var planeNormal = VrmMath.SafeNormalize(Camera.Eye - Camera.Target, Vector3.UnitZ);

        return Camera.TryScreenToWorldOnPlane(
            point.X,
            point.Y,
            Bounds.Width,
            Bounds.Height,
            planePoint,
            planeNormal,
            out worldPoint);
    }

    public bool ReachControl(ArmSide side, Control targetControl, float weight = 1f, float planeZOffset = 0.24f)
    {
        if (!TryProjectControlToWorld(targetControl, out var worldTarget, planeZOffset))
            return false;

        Controller.SetArmReach(side, worldTarget, weight);
        return true;
    }

    public void ReachWorldPoint(ArmSide side, Vector3 worldPoint, float weight = 1f) =>
        Controller.SetArmReach(side, worldPoint, weight);

    public void ReleaseArm(ArmSide side) =>
        Controller.ReleaseArm(side);

    public void UpdatePointerGaze(Point pointInView)
    {
        if (!TrackPointerWithLookAt || Bounds.Width <= 1 || Bounds.Height <= 1)
            return;

        if (TryProjectViewportPointToWorld(pointInView, out var worldTarget, planeZOffset: 0.75f))
        {
            Controller.LookAtWorld(worldTarget);
        }
        else
        {
            var nx = (float)((pointInView.X / Bounds.Width) * 2.0 - 1.0);
            var ny = (float)(1.0 - (pointInView.Y / Bounds.Height) * 2.0);
            Controller.LookAtNormalized(nx, ny);
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _lastTimestamp = _clock.Elapsed.TotalSeconds;
        SyncViewportMode();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        StopFallbackTicker();
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        UpdatePointerGaze(e.GetPosition(this));
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        if (TrackPointerWithLookAt)
            Controller.ClearLookAt();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            var hit = HitTestPart(e.GetPosition(this));
            if (hit.Hit)
                PartClicked?.Invoke(hit);
        }
    }

    internal bool ShouldSkipFrame()
    {
        if (_isPaused || (PauseWhenHidden && !IsEffectivelyVisible))
            return true;

        var minInterval = 1.0 / Math.Max(1, _targetFps);
        var now = _clock.Elapsed.TotalSeconds;
        if (_targetFps < 60 && (now - _lastRenderTimestamp) < minInterval * 0.92)
            return true;

        _lastRenderTimestamp = now;
        return false;
    }

    internal void StepSimulation()
    {
        if (_isPaused) return;
        var now = _clock.Elapsed.TotalSeconds;
        var dt = (float)(now - _lastTimestamp);
        _lastTimestamp = now;
        if (dt > 0f)
            Controller.Step(dt);
    }

    internal void ReportGlState(bool available, string diagnostics)
    {
        _glInitAttempted = true;
        _glAvailable = available;
        _diagnostics = diagnostics;
        Dispatcher.UIThread.Post(() =>
        {
            SyncViewportMode();
            DiagnosticsChanged?.Invoke(RendererDiagnostics);
        });
    }

    private void RequestRedraw()
    {
        if (IsUsing2DFallback)
            _fallbackViewport.InvalidateVisual();
        else
            _glViewport.RequestNextFrameRendering();
    }

    private void SyncViewportMode()
    {
        var use2D = IsUsing2DFallback;
        _glViewport.IsVisible = !use2D;
        _fallbackViewport.IsVisible = use2D;

        if (use2D && !_isPaused && VisualRoot is not null)
        {
            if (_fallbackTimer is null)
            {
                _fallbackTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(Math.Max(8, 1000.0 / _targetFps)) };
                _fallbackTimer.Tick += (_, _) =>
                {
                    if (!PauseWhenHidden || IsEffectivelyVisible)
                        _fallbackViewport.InvalidateVisual();
                };
            }
            if (!_fallbackTimer.IsEnabled)
                _fallbackTimer.Start();
            _fallbackViewport.InvalidateVisual();
        }
        else
        {
            StopFallbackTicker();
            if (_glAvailable && !_force2DFallback && !_isPaused)
                _glViewport.RequestNextFrameRendering();
        }
    }

    private void StopFallbackTicker()
    {
        if (_fallbackTimer is not null && _fallbackTimer.IsEnabled)
            _fallbackTimer.Stop();
    }

    private sealed class GlViewport(VrmCharacterView owner) : OpenGlControlBase
    {
        private GlAvatarRenderer? _renderer;

        protected override void OnOpenGlInit(GlInterface gl)
        {
            base.OnOpenGlInit(gl);
            _renderer?.Dispose();
            _renderer = null;

            try
            {
                var ok = GlAvatarRenderer.TryCreate(gl, GlVersion, out _renderer, out var diag);
                owner.ReportGlState(ok, diag);
            }
            catch (Exception ex)
            {
                owner.ReportGlState(false, $"OpenGL init exception: {ex.GetType().Name}: {ex.Message}");
            }
        }

        protected override void OnOpenGlDeinit(GlInterface gl)
        {
            _renderer?.Dispose();
            _renderer = null;
            base.OnOpenGlDeinit(gl);
        }

        protected override void OnOpenGlLost()
        {
            _renderer = null;
            owner.ReportGlState(false, "OpenGL context lost");
            base.OnOpenGlLost();
        }

        protected override void OnOpenGlRender(GlInterface gl, int fb)
        {
            if (owner.IsUsing2DFallback || _renderer is null)
                return;

            if (!owner.ShouldSkipFrame())
            {
                owner.StepSimulation();

                var scaling = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1.0;
                var pixelW = Math.Max(1, (int)Math.Round(Bounds.Width * scaling));
                var pixelH = Math.Max(1, (int)Math.Round(Bounds.Height * scaling));

                try
                {
                    _renderer.Render(owner.Runtime, owner.Camera, owner.ShaderStyle, pixelW, pixelH);
                }
                catch (Exception ex)
                {
                    owner.ReportGlState(false, $"OpenGL render error: {ex.Message}");
                    return;
                }
            }

            if (!owner.IsPaused)
                RequestNextFrameRendering();
        }
    }

    private sealed class Fallback2DViewport(VrmCharacterView owner) : Control
    {
        public override void Render(DrawingContext context)
        {
            base.Render(context);
            owner.StepSimulation();
            context.Custom(new FallbackDrawOp(new Rect(Bounds.Size), owner.Runtime, owner.Camera, owner.ShaderStyle));
        }

        private sealed class FallbackDrawOp(
            Rect bounds,
            AvatarRuntime runtime,
            StageCamera camera,
            ToonShaderStyle style) : ICustomDrawOperation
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
                Fallback2DAvatarPainter.Draw(
                    lease.SkCanvas,
                    runtime,
                    camera,
                    style,
                    (float)Bounds.Width,
                    (float)Bounds.Height);
            }
        }
    }
}

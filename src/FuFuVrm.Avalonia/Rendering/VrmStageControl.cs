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
/// Reusable Avalonia 12 3D VRM avatar stage control powered by native <see cref="OpenGlControlBase"/>
/// with automatic 2D Skia fallback when hardware OpenGL/ANGLE is unavailable or software mode is requested.
/// Designed for cross-project reuse (Fufucode installer, FuFu, desktop companions, onboarding).
/// </summary>
public sealed class VrmStageControl : Panel
{
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly GlViewport _glViewport;
    private readonly Fallback2DViewport _fallbackViewport;
    private double _lastTimestamp;
    private bool _glAvailable;
    private bool _glInitAttempted;
    private bool _force2DFallback;
    private DispatcherTimer? _fallbackTimer;
    private string _diagnostics = "Initializing...";

    public VrmStageControl()
    {
        Runtime = new AvatarRuntime(ProceduralAvatarBuilder.CreateCyberIdolTestAvatar());
        ClipToBounds = false;
        Background = Brushes.Transparent;

        _glViewport = new GlViewport(this);
        _fallbackViewport = new Fallback2DViewport(this) { IsVisible = false };
        Children.Add(_glViewport);
        Children.Add(_fallbackViewport);
    }

    public AvatarRuntime Runtime { get; private set; }
    public StageCamera Camera { get; } = new();
    public ToonShaderStyle ShaderStyle { get; set; } = ToonShaderStyle.CreatePopArtAnime();

    /// <summary>When true, moving the pointer over the stage smoothly updates LookAt eye/head gaze.</summary>
    public bool TrackPointerWithLookAt { get; set; } = true;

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
    public event Action<AvatarRuntime>? AvatarLoaded;

    public void LoadAvatar(VrmDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        Runtime = new AvatarRuntime(document);
        AvatarLoaded?.Invoke(Runtime);
        RequestRedraw();
    }

    public void LoadAvatarFromFile(string vrmPath) =>
        LoadAvatar(VrmLoader.LoadFromFile(vrmPath));

    public void LoadProceduralPlaceholder() =>
        LoadAvatar(ProceduralAvatarBuilder.CreateCyberIdolTestAvatar());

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

    /// <summary>
    /// Projects a point in this control's coordinate space onto the character's interaction plane.
    /// </summary>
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

    /// <summary>
    /// Smoothly reaches the specified humanoid arm toward an Avalonia control using 2-Bone IK.
    /// </summary>
    public bool ReachControl(ArmSide side, Control targetControl, float weight = 1f, float planeZOffset = 0.24f)
    {
        if (!TryProjectControlToWorld(targetControl, out var worldTarget, planeZOffset))
            return false;

        var arm = side == ArmSide.Left ? Runtime.LeftArmReach : Runtime.RightArmReach;
        arm.SetTarget(worldTarget, weight);
        return true;
    }

    public void ReachWorldPoint(ArmSide side, Vector3 worldPoint, float weight = 1f)
    {
        var arm = side == ArmSide.Left ? Runtime.LeftArmReach : Runtime.RightArmReach;
        arm.SetTarget(worldPoint, weight);
    }

    public void ReleaseArm(ArmSide side)
    {
        var arm = side == ArmSide.Left ? Runtime.LeftArmReach : Runtime.RightArmReach;
        arm.Release();
    }

    public void UpdatePointerGaze(Point pointInStage)
    {
        if (!TrackPointerWithLookAt || Bounds.Width <= 1 || Bounds.Height <= 1)
            return;

        if (TryProjectViewportPointToWorld(pointInStage, out var worldTarget, planeZOffset: 0.75f))
        {
            Runtime.LookAt.SetWorldTarget(Runtime.Pose, worldTarget);
        }
        else
        {
            var nx = (float)((pointInStage.X / Bounds.Width) * 2.0 - 1.0);
            var ny = (float)(1.0 - (pointInStage.Y / Bounds.Height) * 2.0);
            Runtime.LookAt.SetNormalizedTarget(nx, ny, Runtime.Document.LookAt);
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
            Runtime.LookAt.Reset();
    }

    internal void StepSimulation()
    {
        var now = _clock.Elapsed.TotalSeconds;
        var dt = (float)(now - _lastTimestamp);
        _lastTimestamp = now;
        if (dt > 0f)
            Runtime.Step(dt);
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

        if (use2D && VisualRoot is not null)
        {
            if (_fallbackTimer is null)
            {
                _fallbackTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
                _fallbackTimer.Tick += (_, _) => _fallbackViewport.InvalidateVisual();
            }
            if (!_fallbackTimer.IsEnabled)
                _fallbackTimer.Start();
            _fallbackViewport.InvalidateVisual();
        }
        else
        {
            StopFallbackTicker();
            if (_glAvailable && !_force2DFallback)
                _glViewport.RequestNextFrameRendering();
        }
    }

    private void StopFallbackTicker()
    {
        if (_fallbackTimer is not null && _fallbackTimer.IsEnabled)
            _fallbackTimer.Stop();
    }

    private sealed class GlViewport(VrmStageControl owner) : OpenGlControlBase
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

            RequestNextFrameRendering();
        }
    }

    private sealed class Fallback2DViewport(VrmStageControl owner) : Control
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

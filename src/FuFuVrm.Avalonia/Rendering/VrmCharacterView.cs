using System.Diagnostics;
using System.Numerics;
using System.Security.Cryptography;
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

/// <summary>Provenance of the asset currently loaded into a <see cref="VrmCharacterView"/>.</summary>
public enum ViewAssetSource
{
    None = 0,
    ProceduralPlaceholder = 1,
    VrmFile = 2,
    Manifest = 3,
    InMemoryDocument = 4,
    Controller = 5
}

/// <summary>
/// Explicit, inspectable load result. A failed load never claims success, and a procedural
/// placeholder is always marked <see cref="IsPlaceholder"/> so hosts/capture tools can reject it.
/// </summary>
public sealed record ViewLoadReport(
    bool Succeeded,
    ViewAssetSource Source,
    string RequestedPath,
    string ManifestPath,
    string ManifestSha256,
    string ModelPath,
    string ModelSha256,
    bool IsPlaceholder,
    string Message,
    IReadOnlyList<string> Warnings)
{
    public string SourceName => Source switch
    {
        ViewAssetSource.ProceduralPlaceholder => "procedural-placeholder",
        ViewAssetSource.VrmFile => "vrm-file",
        ViewAssetSource.Manifest => "manifest",
        ViewAssetSource.InMemoryDocument => "in-memory-document",
        ViewAssetSource.Controller => "controller",
        _ => "none"
    };

    public string ToSummaryString()
    {
        var parts = new List<string>
        {
            $"succeeded={Succeeded}",
            $"source={SourceName}",
            $"placeholder={IsPlaceholder}"
        };
        if (!string.IsNullOrEmpty(ModelPath)) parts.Add($"model={ModelPath}");
        if (!string.IsNullOrEmpty(ModelSha256)) parts.Add($"modelSha256={ModelSha256}");
        if (!string.IsNullOrEmpty(ManifestPath)) parts.Add($"manifest={ManifestPath}");
        if (!string.IsNullOrEmpty(ManifestSha256)) parts.Add($"manifestSha256={ManifestSha256}");
        if (!string.IsNullOrEmpty(Message)) parts.Add($"message={Message}");
        if (Warnings.Count > 0) parts.Add($"warnings={Warnings.Count}");
        return string.Join(", ", parts);
    }
}

/// <summary>Why a simulation advance request was rejected.</summary>
public enum ViewAdvanceRejection
{
    None = 0,
    Paused = 1,
    ManualSteppingEnabled = 2,
    AutoSteppingEnabled = 3,
    InvalidElapsed = 4
}

/// <summary>Result of one view simulation clock advance (auto render frame or external host call).</summary>
public readonly record struct ViewSimulationAdvance(
    bool Accepted,
    ViewAdvanceRejection Rejection,
    int Steps,
    float SimulatedSeconds,
    float DroppedSeconds,
    float AccumulatorSeconds);

/// <summary>Read-only view simulation telemetry snapshot.</summary>
public readonly record struct ViewSimulationStats(
    long FixedSteps,
    double SimulatedSeconds,
    double DroppedSeconds,
    double ClearedBacklogSeconds,
    float AccumulatorSeconds,
    int AdvanceCalls,
    int MaxStepsInOneAdvance,
    int BacklogClears,
    long RejectedExternalAdvances,
    long SuppressedAutoAdvances,
    bool AutoStepping,
    bool Paused,
    float StepSeconds,
    int MaxCatchUpSteps);

/// <summary>
/// Owns the single fixed-step <see cref="AvatarSimulationClock"/> used by <see cref="VrmCharacterView"/>.
/// Default mode auto-steps from rendered frames; hosts may switch to external driving
/// (<see cref="AutoStepping"/> = false) and call <see cref="AdvanceExternal"/> without double-stepping.
/// Pause/resume and mode switches discard pending sub-step backlog instead of catching up across the gap.
/// </summary>
public sealed class ViewSimulationDriver
{
    private AvatarSimulationClock _clock;
    private bool _paused;
    private bool _autoStepping = true;
    private long _fixedSteps;
    private double _droppedSeconds;
    private double _clearedBacklogSeconds;
    private int _advanceCalls;
    private int _maxStepsInOneAdvance;
    private int _backlogClears;
    private long _rejectedExternalAdvances;
    private long _suppressedAutoAdvances;

    public ViewSimulationDriver(
        float stepSeconds = AvatarSimulationClock.DefaultStepSeconds,
        int maxCatchUpSteps = AvatarSimulationClock.DefaultMaxCatchUpSteps)
    {
        _clock = new AvatarSimulationClock(stepSeconds, maxCatchUpSteps);
    }

    public float StepSeconds => _clock.StepSeconds;
    public int MaxCatchUpSteps => _clock.MaxCatchUpSteps;
    public float AccumulatorSeconds => _clock.AccumulatorSeconds;

    /// <summary>When true, simulation time is frozen and render-driven advances are rejected. Setting clears pending backlog.</summary>
    public bool Paused
    {
        get => _paused;
        set
        {
            if (_paused == value) return;
            _paused = value;
            DiscardBacklog();
        }
    }

    /// <summary>
    /// When true (default) the view advances simulation from its own render frames.
    /// When false the host drives simulation via <see cref="AdvanceExternal"/> only.
    /// Changing this clears pending backlog so the two modes never overlap or catch up across the switch.
    /// </summary>
    public bool AutoStepping
    {
        get => _autoStepping;
        set
        {
            if (_autoStepping == value) return;
            _autoStepping = value;
            DiscardBacklog();
        }
    }

    public ViewSimulationStats Stats => new(
        _fixedSteps,
        _fixedSteps * (double)_clock.StepSeconds,
        _droppedSeconds,
        _clearedBacklogSeconds,
        _clock.AccumulatorSeconds,
        _advanceCalls,
        _maxStepsInOneAdvance,
        _backlogClears,
        _rejectedExternalAdvances,
        _suppressedAutoAdvances,
        _autoStepping,
        _paused,
        _clock.StepSeconds,
        _clock.MaxCatchUpSteps);

    /// <summary>Render-frame entry point: accepted only while auto-stepping is enabled and not paused.</summary>
    public ViewSimulationAdvance AdvanceAuto(float elapsedSeconds, Action<float> simulate)
    {
        ArgumentNullException.ThrowIfNull(simulate);
        if (!IsValidElapsed(elapsedSeconds))
            return Rejected(ViewAdvanceRejection.InvalidElapsed);
        if (_paused)
        {
            _suppressedAutoAdvances++;
            return Rejected(ViewAdvanceRejection.Paused);
        }
        if (!_autoStepping)
        {
            _suppressedAutoAdvances++;
            return Rejected(ViewAdvanceRejection.ManualSteppingEnabled);
        }
        return AdvanceCore(elapsedSeconds, simulate);
    }

    /// <summary>
    /// Host/external entry point. Rejected while auto-stepping is enabled (prevents double stepping),
    /// while paused, or for non-finite/negative elapsed time.
    /// </summary>
    public ViewSimulationAdvance AdvanceExternal(float elapsedSeconds, Action<float> simulate)
    {
        ArgumentNullException.ThrowIfNull(simulate);
        if (!IsValidElapsed(elapsedSeconds))
        {
            _rejectedExternalAdvances++;
            return Rejected(ViewAdvanceRejection.InvalidElapsed);
        }
        if (_autoStepping)
        {
            _rejectedExternalAdvances++;
            return Rejected(ViewAdvanceRejection.AutoSteppingEnabled);
        }
        if (_paused)
        {
            _rejectedExternalAdvances++;
            return Rejected(ViewAdvanceRejection.Paused);
        }
        return AdvanceCore(elapsedSeconds, simulate);
    }

    /// <summary>Clears pending sub-step time and returns the seconds discarded.</summary>
    public double DiscardBacklog()
    {
        var pending = _clock.AccumulatorSeconds;
        _clock.Reset();
        _clearedBacklogSeconds += pending;
        _backlogClears++;
        return pending;
    }

    private ViewSimulationAdvance AdvanceCore(float elapsedSeconds, Action<float> simulate)
    {
        var advance = _clock.Advance(elapsedSeconds, simulate);
        _fixedSteps += advance.Steps;
        _droppedSeconds += advance.DroppedSeconds;
        _advanceCalls++;
        if (advance.Steps > _maxStepsInOneAdvance)
            _maxStepsInOneAdvance = advance.Steps;
        return new ViewSimulationAdvance(
            true,
            ViewAdvanceRejection.None,
            advance.Steps,
            advance.SimulatedSeconds,
            advance.DroppedSeconds,
            advance.AccumulatorSeconds);
    }

    private static bool IsValidElapsed(float elapsedSeconds) =>
        float.IsFinite(elapsedSeconds) && elapsedSeconds >= 0f;

    private static ViewSimulationAdvance Rejected(ViewAdvanceRejection rejection) =>
        new(false, rejection, 0, 0f, 0f, 0f);
}

/// <summary>Front-end (view) and back-end (renderer) diagnostic snapshot; never claims GL before it is confirmed.</summary>
public sealed record ViewDiagnosticsSnapshot(
    string BackendKind,
    string BackendDetail,
    bool IsUsing2DFallback,
    bool Force2DFallback,
    bool GlInitAttempted,
    bool GlAvailable,
    string GlApiVersion,
    string GlVersionString,
    string GlVendor,
    string GlRenderer,
    ViewLoadReport LoadedAsset,
    ViewLoadReport LastLoad,
    ViewSimulationStats Simulation,
    int TargetFps,
    bool IsPaused,
    bool AutoSimulationStepping,
    bool CameraInteractionEnabled,
    bool IsPlaceholderAvatar,
    StageCameraSnapshot Camera,
    string MaterialDiagnostics);

/// <summary>
/// Host-agnostic Avalonia 12 character view with no application chrome or workflow.
/// Provides native OpenGL NPR cel/pop-art rendering with automatic 2D Skia fallback,
/// part-aware hit-testing for transparent click-through windows, auto framing, resident power throttling,
/// one fixed-step simulation clock (with explicit external-drive mode), manual camera orbit/zoom/reset,
/// explicit load/render diagnostics, and GL-confirmed frame capture.
/// </summary>
public sealed class VrmCharacterView : Panel
{
    private const string PlaceholderTitle = "FuFuVrm Procedural Cyber-Idol Placeholder";
    private const float OrbitDegreesPerPixel = 0.35f;

    private readonly Stopwatch _wallClock = Stopwatch.StartNew();
    private readonly GlViewport _glViewport;
    private readonly Fallback2DViewport _fallbackViewport;
    private readonly DebugGizmoOverlay _debugOverlay;
    private readonly ViewSimulationDriver _simulation = new();
    private readonly object _captureGate = new();
    private PendingCapture? _pendingCapture;
    private double _lastTimestamp;
    private double _lastRenderTimestamp;
    private bool _glAvailable;
    private bool _glInitAttempted;
    private bool _force2DFallback;
    private bool _hiddenBacklogPending;
    private int _targetFps = 60;
    private DispatcherTimer? _fallbackTimer;
    private string _diagnostics = "Initializing...";
    private string _glApiVersion = string.Empty;
    private string _glVersionString = string.Empty;
    private string _glVendor = string.Empty;
    private string _glRenderer = string.Empty;
    private ViewLoadReport _loadedAsset;
    private ViewLoadReport _lastLoad;
    private string _materialDiagnostics = string.Empty;
    private MaterialDiagnosticsReport? _lastMaterialReport;
    private bool _isOrbiting;
    private bool _isPanning;
    private Point _lastOrbitPoint;
    private float _targetMoverAngle;

    public VrmCharacterView()
    {
        Controller = new CharacterController(ProceduralAvatarBuilder.CreateCyberIdolTestAvatar());
        _loadedAsset = new ViewLoadReport(
            true,
            ViewAssetSource.ProceduralPlaceholder,
            string.Empty,
            string.Empty,
            string.Empty,
            string.Empty,
            string.Empty,
            true,
            "Initial default procedural placeholder (no external model loaded).",
            Array.Empty<string>());
        _lastLoad = _loadedAsset;
        ClipToBounds = false;
        Background = Brushes.Transparent;

        _glViewport = new GlViewport(this);
        _fallbackViewport = new Fallback2DViewport(this) { IsVisible = false };
        _debugOverlay = new DebugGizmoOverlay(this) { IsHitTestVisible = false };
        Children.Add(_glViewport);
        Children.Add(_fallbackViewport);
        Children.Add(_debugOverlay);
    }

    public CharacterController Controller { get; private set; }
    public AvatarRuntime Runtime => Controller.Runtime;
    public StageCamera Camera { get; } = new();
    public ToonShaderStyle ShaderStyle { get; set; } = ToonShaderStyle.CreateMToon();
    public VrmDebugOverlayOptions DebugOverlay { get; } = new();

    /// <summary>Returns the camera used for the current viewport pass (FirstPerson POV when active, else orbital Camera).</summary>
    public StageCamera GetActiveRenderCamera() =>
        DebugOverlay.FirstPersonMode == FirstPersonViewMode.FirstPerson
            ? StageCamera.CreateFirstPersonCamera(Runtime.Pose)
            : Camera;

    /// <summary>The single fixed-step simulation clock driver owned by this view (read-only usage).</summary>
    public ViewSimulationDriver SimulationDriver => _simulation;

    /// <summary>Read-only snapshot of simulation steps, dropped time and cleared backlog.</summary>
    public ViewSimulationStats SimulationStats => _simulation.Stats;

    /// <summary>Fixed step in seconds used by this view's simulation clock.</summary>
    public float SimulationStepSeconds => _simulation.StepSeconds;

    /// <summary>Maximum fixed steps executed per advance (catch-up budget).</summary>
    public int SimulationMaxCatchUpSteps => _simulation.MaxCatchUpSteps;

    /// <summary>Asset provenance for the controller currently shown by the view.</summary>
    public ViewLoadReport LoadedAssetReport => _loadedAsset;

    /// <summary>Most recent load attempt (success or explicit failure).</summary>
    public ViewLoadReport LastLoadReport => _lastLoad;

    /// <summary>True when the current controller is the procedural placeholder (never a real model).</summary>
    public bool IsPlaceholderAvatar =>
        _loadedAsset.IsPlaceholder
        || Controller.AssetReport.UsedPlaceholder
        || LooksLikePlaceholder(Controller.Runtime.Document);

    /// <summary>When true, moving the pointer over the control smoothly updates eye/head LookAt gaze.</summary>
    public bool TrackPointerWithLookAt { get; set; } = true;

    /// <summary>Automatically pauses simulation &amp; GPU redraw when the control is hidden or detached.</summary>
    public bool PauseWhenHidden { get; set; } = true;

    /// <summary>
    /// Enables pointer-driven camera interaction: right/middle drag orbits, wheel zooms,
    /// right/middle double-click resets. Programmatic OrbitCamera/ZoomCamera/ResetCamera remain available.
    /// </summary>
    public bool CameraInteractionEnabled { get; set; } = true;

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

    /// <summary>
    /// Default true: the view advances its single fixed-step clock from rendered frames.
    /// Set false to let a host drive simulation externally through <see cref="AdvanceSimulation"/> (avoids double stepping).
    /// </summary>
    public bool AutoSimulationStepping
    {
        get => _simulation.AutoStepping;
        set
        {
            if (_simulation.AutoStepping == value) return;
            _simulation.AutoStepping = value;
            _lastTimestamp = _wallClock.Elapsed.TotalSeconds;
            _hiddenBacklogPending = false;
            SyncViewportMode();
            if (value)
                RequestRedraw();
            DiagnosticsChanged?.Invoke(RendererDiagnostics);
        }
    }

    public bool IsPaused
    {
        get => _simulation.Paused;
        set
        {
            if (_simulation.Paused == value) return;
            _simulation.Paused = value;
            if (!value)
            {
                _lastTimestamp = _wallClock.Elapsed.TotalSeconds;
                _hiddenBacklogPending = false;
                RequestRedraw();
            }
            SyncViewportMode();
            DiagnosticsChanged?.Invoke(RendererDiagnostics);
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
            if (value)
                FailPendingCapture("fallback-2d", "2D Skia fallback was forced before the GL capture completed.");
            SyncViewportMode();
            DiagnosticsChanged?.Invoke(RendererDiagnostics);
        }
    }

    public bool IsUsing2DFallback => _force2DFallback || (_glInitAttempted && !_glAvailable);

    /// <summary>True while a GL frame capture request is waiting for the next rendered frame.</summary>
    public bool IsCapturePending
    {
        get
        {
            lock (_captureGate)
                return _pendingCapture is not null;
        }
    }

    public string RendererDiagnostics
    {
        get
        {
            if (_force2DFallback)
                return $"2D Skia Fallback (forced; GPU={_diagnostics})";
            if (_glAvailable)
                return _diagnostics;
            if (_glInitAttempted)
                return $"2D Skia Fallback ({_diagnostics})";
            return $"OpenGL initialization pending ({_diagnostics})";
        }
    }

    public event Action<string>? DiagnosticsChanged;
    public event Action<CharacterController>? CharacterLoaded;
    public event Action<CharacterHitResult>? PartClicked;
    public event Action<ViewLoadReport>? LoadFailed;
    public event Action<StageCamera>? CameraChanged;

    /// <summary>Full front-end/back-end diagnostic snapshot (renderer, load state, simulation, camera).</summary>
    public ViewDiagnosticsSnapshot GetDiagnostics()
    {
        var backendKind = BackendKind;
        return new ViewDiagnosticsSnapshot(
            backendKind,
            RendererDiagnostics,
            IsUsing2DFallback,
            _force2DFallback,
            _glInitAttempted,
            _glAvailable,
            _glApiVersion,
            _glVersionString,
            _glVendor,
            _glRenderer,
            _loadedAsset,
            _lastLoad,
            _simulation.Stats,
            _targetFps,
            IsPaused,
            AutoSimulationStepping,
            CameraInteractionEnabled,
            IsPlaceholderAvatar,
            Camera.Snapshot(),
            _materialDiagnostics);
    }

    public void LoadController(CharacterController controller, ViewLoadReport? loadReport = null)
    {
        ArgumentNullException.ThrowIfNull(controller);
        SetController(controller, loadReport ?? BuildReportFromController(controller));
    }

    public void LoadAvatar(VrmDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var controller = new CharacterController(document);
        var placeholder = LooksLikePlaceholder(document);
        var report = new ViewLoadReport(
            true,
            placeholder ? ViewAssetSource.ProceduralPlaceholder : ViewAssetSource.InMemoryDocument,
            string.Empty,
            string.Empty,
            string.Empty,
            string.Empty,
            string.Empty,
            placeholder,
            placeholder ? "Loaded procedural placeholder document." : "Loaded in-memory VrmDocument (no file hash).",
            Array.Empty<string>());
        SetController(controller, report);
    }

    public void LoadAvatarFromFile(string vrmPath)
    {
        var full = Path.GetFullPath(vrmPath);
        var sha = string.Empty;
        try
        {
            var bytes = File.ReadAllBytes(full);
            sha = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes));
            var document = VrmLoader.LoadFromBytes(bytes);
            var controller = new CharacterController(document);
            var placeholder = LooksLikePlaceholder(document);
            var report = new ViewLoadReport(
                true,
                ViewAssetSource.VrmFile,
                full,
                string.Empty,
                string.Empty,
                full,
                sha,
                placeholder,
                placeholder ? "Loaded file contains the procedural placeholder model." : "Loaded VRM/GLB file.",
                Array.Empty<string>());
            SetController(controller, report);
        }
        catch (Exception ex)
        {
            RecordLoadFailure(new ViewLoadReport(
                false,
                ViewAssetSource.VrmFile,
                full,
                string.Empty,
                string.Empty,
                full,
                sha,
                false,
                $"{ex.GetType().Name}: {ex.Message}",
                Array.Empty<string>()));
            throw;
        }
    }

    public void LoadFromManifest(string manifestPath)
    {
        var full = Path.GetFullPath(manifestPath);
        var manifestSha = ComputeFileSha256OrEmpty(full);
        var modelPath = string.Empty;
        var modelSha = string.Empty;
        try
        {
            var dir = Path.GetDirectoryName(full) ?? Environment.CurrentDirectory;
            var manifest = CharacterAssetManifest.LoadFromFile(full);
            modelPath = manifest.ResolveRelativePath(dir, manifest.ModelPath);
            modelSha = ComputeFileSha256OrEmpty(modelPath);
            var controller = CharacterController.LoadFromManifestStrict(full);
            var asset = controller.AssetReport;
            modelPath = string.IsNullOrEmpty(asset.ModelPath) ? modelPath : asset.ModelPath;
            modelSha = string.IsNullOrEmpty(asset.ModelSha256) ? modelSha : asset.ModelSha256;
            var placeholder = asset.UsedPlaceholder || LooksLikePlaceholder(controller.Runtime.Document);
            var report = new ViewLoadReport(
                true,
                ViewAssetSource.Manifest,
                full,
                full,
                manifestSha,
                modelPath,
                modelSha,
                placeholder,
                $"Manifest loaded strictly (slots={controller.RegisteredSlots.Count}).",
                asset.Warnings);
            SetController(controller, report);
        }
        catch (Exception ex)
        {
            RecordLoadFailure(new ViewLoadReport(
                false,
                ViewAssetSource.Manifest,
                full,
                full,
                manifestSha,
                modelPath,
                modelSha,
                false,
                $"{ex.GetType().Name}: {ex.Message}",
                Array.Empty<string>()));
            throw;
        }
    }

    public void LoadProceduralPlaceholder()
    {
        var document = ProceduralAvatarBuilder.CreateCyberIdolTestAvatar();
        var controller = new CharacterController(document);
        var report = new ViewLoadReport(
            true,
            ViewAssetSource.ProceduralPlaceholder,
            string.Empty,
            string.Empty,
            string.Empty,
            string.Empty,
            string.Empty,
            true,
            "Explicit procedural placeholder (not a real model).",
            Array.Empty<string>());
        SetController(controller, report);
    }

    public void AutoFrame(AvatarFramingMode mode = AvatarFramingMode.FullBody, float horizontalOffset = 0f)
    {
        var aspect = Bounds.Width > 1 && Bounds.Height > 1 ? (float)(Bounds.Width / Bounds.Height) : 1f;
        Camera.AutoFrame(Runtime.Pose, mode, horizontalOffset, aspect);
        CameraChanged?.Invoke(Camera);
        RequestRedraw();
    }

    /// <summary>Orbits the camera around its target by degrees (programmatic equivalent of pointer orbit).</summary>
    public bool OrbitCamera(float deltaYawDegrees, float deltaPitchDegrees)
    {
        if (!Camera.Orbit(deltaYawDegrees, deltaPitchDegrees)) return false;
        CameraChanged?.Invoke(Camera);
        RequestRedraw();
        return true;
    }

    /// <summary>Scales camera distance (factor &lt; 1 zooms in, &gt; 1 zooms out).</summary>
    public bool ZoomCamera(float factor)
    {
        if (!Camera.ZoomByFactor(factor)) return false;
        CameraChanged?.Invoke(Camera);
        RequestRedraw();
        return true;
    }

    /// <summary>Restores the home framing captured by the last AutoFrame/SetView call.</summary>
    public bool ResetCamera()
    {
        var changed = Camera.ResetView();
        CameraChanged?.Invoke(Camera);
        RequestRedraw();
        return changed;
    }

    /// <summary>
    /// External fixed-step simulation entry. Accepted only after setting <see cref="AutoSimulationStepping"/> = false.
    /// Rejected while auto-stepping is enabled so the view never double-steps the same controller.
    /// </summary>
    public ViewSimulationAdvance AdvanceSimulation(float elapsedSeconds)
    {
        var advance = _simulation.AdvanceExternal(elapsedSeconds, dt => Controller.Step(dt));
        if (advance.Accepted)
        {
            NotifyDriveSkippedElapsed(advance.DroppedSeconds);
            RequestRedraw();
        }
        return advance;
    }

    /// <summary>Requests a redraw of the active backend (call on the UI thread).</summary>
    public void RequestRedraw()
    {
        if (IsUsing2DFallback)
            _fallbackViewport.InvalidateVisual();
        else
            _glViewport.RequestNextFrameRendering();
        _debugOverlay.InvalidateVisual();
    }

    /// <summary>
    /// Requests a real OpenGL frame capture served on the next rendered GL frame (framebuffer read via glReadPixels).
    /// Returns a failed result for 2D fallback/uninitialized/busy/cancelled conditions; a 2D frame never succeeds here.
    /// </summary>
    public Task<FrameCaptureResult> CaptureFrameAsync(CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
            return Task.FromResult(BuildCaptureFailure("cancelled", "Capture was cancelled before a GL frame was rendered."));
        if (IsUsing2DFallback)
            return Task.FromResult(BuildCaptureFailure(
                "fallback-2d",
                $"OpenGL backend is not active ({RendererDiagnostics}); 2D Skia output is not reported as a real GL capture."));

        var scene = FrameCaptureSceneBuilder.Build(this, null, GetCurrentPixelWidth(), GetCurrentPixelHeight());
        PendingCapture pending;
        lock (_captureGate)
        {
            if (_pendingCapture is not null)
                return Task.FromResult(FrameCaptureResultFactory.CreateFailure(
                    "busy",
                    "Another frame capture request is already pending.",
                    scene));
            pending = new PendingCapture(
                new TaskCompletionSource<FrameCaptureResult>(TaskCreationOptions.RunContinuationsAsynchronously),
                scene);
            _pendingCapture = pending;
            if (cancellationToken.CanBeCanceled)
            {
                pending.Registration = cancellationToken.Register(static state =>
                {
                    var pair = ((VrmCharacterView View, PendingCapture Pending))state!;
                    pair.View.CancelPendingCapture(pair.Pending, "Capture cancelled or timed out before a GL frame was rendered.");
                }, (this, pending));
            }
        }

        RequestCaptureRedraw();
        return pending.Completion.Task;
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
        _lastTimestamp = _wallClock.Elapsed.TotalSeconds;
        _hiddenBacklogPending = false;
        _simulation.DiscardBacklog();
        SyncViewportMode();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        StopFallbackTicker();
        FailPendingCapture("view-detached", "View was detached from the visual tree before the GL capture completed.");
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var position = e.GetPosition(this);
        if (_isOrbiting || _isPanning)
        {
            var dx = position.X - _lastOrbitPoint.X;
            var dy = position.Y - _lastOrbitPoint.Y;
            _lastOrbitPoint = position;
            if (CameraInteractionEnabled && (Math.Abs(dx) > 0.001 || Math.Abs(dy) > 0.001))
            {
                var changed = _isPanning
                    ? Camera.Pan(-(float)(dx / Math.Max(1.0, Bounds.Height)) * 0.85f, (float)(dy / Math.Max(1.0, Bounds.Height)) * 0.85f)
                    : Camera.Orbit(-(float)dx * OrbitDegreesPerPixel, -(float)dy * OrbitDegreesPerPixel);
                if (changed)
                {
                    CameraChanged?.Invoke(Camera);
                    RequestRedraw();
                }
            }
            return;
        }

        UpdatePointerGaze(position);
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        if (!_isOrbiting && TrackPointerWithLookAt)
            Controller.ClearLookAt();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var point = e.GetCurrentPoint(this);
        if (point.Properties.IsLeftButtonPressed)
        {
            var hit = HitTestPart(e.GetPosition(this));
            if (hit.Hit)
                PartClicked?.Invoke(hit);
            return;
        }

        if (!CameraInteractionEnabled || (!point.Properties.IsRightButtonPressed && !point.Properties.IsMiddleButtonPressed))
            return;

        if (e.ClickCount >= 2)
        {
            ResetCamera();
            e.Handled = true;
            return;
        }

        _isPanning = point.Properties.IsMiddleButtonPressed;
        _isOrbiting = !_isPanning;
        _lastOrbitPoint = e.GetPosition(this);
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        if (_isOrbiting || _isPanning)
        {
            _isOrbiting = false;
            _isPanning = false;
            e.Pointer.Capture(null);
            e.Handled = true;
        }
        base.OnPointerReleased(e);
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        _isOrbiting = false;
        _isPanning = false;
        base.OnPointerCaptureLost(e);
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (!CameraInteractionEnabled) return;
        var delta = e.Delta.Y;
        if (!double.IsFinite(delta) || Math.Abs(delta) < 1e-4) return;

        var factor = MathF.Pow(0.86f, (float)delta);
        if (ZoomCamera(factor))
            e.Handled = true;
    }

    internal bool ShouldSkipFrame()
    {
        if (IsPaused)
            return true;

        if (PauseWhenHidden && !IsEffectivelyVisible)
        {
            _hiddenBacklogPending = true;
            return true;
        }

        var minInterval = 1.0 / Math.Max(1, _targetFps);
        var now = _wallClock.Elapsed.TotalSeconds;
        if (_targetFps > 0 && _targetFps < 240 && (now - _lastRenderTimestamp) < minInterval * 0.92)
            return true;

        _lastRenderTimestamp = now;
        return false;
    }

    internal void AdvanceSimulationForFrame()
    {
        var now = _wallClock.Elapsed.TotalSeconds;
        if (IsPaused)
        {
            _lastTimestamp = now;
            return;
        }

        if (PauseWhenHidden && !IsEffectivelyVisible)
        {
            _hiddenBacklogPending = true;
            _lastTimestamp = now;
            return;
        }

        if (_hiddenBacklogPending)
        {
            _hiddenBacklogPending = false;
            _simulation.DiscardBacklog();
            _lastTimestamp = now;
            return;
        }

        var elapsed = now - _lastTimestamp;
        _lastTimestamp = now;
        if (elapsed <= 0 || !AutoSimulationStepping)
            return;

        var advance = _simulation.AdvanceAuto((float)elapsed, dt =>
        {
            if (DebugOverlay.EnableTargetMover)
            {
                _targetMoverAngle += dt * 42f * VrmMath.DegToRad;
                var headY = Runtime.Pose.TryGetHumanoidWorldPosition(HumanoidBone.Head, out var hp) ? hp.Y : 1.45f;
                var root = Runtime.Pose.RootPosition;
                var target = new Vector3(
                    root.X + MathF.Sin(_targetMoverAngle) * 1.4f,
                    headY + MathF.Cos(_targetMoverAngle * 0.6f) * 0.45f,
                    root.Z + 1.55f + MathF.Cos(_targetMoverAngle) * 0.55f);
                DebugOverlay.TargetMoverWorldPosition = target;
                Controller.LookAtWorld(target);
            }
            Controller.Step(dt);
        });
        if (advance.Accepted)
        {
            NotifyDriveSkippedElapsed(advance.DroppedSeconds);
            if (DebugOverlay.AnyOverlayVisible)
                Dispatcher.UIThread.Post(() => _debugOverlay.InvalidateVisual());
        }
    }

    private void NotifyDriveSkippedElapsed(float droppedSeconds)
    {
        if (droppedSeconds > 0f)
            Controller.Drive.SkipElapsed(droppedSeconds);
    }

    internal void ReportMaterialDiagnostics(MaterialDiagnosticsReport report)
    {
        if (ReferenceEquals(_lastMaterialReport, report)) return;
        _lastMaterialReport = report;
        _materialDiagnostics = report.ToText();
    }

    internal void ReportGlState(bool available, string diagnostics, GlInterface? gl = null, string? apiVersion = null)
    {
        _glInitAttempted = true;
        _glAvailable = available;
        _diagnostics = diagnostics;
        if (gl is not null)
        {
            _glVersionString = gl.Version ?? string.Empty;
            _glVendor = gl.Vendor ?? string.Empty;
            _glRenderer = gl.Renderer ?? string.Empty;
        }
        if (!string.IsNullOrEmpty(apiVersion))
            _glApiVersion = apiVersion;

        if (!available)
            FailPendingCapture("gl-unavailable", diagnostics);

        Dispatcher.UIThread.Post(() =>
        {
            SyncViewportMode();
            DiagnosticsChanged?.Invoke(RendererDiagnostics);
        });
    }

    internal void ServePendingCapture(GlInterface gl, int framebuffer, int pixelWidth, int pixelHeight)
    {
        PendingCapture? pending;
        lock (_captureGate)
        {
            pending = _pendingCapture;
            _pendingCapture = null;
        }
        if (pending is null) return;
        pending.Registration.Dispose();

        try
        {
            if (!FrameCaptureGl.TryReadRgba(gl, framebuffer, pixelWidth, pixelHeight, out var pixels, out var readError))
            {
                pending.Completion.TrySetResult(FrameCaptureResultFactory.CreateFailure(
                    "gl-readback-failed", readError, pending.FallbackScene));
                return;
            }

            if (!FrameCapture.TryEncodePng(pixels, pixelWidth, pixelHeight, out var png, out var pngError))
            {
                pending.Completion.TrySetResult(FrameCaptureResultFactory.CreateFailure(
                    "encode-failed", pngError, pending.FallbackScene));
                return;
            }

            var pixelSha = Convert.ToHexStringLower(SHA256.HashData(pixels));
            var pngSha = Convert.ToHexStringLower(SHA256.HashData(png));
            var live = new FrameCaptureLiveGlInfo(
                _glApiVersion.StartsWith("OpenGLES", StringComparison.OrdinalIgnoreCase) ? "OpenGLES" : "OpenGL",
                _glApiVersion,
                gl.Version ?? string.Empty,
                gl.Vendor ?? string.Empty,
                gl.Renderer ?? string.Empty,
                _diagnostics,
                true,
                true,
                false,
                false,
                framebuffer);
            var scene = FrameCaptureSceneBuilder.Build(this, live, pixelWidth, pixelHeight);
            pending.Completion.TrySetResult(new FrameCaptureResult
            {
                Success = true,
                VerifiedGlReadback = true,
                Status = "captured",
                Width = pixelWidth,
                Height = pixelHeight,
                PixelSha256 = pixelSha,
                PngSha256 = pngSha,
                IsPlaceholder = IsPlaceholderAvatar,
                Scene = scene,
                PngBytes = png
            });
        }
        catch (Exception ex)
        {
            pending.Completion.TrySetResult(FrameCaptureResultFactory.CreateFailure(
                "capture-exception",
                $"{ex.GetType().Name}: {ex.Message}",
                pending.FallbackScene));
        }
    }

    internal void FailPendingCapture(string status, string error)
    {
        PendingCapture? pending;
        lock (_captureGate)
        {
            pending = _pendingCapture;
            _pendingCapture = null;
        }
        if (pending is null) return;
        pending.Registration.Dispose();
        pending.Completion.TrySetResult(FrameCaptureResultFactory.CreateFailure(status, error, pending.FallbackScene));
    }

    private void CancelPendingCapture(PendingCapture target, string error)
    {
        lock (_captureGate)
        {
            if (!ReferenceEquals(_pendingCapture, target)) return;
            _pendingCapture = null;
        }
        target.Completion.TrySetResult(FrameCaptureResultFactory.CreateFailure("cancelled", error, target.FallbackScene));
    }

    private FrameCaptureResult BuildCaptureFailure(string status, string error) =>
        FrameCaptureResultFactory.CreateFailure(
            status,
            error,
            FrameCaptureSceneBuilder.Build(this, null, GetCurrentPixelWidth(), GetCurrentPixelHeight()));

    private int GetCurrentPixelWidth()
    {
        var scaling = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1.0;
        return Bounds.Width > 1 ? Math.Max(1, (int)(Bounds.Width * scaling)) : 0;
    }

    private int GetCurrentPixelHeight()
    {
        var scaling = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1.0;
        return Bounds.Height > 1 ? Math.Max(1, (int)(Bounds.Height * scaling)) : 0;
    }

    private void RequestCaptureRedraw()
    {
        if (Dispatcher.UIThread.CheckAccess())
            RequestRedraw();
        else
            Dispatcher.UIThread.Post(RequestRedraw);
    }

    private string BackendKind
    {
        get
        {
            if (_force2DFallback || (_glInitAttempted && !_glAvailable))
                return "Skia2D";
            if (_glAvailable)
                return _glApiVersion.StartsWith("OpenGLES", StringComparison.OrdinalIgnoreCase) ? "OpenGLES" : "OpenGL";
            return "Uninitialized";
        }
    }

    private void SetController(CharacterController controller, ViewLoadReport report)
    {
        Controller = controller;
        _loadedAsset = report;
        _lastLoad = report;
        _simulation.DiscardBacklog();
        _lastTimestamp = _wallClock.Elapsed.TotalSeconds;
        _hiddenBacklogPending = false;
        CharacterLoaded?.Invoke(Controller);
        DiagnosticsChanged?.Invoke(RendererDiagnostics);
        RequestRedraw();
    }

    private void RecordLoadFailure(ViewLoadReport failure)
    {
        _lastLoad = failure;
        DiagnosticsChanged?.Invoke(RendererDiagnostics);
        LoadFailed?.Invoke(failure);
    }

    private static ViewLoadReport BuildReportFromController(CharacterController controller)
    {
        var asset = controller.AssetReport;
        var placeholder = asset.UsedPlaceholder || LooksLikePlaceholder(controller.Runtime.Document);
        var source = placeholder
            ? ViewAssetSource.ProceduralPlaceholder
            : asset.ModelPath is not null ? ViewAssetSource.Controller : ViewAssetSource.InMemoryDocument;
        var message = asset.Warnings.Count > 0 ? string.Join("; ", asset.Warnings) : "Loaded controller.";
        return new ViewLoadReport(
            true,
            source,
            asset.ModelPath ?? string.Empty,
            string.Empty,
            string.Empty,
            asset.ModelPath ?? string.Empty,
            asset.ModelSha256 ?? string.Empty,
            placeholder,
            message,
            asset.Warnings);
    }

    private static bool LooksLikePlaceholder(VrmDocument document)
    {
        var title = document.Metadata.Title;
        if (string.IsNullOrEmpty(title)) return false;
        return title.Equals(PlaceholderTitle, StringComparison.OrdinalIgnoreCase)
            || (title.Contains("Procedural", StringComparison.OrdinalIgnoreCase)
                && title.Contains("Placeholder", StringComparison.OrdinalIgnoreCase));
    }

    private static string ComputeFileSha256OrEmpty(string path)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                return string.Empty;
            using var stream = File.OpenRead(path);
            return Convert.ToHexStringLower(SHA256.HashData(stream));
        }
        catch
        {
            return string.Empty;
        }
    }

    private void SyncViewportMode()
    {
        var use2D = IsUsing2DFallback;
        _glViewport.IsVisible = !use2D;
        _fallbackViewport.IsVisible = use2D;

        if (use2D && !IsPaused && AutoSimulationStepping && VisualRoot is not null)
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
            if (_glAvailable && !_force2DFallback && !IsPaused && (AutoSimulationStepping || IsCapturePending))
                _glViewport.RequestNextFrameRendering();
        }
    }

    private void StopFallbackTicker()
    {
        if (_fallbackTimer is not null && _fallbackTimer.IsEnabled)
            _fallbackTimer.Stop();
    }

    private sealed class PendingCapture(TaskCompletionSource<FrameCaptureResult> completion, FrameCaptureSceneInfo fallbackScene)
    {
        public TaskCompletionSource<FrameCaptureResult> Completion { get; } = completion;
        public FrameCaptureSceneInfo FallbackScene { get; } = fallbackScene;
        public CancellationTokenRegistration Registration { get; set; }
    }

    private sealed class GlViewport(VrmCharacterView owner) : OpenGlControlBase
    {
        private GlAvatarRenderer? _renderer;
        private int _consecutiveRenderErrors;

        protected override void OnOpenGlInit(GlInterface gl)
        {
            base.OnOpenGlInit(gl);
            _renderer?.Dispose();
            _renderer = null;
            _consecutiveRenderErrors = 0;

            try
            {
                var ok = GlAvatarRenderer.TryCreate(gl, GlVersion, out _renderer, out var diag);
                owner.ReportGlState(ok, diag, gl, $"{GlVersion.Type} {GlVersion.Major}.{GlVersion.Minor}");
            }
            catch (Exception ex)
            {
                owner.ReportGlState(false, $"OpenGL init exception: {ex.GetType().Name}: {ex.Message}", gl, null);
            }
        }

        protected override void OnOpenGlDeinit(GlInterface gl)
        {
            _renderer?.Dispose();
            _renderer = null;
            owner.FailPendingCapture("gl-unavailable", "OpenGL context deinitialized before the capture completed.");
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
            {
                owner.FailPendingCapture("gl-unavailable", "OpenGL renderer is not active.");
                return;
            }

            var hidden = owner.PauseWhenHidden && !owner.IsEffectivelyVisible;
            var capturePending = owner.IsCapturePending;
            if (!owner.ShouldSkipFrame() || capturePending)
            {
                owner.AdvanceSimulationForFrame();

                var scaling = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1.0;
                var pixelW = (int)Math.Round(Bounds.Width * scaling);
                var pixelH = (int)Math.Round(Bounds.Height * scaling);
                if (pixelW <= 0 || pixelH <= 0)
                {
                    if (capturePending)
                        owner.FailPendingCapture("invalid-viewport", "Viewport has zero size.");
                }
                else
                {
                    try
                    {
                        var activeCam = owner.GetActiveRenderCamera();
                        _renderer.Render(owner.Runtime, activeCam, owner.ShaderStyle, pixelW, pixelH, owner.DebugOverlay, scaling);
                        _consecutiveRenderErrors = 0;
                    }
                    catch (Exception ex)
                    {
                        _consecutiveRenderErrors++;
                        owner.FailPendingCapture("render-failed", $"OpenGL render error: {ex.Message}");
                        if (_consecutiveRenderErrors >= 3)
                            owner.ReportGlState(false, $"OpenGL render error (3x consecutive): {ex.Message}", gl, null);
                        return;
                    }

                    owner.ReportMaterialDiagnostics(_renderer.LastMaterialReport);

                    if (capturePending)
                        owner.ServePendingCapture(gl, fb, pixelW, pixelH);
                }
            }

            // Stop requesting frames while paused or hidden to eliminate idle GPU/CPU spin.
            if (!hidden && !owner.IsPaused && (owner.AutoSimulationStepping || owner.IsCapturePending))
                RequestNextFrameRendering();
        }
    }

    private sealed class Fallback2DViewport(VrmCharacterView owner) : Control
    {
        public override void Render(DrawingContext context)
        {
            base.Render(context);
            owner.AdvanceSimulationForFrame();
            context.Custom(new FallbackDrawOp(new Rect(Bounds.Size), owner.Runtime, owner.GetActiveRenderCamera(), owner.ShaderStyle, owner.DebugOverlay));
        }

        private sealed class FallbackDrawOp(
            Rect bounds,
            AvatarRuntime runtime,
            StageCamera camera,
            ToonShaderStyle style,
            VrmDebugOverlayOptions overlay) : ICustomDrawOperation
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

                if (overlay.ShowFaceCameraPiP && Bounds.Width > 180 && Bounds.Height > 180)
                {
                    var size = (float)Math.Clamp(overlay.FaceCameraSizeDip, 96, (int)Math.Min(Bounds.Width, Bounds.Height) / 2);
                    var rect = new SkiaSharp.SKRect(14f, (float)Bounds.Height - size - 14f, 14f + size, (float)Bounds.Height - 14f);
                    lease.SkCanvas.Save();
                    lease.SkCanvas.ClipRect(rect);
                    lease.SkCanvas.DrawRect(rect, new SkiaSharp.SKPaint { Color = new SkiaSharp.SKColor(18, 24, 38, 220) });
                    lease.SkCanvas.Translate(rect.Left, rect.Top);
                    Fallback2DAvatarPainter.Draw(lease.SkCanvas, runtime, StageCamera.CreateFaceCamera(runtime.Pose), style, size, size);
                    lease.SkCanvas.Restore();
                }
            }
        }
    }
}

using System.Numerics;

namespace FuFuVrm;

/// <summary>
/// Per-foot readout produced by <see cref="LocomotionController"/> for the last simulated frame.
/// </summary>
/// <param name="Grounded">
/// True while the foot is in its stance phase at full gait weight (the controller is actively holding
/// the planted foot target in world space). Verify real contact quality with <paramref name="PlacementErrorMeters"/>.
/// </param>
/// <param name="InSwing">True while the foot is in its swing phase.</param>
/// <param name="SwingProgress">Normalized swing progress in [0, 1]; 0 while the foot is in stance.</param>
/// <param name="BoneChainAvailable">True when the humanoid upper-leg / lower-leg / foot chain resolved to pose nodes.</param>
/// <param name="TargetWorld">Commanded world-space foot joint target after gait blending.</param>
/// <param name="ActualWorld">Actual world-space foot joint position measured from the evaluated pose after IK.</param>
/// <param name="PlacementErrorMeters">Distance between <paramref name="ActualWorld"/> and <paramref name="TargetWorld"/>.</param>
/// <param name="SlipMeters">
/// Measured world-space drift of the grounded foot since the previous frame (0 when not continuously grounded).
/// This is sampled from the real pose, never assumed: an unreachable / externally displaced plant reports a real drift.
/// </param>
public readonly record struct LocomotionFootState(
    bool Grounded,
    bool InSwing,
    float SwingProgress,
    bool BoneChainAvailable,
    Vector3 TargetWorld,
    Vector3 ActualWorld,
    float PlacementErrorMeters,
    float SlipMeters);

/// <summary>
/// Opt-in, asset-free procedural locomotion for humanoid rigs: world-space root translation,
/// damped facing yaw, alternating two-foot gait with swing arcs, world-locked foot plants and
/// analytic two-bone leg IK, plus honest contact / placement-error / slip readouts.
/// </summary>
/// <remarks>
/// <para><b>Usage.</b> The controller is inert until <see cref="SetTarget"/> is called: while disabled,
/// <see cref="StepAndApply"/> returns without reading or writing the pose. Call <see cref="StepAndApply"/>
/// once per frame on the per-frame baseline pose (after rest-pose reset, animation and breathing,
/// before LookAt). It expects the base pose to be rebuilt each frame (as <see cref="AvatarRuntime"/> does):
/// leg bones are solved to absolute world targets, and the pelvis offset is added to the current local translation.</para>
/// <para><b>Yaw convention.</b> <c>yawDegrees</c> is an absolute world facing yaw offset in degrees using the same
/// origin/sign as <see cref="AvatarRuntime.TargetTurnYawDegrees"/>: 0 = the avatar's default forward
/// (facing world +Z, towards the default camera), positive = right-handed rotation about +Y
/// (counter-clockwise seen from above, turning towards +X / the character's left).
/// It is applied as <c>pose.RootYawRadians = Document.DefaultForwardYawRadians + yaw</c>, so VRM 0.x
/// (local forward -Z, default yaw PI) and VRM 1.0 (local forward +Z, default yaw 0) share one world-facing
/// semantic; leg IK only uses evaluated world matrices and never assumes a local +-Z.</para>
/// <para><b>Front/back convention.</b> The supplied world velocity is independent of the facing yaw:
/// a velocity pointing backwards relative to the facing produces back-pedal stepping (feet still plant
/// along the world velocity direction, no automatic turn-around). Hosts that want "face where you walk"
/// should pass <c>atan2(v.X, v.Z)</c> in degrees as the yaw; hosts that want the pet to keep facing the
/// viewer while moving pass the current facing yaw.</para>
/// <para><b>Relationship with regular turning.</b> While <see cref="IsEngaged"/> or <see cref="IsEnabled"/> the
/// controller owns <c>pose.RootPosition.XZ</c> and <c>pose.RootYawRadians</c> and overwrites the yaw that
/// <see cref="AvatarRuntime"/> wrote earlier in its step; <see cref="AvatarRuntime.TargetTurnYawDegrees"/> has no
/// visible effect during that time. The first frames read the current yaw from the pose, so entering locomotion
/// is seamless. For a clean hand-back, mirror the facing into the runtime before/after stopping:
/// <c>runtime.SetTurnYawDegreesImmediate(locomotion.CurrentYawDegrees)</c> then <c>locomotion.Stop()</c>
/// (or keep both in sync every frame by feeding the same yaw into <see cref="SetTarget"/>).</para>
/// <para><b>Inertia API untouched.</b> Nothing here writes <see cref="AvatarRuntime.ExternalVelocity"/> or
/// SpringBones; <see cref="CharacterController.SetMovementVelocity"/> keeps its original hair-drag meaning.
/// Hosts may additionally mirror <see cref="CurrentWorldVelocity"/> into it if aerodynamic trailing is wanted.</para>
/// </remarks>
public sealed class LocomotionController
{
    private const float TwoPi = 2f * MathF.PI;
    private const float MaxSubstepSeconds = 1f / 40f;
    private const float ReachFractionDefault = 0.95f;

    private const float ActivitySpeed = 0.02f;
    private const float ActivityYawErrorRad = 0.5f * VrmMath.DegToRad;
    private const float ActivityTurnRateRad = 0.03f;

    private const float GroundedWeightThreshold = 0.995f;
    private const float SettledSpeedThreshold = 0.06f;
    private const float SettledTurnRateThreshold = 0.15f;
    private const float SettledYawErrorThreshold = 0.04f;

    /// <summary>Upper clamp applied to the horizontal target speed. Values beyond it are clamped, never trusted.</summary>
    public float MaxSpeedMetersPerSecond { get; set; } = 1.8f;

    /// <summary>Upper clamp applied to the facing yaw angular speed in degrees per second.</summary>
    public float MaxTurnRateDegreesPerSecond { get; set; } = 210f;

    /// <summary>Critically damped yaw stiffness (position stiffening); damping is derived as 4x this value.</summary>
    public float TurnResponsiveness { get; set; } = 7.5f;

    /// <summary>Exponential sharpness (1/s) for velocity start/stop smoothing.</summary>
    public float AccelerationSharpness { get; set; } = 9f;

    /// <summary>Exponential sharpness (1/s) for gait blend weight ramp-in / ramp-out.</summary>
    public float GaitBlendSharpness { get; set; } = 12f;

    /// <summary>Fraction of each gait cycle a foot spends planted, clamped to [0.5, 0.8].</summary>
    public float StanceFraction { get; set; } = 0.6f;

    /// <summary>Peak swing-foot lift height in world meters.</summary>
    public float StepLiftHeightMeters { get; set; } = 0.06f;

    /// <summary>Peak cosmetic swing-foot pitch in degrees (around the foot bone local X axis).</summary>
    public float SwingFootPitchDegrees { get; set; } = 10f;

    /// <summary>Maximum fraction of the measured leg length used as IK reach; leaves knee-bend slack.</summary>
    public float LegReachFraction { get; set; } = ReachFractionDefault;

    /// <summary>
    /// Maximum tracking rate (m/s) of the pelvis-crouch envelope in both directions. The envelope anticipates
    /// the stride reach; rate-limiting keeps the pelvis from popping when cadence/speed change quickly, while an
    /// immediate IK-safety floor (see <see cref="PelvisDropReleaseRateMetersPerSecond"/>) still guarantees that
    /// actual foot targets never leave the leg reach sphere.
    /// </summary>
    public float PelvisDropRateMetersPerSecond { get; set; } = 0.45f;

    /// <summary>
    /// Maximum rate (m/s) at which the pelvis drop may decrease. Decreases are rate-limited so the pelvis rises
    /// smoothly instead of popping when a transient reach demand disappears.
    /// </summary>
    public float PelvisDropReleaseRateMetersPerSecond { get; set; } = 0.25f;

    /// <summary>Upper clamp for one <see cref="StepAndApply"/> call in seconds; larger dt is truncated (no teleport).</summary>
    public float MaxStepSeconds { get; set; } = 0.1f;

    // ---- state ----
    private bool _engaged;
    private bool _initialized;
    private bool _gaitLive;
    private bool _gaitLockedOnce;
    private float _weight;
    private float _envelopeDropWorld;
    private float _appliedDropWorld;
    private float _phase;
    private float _cadenceHz;
    private float _excursionHalf;
    private float _currentYawRad;
    private float _targetYawRad;
    private float _yawRateRad;
    private Vector2 _velocityXZ;
    private Vector2 _targetVelocityXZ;
    private Vector3 _lastRootPosition;
    private bool _hasLastRoot;

    private VrmDocument? _rigDocument;
    private bool _hasHips;
    private int _hipsIndex = -1;
    private readonly int[] _upperLegNode = [-1, -1];
    private readonly int[] _lowerLegNode = [-1, -1];
    private readonly int[] _footNode = [-1, -1];
    private readonly bool[] _legAvailable = [false, false];
    private readonly float[] _legLength = [0f, 0f];
    private readonly Vector2[] _restLocalOffset = [default, default];
    private readonly float[] _restAnkleHeight = [0f, 0f];
    private readonly FootRuntime[] _feet = [default, default];

    // per-frame working buffers (reused to keep the simulation loop allocation-free)
    private readonly bool[] _legValidNow = [false, false];
    private readonly bool[] _ikSolved = [false, false];
    private readonly bool[] _swingNow = [false, false];
    private readonly float[] _swingU = [0f, 0f];
    private readonly Vector3[] _hipJointWorld = [default, default];
    private readonly Vector3[] _baseFootWorld = [default, default];
    private readonly Vector3[] _gaitTarget = [default, default];
    private readonly Vector3[] _effectiveTarget = [default, default];

    // telemetry
    private float _travelledDistance;
    private int _completedSteps;
    private float _maxSlip;
    private float _totalSlip;
    private float _maxPlacementError;
    private int _rejectedInputs;
    private LocomotionFootState _leftFootState;
    private LocomotionFootState _rightFootState;
    private string _limitations = string.Empty;

    private struct FootRuntime
    {
        public bool InSwing;
        public bool SettledAtRest;
        public bool CleanPlant;
        public Vector3 PlantWorld;
        public Vector3 SwingStart;
        public float SwingStartPhase;
        public float SwingPhaseSpan;
        public bool WasGrounded;
        public Vector3 PreviousGroundedWorld;
        public Vector3 LastActual;
    }

    // ---- readouts ----

    /// <summary>True after a valid <see cref="SetTarget"/> until <see cref="Stop"/> or <see cref="Reset"/>.</summary>
    public bool IsEngaged => _engaged;

    /// <summary>True while the controller touches the pose (engaged, or still blending a gait out).</summary>
    public bool IsEnabled => _engaged || IsGaitActive;

    /// <summary>True while a gait is running or blending out (leg posing active, feet stepping).</summary>
    public bool IsGaitActive => _weight > 0f || _gaitLive;

    /// <summary>Current gait blend weight in [0, 1]; 1 means the gait fully owns the legs.</summary>
    public float GaitWeight => _weight;

    /// <summary>Current gait cycle phase in [0, 1). Left foot phase = this value, right foot = +0.5.</summary>
    public float GaitPhase => _phase;

    /// <summary>Cadence of the current gait cycle in hertz (0 when no gait is running).</summary>
    public float GaitCadenceHz => _cadenceHz;

    /// <summary>Smoothed horizontal world speed produced by the controller in m/s.</summary>
    public float CurrentSpeedMetersPerSecond => _velocityXZ.Length();

    /// <summary>Smoothed world velocity applied to the root (Y is always 0; movement is horizontal only).</summary>
    public Vector3 CurrentWorldVelocity => new(_velocityXZ.X, 0f, _velocityXZ.Y);

    /// <summary>Current facing yaw offset in degrees (same convention as <see cref="AvatarRuntime.TargetTurnYawDegrees"/>).</summary>
    public float CurrentYawDegrees => _currentYawRad * VrmMath.RadToDeg;

    /// <summary>Target facing yaw offset in degrees, wrapped to (-180, 180].</summary>
    public float TargetYawDegrees => _targetYawRad * VrmMath.RadToDeg;

    /// <summary>Current yaw angular velocity in degrees per second.</summary>
    public float CurrentYawRateDegreesPerSecond => _yawRateRad * VrmMath.RadToDeg;

    /// <summary>Horizontal distance integrated into the root by the controller since construction / last <see cref="Reset"/>.</summary>
    public float TravelledDistanceMeters => _travelledDistance;

    /// <summary>Number of foot plants (stance starts) performed since construction / last <see cref="Reset"/>.</summary>
    public int CompletedSteps => _completedSteps;

    /// <summary>Largest single-frame grounded-foot drift measured so far (world meters).</summary>
    public float MaxFootSlipMeters => _maxSlip;

    /// <summary>Sum of all measured grounded-foot drift since construction / last <see cref="Reset"/> (world meters).</summary>
    public float TotalFootSlipMeters => _totalSlip;

    /// <summary>Largest foot target-vs-actual placement error measured so far (world meters).</summary>
    public float MaxFootPlacementErrorMeters => _maxPlacementError;

    /// <summary>Number of <see cref="SetTarget"/> calls rejected or partially sanitized because of non-finite input.</summary>
    public int RejectedInputCalls => _rejectedInputs;

    /// <summary>Human-readable summary of missing humanoid bones resolved for the current document (empty when complete).</summary>
    public string Limitations => _limitations;

    /// <summary>Left foot readout for the last simulated frame.</summary>
    public LocomotionFootState LeftFoot => _leftFootState;

    /// <summary>Right foot readout for the last simulated frame.</summary>
    public LocomotionFootState RightFoot => _rightFootState;

    /// <summary>True when the current document provides at least one complete upper-leg / lower-leg / foot chain.</summary>
    public bool HasLegRig => _legAvailable[0] || _legAvailable[1];

    // ---- commands ----

    /// <summary>
    /// Opt-in entry point: requests a world-space horizontal velocity and an absolute facing yaw.
    /// Non-finite values are sanitized: a non-finite velocity is replaced by zero, a non-finite yaw keeps the
    /// previous yaw target; a call where both are non-finite is ignored entirely. Either way the call is counted
    /// in <see cref="RejectedInputCalls"/> and the controller state stays finite.
    /// </summary>
    /// <param name="worldVelocity">Desired world-space velocity in m/s; only X/Z are used and the magnitude is clamped.</param>
    /// <param name="yawDegrees">
    /// Desired absolute facing yaw in degrees: 0 = default forward (world +Z), positive = counter-clockwise from above
    /// (same origin and sign as <see cref="AvatarRuntime.TargetTurnYawDegrees"/>).
    /// </param>
    public void SetTarget(Vector3 worldVelocity, float yawDegrees)
    {
        var velocityOk = VrmMath.IsFinite(worldVelocity);
        var yawOk = float.IsFinite(yawDegrees);
        if (!velocityOk && !yawOk)
        {
            _rejectedInputs++;
            return;
        }
        if (!velocityOk || !yawOk) _rejectedInputs++;

        if (velocityOk)
        {
            var v = new Vector2(worldVelocity.X, worldVelocity.Z);
            var maxSpeed = EffectiveMaxSpeed();
            var speed = v.Length();
            if (!float.IsFinite(speed))
            {
                v = Vector2.Zero;
            }
            else if (speed > maxSpeed)
            {
                v *= maxSpeed / speed;
            }
            _targetVelocityXZ = v;
        }
        else
        {
            _targetVelocityXZ = Vector2.Zero;
        }

        if (yawOk) _targetYawRad = WrapAngle(yawDegrees * VrmMath.DegToRad);
        _engaged = true;
    }

    /// <summary>
    /// Requests a smooth stop: velocity target becomes zero and the facing yaw is held where the character is.
    /// Pending swing feet land, then the gait blends out and <see cref="StepAndApply"/> becomes a no-op again.
    /// </summary>
    public void Stop()
    {
        _engaged = false;
        _targetVelocityXZ = Vector2.Zero;
        _targetYawRad = _currentYawRad;
    }

    /// <summary>
    /// Hard reset: immediately releases the pose (no further modifications, no blending), drops the gait state,
    /// foot locks, root/yaw tracking and telemetry counters. It never teleports the avatar back; the world root
    /// stays where it currently is. The next <see cref="SetTarget"/> re-captures the current pose as its baseline.
    /// </summary>
    public void Reset()
    {
        _engaged = false;
        _initialized = false;
        _gaitLive = false;
        _gaitLockedOnce = false;
        _weight = 0f;
        _appliedDropWorld = 0f;
        _envelopeDropWorld = 0f;
        _phase = 0f;
        _cadenceHz = 0f;
        _excursionHalf = 0f;
        _currentYawRad = 0f;
        _targetYawRad = 0f;
        _yawRateRad = 0f;
        _velocityXZ = Vector2.Zero;
        _targetVelocityXZ = Vector2.Zero;
        _lastRootPosition = Vector3.Zero;
        _hasLastRoot = false;
        for (var i = 0; i < 2; i++)
        {
            _feet[i] = default;
            _legValidNow[i] = false;
            _ikSolved[i] = false;
            _swingNow[i] = false;
            _swingU[i] = 0f;
            _gaitTarget[i] = default;
            _effectiveTarget[i] = default;
        }
        _travelledDistance = 0f;
        _completedSteps = 0;
        _maxSlip = 0f;
        _totalSlip = 0f;
        _maxPlacementError = 0f;
        _rejectedInputs = 0;
        _leftFootState = default;
        _rightFootState = default;
    }

    // ---- simulation ----

    /// <summary>
    /// Advances locomotion by <paramref name="deltaSeconds"/> and applies the result to <paramref name="pose"/>.
    /// When the controller is disabled this returns immediately without touching the pose.
    /// Non-finite or non-positive dt is ignored; large dt is truncated to <see cref="MaxStepSeconds"/>.
    /// </summary>
    public void StepAndApply(AvatarPose pose, float deltaSeconds)
    {
        ArgumentNullException.ThrowIfNull(pose);
        if (!float.IsFinite(deltaSeconds) || deltaSeconds <= 0f) return;
        if (!_engaged && _weight <= 0f && !_gaitLive) return;

        RefreshRigBindings(pose);
        if (!_initialized) InitializeFromPose(pose);

        var document = pose.Document;
        var root = pose.RootPosition;
        if (!VrmMath.IsFinite(root))
            root = _hasLastRoot ? _lastRootPosition : Vector3.Zero;
        if (!VrmMath.IsFinite(root))
            root = Vector3.Zero;
        if (!float.IsFinite(pose.RootYawRadians))
            pose.RootYawRadians = document.DefaultForwardYawRadians + _currentYawRad;

        var clampedDt = MathF.Min(deltaSeconds, Sanitize(MaxStepSeconds, 0.1f, 0.005f, 0.5f));
        var substeps = Math.Max(1, (int)MathF.Ceiling(clampedDt / MaxSubstepSeconds));
        var h = clampedDt / substeps;
        var rootXZ = new Vector2(root.X, root.Z);
        var rootY = root.Y;
        for (var s = 0; s < substeps; s++)
            AdvanceState(ref rootXZ, rootY, h);

        root = new Vector3(rootXZ.X, rootY, rootXZ.Y);
        if (!VrmMath.IsFinite(root))
        {
            root = _hasLastRoot ? _lastRootPosition : Vector3.Zero;
            if (!VrmMath.IsFinite(root)) root = Vector3.Zero;
            _velocityXZ = Vector2.Zero;
        }
        pose.RootPosition = root;
        pose.RootYawRadians = document.DefaultForwardYawRadians + (float.IsFinite(_currentYawRad) ? _currentYawRad : 0f);
        _lastRootPosition = root;
        _hasLastRoot = true;

        pose.EvaluateWorldMatrices();
        ApplyGait(pose, root, rootY, clampedDt);

        if (!_engaged && !_gaitLive && _weight <= 0f)
        {
            _initialized = false;
            _velocityXZ = Vector2.Zero;
            _targetVelocityXZ = Vector2.Zero;
            _yawRateRad = 0f;
        }
    }

    private void AdvanceState(ref Vector2 rootXZ, float rootY, float h)
    {
        var maxSpeed = EffectiveMaxSpeed();
        var velocityFactor = VrmMath.ExpDampFactor(Sanitize(AccelerationSharpness, 9f, 0.1f, 80f), h);
        _velocityXZ += (_targetVelocityXZ - _velocityXZ) * velocityFactor;
        ClampMagnitude(ref _velocityXZ, maxSpeed);
        if (_velocityXZ.LengthSquared() < 1e-10f) _velocityXZ = Vector2.Zero;

        // Facing yaw: critically damped second-order response with a hard angular-speed clamp.
        var stiffness = Sanitize(TurnResponsiveness, 7.5f, 0.5f, 30f);
        var maxTurnRate = Sanitize(MaxTurnRateDegreesPerSecond, 210f, 5f, 1440f) * VrmMath.DegToRad;
        var deltaYaw = WrapAngle(_targetYawRad - _currentYawRad);
        var desiredRate = Math.Clamp(deltaYaw * stiffness, -maxTurnRate, maxTurnRate);
        var rateFactor = VrmMath.ExpDampFactor(4f * stiffness, h);
        _yawRateRad += (desiredRate - _yawRateRad) * rateFactor;
        if (MathF.Abs(_yawRateRad) < 1e-5f && MathF.Abs(deltaYaw) < 1e-5f) _yawRateRad = 0f;
        _currentYawRad = WrapAngle(_currentYawRad + _yawRateRad * h);

        var step = _velocityXZ * h;
        rootXZ += step;
        var stepLength = step.Length();
        if (float.IsFinite(stepLength)) _travelledDistance += stepLength;

        var speed = _velocityXZ.Length();
        var targetSpeed = _targetVelocityXZ.Length();
        var yawError = MathF.Abs(WrapAngle(_targetYawRad - _currentYawRad));
        var turnRate = MathF.Abs(_yawRateRad);

        if (!_legAvailable[0] && !_legAvailable[1])
        {
            // Root/yaw motion only: missing leg rig degrades to translation without stepping.
            _weight = 0f;
            _gaitLive = false;
            return;
        }

        var activity = _engaged &&
            (targetSpeed > ActivitySpeed || speed > ActivitySpeed || yawError > ActivityYawErrorRad || turnRate > ActivityTurnRateRad);
        var bothSettled = true;
        for (var i = 0; i < 2; i++)
        {
            if (!_legAvailable[i] || _feet[i].SettledAtRest) continue;
            bothSettled = false;
            break;
        }
        var settling = _gaitLive && !bothSettled && _weight > 0.001f;
        var want = activity || settling;

        if (want && !_gaitLive) StartGait();
        if (!_gaitLive) return;

        // Full contact weight is only reached once every foot stands on a plant produced by a real swing step
        // (and, on the first lock-in after gait start, once the velocity ramp has settled). Until then the
        // stance plants keep chasing the reach band instead of locking at a stale position.
        var allClean = true;
        for (var i = 0; i < 2; i++)
        {
            if (!_legAvailable[i] || _feet[i].CleanPlant) continue;
            allClean = false;
            break;
        }
        var trackingSettled = (_targetVelocityXZ - _velocityXZ).LengthSquared() <= 4e-4f;
        var canLock = allClean && (_gaitLockedOnce || trackingSettled);

        var blendFactor = VrmMath.ExpDampFactor(Sanitize(GaitBlendSharpness, 12f, 0.5f, 60f), h);
        var targetWeight = want ? 1f : 0f;
        _weight += (targetWeight - _weight) * blendFactor;
        if (!float.IsFinite(_weight)) _weight = targetWeight;
        if (want && !canLock && _weight > 0.98f) _weight = 0.98f;
        if (want && canLock && _weight >= GroundedWeightThreshold)
        {
            _weight = 1f;
            _gaitLockedOnce = true;
        }
        if (!want && _weight <= 0.005f)
        {
            _weight = 0f;
            _gaitLive = false;
            ResetGaitFeet();
        }
        else if (want)
        {
            AdvanceGaitPhase(h, speed, turnRate, yawError, rootXZ, rootY, activity);
        }
    }

    private void StartGait()
    {
        _gaitLive = true;
        _gaitLockedOnce = false;
        _appliedDropWorld = 0f;
        _envelopeDropWorld = 0f;
        var stance = EffectiveStanceFraction();
        // Start mid-stance: the left foot is half-way through its stance (it can drift at most one half-stride
        // from where it stands now before lifting), while the right foot (phase + 0.5) starts a shortened first
        // swing from its current ground position. Both feet are therefore reachable from the very first frame.
        _phase = 0.5f * stance;
        _cadenceHz = 0f;
        _excursionHalf = 0f;
        for (var i = 0; i < 2; i++)
        {
            _feet[i] = default;
            if (!_legAvailable[i]) continue;
            var p = VrmMath.IsFinite(_baseFootWorld[i]) ? _baseFootWorld[i] : _lastRootPosition;
            var footPhase = Frac(_phase + (i == 0 ? 0f : 0.5f));
            var startsInSwing = footPhase >= stance;
            _feet[i] = new FootRuntime
            {
                InSwing = startsInSwing,
                SettledAtRest = !startsInSwing,
                CleanPlant = !startsInSwing,
                PlantWorld = p,
                SwingStart = p,
                SwingStartPhase = startsInSwing ? footPhase : stance,
                SwingPhaseSpan = startsInSwing ? 1f - footPhase : 1f - stance,
                WasGrounded = false,
                PreviousGroundedWorld = p,
                LastActual = p
            };
        }
    }

    private void ResetGaitFeet()
    {
        for (var i = 0; i < 2; i++) _feet[i] = default;
        _gaitLockedOnce = false;
        _appliedDropWorld = 0f;
        _envelopeDropWorld = 0f;
        _phase = 0f;
        _cadenceHz = 0f;
        _excursionHalf = 0f;
    }

    private void AdvanceGaitPhase(float h, float speed, float turnRate, float yawError, Vector2 rootXZ, float rootY, bool activity)
    {
        var stance = EffectiveStanceFraction();

        var legLength = 0f;
        for (var i = 0; i < 2; i++)
            if (_legAvailable[i] && _legLength[i] > legLength) legLength = _legLength[i];
        if (legLength < 0.05f) legLength = 0.72f;

        var stepLength = Math.Clamp(0.30f + 0.14f * speed, 0.30f, 0.70f);
        var cadence = speed > 0.02f ? speed / (2f * stepLength) : 0f;
        cadence = MathF.Max(cadence, turnRate / 0.8f);

        // Reach-limited cadence: if the pelvis cannot drop enough for the stride, step faster instead.
        var reachFraction = EffectiveReachFraction();
        var dropCap = 0.30f * legLength;
        var verticalAtCap = MathF.Max(0.02f, legLength - dropCap);
        var inner = reachFraction * reachFraction * legLength * legLength - verticalAtCap * verticalAtCap;
        var maxExcursion = inner > 0f ? MathF.Sqrt(inner) * 0.9f : 0.05f;
        if (speed > 0.02f && maxExcursion > 1e-3f)
            cadence = MathF.Max(cadence, speed * stance / (2f * maxExcursion));

        var floor = activity ? 0.7f : 1.2f;
        if (cadence < floor) cadence = floor;
        cadence = Math.Clamp(cadence, 0.2f, 2.4f);

        _cadenceHz = cadence;
        _excursionHalf = speed * stance / (2f * cadence);
        _phase = Frac(_phase + cadence * h);

        for (var i = 0; i < 2; i++)
        {
            if (!_legAvailable[i]) continue;
            var foot = _feet[i];
            var footPhase = Frac(_phase + (i == 0 ? 0f : 0.5f));
            var swingNow = footPhase >= stance;
            if (swingNow && !foot.InSwing)
            {
                foot.InSwing = true;
                foot.SwingStart = VrmMath.IsFinite(foot.LastActual) ? foot.LastActual : foot.PlantWorld;
                foot.SwingStartPhase = stance;
                foot.SwingPhaseSpan = 1f - stance;
                foot.SettledAtRest = false;
            }
            else if (!swingNow && foot.InSwing)
            {
                foot.InSwing = false;
                foot.CleanPlant = true;
                foot.PlantWorld = ComputeLanding(i, 0f, rootXZ, rootY);
                _completedSteps++;
                foot.SettledAtRest = speed < SettledSpeedThreshold && turnRate < SettledTurnRateThreshold && yawError < SettledYawErrorThreshold;
            }
            _feet[i] = foot;
        }
    }

    private Vector3 ComputeLanding(int side, float remainingSeconds, Vector2 rootXZ, float rootY)
    {
        var yawAtLanding = _currentYawRad + _yawRateRad * remainingSeconds;
        var forward = ForwardOf(yawAtLanding);
        var left = LeftOf(yawAtLanding);
        var local = _restLocalOffset[side];
        var rootAtLanding = rootXZ + _velocityXZ * remainingSeconds;
        var speed = _velocityXZ.Length();
        var moveDir = speed > 1e-3f ? _velocityXZ / speed : Vector2.Zero;
        var pos = rootAtLanding + left * local.X + forward * local.Y + moveDir * _excursionHalf;
        var landing = new Vector3(pos.X, rootY + _restAnkleHeight[side], pos.Y);
        return VrmMath.IsFinite(landing) ? landing : _baseFootWorld[side];
    }

    private void ClampPlantToBand(ref Vector3 plantWorld, Vector2 rootXZ, float speed, float band)
    {
        if (speed <= 1e-3f || band <= 0f) return;
        var moveDir = _velocityXZ / speed;
        var along = (plantWorld.X - rootXZ.X) * moveDir.X + (plantWorld.Z - rootXZ.Y) * moveDir.Y;
        var clamped = Math.Clamp(along, -band, band);
        if (MathF.Abs(clamped - along) < 1e-5f) return;
        var delta = clamped - along;
        var moved = new Vector3(plantWorld.X + moveDir.X * delta, plantWorld.Y, plantWorld.Z + moveDir.Y * delta);
        if (VrmMath.IsFinite(moved)) plantWorld = moved;
    }

    private void ApplyGait(AvatarPose pose, Vector3 root, float rootY, float dtSeconds)
    {
        var rootXZ = new Vector2(root.X, root.Z);
        var weight = _weight;
        var stance = EffectiveStanceFraction();
        var forward = ForwardOf(_currentYawRad);
        var left = LeftOf(_currentYawRad);
        var forwardV = new Vector3(forward.X, 0f, forward.Y);
        var leftV = new Vector3(left.X, 0f, left.Y);

        // 1) Measure the untouched baseline feet / legs (root & yaw already committed).
        var anyLegValid = false;
        for (var i = 0; i < 2; i++)
        {
            _legValidNow[i] = false;
            _ikSolved[i] = false;
            _swingNow[i] = false;
            _swingU[i] = 0f;
            if (!_legAvailable[i]) continue;
            var hip = pose.GetNodeWorldPosition(_upperLegNode[i]);
            var knee = pose.GetNodeWorldPosition(_lowerLegNode[i]);
            var foot = pose.GetNodeWorldPosition(_footNode[i]);
            if (!VrmMath.IsFinite(hip) || !VrmMath.IsFinite(knee) || !VrmMath.IsFinite(foot)) continue;
            var upperLength = Vector3.Distance(hip, knee);
            var lowerLength = Vector3.Distance(knee, foot);
            if (!float.IsFinite(upperLength) || !float.IsFinite(lowerLength) || upperLength < 1e-4f || lowerLength < 1e-4f) continue;
            _legLength[i] = upperLength + lowerLength;
            _hipJointWorld[i] = hip;
            _baseFootWorld[i] = foot;
            _gaitTarget[i] = foot;
            _effectiveTarget[i] = foot;
            _legValidNow[i] = true;
            anyLegValid = true;
        }

        if (weight <= 0.001f || !anyLegValid)
        {
            _appliedDropWorld = 0f;
            _envelopeDropWorld = 0f;
            _leftFootState = MakeInactiveFoot(0);
            _rightFootState = MakeInactiveFoot(1);
            _feet[0].WasGrounded = false;
            _feet[1].WasGrounded = false;
            return;
        }

        var speed = _velocityXZ.Length();
        var lift = Sanitize(StepLiftHeightMeters, 0.06f, 0f, 0.3f);

        // 2) World-space gait targets: planted targets stay locked, swing targets follow an arc to the predicted landing.
        for (var i = 0; i < 2; i++)
        {
            if (!_legValidNow[i]) continue;
            var foot = _feet[i];
            if (foot.InSwing)
            {
                var footPhase = Frac(_phase + (i == 0 ? 0f : 0.5f));
                var span = foot.SwingPhaseSpan > 1e-3f ? foot.SwingPhaseSpan : 1f - stance;
                var u = Math.Clamp((footPhase - foot.SwingStartPhase) / span, 0f, 1f);
                var remaining = (1f - u) * (span / MathF.Max(_cadenceHz, 0.05f));
                var landing = ComputeLanding(i, remaining, rootXZ, rootY);
                var ease = u * u * (3f - 2f * u);
                var p = Vector3.Lerp(foot.SwingStart, landing, ease);
                p.Y += lift * MathF.Sin(MathF.PI * u);
                _gaitTarget[i] = VrmMath.IsFinite(p) ? p : _baseFootWorld[i];
                _swingNow[i] = true;
                _swingU[i] = u;
            }
            else
            {
                // While the gait blends in/out (or still stands on a startup plant) the plant chases the base foot
                // and is kept inside the reachable stride band, so a partially weighted gait neither skids nor locks
                // at a stale position. Full-weight plants (CleanPlant) are frozen world-space locks.
                if (weight < GroundedWeightThreshold || !foot.CleanPlant)
                {
                    if (weight < GroundedWeightThreshold)
                        foot.PlantWorld = Vector3.Lerp(foot.PlantWorld, _baseFootWorld[i], 1f - weight);
                    ClampPlantToBand(ref foot.PlantWorld, rootXZ, speed, _excursionHalf + 0.03f);
                }
                _gaitTarget[i] = VrmMath.IsFinite(foot.PlantWorld) ? foot.PlantWorld : _baseFootWorld[i];
                _swingNow[i] = false;
                _swingU[i] = 0f;
            }
            _feet[i] = foot;

            // Weighted blend toward the gait target (used both for reach sizing and the final foot target).
            var blended = weight >= 1f
                ? _gaitTarget[i]
                : Vector3.Lerp(_baseFootWorld[i], _gaitTarget[i], weight);
            _effectiveTarget[i] = VrmMath.IsFinite(blended) ? blended : _baseFootWorld[i];
        }

        // 3) Pelvis drop / sway needed to keep every foot target inside the leg reach sphere.
        var reachFraction = EffectiveReachFraction();
        var maxDrop = 0f;
        var maxSafetyDrop = 0f;
        for (var i = 0; i < 2; i++)
        {
            if (!_legValidNow[i]) continue;
            var legLength = _legLength[i];
            var reach = reachFraction * legLength;
            var hip = _hipJointWorld[i];
            var groundY = rootY + _restAnkleHeight[i];
            var vertical = hip.Y - groundY;
            if (!float.IsFinite(vertical) || vertical < 1e-3f) vertical = legLength;
            var dx = _gaitTarget[i].X - hip.X;
            var dz = _gaitTarget[i].Z - hip.Z;
            var horizontalNow = MathF.Sqrt(dx * dx + dz * dz);
            var horizontalMax = MathF.Max(horizontalNow, MathF.Sqrt(_excursionHalf * _excursionHalf + 0.0004f)) + 0.01f;
            var inner = reach * reach - horizontalMax * horizontalMax;
            var dropNeed = inner > 0f ? vertical - MathF.Sqrt(inner) : vertical;
            if (!float.IsFinite(dropNeed)) dropNeed = 0f;
            dropNeed = Math.Clamp(dropNeed, 0f, 0.32f * legLength);
            if (dropNeed > maxDrop) maxDrop = dropNeed;

            // Hard IK safety: even a partially blended target must stay inside the solver reach sphere, otherwise
            // the straight-leg rest pose at low blend weight would report a clamp shortfall of a few millimetres.
            var ex = _effectiveTarget[i].X - hip.X;
            var ez = _effectiveTarget[i].Z - hip.Z;
            var horizBlend = MathF.Sqrt(ex * ex + ez * ez);
            var targetDy = hip.Y - _effectiveTarget[i].Y;
            var safetyReach = MathF.Max(0.05f, legLength - 0.0055f);
            var safetyInner = safetyReach * safetyReach - horizBlend * horizBlend;
            var safetyDrop = safetyInner > 0f ? targetDy - MathF.Sqrt(safetyInner) : targetDy;
            if (!float.IsFinite(safetyDrop)) safetyDrop = 0f;
            safetyDrop = Math.Clamp(safetyDrop, 0f, 0.32f * legLength);
            if (safetyDrop > maxSafetyDrop) maxSafetyDrop = safetyDrop;
        }

        var activityScale = Math.Clamp(MathF.Max(speed / 0.9f, MathF.Abs(_yawRateRad) / 1.2f), 0f, 1f);
        var bobAmplitude = 0.012f * activityScale;
        var bobExtra = bobAmplitude * (0.5f + 0.5f * MathF.Cos(2f * TwoPi * (_phase - 0.05f)));

        // Pelvis drop: the crouch envelope is rate-limited in both directions so the pelvis never pops when the
        // cadence or speed changes quickly; the IK-safety floor is applied immediately so every actual foot target
        // stays inside the leg reach sphere (zero IK shortfall); final decreases are released at a bounded rate.
        var envelopeTarget = (maxDrop + bobExtra) * weight;
        if (!float.IsFinite(envelopeTarget)) envelopeTarget = 0f;
        var envelopeRate = Sanitize(PelvisDropRateMetersPerSecond, 0.45f, 0.02f, 5f) * dtSeconds;
        if (envelopeTarget > _envelopeDropWorld)
            _envelopeDropWorld = MathF.Min(envelopeTarget, _envelopeDropWorld + envelopeRate);
        else
            _envelopeDropWorld = MathF.Max(envelopeTarget, _envelopeDropWorld - envelopeRate);
        if (MathF.Abs(envelopeTarget - _envelopeDropWorld) < 0.0005f) _envelopeDropWorld = envelopeTarget;

        var targetDropWorld = MathF.Max(_envelopeDropWorld, maxSafetyDrop + 0.0002f);
        if (!float.IsFinite(targetDropWorld)) targetDropWorld = 0f;
        if (targetDropWorld >= _appliedDropWorld)
        {
            _appliedDropWorld = targetDropWorld;
        }
        else
        {
            var releaseRate = Sanitize(PelvisDropReleaseRateMetersPerSecond, 0.25f, 0.02f, 5f);
            _appliedDropWorld = MathF.Max(targetDropWorld, _appliedDropWorld - releaseRate * dtSeconds);
            if (_appliedDropWorld - targetDropWorld < 0.0005f) _appliedDropWorld = targetDropWorld;
        }
        var dropWorld = _appliedDropWorld;
        var swayWorld = 0.012f * MathF.Sin(TwoPi * (_phase - 0.05f)) * weight;

        if (_hasHips && (dropWorld > 1e-6f || MathF.Abs(swayWorld) > 1e-6f))
        {
            var delta = new Vector3(leftV.X * swayWorld, -dropWorld, leftV.Z * swayWorld);
            var local = WorldDeltaToLocal(pose, _hipsIndex, delta);
            if (VrmMath.IsFinite(local))
            {
                pose.LocalTranslations[_hipsIndex] += local;
                pose.EvaluateWorldMatrices();
            }
        }

        // 4) Blend toward the gait targets, solve both leg chains, add cosmetic swing foot pitch.
        var pitchRad = Sanitize(SwingFootPitchDegrees, 10f, -45f, 45f) * VrmMath.DegToRad;
        for (var i = 0; i < 2; i++)
        {
            if (!_legValidNow[i]) continue;
            var hip = pose.GetNodeWorldPosition(_upperLegNode[i]);
            if (!VrmMath.IsFinite(hip)) hip = _hipJointWorld[i];
            var target = _effectiveTarget[i];

            var pole = hip + forwardV + leftV * (i == 0 ? 0.08f : -0.08f);
            var side = i == 0 ? ArmSide.Left : ArmSide.Right;
            _ikSolved[i] = TwoBoneIkSolver.SolveChain(
                pose, _upperLegNode[i], _lowerLegNode[i], _footNode[i], target, 1f, side, pole);

            if (_swingNow[i] && weight > 0.01f && MathF.Abs(pitchRad) > 1e-5f)
            {
                var forwardSign = pose.Document.Metadata.SpecVersion == VrmSpecVersion.Vrm0 ? -1f : 1f;
                var pitch = pitchRad * weight * MathF.Sin(MathF.PI * _swingU[i]) * forwardSign;
                if (MathF.Abs(pitch) > 1e-4f)
                {
                    pose.LocalRotations[_footNode[i]] = VrmMath.SafeNormalize(
                        pose.LocalRotations[_footNode[i]] * Quaternion.CreateFromAxisAngle(Vector3.UnitX, pitch));
                }
            }
        }
        pose.EvaluateWorldMatrices();

        // 5) Measure what actually happened in the evaluated pose (slip is sampled, never assumed).
        for (var i = 0; i < 2; i++)
        {
            if (!_legValidNow[i])
            {
                var inactive = MakeInactiveFoot(i);
                if (i == 0) _leftFootState = inactive;
                else _rightFootState = inactive;
                continue;
            }

            var actual = pose.GetNodeWorldPosition(_footNode[i]);
            if (!VrmMath.IsFinite(actual)) actual = _baseFootWorld[i];
            var error = Vector3.Distance(actual, _effectiveTarget[i]);
            if (!float.IsFinite(error)) error = 0f;

            var foot = _feet[i];
            var grounded = !foot.InSwing && weight >= GroundedWeightThreshold && _ikSolved[i];
            var slip = 0f;
            if (grounded)
            {
                if (foot.WasGrounded && VrmMath.IsFinite(foot.PreviousGroundedWorld))
                {
                    slip = Vector3.Distance(actual, foot.PreviousGroundedWorld);
                    if (!float.IsFinite(slip)) slip = 0f;
                }
                foot.PreviousGroundedWorld = actual;
                if (slip > _maxSlip) _maxSlip = slip;
                _totalSlip += slip;
            }
            foot.WasGrounded = grounded;
            foot.LastActual = actual;
            _feet[i] = foot;
            if (error > _maxPlacementError) _maxPlacementError = error;

            var state = new LocomotionFootState(
                grounded, _swingNow[i], _swingU[i], true, _effectiveTarget[i], actual, error, slip);
            if (i == 0) _leftFootState = state;
            else _rightFootState = state;
        }
    }

    // ---- rig binding ----

    private void RefreshRigBindings(AvatarPose pose)
    {
        var document = pose.Document;
        if (ReferenceEquals(_rigDocument, document)) return;
        _rigDocument = document;

        // Document changed: all pose-derived state is stale; keep the targets, restart from the new baseline.
        _initialized = false;
        _gaitLive = false;
        _gaitLockedOnce = false;
        _weight = 0f;
        _appliedDropWorld = 0f;
        _envelopeDropWorld = 0f;
        _phase = 0f;
        _cadenceHz = 0f;
        _excursionHalf = 0f;
        _yawRateRad = 0f;
        _velocityXZ = Vector2.Zero;
        for (var i = 0; i < 2; i++)
        {
            _feet[i] = default;
            _legAvailable[i] = false;
            _legLength[i] = 0f;
            _upperLegNode[i] = -1;
            _lowerLegNode[i] = -1;
            _footNode[i] = -1;
            _legValidNow[i] = false;
            _ikSolved[i] = false;
            _swingNow[i] = false;
            _swingU[i] = 0f;
            _gaitTarget[i] = default;
            _effectiveTarget[i] = default;
        }
        _leftFootState = default;
        _rightFootState = default;

        var nodeCount = document.Nodes.Count;
        _hasHips = document.TryGetHumanoidNode(HumanoidBone.Hips, out var hips) && (uint)hips < (uint)nodeCount;
        _hipsIndex = _hasHips ? hips : -1;

        var missing = new List<string>(8);
        if (!_hasHips) missing.Add(nameof(HumanoidBone.Hips));
        for (var i = 0; i < 2; i++)
        {
            var upperBone = i == 0 ? HumanoidBone.LeftUpperLeg : HumanoidBone.RightUpperLeg;
            var lowerBone = i == 0 ? HumanoidBone.LeftLowerLeg : HumanoidBone.RightLowerLeg;
            var footBone = i == 0 ? HumanoidBone.LeftFoot : HumanoidBone.RightFoot;

            var hasUpper = document.TryGetHumanoidNode(upperBone, out var upper) && (uint)upper < (uint)nodeCount;
            var hasLower = document.TryGetHumanoidNode(lowerBone, out var lower) && (uint)lower < (uint)nodeCount;
            var hasFoot = document.TryGetHumanoidNode(footBone, out var foot) && (uint)foot < (uint)nodeCount;

            _upperLegNode[i] = hasUpper ? upper : -1;
            _lowerLegNode[i] = hasLower ? lower : -1;
            _footNode[i] = hasFoot ? foot : -1;
            _legAvailable[i] = hasUpper && hasLower && hasFoot;

            if (!hasUpper) missing.Add(upperBone.ToString());
            if (!hasLower) missing.Add(lowerBone.ToString());
            if (!hasFoot) missing.Add(footBone.ToString());
        }

        _limitations = missing.Count == 0
            ? string.Empty
            : "Missing or unresolved humanoid bones: " + string.Join(", ", missing) +
              ". Affected leg chains fall back to root-only motion (no stepping, no contact lock).";
    }

    private void InitializeFromPose(AvatarPose pose)
    {
        var document = pose.Document;
        var rawYaw = pose.RootYawRadians - document.DefaultForwardYawRadians;
        _currentYawRad = float.IsFinite(rawYaw) ? WrapAngle(rawYaw) : 0f;
        _yawRateRad = 0f;
        _velocityXZ = Vector2.Zero;
        _phase = 0f;
        _cadenceHz = 0f;
        _excursionHalf = 0f;
        _weight = 0f;
        _appliedDropWorld = 0f;
        _envelopeDropWorld = 0f;
        _gaitLive = false;
        _gaitLockedOnce = false;

        var root = pose.RootPosition;
        if (!VrmMath.IsFinite(root)) root = _hasLastRoot ? _lastRootPosition : Vector3.Zero;
        if (!VrmMath.IsFinite(root)) root = Vector3.Zero;
        _lastRootPosition = root;
        _hasLastRoot = true;

        pose.RootPosition = root;
        pose.RootYawRadians = document.DefaultForwardYawRadians + _currentYawRad;
        pose.EvaluateWorldMatrices();

        var forward = ForwardOf(_currentYawRad);
        var left = LeftOf(_currentYawRad);

        for (var i = 0; i < 2; i++)
        {
            _feet[i] = default;
            _legLength[i] = 0f;
            if (!_legAvailable[i]) continue;

            var upper = pose.GetNodeWorldPosition(_upperLegNode[i]);
            var knee = pose.GetNodeWorldPosition(_lowerLegNode[i]);
            var foot = pose.GetNodeWorldPosition(_footNode[i]);
            if (!VrmMath.IsFinite(upper) || !VrmMath.IsFinite(knee) || !VrmMath.IsFinite(foot))
            {
                _legAvailable[i] = false;
                _limitations = AppendLimitation(_limitations, i == 0 ? "Left leg" : "Right leg");
                continue;
            }
            var upperLength = Vector3.Distance(upper, knee);
            var lowerLength = Vector3.Distance(knee, foot);
            if (!float.IsFinite(upperLength) || !float.IsFinite(lowerLength) || upperLength < 1e-4f || lowerLength < 1e-4f)
            {
                _legAvailable[i] = false;
                _limitations = AppendLimitation(_limitations, i == 0 ? "Left leg" : "Right leg");
                continue;
            }

            _legLength[i] = upperLength + lowerLength;
            var rel = foot - root;
            var relXZ = new Vector2(rel.X, rel.Z);
            _restLocalOffset[i] = new Vector2(Vector2.Dot(relXZ, left), Vector2.Dot(relXZ, forward));
            _restAnkleHeight[i] = foot.Y - root.Y;
            _baseFootWorld[i] = foot;
            _gaitTarget[i] = foot;
            _effectiveTarget[i] = foot;
            _feet[i] = new FootRuntime
            {
                InSwing = false,
                SettledAtRest = true,
                PlantWorld = foot,
                SwingStart = foot,
                WasGrounded = false,
                PreviousGroundedWorld = foot,
                LastActual = foot
            };
        }

        _leftFootState = MakeInactiveFoot(0);
        _rightFootState = MakeInactiveFoot(1);
        _initialized = true;
    }

    private static string AppendLimitation(string current, string addition)
    {
        if (current.Length == 0)
            return "Unusable leg chain (degenerate or non-finite rest pose): " + addition + ".";
        return current + " Unusable leg chain (degenerate or non-finite rest pose): " + addition + ".";
    }

    private LocomotionFootState MakeInactiveFoot(int side)
    {
        var available = _legAvailable[side] && VrmMath.IsFinite(_baseFootWorld[side]);
        var p = available ? _baseFootWorld[side] : Vector3.Zero;
        return new LocomotionFootState(false, false, 0f, available, p, p, 0f, 0f);
    }

    private static Vector3 WorldDeltaToLocal(AvatarPose pose, int nodeIndex, Vector3 worldDelta)
    {
        var document = pose.Document;
        var parent = nodeIndex >= 0 && nodeIndex < document.Nodes.Count ? document.Nodes[nodeIndex].ParentIndex : -1;
        var parentWorld = parent >= 0 && parent < pose.WorldMatrices.Length
            ? pose.WorldMatrices[parent]
            : pose.RootTransform;
        if (Matrix4x4.Invert(parentWorld, out var inverse))
        {
            var local = Vector3.TransformNormal(worldDelta, inverse);
            if (VrmMath.IsFinite(local)) return local;
        }
        var scale = pose.RootScale;
        if (!float.IsFinite(scale) || MathF.Abs(scale) < 1e-4f) scale = 1f;
        return worldDelta / scale;
    }

    // ---- math helpers ----

    private static Vector2 ForwardOf(float yawRad) =>
        float.IsFinite(yawRad) ? new Vector2(MathF.Sin(yawRad), MathF.Cos(yawRad)) : new Vector2(0f, 1f);

    private static Vector2 LeftOf(float yawRad) =>
        float.IsFinite(yawRad) ? new Vector2(MathF.Cos(yawRad), -MathF.Sin(yawRad)) : new Vector2(1f, 0f);

    private static float WrapAngle(float radians)
    {
        if (!float.IsFinite(radians)) return 0f;
        radians = MathF.IEEERemainder(radians, TwoPi);
        if (radians <= -MathF.PI) radians += TwoPi;
        if (radians > MathF.PI) radians -= TwoPi;
        return radians;
    }

    private static float Frac(float value)
    {
        if (!float.IsFinite(value)) return 0f;
        var f = value - MathF.Floor(value);
        if (f < 0f) return 0f;
        return f >= 1f ? 0f : f;
    }

    private static void ClampMagnitude(ref Vector2 value, float max)
    {
        var lengthSquared = value.LengthSquared();
        if (!float.IsFinite(lengthSquared))
        {
            value = Vector2.Zero;
            return;
        }
        if (lengthSquared <= max * max) return;
        var length = MathF.Sqrt(lengthSquared);
        value = length > 1e-9f ? value * (max / length) : Vector2.Zero;
    }

    private static float Sanitize(float value, float fallback, float min, float max) =>
        float.IsFinite(value) ? Math.Clamp(value, min, max) : fallback;

    private float EffectiveMaxSpeed() => Sanitize(MaxSpeedMetersPerSecond, 1.8f, 0.05f, 8f);

    private float EffectiveStanceFraction() => Sanitize(StanceFraction, 0.6f, 0.5f, 0.8f);

    private float EffectiveReachFraction() => Sanitize(LegReachFraction, ReachFractionDefault, 0.8f, 0.995f);
}

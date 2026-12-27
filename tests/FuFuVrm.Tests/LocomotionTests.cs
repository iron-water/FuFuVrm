using System.Numerics;
using FuFuVrm;

/// <summary>
/// Offline regression suite for <see cref="LocomotionController"/>: opt-in start/stop, forward/backward
/// world travel, facing turns, alternating two-foot contact with world-locked plants, honest slip /
/// placement-error measurement (including a negative control that proves the metric is not hard-coded zero),
/// missing-bone degradation, and invalid-input protection.
/// </summary>
internal static class LocomotionTests
{
    private const float Dt = 1f / 60f;

    private sealed class Sim
    {
        public readonly VrmDocument Doc;
        public readonly AvatarPose Pose;
        public readonly LocomotionController Loco = new();

        public Sim(VrmDocument? document = null)
        {
            Doc = document ?? ProceduralAvatarBuilder.CreateCyberIdolTestAvatar();
            Pose = new AvatarPose(Doc);
        }

        public Vector3 Root => Pose.RootPosition;

        /// <summary>Mirrors AvatarRuntime.Step ordering: rest pose baseline, locomotion (after breathing), evaluate.</summary>
        public void Frame(float dt = Dt)
        {
            Pose.ResetToRestPose();
            Loco.StepAndApply(Pose, dt);
            Pose.EvaluateWorldMatrices();
        }

        public bool TryFoot(HumanoidBone bone, out Vector3 world)
        {
            if (Doc.TryGetHumanoidNode(bone, out var idx) && idx >= 0 && idx < Pose.WorldMatrices.Length)
            {
                world = Pose.GetNodeWorldPosition(idx);
                return true;
            }
            world = Vector3.Zero;
            return false;
        }

        public Vector3 Foot(HumanoidBone bone) => TryFoot(bone, out var p) ? p : Vector3.Zero;
    }

    /// <summary>
    /// Independent per-foot audit computed from the real posed foot bone, not from controller claims.
    /// Cross-checks the controller readout against the pose and catches fake zero slip.
    /// </summary>
    private sealed class FootAudit(string label, float restFootY)
    {
        public int Grounded;
        public int Swing;
        public bool SawGrounded;
        public bool SawSwing;
        public float MaxSlipMeasured;
        public float MaxSlipMismatch;
        public float MaxGroundedYDrift;
        public float MaxSwingLift;
        public float SpanMaxSpread;
        public float SpanMaxHorizontalSlip;
        public float SpanMaxRootTravel;

        private Vector3 _prevActual;
        private bool _prevGrounded;
        private bool _hasPrev;
        private Vector3 _spanFootStart;
        private Vector3 _spanRootStart;
        private readonly List<float> _spanPeaks = [];
        private float _spanPeak;
        private int _spanFrames;
        private bool _inSpan;

        public void Observe(in LocomotionFootState state, Vector3 actual, Vector3 root, bool strictSlip)
        {
            Check(VrmMath.IsFinite(actual), $"{label}: foot position is not finite ({actual}).");
            Check(Vector3.Distance(state.ActualWorld, actual) < 1e-4f,
                $"{label}: readout ActualWorld {state.ActualWorld} does not match posed foot {actual}.");
            Check(Near(state.PlacementErrorMeters, Vector3.Distance(state.ActualWorld, state.TargetWorld), 3e-4f),
                $"{label}: PlacementErrorMeters {state.PlacementErrorMeters} inconsistent with |Actual-Target|.");

            if (state.InSwing)
            {
                SawSwing = true;
                Swing++;
                var lift = actual.Y - restFootY;
                if (lift > MaxSwingLift) MaxSwingLift = lift;
                Check(lift > -0.005f, $"{label}: swing foot went below the ground plane ({lift}).");
            }

            if (state.Grounded)
            {
                SawGrounded = true;
                Grounded++;
                var yDrift = MathF.Abs(actual.Y - restFootY);
                if (yDrift > MaxGroundedYDrift) MaxGroundedYDrift = yDrift;

                if (_prevGrounded && _hasPrev)
                {
                    var drift = Vector3.Distance(actual, _prevActual);
                    if (drift > MaxSlipMeasured) MaxSlipMeasured = drift;
                    var mismatch = MathF.Abs(state.SlipMeters - drift);
                    if (mismatch > MaxSlipMismatch) MaxSlipMismatch = mismatch;
                    Check(mismatch <= 2e-4f + 0.01f * drift,
                        $"{label}: reported slip {state.SlipMeters} disagrees with measured {drift}.");
                    if (strictSlip)
                        Check(drift <= 0.002f, $"{label}: grounded foot drifted {drift:F6} m in one frame.");
                }
            }

            if (state.Grounded)
            {
                if (!_inSpan)
                {
                    _inSpan = true;
                    _spanFootStart = actual;
                    _spanRootStart = root;
                    _spanFrames = 0;
                    _spanPeak = 0;
                }
                _spanFrames++;
                var spread = Vector3.Distance(actual, _spanFootStart);
                if (spread > SpanMaxSpread) SpanMaxSpread = spread;
                // Single-stance slip metric: horizontal (ground-plane) drift from the first grounded frame of
                // this stance span to the current frame.
                var dx = actual.X - _spanFootStart.X;
                var dz = actual.Z - _spanFootStart.Z;
                var horizontalSlip = MathF.Sqrt(dx * dx + dz * dz);
                _spanPeak = Math.Max(_spanPeak, horizontalSlip);
                if (horizontalSlip > SpanMaxHorizontalSlip) SpanMaxHorizontalSlip = horizontalSlip;
            }
            else CloseSpan(root);

            _prevActual = actual;
            _prevGrounded = state.Grounded;
            _hasPrev = true;
        }

        public void CloseSpan(Vector3 root)
        {
            if (!_inSpan) return;
            _spanPeaks.Add(_spanPeak);
            var travel = Vector3.Distance(root, _spanRootStart);
            if (_spanFrames >= 5 && travel > SpanMaxRootTravel) SpanMaxRootTravel = travel;
            _inSpan = false;
        }

        public void Report(string scenario, Vector3 root)
        {
            CloseSpan(root);
            Check(_spanPeaks.Count > 0 && _spanPeaks.Max() < .002f, $"{label}: stance drift outside the fixture tolerance");
            var sorted = _spanPeaks.Order().ToArray();
            var peaks = string.Join(",", _spanPeaks.Select(x => x.ToString("E2", System.Globalization.CultureInfo.InvariantCulture)));
            Console.WriteLine($"  Stance[{scenario}/{label}] peakMeters=[{peaks}] p50={sorted[(sorted.Length - 1) / 2]:E2} p95={sorted[(int)Math.Ceiling(sorted.Length * .95) - 1]:E2}");
        }
    }

    public static void Run()
    {
        DisabledByDefaultIsHandsOff();
        ForwardWalkStartStop();
        BackpedalAndWorldVelocityIndependence();
        TurnInPlace();
        SlipAndErrorAreHonest();
        FrameRateConsistency();
        DegradedRigsAndInvalidValues();
        ResetSemantics();
        Console.WriteLine("  Locomotion: all sub-suites passed (disabled/forward/backward/turn/slip/frame-rate/degrade/reset).");
    }

    // ------------------------------------------------------------------
    // 1. Opt-in: a fresh controller must not touch the pose at all.
    // ------------------------------------------------------------------
    private static void DisabledByDefaultIsHandsOff()
    {
        var doc = ProceduralAvatarBuilder.CreateCyberIdolTestAvatar();
        var pose = new AvatarPose(doc);
        var loco = new LocomotionController();

        var markerRoot = new Vector3(0.25f, 0f, -0.5f);
        pose.RootPosition = markerRoot;
        pose.RootYawRadians = 0.3f;
        var headIdx = doc.HumanoidBones[HumanoidBone.Head];
        pose.LocalRotations[headIdx] = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.2f);
        var hipsIdx = doc.HumanoidBones[HumanoidBone.Hips];
        pose.LocalTranslations[hipsIdx] += new Vector3(0f, 0.02f, 0f);
        pose.EvaluateWorldMatrices();

        var rotationsBefore = (Quaternion[])pose.LocalRotations.Clone();
        var translationsBefore = (Vector3[])pose.LocalTranslations.Clone();
        var worldBefore = (Matrix4x4[])pose.WorldMatrices.Clone();

        for (var i = 0; i < 20; i++) loco.StepAndApply(pose, Dt);

        Check(!loco.IsEnabled && !loco.IsEngaged && loco.GaitWeight == 0f, "A fresh controller must be disabled / opt-in.");
        Check(pose.RootPosition == markerRoot && pose.RootYawRadians == 0.3f, "Disabled controller changed the root transform.");
        Check(rotationsBefore.AsSpan().SequenceEqual(pose.LocalRotations), "Disabled controller changed local rotations.");
        Check(translationsBefore.AsSpan().SequenceEqual(pose.LocalTranslations), "Disabled controller changed local translations.");
        Check(worldBefore.AsSpan().SequenceEqual(pose.WorldMatrices), "Disabled controller changed evaluated world matrices.");
        Check(!loco.LeftFoot.Grounded && !loco.RightFoot.Grounded && !loco.LeftFoot.InSwing && !loco.RightFoot.InSwing,
            "Disabled controller must not report contact or swing.");
        Check(loco.TravelledDistanceMeters == 0f && loco.CompletedSteps == 0 && loco.CurrentSpeedMetersPerSecond == 0f,
            "Disabled controller must not accumulate telemetry.");

        // Stop/Reset on a never-engaged controller are inert.
        loco.Stop();
        loco.Reset();
        loco.StepAndApply(pose, Dt);
        Check(pose.RootPosition == markerRoot && pose.RootYawRadians == 0.3f, "Stop/Reset before activation must stay inert.");
        Console.WriteLine("  Locomotion[disabled]: hands-off verified bit-exact over 20 calls");
    }

    // ------------------------------------------------------------------
    // 2. Forward walking: eased start, alternating contacts, world-locked plants, honest slip, smooth stop.
    // ------------------------------------------------------------------
    private static void ForwardWalkStartStop()
    {
        var sim = new Sim();
        var doc = sim.Doc;
        var loco = sim.Loco;
        var hipsIdx = doc.HumanoidBones[HumanoidBone.Hips];
        var restFootY = sim.Foot(HumanoidBone.LeftFoot).Y;
        Check(MathF.Abs(restFootY - sim.Foot(HumanoidBone.RightFoot).Y) < 1e-4f, "Rest feet must start on the same ground height.");

        const float speed = 1.3f;
        loco.SetTarget(new Vector3(0f, 0f, speed), 0f);
        Check(loco.IsEngaged && loco.IsEnabled, "SetTarget must opt in and enable the controller.");

        var left = new FootAudit("left", restFootY);
        var right = new FootAudit("right", restFootY);
        var prevRoot = sim.Root;
        var prevLeft = sim.Foot(HumanoidBone.LeftFoot);
        var prevRight = sim.Foot(HumanoidBone.RightFoot);
        var prevHips = sim.Pose.LocalTranslations[hipsIdx];
        float firstRootStep = 0f, maxRootStep = 0f, maxFootStep = 0f, maxHipsStep = 0f;
        var leftGroundedWhileRightSwings = false;
        var rightGroundedWhileLeftSwings = false;
        var stepsBeforeStop = 0;

        const int frames = 180; // 3 s
        for (var f = 0; f < frames; f++)
        {
            sim.Frame();
            var root = sim.Root;
            var lf = sim.Foot(HumanoidBone.LeftFoot);
            var rf = sim.Foot(HumanoidBone.RightFoot);
            Check(VrmMath.IsFinite(root) && VrmMath.IsFinite(lf) && VrmMath.IsFinite(rf), $"Frame {f}: non-finite pose.");
            Check(float.IsFinite(loco.CurrentYawDegrees), $"Frame {f}: non-finite yaw.");

            var rootStep = root - prevRoot;
            Check(MathF.Abs(rootStep.X) < 1e-4f && rootStep.Y == 0f, $"Frame {f}: forward walk must stay on its lane ({rootStep}).");
            Check(rootStep.Z >= -1e-6f, $"Frame {f}: forward walk went backwards ({rootStep.Z}).");
            Check(rootStep.Z <= speed * Dt + 1e-4f, $"Frame {f}: root step {rootStep.Z} exceeded target speed (teleport?).");
            if (f == 0) firstRootStep = rootStep.Z;
            maxRootStep = MathF.Max(maxRootStep, rootStep.Z);

            var hipsLocal = sim.Pose.LocalTranslations[hipsIdx];
            maxHipsStep = MathF.Max(maxHipsStep, MathF.Abs(hipsLocal.Y - prevHips.Y));
            Check(maxHipsStep < 0.02f, $"Frame {f}: pelvis offset jumped ({maxHipsStep}).");

            var lStep = Vector3.Distance(lf, prevLeft);
            var rStep = Vector3.Distance(rf, prevRight);
            maxFootStep = MathF.Max(maxFootStep, MathF.Max(lStep, rStep));
            Check(lStep < 0.10f && rStep < 0.10f, $"Frame {f}: foot teleported (L={lStep}, R={rStep}).");

            var ls = loco.LeftFoot;
            var rs = loco.RightFoot;
            Check(Near(ls.SwingProgress, 0f, 1e-6f) || ls.InSwing, "Left SwingProgress must be 0 in stance.");
            Check(Near(rs.SwingProgress, 0f, 1e-6f) || rs.InSwing, "Right SwingProgress must be 0 in stance.");
            left.Observe(ls, lf, root, strictSlip: true);
            right.Observe(rs, rf, root, strictSlip: true);
            Check(!(ls.InSwing && rs.InSwing), $"Frame {f}: both feet swinging at once.");
            if (ls.Grounded && rs.InSwing) leftGroundedWhileRightSwings = true;
            if (rs.Grounded && ls.InSwing) rightGroundedWhileLeftSwings = true;

            prevRoot = root;
            prevLeft = lf;
            prevRight = rf;
            prevHips = hipsLocal;
        }
        stepsBeforeStop = loco.CompletedSteps;
        left.Report("forward", sim.Root);
        right.Report("forward", sim.Root);

        var expectedTravel = speed * (3f - (1f - MathF.Exp(-9f * 3f)) / 9f);
        Check(MathF.Abs(sim.Root.Z - expectedTravel) < 0.16f, $"Forward travel {sim.Root.Z:F3} far from analytic {expectedTravel:F3}.");
        Check(MathF.Abs(sim.Root.X) < 0.01f, $"Forward travel drifted sideways ({sim.Root.X}).");
        Check(firstRootStep > 0f && firstRootStep < 0.008f, $"Start must ease in, first step was {firstRootStep:F5} m.");
        Check(maxRootStep <= speed * Dt + 1e-4f, "Root step exceeded target speed.");
        Check(loco.CompletedSteps >= 6, $"Expected >= 6 completed steps in 3 s, got {loco.CompletedSteps}.");
        Check(stepsBeforeStop == loco.CompletedSteps && stepsBeforeStop >= 6, "Step counter mismatch.");
        Check(left.Grounded > 20 && right.Grounded > 20, $"Both feet must plant repeatedly (L={left.Grounded}, R={right.Grounded}).");
        Check(left.SawSwing && right.SawSwing, "Both feet must swing.");
        Check(leftGroundedWhileRightSwings && rightGroundedWhileLeftSwings, "Gait must alternate left/right support.");
        Check(left.MaxSwingLift > 0.02f && right.MaxSwingLift > 0.02f,
            $"Swing feet must lift (L={left.MaxSwingLift:F3}, R={right.MaxSwingLift:F3}).");
        Check(left.MaxGroundedYDrift < 0.003f && right.MaxGroundedYDrift < 0.003f,
            $"Grounded feet must sit on the ground plane (L={left.MaxGroundedYDrift:F4}, R={right.MaxGroundedYDrift:F4}).");
        Check(left.MaxSlipMeasured < 0.0015f && right.MaxSlipMeasured < 0.0015f,
            $"Grounded feet must stay world-locked (measured slip L={left.MaxSlipMeasured:F6}, R={right.MaxSlipMeasured:F6}).");
        Check(left.MaxSlipMismatch < 2e-4f && right.MaxSlipMismatch < 2e-4f, "Reported slip must equal independent measurement.");
        Check(left.SpanMaxHorizontalSlip < 0.002f && right.SpanMaxHorizontalSlip < 0.002f,
            $"Single-stance horizontal slip too high (L={left.SpanMaxHorizontalSlip:F6}, R={right.SpanMaxHorizontalSlip:F6} m).");
        // Not fake zero slip: the planted foot stays put in world space while the root travels a long way.
        Check(left.SpanMaxSpread < 0.003f && right.SpanMaxSpread < 0.003f,
            $"Planted feet must not move in world space (spread L={left.SpanMaxSpread:F4}, R={right.SpanMaxSpread:F4}).");
        Check(left.SpanMaxRootTravel > 0.15f && right.SpanMaxRootTravel > 0.15f,
            $"Root must travel during each stance (L={left.SpanMaxRootTravel:F3}, R={right.SpanMaxRootTravel:F3}).");
        Check(loco.MaxFootSlipMeters < 0.0015f, $"Controller MaxFootSlipMeters too high: {loco.MaxFootSlipMeters:F6}.");
        Check(loco.MaxFootPlacementErrorMeters < 0.003f, $"Controller MaxFootPlacementErrorMeters too high: {loco.MaxFootPlacementErrorMeters:F6}.");
        Check(loco.TotalFootSlipMeters < 0.01f, $"Accumulated slip too high: {loco.TotalFootSlipMeters:F6}.");
        Check(Near(loco.CurrentSpeedMetersPerSecond, speed, 0.01f), $"CurrentSpeed {loco.CurrentSpeedMetersPerSecond} != {speed}.");
        Check(loco.GaitWeight == 1f, $"Gait must reach full weight while walking (weight={loco.GaitWeight}).");
        Check(MathF.Abs(loco.CurrentYawDegrees) < 0.01f, $"Facing must stay 0 while walking straight ({loco.CurrentYawDegrees}).");
        Check(MathF.Abs(loco.TravelledDistanceMeters - sim.Root.Z) < 0.05f, "TravelledDistance must match root travel.");
        Console.WriteLine($"  Locomotion[forward]: 3 s travel {sim.Root.Z:F3} m, steps={loco.CompletedSteps}, " +
                          $"frameSlip max={MathF.Max(left.MaxSlipMeasured, right.MaxSlipMeasured):E2} m (controller {loco.MaxFootSlipMeters:E2}), " +
                          $"stanceSpanHslip L={left.SpanMaxHorizontalSlip:E2}/R={right.SpanMaxHorizontalSlip:E2} m, " +
                          $"stance travel L={left.SpanMaxRootTravel:F2}/R={right.SpanMaxRootTravel:F2} m, swing lift L={left.MaxSwingLift:F3}/R={right.MaxSwingLift:F3} m");

        // ---- smooth stop ----
        var stopStart = sim.Root;
        var stopStartStep = maxRootStep;
        loco.Stop();
        Check(!loco.IsEngaged, "Stop must disengage the velocity target.");

        var prevZ = stopStart.Z;
        var prevStep = stopStartStep;
        var stopFrames = 0;
        var maxFootStepDuringStop = 0f;
        var maxGroundedYDriftDuringStop = 0f;
        var stopPrevLeft = prevLeft;
        var stopPrevRight = prevRight;
        var monotonicDecel = true;
        while (loco.IsEnabled && stopFrames < 300)
        {
            sim.Frame();
            var root = sim.Root;
            var lf = sim.Foot(HumanoidBone.LeftFoot);
            var rf = sim.Foot(HumanoidBone.RightFoot);
            Check(VrmMath.IsFinite(root) && VrmMath.IsFinite(lf) && VrmMath.IsFinite(rf), "Stop produced non-finite pose.");

            var dz = root.Z - prevZ;
            Check(dz >= -1e-6f, $"Stop must never reverse (dz={dz}).");
            if (dz > prevStep + 2e-4f) monotonicDecel = false;
            prevStep = dz;
            prevZ = root.Z;

            maxFootStepDuringStop = MathF.Max(maxFootStepDuringStop,
                MathF.Max(Vector3.Distance(lf, stopPrevLeft), Vector3.Distance(rf, stopPrevRight)));
            stopPrevLeft = lf;
            stopPrevRight = rf;

            var ls = loco.LeftFoot;
            var rs = loco.RightFoot;
            if (ls.Grounded) maxGroundedYDriftDuringStop = MathF.Max(maxGroundedYDriftDuringStop, MathF.Abs(lf.Y - restFootY));
            if (rs.Grounded) maxGroundedYDriftDuringStop = MathF.Max(maxGroundedYDriftDuringStop, MathF.Abs(rf.Y - restFootY));
            Check((!ls.Grounded || Vector3.Distance(ls.ActualWorld, lf) < 1e-4f) && (!rs.Grounded || Vector3.Distance(rs.ActualWorld, rf) < 1e-4f),
                "Stop readout must stay consistent with the pose.");
            stopFrames++;
        }

        Check(!loco.IsEnabled && !loco.IsEngaged, "Stop must settle to fully disabled within 5 s.");
        Check(stopFrames < 300, $"Stop took too long ({stopFrames} frames).");
        Check(monotonicDecel, "Deceleration after Stop must be monotonic.");
        Check(prevStep < 5e-4f, $"Root must be at rest once settled (last step {prevStep:F6}).");
        var stopTravel = sim.Root.Z - stopStart.Z;
        Check(stopTravel > 0.03f && stopTravel < 0.60f, $"Deceleration travel out of range: {stopTravel:F3} m.");
        Check(maxFootStepDuringStop < 0.12f, $"Foot moved too far in one frame during stop: {maxFootStepDuringStop:F4} m.");
        Check(maxGroundedYDriftDuringStop < 0.003f, $"Grounded foot height drifted during stop: {maxGroundedYDriftDuringStop:F4} m.");
        Check(loco.CompletedSteps >= stepsBeforeStop, "Stop must not rewind completed steps.");
        Check(!loco.LeftFoot.Grounded && !loco.RightFoot.Grounded, "Settled controller must report no contact.");

        // After settling, StepAndApply is a complete no-op again and the legs are back at rest.
        var rootAfterStop = sim.Root;
        for (var i = 0; i < 10; i++)
        {
            sim.Frame();
            Check(sim.Root == rootAfterStop, "Disabled controller moved the root after stop settled.");
            Check(LegsAtRest(sim), "Legs must return exactly to rest after stop settled.");
        }
        Console.WriteLine($"  Locomotion[stop]: settled in {stopFrames} frames ({stopFrames * Dt:F2} s), decel travel {stopTravel:F3} m, monotonic={monotonicDecel}, " +
                          $"maxPelvisStep={maxHipsStep:F4} m");
    }

    // ------------------------------------------------------------------
    // 3. Backpedal (facing held) and world velocity independent of facing + VRM 0.x forward convention.
    // ------------------------------------------------------------------
    private static void BackpedalAndWorldVelocityIndependence()
    {
        var sim = new Sim();
        var doc = sim.Doc;
        var loco = sim.Loco;
        var restFootY = sim.Foot(HumanoidBone.LeftFoot).Y;

        loco.SetTarget(new Vector3(0f, 0f, -1.0f), 0f);
        var left = new FootAudit("back-left", restFootY);
        var right = new FootAudit("back-right", restFootY);
        var prevRoot = sim.Root;
        var prevLeft = sim.Foot(HumanoidBone.LeftFoot);
        var prevRight = sim.Foot(HumanoidBone.RightFoot);
        float maxFootStep = 0f, maxYawDeviation = 0f;
        const int frames = 150; // 2.5 s
        for (var f = 0; f < frames; f++)
        {
            sim.Frame();
            var root = sim.Root;
            var lf = sim.Foot(HumanoidBone.LeftFoot);
            var rf = sim.Foot(HumanoidBone.RightFoot);
            Check(VrmMath.IsFinite(root), "Backpedal root not finite.");
            var step = root - prevRoot;
            Check(step.Z <= 1e-6f, $"Backpedal must move -Z (dz={step.Z}).");
            Check(MathF.Abs(step.Z) <= 1.0f * Dt + 1e-4f, $"Backpedal step exceeded target speed ({step.Z}).");
            Check(MathF.Abs(step.X) < 1e-4f, "Backpedal must stay on its lane.");
            maxFootStep = MathF.Max(maxFootStep, MathF.Max(Vector3.Distance(lf, prevLeft), Vector3.Distance(rf, prevRight)));
            maxYawDeviation = MathF.Max(maxYawDeviation, MathF.Abs(loco.CurrentYawDegrees));
            Check(MathF.Abs(sim.Pose.RootYawRadians - doc.DefaultForwardYawRadians) < 1e-3f,
                "Backpedal must keep the facing yaw untouched (no auto turn-around).");
            left.Observe(loco.LeftFoot, lf, root, strictSlip: true);
            right.Observe(loco.RightFoot, rf, root, strictSlip: true);
            prevRoot = root;
            prevLeft = lf;
            prevRight = rf;
        }
        left.Report("backward", sim.Root);
        right.Report("backward", sim.Root);
        Check(maxYawDeviation < 0.01f, $"Backpedal rotated the facing ({maxYawDeviation}).");
        Check(maxFootStep < 0.09f, $"Backpedal foot teleported ({maxFootStep}).");
        var expectedBack = -(2.5f - (1f - MathF.Exp(-9f * 2.5f)) / 9f);
        Check(MathF.Abs(sim.Root.Z - expectedBack) < 0.12f, $"Backpedal travel {sim.Root.Z:F3} far from analytic {expectedBack:F3}.");
        Check(MathF.Abs(sim.Root.X) < 0.01f, "Backpedal drifted sideways.");
        Check(left.Grounded > 15 && right.Grounded > 15 && left.SawSwing && right.SawSwing,
            $"Backpedal must alternate contacts (L={left.Grounded}, R={right.Grounded}).");
        Check(left.MaxGroundedYDrift < 0.003f && right.MaxGroundedYDrift < 0.003f, "Backpedal grounded feet left the ground plane.");
        Check(loco.MaxFootSlipMeters < 0.0015f && loco.MaxFootPlacementErrorMeters < 0.003f,
            $"Backpedal slip/error too high: slip={loco.MaxFootSlipMeters:F6}, err={loco.MaxFootPlacementErrorMeters:F6}.");
        Check(loco.CompletedSteps >= 4, $"Backpedal step count too low: {loco.CompletedSteps}.");
        Console.WriteLine($"  Locomotion[backpedal]: 2.5 s travel {sim.Root.Z:F3} m with facing held at {maxYawDeviation:F4} deg, steps={loco.CompletedSteps}, " +
                          $"slip={loco.MaxFootSlipMeters:E2} m, stanceSpanHslip L={left.SpanMaxHorizontalSlip:E2}/R={right.SpanMaxHorizontalSlip:E2} m");

        // world velocity follows the velocity vector, not the facing: move +X while facing 30 deg.
        loco.SetTarget(new Vector3(1.1f, 0f, 0f), 30f);
        var r0 = sim.Root;
        var left2 = new FootAudit("strafe-left", restFootY);
        var right2 = new FootAudit("strafe-right", restFootY);
        var prevYaw = loco.CurrentYawDegrees;
        var hipsIdx = doc.HumanoidBones[HumanoidBone.Hips];
        var prevHipsTurn = sim.Pose.LocalTranslations[hipsIdx];
        float maxYawStep = 0f, maxYaw = 0f, maxHipsStepTurn = 0f;
        for (var f = 0; f < 120; f++) // 2 s
        {
            sim.Frame();
            var root = sim.Root;
            var lf = sim.Foot(HumanoidBone.LeftFoot);
            var rf = sim.Foot(HumanoidBone.RightFoot);
            var yaw = loco.CurrentYawDegrees;
            var yawStep = yaw - prevYaw;
            Check(yawStep >= -1e-5f, $"Facing yaw reversed while turning toward 30 deg ({yawStep}).");
            Check(yawStep <= 4.2f, $"Facing yaw jumped {yawStep} deg in one frame.");
            Check(yaw <= 30.3f, $"Facing yaw overshot 30 deg ({yaw}).");
            maxYawStep = MathF.Max(maxYawStep, yawStep);
            maxYaw = MathF.Max(maxYaw, yaw);
            prevYaw = yaw;
            var hipsTurn = sim.Pose.LocalTranslations[hipsIdx];
            maxHipsStepTurn = MathF.Max(maxHipsStepTurn, Vector3.Distance(hipsTurn, prevHipsTurn));
            prevHipsTurn = hipsTurn;
            Check(MathF.Abs(sim.Pose.RootYawRadians - (doc.DefaultForwardYawRadians + yaw * VrmMath.DegToRad)) < 2e-3f,
                "RootYawRadians must mirror CurrentYawDegrees.");
            left2.Observe(loco.LeftFoot, lf, root, strictSlip: true);
            right2.Observe(loco.RightFoot, rf, root, strictSlip: true);
        }
        left2.Report("strafe", sim.Root);
        right2.Report("strafe", sim.Root);
        Check(maxHipsStepTurn < 0.02f, $"Pelvis offset jumped {maxHipsStepTurn:F4} m per frame while walking + turning.");
        var delta = sim.Root - r0;
        Check(delta.X > 1.4f, $"World velocity +X must move the root +X ({delta.X:F3}).");
        Check(MathF.Abs(delta.Z) < 0.30f, $"Root must follow the velocity vector, not the facing ({delta.Z:F3}).");
        Check(MathF.Abs(loco.CurrentYawDegrees - 30f) < 0.5f, $"Facing must converge to 30 deg ({loco.CurrentYawDegrees}).");
        Check(MathF.Abs(sim.Pose.RootYawRadians - (doc.DefaultForwardYawRadians + 30f * VrmMath.DegToRad)) < 2e-3f,
            "Pose root yaw does not match the 30 deg facing offset.");
        Check(left2.Grounded > 10 && right2.Grounded > 10, $"Strafe must keep alternating contacts (L={left2.Grounded}, R={right2.Grounded}).");
        Check(loco.MaxFootSlipMeters < 0.0015f && loco.MaxFootPlacementErrorMeters < 0.003f,
            $"Strafe slip/error too high: slip={loco.MaxFootSlipMeters:F6}, err={loco.MaxFootPlacementErrorMeters:F6}.");
        Check(left2.SpanMaxHorizontalSlip < 0.002f && right2.SpanMaxHorizontalSlip < 0.002f,
            $"Strafe single-stance horizontal slip too high (L={left2.SpanMaxHorizontalSlip:F6}, R={right2.SpanMaxHorizontalSlip:F6} m).");
        Console.WriteLine($"  Locomotion[velocity+facing]: delta=({delta.X:F2}, {delta.Z:F2}) m while turning to {loco.CurrentYawDegrees:F2} deg, " +
                          $"stanceSpanHslip L={left2.SpanMaxHorizontalSlip:E2}/R={right2.SpanMaxHorizontalSlip:E2} m, maxPelvisStep={maxHipsStepTurn:F4} m");

        // VRM 0.x keeps the same WORLD facing semantic (default forward yaw = PI, local forward -Z).
        var vrm1 = ProceduralAvatarBuilder.CreateCyberIdolTestAvatar();
        var vrm0Doc = Variant(vrm1, metadata: vrm1.Metadata with { SpecVersion = VrmSpecVersion.Vrm0 });
        Check(MathF.Abs(vrm0Doc.DefaultForwardYawRadians - MathF.PI) < 1e-6f, "VRM 0.x fixture must default to PI yaw.");
        var sim0 = new Sim(vrm0Doc);
        var gaze = new LookAtSolver();
        foreach (var rig in new[] { sim0.Pose, new AvatarPose(vrm1) })
        {
            var origin = rig.GetNodeWorldPosition(rig.Document.HumanoidBones[HumanoidBone.Head]);
            gaze.SetWorldTarget(rig, origin + new Vector3(.25f, 0f, 1f));
            Check(MathF.Abs(gaze.TargetYawDegrees - MathF.Atan(.25f) * VrmMath.RadToDeg) < .001f,
                "World-space gaze must use the same heading for both VRM conventions.");
        }
        sim0.Loco.SetTarget(new Vector3(0f, 0f, 1.0f), 0f);
        var left0 = new FootAudit("vrm0-left", restFootY);
        var right0 = new FootAudit("vrm0-right", restFootY);
        for (var f = 0; f < 60; f++) // 1 s
        {
            sim0.Frame();
            Check(MathF.Abs(sim0.Pose.RootYawRadians - MathF.PI) < 2e-3f, $"VRM 0.x facing yaw 0 must map to RootYaw = PI ({sim0.Pose.RootYawRadians}).");
            Check(MathF.Abs(sim0.Loco.CurrentYawDegrees) < 0.01f, "VRM 0.x yaw offset must stay 0.");
            left0.Observe(sim0.Loco.LeftFoot, sim0.Foot(HumanoidBone.LeftFoot), sim0.Root, strictSlip: true);
            right0.Observe(sim0.Loco.RightFoot, sim0.Foot(HumanoidBone.RightFoot), sim0.Root, strictSlip: true);
        }
        Check(sim0.Root.Z > 0.7f, $"VRM 0.x forward velocity must still move world +Z ({sim0.Root.Z:F3}).");
        Check(MathF.Abs(sim0.Root.X) < 0.01f, "VRM 0.x forward walk drifted sideways.");
        Check(left0.Grounded > 5 && right0.Grounded > 5, $"VRM 0.x gait must alternate contacts (L={left0.Grounded}, R={right0.Grounded}).");
        Check(sim0.Loco.MaxFootSlipMeters < 0.0015f && sim0.Loco.MaxFootPlacementErrorMeters < 0.003f,
            $"VRM 0.x slip/error too high: slip={sim0.Loco.MaxFootSlipMeters:F6}, err={sim0.Loco.MaxFootPlacementErrorMeters:F6}.");
        Check(left0.SpanMaxHorizontalSlip < 0.002f && right0.SpanMaxHorizontalSlip < 0.002f,
            $"VRM 0.x single-stance horizontal slip too high (L={left0.SpanMaxHorizontalSlip:F6}, R={right0.SpanMaxHorizontalSlip:F6} m).");
        sim0.Loco.SetTarget(Vector3.Zero, 90f);
        for (var f = 0; f < 120; f++) sim0.Frame();
        Check(MathF.Abs(sim0.Loco.CurrentYawDegrees - 90f) < 0.6f, $"VRM 0.x turn to 90 failed ({sim0.Loco.CurrentYawDegrees}).");
        Check(MathF.Abs(sim0.Pose.RootYawRadians - (MathF.PI + MathF.PI * 0.5f)) < 3e-3f,
            $"VRM 0.x yaw 90 must map to RootYaw = PI + PI/2 ({sim0.Pose.RootYawRadians}).");
        Console.WriteLine($"  Locomotion[vrm0]: world +Z walk {sim0.Root.Z:F2} m, yaw 90 maps to RootYaw {sim0.Pose.RootYawRadians:F4} rad");
    }

    // ------------------------------------------------------------------
    // 4. Turning in place: smooth, rate-limited, no overshoot, both feet step, no root drift.
    // ------------------------------------------------------------------
    private static void TurnInPlace()
    {
        var sim = new Sim();
        var doc = sim.Doc;
        var loco = sim.Loco;
        var restFootY = sim.Foot(HumanoidBone.LeftFoot).Y;

        loco.SetTarget(Vector3.Zero, 90f);
        var left = new FootAudit("turn-left", restFootY);
        var right = new FootAudit("turn-right", restFootY);
        var prevYaw = loco.CurrentYawDegrees;
        float firstYawStep = 0f, maxYawStep = 0f, maxYaw = 0f;
        var settledAt = -1;
        var maxRootDrift = 0f;
        const int frames = 300; // 5 s budget, should settle well earlier
        for (var f = 0; f < frames; f++)
        {
            sim.Frame();
            var yaw = loco.CurrentYawDegrees;
            Check(float.IsFinite(yaw), "Turn yaw is not finite.");
            var step = yaw - prevYaw;
            if (f == 0) firstYawStep = step;
            Check(step >= -1e-5f, $"Turn yaw reversed at frame {f} ({step}).");
            Check(step <= 4.2f, $"Turn yaw jumped {step} deg in one frame (rate limit violated).");
            maxYawStep = MathF.Max(maxYawStep, step);
            maxYaw = MathF.Max(maxYaw, yaw);
            Check(yaw <= 90.3f, $"Turn yaw overshot 90 deg ({yaw}).");
            prevYaw = yaw;

            Check(MathF.Abs(sim.Pose.RootYawRadians - (doc.DefaultForwardYawRadians + yaw * VrmMath.DegToRad)) < 2e-3f,
                "Pose RootYawRadians must mirror the controller yaw.");
            maxRootDrift = MathF.Max(maxRootDrift, sim.Root.Length());
            Check(maxRootDrift < 1e-4f, $"Turning in place moved the root by {maxRootDrift} m.");

            left.Observe(loco.LeftFoot, sim.Foot(HumanoidBone.LeftFoot), sim.Root, strictSlip: true);
            right.Observe(loco.RightFoot, sim.Foot(HumanoidBone.RightFoot), sim.Root, strictSlip: true);
            if (!loco.IsGaitActive && settledAt < 0) settledAt = f;
            if (settledAt >= 0 && f == settledAt + 1)
                Check(LegsAtRest(sim), "Legs must return exactly to rest once turning settles.");
        }
        left.Report("turn", sim.Root);
        right.Report("turn", sim.Root);

        Check(firstYawStep > 0f && firstYawStep < 1.8f, $"Turn must ease in, first step {firstYawStep:F3} deg.");
        Check(maxYawStep <= 4.2f, $"Turn rate exceeded the clamp ({maxYawStep:F2} deg/frame).");
        Check(settledAt >= 0, "Turn in place must settle its gait once the yaw is reached.");
        Check(loco.GaitWeight == 0f && !loco.IsGaitActive, "Gait must be fully blended out after settling.");
        Check(MathF.Abs(loco.CurrentYawDegrees - 90f) < 0.6f, $"Turn did not converge to 90 deg ({loco.CurrentYawDegrees}).");
        Check(loco.CompletedSteps >= 2, $"Turning in place must step (completed={loco.CompletedSteps}).");
        Check(left.SawSwing && right.SawSwing, "Both feet must swing while pivoting.");
        Check(left.Grounded >= 3 && right.Grounded >= 3, $"Both feet must plant during the pivot (L={left.Grounded}, R={right.Grounded}).");
        Check(left.MaxGroundedYDrift < 0.003f && right.MaxGroundedYDrift < 0.003f,
            $"Pivot stance feet left the ground plane (L={left.MaxGroundedYDrift:F4}, R={right.MaxGroundedYDrift:F4}).");
        Check(loco.MaxFootSlipMeters < 0.0015f, $"Pivot grounded slip too high: {loco.MaxFootSlipMeters:F6}.");
        Check(loco.MaxFootPlacementErrorMeters < 0.003f, $"Pivot placement error too high: {loco.MaxFootPlacementErrorMeters:F6}.");
        Check(left.SpanMaxHorizontalSlip < 0.002f && right.SpanMaxHorizontalSlip < 0.002f,
            $"Pivot single-stance horizontal slip too high (L={left.SpanMaxHorizontalSlip:F6}, R={right.SpanMaxHorizontalSlip:F6} m).");
        Console.WriteLine($"  Locomotion[turn]: 0->{maxYaw:F2} deg, max {maxYawStep:F2} deg/frame, settled at {(settledAt + 1) * Dt:F2} s, " +
                          $"steps={loco.CompletedSteps}, grounded frames L={left.Grounded}/R={right.Grounded}, " +
                          $"frameSlip={loco.MaxFootSlipMeters:E2} m, stanceSpanHslip L={left.SpanMaxHorizontalSlip:E2}/R={right.SpanMaxHorizontalSlip:E2} m");
    }

    // ------------------------------------------------------------------
    // 5. Negative control: slip/placement-error readouts must be real measurements.
    // ------------------------------------------------------------------
    private static void SlipAndErrorAreHonest()
    {
        var sim = new Sim();
        var loco = sim.Loco;
        var restFootY = sim.Foot(HumanoidBone.LeftFoot).Y;
        loco.SetTarget(new Vector3(0f, 0f, 1.2f), 0f);
        for (var i = 0; i < 120; i++) sim.Frame(); // 2 s steady walk
        Check(loco.MaxFootSlipMeters < 0.0015f && loco.MaxFootPlacementErrorMeters < 0.003f,
            $"Steady baseline slip/error too high: slip={loco.MaxFootSlipMeters:F6}, err={loco.MaxFootPlacementErrorMeters:F6}.");
        var baselineSlip = loco.MaxFootSlipMeters;
        var baselineError = loco.MaxFootPlacementErrorMeters;
        var zBefore = sim.Root.Z;
        var prevLeft = sim.Foot(HumanoidBone.LeftFoot);
        var prevRight = sim.Foot(HumanoidBone.RightFoot);
        var prevLeftGrounded = loco.LeftFoot.Grounded;
        var prevRightGrounded = loco.RightFoot.Grounded;

        // Host drags the avatar 4 m sideways mid-stride: planted world targets become unreachable.
        sim.Pose.RootPosition += new Vector3(4f, 0f, 0f);
        var sawHugeSlip = false;
        var sawHugeError = false;
        var maxReportedSlip = 0f;
        var maxMismatch = 0f;
        for (var i = 0; i < 12; i++) // 0.2 s
        {
            sim.Frame();
            var lf = sim.Foot(HumanoidBone.LeftFoot);
            var rf = sim.Foot(HumanoidBone.RightFoot);
            Check(VrmMath.IsFinite(sim.Root) && VrmMath.IsFinite(lf) && VrmMath.IsFinite(rf), "Displaced walk produced non-finite pose.");
            var ls = loco.LeftFoot;
            var rs = loco.RightFoot;

            if (ls.Grounded)
            {
                if (prevLeftGrounded)
                {
                    var drift = Vector3.Distance(lf, prevLeft);
                    var mismatch = MathF.Abs(ls.SlipMeters - drift);
                    maxMismatch = MathF.Max(maxMismatch, mismatch);
                    Check(mismatch <= 2e-4f + 0.01f * drift, $"Left reported slip {ls.SlipMeters} != measured {drift}.");
                    maxReportedSlip = MathF.Max(maxReportedSlip, ls.SlipMeters);
                    if (ls.SlipMeters > 0.05f) sawHugeSlip = true;
                }
                if (ls.PlacementErrorMeters > 0.2f) sawHugeError = true;
            }
            if (rs.Grounded)
            {
                if (prevRightGrounded)
                {
                    var drift = Vector3.Distance(rf, prevRight);
                    var mismatch = MathF.Abs(rs.SlipMeters - drift);
                    maxMismatch = MathF.Max(maxMismatch, mismatch);
                    Check(mismatch <= 2e-4f + 0.01f * drift, $"Right reported slip {rs.SlipMeters} != measured {drift}.");
                    maxReportedSlip = MathF.Max(maxReportedSlip, rs.SlipMeters);
                    if (rs.SlipMeters > 0.05f) sawHugeSlip = true;
                }
                if (rs.PlacementErrorMeters > 0.2f) sawHugeError = true;
            }
            prevLeft = lf;
            prevRight = rf;
            prevLeftGrounded = ls.Grounded;
            prevRightGrounded = rs.Grounded;
        }
        Check(sawHugeSlip, "A grounded foot dragged metres across the world must report a real slip spike (not hard-coded zero).");
        Check(sawHugeError, "Unreachable planted targets must report a real placement error.");
        Check(maxMismatch <= 5e-3f, $"Slip mismatch during disturbance too high: {maxMismatch}.");
        Check(loco.MaxFootSlipMeters > baselineSlip + 0.25f, $"MaxFootSlipMeters did not record the disturbance ({loco.MaxFootSlipMeters}).");
        Check(loco.MaxFootPlacementErrorMeters > baselineError + 0.2f, $"MaxFootPlacementErrorMeters did not record the disturbance ({loco.MaxFootPlacementErrorMeters}).");
        Console.WriteLine($"  Locomotion[slip-honesty]: disturbance reported slip={maxReportedSlip:F3} m, err={loco.MaxFootPlacementErrorMeters:F3} m, mismatch={maxMismatch:F5}");

        // Recovery: keep walking; the feet must replant around the displaced root and readouts return to normal.
        for (var i = 0; i < 180; i++) sim.Frame(); // 3 s
        float lastError = 0f, lastSlip = 0f;
        var measured = 0;
        for (var i = 0; i < 30; i++)
        {
            sim.Frame();
            var lf = sim.Foot(HumanoidBone.LeftFoot);
            var rf = sim.Foot(HumanoidBone.RightFoot);
            if (loco.LeftFoot.Grounded)
            {
                measured++;
                lastError = MathF.Max(lastError, loco.LeftFoot.PlacementErrorMeters);
                lastSlip = MathF.Max(lastSlip, loco.LeftFoot.SlipMeters);
                Check(MathF.Abs(lf.Y - restFootY) < 0.004f, $"Recovered left foot off the ground plane ({lf.Y:F4}).");
            }
            if (loco.RightFoot.Grounded)
            {
                measured++;
                lastError = MathF.Max(lastError, loco.RightFoot.PlacementErrorMeters);
                lastSlip = MathF.Max(lastSlip, loco.RightFoot.SlipMeters);
                Check(MathF.Abs(rf.Y - restFootY) < 0.004f, $"Recovered right foot off the ground plane ({rf.Y:F4}).");
            }
        }
        Check(measured >= 10, $"Recovery must restore steady alternating contacts (measured={measured}).");
        Check(lastError < 0.004f && lastSlip < 0.002f, $"After recovery slip/error must return to normal (err={lastError:F5}, slip={lastSlip:F5}).");
        Check(MathF.Abs(sim.Root.X - 4f) < 0.02f, $"Root must keep moving from the displaced position, not snap back (x={sim.Root.X:F3}).");
        Check(sim.Root.Z > zBefore + 1.0f, "Root must keep advancing after recovery.");
        Console.WriteLine($"  Locomotion[recovery]: back to err<{lastError:E2} m, slip<{lastSlip:E2} m, root=({sim.Root.X:F2}, {sim.Root.Z:F2}) m");
    }

    // ------------------------------------------------------------------
    // 6. Same behaviour across 30 / 60 / 144 Hz.
    // ------------------------------------------------------------------
    private static void FrameRateConsistency()
    {
        int[] rates = [30, 60, 144];
        var distances = new float[rates.Length];
        for (var k = 0; k < rates.Length; k++)
        {
            var hz = rates[k];
            var dt = 1f / hz;
            var sim = new Sim();
            var restFootY = sim.Foot(HumanoidBone.LeftFoot).Y;
            sim.Loco.SetTarget(new Vector3(0f, 0f, 1.2f), 0f);
            var left = new FootAudit($"hz{hz}-left", restFootY);
            var right = new FootAudit($"hz{hz}-right", restFootY);
            var prevRoot = sim.Root;
            var frames = hz * 2;
            for (var f = 0; f < frames; f++)
            {
                sim.Frame(dt);
                var root = sim.Root;
                Check(VrmMath.IsFinite(root), $"hz{hz} frame {f}: non-finite root.");
                var step = Vector3.Distance(root, prevRoot);
                Check(step <= 1.2f * dt + 1e-3f, $"hz{hz} frame {f}: root step {step} exceeded target speed.");
                prevRoot = root;
                left.Observe(sim.Loco.LeftFoot, sim.Foot(HumanoidBone.LeftFoot), root, strictSlip: true);
                right.Observe(sim.Loco.RightFoot, sim.Foot(HumanoidBone.RightFoot), root, strictSlip: true);
            }
            distances[k] = sim.Root.Z;
            Check(left.Grounded > hz / 8 && right.Grounded > hz / 8,
                $"hz{hz}: both feet must plant (L={left.Grounded}, R={right.Grounded}).");
            Check(left.SawSwing && right.SawSwing, $"hz{hz}: both feet must swing.");
            Check(sim.Loco.CompletedSteps >= 2, $"hz{hz}: expected >= 2 steps, got {sim.Loco.CompletedSteps}.");
            Check(sim.Loco.MaxFootSlipMeters < 0.0015f, $"hz{hz}: slip too high ({sim.Loco.MaxFootSlipMeters:F6}).");
            Check(sim.Loco.MaxFootPlacementErrorMeters < 0.003f, $"hz{hz}: placement error too high ({sim.Loco.MaxFootPlacementErrorMeters:F6}).");
        }
        var min = distances.Min();
        var max = distances.Max();
        Check(min > 0f && (max - min) / min < 0.03f,
            $"Frame-rate travel diverged: 30 Hz={distances[0]:F3}, 60 Hz={distances[1]:F3}, 144 Hz={distances[2]:F3}.");
        Console.WriteLine($"  Locomotion[frame-rate]: 2 s travel 30Hz={distances[0]:F3}, 60Hz={distances[1]:F3}, 144Hz={distances[2]:F3} m");
    }

    // ------------------------------------------------------------------
    // 7. Missing bones degrade gracefully; invalid inputs never poison state.
    // ------------------------------------------------------------------
    private static void DegradedRigsAndInvalidValues()
    {
        var doc = ProceduralAvatarBuilder.CreateCyberIdolTestAvatar();
        var pose = new AvatarPose(doc);
        var loco = new LocomotionController();

        // Fully non-finite calls (both velocity and yaw invalid) are ignored and do not engage.
        loco.SetTarget(new Vector3(float.NaN, 0f, 1f), float.NaN);
        loco.SetTarget(new Vector3(0f, 0f, float.PositiveInfinity), float.NegativeInfinity);
        Check(loco.RejectedInputCalls == 2, $"RejectedInputCalls expected 2, got {loco.RejectedInputCalls}.");
        Check(!loco.IsEngaged && !loco.IsEnabled, "Fully invalid SetTarget calls must not engage.");

        var restRotations = (Quaternion[])pose.LocalRotations.Clone();
        for (var i = 0; i < 5; i++)
        {
            pose.ResetToRestPose();
            loco.StepAndApply(pose, Dt);
        }
        Check(restRotations.AsSpan().SequenceEqual(pose.LocalRotations) && pose.RootPosition == Vector3.Zero,
            "Rejected input must leave the pose untouched.");

        var threwNull = false;
        try { loco.StepAndApply(null!, Dt); }
        catch (ArgumentNullException) { threwNull = true; }
        Check(threwNull, "Null pose must throw ArgumentNullException.");

        // Partially invalid call sanitizes only the bad field (velocity -> 0, yaw kept) and stays finite.
        loco.SetTarget(new Vector3(0f, 0f, 1f), 0f);
        Check(loco.IsEngaged, "Valid SetTarget must engage.");
        for (var i = 0; i < 30; i++)
        {
            pose.ResetToRestPose();
            loco.StepAndApply(pose, Dt);
            pose.EvaluateWorldMatrices();
        }
        Check(pose.RootPosition.Z > 0.2f, $"Valid target must move the root (z={pose.RootPosition.Z}).");
        loco.SetTarget(new Vector3(float.NaN, 0f, 1f), 0f); // velocity invalid, yaw valid -> partial sanitize
        Check(loco.RejectedInputCalls == 3, $"Partially invalid call must be counted ({loco.RejectedInputCalls}).");
        Check(loco.IsEngaged && VrmMath.IsFinite(loco.CurrentWorldVelocity),
            "Partially invalid call must not corrupt state.");
        Check(Near(loco.TargetYawDegrees, 0f, 1e-4f), "Valid yaw must be kept on a partially invalid call.");
        loco.SetTarget(new Vector3(0f, 0f, 1f), float.NaN); // velocity valid, yaw invalid -> keep previous yaw
        Check(loco.RejectedInputCalls == 4, $"Partially invalid yaw must be counted ({loco.RejectedInputCalls}).");
        Check(Near(loco.TargetYawDegrees, 0f, 1e-4f), "Non-finite yaw must keep the previous yaw target.");
        loco.SetTarget(new Vector3(float.NaN, 0f, 1f), 0f); // sanitize velocity back to a zero target
        // Non-finite velocity is sanitized to a zero target, so the root eases to a stop instead of running wild.
        for (var i = 0; i < 90; i++)
        {
            pose.ResetToRestPose();
            loco.StepAndApply(pose, Dt);
            pose.EvaluateWorldMatrices();
        }
        Check(loco.CurrentSpeedMetersPerSecond < 0.001f && VrmMath.IsFinite(pose.RootPosition),
            $"Non-finite velocity must degrade to zero target (speed={loco.CurrentSpeedMetersPerSecond}).");

        // Non-finite / non-positive dt is a complete no-op.
        loco.SetTarget(new Vector3(0f, 0f, 1f), 0f);
        pose.ResetToRestPose();
        var rootBeforeBadDt = pose.RootPosition;
        var yawBeforeBadDt = pose.RootYawRadians;
        var phaseBeforeBadDt = loco.GaitPhase;
        var travelBeforeBadDt = loco.TravelledDistanceMeters;
        var rotBeforeBadDt = (Quaternion[])pose.LocalRotations.Clone();
        var transBeforeBadDt = (Vector3[])pose.LocalTranslations.Clone();
        foreach (var badDt in new[] { float.NaN, float.PositiveInfinity, float.NegativeInfinity, 0f, -0.5f })
            loco.StepAndApply(pose, badDt);
        Check(pose.RootPosition == rootBeforeBadDt && pose.RootYawRadians == yawBeforeBadDt, "Bad dt moved root / yaw.");
        Check(rotBeforeBadDt.AsSpan().SequenceEqual(pose.LocalRotations) && transBeforeBadDt.AsSpan().SequenceEqual(pose.LocalTranslations),
            "Bad dt modified pose locals.");
        Check(loco.GaitPhase == phaseBeforeBadDt && loco.TravelledDistanceMeters == travelBeforeBadDt, "Bad dt advanced locomotion state.");

        // Huge dt is truncated so a single call cannot teleport.
        pose.ResetToRestPose();
        var zBeforeHugeDt = pose.RootPosition.Z;
        loco.StepAndApply(pose, 1000f);
        var hugeStep = pose.RootPosition.Z - zBeforeHugeDt;
        Check(hugeStep > 0f && hugeStep <= loco.MaxSpeedMetersPerSecond * loco.MaxStepSeconds + 0.003f,
            $"Huge dt must be clamped (step={hugeStep:F4} m).");
        Check(VrmMath.IsFinite(pose.RootPosition) && float.IsFinite(pose.RootYawRadians), "Huge dt produced non-finite root.");

        // Absurd velocity / yaw are clamped and wrapped.
        loco.SetTarget(new Vector3(0f, 0f, 1e9f), 1e6f);
        for (var i = 0; i < 30; i++)
        {
            pose.ResetToRestPose();
            loco.StepAndApply(pose, Dt);
            pose.EvaluateWorldMatrices();
        }
        Check(loco.CurrentSpeedMetersPerSecond <= loco.MaxSpeedMetersPerSecond + 1e-3f,
            $"Speed must be clamped to MaxSpeed ({loco.CurrentSpeedMetersPerSecond}).");
        Check(float.IsFinite(loco.TargetYawDegrees) && MathF.Abs(loco.TargetYawDegrees) <= 180f,
            $"Yaw target must be wrapped and finite ({loco.TargetYawDegrees}).");
        Check(VrmMath.IsFinite(pose.RootPosition) && float.IsFinite(pose.RootYawRadians), "Absurd input produced non-finite root.");

        // NaN injected into the pose root/yaw is absorbed, never propagated.
        var lastGoodRoot = pose.RootPosition;
        pose.ResetToRestPose();
        pose.RootPosition = new Vector3(float.NaN, 0f, 0f);
        pose.RootYawRadians = float.NaN;
        loco.StepAndApply(pose, Dt);
        pose.EvaluateWorldMatrices();
        Check(VrmMath.IsFinite(pose.RootPosition), "NaN pose root must be repaired.");
        Check(float.IsFinite(loco.CurrentYawDegrees), "NaN pose yaw must not poison the controller.");
        Check(Vector3.Distance(pose.RootPosition, lastGoodRoot) < 0.1f, "Root must continue from its last finite position.");
        for (var i = 0; i < 10; i++)
        {
            pose.ResetToRestPose();
            loco.StepAndApply(pose, Dt);
            pose.EvaluateWorldMatrices();
            Check(VrmMath.IsFinite(pose.RootPosition) && float.IsFinite(pose.RootYawRadians), "State stayed non-finite after NaN injection.");
        }

        // ---- missing all leg bones: root/yaw only ----
        var noLegs = Variant(doc, bones: Without(doc, HumanoidBone.LeftUpperLeg, HumanoidBone.LeftLowerLeg, HumanoidBone.LeftFoot,
            HumanoidBone.RightUpperLeg, HumanoidBone.RightLowerLeg, HumanoidBone.RightFoot));
        var simNo = new Sim(noLegs);
        simNo.Loco.SetTarget(new Vector3(0f, 0f, 1f), 0f);
        for (var i = 0; i < 60; i++) simNo.Frame();
        Check(VrmMath.IsFinite(simNo.Root) && simNo.Root.Z > 0.7f, $"Legless rig must still translate the root (z={simNo.Root.Z:F3}).");
        Check(simNo.Loco.IsEngaged && simNo.Loco.IsEnabled, "Legless rig remains engaged for root motion.");
        var noLeft = simNo.Loco.LeftFoot;
        var noRight = simNo.Loco.RightFoot;
        Check(!noLeft.BoneChainAvailable && !noLeft.Grounded && !noLeft.InSwing && noLeft.SlipMeters == 0f, "Legless left foot must degrade to unavailable.");
        Check(!noRight.BoneChainAvailable && !noRight.Grounded && !noRight.InSwing && noRight.SlipMeters == 0f, "Legless right foot must degrade to unavailable.");
        Check(simNo.Loco.GaitWeight == 0f && simNo.Loco.MaxFootSlipMeters == 0f, "Legless rig must not run a gait.");
        Check(simNo.Loco.Limitations.Contains("LeftFoot", StringComparison.Ordinal) && simNo.Loco.Limitations.Contains("RightUpperLeg", StringComparison.Ordinal),
            $"Legless limitations must name the missing bones: '{simNo.Loco.Limitations}'.");
        simNo.Loco.Stop();
        Check(!simNo.Loco.IsEnabled, "Legless rig must disable immediately after Stop.");

        // ---- missing only LeftFoot: right leg keeps walking and locking ----
        var noLeftFootDoc = Variant(doc, bones: Without(doc, HumanoidBone.LeftFoot));
        var simL = new Sim(noLeftFootDoc);
        simL.Loco.SetTarget(new Vector3(0f, 0f, 1f), 0f);
        var rightGround = 0;
        var rightSwing = 0;
        var leftGround = 0;
        for (var i = 0; i < 120; i++)
        {
            simL.Frame();
            Check(VrmMath.IsFinite(simL.Root), "Single-leg rig produced non-finite root.");
            var ls = simL.Loco.LeftFoot;
            var rs = simL.Loco.RightFoot;
            Check(!ls.BoneChainAvailable && !ls.Grounded && !ls.InSwing, "Broken left chain must be reported unavailable.");
            Check(rs.BoneChainAvailable, "Right chain must remain available.");
            if (ls.Grounded) leftGround++;
            if (rs.Grounded) rightGround++;
            if (rs.InSwing) rightSwing++;
        }
        Check(leftGround == 0 && rightGround > 20 && rightSwing > 5,
            $"Single-leg degradation wrong: leftGrounded={leftGround}, rightGrounded={rightGround}, rightSwing={rightSwing}.");
        Check(simL.Root.Z > 1.5f, $"Single-leg rig must still walk (z={simL.Root.Z:F3}).");
        Check(simL.Loco.MaxFootSlipMeters < 0.0015f && simL.Loco.MaxFootPlacementErrorMeters < 0.003f,
            $"Single-leg slip/error too high: slip={simL.Loco.MaxFootSlipMeters:F6}, err={simL.Loco.MaxFootPlacementErrorMeters:F6}.");
        Check(simL.Loco.Limitations.Contains("LeftFoot", StringComparison.Ordinal), "Limitations must mention the missing LeftFoot.");

        // ---- missing Hips: no pelvis drop; reach shortfall must be reported, and stop still settles ----
        var noHipsDoc = Variant(doc, bones: Without(doc, HumanoidBone.Hips));
        var simH = new Sim(noHipsDoc);
        simH.Loco.SetTarget(new Vector3(0f, 0f, 0.9f), 0f);
        for (var i = 0; i < 90; i++) simH.Frame();
        Check(VrmMath.IsFinite(simH.Root) && simH.Root.Z > 0.6f, $"Missing-hips rig must still walk (z={simH.Root.Z:F3}).");
        Check(simH.Loco.MaxFootPlacementErrorMeters > 0.004f,
            $"Without hips the stride cannot be reached; the shortfall must be reported honestly (err={simH.Loco.MaxFootPlacementErrorMeters:F5}).");
        Check(simH.Loco.Limitations.Contains("Hips", StringComparison.Ordinal), "Limitations must mention missing Hips.");
        simH.Loco.Stop();
        for (var i = 0; i < 240 && simH.Loco.IsEnabled; i++) simH.Frame();
        Check(!simH.Loco.IsEnabled, "Missing-hips stop must still settle without deadlock.");
        Console.WriteLine($"  Locomotion[degrade]: legless root-only z={simNo.Root.Z:F2} m; missing LeftFoot rightGrounded={rightGround}; " +
                          $"missing Hips err={simH.Loco.MaxFootPlacementErrorMeters:F4} m");
    }

    // ------------------------------------------------------------------
    // 8. Reset semantics: hard release, telemetry cleared, root not moved back, re-init from pose yaw.
    // ------------------------------------------------------------------
    private static void ResetSemantics()
    {
        var sim = new Sim();
        var doc = sim.Doc;
        var loco = sim.Loco;
        loco.SetTarget(new Vector3(0f, 0f, 1.2f), 0f);
        for (var i = 0; i < 90; i++) sim.Frame();
        Check(loco.TravelledDistanceMeters > 1f && loco.CompletedSteps > 0 && loco.GaitWeight == 1f,
            "Reset precondition: controller must be walking.");

        var rootBeforeReset = sim.Root;
        loco.Reset();
        Check(!loco.IsEngaged && !loco.IsEnabled && loco.GaitWeight == 0f && loco.CurrentSpeedMetersPerSecond == 0f &&
              loco.TravelledDistanceMeters == 0f && loco.CompletedSteps == 0 && loco.MaxFootSlipMeters == 0f &&
              loco.TotalFootSlipMeters == 0f && loco.MaxFootPlacementErrorMeters == 0f && loco.RejectedInputCalls == 0 &&
              !loco.LeftFoot.Grounded && !loco.RightFoot.Grounded,
            "Reset must clear state and telemetry.");

        // Reset does not teleport the avatar back and stays hands-off.
        sim.Frame();
        Check(sim.Root == rootBeforeReset, "Reset must leave the root where it is.");
        Check(LegsAtRest(sim), "Reset must stop touching leg bones immediately.");
        Check(!loco.IsEnabled, "After Reset the controller must remain disabled.");

        // Next SetTarget re-initializes from the current pose baseline: no yaw snap.
        var baselineYaw = 0.4f; // e.g. the runtime had turned the avatar before locomotion resumes
        sim.Pose.RootYawRadians = doc.DefaultForwardYawRadians + baselineYaw;
        sim.Pose.EvaluateWorldMatrices();
        loco.SetTarget(new Vector3(0f, 0f, 1.0f), baselineYaw * VrmMath.RadToDeg);
        sim.Frame();
        Check(MathF.Abs(loco.CurrentYawDegrees - baselineYaw * VrmMath.RadToDeg) < 0.05f,
            $"Re-init must adopt the pose's current facing instead of snapping to 0 ({loco.CurrentYawDegrees}).");
        Check(MathF.Abs(sim.Pose.RootYawRadians - (doc.DefaultForwardYawRadians + baselineYaw)) < 1e-3f,
            "Re-init must keep the pose yaw continuous.");
        for (var i = 0; i < 60; i++) sim.Frame();
        Check(sim.Root.Z - rootBeforeReset.Z > 0.5f, "Locomotion must resume after Reset + SetTarget.");
        Check(MathF.Abs(sim.Root.X - rootBeforeReset.X) < 0.01f, "Resumed walk drifted sideways.");
        Console.WriteLine($"  Locomotion[reset]: state cleared, root kept at ({rootBeforeReset.X:F2}, {rootBeforeReset.Z:F2}), resumed facing {loco.CurrentYawDegrees:F1} deg");
    }

    // ------------------------------------------------------------------
    // helpers
    // ------------------------------------------------------------------
    private static bool LegsAtRest(Sim sim)
    {
        var doc = sim.Doc;
        ReadOnlySpan<HumanoidBone> bones =
        [
            HumanoidBone.Hips, HumanoidBone.LeftUpperLeg, HumanoidBone.LeftLowerLeg, HumanoidBone.LeftFoot,
            HumanoidBone.RightUpperLeg, HumanoidBone.RightLowerLeg, HumanoidBone.RightFoot
        ];
        foreach (var bone in bones)
        {
            if (!doc.TryGetHumanoidNode(bone, out var idx)) continue;
            var node = doc.Nodes[idx];
            if (!sim.Pose.LocalRotations[idx].Equals(node.LocalRotation)) return false;
            if (!sim.Pose.LocalTranslations[idx].Equals(node.LocalTranslation)) return false;
        }
        return true;
    }

    private static IReadOnlyDictionary<HumanoidBone, int> Without(VrmDocument source, params HumanoidBone[] removed)
    {
        var set = new HashSet<HumanoidBone>(removed);
        return source.HumanoidBones.Where(kv => !set.Contains(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value);
    }

    private static VrmDocument Variant(
        VrmDocument source,
        VrmMetadata? metadata = null,
        IReadOnlyDictionary<HumanoidBone, int>? bones = null) => new()
    {
        Metadata = metadata ?? source.Metadata,
        Nodes = source.Nodes,
        RootNodeIndices = source.RootNodeIndices,
        Meshes = source.Meshes,
        Skins = source.Skins,
        Materials = source.Materials,
        Textures = source.Textures,
        HumanoidBones = bones ?? source.HumanoidBones,
        Expressions = source.Expressions,
        Colliders = source.Colliders,
        SpringBoneChains = source.SpringBoneChains,
        LookAt = source.LookAt,
        Animations = source.Animations,
        NodeConstraints = source.NodeConstraints,
        Diagnostics = source.Diagnostics
    };

    private static bool Near(float actual, float expected, float tolerance) =>
        float.IsFinite(actual) && MathF.Abs(actual - expected) <= tolerance;

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}

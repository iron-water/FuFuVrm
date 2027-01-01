using System.Numerics;
using FuFuVrm.SpringBone;

namespace FuFuVrm;

/// <summary>
/// Unified real-time character runtime coordinating rest pose, optional animation clip playback,
/// smooth root turnaround, subtle alive breathing & auto-blink primitives, LookAt eye/head tracking,
/// left/right 2-Bone arm IK, and SpringBone Verlet physics.
/// Contains zero application/installer choreography.
/// </summary>
public sealed class AvatarRuntime
{
    private float _elapsed;
    private float _clipTime;
    private float _nextBlinkTime = 2.8f;
    private float _blinkTimer = -1f;
    private float _targetYawOffsetRadians;
    private float _currentYawOffsetRadians;
    private Vector3 _transientImpulse;
    private CharacterMotionMixer? _motionMixer;
    private ExpressionController? _expressions;
    private LipSyncController? _lipSync;

    public AvatarRuntime(VrmDocument document)
    {
        Document = document ?? throw new ArgumentNullException(nameof(document));
        Pose = new AvatarPose(document);
        SpringBones = new SpringBoneSolver(Pose);
        LookAt = new LookAtSolver();
        LeftArmReach = new ArmReachState();
        RightArmReach = new ArmReachState();
    }

    public VrmDocument Document { get; }
    public AvatarPose Pose { get; }
    public SpringBoneSolver SpringBones { get; }
    public LookAtSolver LookAt { get; }
    public ArmReachState LeftArmReach { get; }
    public ArmReachState RightArmReach { get; }
    public LocomotionController Locomotion { get; } = new();
    public ClothGridSolver Cloth { get; } = new();
    public Dictionary<HumanoidBone, Vector3> ManualBoneEulerDegrees { get; } = [];
    internal AvatarDrive? Drive { get; set; }

    public VrmAnimationClip? ActiveClip { get; private set; }
    public bool LoopActiveClip { get; set; } = true;
    public float ClipPlaybackSpeed { get; set { if (float.IsFinite(value)) field = value; } } = 1f;

    /// <summary>When true, holds the skeleton in exact rest T-Pose (skipping clips, breathing, and locomotion).</summary>
    public bool ForceTPose { get; set; }

    public float ClipTimeSeconds => _motionMixer?.ActiveBaseClip is not null ? _motionMixer.BaseTimeSeconds : _clipTime;
    public float ClipDurationSeconds => _motionMixer?.ActiveBaseClip?.Duration ?? ActiveClip?.Duration ?? 0f;

    /// <summary>Seeks the currently playing clip (mixer base or direct clip) and immediately evaluates the pose.</summary>
    public void SeekClip(float seconds)
    {
        if (!float.IsFinite(seconds)) return;
        if (_motionMixer?.ActiveBaseClip is not null)
        {
            _motionMixer.SeekBase(seconds);
            Pose.ResetToRestPose();
            if (!ForceTPose) _motionMixer.StepAndApply(Pose, 0f);
            ApplyManualBoneRotations();
            Pose.EvaluateWorldMatrices();
            Pose.ResolveMorphWeights();
        }
        else if (ActiveClip is not null)
        {
            _clipTime = ActiveClip.Duration > 0f ? Math.Clamp(seconds, 0f, ActiveClip.Duration) : 0f;
            Pose.ResetToRestPose();
            if (!ForceTPose) AnimationSampler.SampleInto(Pose, ActiveClip, _clipTime, LoopActiveClip, blendWeight: 1f);
            ApplyManualBoneRotations();
            Pose.EvaluateWorldMatrices();
            Pose.ResolveMorphWeights();
        }
    }

    /// <summary>Optional ambient wind applied to SpringBone chains (hair, ribbon, tie).</summary>
    public Vector3 AmbientWind { get; set { if (VrmMath.IsFinite(value)) field = value; } } = new(0.65f, 0.12f, -0.25f);

    /// <summary>Steady world-space external force added to SpringBone physics (debug wind/gravity override).</summary>
    public Vector3 ConstantExternalForce { get; set { if (VrmMath.IsFinite(value)) field = value; } }

    /// <summary>Enables or disables SpringBone simulation stepping for the character.</summary>
    public bool EnableSpringBones { get; set; } = true;

    /// <summary>
    /// Host movement velocity (e.g., desktop pet walking or being dragged across screen).
    /// Produces opposing aerodynamic drag on SpringBone chains so hair trails naturally behind motion.
    /// </summary>
    public Vector3 ExternalVelocity { get; set { if (VrmMath.IsFinite(value)) field = value; } }

    /// <summary>Enables subtle sinusoidal chest breathing motion.</summary>
    public bool EnableSubtleBreathing { get; set; } = true;

    /// <summary>Enables natural periodic eyelid blink via the 'blink' VRM expression.</summary>
    public bool EnableAutoBlink { get; set; } = true;

    /// <summary>Damping sharpness for root turnaround transitions.</summary>
    public float TurnDampingSharpness { get; set { if (float.IsFinite(value) && value >= 0) field = value; } } = 7.5f;

    /// <summary>Additional root yaw in degrees relative to the avatar's forward camera orientation.</summary>
    public float TargetTurnYawDegrees
    {
        get => _targetYawOffsetRadians * VrmMath.RadToDeg;
        set { if (float.IsFinite(value)) _targetYawOffsetRadians = value * VrmMath.DegToRad; }
    }

    public float CurrentTurnYawDegrees => _currentYawOffsetRadians * VrmMath.RadToDeg;

    public float ElapsedSeconds => _elapsed;

    public void AttachSubsystems(
        CharacterMotionMixer? motionMixer,
        ExpressionController? expressions,
        LipSyncController? lipSync)
    {
        _motionMixer = motionMixer;
        _expressions = expressions;
        _lipSync = lipSync;
    }

    public void ApplySpringImpulse(Vector3 impulse)
    {
        var sum = _transientImpulse + impulse;
        if (VrmMath.IsFinite(sum)) _transientImpulse = sum;
    }

    public void PlayClip(VrmAnimationClip? clip, bool loop = true, float speed = 1f)
    {
        ActiveClip = clip;
        LoopActiveClip = loop;
        ClipPlaybackSpeed = speed;
        _clipTime = 0f;
    }

    public void SetTurnYawDegreesImmediate(float yawDegrees)
    {
        if (!float.IsFinite(yawDegrees)) return;
        _targetYawOffsetRadians = yawDegrees * VrmMath.DegToRad;
        _currentYawOffsetRadians = _targetYawOffsetRadians;
        Pose.RootYawRadians = Document.DefaultForwardYawRadians + _currentYawOffsetRadians;
    }

    public void ResetSimulation()
    {
        LookAt.Reset();
        SpringBones.Reset(Pose);
    }

    public void SetExpression(string expressionName, float weight) =>
        Pose.SetExpressionWeight(expressionName, weight);

    public void Step(float deltaSeconds)
    {
        if (!float.IsFinite(deltaSeconds) || deltaSeconds <= 0f) return;
        var dt = Math.Clamp(deltaSeconds, 1f / 240f, 1f / 15f);
        _elapsed += dt;

        // 1. Smoothly damp turnaround yaw.
        var yawFactor = VrmMath.ExpDampFactor(TurnDampingSharpness, dt);
        _currentYawOffsetRadians += (_targetYawOffsetRadians - _currentYawOffsetRadians) * yawFactor;
        Pose.RootYawRadians = Document.DefaultForwardYawRadians + _currentYawOffsetRadians;

        // 2. Start from rest pose and layer animation mixer (or direct single clip).
        Pose.ResetToRestPose();
        if (!ForceTPose)
        {
            if (_motionMixer is not null)
            {
                _motionMixer.StepAndApply(Pose, dt);
            }
            else if (ActiveClip is not null)
            {
                _clipTime += dt * ClipPlaybackSpeed;
                AnimationSampler.SampleInto(Pose, ActiveClip, _clipTime, LoopActiveClip, blendWeight: 1f);
            }

            // 3. Subtle alive breathing on Spine/Chest + gentle arm relaxation (non-choreographic baseline).
            if (EnableSubtleBreathing)
            {
                var breath = MathF.Sin(_elapsed * 2.1f);
                if (Document.TryGetHumanoidNode(HumanoidBone.Chest, out var chestIdx))
                {
                    Pose.LocalRotations[chestIdx] = VrmMath.SafeNormalize(
                        Pose.LocalRotations[chestIdx] * Quaternion.CreateFromAxisAngle(Vector3.UnitX, breath * 0.018f));
                }
                // The everyday catalog anchors both feet; breathe through the chest, not the world root.
                if (_motionMixer?.BaseAction is null && Document.TryGetHumanoidNode(HumanoidBone.Hips, out var hipsIdx))
                {
                    var parentRot = Pose.GetRestParentWorldRotation(hipsIdx);
                    Pose.LocalTranslations[hipsIdx] += Vector3.Transform(new Vector3(0f, breath * 0.005f, 0f), Quaternion.Inverse(parentRot));
                }
            }
        }

        ApplyManualBoneRotations();

        Drive?.BeginStep(dt);
        if (_motionMixer?.BaseAction == CharacterAction.Sit && Locomotion.IsEngaged) Locomotion.Stop();
        var walking = !ForceTPose && Locomotion.IsEnabled;
        if (!ForceTPose) Locomotion.StepAndApply(Pose, dt);
        if (walking)
        {
            // Transfer the final heading back to the ordinary turn controller without snapping.
            _targetYawOffsetRadians = _currentYawOffsetRadians = Pose.RootYawRadians - Document.DefaultForwardYawRadians;
        }
        Drive?.ApplyRootAndGaze();
        _lipSync?.Step(dt);
        if (_expressions is not null)
        {
            _expressions.EnableAutoBlink = EnableAutoBlink;
            _expressions.StepAndApply(Pose, dt, _lipSync);
        }
        else UpdateAutoBlink(dt);
        Drive?.ApplyExpressions();
        Pose.RefreshGazeOverride();

        // 4. Eye & head LookAt.
        LookAt.StepAndApply(Pose, dt);

        // 5. Evaluate FK before IK & SpringBones.
        Pose.EvaluateWorldMatrices();

        // 6. Smooth 2-Bone Arm IK (left & right independently).
        var poseMutatedAfterConstraints = false;
        LeftArmReach.Step(dt);
        if (LeftArmReach.CurrentWeight > 0.001f)
            poseMutatedAfterConstraints |= TwoBoneIkSolver.SolveArm(Pose, ArmSide.Left, LeftArmReach.CurrentWorldPosition, LeftArmReach.CurrentWeight, LeftArmReach.PoleHintWorld);

        RightArmReach.Step(dt);
        if (RightArmReach.CurrentWeight > 0.001f)
            poseMutatedAfterConstraints |= TwoBoneIkSolver.SolveArm(Pose, ArmSide.Right, RightArmReach.CurrentWorldPosition, RightArmReach.CurrentWeight, RightArmReach.PoleHintWorld);

        Drive?.ApplySkeleton();
        if (poseMutatedAfterConstraints && Document.NodeConstraints.Count > 0)
            Pose.EvaluateWorldMatrices();

        // 7. SpringBone Verlet physics with oscillating breeze, steady external force, movement drag, and decaying impulses.
        var windPulse = new Vector3(
            AmbientWind.X * (0.75f + 0.45f * MathF.Sin(_elapsed * 1.9f)),
            AmbientWind.Y * MathF.Cos(_elapsed * 1.3f),
            AmbientWind.Z * (0.8f + 0.35f * MathF.Sin(_elapsed * 2.4f + 1.1f)));
        var totalForce = windPulse + ConstantExternalForce - ExternalVelocity * 2.2f + _transientImpulse;
        if (EnableSpringBones)
        {
            SpringBones.Step(Pose, dt, totalForce);
            if (SpringBones.ChainCount > 0 && Document.NodeConstraints.Count > 0)
                Pose.EvaluateWorldMatrices();
        }
        if (Cloth.Enabled)
            Cloth.Step(Pose, dt, totalForce);
        _transientImpulse *= MathF.Exp(-8.5f * dt);
        if (_transientImpulse.LengthSquared() < 1e-4f) _transientImpulse = Vector3.Zero;

        // 8. Resolve morph and material outputs from the combined expression channels.
        Pose.ResolveMorphWeights();
    }

    private void ApplyManualBoneRotations()
    {
        if (ManualBoneEulerDegrees.Count == 0) return;
        foreach (var (bone, euler) in ManualBoneEulerDegrees)
        {
            if (euler == Vector3.Zero || !VrmMath.IsFinite(euler)) continue;
            if (!Document.TryGetHumanoidNode(bone, out var idx) || (uint)idx >= (uint)Pose.LocalRotations.Length) continue;
            var q = Quaternion.CreateFromYawPitchRoll(
                euler.Y * VrmMath.DegToRad,
                euler.X * VrmMath.DegToRad,
                euler.Z * VrmMath.DegToRad);
            Pose.LocalRotations[idx] = VrmMath.SafeNormalize(Pose.LocalRotations[idx] * q);
        }
    }

    private void UpdateAutoBlink(float dt)
    {
        if (!EnableAutoBlink)
        {
            if (_blinkTimer >= 0f)
            {
                _blinkTimer = -1f;
                Pose.SetExpressionWeight("blink", 0f);
            }
            return;
        }

        if (_blinkTimer < 0f)
        {
            _nextBlinkTime -= dt;
            if (_nextBlinkTime <= 0f)
            {
                _blinkTimer = 0f;
                // Deterministic pseudo-random interval between 2.6s and 5.2s without allocating Random.
                var frac = MathF.Abs(MathF.Sin(_elapsed * 12.9898f) * 43758.5453f) % 1f;
                _nextBlinkTime = 2.6f + frac * 2.6f;
            }
            return;
        }

        const float blinkDuration = 0.16f;
        _blinkTimer += dt;
        if (_blinkTimer >= blinkDuration)
        {
            _blinkTimer = -1f;
            Pose.SetExpressionWeight("blink", 0f);
            return;
        }

        var phase = _blinkTimer / blinkDuration;
        var blinkWeight = phase < 0.45f ? phase / 0.45f : (1f - phase) / 0.55f;
        Pose.SetExpressionWeight("blink", Math.Clamp(blinkWeight, 0f, 1f));
    }
}

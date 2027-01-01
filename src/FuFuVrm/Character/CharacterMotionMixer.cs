using System.Numerics;

namespace FuFuVrm;

internal readonly record struct ActionStep(CharacterAction Action, VrmAnimationClip Clip);

/// <summary>
/// Layered skeletal animation mixer supporting smooth crossfading on a looping Base layer
/// plus an additive/overriding One-Shot Overlay layer (for reactions, greetings, gestures).
/// </summary>
public sealed class CharacterMotionMixer
{
    private VrmAnimationClip? _baseClip;
    private bool _baseLoop = true;
    private float _baseTime;
    private float _baseSpeed = 1f;
    private VrmAnimationClip? _actionIdle;
    private SeatedPose? _plantDuringFade;
    private bool _fadingActions;
    private ActionStep[]? _sequence;
    private int _sequenceIndex;
    internal int SequenceRemaining => _sequence is null ? 0 : _sequence.Length - _sequenceIndex;
    internal CharacterAction? BaseAction { get; private set; }
    internal float BaseTime => _baseTime;
    internal bool BaseLoop => _baseLoop;

    private VrmAnimationClip? _prevBaseClip;
    private bool _prevBaseLoop = true;
    private float _prevBaseTime;
    private float _prevBaseSpeed = 1f;
    private float _crossFadeElapsed;
    private float _crossFadeDuration;
    private BaseBlend? _blend;

    private VrmAnimationClip? _overlayClip;
    private float _overlayTime;
    private float _overlaySpeed = 1f;
    private float _overlayFadeIn;
    private float _overlayFadeOut;
    private float _overlayMaxWeight = 1f;

    public VrmAnimationClip? ActiveBaseClip => _baseClip;
    public VrmAnimationClip? ActiveOverlayClip => _overlayClip;
    public bool IsPlayingOverlay => _overlayClip is not null;
    public float BaseTimeSeconds => _baseTime;
    public float BaseDurationSeconds => _baseClip?.Duration ?? 0f;
    public bool BaseLooping { get => _baseLoop; set => _baseLoop = value; }
    public float BaseSpeed
    {
        get => _baseSpeed;
        set { if (float.IsFinite(value)) _baseSpeed = Math.Clamp(value, 0f, 4f); }
    }

    /// <summary>Seeks the active base clip to an exact timestamp (seconds), ending any crossfade.</summary>
    public void SeekBase(float timeSeconds)
    {
        if (!float.IsFinite(timeSeconds) || _baseClip is null) return;
        EndFade();
        _baseTime = _baseClip.Duration > 0f ? Math.Clamp(timeSeconds, 0f, _baseClip.Duration) : 0f;
    }

    /// <summary>
    /// Crossfades the base layer. A live source keeps playing until interrupted; a new fade then
    /// starts at the last blended local transforms, before overlay, IK, and physics. A null target
    /// releases the base to the input pose. Durations up to 5 ms switch immediately.
    /// </summary>
    public void CrossFadeBase(VrmAnimationClip? clip, float fadeDurationSeconds = 0.25f, bool loop = true, float speed = 1f)
    {
        if (!float.IsFinite(fadeDurationSeconds) || !float.IsFinite(speed)) return;
        // Explicit base selection always takes ownership, even for the same clip.
        BaseAction = null;
        _sequence = null;
        _actionIdle = null;
        _plantDuringFade = null;
        _fadingActions = false;
        if (ReferenceEquals(clip, _baseClip))
        {
            _baseLoop = loop;
            _baseSpeed = speed;
            return;
        }

        ReplaceBase(clip, fadeDurationSeconds, loop, speed);
    }

    // Own no second playback clock. A second press deliberately restarts even a cached clip.
    internal void StartAction(CharacterAction action, VrmAnimationClip clip, VrmAnimationClip idle,
        float fadeSeconds, float speed, bool repeat, SeatedPose? seat, ActionStep[]? steps)
    {
        // Never force a planted stance on authored root motion. Only correct transitions
        // wholly between our own stationary gestures, including an interrupted stand-up.
        var fromAction = BaseAction.HasValue && (_crossFadeDuration == 0 || _fadingActions);
        var seated = BaseAction == CharacterAction.Sit || action == CharacterAction.Sit || _plantDuringFade is not null;
        BaseAction = action;
        _sequence = steps;
        _sequenceIndex = 0;
        _actionIdle = idle;
        ReplaceBase(clip, fadeSeconds, repeat || action == CharacterAction.Idle, speed);
        _fadingActions = _crossFadeDuration > 0 && fromAction;
        _plantDuringFade = _fadingActions && seated ? seat : null;
    }

    internal void SetActionRepeat(bool repeat)
    {
        if (BaseAction is null or CharacterAction.Idle) return;
        if (repeat) _sequence = null;
        _baseLoop = repeat;
    }

    private void ReplaceBase(VrmAnimationClip? clip, float fadeDurationSeconds, bool loop, float speed)
    {
        if (fadeDurationSeconds > 0.005f && (_baseClip is not null || _crossFadeDuration > 0f))
        {
            if (_crossFadeDuration == 0f)
            {
                _prevBaseClip = _baseClip;
                _prevBaseLoop = _baseLoop;
                _prevBaseTime = _baseTime;
                _prevBaseSpeed = _baseSpeed;
            }
            else if (_crossFadeElapsed > 0f)
            {
                // Swap buffers rather than retaining a chain of interrupted clips. Requests
                // before the next sample keep this same source, not an unseen destination.
                _blend!.FreezeLastSample();
                _prevBaseClip = null;
            }
            _crossFadeElapsed = 0f;
            _crossFadeDuration = fadeDurationSeconds;
        }
        else
        {
            EndFade();
        }

        _baseClip = clip;
        _baseLoop = loop;
        _baseTime = 0f;
        _baseSpeed = speed;
    }

    /// <summary>Plays a non-looping reaction/gesture clip on top of the base layer with smooth fade-in/out.</summary>
    public void PlayOverlayOneShot(
        VrmAnimationClip clip,
        float fadeInSeconds = 0.12f,
        float fadeOutSeconds = 0.20f,
        float speed = 1f,
        float weight = 1f)
    {
        ArgumentNullException.ThrowIfNull(clip);
        if (!float.IsFinite(fadeInSeconds) || !float.IsFinite(fadeOutSeconds) ||
            !float.IsFinite(speed) || !float.IsFinite(weight)) return;
        _overlayClip = clip;
        _overlayTime = 0f;
        _overlaySpeed = MathF.Max(0.05f, speed);
        _overlayFadeIn = MathF.Max(0f, fadeInSeconds);
        _overlayFadeOut = MathF.Max(0f, fadeOutSeconds);
        _overlayMaxWeight = Math.Clamp(weight, 0f, 1f);
    }

    public void StopOverlay() => _overlayClip = null;

    public void Clear()
    {
        _baseClip = null;
        BaseAction = null;
        _sequence = null;
        _actionIdle = null;
        _overlayClip = null;
        _blend = null;
        EndFade();
    }

    private void EndFade()
    {
        _prevBaseClip = null;
        _fadingActions = false;
        _plantDuringFade = null;
        _crossFadeDuration = 0f;
        _crossFadeElapsed = 0f;
    }

    /// <summary>Apply to a fresh input pose each step. Zero seconds re-evaluates without advancing.</summary>
    public void StepAndApply(AvatarPose pose, float deltaSeconds)
    {
        ArgumentNullException.ThrowIfNull(pose);
        if (!float.IsFinite(deltaSeconds) || deltaSeconds < 0f) return;

        // 1. Evaluate the two base tracks independently against the same input. Channels absent
        // from the destination smoothly return to the input instead of snapping one frame later.
        if (_blend is not null && !ReferenceEquals(_blend.Document, pose.Document))
        {
            _blend = null;
            if (_prevBaseClip is null) EndFade(); // A frozen node array cannot be retargeted.
        }
        if (_crossFadeDuration > 0f)
        {
            var nextElapsed = _crossFadeElapsed + deltaSeconds;
            if (!float.IsFinite(nextElapsed) || nextElapsed >= _crossFadeDuration)
                EndFade();
            else
                _crossFadeElapsed = nextElapsed;
        }
        if (_prevBaseClip is not null)
        {
            if (TryAdvanceTime(_prevBaseTime, deltaSeconds, _prevBaseSpeed, out var nextPrevTime))
                _prevBaseTime = nextPrevTime;
            _blend ??= new BaseBlend(pose.Document);
            _blend.SampleSource(pose, _prevBaseClip, _prevBaseTime, _prevBaseLoop);
        }
        if (_baseClip is not null)
        {
            if (TryAdvanceTime(_baseTime, deltaSeconds, _baseSpeed, out var nextBaseTime))
                _baseTime = nextBaseTime;
            if (_actionIdle is not null && _baseTime >= _baseClip.Duration) AdvanceAction(_baseClip, _actionIdle);
            AnimationSampler.SampleInto(pose, _baseClip, _baseTime, _baseLoop);
        }
        if (_crossFadeDuration > 0f)
            _blend!.Mix(pose, VrmMath.SmoothStep(0f, _crossFadeDuration, _crossFadeElapsed),
                ReferenceEquals(_baseClip?.SourceDocument, pose.Document) ? _plantDuringFade : null);

        // 2. Evaluate optional one-shot overlay layer.
        if (_overlayClip is not null)
        {
            if (TryAdvanceTime(_overlayTime, deltaSeconds, _overlaySpeed, out var nextOverlayTime))
                _overlayTime = nextOverlayTime;
            var duration = float.IsFinite(_overlayClip.Duration) ? MathF.Max(0.01f, _overlayClip.Duration) : 0.01f;
            if (_overlayTime >= duration)
            {
                _overlayClip = null;
                return;
            }

            var fadeIn = _overlayFadeIn > 1e-4f ? Math.Clamp(_overlayTime / _overlayFadeIn, 0f, 1f) : 1f;
            var remaining = duration - _overlayTime;
            var fadeOut = _overlayFadeOut > 1e-4f ? Math.Clamp(remaining / _overlayFadeOut, 0f, 1f) : 1f;
            var weight = MathF.Min(fadeIn, fadeOut) * _overlayMaxWeight;
            if (float.IsFinite(weight) && weight > 1e-4f)
                AnimationSampler.SampleInto(pose, _overlayClip, _overlayTime, loop: false, blendWeight: weight);
        }
    }

    // Gestures share the same starting/ending stance. Carry the excess simulation time
    // across boundaries, even when a single large mixer step crosses multiple actions.
    private void AdvanceAction(VrmAnimationClip current, VrmAnimationClip idle)
    {
        if (_baseLoop)
        {
            _baseTime %= current.Duration;
            return;
        }
        while (_baseTime >= current.Duration)
        {
            _baseTime -= current.Duration;
            if (_sequence is { } steps && ++_sequenceIndex < steps.Length)
            {
                var next = steps[_sequenceIndex];
                current = _baseClip = next.Clip;
                BaseAction = next.Action;
                continue;
            }
            _sequence = null;
            _baseTime = (float)((double)_baseTime / _baseSpeed % idle.Duration);
            _baseClip = idle;
            _baseSpeed = 1f;
            _baseLoop = true;
            BaseAction = CharacterAction.Idle;
            return;
        }
    }

    private static bool TryAdvanceTime(float time, float deltaSeconds, float speed, out float next)
    {
        next = time;
        if (!float.IsFinite(time) || !float.IsFinite(deltaSeconds) || !float.IsFinite(speed)) return false;
        var step = deltaSeconds * speed;
        if (!float.IsFinite(step)) return false;
        var candidate = time + step;
        if (!float.IsFinite(candidate)) return false;
        next = candidate;
        return true;
    }

    // Two reusable local TRS buffers per mixer, allocated only during a fade. Neither buffer
    // ever aliases the caller's pose, which later receives the overlay and runtime solvers.
    private sealed class BaseBlend(VrmDocument document)
    {
        public VrmDocument Document { get; } = document;
        private Local[] _source = new Local[document.Nodes.Count];
        private Local[] _mixed = new Local[document.Nodes.Count];

        private readonly string[] _names = document.Expressions.Keys.ToArray();
        private float[] _sourceFace = new float[document.Expressions.Count];
        private float[] _mixedFace = new float[document.Expressions.Count];
        private float[][] _sourceMorph = AllocateMorphBuffers(document);
        private float[][] _mixedMorph = AllocateMorphBuffers(document);

        private static float[][] AllocateMorphBuffers(VrmDocument doc) => doc.Meshes.Select(mesh =>
            new float[Math.Max(mesh.DefaultMorphWeights.Length,
                mesh.Primitives.Select(p => p.MorphTargets.Count).DefaultIfEmpty().Max())]).ToArray();

        public void FreezeLastSample()
        {
            (_source, _mixed) = (_mixed, _source);
            (_sourceFace, _mixedFace) = (_mixedFace, _sourceFace);
            (_sourceMorph, _mixedMorph) = (_mixedMorph, _sourceMorph);
        }

        private void ReadFace(AvatarPose pose, float[] face, float[][] morph)
        {
            for (int i = 0; i < face.Length; i++) face[i] = pose.GetAnimationExpressionWeight(_names[i]);
            for (int i = 0; i < morph.Length; i++)
            {
                if (morph[i].Length == 0) continue;
                Array.Clear(morph[i]);
                Document.Meshes[i].DefaultMorphWeights.CopyTo(morph[i], 0);
                pose.GetAnimationMorphWeights(i).CopyTo(morph[i]);
            }
        }

        private void WriteFace(AvatarPose pose, float[] face, float[][] morph)
        {
            for (int i = 0; i < face.Length; i++) pose.SetAnimationExpressionWeight(_names[i], face[i]);
            for (int i = 0; i < morph.Length; i++)
                if (morph[i].Length != 0) pose.SetAnimationMorphWeights(i, morph[i], 1f);
        }

        public void SampleSource(AvatarPose pose, VrmAnimationClip clip, float time, bool loop)
        {
            // While the source is live, the previous result can double as input scratch space.
            for (var i = 0; i < _mixed.Length; i++) _mixed[i] = Local.Read(pose, i);
            ReadFace(pose, _mixedFace, _mixedMorph);
            AnimationSampler.SampleInto(pose, clip, time, loop);
            ReadFace(pose, _sourceFace, _sourceMorph);
            WriteFace(pose, _mixedFace, _mixedMorph);
            for (var i = 0; i < _source.Length; i++)
            {
                _source[i] = Local.Read(pose, i);
                _mixed[i].Write(pose, i);
            }
        }

        public void Mix(AvatarPose pose, float weight, SeatedPose? plant)
        {
            if (!float.IsFinite(weight)) return;
            weight = Math.Clamp(weight, 0f, 1f);
            ReadFace(pose, _mixedFace, _mixedMorph);
            for (int i = 0; i < _mixedFace.Length; i++)
                _mixedFace[i] = float.Lerp(_sourceFace[i], _mixedFace[i], weight);
            for (int i = 0; i < _mixedMorph.Length; i++)
                for (int j = 0; j < _mixedMorph[i].Length; j++)
                    _mixedMorph[i][j] = float.Lerp(_sourceMorph[i][j], _mixedMorph[i][j], weight);
            WriteFace(pose, _mixedFace, _mixedMorph);
            for (var i = 0; i < _mixed.Length; i++)
            {
                var a = _source[i];
                var b = Local.Read(pose, i);
                var translation = a == b || weight == 0f
                    ? a.Translation
                    : Vector3.Lerp(a.Translation, b.Translation, weight);
                var rotation = a == b || weight == 0f
                    ? a.Rotation
                    : VrmMath.SafeNormalize(Quaternion.Slerp(a.Rotation, b.Rotation, weight));
                var scale = a == b || weight == 0f
                    ? a.Scale
                    : Vector3.Lerp(a.Scale, b.Scale, weight);
                if (!VrmMath.IsFinite(translation)) translation = VrmMath.IsFinite(a.Translation) ? a.Translation : Vector3.Zero;
                if (!VrmMath.IsRotation(rotation)) rotation = VrmMath.IsRotation(a.Rotation) ? a.Rotation : Quaternion.Identity;
                if (!VrmMath.IsFinite(scale)) scale = VrmMath.IsFinite(a.Scale) ? a.Scale : Vector3.One;
                _mixed[i] = new Local(translation, rotation, scale);
                _mixed[i].Write(pose, i);
            }
            if (plant is not null && pose.Document.TryGetHumanoidNode(HumanoidBone.Hips, out var hips))
            {
                plant.PlantDuringFade(pose);
                _mixed[hips] = Local.Read(pose, hips);
            }
        }

        private readonly record struct Local(Vector3 Translation, Quaternion Rotation, Vector3 Scale)
        {
            public static Local Read(AvatarPose pose, int i) =>
                new(pose.LocalTranslations[i], pose.LocalRotations[i], pose.LocalScales[i]);

            public void Write(AvatarPose pose, int i)
            {
                pose.LocalTranslations[i] = Translation;
                pose.LocalRotations[i] = Rotation;
                pose.LocalScales[i] = Scale;
            }
        }
    }
}

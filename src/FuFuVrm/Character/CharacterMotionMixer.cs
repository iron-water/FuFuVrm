namespace FuFuVrm;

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

    private VrmAnimationClip? _prevBaseClip;
    private bool _prevBaseLoop = true;
    private float _prevBaseTime;
    private float _prevBaseSpeed = 1f;
    private float _crossFadeElapsed;
    private float _crossFadeDuration;

    private VrmAnimationClip? _overlayClip;
    private float _overlayTime;
    private float _overlaySpeed = 1f;
    private float _overlayFadeIn;
    private float _overlayFadeOut;
    private float _overlayMaxWeight = 1f;

    public VrmAnimationClip? ActiveBaseClip => _baseClip;
    public VrmAnimationClip? ActiveOverlayClip => _overlayClip;
    public bool IsPlayingOverlay => _overlayClip is not null;

    /// <summary>Switches the looping base layer with smooth quaternion/vector crossfading.</summary>
    public void CrossFadeBase(VrmAnimationClip? clip, float fadeDurationSeconds = 0.25f, bool loop = true, float speed = 1f)
    {
        if (ReferenceEquals(clip, _baseClip))
        {
            _baseLoop = loop;
            _baseSpeed = speed;
            return;
        }

        if (_baseClip is not null && fadeDurationSeconds > 0.005f)
        {
            _prevBaseClip = _baseClip;
            _prevBaseLoop = _baseLoop;
            _prevBaseTime = _baseTime;
            _prevBaseSpeed = _baseSpeed;
            _crossFadeElapsed = 0f;
            _crossFadeDuration = fadeDurationSeconds;
        }
        else
        {
            _prevBaseClip = null;
            _crossFadeDuration = 0f;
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
        _prevBaseClip = null;
        _overlayClip = null;
        _crossFadeDuration = 0f;
    }

    public void StepAndApply(AvatarPose pose, float deltaSeconds)
    {
        if (deltaSeconds < 0f) return;

        // 1. Evaluate base layer (with crossfade from previous base clip if transitioning).
        if (_prevBaseClip is not null && _crossFadeDuration > 0f)
        {
            _prevBaseTime += deltaSeconds * _prevBaseSpeed;
            _baseTime += deltaSeconds * _baseSpeed;
            _crossFadeElapsed += deltaSeconds;
            var alpha = Math.Clamp(_crossFadeElapsed / _crossFadeDuration, 0f, 1f);
            var smooth = VrmMath.SmoothStep(0f, 1f, alpha);

            AnimationSampler.SampleInto(pose, _prevBaseClip, _prevBaseTime, _prevBaseLoop, blendWeight: 1f);
            if (_baseClip is not null)
                AnimationSampler.SampleInto(pose, _baseClip, _baseTime, _baseLoop, blendWeight: smooth);

            if (alpha >= 1f)
            {
                _prevBaseClip = null;
                _crossFadeDuration = 0f;
            }
        }
        else if (_baseClip is not null)
        {
            _baseTime += deltaSeconds * _baseSpeed;
            AnimationSampler.SampleInto(pose, _baseClip, _baseTime, _baseLoop, blendWeight: 1f);
        }

        // 2. Evaluate optional one-shot overlay layer.
        if (_overlayClip is not null)
        {
            _overlayTime += deltaSeconds * _overlaySpeed;
            var duration = MathF.Max(0.01f, _overlayClip.Duration);
            if (_overlayTime >= duration)
            {
                _overlayClip = null;
                return;
            }

            var fadeIn = _overlayFadeIn > 1e-4f ? Math.Clamp(_overlayTime / _overlayFadeIn, 0f, 1f) : 1f;
            var remaining = duration - _overlayTime;
            var fadeOut = _overlayFadeOut > 1e-4f ? Math.Clamp(remaining / _overlayFadeOut, 0f, 1f) : 1f;
            var weight = MathF.Min(fadeIn, fadeOut) * _overlayMaxWeight;
            if (weight > 1e-4f)
                AnimationSampler.SampleInto(pose, _overlayClip, _overlayTime, loop: false, blendWeight: weight);
        }
    }
}

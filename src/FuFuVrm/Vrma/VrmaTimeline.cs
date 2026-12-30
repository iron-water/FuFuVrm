using FuFuVrm;
using FuFuVrm.Spec;
using FuFuVrm.Humanoid;
using FuFuVrm.SpringBone;

namespace FuFuVrm.Vrma;

/// <summary>
/// Deterministic playback state for one <see cref="VrmaClip"/> (the clean-room stand-in for the
/// Unity Timeline / Animator pair that drives a VRMA clip).
/// <para>
/// The playhead is derived from a single accumulated value (<c>elapsed</c>, seconds × speed): it is
/// clamped into [0, Duration] or wrapped when <see cref="Loop"/> is set, so "advance k times by dt"
/// and "seek to Σdt" always land on the same time and therefore on the same pose.
/// </para>
/// </summary>
public sealed class VrmaTimeline
{
    private readonly VrmaClip _clip;
    private double _elapsed;
    private IReadOnlyDictionary<VrmaExpressionKey, Func<float>>? _expressionMap;

    public VrmaTimeline(VrmaClip clip, bool loop = false)
    {
        ArgumentNullException.ThrowIfNull(clip);
        _clip = clip;
        Loop = loop;
    }

    public VrmaClip Clip => _clip;

    /// <summary>When true the playhead wraps modulo the clip duration instead of clamping at the end.</summary>
    public bool Loop { get; set; }

    public bool IsPlaying { get; private set; }

    /// <summary>Playback rate multiplier applied to <see cref="Advance"/> (seconds of clip per second of wall time).</summary>
    public double Speed { get; set; } = 1.0;

    public double Duration => _clip.Duration;

    /// <summary>Raw accumulated time before clamping / wrapping (may be negative or &gt; Duration).</summary>
    public double Elapsed => _elapsed;

    /// <summary>Playhead in seconds: clamped into [0, Duration], or wrapped into [0, Duration) when looping.</summary>
    public double Time => Loop ? _clip.LoopTime(_elapsed) : _clip.ClampTime(_elapsed);

    /// <summary>True when a non-looping timeline has reached the end of the clip.</summary>
    public bool HasEnded => !Loop && _elapsed >= Duration;

    /// <summary>The pose at the current playhead (identical to <c>Clip.Sample(Time)</c>).</summary>
    public VrmaPose CurrentPose => _clip.Sample(Time);

    /// <summary>
    /// Key → weight getter view over the live playhead, mirroring Vrm10AnimationInstance.ExpressionMap
    /// (the getters read the weight at <see cref="Time"/>).
    /// </summary>
    public IReadOnlyDictionary<VrmaExpressionKey, Func<float>> ExpressionMap =>
        _expressionMap ??= _clip.CreateExpressionMap(() => Time);

    public void Play() => IsPlaying = true;

    public void Pause() => IsPlaying = false;

    /// <summary>Stops playback and rewinds to the start.</summary>
    public void Stop()
    {
        IsPlaying = false;
        _elapsed = 0.0;
    }

    /// <summary>Moves the playhead to <paramref name="time"/> (clamped / wrapped on read, playback state is kept).</summary>
    public void Seek(double time) => _elapsed = time;

    /// <summary>
    /// Advances the playhead by <paramref name="dt"/> seconds of wall time when playing
    /// (<c>elapsed += dt × Speed</c>) and returns the pose at the resulting time.
    /// </summary>
    public VrmaPose Advance(double dt)
    {
        if (IsPlaying)
        {
            _elapsed += dt * Speed;
        }

        return _clip.Sample(Time);
    }

    /// <summary>Returns the pose at the current playhead without advancing.</summary>
    public VrmaPose Sample() => _clip.Sample(Time);
}

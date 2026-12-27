namespace FuFuVrm;

/// <summary>
/// One observation of the host audio output's <em>actual</em> playback head for the current utterance.
/// </summary>
/// <param name="SamplePosition">
/// Samples actually consumed by the output device since the utterance stream started (not bytes queued or
/// written into a host buffer). May be a raw 32-bit counter; <see cref="SpeechPlaybackClock"/> unwraps it.
/// </param>
/// <param name="SampleRate">Sample rate of the playing stream in Hz; values &lt;= 0 make the head invalid.</param>
/// <param name="IsRunning">True while the device is actively consuming samples; false when paused/drained/stopped.</param>
/// <param name="HostSeconds">Optional host clock in seconds (used only to measure stall duration); NaN when unavailable.</param>
public readonly record struct SpeechPlaybackHead(
    long SamplePosition,
    int SampleRate,
    bool IsRunning,
    double HostSeconds = double.NaN)
{
    /// <summary>True when the observation can be used to advance the playback timeline.</summary>
    public bool IsValid => SampleRate > 0 && SamplePosition >= 0;

    /// <summary>Raw head position converted to seconds using <see cref="SampleRate"/>.</summary>
    public double Seconds => IsValid ? SamplePosition / (double)SampleRate : 0d;
}

/// <summary>
/// Host audio adapter contract for speech lip-sync. Implement this over waveOut / WASAPI / SDL / ALSA / CoreAudio
/// and let <see cref="LipSyncController.SyncPlayback(ISpeechPlaybackSource)"/> poll the actual device playback
/// head so visemes follow the audio timeline instead of the render frame count.
/// </summary>
/// <remarks>
/// Implementations must be cheap, non-blocking and thread-safe: the render thread calls this on every frame.
/// Return <c>false</c> when no stream is active or the device cannot report a position (the controller then
/// simply ignores that call and keeps using its last known timeline).
/// </remarks>
public interface ISpeechPlaybackSource
{
    /// <summary>Reads the latest actual playback head; returns false when unavailable.</summary>
    bool TryGetPlaybackHead(out SpeechPlaybackHead head);
}

/// <summary>Outcome of one <see cref="SpeechPlaybackClock"/> observation or seek.</summary>
/// <param name="HasPosition">False when the input was invalid and the clock ignored it.</param>
/// <param name="PositionSeconds">Monotonic playback time in seconds (only an explicit seek may move it back).</param>
/// <param name="DeltaSeconds">Forward advance contributed by this observation (0 for the first observation, rebases and holds).</param>
/// <param name="Advanced">True when <paramref name="DeltaSeconds"/> is greater than zero.</param>
/// <param name="Jumped">True for an explicit <see cref="SpeechPlaybackClock.Seek"/> (timeline splice).</param>
/// <param name="SourceDiscontinuity">True when the raw counter went backwards or the sample rate changed and the clock rebased.</param>
/// <param name="BackwardAnomaly">True when the raw sample counter went backwards without a wrap.</param>
/// <param name="WrapDetected">True when a 32-bit counter wrap was unwrapped into forward samples.</param>
public readonly record struct SpeechClockAdvance(
    bool HasPosition,
    double PositionSeconds,
    double DeltaSeconds,
    bool Advanced,
    bool Jumped,
    bool SourceDiscontinuity,
    bool BackwardAnomaly,
    bool WrapDetected)
{
    /// <summary>An ignored observation (invalid head or invalid seek).</summary>
    public static SpeechClockAdvance None => default;
}

/// <summary>
/// Maps raw device sample counters (sample position / sample rate) to a monotonic playback timeline.
/// </summary>
/// <remarks>
/// Within a continuous stream the mapping is strictly monotonic: a backwards counter without a 32-bit wrap is
/// held at the previous position and reported as <see cref="SpeechClockAdvance.BackwardAnomaly"/> /
/// <see cref="SpeechClockAdvance.SourceDiscontinuity"/>; the raw baseline is rebound so later forward progress
/// resumes from the held position (a restarted stream cannot rewind the timeline). A sample-rate change also
/// rebases without moving the timeline. Only an explicit <see cref="Seek"/> may splice the timeline and is
/// always reported with <see cref="SpeechClockAdvance.Jumped"/>.
/// </remarks>
public sealed class SpeechPlaybackClock
{
    private const long CounterWrap = 1L << 32;
    private const long WrapThreshold = 1L << 31;

    private bool _hasObservation;
    private bool _needsRebase;
    private int _sampleRate;
    private long _lastRaw;
    private double _positionSeconds;

    /// <summary>True once an observation or seek has established a timeline position.</summary>
    public bool HasObservation => _hasObservation;

    /// <summary>Sample rate of the last accepted observation (0 before the first one).</summary>
    public int SampleRate => _sampleRate;

    /// <summary>Last accepted raw sample counter value.</summary>
    public long LastRawSamplePosition => _lastRaw;

    /// <summary>Current monotonic playback position in seconds.</summary>
    public double PositionSeconds => _positionSeconds;

    public long ObservationCount { get; private set; }
    public long InvalidObservationCount { get; private set; }
    public long BackwardAnomalyCount { get; private set; }
    public long RateChangeCount { get; private set; }
    public long WrapCount { get; private set; }
    public long SeekCount { get; private set; }

    /// <summary>Clears the observation state and timeline position; cumulative counters are kept.</summary>
    public void Reset()
    {
        _hasObservation = false;
        _needsRebase = false;
        _sampleRate = 0;
        _lastRaw = 0;
        _positionSeconds = 0d;
    }

    /// <summary>Feeds one device observation and returns the monotonic timeline update.</summary>
    public SpeechClockAdvance Observe(in SpeechPlaybackHead head)
    {
        if (!head.IsValid)
        {
            InvalidObservationCount++;
            return SpeechClockAdvance.None;
        }

        ObservationCount++;

        if (!_hasObservation)
        {
            _hasObservation = true;
            _needsRebase = false;
            _sampleRate = head.SampleRate;
            _lastRaw = head.SamplePosition;
            _positionSeconds = head.SamplePosition / (double)head.SampleRate;
            return new SpeechClockAdvance(true, _positionSeconds, 0d, false, false, false, false, false);
        }

        if (_needsRebase)
        {
            // First observation after an explicit seek: re-establish the raw counter baseline.
            _needsRebase = false;
            _sampleRate = head.SampleRate;
            _lastRaw = head.SamplePosition;
            return new SpeechClockAdvance(true, _positionSeconds, 0d, false, false, false, false, false);
        }

        if (head.SampleRate != _sampleRate)
        {
            // The raw counter cannot be mapped across a format change: hold time and rebase.
            RateChangeCount++;
            _sampleRate = head.SampleRate;
            _lastRaw = head.SamplePosition;
            return new SpeechClockAdvance(true, _positionSeconds, 0d, false, false, true, false, false);
        }

        var raw = head.SamplePosition;
        if (raw >= _lastRaw)
        {
            var deltaSamples = raw - _lastRaw;
            _lastRaw = raw;
            if (deltaSamples == 0)
                return new SpeechClockAdvance(true, _positionSeconds, 0d, false, false, false, false, false);

            var deltaSeconds = deltaSamples / (double)_sampleRate;
            _positionSeconds += deltaSeconds;
            return new SpeechClockAdvance(true, _positionSeconds, deltaSeconds, true, false, false, false, false);
        }

        if (_lastRaw < CounterWrap && _lastRaw - raw > WrapThreshold)
        {
            // 32-bit device counter wrap (e.g. waveOut TIME_SAMPLES): unwrap into forward samples.
            WrapCount++;
            var wrappedDelta = (CounterWrap - _lastRaw) + raw;
            _lastRaw = raw;
            var deltaSeconds = wrappedDelta / (double)_sampleRate;
            _positionSeconds += deltaSeconds;
            return new SpeechClockAdvance(true, _positionSeconds, deltaSeconds, true, false, false, false, true);
        }

        // Raw counter went backwards without a wrap: hold the monotonic timeline and rebind the baseline.
        BackwardAnomalyCount++;
        _lastRaw = raw;
        return new SpeechClockAdvance(true, _positionSeconds, 0d, false, false, true, true, false);
    }

    /// <summary>
    /// Splices the timeline to an absolute position in seconds (explicit seek). The next observation only
    /// re-establishes the raw counter baseline; forward progress resumes from the seeked position.
    /// </summary>
    public SpeechClockAdvance Seek(double seconds)
    {
        if (!double.IsFinite(seconds) || seconds < 0d)
        {
            InvalidObservationCount++;
            return SpeechClockAdvance.None;
        }

        SeekCount++;
        _positionSeconds = seconds;
        _hasObservation = true;
        _needsRebase = true;
        return new SpeechClockAdvance(true, _positionSeconds, 0d, false, true, false, false, false);
    }
}

/// <summary>Playback state of the active viseme track utterance (legacy RMS/text fallback is tracked by IsSpeaking).</summary>
public enum SpeechPlaybackState
{
    /// <summary>No track utterance is active (or it was stopped/cancelled).</summary>
    Idle = 0,

    /// <summary>A track utterance is active and its head/time is advancing.</summary>
    Playing = 1,

    /// <summary>The device stopped consuming samples (underrun) while the utterance still has pending events.</summary>
    Stalled = 2,

    /// <summary>The utterance reached its end (or the host reported playback end); the mouth now rests.</summary>
    Completed = 3
}

/// <summary>Snapshot of <see cref="LipSyncController"/> speech timing, drops and measurement counters.</summary>
public readonly record struct SpeechTelemetry(
    int CurrentUtteranceId,
    SpeechPlaybackState State,
    bool HasExternalClock,
    double PlaybackSeconds,
    double FrameClockSeconds,
    double DriftSeconds,
    double MaxAbsDriftSeconds,
    long SyncCount,
    long FrameStepCount,
    long UtteranceCount,
    long CancelledUtteranceCount,
    long CompletedUtteranceCount,
    long SeekCount,
    long BackwardAnomalyCount,
    long SourceDiscontinuityCount,
    long UnderrunCount,
    long UnderrunRecoveryCount,
    double UnderrunSeconds,
    double MaxUnderrunSeconds,
    long LateSubmitCount,
    double MaxLateSubmitSeconds,
    long EventsTotal,
    long EventsApplied,
    long EventsDroppedLate,
    long EventsDroppedByJump,
    long EventsMissed,
    long EventsDroppedByCancel,
    long EventsDroppedAtEnd,
    int EventDeviationSampleCount,
    double EventDeviationP50Seconds,
    double EventDeviationP95Seconds,
    double EventDeviationMaxSeconds,
    long NonFiniteInputsIgnored,
    long InvalidPlaybackHeadCount);

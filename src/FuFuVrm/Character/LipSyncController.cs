namespace FuFuVrm;

/// <summary>
/// Dual-mode real-time lip-sync driver for desktop bots, TTS companions, and voice/text dialogue.
/// <para>Fallback modes (kept compatible with earlier hosts):</para>
/// <list type="number">
/// <item><description>Audio-driven via raw PCM sample RMS (<see cref="PushAudioSamples"/>) or direct amplitude (<see cref="SetAudioAmplitude"/>).</description></item>
/// <item><description>Text-stream-driven via chat/LLM token chunks (<see cref="FeedTextChunk"/>); rule-based vowel
/// distribution only, not aligned to any audio.</description></item>
/// </list>
/// <para>Track mode (non-neural, no ASR):</para>
/// <list type="number">
/// <item><description>Timed Chinese viseme track (<see cref="PlayTrack"/>) with time + pinyin-final annotations
/// (see <see cref="SpeechVisemeTrack"/>); vowels are mapped to VRM morph keys aa/ih/ou/ee/oh.</description></item>
/// <item><description>The track timeline is driven by the host device's actual playback head
/// (<see cref="SyncPlayback(in SpeechPlaybackHead)"/>, samples consumed / sample rate, monotonic), so mouth shapes
/// advance independently of how many render frames ran. <see cref="Step"/> only smooths toward the viseme sampled
/// at the already-synced playback time while an external clock is attached.</description></item>
/// <item><description>Without a synced device head, <see cref="Step"/> advances the track timeline itself (hosts
/// without an audio device, or tests). Legacy <see cref="CopyTo"/>, <see cref="Step"/> and
/// <see cref="StopSpeaking"/> keep their original signatures.</description></item>
/// </list>
/// <para>Stopping / feedback contract:</para>
/// <list type="bullet">
/// <item><description><see cref="StopSpeaking"/> (or <see cref="CancelUtterance"/>) cancels the active track, clears
/// the playback clock and invalidates the utterance id; later <see cref="SyncPlayback(in SpeechPlaybackHead)"/> calls
/// return <see cref="SpeechClockAdvance.None"/> and can never resurrect a cancelled turn.</description></item>
/// <item><description>Reaching the track end (or <see cref="NotifyPlaybackEnded"/>) moves <see cref="PlaybackState"/>
/// to <see cref="SpeechPlaybackState.Completed"/>; <see cref="ActiveTrack"/> stays queryable until replaced or stopped.
/// On <c>Completed</c>/<c>Stalled</c> the mouth target is rest and decays with <see cref="ReleaseSharpness"/>.</description></item>
/// <item><description>Seeks/jumps (<see cref="NotifySeek"/>, implicit jump above
/// <see cref="ImplicitJumpThresholdSeconds"/>, raw counter discontinuities) snap the vowel weights to the viseme at the
/// resynced time so no stale mouth shape lingers; skipped events are counted in <see cref="SpeechTelemetry"/>.</description></item>
/// <item><description>While a track is active it owns the mouth: <see cref="FeedTextChunk"/>, <see cref="PushAudioSamples"/>
/// and <see cref="SetAudioAmplitude"/> are ignored; <see cref="StopSpeaking"/> restores the RMS/text fallback.</description></item>
/// </list>
/// </remarks>
public sealed class LipSyncController
{
    /// <summary>First head observation later than first event start + this tolerance counts as a late track submission.</summary>
    public const double LateSubmitToleranceSeconds = 0.05;

    /// <summary>Host-clock advance without any sample movement that is treated as a device stall (underrun).</summary>
    public const double StallHostAdvanceSeconds = 0.05;

    /// <summary>Upper bound of stored event-deviation samples used for P50/P95 telemetry.</summary>
    public const int MaxDeviationSamples = 512;

    private const float DefaultAttackSharpness = 26f;
    private const float DefaultReleaseSharpness = 14f;

    private enum TrackTimeChange
    {
        Advance,
        FirstSync,
        Seek
    }

    // Legacy fallback state (RMS amplitude + streaming text syllables).
    private readonly Queue<(string Vowel, float Duration, float Strength)> _syllables = new();
    private string _currentVowel = "aa";
    private float _syllableTime;
    private float _syllableDuration;
    private float _syllableStrength;
    private float _audioEnvelope;
    private float _aa;
    private float _ih;
    private float _ou;
    private float _ee;
    private float _oh;

    // Track playback state.
    private readonly SpeechPlaybackClock _clock = new();
    private SpeechVisemeTrack? _track;
    private SpeechPlaybackState _state = SpeechPlaybackState.Idle;
    private bool[] _eventApplied = [];
    private bool[] _eventDropped = [];
    private double _trackTime;
    private bool _externalClock;
    private bool _hadHeadSync;
    private bool _snapPending;
    private int _utteranceSeq;
    private int _currentUtteranceId;
    private double _frameClockSeconds;
    private double _lastSyncHostSeconds = double.NaN;
    private double _stationaryHostSeconds;
    private bool _stallUseHostTime;
    private double _stallEpisodeSeconds;

    // Telemetry counters (cumulative until ResetTelemetry).
    private long _syncCount;
    private long _frameStepCount;
    private long _utteranceCount;
    private long _cancelledUtteranceCount;
    private long _completedUtteranceCount;
    private long _seekCount;
    private long _backwardAnomalyCount;
    private long _sourceDiscontinuityCount;
    private long _underrunCount;
    private long _underrunRecoveryCount;
    private double _underrunSeconds;
    private double _maxUnderrunSeconds;
    private long _lateSubmitCount;
    private double _maxLateSubmitSeconds;
    private long _eventsTotal;
    private long _eventsApplied;
    private long _eventsDroppedLate;
    private long _eventsDroppedByJump;
    private long _eventsMissed;
    private long _eventsDroppedByCancel;
    private long _eventsDroppedAtEnd;
    private long _nonFiniteInputsIgnored;
    private long _invalidHeadCount;
    private double _maxAbsDriftSeconds;
    private double _eventDeviationMax;
    private readonly List<double> _eventDeviations = new();
    private int _deviationCursor;

    public float AttackSharpness { get; set; } = DefaultAttackSharpness;
    public float ReleaseSharpness { get; set; } = DefaultReleaseSharpness;
    public float MaxOpenWeight { get; set; } = 0.92f;

    /// <summary>
    /// Forward device-head advance (seconds) larger than this is treated as an implicit jump resync instead of
    /// ordinary playback progress. Explicit seeks use <see cref="NotifySeek"/>.
    /// </summary>
    public double ImplicitJumpThresholdSeconds { get; set; } = 0.5d;

    /// <summary>
    /// True while any speech is active: legacy RMS envelope, queued text syllables, or an active track utterance.
    /// </summary>
    public bool IsSpeaking =>
        _audioEnvelope > 0.03f
        || _syllableDuration > 0f
        || _syllables.Count > 0
        || (_track is not null && _state is SpeechPlaybackState.Playing or SpeechPlaybackState.Stalled);

    /// <summary>Current track utterance state (Idle when no track is active).</summary>
    public SpeechPlaybackState PlaybackState => _state;

    /// <summary>The active (or last completed) viseme track, or null after StopSpeaking.</summary>
    public SpeechVisemeTrack? ActiveTrack => _track;

    /// <summary>Id of the current track utterance; 0 when none is active. Ids are never reused.</summary>
    public int CurrentUtteranceId => _currentUtteranceId;

    /// <summary>Current monotonic playback time in seconds (device-head derived when an external clock is attached).</summary>
    public double PlaybackSeconds => _trackTime;

    /// <summary>True once a playback head (or seek) has attached track time to the device timeline.</summary>
    public bool UsesExternalPlaybackClock => _externalClock;

    /// <summary>Largest of the five damped vowel weights.</summary>
    public float CurrentOpenness
    {
        get
        {
            var open = MathF.Max(_aa, MathF.Max(_ih, MathF.Max(_ou, MathF.Max(_ee, _oh))));
            return float.IsFinite(open) ? Math.Clamp(open, 0f, 1f) : 0f;
        }
    }

    /// <summary>Snapshot of speech timing, event accounting, underrun and drift/deviations measurements.</summary>
    public SpeechTelemetry Telemetry => CaptureTelemetry();

    /// <summary>Clears cumulative telemetry counters and stored deviation samples; playback state is kept.</summary>
    public void ResetTelemetry()
    {
        _syncCount = 0;
        _frameStepCount = 0;
        _utteranceCount = 0;
        _cancelledUtteranceCount = 0;
        _completedUtteranceCount = 0;
        _seekCount = 0;
        _backwardAnomalyCount = 0;
        _sourceDiscontinuityCount = 0;
        _underrunCount = 0;
        _underrunRecoveryCount = 0;
        _underrunSeconds = 0d;
        _maxUnderrunSeconds = 0d;
        _lateSubmitCount = 0;
        _maxLateSubmitSeconds = 0d;
        _eventsTotal = 0;
        _eventsApplied = 0;
        _eventsDroppedLate = 0;
        _eventsDroppedByJump = 0;
        _eventsMissed = 0;
        _eventsDroppedByCancel = 0;
        _eventsDroppedAtEnd = 0;
        _nonFiniteInputsIgnored = 0;
        _invalidHeadCount = 0;
        _maxAbsDriftSeconds = 0d;
        _eventDeviationMax = 0d;
        _eventDeviations.Clear();
        _deviationCursor = 0;
    }

    // ---------------------------------------------------------------- legacy fallback inputs

    /// <summary>
    /// Drives lip-sync from raw normalized PCM samples in [-1, +1]. Non-finite samples are treated as silence
    /// and counted in telemetry instead of poisoning the envelope. Ignored while a viseme track is active.
    /// </summary>
    public void PushAudioSamples(ReadOnlySpan<float> samples, float gain = 3.2f)
    {
        if (samples.IsEmpty || _track is not null) return;
        if (!float.IsFinite(gain))
        {
            _nonFiniteInputsIgnored++;
            return;
        }

        double sumSq = 0d;
        var invalid = 0;
        for (var i = 0; i < samples.Length; i++)
        {
            var s = samples[i];
            if (!float.IsFinite(s))
            {
                invalid++;
                continue;
            }
            sumSq += s * s;
        }
        if (invalid > 0) _nonFiniteInputsIgnored += invalid;

        var rms = MathF.Sqrt((float)(sumSq / samples.Length));
        var scaled = rms * gain;
        if (!float.IsFinite(scaled)) scaled = rms > 0f ? 1f : 0f;
        _audioEnvelope = Math.Clamp(scaled, 0f, 1f);
    }

    /// <summary>
    /// Drives lip-sync directly from an external normalized volume envelope [0..1].
    /// Non-finite values are ignored (the previous envelope is kept) and counted in telemetry.
    /// </summary>
    public void SetAudioAmplitude(float amplitude)
    {
        if (_track is not null) return;
        if (!float.IsFinite(amplitude))
        {
            _nonFiniteInputsIgnored++;
            return;
        }
        _audioEnvelope = Math.Clamp(amplitude, 0f, 1f);
    }

    /// <summary>
    /// Enqueues natural vowel visemes from a streaming chat/LLM text chunk so a bot avatar visibly speaks while
    /// streaming replies without requiring audio output. This is a rule-based text fallback, not phoneme timing.
    /// Ignored while a viseme track is active.
    /// </summary>
    public void FeedTextChunk(ReadOnlySpan<char> text)
    {
        if (_track is not null) return;

        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (char.IsWhiteSpace(ch)) continue;

            if (ch is '.' or '!' or '?' or '。' or '！' or '？' or ',' or '，' or '、' or ';' or '；')
            {
                EnqueueCapped("rest", 0.09f, 0f);
                continue;
            }

            var vowel = MapCharToVowel(ch);
            if (vowel is not null)
                EnqueueCapped(vowel, 0.085f, 0.78f);
        }
    }

    // ---------------------------------------------------------------- track playback

    /// <summary>
    /// Starts a timed viseme track utterance. Cancels any active track/legacy speech, resets the playback clock and
    /// returns the new utterance id (see <see cref="CancelUtterance"/> and <see cref="CancelUtterance"/> id checks).
    /// </summary>
    public int PlayTrack(SpeechVisemeTrack track)
    {
        ArgumentNullException.ThrowIfNull(track);
        if (track.Count == 0)
            throw new ArgumentException("A viseme track must contain at least one event.", nameof(track));

        CancelActiveTrack();

        _syllables.Clear();
        _syllableDuration = 0f;
        _syllableStrength = 0f;
        _audioEnvelope = 0f;

        _utteranceSeq++;
        _currentUtteranceId = _utteranceSeq;
        _utteranceCount++;
        _track = track;
        _state = SpeechPlaybackState.Playing;
        _eventApplied = new bool[track.Count];
        _eventDropped = new bool[track.Count];
        _eventsTotal += track.Count;
        _trackTime = 0d;
        _externalClock = false;
        _hadHeadSync = false;
        _snapPending = true;
        _lastSyncHostSeconds = double.NaN;
        _stationaryHostSeconds = 0d;
        _stallUseHostTime = false;
        _stallEpisodeSeconds = 0d;
        _frameClockSeconds = 0d;
        _clock.Reset();
        return _currentUtteranceId;
    }

    /// <summary>
    /// Cancels the utterance only when <paramref name="utteranceId"/> is still the current one. Stale ids are
    /// rejected (returns false) so delayed callbacks cannot cancel or revive a newer turn.
    /// </summary>
    public bool CancelUtterance(int utteranceId)
    {
        if (utteranceId <= 0 || _track is null || utteranceId != _currentUtteranceId) return false;
        StopSpeaking();
        return true;
    }

    /// <summary>
    /// Stops all speech (track and legacy fallback): cancels the active utterance, drops its unapplied events,
    /// resets the playback clock and invalidates the utterance id. Keeps the legacy damped mouth closure.
    /// </summary>
    public void StopSpeaking()
    {
        CancelActiveTrack();

        _syllables.Clear();
        _syllableDuration = 0f;
        _syllableStrength = 0f;
        _audioEnvelope = 0f;

        // Next utterance gets a fresh id; ids handed to cancelled turns never match again.
        _utteranceSeq++;
    }

    /// <summary>Polls a host audio adapter and feeds its actual playback head into the active track.</summary>
    public SpeechClockAdvance SyncPlayback(ISpeechPlaybackSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return source.TryGetPlaybackHead(out var head) ? SyncPlayback(head) : SpeechClockAdvance.None;
    }

    /// <summary>
    /// Feeds the device's actual playback head (samples consumed / sample rate) into the active track.
    /// The track time follows the monotonic clock immediately, independent of render <see cref="Step"/> calls.
    /// </summary>
    public SpeechClockAdvance SyncPlayback(in SpeechPlaybackHead head)
    {
        if (!head.IsValid)
        {
            _invalidHeadCount++;
            return SpeechClockAdvance.None;
        }

        // No active utterance: stale heads never resurrect a stopped/completed-but-stopped turn.
        if (_track is null) return SpeechClockAdvance.None;

        _syncCount++;
        var hostSeconds = double.IsFinite(head.HostSeconds) ? head.HostSeconds : double.NaN;
        var hostDelta = double.IsFinite(hostSeconds) && double.IsFinite(_lastSyncHostSeconds)
            ? hostSeconds - _lastSyncHostSeconds
            : double.NaN;
        if (double.IsFinite(hostDelta) && hostDelta < 0d) hostDelta = double.NaN;
        _lastSyncHostSeconds = hostSeconds;

        var advance = _clock.Observe(head);
        if (!advance.HasPosition) return advance;

        var firstSync = !_hadHeadSync;
        if (firstSync)
        {
            _hadHeadSync = true;
            _externalClock = true;
            RecordLateSubmission(advance.PositionSeconds);
            SetTrackTime(advance.PositionSeconds, TrackTimeChange.FirstSync);
            _snapPending = true;
        }
        else if (advance.Jumped)
        {
            _seekCount++;
            SetTrackTime(advance.PositionSeconds, TrackTimeChange.Seek);
            _snapPending = true;
        }
        else if (advance.SourceDiscontinuity)
        {
            _sourceDiscontinuityCount++;
            if (advance.BackwardAnomaly) _backwardAnomalyCount++;
            // The monotonic timeline was held: resync the mouth to the viseme at the held time.
            _snapPending = true;
        }
        else if (advance.Advanced)
        {
            if (advance.DeltaSeconds > ImplicitJumpThresholdSeconds)
            {
                _seekCount++;
                SetTrackTime(advance.PositionSeconds, TrackTimeChange.Seek);
                _snapPending = true;
            }
            else
            {
                SetTrackTime(advance.PositionSeconds, TrackTimeChange.Advance);
            }
        }

        UpdatePlaybackStateAfterHead(head, hostSeconds, hostDelta, firstSync, advance);
        SampleDrift();
        return advance;
    }

    /// <summary>
    /// Splices the speech timeline to <paramref name="seconds"/> (explicit seek/jump): rebases the sample clock,
    /// snaps the mouth to the viseme at the new time, drops forward-skipped events and re-arms events after a
    /// backward seek so the utterance can be replayed. Returns false for non-finite/negative values.
    /// </summary>
    public bool NotifySeek(double seconds)
    {
        if (!double.IsFinite(seconds) || seconds < 0d)
        {
            if (!double.IsFinite(seconds)) _nonFiniteInputsIgnored++;
            return false;
        }

        var advance = _clock.Seek(seconds);
        if (!advance.HasPosition) return false;
        if (_track is null) return true;

        _seekCount++;
        _lastSyncHostSeconds = double.NaN;
        _stationaryHostSeconds = 0d;
        _hadHeadSync = true;
        _externalClock = true;
        _snapPending = true;
        if (_state == SpeechPlaybackState.Stalled)
        {
            _state = SpeechPlaybackState.Playing;
            _underrunRecoveryCount++;
            FinalizeStallEpisode();
        }
        SetTrackTime(seconds, TrackTimeChange.Seek);
        return true;
    }

    /// <summary>
    /// Marks the current track utterance as finished because the host's audio playback ended (naturally or
    /// pre-empted). Remaining unapplied events are counted as dropped at end and the mouth returns to rest.
    /// </summary>
    public void NotifyPlaybackEnded()
    {
        if (_track is null) return;
        if (_state is not (SpeechPlaybackState.Playing or SpeechPlaybackState.Stalled)) return;

        for (var i = 0; i < _track.Count; i++)
        {
            if (_eventApplied[i] || _eventDropped[i]) continue;
            _eventDropped[i] = true;
            _eventsDroppedAtEnd++;
        }

        _state = SpeechPlaybackState.Completed;
        _completedUtteranceCount++;
        FinalizeStallEpisode();
    }

    /// <summary>
    /// Marks the stream as stalled (underrun) for adapters that detect buffer starvation themselves while the
    /// device still reports running. Subsequent <see cref="Step"/> calls accumulate stalled seconds until the
    /// next advancing <see cref="SyncPlayback(in SpeechPlaybackHead)"/> recovers playback.
    /// </summary>
    public void NotifyStreamStalled()
    {
        if (_track is null || _state != SpeechPlaybackState.Playing) return;
        _state = SpeechPlaybackState.Stalled;
        _underrunCount++;
        _stallEpisodeSeconds = 0d;
        _stallUseHostTime = false;
    }

    // ---------------------------------------------------------------- rendering step

    /// <summary>
    /// Advances mouth smoothing by one render frame (<paramref name="deltaSeconds"/>) and reports per-frame
    /// targets to the five damped vowel channels. In legacy mode it advances the text syllable queue and decays
    /// the RMS envelope; in external-clock track mode it never advances the track timeline. Non-finite or
    /// non-positive deltas are ignored and counted instead of corrupting the weights.
    /// </summary>
    public void Step(float deltaSeconds)
    {
        if (!float.IsFinite(deltaSeconds) || deltaSeconds <= 0f)
        {
            if (!float.IsFinite(deltaSeconds)) _nonFiniteInputsIgnored++;
            return;
        }

        _frameStepCount++;

        // The RMS envelope always decays while frames are consumed (legacy fallback owns the mouth only without a track).
        _audioEnvelope = MathF.Max(0f, _audioEnvelope - deltaSeconds * 3.8f);
        if (!float.IsFinite(_audioEnvelope)) _audioEnvelope = 0f;

        if (_track is null)
        {
            StepLegacy(deltaSeconds);
            return;
        }

        StepTrack(deltaSeconds);
    }

    /// <summary>Merges the current five vowel weights into an expression target map and resolves aliases.</summary>
    public void CopyTo(Dictionary<string, float> targets, Func<string, string> aliasResolver)
    {
        Merge(targets, aliasResolver("aa"), _aa);
        Merge(targets, aliasResolver("ih"), _ih);
        Merge(targets, aliasResolver("ou"), _ou);
        Merge(targets, aliasResolver("ee"), _ee);
        Merge(targets, aliasResolver("oh"), _oh);
    }

    private void StepLegacy(float deltaSeconds)
    {
        // Advance text-stream syllable queue.
        if (_syllableDuration > 0f)
        {
            _syllableTime += deltaSeconds;
            if (_syllableTime >= _syllableDuration)
            {
                _syllableDuration = 0f;
                _syllableStrength = 0f;
            }
        }

        if (_syllableDuration <= 0f && _syllables.Count > 0)
        {
            var next = _syllables.Dequeue();
            _currentVowel = next.Vowel;
            _syllableDuration = next.Duration;
            _syllableStrength = next.Strength;
            _syllableTime = 0f;
        }

        var tAa = 0f;
        var tIh = 0f;
        var tOu = 0f;
        var tEe = 0f;
        var tOh = 0f;

        if (_audioEnvelope > 0.01f)
        {
            var open = MathF.Min(MaxOpenWeightCap, _audioEnvelope);
            tAa = open;
            tOh = open * 0.25f;
        }
        else if (_syllableDuration > 0f && _syllableStrength > 0.01f)
        {
            var phase = Math.Clamp(_syllableTime / _syllableDuration, 0f, 1f);
            var bell = MathF.Sin(phase * MathF.PI);
            var open = MathF.Min(MaxOpenWeightCap, bell * _syllableStrength);
            switch (_currentVowel)
            {
                case "aa": tAa = open; break;
                case "ih": tIh = open; tAa = open * 0.25f; break;
                case "ou": tOu = open; tAa = open * 0.20f; break;
                case "ee": tEe = open; tAa = open * 0.30f; break;
                case "oh": tOh = open; tAa = open * 0.35f; break;
            }
        }

        ApplyTargets(tAa, tIh, tOu, tEe, tOh, deltaSeconds);
    }

    private void StepTrack(float deltaSeconds)
    {
        var track = _track!;

        if (_externalClock)
        {
            // Timeline comes from the device playback head; frames only add render-time drift measurement.
            if (_state is SpeechPlaybackState.Playing or SpeechPlaybackState.Stalled)
                _frameClockSeconds += deltaSeconds;
        }
        else if (_state == SpeechPlaybackState.Playing)
        {
            // No device head attached yet: fall back to an internal frame-driven timeline.
            SetTrackTime(_trackTime + deltaSeconds, TrackTimeChange.Advance);
            _frameClockSeconds = _trackTime;
        }

        if (_state == SpeechPlaybackState.Stalled && !_stallUseHostTime)
            AccumulateStallSeconds(deltaSeconds);

        var tAa = 0f;
        var tIh = 0f;
        var tOu = 0f;
        var tEe = 0f;
        var tOh = 0f;

        if (_state == SpeechPlaybackState.Playing)
        {
            var sample = track.Sample(_trackTime);
            if (sample.Active)
            {
                var open = MathF.Min(MaxOpenWeightCap, MathF.Max(0f, sample.Openness));
                switch (sample.Vowel)
                {
                    case SpeechPinyin.VowelAa: tAa = open; break;
                    case SpeechPinyin.VowelIh: tIh = open; break;
                    case SpeechPinyin.VowelOu: tOu = open; break;
                    case SpeechPinyin.VowelEe: tEe = open; break;
                    case SpeechPinyin.VowelOh: tOh = open; break;
                }
            }
        }

        ApplyTargets(tAa, tIh, tOu, tEe, tOh, deltaSeconds);
    }

    private void ApplyTargets(float tAa, float tIh, float tOu, float tEe, float tOh, float deltaSeconds)
    {
        tAa = SanitizeWeight(tAa);
        tIh = SanitizeWeight(tIh);
        tOu = SanitizeWeight(tOu);
        tEe = SanitizeWeight(tEe);
        tOh = SanitizeWeight(tOh);

        if (_snapPending)
        {
            // First sync / seek / discontinuity: jump straight to the viseme at the resynced time.
            _snapPending = false;
            _aa = tAa;
            _ih = tIh;
            _ou = tOu;
            _ee = tEe;
            _oh = tOh;
            return;
        }

        _aa = DampVowel(_aa, tAa, deltaSeconds);
        _ih = DampVowel(_ih, tIh, deltaSeconds);
        _ou = DampVowel(_ou, tOu, deltaSeconds);
        _ee = DampVowel(_ee, tEe, deltaSeconds);
        _oh = DampVowel(_oh, tOh, deltaSeconds);
    }

    // ---------------------------------------------------------------- track timeline internals

    private void SetTrackTime(double newTime, TrackTimeChange change)
    {
        var track = _track;
        if (track is null) return;
        if (!double.IsFinite(newTime) || newTime < 0d) return;

        var previous = _trackTime;
        var backward = newTime < previous;
        if (backward)
        {
            // Seeking backward re-arms events at/after the new time so the utterance can be replayed.
            for (var i = 0; i < track.Count; i++)
            {
                if (track.Events[i].EndSeconds > newTime)
                {
                    _eventApplied[i] = false;
                    _eventDropped[i] = false;
                }
            }
        }

        _trackTime = newTime;
        MarkActiveEvents(track, newTime);
        DropPassedEvents(track, newTime, change, backward);

        if (newTime >= track.DurationSeconds)
        {
            if (_state == SpeechPlaybackState.Playing) CompleteTrack();
        }
        else if (_state == SpeechPlaybackState.Completed && change == TrackTimeChange.Seek)
        {
            _state = SpeechPlaybackState.Playing;
        }
    }

    private void MarkActiveEvents(SpeechVisemeTrack track, double time)
    {
        for (var i = 0; i < track.Count; i++)
        {
            if (_eventApplied[i] || _eventDropped[i]) continue;
            var ev = track.Events[i];
            if (time < ev.StartSeconds || time >= ev.EndSeconds) continue;
            _eventApplied[i] = true;
            _eventsApplied++;
            RecordEventDeviation(Math.Max(0d, time - ev.StartSeconds));
        }
    }

    private void DropPassedEvents(SpeechVisemeTrack track, double time, TrackTimeChange change, bool backward)
    {
        for (var i = 0; i < track.Count; i++)
        {
            if (_eventApplied[i] || _eventDropped[i]) continue;
            var ev = track.Events[i];
            if (ev.EndSeconds > time) continue;
            _eventDropped[i] = true;
            if (change == TrackTimeChange.FirstSync && !backward) _eventsDroppedLate++;
            else if (change == TrackTimeChange.Seek && !backward) _eventsDroppedByJump++;
            else _eventsMissed++;
        }
    }

    private void RecordLateSubmission(double positionSeconds)
    {
        var track = _track;
        if (track is null || track.Count == 0) return;
        var lateBy = positionSeconds - track.Events[0].StartSeconds;
        if (lateBy <= LateSubmitToleranceSeconds) return;
        _lateSubmitCount++;
        if (lateBy > _maxLateSubmitSeconds) _maxLateSubmitSeconds = lateBy;
    }

    private void CompleteTrack()
    {
        if (_state == SpeechPlaybackState.Completed) return;
        _state = SpeechPlaybackState.Completed;
        _completedUtteranceCount++;
        FinalizeStallEpisode();
    }

    private void CancelActiveTrack()
    {
        if (_track is null) return;
        if (_state is SpeechPlaybackState.Playing or SpeechPlaybackState.Stalled)
        {
            _cancelledUtteranceCount++;
            for (var i = 0; i < _track.Count; i++)
            {
                if (_eventApplied[i] || _eventDropped[i]) continue;
                _eventDropped[i] = true;
                _eventsDroppedByCancel++;
            }
            FinalizeStallEpisode();
        }
        ClearTrackState();
    }

    private void ClearTrackState()
    {
        _track = null;
        _state = SpeechPlaybackState.Idle;
        _eventApplied = [];
        _eventDropped = [];
        _trackTime = 0d;
        _externalClock = false;
        _hadHeadSync = false;
        _snapPending = false;
        _lastSyncHostSeconds = double.NaN;
        _stationaryHostSeconds = 0d;
        _stallUseHostTime = false;
        _stallEpisodeSeconds = 0d;
        _frameClockSeconds = 0d;
        _clock.Reset();
        _currentUtteranceId = 0;
    }

    // ---------------------------------------------------------------- underrun / stall internals

    private void UpdatePlaybackStateAfterHead(
        in SpeechPlaybackHead head,
        double hostSeconds,
        double hostDelta,
        bool firstSync,
        in SpeechClockAdvance advance)
    {
        if (_track is null) return;
        if (_state is not (SpeechPlaybackState.Playing or SpeechPlaybackState.Stalled)) return;

        if (_trackTime >= _track.DurationSeconds)
        {
            CompleteTrack();
            return;
        }

        var wasStalled = _state == SpeechPlaybackState.Stalled;
        // A stalled driver may still report running. At 60 Hz no individual poll spans the
        // threshold, so accumulate time since the last change, not just the last poll.
        _stationaryHostSeconds = firstSync || advance.Advanced || advance.SourceDiscontinuity || !double.IsFinite(hostDelta)
            ? 0d : Math.Min(10d, _stationaryHostSeconds + hostDelta);
        // A running device still at sample zero is priming, not a mid-stream underrun.
        // It cannot keep the turn alive: Drive uses actual sample progress for the timeout.
        var starved = !firstSync && (!head.IsRunning ||
            (advance.PositionSeconds > 0d && _stationaryHostSeconds > StallHostAdvanceSeconds) ||
            (wasStalled && !advance.Advanced));

        if (starved)
        {
            if (!wasStalled)
            {
                _state = SpeechPlaybackState.Stalled;
                _underrunCount++;
                _stallEpisodeSeconds = 0d;
                _stallUseHostTime = double.IsFinite(hostSeconds);
            }
            else if (_stallUseHostTime && double.IsFinite(hostDelta))
            {
                AccumulateStallSeconds(hostDelta);
            }
        }
        else if (wasStalled)
        {
            _state = SpeechPlaybackState.Playing;
            _underrunRecoveryCount++;
            FinalizeStallEpisode();
        }
    }

    private void AccumulateStallSeconds(double deltaSeconds)
    {
        if (!double.IsFinite(deltaSeconds) || deltaSeconds <= 0d) return;
        deltaSeconds = Math.Min(deltaSeconds, 10d);
        _stallEpisodeSeconds += deltaSeconds;
        _underrunSeconds += deltaSeconds;
        if (_stallEpisodeSeconds > _maxUnderrunSeconds) _maxUnderrunSeconds = _stallEpisodeSeconds;
    }

    private void FinalizeStallEpisode()
    {
        _stallEpisodeSeconds = 0d;
        _stallUseHostTime = false;
    }

    // ---------------------------------------------------------------- measurement

    private void RecordEventDeviation(double deviationSeconds)
    {
        if (!double.IsFinite(deviationSeconds) || deviationSeconds < 0d) return;
        if (deviationSeconds > _eventDeviationMax) _eventDeviationMax = deviationSeconds;
        if (_eventDeviations.Count < MaxDeviationSamples)
        {
            _eventDeviations.Add(deviationSeconds);
        }
        else
        {
            _eventDeviations[_deviationCursor] = deviationSeconds;
            _deviationCursor = (_deviationCursor + 1) % MaxDeviationSamples;
        }
    }

    private void SampleDrift()
    {
        if (_track is null) return;
        var drift = _frameClockSeconds - _trackTime;
        if (!double.IsFinite(drift)) return;
        var abs = Math.Abs(drift);
        if (abs > _maxAbsDriftSeconds) _maxAbsDriftSeconds = abs;
    }

    private SpeechTelemetry CaptureTelemetry()
    {
        double[] deviations;
        if (_eventDeviations.Count == 0)
        {
            deviations = [];
        }
        else
        {
            deviations = _eventDeviations.ToArray();
            Array.Sort(deviations);
        }

        var drift = _frameClockSeconds - _trackTime;
        if (!double.IsFinite(drift)) drift = 0d;

        return new SpeechTelemetry(
            _currentUtteranceId,
            _state,
            _externalClock,
            _trackTime,
            _frameClockSeconds,
            drift,
            _maxAbsDriftSeconds,
            _syncCount,
            _frameStepCount,
            _utteranceCount,
            _cancelledUtteranceCount,
            _completedUtteranceCount,
            _seekCount,
            _backwardAnomalyCount,
            _sourceDiscontinuityCount,
            _underrunCount,
            _underrunRecoveryCount,
            _underrunSeconds,
            _maxUnderrunSeconds,
            _lateSubmitCount,
            _maxLateSubmitSeconds,
            _eventsTotal,
            _eventsApplied,
            _eventsDroppedLate,
            _eventsDroppedByJump,
            _eventsMissed,
            _eventsDroppedByCancel,
            _eventsDroppedAtEnd,
            deviations.Length,
            Percentile(deviations, 0.50d),
            Percentile(deviations, 0.95d),
            _eventDeviationMax,
            _nonFiniteInputsIgnored,
            _invalidHeadCount);
    }

    private static double Percentile(double[] sorted, double percentile)
    {
        if (sorted.Length == 0) return 0d;
        var rank = (int)Math.Ceiling(percentile * sorted.Length);
        var index = Math.Clamp(rank - 1, 0, sorted.Length - 1);
        return sorted[index];
    }

    // ---------------------------------------------------------------- vowel damping helpers

    private float MaxOpenWeightCap =>
        float.IsFinite(MaxOpenWeight) ? Math.Clamp(MaxOpenWeight, 0f, 1f) : 0.92f;

    private float DampVowel(float current, float target, float deltaSeconds)
    {
        current = SanitizeWeight(current);
        target = SanitizeWeight(target);
        var sharpness = target > current ? AttackSharpness : ReleaseSharpness;
        if (!float.IsFinite(sharpness) || sharpness < 0f)
            sharpness = target > current ? DefaultAttackSharpness : DefaultReleaseSharpness;
        var next = current + (target - current) * VrmMath.ExpDampFactor(sharpness, deltaSeconds);
        if (!float.IsFinite(next)) return target;
        return next < 0.002f && target <= 0.002f ? 0f : next;
    }

    private static float SanitizeWeight(float value) =>
        float.IsFinite(value) ? Math.Clamp(value, 0f, 1f) : 0f;

    private void EnqueueCapped(string vowel, float duration, float strength)
    {
        // Bound queue length so huge pasted LLM responses don't speak for 2 minutes after completion.
        if (_syllables.Count >= 32) return;
        _syllables.Enqueue((vowel, duration, strength));
    }

    private static string? MapCharToVowel(char ch)
    {
        var lower = char.ToLowerInvariant(ch);
        if (lower is 'a' or 'á' or 'à') return "aa";
        if (lower is 'i' or 'y') return "ih";
        if (lower is 'u' or 'w') return "ou";
        if (lower is 'e') return "ee";
        if (lower is 'o') return "oh";

        // CJK & Kana characters: deterministically distribute across natural 5 vowels per syllable.
        if (ch >= 0x3040)
        {
            return (ch % 5) switch
            {
                0 => "aa",
                1 => "ih",
                2 => "ou",
                3 => "ee",
                _ => "oh"
            };
        }

        return null;
    }

    private static void Merge(Dictionary<string, float> targets, string key, float value)
    {
        if (value <= 0.002f) return;
        targets[key] = MathF.Max(targets.GetValueOrDefault(key), value);
    }
}

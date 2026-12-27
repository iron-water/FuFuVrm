using System.Text;

namespace FuFuVrm;

/// <summary>How a <see cref="SpeechVisemeTrack"/> obtained its timestamps.</summary>
public enum SpeechTimingSource
{
    /// <summary>
    /// Uniform rule-based timing (e.g. one event per pinyin syllable). Useful for text-only bots, but it is
    /// NOT aligned to real audio and must not be described as Chinese lip-sync alignment.
    /// </summary>
    Estimated = 0,

    /// <summary>
    /// Caller-supplied time + phoneme annotations (e.g. a TTS engine's phoneme boundaries or a forced aligner).
    /// Only tracks with this timing source may be called aligned.
    /// </summary>
    PhonemeTimed = 1
}

/// <summary>Explicitly timed pinyin annotation: syllable/final text plus start and duration on the audio timeline.</summary>
public readonly record struct SpeechPinyinAnnotation(
    string Pinyin,
    double StartSeconds,
    double DurationSeconds,
    float Strength = 0.85f);

/// <summary>
/// One timed viseme segment on the utterance playback timeline (seconds relative to utterance start).
/// <see cref="Phoneme"/> labels the source phoneme (pinyin final/syllable or explicit label);
/// <see cref="Vowel"/> is one of the five VRM vowel morph keys (aa / ih / ou / ee / oh).
/// </summary>
public readonly record struct SpeechVisemeEvent
{
    public SpeechVisemeEvent(double startSeconds, double durationSeconds, string? phoneme, string vowel, float strength)
    {
        if (!double.IsFinite(startSeconds) || startSeconds < 0d)
            throw new ArgumentOutOfRangeException(nameof(startSeconds), startSeconds, "Viseme start must be finite and non-negative.");
        if (!double.IsFinite(durationSeconds) || durationSeconds <= 0d)
            throw new ArgumentOutOfRangeException(nameof(durationSeconds), durationSeconds, "Viseme duration must be finite and greater than zero.");
        if (!double.IsFinite(startSeconds + durationSeconds))
            throw new ArgumentOutOfRangeException(nameof(durationSeconds), durationSeconds, "Viseme end time overflowed.");
        if (string.IsNullOrWhiteSpace(vowel) || !SpeechPinyin.IsVrmVowel(vowel))
            throw new ArgumentException("Vowel must be one of the five VRM vowel keys: aa, ih, ou, ee, oh.", nameof(vowel));
        if (!float.IsFinite(strength))
            throw new ArgumentOutOfRangeException(nameof(strength), strength, "Viseme strength must be finite.");

        StartSeconds = startSeconds;
        DurationSeconds = durationSeconds;
        Phoneme = string.IsNullOrWhiteSpace(phoneme) ? vowel : phoneme;
        Vowel = vowel;
        Strength = Math.Clamp(strength, 0f, 1f);
    }

    /// <summary>Start of the segment in seconds relative to the utterance start.</summary>
    public double StartSeconds { get; }

    /// <summary>Duration of the segment in seconds.</summary>
    public double DurationSeconds { get; }

    /// <summary>Source phoneme label (e.g. the original pinyin syllable or final).</summary>
    public string Phoneme { get; }

    /// <summary>VRM vowel morph key (aa / ih / ou / ee / oh).</summary>
    public string Vowel { get; }

    /// <summary>Peak openness scalar in [0, 1] applied at the center of the segment.</summary>
    public float Strength { get; }

    /// <summary>Exclusive end of the segment in seconds.</summary>
    public double EndSeconds => StartSeconds + DurationSeconds;

    /// <summary>Creates an event by mapping a pinyin syllable/final through <see cref="SpeechPinyin"/>.</summary>
    /// <exception cref="ArgumentException">Thrown when the pinyin has no known Mandarin final.</exception>
    public static SpeechVisemeEvent FromPinyin(
        double startSeconds,
        double durationSeconds,
        string pinyin,
        float strength = 0.85f)
    {
        if (!SpeechPinyin.TryMapSyllable(pinyin, out var vowel, out _))
            throw new ArgumentException($"Pinyin '{pinyin}' does not map to a Mandarin final for VRM lip-sync.", nameof(pinyin));
        return new SpeechVisemeEvent(startSeconds, durationSeconds, pinyin, vowel, strength);
    }

    /// <summary>Non-throwing pinyin variant; returns false when the pinyin or the timing is invalid.</summary>
    public static bool TryFromPinyin(
        double startSeconds,
        double durationSeconds,
        string? pinyin,
        float strength,
        out SpeechVisemeEvent viseme)
    {
        viseme = default;
        if (!double.IsFinite(startSeconds) || startSeconds < 0d) return false;
        if (!double.IsFinite(durationSeconds) || durationSeconds <= 0d) return false;
        if (!float.IsFinite(strength)) return false;
        if (!SpeechPinyin.TryMapSyllable(pinyin, out var vowel, out _)) return false;
        viseme = new SpeechVisemeEvent(startSeconds, durationSeconds, pinyin, vowel, strength);
        return true;
    }

    /// <summary>Creates an event directly from a VRM vowel key.</summary>
    public static SpeechVisemeEvent FromVowel(
        double startSeconds,
        double durationSeconds,
        string vowel,
        float strength = 0.85f,
        string? phoneme = null) =>
        new(startSeconds, durationSeconds, phoneme, vowel, strength);
}

/// <summary>Result of sampling a <see cref="SpeechVisemeTrack"/> at one playback time.</summary>
public readonly record struct SpeechVisemeSample(bool Active, int EventIndex, string Vowel, float Openness, float Phase)
{
    /// <summary>A neutral/rest sample (no event active).</summary>
    public static SpeechVisemeSample Rest => new(false, -1, string.Empty, 0f, 0f);
}

/// <summary>
/// Immutable, time-annotated Chinese lip-sync track: a list of timed viseme segments plus the provenance of
/// its timestamps. Sampling is a pure function of the playback time, so the controller can drive it from the
/// device playback head independently of how many render frames happened to run.
/// </summary>
/// <remarks>
/// Non-neural and not ASR: pinyin→VRM vowels use the rule table in <see cref="SpeechPinyin"/>; no acoustic
/// model is involved. A track created by <see cref="FromPinyinText"/> has estimated uniform timing
/// (<see cref="IsPhonemeAnnotated"/> is false) and must not be claimed as aligned to real speech.
/// </remarks>
public sealed class SpeechVisemeTrack
{
    private readonly SpeechVisemeEvent[] _events;

    private SpeechVisemeTrack(SpeechVisemeEvent[] sortedEvents, SpeechTimingSource timingSource, string label)
    {
        _events = sortedEvents;
        TimingSource = timingSource;
        Label = label;
        var end = 0d;
        for (var i = 0; i < sortedEvents.Length; i++)
        {
            if (sortedEvents[i].EndSeconds > end) end = sortedEvents[i].EndSeconds;
        }
        DurationSeconds = end;
    }

    /// <summary>Events sorted by start time (then end time).</summary>
    public IReadOnlyList<SpeechVisemeEvent> Events => _events;

    /// <summary>Provenance of the timestamps.</summary>
    public SpeechTimingSource TimingSource { get; }

    /// <summary>Optional free-form label (e.g. the source pinyin text).</summary>
    public string Label { get; }

    /// <summary>Number of events.</summary>
    public int Count => _events.Length;

    /// <summary>End time of the last event in seconds.</summary>
    public double DurationSeconds { get; }

    /// <summary>True only when explicit time + phoneme annotations were supplied.</summary>
    public bool IsPhonemeAnnotated => TimingSource == SpeechTimingSource.PhonemeTimed;

    /// <summary>Creates an immutable track from events; sorts them by start/end time.</summary>
    public static SpeechVisemeTrack Create(
        IEnumerable<SpeechVisemeEvent> events,
        SpeechTimingSource timingSource,
        string? label = null)
    {
        ArgumentNullException.ThrowIfNull(events);
        var sorted = events
            .OrderBy(static e => e.StartSeconds)
            .ThenBy(static e => e.EndSeconds)
            .ToArray();
        if (sorted.Length == 0)
            throw new ArgumentException("A viseme track needs at least one event.", nameof(events));
        return new SpeechVisemeTrack(sorted, timingSource, label ?? string.Empty);
    }

    /// <summary>Creates an annotated track from explicitly timed pinyin annotations.</summary>
    /// <exception cref="ArgumentException">Thrown when an annotation's pinyin cannot be mapped.</exception>
    public static SpeechVisemeTrack FromPinyinAnnotations(
        IEnumerable<SpeechPinyinAnnotation> annotations,
        string? label = null)
    {
        ArgumentNullException.ThrowIfNull(annotations);
        var events = new List<SpeechVisemeEvent>();
        foreach (var annotation in annotations)
        {
            events.Add(SpeechVisemeEvent.FromPinyin(
                annotation.StartSeconds,
                annotation.DurationSeconds,
                annotation.Pinyin,
                annotation.Strength));
        }
        if (events.Count == 0)
            throw new ArgumentException("At least one pinyin annotation is required.", nameof(annotations));
        return Create(events, SpeechTimingSource.PhonemeTimed, label);
    }

    /// <summary>
    /// Builds an estimated track by splitting pinyin syllables on whitespace/punctuation and giving every
    /// syllable a uniform duration. Timing is a rule-based estimate (never aligned to real audio).
    /// </summary>
    public static SpeechVisemeTrack FromPinyinText(
        string pinyinText,
        double syllableSeconds = 0.17,
        float strength = 0.82f,
        double punctuationPauseSeconds = 0.09,
        string? label = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pinyinText);
        if (!double.IsFinite(syllableSeconds) || syllableSeconds <= 0d)
            throw new ArgumentOutOfRangeException(nameof(syllableSeconds), syllableSeconds, "Syllable duration must be finite and positive.");
        if (!float.IsFinite(strength))
            throw new ArgumentOutOfRangeException(nameof(strength), strength, "Strength must be finite.");
        if (!double.IsFinite(punctuationPauseSeconds) || punctuationPauseSeconds < 0d)
            throw new ArgumentOutOfRangeException(nameof(punctuationPauseSeconds), punctuationPauseSeconds, "Punctuation pause must be finite and non-negative.");

        var events = new List<SpeechVisemeEvent>();
        var token = new StringBuilder();
        var time = 0d;

        void FlushToken()
        {
            if (token.Length == 0) return;
            var syllable = token.ToString();
            token.Clear();
            if (SpeechVisemeEvent.TryFromPinyin(time, syllableSeconds, syllable, strength, out var viseme))
            {
                events.Add(viseme);
                time += syllableSeconds;
            }
        }

        var text = pinyinText.Trim();
        foreach (var ch in text)
        {
            if (char.IsWhiteSpace(ch))
            {
                FlushToken();
                continue;
            }
            if (ch is '\'' or '-')
            {
                FlushToken();
                continue;
            }
            if (IsBreakPunctuation(ch))
            {
                FlushToken();
                time += punctuationPauseSeconds;
                continue;
            }
            token.Append(ch);
        }
        FlushToken();

        if (events.Count == 0)
            throw new ArgumentException("No mappable pinyin syllables were found; separate syllables with spaces or punctuation.", nameof(pinyinText));
        return Create(events, SpeechTimingSource.Estimated, label ?? pinyinText);
    }

    /// <summary>
    /// Evaluates the viseme envelope at <paramref name="timeSeconds"/>: an active event opens with a sine bell
    /// (<c>sin(π·phase)·Strength</c>); gaps and invalid times return <see cref="SpeechVisemeSample.Rest"/>.
    /// </summary>
    public SpeechVisemeSample Sample(double timeSeconds)
    {
        if (!double.IsFinite(timeSeconds) || timeSeconds < 0d) return SpeechVisemeSample.Rest;

        var best = SpeechVisemeSample.Rest;
        var bestOpenness = -1f;
        for (var i = 0; i < _events.Length; i++)
        {
            var ev = _events[i];
            if (timeSeconds < ev.StartSeconds || timeSeconds >= ev.EndSeconds) continue;
            var phase = (float)Math.Clamp((timeSeconds - ev.StartSeconds) / ev.DurationSeconds, 0d, 1d);
            var openness = MathF.Sin(phase * MathF.PI) * ev.Strength;
            if (!float.IsFinite(openness)) openness = 0f;
            if (openness > bestOpenness)
            {
                bestOpenness = openness;
                best = new SpeechVisemeSample(true, i, ev.Vowel, Math.Clamp(openness, 0f, 1f), phase);
            }
        }
        return best;
    }

    private static bool IsBreakPunctuation(char ch) => ch switch
    {
        '.' or ',' or '!' or '?' or ';' or ':' or '…' or '—' => true,
        '。' or '，' or '、' or '！' or '？' or '；' or '：' => true,
        _ => false
    };
}

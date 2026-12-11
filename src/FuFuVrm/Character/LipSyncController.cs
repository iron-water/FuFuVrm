namespace FuFuVrm;

/// <summary>
/// Dual-mode real-time lip-sync driver for desktop bots, TTS companions, and voice/text dialogue:
/// 1) Audio-driven via PCM sample RMS or direct amplitude input.
/// 2) Text-stream-driven via LLM/chat token chunks (synthesizes natural vowel syllables aa/ih/ou/ee/oh
///    automatically even when no TTS audio is playing).
/// </summary>
public sealed class LipSyncController
{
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

    public float AttackSharpness { get; set; } = 26f;
    public float ReleaseSharpness { get; set; } = 14f;
    public float MaxOpenWeight { get; set; } = 0.92f;
    public bool IsSpeaking => _audioEnvelope > 0.03f || _syllableDuration > 0f || _syllables.Count > 0;

    /// <summary>Drives lip-sync from raw normalized PCM samples in [-1, +1].</summary>
    public void PushAudioSamples(ReadOnlySpan<float> samples, float gain = 3.2f)
    {
        if (samples.IsEmpty) return;
        double sumSq = 0;
        for (var i = 0; i < samples.Length; i++)
        {
            var s = samples[i];
            sumSq += s * s;
        }
        var rms = MathF.Sqrt((float)(sumSq / samples.Length));
        SetAudioAmplitude(rms * gain);
    }

    /// <summary>Drives lip-sync directly from an external normalized volume envelope [0..1].</summary>
    public void SetAudioAmplitude(float amplitude)
    {
        _audioEnvelope = Math.Clamp(amplitude, 0f, 1f);
    }

    /// <summary>
    /// Enqueues natural vowel visemes from a streaming chat/LLM text chunk so a bot avatar
    /// visibly speaks while streaming replies without requiring audio output.
    /// </summary>
    public void FeedTextChunk(ReadOnlySpan<char> text)
    {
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

    public void StopSpeaking()
    {
        _syllables.Clear();
        _syllableDuration = 0f;
        _syllableStrength = 0f;
        _audioEnvelope = 0f;
    }

    public void Step(float deltaSeconds)
    {
        if (deltaSeconds <= 0f) return;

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

        // Decay direct audio amplitude smoothly when caller stops pushing frames.
        _audioEnvelope = MathF.Max(0f, _audioEnvelope - deltaSeconds * 3.8f);

        var tAa = 0f;
        var tIh = 0f;
        var tOu = 0f;
        var tEe = 0f;
        var tOh = 0f;

        if (_audioEnvelope > 0.01f)
        {
            var open = MathF.Min(MaxOpenWeight, _audioEnvelope);
            tAa = open;
            tOh = open * 0.25f;
        }
        else if (_syllableDuration > 0f && _syllableStrength > 0.01f)
        {
            var phase = Math.Clamp(_syllableTime / _syllableDuration, 0f, 1f);
            var bell = MathF.Sin(phase * MathF.PI);
            var open = MathF.Min(MaxOpenWeight, bell * _syllableStrength);
            switch (_currentVowel)
            {
                case "aa": tAa = open; break;
                case "ih": tIh = open; tAa = open * 0.25f; break;
                case "ou": tOu = open; tAa = open * 0.20f; break;
                case "ee": tEe = open; tAa = open * 0.30f; break;
                case "oh": tOh = open; tAa = open * 0.35f; break;
            }
        }

        _aa = DampVowel(_aa, tAa, deltaSeconds);
        _ih = DampVowel(_ih, tIh, deltaSeconds);
        _ou = DampVowel(_ou, tOu, deltaSeconds);
        _ee = DampVowel(_ee, tEe, deltaSeconds);
        _oh = DampVowel(_oh, tOh, deltaSeconds);
    }

    public void CopyTo(Dictionary<string, float> targets, Func<string, string> aliasResolver)
    {
        Merge(targets, aliasResolver("aa"), _aa);
        Merge(targets, aliasResolver("ih"), _ih);
        Merge(targets, aliasResolver("ou"), _ou);
        Merge(targets, aliasResolver("ee"), _ee);
        Merge(targets, aliasResolver("oh"), _oh);
    }

    public float CurrentOpenness => MathF.Max(_aa, MathF.Max(_ih, MathF.Max(_ou, MathF.Max(_ee, _oh))));

    private float DampVowel(float cur, float dst, float dt)
    {
        var sharp = dst > cur ? AttackSharpness : ReleaseSharpness;
        var next = cur + (dst - cur) * VrmMath.ExpDampFactor(sharp, dt);
        return next < 0.002f && dst <= 0.002f ? 0f : next;
    }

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

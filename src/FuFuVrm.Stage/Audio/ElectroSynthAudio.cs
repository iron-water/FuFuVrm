using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace FuFuVrm.Stage;

public enum SynthCue
{
    Click = 0,
    TabSwitch = 1,
    StepAdvance = 2,
    ModulePulse = 3,
    EncoreChord = 4,
    Warning = 5
}

/// <summary>
/// Pure-code PCM WAV electronic synthesizer (zero external audio files).
/// Default unmuted with an explicit <see cref="IsMuted"/> switch; plays via Win32 winmm on Windows
/// and degrades safely to a silent no-op on non-Windows platforms.
/// </summary>
public sealed class ElectroSynthAudio : IDisposable
{
    private const int SampleRate = 22050;
    private readonly Dictionary<(SynthCue Cue, int Variant, int VolumeStep), byte[]> _cache = [];
    private GCHandle _pinnedActiveBuffer;
    private readonly object _gate = new();
    private bool _disposed;

    public bool IsMuted { get; set; }
    public float MasterVolume { get; set; } = 0.28f;

    public void Play(SynthCue cue, int variant = 0)
    {
        if (_disposed || IsMuted || !float.IsFinite(MasterVolume) || MasterVolume <= 0.001f || !OperatingSystem.IsWindows())
            return;

        var wav = GetOrGenerate(cue, variant);
        PlayWindowsMemoryWav(wav);
    }

    public byte[] GetOrGenerate(SynthCue cue, int variant = 0)
    {
        var vol = float.IsFinite(MasterVolume) ? Math.Clamp(MasterVolume, 0f, 1f) : 0f;
        var volumeStep = (int)MathF.Round(vol * 100f);
        var key = (cue, Math.Clamp(variant, 0, 12), volumeStep);
        lock (_gate)
        {
            if (!_cache.TryGetValue(key, out var wav))
            {
                wav = GeneratePcmWav(cue, key.Item2, volumeStep / 100f);
                _cache[key] = wav;
            }
            return wav;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            if (_pinnedActiveBuffer.IsAllocated)
            {
                if (OperatingSystem.IsWindows())
                    PlaySoundW(IntPtr.Zero, IntPtr.Zero, 0);
                _pinnedActiveBuffer.Free();
            }
            _cache.Clear();
        }
        GC.SuppressFinalize(this);
    }

    ~ElectroSynthAudio()
    {
        if (_pinnedActiveBuffer.IsAllocated)
        {
            try
            {
                if (OperatingSystem.IsWindows())
                    PlaySoundW(IntPtr.Zero, IntPtr.Zero, 0);
                _pinnedActiveBuffer.Free();
            }
            catch
            {
                // Best-effort finalizer cleanup.
            }
        }
    }

    /// <summary>
    /// Synthesizes a valid 16-bit mono PCM RIFF/WAVE payload purely in memory.
    /// </summary>
    public static byte[] GeneratePcmWav(SynthCue cue, int variant = 0, float volume = 0.28f)
    {
        volume = float.IsFinite(volume) ? Math.Clamp(volume, 0f, 1f) : 0f;
        var durationSec = cue switch
        {
            SynthCue.Click => 0.048f,
            SynthCue.TabSwitch => 0.085f,
            SynthCue.StepAdvance => 0.16f,
            SynthCue.ModulePulse => 0.14f,
            SynthCue.EncoreChord => 0.44f,
            SynthCue.Warning => 0.22f,
            _ => 0.08f
        };

        var sampleCount = Math.Max(64, (int)(SampleRate * durationSec));
        var dataBytes = sampleCount * 2;
        var wav = new byte[44 + dataBytes];
        WriteWavHeader(wav.AsSpan(0, 44), SampleRate, dataBytes);

        // Pentatonic scale frequencies (C5..A6) for crisp cyber-idol arpeggios.
        ReadOnlySpan<float> pentatonic = [523.25f, 587.33f, 659.25f, 783.99f, 880.00f, 1046.50f, 1174.66f, 1318.51f];

        for (var i = 0; i < sampleCount; i++)
        {
            var t = i / (float)SampleRate;
            var u = i / (float)sampleCount;
            var attack = MathF.Min(1f, t / 0.006f);
            var release = MathF.Pow(1f - u, 1.8f);
            var env = attack * release;

            float sample = cue switch
            {
                SynthCue.Click =>
                    0.7f * MathF.Sin(2f * MathF.PI * (980f + 420f * (1f - u)) * t)
                    + 0.3f * Triangle(1960f * t),

                SynthCue.TabSwitch =>
                    0.65f * MathF.Sin(2f * MathF.PI * (620f + 360f * u) * t)
                    + 0.35f * MathF.Sin(2f * MathF.PI * (1240f + 520f * u) * t),

                SynthCue.StepAdvance =>
                    0.6f * MathF.Sin(2f * MathF.PI * (523.25f + 260.74f * VrmMath.SmoothStep(0.15f, 0.65f, u)) * t)
                    + 0.4f * Triangle((783.99f + 262.5f * u) * t),

                SynthCue.ModulePulse =>
                    SynthesizeTone(pentatonic[Math.Clamp(variant, 0, pentatonic.Length - 1)], t),

                SynthCue.EncoreChord =>
                    SynthesizeEncore(t, u),

                SynthCue.Warning =>
                    0.75f * MathF.Sin(2f * MathF.PI * (u < 0.48f ? 440f : 349.23f) * t)
                    + 0.25f * Triangle((u < 0.48f ? 220f : 174.61f) * t),

                _ => 0f
            };

            var pcm = (short)Math.Clamp(sample * env * volume * 32767f, short.MinValue, short.MaxValue);
            BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(44 + i * 2, 2), pcm);
        }

        return wav;
    }

    private static float SynthesizeTone(float freq, float t) =>
        0.65f * MathF.Sin(2f * MathF.PI * freq * t)
        + 0.25f * MathF.Sin(2f * MathF.PI * freq * 2f * t)
        + 0.10f * Triangle(freq * 1.5f * t);

    private static float SynthesizeEncore(float t, float u)
    {
        // Bright futuristic Cmaj9 sparkle chord arpeggio.
        var c = MathF.Sin(2f * MathF.PI * 523.25f * t);
        var e = u > 0.10f ? MathF.Sin(2f * MathF.PI * 659.25f * t) : 0f;
        var g = u > 0.20f ? MathF.Sin(2f * MathF.PI * 783.99f * t) : 0f;
        var b = u > 0.30f ? MathF.Sin(2f * MathF.PI * 987.77f * t) : 0f;
        var d = u > 0.40f ? Triangle(1174.66f * t) : 0f;
        return (c + e + g + b + d) * 0.28f;
    }

    private static float Triangle(float cycles)
    {
        var frac = cycles - MathF.Floor(cycles);
        return 4f * MathF.Abs(frac - 0.5f) - 1f;
    }

    private static void WriteWavHeader(Span<byte> h, int sampleRate, int dataBytes)
    {
        h[0] = (byte)'R'; h[1] = (byte)'I'; h[2] = (byte)'F'; h[3] = (byte)'F';
        BinaryPrimitives.WriteInt32LittleEndian(h[4..8], 36 + dataBytes);
        h[8] = (byte)'W'; h[9] = (byte)'A'; h[10] = (byte)'V'; h[11] = (byte)'E';
        h[12] = (byte)'f'; h[13] = (byte)'m'; h[14] = (byte)'t'; h[15] = (byte)' ';
        BinaryPrimitives.WriteInt32LittleEndian(h[16..20], 16); // PCM chunk size
        BinaryPrimitives.WriteInt16LittleEndian(h[20..22], 1);  // PCM format
        BinaryPrimitives.WriteInt16LittleEndian(h[22..24], 1);  // Mono
        BinaryPrimitives.WriteInt32LittleEndian(h[24..28], sampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(h[28..32], sampleRate * 2);
        BinaryPrimitives.WriteInt16LittleEndian(h[32..34], 2);  // Block align
        BinaryPrimitives.WriteInt16LittleEndian(h[34..36], 16); // Bits per sample
        h[36] = (byte)'d'; h[37] = (byte)'a'; h[38] = (byte)'t'; h[39] = (byte)'a';
        BinaryPrimitives.WriteInt32LittleEndian(h[40..44], dataBytes);
    }

    private void PlayWindowsMemoryWav(byte[] wav)
    {
        const uint SndAsync = 0x0001;
        const uint SndNoDefault = 0x0002;
        const uint SndMemory = 0x0004;
        lock (_gate)
        {
            if (_pinnedActiveBuffer.IsAllocated)
            {
                PlaySoundW(IntPtr.Zero, IntPtr.Zero, 0);
                _pinnedActiveBuffer.Free();
            }
            _pinnedActiveBuffer = GCHandle.Alloc(wav, GCHandleType.Pinned);
            PlaySoundW(_pinnedActiveBuffer.AddrOfPinnedObject(), IntPtr.Zero, SndMemory | SndAsync | SndNoDefault);
        }
    }

    [DllImport("winmm.dll", ExactSpelling = true)]
    private static extern bool PlaySoundW(IntPtr pszSound, IntPtr hmod, uint fdwSound);
}


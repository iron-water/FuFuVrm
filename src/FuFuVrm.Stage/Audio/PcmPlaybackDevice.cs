using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.InteropServices;
using FuFuVrm;

namespace FuFuVrm.Stage;

/// <summary>
/// Standalone mono PCM output device for speech playback with a real <em>played</em> sample head.
/// </summary>
/// <remarks>
/// On Windows this uses winmm <c>waveOut</c> with a single in-memory 16-bit mono buffer and reads the device's
/// consumed sample count via <c>waveOutGetPosition(TIME_SAMPLES)</c> — the samples the device actually played,
/// not the bytes queued. The reported head is clamped to <see cref="TotalSamples"/> and monotonic; the 32-bit
/// device counter wrap is unwrapped by <see cref="SpeechPlaybackClock"/> in the core library.
/// <para>
/// <see cref="Stop"/> resets the device immediately (waveOutReset + unprepare + close) and is safe to call at
/// any time, including from a different thread; a new <c>TryPlay*</c> starts a fresh device handle so the sample
/// position restarts from zero.
/// </para>
/// <para>
/// On non-Windows platforms every method degrades to a silent no-op: <see cref="TryPlayPcm16"/> /
/// <see cref="TryPlayFloat"/> return false, <see cref="IsPlaying"/> is false and
/// <see cref="TryGetPlaybackHead"/> returns false. The core <see cref="LipSyncController"/> keeps no platform
/// dependency and falls back to its internal frame clock when no head is available.
/// </para>
/// <para>
/// This class implements <see cref="ISpeechPlaybackSource"/> so the host can call
/// <see cref="LipSyncController.SyncPlayback(ISpeechPlaybackSource)"/> directly. The real device playback path is
/// Windows-only and has not been exercised by the offline unit tests (they only verify idle/empty-input safety).
/// </para>
/// </remarks>
public sealed class PcmPlaybackDevice : IInterruptiblePlayback, IDisposable
{
    private const uint WaveMapper = 0xFFFFFFFFu;
    private const uint TimeSamples = 0x0002u;
    private const uint WhdrDone = 0x00000001u;
    private const uint WaveFormatPcm = 1u;

    private readonly object _gate = new();
    private IntPtr _handle;
    private GCHandle _bufferPin;
    // The callback-free API still retains the ADDRESS of WAVEHDR until unprepare. Pinning only
    // lpData, or passing a normal managed field by ref for the duration of P/Invoke, is not enough.
    private readonly WaveHdr[] _headers = GC.AllocateArray<WaveHdr>(1, pinned: true);
    private ref WaveHdr Header => ref _headers[0];
    private bool _headerPrepared;
    private bool _disposed;
    private GCHandle _headerLifetime;
    public uint LastStopError { get; private set; }
    public uint LastPositionError { get; private set; }
    private int _sampleRate;
    private long _totalSamples;
    private long _lastReportedSamples;
    private Stopwatch? _clock;

    /// <summary>True on platforms where real device output is implemented (Windows).</summary>
    public bool IsSupported => OperatingSystem.IsWindows();

    /// <summary>True while the device is consuming the current buffer.</summary>
    public bool IsPlaying
    {
        get
        {
            lock (_gate)
            {
                return IsRunningLocked();
            }
        }
    }

    /// <summary>Sample rate of the current/most recent stream in Hz (0 when idle).</summary>
    public int SampleRate
    {
        get
        {
            lock (_gate)
            {
                return _sampleRate;
            }
        }
    }

    /// <summary>Total samples in the current/most recent buffer (0 when idle).</summary>
    public long TotalSamples
    {
        get
        {
            lock (_gate)
            {
                return _totalSamples;
            }
        }
    }

    /// <summary>Actual samples consumed by the device so far (monotonic, clamped to <see cref="TotalSamples"/>).</summary>
    public long PlayedSamples
    {
        get
        {
            lock (_gate)
            {
                return ReadPlayedSamplesLocked();
            }
        }
    }

    /// <summary>
    /// Starts playing mono 16-bit PCM (little-endian samples). Returns false when unsupported, when the input is
    /// empty/invalid, or when the device fails to open/write; never throws and never fakes success.
    /// </summary>
    public bool TryPlayPcm16(ReadOnlySpan<short> pcm, int sampleRate, float volume = 1f)
    {
        if (pcm.IsEmpty || pcm.Length > Array.MaxLength / 2 || sampleRate is <= 0 or > 768000) return false;
        if (!OperatingSystem.IsWindows()) return false;

        var vol = float.IsFinite(volume) ? Math.Clamp(volume, 0f, 1f) : 0f;
        var bytes = new byte[pcm.Length * 2];
        for (var i = 0; i < pcm.Length; i++)
        {
            var scaled = Math.Clamp(pcm[i] * vol, short.MinValue, short.MaxValue);
            BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(i * 2, 2), (short)scaled);
        }

        lock (_gate)
        {
            if (_disposed || !StopLocked()) return false;
            _bufferPin = GCHandle.Alloc(bytes, GCHandleType.Pinned);
            _headerLifetime = GCHandle.Alloc(_headers);

            var format = new WaveFormatEx
            {
                FormatTag = (ushort)WaveFormatPcm,
                Channels = 1,
                SamplesPerSec = (uint)sampleRate,
                AvgBytesPerSec = (uint)(sampleRate * 2),
                BlockAlign = 2,
                BitsPerSample = 16,
                Size = 0
            };

            var result = WaveOutOpen(out var handle, WaveMapper, ref format, IntPtr.Zero, IntPtr.Zero, 0);
            if (result != 0)
            {
                CleanupDeviceLocked();
                return false;
            }
            _handle = handle;

            Header = new WaveHdr
            {
                Data = _bufferPin.AddrOfPinnedObject(),
                BufferLength = (uint)bytes.Length
            };
            var headerSize = (uint)Marshal.SizeOf<WaveHdr>();

            if (WaveOutPrepareHeader(_handle, ref Header, headerSize) != 0)
            {
                CleanupDeviceLocked();
                return false;
            }
            _headerPrepared = true;

            if (WaveOutWrite(_handle, ref Header, headerSize) != 0)
            {
                CleanupDeviceLocked();
                return false;
            }

            _sampleRate = sampleRate;
            _totalSamples = pcm.Length;
            _lastReportedSamples = 0;
            _clock = Stopwatch.StartNew();
            return true;
        }
    }

    /// <summary>
    /// Converts normalized float samples in [-1, +1] to 16-bit PCM and plays them. Non-finite samples are treated
    /// as silence. Returns false under the same conditions as <see cref="TryPlayPcm16"/>.
    /// </summary>
    public bool TryPlayFloat(ReadOnlySpan<float> samples, int sampleRate, float volume = 1f)
    {
        if (samples.IsEmpty || sampleRate <= 0) return false;
        var pcm = new short[samples.Length];
        var vol = float.IsFinite(volume) ? Math.Clamp(volume, 0f, 1f) : 0f;
        for (var i = 0; i < samples.Length; i++)
        {
            var s = samples[i];
            if (!float.IsFinite(s)) s = 0f;
            pcm[i] = (short)Math.Clamp(s * vol * 32767f, short.MinValue, short.MaxValue);
        }
        return TryPlayPcm16(pcm, sampleRate, 1f);
    }

    /// <summary>Stops playback immediately and releases the device/buffer. Safe to call repeatedly or when idle.</summary>
    public void Stop()
    {
        lock (_gate)
            if (!StopLocked()) throw new InvalidOperationException($"waveOut stop failed: {LastStopError}.");
    }

    /// <summary>Reads the actual device playback head; returns false when idle, unsupported, or closed.</summary>
    public bool TryGetPlaybackHead(out SpeechPlaybackHead head)
    {
        lock (_gate)
        {
            if (_handle == IntPtr.Zero || _sampleRate <= 0)
            {
                head = default;
                return false;
            }

            var played = ReadPlayedSamplesLocked();
            var running = IsRunningLocked();
            var hostSeconds = _clock is not null ? _clock.Elapsed.TotalSeconds : double.NaN;
            head = new SpeechPlaybackHead(played, _sampleRate, running, hostSeconds);
            return true;
        }
    }

    /// <summary>Stops playback and releases all resources.</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            if (StopLocked()) GC.SuppressFinalize(this);
        }
    }

    ~PcmPlaybackDevice()
    {
        lock (_gate)
        {
            if (_handle != IntPtr.Zero || _bufferPin.IsAllocated || _headerLifetime.IsAllocated)
                CleanupDeviceLocked();
        }
    }

    private bool IsRunningLocked()
    {
        if (_handle == IntPtr.Zero) return false;
        if ((Header.Flags & WhdrDone) != 0) return false;
        return ReadPlayedSamplesLocked() < _totalSamples;
    }

    private long ReadPlayedSamplesLocked()
    {
        if (_handle == IntPtr.Zero) return 0;

        if ((Header.Flags & WhdrDone) != 0)
        {
            _lastReportedSamples = _totalSamples;
            return _lastReportedSamples;
        }

        // waveOutGetPosition requires wType to be initialised by the caller before the call.
        var time = new MmTime { Type = TimeSamples };
        var posErr = WaveOutGetPosition(_handle, ref time, (uint)Marshal.SizeOf<MmTime>());
        LastPositionError = posErr;
        if (posErr == 0)
        {
            var position = time.Type switch
            {
                TimeSamples => (long)time.Value,
                4 => time.Value / 2L, // TIME_BYTES, 16-bit mono
                1 => (long)time.Value * _sampleRate / 1000L, // TIME_MS
                _ => _lastReportedSamples
            };
            if (position > _totalSamples) position = _totalSamples;
            if (position > _lastReportedSamples) _lastReportedSamples = position;
        }

        return _lastReportedSamples;
    }

    private bool StopLocked()
    {
        if (!CleanupDeviceLocked()) return false;
        _sampleRate = 0;
        _totalSamples = 0;
        _lastReportedSamples = 0;
        _clock = null;
        return true;
    }

    private bool CleanupDeviceLocked()
    {
        LastStopError = 0;
        if (_handle != IntPtr.Zero)
        {
            // Never recycle either native-visible address while a driver can still write to it.
            if ((LastStopError = WaveOutReset(_handle)) != 0) return false;
            if (_headerPrepared && (LastStopError = WaveOutUnprepareHeader(_handle, ref Header,
                (uint)Marshal.SizeOf<WaveHdr>())) != 0) return false;
            _headerPrepared = false;
            if ((LastStopError = WaveOutClose(_handle)) != 0) return false;
            _handle = IntPtr.Zero;
        }

        _headerPrepared = false;
        Header = default;
        if (_bufferPin.IsAllocated) _bufferPin.Free();
        if (_headerLifetime.IsAllocated) _headerLifetime.Free();
        return true;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WaveFormatEx
    {
        public ushort FormatTag;
        public ushort Channels;
        public uint SamplesPerSec;
        public uint AvgBytesPerSec;
        public ushort BlockAlign;
        public ushort BitsPerSample;
        public ushort Size;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WaveHdr
    {
        public IntPtr Data;
        public uint BufferLength;
        public uint BytesRecorded;
        public IntPtr User;
        public uint Flags;
        public uint Loops;
        public IntPtr Next;
        public IntPtr Reserved;
    }

    [StructLayout(LayoutKind.Sequential, Size = 12)] // DWORD plus the full 8-byte WinMM union
    private struct MmTime
    {
        public uint Type;
        public uint Value;
    }

    // winmm exports the waveOut* entry points with a lowercase 'w' and ExactSpelling disables the A/W
    // suffix search, so every entry point is named explicitly.
    [DllImport("winmm.dll", EntryPoint = "waveOutOpen", ExactSpelling = true)]
    private static extern uint WaveOutOpen(
        out IntPtr hwo,
        uint uDeviceID,
        ref WaveFormatEx pwfx,
        IntPtr dwCallback,
        IntPtr dwInstance,
        uint fdwOpen);

    [DllImport("winmm.dll", EntryPoint = "waveOutPrepareHeader", ExactSpelling = true)]
    private static extern uint WaveOutPrepareHeader(IntPtr hwo, ref WaveHdr pwh, uint cbwh);

    [DllImport("winmm.dll", EntryPoint = "waveOutWrite", ExactSpelling = true)]
    private static extern uint WaveOutWrite(IntPtr hwo, ref WaveHdr pwh, uint cbwh);

    [DllImport("winmm.dll", EntryPoint = "waveOutReset", ExactSpelling = true)]
    private static extern uint WaveOutReset(IntPtr hwo);

    [DllImport("winmm.dll", EntryPoint = "waveOutUnprepareHeader", ExactSpelling = true)]
    private static extern uint WaveOutUnprepareHeader(IntPtr hwo, ref WaveHdr pwh, uint cbwh);

    [DllImport("winmm.dll", EntryPoint = "waveOutClose", ExactSpelling = true)]
    private static extern uint WaveOutClose(IntPtr hwo);

    [DllImport("winmm.dll", EntryPoint = "waveOutGetPosition", ExactSpelling = true)]
    private static extern uint WaveOutGetPosition(IntPtr hwo, ref MmTime pmmt, uint cbmmt);
}

using System.Numerics;

namespace FuFuVrm;

/// <summary>Caller-owned audio sink. Stop must silence pending samples before returning.</summary>
public interface IInterruptiblePlayback : ISpeechPlaybackSource
{
    void Stop();
}

/// <summary>
/// Bounded input scheduler owned by CharacterController. Call from the simulation thread, including
/// cancellation. A transport must marshal commands onto that thread. No threads, devices or timers
/// are started here; CharacterController.Step advances both the timeline and the rig exactly once.
/// </summary>
public sealed partial class AvatarDrive
{
    public const int MaxPending = 256, MaxSources = 16, MaxReceipts = 256;
    public const int MaxHoldUs = 2_000_000, MaxLookAheadUs = 5_000_000;
    public const float ReleaseSeconds = 0.15f;
    private readonly AvatarRuntime _runtime;
    private readonly LipSyncController _lipSync;
    private readonly List<DriveFrame> _pending = [];
    private readonly Dictionary<string, long> _delivered = new(StringComparer.Ordinal);
    private readonly Queue<DriveReceipt> _receipts = new(MaxReceipts);
    private readonly Dictionary<Channel, Layer> _layers = [];
    private readonly List<Channel> _remove = [];
    private double _elapsedUs;
    private long _lastTrafficUs;
    private bool _disconnected;
    private IInterruptiblePlayback? _audio;
    private int _utterance;
    public long PlaybackFailures { get; private set; }

    internal AvatarDrive(AvatarRuntime runtime, LipSyncController lipSync)
    {
        _runtime = runtime;
        _lipSync = lipSync;
    }

    public long Session { get; private set; }
    public long Turn { get; private set; }
    public bool IsOpen { get; private set; }
    public long TimeUs => (long)Math.Round(_elapsedUs);
    public int Pending => _pending.Count;
    public int ActiveChannels => _layers.Count;
    public long Dropped { get; private set; }
    public long Applied { get; private set; }
    public long LostReceipts { get; private set; }
    public long SkippedTimeUs { get; private set; }
    public bool TryReadReceipt(out DriveReceipt value) => _receipts.TryDequeue(out value);

    public DriveState Snapshot()
    {
        var pose = _runtime.Pose;
        Vector3? World(HumanoidBone b) => pose.TryGetHumanoidWorldPosition(b, out var p) ? p : null;
        return new(Session, Turn, IsOpen, TimeUs, Pending, ActiveChannels, Applied, Dropped, LostReceipts,
            pose.RootPosition, (pose.RootYawRadians - pose.Document.DefaultForwardYawRadians) * VrmMath.RadToDeg,
            World(HumanoidBone.Head), World(HumanoidBone.LeftHand), World(HumanoidBone.RightHand),
            PlaybackFailures, _lipSync.PlaybackSeconds, SkippedTimeUs);
    }

    /// <summary>Only the host opens a turn. Session and turn IDs increase; reconnect starts a new session.</summary>
    public bool BeginTurn(long session, long turn)
    {
        if (session <= 0 || turn <= 0 || session < Session || (session == Session && (_disconnected || turn <= Turn))) return false;
        if (IsOpen) Close(DriveStatus.Cancelled);
        if (session != Session) _elapsedUs = 0;
        Session = session;
        _disconnected = false;
        Turn = turn;
        IsOpen = true;
        _lastTrafficUs = TimeUs;
        Report(DriveStatus.Began);
        return true;
    }

    /// <summary>Bind an already started buffer. Its device head is polled by fixed steps until stopped.</summary>
    public bool BindSpeech(long session, long turn, SpeechVisemeTrack track, IInterruptiblePlayback source)
    {
        ArgumentNullException.ThrowIfNull(track);
        ArgumentNullException.ThrowIfNull(source);
        if (!IsOpen || session != Session || turn != Turn || !TryReadHead(source, out var head)) return false;
        if (!ReferenceEquals(_audio, source)) StopOutput();
        _audio = source;
        _utterance = _lipSync.PlayTrack(track);
        _lipSync.SyncPlayback(head);
        _lastTrafficUs = TimeUs;
        return true;
    }

    private bool TryReadHead(IInterruptiblePlayback sink, out SpeechPlaybackHead head)
    {
        try
        {
            if (sink.TryGetPlaybackHead(out head) && head.IsValid) return true;
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException)
        {
            // Device removal or concurrent disposal must not freeze pose processing.
        }
        PlaybackFailures++;
        head = default;
        return false;
    }

    private void StopOutput()
    {
        var sink = _audio;
        _audio = null;
        _utterance = 0;
        try { sink?.Stop(); }
        catch (Exception ex) when (ex is IOException or InvalidOperationException) { PlaybackFailures++; }
    }

    internal void StopSpeech()
    {
        StopOutput();
        _lipSync.StopSpeaking();
    }

    private void SyncOutput()
    {
        if (_audio is null) return;
        if (_lipSync.CurrentUtteranceId != _utterance) { StopOutput(); return; }
        if (!TryReadHead(_audio, out var head))
        {
            _lipSync.NotifyStreamStalled();
            return;
        }
        var previous = _lipSync.PlaybackSeconds;
        _lipSync.SyncPlayback(head);
        if (_lipSync.PlaybackSeconds > previous) _lastTrafficUs = TimeUs;
        if (!head.IsRunning && _lipSync.PlaybackState == SpeechPlaybackState.Completed) StopOutput();
    }

    public bool Cancel(long session, long turn) => End(session, turn, DriveStatus.Cancelled);
    public bool Complete(long session, long turn) => End(session, turn, DriveStatus.Completed);
    public bool Disconnect(long session, long turn) => End(session, turn, DriveStatus.Disconnected);

    private bool End(long session, long turn, DriveStatus status)
    {
        if (!IsOpen || session != Session || turn != Turn) return false;
        Close(status);
        return true;
    }

    private void Close(DriveStatus status)
    {
        IsOpen = false;
        _disconnected = status == DriveStatus.Disconnected;
        Dropped += _pending.Count;
        _pending.Clear();
        _delivered.Clear();
        foreach (var layer in _layers.Values) layer.Clear();
        _runtime.LeftArmReach.Release();
        _runtime.RightArmReach.Release();
        _runtime.LookAt.Release();
        _runtime.Locomotion.Stop();
        _streamWalking = false;
        _leftAnchor = _rightAnchor = null;
        // Stop audio synchronously; body layers fade to the live local pose independently.
        StopSpeech();
        Report(status);
    }

    /// <summary>Queue a snapshot. Reordered future frames are permitted until a higher sequence has played.</summary>
    public DriveStatus Submit(DriveFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        if (!IsOpen || frame.Session != Session || frame.Turn != Turn) return Reject(frame, DriveStatus.WrongTurn);
        if (frame.Version != 1) return Reject(frame, DriveStatus.Unsupported);
        if (!Valid(frame) || frame.AtUs > TimeUs + MaxLookAheadUs) return Reject(frame, DriveStatus.Invalid);
        if (TimeUs - frame.AtUs >= frame.HoldUs) return Reject(frame, DriveStatus.Expired);
        var known = _delivered.TryGetValue(frame.Source, out var last);
        if (frame.Sequence <= last) return Reject(frame, DriveStatus.Stale);
        if (Pending >= MaxPending || (!known && _delivered.Count >= MaxSources)) return Reject(frame, DriveStatus.Full);
        var index = _pending.Count;
        for (var i = 0; i < _pending.Count; i++)
        {
            var other = _pending[i];
            if (other.Sequence == frame.Sequence && other.Source == frame.Source) return Reject(frame, DriveStatus.Stale);
            if (index == _pending.Count && CompareTime(frame, other) < 0) index = i;
        }
        _delivered.TryAdd(frame.Source, 0);
        _pending.Insert(index, frame with { Bones = [.. frame.Bones], Expressions = [.. frame.Expressions] });
        _lastTrafficUs = TimeUs;
        return DriveStatus.Queued;
    }

    private static int CompareTime(DriveFrame a, DriveFrame b)
    {
        var t = a.AtUs.CompareTo(b.AtUs);
        if (t != 0) return t;
        var s = string.CompareOrdinal(a.Source, b.Source);
        return s != 0 ? s : a.Sequence.CompareTo(b.Sequence);
    }

    private static bool Valid(DriveFrame f)
    {
        static bool Unit(float w) => w is >= 0 and <= 1;
        if (f.Walk is { } walk && (!VrmMath.IsFinite(walk.Velocity) || !float.IsFinite(walk.FacingDegrees) ||
            f.YawDegrees.HasValue || f.RootWorld.HasValue)) return false;
        if (string.IsNullOrWhiteSpace(f.Source) || f.Source.Length > 64 || f.AtUs < 0 || f.Sequence <= 0 ||
            f.HoldUs is <= 0 or > MaxHoldUs || f.Priority is < 0 or > 255 || !Unit(f.Weight) ||
            ((f.Parts | f.Release) & ~DrivePart.All) != 0 || f.Bones is null or { Length: > 55 } ||
            f.Expressions is null or { Length: > 64 } || f.YawDegrees is { } yaw && !float.IsFinite(yaw) ||
            f.LeftContact is { } left && !Unit(left) || f.RightContact is { } right && !Unit(right) ||
            f.GazeWorld is { } g && !VrmMath.IsFinite(g) || f.RootWorld is { } r && !VrmMath.IsFinite(r)) return false;
        foreach (var b in f.Bones)
            if (!VrmMath.IsRotation(b.Rotation)) return false;
        foreach (var e in f.Expressions)
            if (string.IsNullOrWhiteSpace(e.Name) || e.Name.Length > 128 || !Unit(e.Weight)) return false;
        return true;
    }

    /// <summary>Age leases across time dropped by the presentation clock, without integrating that gap as one step.</summary>
    public void SkipElapsed(float seconds)
    {
        if (!float.IsFinite(seconds) || seconds < 0) throw new ArgumentOutOfRangeException(nameof(seconds));
        if (seconds == 0 || Session == 0) return;
        // A discontinuity this large always terminates the stream. Bound the conversion to microseconds.
        var gap = (long)Math.Round(Math.Min(seconds, 86_400f) * 1_000_000d);
        SkippedTimeUs += gap;
        _elapsedUs += gap;
        if (IsOpen && gap > MaxLookAheadUs + MaxHoldUs) Close(DriveStatus.TimedOut);
        // Age release envelopes too. A fully skipped hold+release must never show up on resume.
        _remove.Clear();
        foreach (var (key, layer) in _layers)
            if (layer.ExpiredBefore(TimeUs - (long)Math.Round(ReleaseSeconds * 1_000_000d), seconds))
            {
                if (key == Gaze) _runtime.LookAt.Release();
                if (key == Walk) { _runtime.Locomotion.Stop(); _streamWalking = false; }
                _remove.Add(key);
            }
        foreach (var key in _remove) _layers.Remove(key);
    }

    internal void BeginStep(float dt)
    {
        if (Session == 0) return;
        // Recover nominal 60 Hz instead of accumulating the float representation error over long calls.
        var hz = Math.Round(1d / dt);
        _elapsedUs += ((float)(1d / hz) == dt ? 1d / hz : dt) * 1_000_000d;
        if (!IsOpen && _layers.Count == 0) return;
        while (_pending.Count > 0 && _pending[0].AtUs <= TimeUs)
        {
            var f = _pending[0];
            _pending.RemoveAt(0);
            if (f.Sequence <= _delivered[f.Source]) { Reject(f, DriveStatus.Stale); continue; }
            _delivered[f.Source] = f.Sequence;
            if (TimeUs - f.AtUs >= f.HoldUs) { Reject(f, DriveStatus.Expired); continue; }
            _lastTrafficUs = TimeUs;
            var skipped = Route(f);
            Applied++;
            Report(skipped == 0 ? DriveStatus.Applied : DriveStatus.Partial, f, skipped);
        }
        SyncOutput();
        if (IsOpen && Pending == 0 && TimeUs - _lastTrafficUs >= MaxHoldUs) Close(DriveStatus.TimedOut);
        _remove.Clear();
        foreach (var (key, layer) in _layers)
            if (!layer.Select(TimeUs, dt)) _remove.Add(key);
        foreach (var key in _remove) _layers.Remove(key);
        ApplyWalking();
    }

    private DriveStatus Reject(DriveFrame frame, DriveStatus status)
    {
        Dropped++;
        Report(status, frame);
        return status;
    }

    private void Report(DriveStatus status, DriveFrame? f = null, int skipped = 0)
    {
        if (_receipts.Count == MaxReceipts) { _receipts.Dequeue(); LostReceipts++; }
        var name = f?.Source is { Length: <= 64 } s ? s : string.Empty;
        _receipts.Enqueue(new(f?.Session ?? Session, f?.Turn ?? Turn, name, f?.Sequence ?? 0, TimeUs, status, skipped));
    }
}

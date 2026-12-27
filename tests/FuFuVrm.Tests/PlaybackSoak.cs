using System.Diagnostics;
using System.Numerics;
using FuFuVrm;
using FuFuVrm.Stage;

internal static class PlaybackSoak
{
    private const int Rate = 16_000;
    private const int Hz = 60;
    private const int FramesPerTurn = 3 * Hz;
    private sealed class ReplayHead : IInterruptiblePlayback
    {
        public int Frame;
        public bool Stopped;
        public bool TryGetPlaybackHead(out SpeechPlaybackHead head)
        {
            // Inject a 100 ms loss of progress, then recover onto the live media clock.
            var stamp = Frame is >= 60 and < 66 ? 60 : Frame;
            head = new(stamp * Rate / Hz, Rate, !Stopped && stamp == Frame, (double)Frame / Hz);
            return !Stopped;
        }
        public void Stop() => Stopped = true;
    }

    public static void Replay() => Run(600, false);

    public static void Run(int seconds, bool useDevice, string? model = null, string? animation = null)
    {
        if (seconds < 3 || seconds > 3600 || seconds % 3 != 0) throw new ArgumentOutOfRangeException(nameof(seconds));
        using var device = new PcmPlaybackDevice();
        var c = new CharacterController(model is null ? ProceduralAvatarBuilder.CreateCyberIdolTestAvatar() : VrmLoader.LoadFromFile(model));
        if (animation is not null)
        {
            var clip = VrmLoader.LoadAnimationsFromFile(animation).First();
            if (clip.Channels.Count == 0) throw new InvalidDataException("No animation channels in the test file.");
            c.RegisterClipSlot("soak", clip);
            if (!c.TryPlayBaseSlot("soak", 0f)) throw new InvalidOperationException("No active test clip.");
            Console.WriteLine($"soak file bones={c.Runtime.Document.HumanoidBones.Count} clipChannels={clip.Channels.Count}");
        }
        var d = c.Drive;
        var annotations = Enumerable.Range(0, 16).Select(i => new SpeechPinyinAnnotation(
            new[] { "ni3", "hao3", "shi4", "jie4" }[i % 4], i * .25, .20));
        var track = SpeechVisemeTrack.FromPinyinAnnotations(annotations, "annotated timing fixture, no voice");
        var silence = new short[4 * Rate];
        var wall = Stopwatch.StartNew();
        var worstLag = 0d;
        var worstStopMs = 0d;
        var activity = 0;
        var restarts = 0;
        var maxQueue = 0;
        var maxClockDifference = 0d;
        var maxFirstProgressSeconds = 0d;
        var vowels = new[] { "aa", "ih", "ou", "ee", "oh" };
        var speech = new Dictionary<string, float>(vowels.Length);
        var maxMouthError = 0f;
        long firstReceiptCount = 0;
        var minProgress = long.MaxValue;
        var loops = seconds / 3;
        for (int turn = 1; turn <= loops; turn++)
        {
            long session = 1 + (turn - 1) / 5;
            if (!d.BeginTurn(session, turn)) throw new InvalidOperationException("turn did not open");
            var fake = new ReplayHead();
            IInterruptiblePlayback sink = useDevice ? device : fake;
            if (useDevice && !device.TryPlayPcm16(silence, Rate))
                throw new InvalidOperationException("No Windows PCM output available. This is not a successful device test.");
            if (!d.BindSpeech(session, turn, track, sink)) throw new InvalidOperationException("No playback head");
            long progress = 0;
            var start = wall.Elapsed.TotalSeconds;
            for (var n = 1; n <= FramesPerTurn; n++)
            {
                if (useDevice)
                {
                    var deadline = start + (double)n / Hz;
                    while (wall.Elapsed.TotalSeconds < deadline) Thread.Sleep(1);
                    worstLag = Math.Max(worstLag, wall.Elapsed.TotalSeconds - deadline);
                    if (n == 40 && turn == 1) GC.Collect(2, GCCollectionMode.Forced, true, true);
                }
                else fake.Frame = n;
                if (n % 6 == 1)
                {
                    var f = new DriveFrame(session, turn, "motion", n, d.TimeUs)
                    {
                        GazeWorld = new(MathF.Sin(n / 10f), 1.3f, 2),
                        Bones = [new(HumanoidBone.RightUpperArm, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, .4f * MathF.Sin(n / 40f)))]
                    };
                    if (d.Submit(f) != DriveStatus.Queued) throw new InvalidOperationException("current input rejected");
                    maxQueue = Math.Max(maxQueue, d.Pending);
                }
                c.Step(1f / Hz);
                while (d.TryReadReceipt(out var r)) if (r.Status == DriveStatus.Applied && r.Sequence == 1) firstReceiptCount++;
                if (c.LipSync.CurrentOpenness > .1f) activity++;
                // No mood or manual vowel inputs here. The host output should track the actual
                // speech envelope exactly, even after a device jump; VRMA may add its own weight.
                speech.Clear();
                c.LipSync.CopyTo(speech, static name => name);
                foreach (var vowel in vowels)
                {
                    var host = speech.GetValueOrDefault(vowel);
                    var pose = c.Runtime.Pose;
                    var combined = Math.Max(host, pose.GetAnimationExpressionWeight(vowel));
                    maxMouthError = Math.Max(maxMouthError, Math.Abs(c.Expressions.GetWeight(vowel) - host));
                    maxMouthError = Math.Max(maxMouthError, Math.Abs(pose.GetExpressionWeight(vowel) - combined));
                }
                if (!d.IsOpen || c.Runtime.Pose.WorldMatrices.Any(m => !float.IsFinite(m.GetDeterminant()) || !VrmMath.IsFinite(m.Translation)))
                    throw new InvalidOperationException("invalid pose or unexpected turn closure");
                if (progress == 0 && c.LipSync.PlaybackSeconds > 0)
                    maxFirstProgressSeconds = Math.Max(maxFirstProgressSeconds, useDevice ? wall.Elapsed.TotalSeconds - start : (double)n / Hz);
                progress = (long)Math.Round(c.LipSync.PlaybackSeconds * Rate);
                maxClockDifference = Math.Max(maxClockDifference, Math.Abs(c.LipSync.PlaybackSeconds - (double)n / Hz));
            }
            minProgress = Math.Min(minProgress, progress);
            var stop = Stopwatch.GetTimestamp();
            var success = turn % 5 == 0 ? d.Disconnect(session, turn) : d.Cancel(session, turn);
            worstStopMs = Math.Max(worstStopMs, Stopwatch.GetElapsedTime(stop).TotalMilliseconds);
            if (turn % 5 == 0) restarts++;
            if (!success || d.IsOpen || d.Pending != 0 || c.LipSync.IsSpeaking || (useDevice ? device.IsPlaying : !fake.Stopped))
                throw new InvalidOperationException("turn did not synchronously stop");
            if (d.Submit(new(session, turn, "motion", 999, d.TimeUs)) != DriveStatus.WrongTurn)
                throw new InvalidOperationException("previous turn resurrected");
            if (useDevice && (turn == 1 || turn % 10 == 0))
                Console.WriteLine($"device t={wall.Elapsed.TotalSeconds:F2}s turn={turn}/{loops} samples={progress} lagMax={worstLag * 1000:F2}ms");
        }
        for (var i = 0; i < 30; i++) c.Step(1f / Hz);
        var tm = c.LipSync.Telemetry;
        Console.WriteLine($"soak mode={(useDevice ? "Windows waveOut silent PCM" : "injected replay")} duration={seconds}s wall={wall.Elapsed.TotalSeconds:F3}s turns={loops} disconnects={restarts} steps={seconds*Hz} firstReceipts={firstReceiptCount} applied={d.Applied} rejectedLate={d.Dropped} pendingMax={maxQueue} lostReceipts={d.LostReceipts} minPlayedSamples={minProgress} activeMouthSteps={activity} maxPlaybackVsTickMs={maxClockDifference * 1000:F3} eventP95ms={tm.EventDeviationP95Seconds * 1000:F3} underruns={tm.UnderrunCount} recoveries={tm.UnderrunRecoveryCount} stopMaxMs={worstStopMs:F3}");
        Console.WriteLine($"visemes total={tm.EventsTotal} applied={tm.EventsApplied} missed={tm.EventsMissed} cancelled={tm.EventsDroppedByCancel} late={tm.EventsDroppedLate} skipped={tm.EventsDroppedByJump} ended={tm.EventsDroppedAtEnd} p50ms={tm.EventDeviationP50Seconds * 1000:F3} maxMs={tm.EventDeviationMaxSeconds * 1000:F3} window={tm.EventDeviationSampleCount} firstProgressMaxMs={maxFirstProgressSeconds * 1000:F3} maxStallMs={tm.MaxUnderrunSeconds * 1000:F3}");
        Console.WriteLine($"poseVowelChecks={loops * FramesPerTurn * vowels.Length} maxWeightError={maxMouthError:E3} seeks={tm.SeekCount} schedulingLagMaxMs={worstLag * 1000:F3}");
        if (!(maxMouthError <= 1e-5f)) throw new InvalidOperationException("Mouth pose diverged from playback envelope");
        if (tm.EventsTotal != tm.EventsApplied + tm.EventsMissed + tm.EventsDroppedByCancel + tm.EventsDroppedLate + tm.EventsDroppedByJump + tm.EventsDroppedAtEnd)
            throw new InvalidOperationException("Missing viseme accounting");
        if (d.Applied != loops * 30 || d.Dropped != loops || d.LostReceipts != 0 || d.ActiveChannels != 0 ||
            minProgress < Rate || activity == 0 || firstReceiptCount != loops || d.PlaybackFailures > 0 ||
            (!useDevice && (tm.UnderrunCount < loops || tm.UnderrunRecoveryCount < loops)))
            throw new InvalidOperationException("soak acceptance failed");
    }
}

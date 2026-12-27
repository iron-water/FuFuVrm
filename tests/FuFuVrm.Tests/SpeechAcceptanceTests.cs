using System.Numerics;
using FuFuVrm;
using FuFuVrm.Stage;

namespace FuFuVrm.Tests;

/// <summary>
/// Offline acceptance checks for the non-neural speech (A5/C1/C2) and gaze work:
/// pinyin-final → VRM vowel mapping, time/ phoneme annotated Chinese viseme tracks, monotonic device playback
/// head mapping, render-frame independence, seek/end/stall/late/cancel handling, telemetry drift & event
/// deviation, RMS/text fallback, non-finite protection and eyes-lead-head look-at damping/reset.
/// Real Windows waveOut playback is intentionally NOT exercised here (no audio device in CI); only the idle /
/// empty-input safety contract of <see cref="PcmPlaybackDevice"/> is checked.
/// </summary>
internal static class SpeechAcceptanceTests
{
    public static void Run()
    {
        var failures = new List<string>();
        foreach (var (name, action) in new (string Name, Action Run)[]
        {
            ("PinyinFinals_MapToVrmVowels", PinyinFinalsMapToVrmVowels),
            ("ChineseTrack_AnnotatedAndEstimatedTiming", ChineseTrackAnnotatedAndEstimatedTiming),
            ("PlaybackClock_MonotonicSampleMapping", PlaybackClockMonotonicSampleMapping),
            ("LipSync_TrackFollowsPlaybackHeadNotRenderFrames", TrackFollowsPlaybackHeadNotRenderFrames),
            ("LipSync_SeekJumpAndCompletion", SeekJumpAndCompletion),
            ("LipSync_LateSubmissionAndCancellation", LateSubmissionAndCancellation),
            ("LipSync_UnderrunAndRecovery", UnderrunAndRecovery),
            ("LipSync_DriftAndEventDeviationQuantiles", DriftAndEventDeviationQuantiles),
            ("LipSync_NonFiniteProtection", NonFiniteProtection),
            ("LipSync_LegacyRmsAndTextFallbackRetained", LegacyRmsAndTextFallbackRetained),
            ("LookAt_EyesLeadHeadDampingAndReset", EyesLeadHeadDampingAndReset),
            ("Playback_AdapterContractAndDeviceIdleSafety", AdapterContractAndDeviceIdleSafety)
        })
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                failures.Add($"{name}: {ex.Message}");
            }
        }

        if (failures.Count > 0)
            throw new InvalidOperationException("SpeechAcceptanceTests failed:\n - " + string.Join("\n - ", failures));
    }

    // ---------------------------------------------------------------- helpers

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void AssertNear(double actual, double expected, double tolerance, string label)
    {
        if (!double.IsFinite(actual) || Math.Abs(actual - expected) > tolerance)
            throw new InvalidOperationException($"{label}: expected {expected} ± {tolerance}, actual {actual}");
    }

    private static void AssertThrows<TException>(Action action, string label) where TException : Exception
    {
        try
        {
            action();
        }
        catch (TException)
        {
            return;
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException($"{label}: expected {typeof(TException).Name}, got {ex.GetType().Name}: {ex.Message}");
        }
        throw new InvalidOperationException($"{label}: expected {typeof(TException).Name}, but nothing was thrown");
    }

    private static Dictionary<string, float> CopyVowels(LipSyncController lip)
    {
        var targets = new Dictionary<string, float>(StringComparer.Ordinal);
        lip.CopyTo(targets, static key => key);
        return targets;
    }

    private static float Weight(Dictionary<string, float> targets, string key) =>
        targets.TryGetValue(key, out var value) ? value : 0f;

    private static float RotationAngle(Quaternion q)
    {
        var w = Math.Clamp(MathF.Abs(q.W), 0f, 1f);
        return 2f * MathF.Acos(w);
    }

    private sealed class FakePlaybackSource : ISpeechPlaybackSource
    {
        public SpeechPlaybackHead? Head { get; set; }

        public bool TryGetPlaybackHead(out SpeechPlaybackHead head)
        {
            if (Head is { } value)
            {
                head = value;
                return true;
            }
            head = default;
            return false;
        }
    }

    // ---------------------------------------------------------------- Chinese pinyin → VRM vowel mapping

    private static void PinyinFinalsMapToVrmVowels()
    {
        var cases = new (string Pinyin, string Expected)[]
        {
            ("ni3", "ih"), ("nǐ", "ih"), ("hao3", "aa"), ("hǎo", "aa"),
            ("zhong", "oh"), ("guo", "oh"), ("ren2", "ee"), ("min2", "ih"),
            ("lv4", "ou"), ("lü4", "ou"), ("nu:3", "ou"), ("ju4", "ou"), ("jun1", "ou"), ("juan1", "aa"),
            ("dun4", "ee"), ("yuan2", "aa"), ("yue4", "ee"), ("yun2", "ou"), ("yu3", "ou"),
            ("er4", "ee"), ("shi4", "ih"), ("zhi3", "ih"), ("wo3", "oh"), ("wu3", "ou"),
            ("you3", "oh"), ("yao4", "aa"), ("ye3", "ee"), ("wen2", "ee"), ("ying1", "ih"), ("yong3", "oh"),
            ("ai4", "aa"), ("ei4", "ee"), ("ao2", "aa"), ("ou3", "oh"), ("an1", "aa"), ("en1", "ee"),
            ("ang2", "aa"), ("eng1", "ee"), ("iang", "aa"), ("iong", "oh"), ("üe", "ee"), ("uan", "aa"),
            ("xue2", "ee"), ("qiong2", "oh"), ("shui3", "ee"), ("hui4", "ee"), ("liu2", "oh"), ("niao3", "aa"),
            ("  NI3 ", "ih")
        };

        foreach (var (pinyin, expected) in cases)
        {
            var actual = SpeechPinyin.MapSyllable(pinyin);
            Assert(actual == expected, $"pinyin '{pinyin}' expected vowel {expected}, got {actual ?? "<null>"}");
        }

        foreach (var bad in new[] { "hello", "xyz", "m", "ng", "", "   ", null })
            Assert(SpeechPinyin.MapSyllable(bad) is null, $"pinyin '{bad ?? "<null>"}' should not map to a vowel");

        Assert(SpeechPinyin.TryMapSyllable("ni3", out var vowel, out var final) && vowel == "ih" && final == "i", "ni3 final should be 'i'.");
        Assert(SpeechPinyin.TryMapSyllable("jun1", out vowel, out final) && vowel == "ou" && final == "ün", "jun1 should map to final 'ün'.");
        Assert(SpeechPinyin.TryMapSyllable("lv4", out vowel, out final) && vowel == "ou" && final == "ü", "lv4 should normalize v -> ü.");

        Assert(SpeechPinyin.IsVrmVowel("aa") && SpeechPinyin.IsVrmVowel("oh"), "VRM vowel check failed for valid keys.");
        Assert(!SpeechPinyin.IsVrmVowel("rest") && !SpeechPinyin.IsVrmVowel(null), "VRM vowel check accepted an invalid key.");
        Assert(SpeechPinyin.VrmVowelKeys.Count == 5, "Expected five VRM vowel keys.");
        Assert(SpeechPinyin.MapFinal("iang") == "aa" && SpeechPinyin.MapFinal("iong") == "oh", "Bare final mapping failed.");
    }

    // ---------------------------------------------------------------- annotated Chinese viseme track

    private static void ChineseTrackAnnotatedAndEstimatedTiming()
    {
        var track = SpeechVisemeTrack.FromPinyinAnnotations(
        [
            new SpeechPinyinAnnotation("ni3", 0.00, 0.12, 0.9f),
            new SpeechPinyinAnnotation("hao3", 0.14, 0.18, 0.9f),
            new SpeechPinyinAnnotation("wo3", 0.34, 0.16, 0.8f),
            new SpeechPinyinAnnotation("ai4", 0.52, 0.20, 0.9f),
            new SpeechPinyinAnnotation("nv3", 0.74, 0.16, 0.85f)
        ]);

        Assert(track.TimingSource == SpeechTimingSource.PhonemeTimed && track.IsPhonemeAnnotated, "Explicit annotations must be PhonemeTimed.");
        Assert(track.Count == 5, $"Expected 5 events, got {track.Count}.");
        AssertNear(track.DurationSeconds, 0.90, 1e-9, "Track duration");

        var expectedVowels = new[] { "ih", "aa", "oh", "aa", "ou" };
        for (var i = 0; i < expectedVowels.Length; i++)
            Assert(track.Events[i].Vowel == expectedVowels[i], $"Event {i} expected {expectedVowels[i]}, got {track.Events[i].Vowel}");

        var mid = track.Sample(0.06);
        Assert(mid.Active && mid.Vowel == "ih" && mid.EventIndex == 0, "Sample at 0.06s should be the first (ni3/ih) event.");
        AssertNear(mid.Openness, 0.9, 1e-4, "Bell peak openness at mid-event");

        Assert(!track.Sample(0.13).Active, "Gap between annotations must be rest.");
        Assert(track.Sample(0.23).Vowel == "aa", "Sample at 0.23s should be hao3 → aa.");
        Assert(track.Sample(0.39).Vowel == "oh", "Sample at 0.39s should be wo3 → oh.");
        Assert(track.Sample(0.60).Vowel == "aa", "Sample at 0.60s should be ai4 → aa.");
        Assert(track.Sample(0.82).Vowel == "ou", "Sample at 0.82s should be nv3 → ou.");
        AssertNear(track.Sample(0.82).Openness, 0.85, 1e-4, "nv3 peak openness");
        Assert(!track.Sample(track.DurationSeconds).Active, "Past the end the track must rest.");
        Assert(!track.Sample(double.NaN).Active && !track.Sample(double.PositiveInfinity).Active && !track.Sample(-0.5).Active,
            "Non-finite / negative sample times must return rest.");

        var estimated = SpeechVisemeTrack.FromPinyinText("ni3 hao3");
        Assert(estimated.TimingSource == SpeechTimingSource.Estimated && !estimated.IsPhonemeAnnotated,
            "Uniform pinyin text timing must not claim alignment (IsPhonemeAnnotated=false).");
        Assert(estimated.Count == 2 && estimated.Events[0].Vowel == "ih" && estimated.Events[1].Vowel == "aa",
            "FromPinyinText should map ni3→ih and hao3→aa.");
        AssertNear(estimated.Events[1].StartSeconds, 0.17, 1e-9, "Estimated syllable start");

        var punctuated = SpeechVisemeTrack.FromPinyinText("ni3, hao3", syllableSeconds: 0.10, punctuationPauseSeconds: 0.05);
        AssertNear(punctuated.Events[1].StartSeconds, 0.15, 1e-9, "Punctuation pause should delay the next syllable");

        AssertThrows<ArgumentException>(() => SpeechVisemeTrack.Create([], SpeechTimingSource.PhonemeTimed), "Empty track");
        AssertThrows<ArgumentException>(() => SpeechVisemeEvent.FromPinyin(0.0, 0.1, "hello world"), "Unmappable pinyin event");
        AssertThrows<ArgumentException>(() => SpeechVisemeEvent.FromVowel(0.0, 0.1, "rest"), "Invalid vowel key");
        AssertThrows<ArgumentOutOfRangeException>(() => SpeechVisemeEvent.FromVowel(0.0, 0.0, "aa"), "Zero-duration event");
    }

    // ---------------------------------------------------------------- monotonic playback head clock

    private static void PlaybackClockMonotonicSampleMapping()
    {
        var clock = new SpeechPlaybackClock();

        var first = clock.Observe(new SpeechPlaybackHead(0, 1000, true));
        Assert(first.HasPosition && first.PositionSeconds == 0d && !first.Advanced && !first.Jumped, "First observation baseline");
        Assert(!clock.Observe(new SpeechPlaybackHead(100, 0, true)).HasPosition, "SampleRate 0 must be invalid.");
        Assert(!clock.Observe(new SpeechPlaybackHead(-1, 1000, true)).HasPosition, "Negative sample position must be invalid.");
        Assert(clock.InvalidObservationCount == 2, "Invalid observations must be counted.");

        var a1 = clock.Observe(new SpeechPlaybackHead(500, 1000, true));
        Assert(a1.Advanced && !a1.Jumped, "Forward observation must advance.");
        AssertNear(a1.PositionSeconds, 0.5, 1e-9, "500 samples @1000Hz");
        AssertNear(a1.DeltaSeconds, 0.5, 1e-9, "Delta seconds");

        var same = clock.Observe(new SpeechPlaybackHead(500, 1000, true));
        Assert(!same.Advanced, "Repeated sample position must not advance.");
        AssertNear(same.PositionSeconds, 0.5, 1e-9, "Held position");

        var backward = clock.Observe(new SpeechPlaybackHead(300, 1000, true));
        Assert(backward.BackwardAnomaly && backward.SourceDiscontinuity && !backward.Advanced, "Backward counter must be an anomaly.");
        AssertNear(backward.PositionSeconds, 0.5, 1e-9, "Timeline must stay monotonic on backward counter");
        Assert(clock.BackwardAnomalyCount == 1, "Backward anomaly counter");

        var rebound = clock.Observe(new SpeechPlaybackHead(600, 1000, true));
        Assert(rebound.Advanced, "After rebinding the raw baseline, forward progress must resume.");
        AssertNear(rebound.PositionSeconds, 0.8, 1e-9, "300 samples after rebase");
        AssertNear(rebound.DeltaSeconds, 0.3, 1e-9, "Delta after rebase");

        var rate = clock.Observe(new SpeechPlaybackHead(600, 2000, true));
        Assert(rate.SourceDiscontinuity && !rate.Advanced, "Rate change must rebase without advancing.");
        AssertNear(rate.PositionSeconds, 0.8, 1e-9, "Timeline held across rate change");
        Assert(clock.RateChangeCount == 1, "Rate change counter");

        var rateAdvance = clock.Observe(new SpeechPlaybackHead(1000, 2000, true));
        AssertNear(rateAdvance.DeltaSeconds, 400 / 2000.0, 1e-9, "Delta with new rate");

        var seek = clock.Seek(0.25);
        Assert(seek.HasPosition && seek.Jumped, "Explicit seek must be reported as a jump.");
        AssertNear(seek.PositionSeconds, 0.25, 1e-9, "Seeked position");
        var afterSeek = clock.Observe(new SpeechPlaybackHead(5000, 2000, true));
        Assert(!afterSeek.Advanced && !afterSeek.Jumped, "First observation after seek only rebases the raw counter.");
        AssertNear(afterSeek.PositionSeconds, 0.25, 1e-9, "Seeked position kept across rebase");
        var afterSeekAdvance = clock.Observe(new SpeechPlaybackHead(5200, 2000, true));
        Assert(afterSeekAdvance.Advanced, "Forward progress after seek rebase.");
        AssertNear(afterSeekAdvance.PositionSeconds, 0.35, 1e-9, "Seek + 200 samples @2000Hz");

        Assert(!clock.Seek(double.NaN).HasPosition && !clock.Seek(-1d).HasPosition, "Invalid seeks must be ignored.");

        // 32-bit device counter wrap is unwrapped into forward samples.
        var wrapClock = new SpeechPlaybackClock();
        Assert(wrapClock.Observe(new SpeechPlaybackHead(4294963200L, 48000, true)).HasPosition, "Wrap baseline");
        var wrapped = wrapClock.Observe(new SpeechPlaybackHead(1000, 48000, true));
        Assert(wrapped.Advanced && wrapped.WrapDetected && !wrapped.BackwardAnomaly, "Wrap must advance forward.");
        AssertNear(wrapped.DeltaSeconds, 5096 / 48000.0, 1e-9, "Wrapped delta samples");
        Assert(wrapClock.WrapCount == 1, "Wrap counter");
        var wide = new SpeechPlaybackClock();
        var original = wide.Observe(new(8_000_000_000L, 48000, true));
        var reset = wide.Observe(new(1000, 48000, true));
        Assert(reset.BackwardAnomaly && !reset.WrapDetected && reset.PositionSeconds == original.PositionSeconds,
            "A 64-bit device restart must not be mistaken for a 32-bit wrap");
    }

    // ---------------------------------------------------------------- render-frame independence

    private static void TrackFollowsPlaybackHeadNotRenderFrames()
    {
        var lip = new LipSyncController();
        var track = SpeechVisemeTrack.FromPinyinAnnotations(
        [
            new SpeechPinyinAnnotation("ni3", 0.00, 0.10, 0.9f),
            new SpeechPinyinAnnotation("hao3", 0.12, 0.20, 0.9f)
        ]);

        var utterance = lip.PlayTrack(track);
        Assert(utterance > 0 && lip.CurrentUtteranceId == utterance, "PlayTrack must return the current utterance id.");
        Assert(lip.PlaybackState == SpeechPlaybackState.Playing && lip.IsSpeaking, "Track must start Playing.");

        Assert(lip.SyncPlayback(new SpeechPlaybackHead(0, 1000, true, 0.0)).HasPosition, "First head sync");
        Assert(lip.UsesExternalPlaybackClock, "Head sync must attach the external clock.");

        // The playhead moves with ZERO Step() calls: the timeline is independent of render frames.
        var advance = lip.SyncPlayback(new SpeechPlaybackHead(60, 1000, true, 0.06));
        Assert(advance.Advanced, "Head advance expected.");
        AssertNear(lip.PlaybackSeconds, 0.06, 1e-9, "PlaybackSeconds must follow the device head without Step()");
        Assert(lip.CurrentOpenness == 0f, "No render Step() yet, so no mouth output should have been consumed.");

        lip.Step(1f / 60f);
        var weights = CopyVowels(lip);
        Assert(Weight(weights, "ih") > 0.7f, $"Mouth should snap to the ni3/ih viseme at 0.06s (ih={Weight(weights, "ih")}).");
        Assert(Weight(weights, "aa") < 0.01f, "aa must stay closed during ni3.");

        // Head jumps over to the second event WITHOUT any intermediate render frames.
        lip.SyncPlayback(new SpeechPlaybackHead(200, 1000, true, 0.20));
        AssertNear(lip.PlaybackSeconds, 0.20, 1e-9, "Head sync past first event");

        for (var i = 0; i < 10; i++) lip.Step(1f / 60f);
        AssertNear(lip.PlaybackSeconds, 0.20, 1e-9, "Step() must not advance an externally clocked timeline");

        weights = CopyVowels(lip);
        Assert(Weight(weights, "aa") > 0.6f, $"Mouth should have followed the head to hao3/aa (aa={Weight(weights, "aa")}).");
        Assert(Weight(weights, "aa") > Weight(weights, "ih"), "aa must dominate ih after the head reached the second event.");

        var telemetry = lip.Telemetry;
        Assert(telemetry.EventsTotal == 2 && telemetry.EventsApplied == 2, "Both events must be applied.");
        Assert(telemetry.EventsMissed == 0 && telemetry.EventsDroppedLate == 0 && telemetry.EventsDroppedByJump == 0,
            "Normal head sync must not drop events.");
        AssertNear(telemetry.EventDeviationMaxSeconds, 0.08, 1e-9, "Event deviation: event 2 applied at 0.20 for a 0.12 start");
        Assert(telemetry.SyncCount == 3, $"Expected 3 head syncs, got {telemetry.SyncCount}.");
        Assert(telemetry.SeekCount == 0, "Small forward head movement is not a jump.");
    }

    // ---------------------------------------------------------------- seek / jump / completion

    private static void SeekJumpAndCompletion()
    {
        var track = SpeechVisemeTrack.FromPinyinAnnotations(
        [
            new SpeechPinyinAnnotation("ni3", 0.00, 0.10, 0.9f),
            new SpeechPinyinAnnotation("hao3", 0.12, 0.20, 0.9f)
        ]);

        var lip = new LipSyncController();
        lip.PlayTrack(track);
        lip.SyncPlayback(new SpeechPlaybackHead(40, 1000, true, 0.04));
        lip.Step(1f / 60f);
        Assert(Weight(CopyVowels(lip), "ih") > 0.7f, "First event should be active after the first sync.");

        // Explicit forward seek past the end: skipped event dropped and track completed.
        Assert(lip.NotifySeek(0.35), "NotifySeek should accept a finite non-negative time.");
        AssertNear(lip.PlaybackSeconds, 0.35, 1e-9, "Seeked track time");
        Assert(lip.PlaybackState == SpeechPlaybackState.Completed, "Seeking past the track duration must complete the utterance.");
        lip.Step(1f / 60f);
        Assert(lip.CurrentOpenness == 0f, "Jump to completion must snap the mouth to rest.");
        Assert(!lip.IsSpeaking, "Completed utterance is no longer speaking.");

        var telemetry = lip.Telemetry;
        Assert(telemetry.SeekCount == 1 && telemetry.CompletedUtteranceCount == 1, "Seek/completion counters.");
        Assert(telemetry.EventsDroppedByJump == 1, $"Second event must be dropped by the forward jump (got {telemetry.EventsDroppedByJump}).");

        // Backward seek re-enters playback and re-arms events after the new time.
        Assert(lip.NotifySeek(0.05), "Backward seek");
        Assert(lip.PlaybackState == SpeechPlaybackState.Playing, "Backward seek must re-enter Playing.");
        Assert(lip.IsSpeaking, "Replaying after a backward seek should speak again.");
        lip.Step(1f / 60f);
        Assert(Weight(CopyVowels(lip), "ih") > 0.7f, "Backward seek should snap back to the ni3/ih viseme.");
        telemetry = lip.Telemetry;
        Assert(telemetry.SeekCount == 2 && telemetry.EventsApplied == 2, "Backward seek must re-apply the re-armed event.");

        // Implicit jump: a large forward device-head advance resyncs and snaps to the new event.
        var lipImplicit = new LipSyncController();
        var longTrack = SpeechVisemeTrack.FromPinyinAnnotations(
        [
            new SpeechPinyinAnnotation("ni3", 0.00, 0.10, 0.8f),
            new SpeechPinyinAnnotation("hao3", 1.20, 0.20, 0.8f)
        ]);
        lipImplicit.PlayTrack(longTrack);
        lipImplicit.SyncPlayback(new SpeechPlaybackHead(40, 1000, true, 0.04));
        lipImplicit.Step(1f / 60f);
        Assert(lipImplicit.PlaybackState == SpeechPlaybackState.Playing, "Implicit jump fixture should be playing.");
        lipImplicit.SyncPlayback(new SpeechPlaybackHead(1300, 1000, true, 1.30));
        Assert(lipImplicit.Telemetry.SeekCount == 1, $"A >{lipImplicit.ImplicitJumpThresholdSeconds}s head jump must count as an implicit jump.");
        AssertNear(lipImplicit.PlaybackSeconds, 1.30, 1e-9, "Implicit jump time");
        lipImplicit.Step(1f / 60f);
        var jumpedWeights = CopyVowels(lipImplicit);
        Assert(Weight(jumpedWeights, "aa") > 0.4f && Weight(jumpedWeights, "aa") > Weight(jumpedWeights, "ih"),
            "Implicit jump must snap the mouth to the hao3/aa viseme at the new time.");

        // Playback end notification: future events counted, idempotent, mouth returns to rest.
        var lipEnd = new LipSyncController();
        lipEnd.PlayTrack(track);
        lipEnd.SyncPlayback(new SpeechPlaybackHead(20, 1000, true, 0.02));
        lipEnd.Step(1f / 60f);
        lipEnd.NotifyPlaybackEnded();
        var endTelemetry = lipEnd.Telemetry;
        Assert(lipEnd.PlaybackState == SpeechPlaybackState.Completed, "NotifyPlaybackEnded must complete the utterance.");
        Assert(endTelemetry.CompletedUtteranceCount == 1, "Completed counter.");
        Assert(endTelemetry.EventsDroppedAtEnd == 1, $"Unreached event must be dropped at end (got {endTelemetry.EventsDroppedAtEnd}).");
        Assert(!lipEnd.IsSpeaking, "Ended playback must not report speaking.");
        for (var i = 0; i < 40; i++) lipEnd.Step(1f / 60f);
        Assert(lipEnd.CurrentOpenness < 0.05f, $"Mouth must decay to rest after end (open={lipEnd.CurrentOpenness}).");
        lipEnd.NotifyPlaybackEnded();
        Assert(lipEnd.Telemetry.CompletedUtteranceCount == 1, "NotifyPlaybackEnded must be idempotent.");
    }

    // ---------------------------------------------------------------- late submission and cancellation

    private static void LateSubmissionAndCancellation()
    {
        var track = SpeechVisemeTrack.FromPinyinAnnotations(
        [
            new SpeechPinyinAnnotation("ni3", 0.00, 0.10, 0.9f),
            new SpeechPinyinAnnotation("hao3", 0.12, 0.20, 0.9f),
            new SpeechPinyinAnnotation("wo3", 0.40, 0.16, 0.9f)
        ]);

        var lip = new LipSyncController();
        var id = lip.PlayTrack(track);

        // The whole track arrives after audio already reached 0.25s: the first event is already past.
        lip.SyncPlayback(new SpeechPlaybackHead(250, 1000, true, 0.25));
        var telemetry = lip.Telemetry;
        Assert(telemetry.LateSubmitCount == 1, $"Late track submission must be counted (got {telemetry.LateSubmitCount}).");
        AssertNear(telemetry.MaxLateSubmitSeconds, 0.25, 1e-9, "Max late submit seconds");
        Assert(telemetry.EventsDroppedLate == 1, $"Passed event must be dropped as late (got {telemetry.EventsDroppedLate}).");
        Assert(telemetry.EventsApplied == 1, $"Ongoing event must still be applied (got {telemetry.EventsApplied}).");
        AssertNear(telemetry.EventDeviationMaxSeconds, 0.13, 1e-9, "Late event deviation: 0.25 - 0.12");
        Assert(lip.PlaybackState == SpeechPlaybackState.Playing, "Partially late track keeps playing.");

        // Cancellation invalidates the utterance and drops its unapplied events.
        lip.StopSpeaking();
        telemetry = lip.Telemetry;
        Assert(lip.PlaybackState == SpeechPlaybackState.Idle && lip.ActiveTrack is null, "StopSpeaking must clear the track.");
        Assert(lip.CurrentUtteranceId == 0 && lip.PlaybackSeconds == 0d && !lip.IsSpeaking, "StopSpeaking must clear playback state.");
        Assert(telemetry.CancelledUtteranceCount == 1, "Cancelled utterance counter.");
        Assert(telemetry.EventsDroppedByCancel == 1, $"Future event must be dropped on cancel (got {telemetry.EventsDroppedByCancel}).");

        // Stale callbacks cannot cancel or revive the cancelled turn.
        Assert(!lip.CancelUtterance(id), "Cancelling a stale utterance id must return false.");
        Assert(!lip.SyncPlayback(new SpeechPlaybackHead(900, 1000, true, 0.9)).HasPosition,
            "A stale head must be ignored once the utterance was cancelled.");
        Assert(lip.PlaybackSeconds == 0d && lip.PlaybackState == SpeechPlaybackState.Idle, "Stale head must not resurrect the track.");
        Assert(lip.Telemetry.SyncCount == 1, "Ignored stale head must not count as a sync.");

        // New utterance gets a new id; matching cancel works, stale/mismatched ids are rejected.
        var id2 = lip.PlayTrack(track);
        Assert(id2 > id, "Utterance ids must never be reused.");
        Assert(!lip.CancelUtterance(id), "Previous utterance id must not cancel the new turn.");
        Assert(lip.PlaybackState == SpeechPlaybackState.Playing, "Mismatched cancel must not stop the new turn.");
        Assert(lip.CancelUtterance(id2), "Matching utterance id must cancel.");
        Assert(lip.PlaybackState == SpeechPlaybackState.Idle, "Cancelled turn is Idle.");
        Assert(lip.Telemetry.CancelledUtteranceCount == 2 && lip.Telemetry.EventsDroppedByCancel == 4,
            "Second cancel must count the utterance and all three unapplied events.");
        Assert(!lip.CancelUtterance(0) && !lip.CancelUtterance(-3), "Invalid utterance ids are rejected.");

        // Replacing an active track counts a cancellation of the previous utterance too.
        var id3 = lip.PlayTrack(track);
        lip.SyncPlayback(new SpeechPlaybackHead(40, 1000, true, 0.04));
        var id4 = lip.PlayTrack(track);
        Assert(id4 > id3, "Replacement track gets a fresh id.");
        Assert(lip.Telemetry.CancelledUtteranceCount == 3, "Replacing an active track must count as a cancelled utterance.");
        lip.StopSpeaking();
    }

    // ---------------------------------------------------------------- underrun / stall

    private static void UnderrunAndRecovery()
    {
        var track = SpeechVisemeTrack.Create(
            [SpeechVisemeEvent.FromVowel(0.0, 0.60, "aa", 0.8f)],
            SpeechTimingSource.PhonemeTimed,
            "underrun");

        var lip = new LipSyncController();
        lip.PlayTrack(track);
        lip.SyncPlayback(new SpeechPlaybackHead(0, 1000, true, 0.00));
        lip.Step(1f / 60f);
        lip.SyncPlayback(new SpeechPlaybackHead(20, 1000, true, 0.02));
        for (var i = 0; i < 6; i++) lip.Step(1f / 60f);
        Assert(lip.CurrentOpenness > 0.05f, $"Mouth should be opening before the stall (open={lip.CurrentOpenness}).");

        // Device stops consuming samples while the utterance still has pending audio.
        lip.SyncPlayback(new SpeechPlaybackHead(20, 1000, false, 0.08));
        Assert(lip.PlaybackState == SpeechPlaybackState.Stalled, "Non-running head must enter Stalled.");
        Assert(lip.Telemetry.UnderrunCount == 1, "Underrun episode must be counted.");

        lip.SyncPlayback(new SpeechPlaybackHead(20, 1000, false, 0.14)); // 0.06s stalled (host-clock timed)
        lip.SyncPlayback(new SpeechPlaybackHead(20, 1000, false, 0.20)); // +0.06s
        var telemetry = lip.Telemetry;
        AssertNear(telemetry.UnderrunSeconds, 0.12, 1e-6, "Accumulated underrun seconds");
        AssertNear(telemetry.MaxUnderrunSeconds, 0.12, 1e-6, "Max underrun seconds");

        for (var i = 0; i < 25; i++) lip.Step(1f / 60f);
        Assert(lip.CurrentOpenness < 0.05f, $"Mouth should rest while stalled (open={lip.CurrentOpenness}).");

        // Device resumes: playback advances and the state recovers.
        lip.SyncPlayback(new SpeechPlaybackHead(40, 1000, true, 0.26));
        telemetry = lip.Telemetry;
        Assert(lip.PlaybackState == SpeechPlaybackState.Playing, "Advancing running head must recover playback.");
        Assert(telemetry.UnderrunCount == 1 && telemetry.UnderrunRecoveryCount == 1, "Recovery counters.");
        AssertNear(lip.PlaybackSeconds, 0.04, 1e-9, "Playback time after resume");

        // Adapter-reported stall accumulates from render steps (frame-timed).
        lip.NotifyStreamStalled();
        Assert(lip.PlaybackState == SpeechPlaybackState.Stalled && lip.Telemetry.UnderrunCount == 2, "Explicit stall notification");
        for (var i = 0; i < 6; i++) lip.Step(1f / 60f);
        telemetry = lip.Telemetry;
        AssertNear(telemetry.UnderrunSeconds, 0.22, 1e-3, "Frame-timed underrun seconds");
        AssertNear(telemetry.MaxUnderrunSeconds, 0.12, 1e-6, "Max underrun stays the longer episode");

        lip.SyncPlayback(new SpeechPlaybackHead(60, 1000, true, 0.34));
        Assert(lip.PlaybackState == SpeechPlaybackState.Playing && lip.Telemetry.UnderrunRecoveryCount == 2, "Second recovery.");
        AssertNear(lip.PlaybackSeconds, 0.06, 1e-9, "Playback time after second resume");

        for (var i = 1; i <= 12; i++) lip.SyncPlayback(new SpeechPlaybackHead(60, 1000, true, 0.34 + i / 60d));
        Assert(lip.PlaybackState == SpeechPlaybackState.Stalled && lip.Telemetry.UnderrunCount == 3,
            "A running but frozen device head must be detected even with high frequency polls.");
        lip.SyncPlayback(new SpeechPlaybackHead(80, 1000, true, 0.56));
        Assert(lip.PlaybackState == SpeechPlaybackState.Playing && lip.Telemetry.UnderrunRecoveryCount == 3, "Frozen head recovered.");
        lip.PlayTrack(track);
        for (var i = 0; i <= 12; i++) lip.SyncPlayback(new SpeechPlaybackHead(0, 1000, true, i / 60d));
        Assert(lip.PlaybackSeconds == 0 && lip.Telemetry.UnderrunCount == 3, "Initial device buffering is not a playback interruption.");
    }

    // ---------------------------------------------------------------- drift + event deviation quantiles

    private static void DriftAndEventDeviationQuantiles()
    {
        var track = SpeechVisemeTrack.Create(
        [
            SpeechVisemeEvent.FromVowel(0.00, 0.30, "aa", 0.8f),
            SpeechVisemeEvent.FromVowel(0.35, 0.30, "ih", 0.8f),
            SpeechVisemeEvent.FromVowel(0.70, 0.30, "ou", 0.8f),
            SpeechVisemeEvent.FromVowel(1.05, 0.30, "ee", 0.8f),
            SpeechVisemeEvent.FromVowel(1.40, 0.30, "oh", 0.8f)
        ], SpeechTimingSource.PhonemeTimed, "quantile");

        var lip = new LipSyncController();
        lip.PlayTrack(track);
        lip.SyncPlayback(new SpeechPlaybackHead(0, 1000, true, 0.0));

        // Render frames at twice the head rate to build a measurable frame-vs-playback drift.
        for (var i = 1; i <= 30; i++)
        {
            lip.Step(1f / 30f);
            lip.SyncPlayback(new SpeechPlaybackHead(i * 16, 1000, true, i * 0.016));
        }

        var telemetry = lip.Telemetry;
        Assert(telemetry.FrameStepCount == 30 && telemetry.SyncCount == 31, "Step/sync counters.");
        AssertNear(telemetry.FrameClockSeconds, 1.0, 1e-4, "Integrated frame clock");
        AssertNear(telemetry.PlaybackSeconds, 0.48, 1e-6, "Head-derived playback time");
        Assert(telemetry.DriftSeconds > 0.4, $"Frame clock running ahead must show up as drift (drift={telemetry.DriftSeconds}).");
        Assert(telemetry.MaxAbsDriftSeconds >= telemetry.DriftSeconds - 1e-6, "Max abs drift must cover current drift.");
        Assert(telemetry.EventsApplied == 2, $"aa and ih should be applied by 0.48s (got {telemetry.EventsApplied}).");
        Assert(telemetry.EventDeviationSampleCount == 2, "One deviation sample per applied event.");
        Assert(telemetry.EventDeviationMaxSeconds >= telemetry.EventDeviationP95Seconds - 1e-9
            && telemetry.EventDeviationP95Seconds >= telemetry.EventDeviationP50Seconds - 1e-9,
            "Deviation quantiles must be ordered P50 <= P95 <= max.");
        AssertNear(telemetry.EventDeviationMaxSeconds, 0.002, 1e-9, "ih applied at 0.352 for a 0.35 start");

        // Matched cadence: frame clock and head stay aligned, event deviations stay within one frame.
        lip.PlayTrack(track);
        lip.ResetTelemetry();
        lip.SyncPlayback(new SpeechPlaybackHead(0, 1000, true, 0.0));
        for (var i = 1; i <= 60; i++)
        {
            lip.Step(1f / 60f);
            lip.SyncPlayback(new SpeechPlaybackHead(i * 16, 1000, true, i * 0.016));
        }

        var aligned = lip.Telemetry;
        AssertNear(aligned.FrameClockSeconds, 1.0, 1e-4, "Aligned frame clock");
        AssertNear(aligned.PlaybackSeconds, 0.96, 1e-6, "Aligned playback time");
        AssertNear(aligned.DriftSeconds, 0.04, 1e-4, "Aligned cadence drift");
        Assert(Math.Abs(aligned.DriftSeconds) < 0.08, $"Aligned drift must stay small (drift={aligned.DriftSeconds}).");
        Assert(aligned.EventsApplied == 3, $"aa/ih/ou applied by 0.96s (got {aligned.EventsApplied}).");
        Assert(aligned.EventsMissed == 0 && aligned.EventsDroppedLate == 0 && aligned.EventsDroppedByJump == 0, "No drops on aligned playback.");
        Assert(aligned.EventDeviationMaxSeconds < 0.05, $"Event deviation should be within one frame (max={aligned.EventDeviationMaxSeconds}).");
        Assert(aligned.EventDeviationP50Seconds <= aligned.EventDeviationP95Seconds, "P50 <= P95.");
        Assert(aligned.UnderrunCount == 0 && aligned.SeekCount == 0, "Aligned playback must not report stalls or jumps.");
    }

    // ---------------------------------------------------------------- non-finite protection

    private static void NonFiniteProtection()
    {
        var lip = new LipSyncController();

        // Invalid PCM samples are ignored instead of poisoning the envelope.
        lip.PushAudioSamples([float.NaN, float.PositiveInfinity, 0.5f, float.NegativeInfinity]);
        Assert(lip.Telemetry.NonFiniteInputsIgnored == 3, $"Three non-finite samples should be counted (got {lip.Telemetry.NonFiniteInputsIgnored}).");
        for (var i = 0; i < 3; i++) lip.Step(1f / 60f);
        Assert(float.IsFinite(lip.CurrentOpenness) && lip.CurrentOpenness > 0.2f,
            $"Finite samples must still drive the mouth (open={lip.CurrentOpenness}).");

        lip.StopSpeaking();
        for (var i = 0; i < 40; i++) lip.Step(1f / 60f);
        Assert(lip.CurrentOpenness < 0.05f, "Mouth must close after StopSpeaking.");

        // Non-finite amplitude / deltas are ignored and do not corrupt the weights.
        lip.SetAudioAmplitude(0.8f);
        lip.Step(1f / 60f);
        var before = lip.CurrentOpenness;
        Assert(before > 0.2f, $"Amplitude drive should open the mouth (open={before}).");
        lip.SetAudioAmplitude(float.NaN);
        lip.SetAudioAmplitude(float.PositiveInfinity);
        Assert(lip.Telemetry.NonFiniteInputsIgnored == 5, "Non-finite amplitudes must be counted.");
        lip.Step(float.NaN);
        lip.Step(float.PositiveInfinity);
        lip.Step(float.NegativeInfinity);
        lip.Step(-1f);
        lip.Step(0f);
        AssertNear(lip.CurrentOpenness, before, 1e-6, "Invalid Step inputs must not change the mouth");
        Assert(float.IsFinite(lip.CurrentOpenness), "Openness must stay finite.");
        lip.Step(1f / 60f);
        Assert(float.IsFinite(lip.CurrentOpenness), "State must stay usable after invalid inputs.");

        // Invalid playback heads and non-finite seeks are rejected without state corruption.
        var guarded = new LipSyncController();
        var track = SpeechVisemeTrack.Create(
            [SpeechVisemeEvent.FromVowel(0.0, 0.4, "aa", 0.8f)],
            SpeechTimingSource.PhonemeTimed,
            "guard");
        guarded.PlayTrack(track);
        Assert(!guarded.SyncPlayback(new SpeechPlaybackHead(100, 0, true)).HasPosition, "SampleRate 0 head must be rejected.");
        Assert(!guarded.SyncPlayback(new SpeechPlaybackHead(-1, 24000, true)).HasPosition, "Negative position head must be rejected.");
        Assert(guarded.Telemetry.InvalidPlaybackHeadCount == 2, "Invalid heads must be counted.");
        Assert(guarded.PlaybackState == SpeechPlaybackState.Playing && guarded.PlaybackSeconds == 0d, "Rejected heads must not move state.");
        Assert(!guarded.NotifySeek(double.NaN) && !guarded.NotifySeek(double.PositiveInfinity) && !guarded.NotifySeek(-0.5), "Invalid seeks rejected.");
        AssertNear(guarded.PlaybackSeconds, 0d, 1e-12, "Rejected seeks must not move the timeline");
        Assert(guarded.Telemetry.NonFiniteInputsIgnored == 2, "Non-finite seeks are counted (finite negative is not).");

        // Track factories reject non-finite timings instead of silently clamping.
        AssertThrows<ArgumentOutOfRangeException>(() => new SpeechVisemeEvent(double.NaN, 0.1, "ni", "ih", 0.8f), "NaN start");
        AssertThrows<ArgumentOutOfRangeException>(() => SpeechVisemeEvent.FromPinyin(0.0, double.PositiveInfinity, "ni"), "+Inf duration");
        AssertThrows<ArgumentOutOfRangeException>(() => SpeechVisemeTrack.FromPinyinText("ni3", syllableSeconds: double.NaN), "NaN syllable duration");
        AssertThrows<ArgumentException>(() => SpeechVisemeTrack.FromPinyinText("hello world"), "Unmappable pinyin text");
        Assert(!track.Sample(double.NaN).Active && !track.Sample(double.PositiveInfinity).Active && !track.Sample(-0.01).Active,
            "Invalid sample times return rest.");
    }

    // ---------------------------------------------------------------- legacy RMS / text fallback

    private static void LegacyRmsAndTextFallbackRetained()
    {
        var lip = new LipSyncController();

        var tone = new float[256];
        for (var i = 0; i < tone.Length; i++) tone[i] = 0.5f * MathF.Sin(i * 0.2f);

        lip.PushAudioSamples(tone);
        for (var i = 0; i < 10; i++) lip.Step(1f / 60f);
        Assert(lip.CurrentOpenness > 0.4f, $"Legacy RMS path regressed (open={lip.CurrentOpenness}).");

        lip.StopSpeaking();
        for (var i = 0; i < 40; i++) lip.Step(1f / 60f);
        Assert(lip.CurrentOpenness < 0.05f, $"Legacy StopSpeaking closure regressed (open={lip.CurrentOpenness}).");

        lip.FeedTextChunk("你好，FUFU 桌宠！");
        var peak = 0f;
        for (var i = 0; i < 30; i++)
        {
            lip.Step(1f / 60f);
            peak = MathF.Max(peak, lip.CurrentOpenness);
        }
        Assert(peak > 0.35f, $"Legacy text-stream visemes regressed (peak={peak}).");

        // Track mode supersedes fallback inputs; StopSpeaking restores the RMS/text path.
        var track = SpeechVisemeTrack.FromPinyinAnnotations([new SpeechPinyinAnnotation("ni3", 0.0, 0.2, 0.8f)]);
        lip.PlayTrack(track);
        lip.PushAudioSamples(tone);
        lip.FeedTextChunk("你好");
        for (var i = 0; i < 5; i++) lip.Step(1f / 60f);
        var weights = CopyVowels(lip);
        Assert(Weight(weights, "ih") > 0.2f, $"Track mode should drive the mouth (ih={Weight(weights, "ih")}).");
        Assert(Weight(weights, "aa") < 0.01f, "Fallback inputs must be ignored while a track owns the mouth.");

        lip.StopSpeaking();
        for (var i = 0; i < 60; i++) lip.Step(1f / 60f);
        lip.PushAudioSamples(tone);
        for (var i = 0; i < 10; i++) lip.Step(1f / 60f);
        Assert(lip.CurrentOpenness > 0.4f, $"RMS fallback should work again after StopSpeaking (open={lip.CurrentOpenness}).");
    }

    // ---------------------------------------------------------------- look-at eyes-lead-head + reset

    private static void EyesLeadHeadDampingAndReset()
    {
        var doc = ProceduralAvatarBuilder.CreateCyberIdolTestAvatar();
        var pose = new AvatarPose(doc);
        var spec = doc.LookAt;
        var lookAt = new LookAtSolver();

        lookAt.SetNormalizedTarget(1f, 1f, spec);
        AssertNear(lookAt.TargetYawDegrees, spec.HeadMaxYawDegrees, 1e-4, "Normalized target yaw");
        AssertNear(lookAt.TargetPitchDegrees, spec.HeadMaxPitchDegrees, 1e-4, "Normalized target pitch");

        for (var i = 0; i < 4; i++)
        {
            pose.ResetToRestPose();
            lookAt.StepAndApply(pose, 1f / 60f);
        }

        var eyeError = MathF.Abs(lookAt.TargetYawDegrees - lookAt.EyeYawDegrees);
        var headError = MathF.Abs(lookAt.TargetYawDegrees - lookAt.CurrentYawDegrees);
        Assert(eyeError < headError, $"Eyes must lead the head (eyeErr={eyeError}, headErr={headError}).");
        Assert(lookAt.EyeYawDegrees > lookAt.CurrentYawDegrees && lookAt.CurrentYawDegrees > 0f,
            $"Eye channel should be ahead of the head channel (eye={lookAt.EyeYawDegrees}, head={lookAt.CurrentYawDegrees}).");

        // Both channels converge, stay clamped and actually rotate the eye/head bones.
        for (var i = 0; i < 120; i++)
        {
            pose.ResetToRestPose();
            lookAt.StepAndApply(pose, 1f / 60f);
        }

        AssertNear(lookAt.CurrentYawDegrees, lookAt.TargetYawDegrees, 0.05, "Head channel convergence");
        AssertNear(lookAt.EyeYawDegrees, lookAt.TargetYawDegrees, 0.05, "Eye channel convergence");
        Assert(MathF.Abs(lookAt.CurrentYawDegrees) <= spec.HeadMaxYawDegrees + 1e-4f, "Head yaw must respect the spec clamp.");
        Assert(MathF.Abs(lookAt.CurrentPitchDegrees) <= spec.HeadMaxPitchDegrees + 1e-4f, "Head pitch must respect the spec clamp.");

        Assert(doc.TryGetHumanoidNode(HumanoidBone.Head, out var headIdx), "Avatar missing Head bone.");
        Assert(doc.TryGetHumanoidNode(HumanoidBone.LeftEye, out var eyeIdx), "Avatar missing LeftEye bone.");
        var headRest = pose.LocalRotations[headIdx];
        Assert(MathF.Abs(headRest.W - 1f) > 1e-5f, "Head bone should be driven by LookAt.");
        var lastPose = new AvatarPose(doc);
        lastPose.ResetToRestPose();
        lookAt.StepAndApply(lastPose, 1f / 60f);
        Assert(MathF.Abs(lastPose.LocalRotations[eyeIdx].W - 1f) > 1e-5f, "Eye bones should be driven by LookAt.");

        // Reset snaps target and both channels to rest; a subsequent step leaves the pose untouched.
        lookAt.Reset();
        Assert(lookAt.TargetYawDegrees == 0f && lookAt.TargetPitchDegrees == 0f, "Reset must clear the target.");
        Assert(lookAt.CurrentYawDegrees == 0f && lookAt.CurrentPitchDegrees == 0f, "Reset must snap the head channel.");
        Assert(lookAt.EyeYawDegrees == 0f && lookAt.EyePitchDegrees == 0f, "Reset must snap the eye channel.");
        pose.ResetToRestPose();
        var before = pose.LocalRotations[headIdx];
        lookAt.StepAndApply(pose, 1f / 60f);
        Assert(pose.LocalRotations[headIdx] == before, "A reset solver must not touch the pose.");

        // Release clears only the target: the gaze returns to rest through damping, not a snap.
        lookAt.SetNormalizedTarget(-1f, -0.5f, spec);
        for (var i = 0; i < 30; i++)
        {
            pose.ResetToRestPose();
            lookAt.StepAndApply(pose, 1f / 60f);
        }
        Assert(lookAt.CurrentYawDegrees < -5f, $"Head yaw should reach negative target (yaw={lookAt.CurrentYawDegrees}).");
        lookAt.Release();
        Assert(lookAt.TargetYawDegrees == 0f && lookAt.CurrentYawDegrees < -5f, "Release must not snap the current value.");
        for (var i = 0; i < 10; i++)
        {
            pose.ResetToRestPose();
            lookAt.StepAndApply(pose, 1f / 60f);
        }
        Assert(lookAt.CurrentYawDegrees < -1f && lookAt.CurrentYawDegrees > -20f,
            $"Release should damp toward rest without snapping (yaw={lookAt.CurrentYawDegrees}).");

        // VRM 1.0 overrideLookAt attenuation: applied rotations are multiplied by pose.LookAtOverrideFactor.
        var overrideDoc = new VrmDocument
        {
            Metadata = new VrmMetadata("Override", "1", "Test", "MIT", VrmSpecVersion.Vrm1),
            Nodes =
            [
                new VrmNode { Index = 0, Name = "Root", ParentIndex = -1, Children = [1, 2, 3, 4] },
                new VrmNode { Index = 1, Name = "Neck", ParentIndex = 0, LocalTranslation = new Vector3(0f, 1.3f, 0f), Children = [2] },
                new VrmNode { Index = 2, Name = "Head", ParentIndex = 1, LocalTranslation = new Vector3(0f, 0.1f, 0f), Children = [3, 4] },
                new VrmNode { Index = 3, Name = "LeftEye", ParentIndex = 2 },
                new VrmNode { Index = 4, Name = "RightEye", ParentIndex = 2 }
            ],
            RootNodeIndices = [0],
            Meshes = [],
            Skins = [],
            Materials = [],
            Textures = [],
            HumanoidBones = new Dictionary<HumanoidBone, int>
            {
                [HumanoidBone.Hips] = 0,
                [HumanoidBone.Neck] = 1,
                [HumanoidBone.Head] = 2,
                [HumanoidBone.LeftEye] = 3,
                [HumanoidBone.RightEye] = 4
            },
            Expressions = new Dictionary<string, VrmExpression>
            {
                ["softLook"] = new VrmExpression { Name = "softLook", OverrideLookAt = VrmExpressionOverride.Blend },
                ["closedEyes"] = new VrmExpression { Name = "closedEyes", IsBinary = true, OverrideLookAt = VrmExpressionOverride.Block }
            },
            Colliders = [],
            SpringBoneChains = []
        };

        var overridePose = new AvatarPose(overrideDoc);
        var overrideSolver = new LookAtSolver();
        overrideSolver.SetNormalizedTarget(1f, 0f, overrideDoc.LookAt);
        for (var i = 0; i < 120; i++)
        {
            overridePose.ResetToRestPose();
            overrideSolver.StepAndApply(overridePose, 1f / 60f);
        }
        AssertNear(overridePose.LookAtOverrideFactor, 1f, 1e-6, "No override expression must keep factor 1.");
        overridePose.ResetToRestPose();
        overrideSolver.StepAndApply(overridePose, 1f / 60f);
        var fullAngle = RotationAngle(overridePose.LocalRotations[2]);
        Assert(fullAngle > 0.05f, $"Head should rotate at full override (angle={fullAngle}).");

        overridePose.SetExpressionWeight("softLook", 0.5f);
        overridePose.ResetToRestPose();
        AssertNear(overridePose.LookAtOverrideFactor, 0.5f, 1e-6, "Blend override weight 0.5 must halve the factor.");
        overrideSolver.StepAndApply(overridePose, 1f / 60f);
        var halfAngle = RotationAngle(overridePose.LocalRotations[2]);
        AssertNear(halfAngle, fullAngle * 0.5f, 0.005, "Blend override must halve the applied head rotation.");

        overridePose.SetExpressionWeight("softLook", 0f);
        overridePose.SetExpressionWeight("closedEyes", 1f);
        overridePose.ResetToRestPose();
        Assert(overridePose.LookAtOverrideFactor <= 1e-5f, "Block override at binary weight 1 must zero the factor.");
        var trackedYaw = overrideSolver.CurrentYawDegrees;
        overrideSolver.StepAndApply(overridePose, 1f / 60f);
        Assert(RotationAngle(overridePose.LocalRotations[2]) == 0f, "Fully blocked LookAt must not rotate the head.");
        Assert(RotationAngle(overridePose.LocalRotations[3]) == 0f, "Fully blocked LookAt must not rotate the eyes.");
        Assert(overrideSolver.CurrentYawDegrees >= trackedYaw - 1e-6f, "Channels must keep tracking the target while blocked.");

        // Non-finite inputs never poison the solver.
        var guarded = new LookAtSolver();
        guarded.SetNormalizedTarget(float.NaN, float.PositiveInfinity, spec);
        Assert(guarded.TargetYawDegrees == 0f && guarded.TargetPitchDegrees == 0f, "Non-finite normalized target must clamp to 0.");
        guarded.SetWorldTarget(pose, new Vector3(float.NaN, 1f, 2f));
        Assert(float.IsFinite(guarded.TargetYawDegrees) && float.IsFinite(guarded.TargetPitchDegrees), "Non-finite world target must be ignored.");
        guarded.StepAndApply(pose, float.NaN);
        Assert(float.IsFinite(guarded.CurrentYawDegrees) && float.IsFinite(guarded.EyeYawDegrees), "Non-finite delta must be ignored.");
    }

    // ---------------------------------------------------------------- adapter contract + device idle safety

    private static void AdapterContractAndDeviceIdleSafety()
    {
        var lip = new LipSyncController();
        var track = SpeechVisemeTrack.FromPinyinAnnotations([new SpeechPinyinAnnotation("ni3", 0.0, 0.2, 0.8f)]);
        lip.PlayTrack(track);

        var source = new FakePlaybackSource();
        Assert(!lip.SyncPlayback(source).HasPosition, "A source without a head must be ignored.");
        Assert(lip.Telemetry.InvalidPlaybackHeadCount == 0, "Absence of a head is not an invalid head.");

        source.Head = new SpeechPlaybackHead(100, 1000, true, 0.1);
        var advance = lip.SyncPlayback(source);
        Assert(advance.HasPosition && lip.UsesExternalPlaybackClock, "Polled source head must attach the clock.");
        AssertNear(lip.PlaybackSeconds, 0.1, 1e-9, "Polled source head time");

        // PcmPlaybackDevice: construction and empty input are safe on every platform. The real Windows
        // waveOut playback path is NOT exercised here (no audio device / no synthetic success).
        var device = new PcmPlaybackDevice();
        Assert(!device.IsPlaying, "Idle device must not report playing.");
        Assert(!device.TryGetPlaybackHead(out _), "Idle device has no playback head.");
        Assert(!device.TryPlayPcm16(ReadOnlySpan<short>.Empty, 24000), "Empty PCM must be rejected.");
        Assert(!device.TryPlayFloat(ReadOnlySpan<float>.Empty, 24000), "Empty float PCM must be rejected.");
        Assert(!device.TryPlayPcm16([0, 1, 2], 0), "Invalid sample rate must be rejected.");
        device.Stop();
        Assert(!device.IsPlaying && device.PlayedSamples == 0 && device.SampleRate == 0, "Stopped device must be idle.");
        device.Dispose();
    }
}

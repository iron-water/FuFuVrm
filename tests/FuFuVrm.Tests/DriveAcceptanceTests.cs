using System.Numerics;
using System.Text;
using System.Text.Json;
using FuFuVrm;

internal static class DriveAcceptanceTests
{
    private const float Dt = 1f / 60f;
    private static CharacterController Create()
    {
        var c = new CharacterController(ProceduralAvatarBuilder.CreateCyberIdolTestAvatar());
        c.Runtime.EnableSubtleBreathing = c.Runtime.EnableAutoBlink = false;
        return c;
    }

    private static void Check(bool condition, string description)
    {
        if (!condition) throw new InvalidOperationException(description);
    }

    private static void Step(CharacterController c, int n)
    {
        for (var i = 0; i < n; i++) c.Step(Dt);
    }

    public static void ManifestIdentity()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(dir.FullName, "character.json");
            var manifest = new CharacterAssetManifest { ModelPath = "missing.vrm", AnimationSlots = { ["salute"] = "missing.vrma" } };
            File.WriteAllText(path, manifest.ToJson());
            var legacy = CharacterController.LoadFromManifest(path);
            Check(legacy.AssetReport is { UsedPlaceholder: true, ModelSha256: null, Warnings.Count: 2 }, "hidden fallback");
            try { CharacterController.LoadFromManifestStrict(path); throw new InvalidOperationException("strict substituted placeholder"); }
            catch (FileNotFoundException) { }
            var bytes = GlbContainer.Write("""{"asset":{"version":"2.0"},"nodes":[{"name":"FixtureRoot"}],"scenes":[{"nodes":[0]}],"scene":0}""", []);
            File.WriteAllBytes(Path.Combine(dir.FullName, "missing.vrm"), bytes);
            try { CharacterController.LoadFromManifestStrict(path); throw new InvalidOperationException("strict dropped missing slot"); }
            catch (InvalidDataException) { }
            manifest.AnimationSlots.Clear();
            File.WriteAllText(path, manifest.ToJson());
            var result = CharacterController.LoadFromManifestStrict(path);
            var hash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes));
            Check(result.AssetReport.ModelSha256 == hash && !result.AssetReport.UsedPlaceholder &&
                result.Runtime.Document.Nodes[0].Name == "FixtureRoot", "asset identity did not match loaded bytes");
        }
        finally { dir.Delete(recursive: true); }
    }

    public static void NonFiniteIsolation()
    {
        var c = Create();
        var d = c.Drive;
        var runtime = c.Runtime;
        d.BeginTurn(1, 1);
        var probe = new DriveFrame(1, 1, "test", 1, 0);
        foreach (var n in new[] { float.NaN, float.PositiveInfinity, float.NegativeInfinity })
        {
            c.SetFacingYawDegrees(n);
            c.SetFacingYawDegrees(n, immediate: true);
            c.SetMovementVelocity(new(n, 0, 0));
            c.ApplyPhysicsImpulse(new(0, n, 0));
            c.SetArmReach(ArmSide.Left, new(0, n, 0));
            c.SetArmReach(ArmSide.Right, Vector3.Zero, n);
            c.LookAtNormalized(n, n);
            c.LookAtWorld(new(n, 0, 2));
            runtime.AmbientWind = new(n, n, n);
            runtime.TurnDampingSharpness = n;
            runtime.Pose.SetExpressionWeight("happy", n);
            c.Expressions.SetManualOverride("happy", n);
            c.SetSpeechAmplitude(n);
            c.PushSpeechAudio([0f, n, 0.1f]);
            c.Step(n);
            Check(d.Submit(probe with { Weight = n }) == DriveStatus.Invalid, "bad weight accepted");
            Check(d.Submit(probe with { Expressions = [new("happy", n)] }) == DriveStatus.Invalid, "bad expression accepted");
            Check(d.Submit(probe with { RootWorld = new(n, 0, 0) }) == DriveStatus.Invalid, "bad root accepted");
        }
        Check(d.Submit(probe with { Bones = [new(HumanoidBone.Head, default)] }) == DriveStatus.Invalid, "zero rotation accepted");
        Check(d.Pending == 0 && d.TimeUs == 0, "invalid time or payload changed simulation");
        c.SetFacingYawDegrees(30);
        Step(c, 1);
        Check(float.IsFinite(runtime.Pose.WorldMatrices[0].M11) && runtime.CurrentTurnYawDegrees > 0, "E5 yaw corrupted");
        c.SetFacingYawDegrees(0);
        Step(c, 60);
        Check(Math.Abs(runtime.CurrentTurnYawDegrees) < .01f && float.IsFinite(runtime.Pose.GetExpressionWeight("happy")), "E5 recovery");
        foreach (var m in runtime.Pose.WorldMatrices)
            Check(float.IsFinite(m.GetDeterminant()) && VrmMath.IsFinite(m.Translation), "non-finite pose");
    }

    public static void LayerArbitration()
    {
        var c = Create();
        var d = c.Drive;
        var pose = c.Runtime.Pose;
        var left = pose.Document.HumanoidBones[HumanoidBone.LeftUpperArm];
        var right = pose.Document.HumanoidBones[HumanoidBone.RightUpperArm];
        Quaternion Rot(float a) => Quaternion.CreateFromAxisAngle(Vector3.UnitZ, a);
        bool At(int i, float a) => Math.Abs(Quaternion.Dot(Rot(a), pose.LocalRotations[i])) > .99999f;
        Check(d.BeginTurn(1, 1), "cannot open turn");
        var bones = new DriveBone[] { new(HumanoidBone.LeftUpperArm, Rot(.5f)), new(HumanoidBone.RightUpperArm, Rot(-.4f)) };
        var frame = new DriveFrame(1, 1, "puppeteer", 1, 0) { HoldUs = 1_500_000, Bones = bones, Expressions = [new("happy", .8f)] };
        Check(d.Submit(frame) == DriveStatus.Queued, "base frame");
        bones[0] = new(HumanoidBone.LeftUpperArm, Rot(2)); // Caller must not be able to mutate a queued frame.
        Step(c, 6);
        Check(At(left, .5f) && At(right, -.4f) && Math.Abs(pose.GetExpressionWeight("happy") - .8f) < 1e-5, "sparse snapshot");
        var reflex = new DriveFrame(1, 1, "reflex", 1, d.TimeUs)
        {
            Priority = 240, Parts = DrivePart.LeftArm, HoldUs = 100_000,
            Bones = [new(HumanoidBone.LeftUpperArm, Rot(-1)), new(HumanoidBone.RightUpperArm, Rot(1))],
            Expressions = [new("unknown", .5f)]
        };
        d.Submit(reflex);
        Step(c, 1);
        Check(At(left, -1f) && At(right, -.4f), "reflex mask/priorities");
        DriveReceipt last = default;
        while (d.TryReadReceipt(out var ack)) last = ack;
        Check(last is { Status: DriveStatus.Partial, SkippedChannels: 2, Source: "reflex" }, "missing diagnostics");
        d.Submit(new(1, 1, "puppeteer", 2, d.TimeUs) { Expressions = [new("happy", 0)] });
        Step(c, 12);
        Check(At(left, .5f) && At(right, -.4f) && pose.GetExpressionWeight("happy") == 0, "expired reflex failed to return to owner");
        d.Submit(new(1, 1, "puppeteer", 3, d.TimeUs) { Release = DrivePart.LeftArm });
        Step(c, 1);
        Check(!At(left, 0), "release snapped");
        Step(c, 10);
        Check(At(left, 0) && At(right, -.4f), "selective release failed");
        Check(d.Cancel(1, 1), "cancel failed");
        Step(c, 12);
        Check(d.ActiveChannels == 0 && At(right, 0), "body failed to return to local pose");
    }

    public static void OrderAndTimeout()
    {
        var c = Create();
        var d = c.Drive;
        d.BeginTurn(2, 3);
        var f = new DriveFrame(2, 3, "s", 2, 80_000) { YawDegrees = 20f };
        Check(d.Submit(f) == DriveStatus.Queued && d.Submit(f) == DriveStatus.Stale, "duplicate queue");
        Check(d.Submit(f with { Sequence = 1, AtUs = 30_000 }) == DriveStatus.Queued, "reordered future frame");
        Step(c, 1);
        Check(d.Applied == 0, "early dispatch");
        Step(c, 4);
        var order = new List<long>();
        while (d.TryReadReceipt(out var r)) if (r.Status == DriveStatus.Applied) order.Add(r.Sequence);
        Check(order.SequenceEqual([1L, 2L]), "timestamp order");
        Check(d.Submit(f) == DriveStatus.Stale, "late duplicate");
        Check(d.Submit(f with { Sequence = 3, AtUs = 0, HoldUs = 10_000 }) == DriveStatus.Expired, "TTL not enforced");
        d.Submit(f with { Sequence = 3, AtUs = 300_000 });
        Check(d.Cancel(2, 3) && !d.BeginTurn(2, 3) && d.Pending == 0, "cancel resurrected");
        Check(d.BeginTurn(2, 4) && !d.Cancel(2, 3) && d.Submit(f) == DriveStatus.WrongTurn, "late packet cancelled new turn");
        Check(d.Disconnect(2, 4) && d.BeginTurn(3, 1) && d.TimeUs == 0, "reconnect failed");
        Check(!d.BeginTurn(2, 99), "old session resurrected");
        for (var i = 1; i <= AvatarDrive.MaxPending; i++)
            Check(d.Submit(new(3, 1, "fast", i, 500_000)) == DriveStatus.Queued, "capacity too small");
        Check(d.Submit(new(3, 1, "fast", 400, 500_000)) == DriveStatus.Full, "missing backpressure");
        d.SkipElapsed(1f);
        Step(c, 1);
        Check(d.Pending == 0 && d.ActiveChannels == 0 && d.Applied == 2 && d.LostReceipts > 0, "expired traffic or unbounded queue");
        Step(c, 61);
        Check(!d.IsOpen && d.TryReadReceipt(out _), "disconnect timeout");
        var sample = new DriveClockSample(1000, 1020, 510);
        Check(sample.UncertaintyUs == 10 && sample.ToReceiver(1200) == 700, "clock translation");
    }

    public static void RootLeaseAndGait()
    {
        var c = Create();
        var d = c.Drive;
        Check(d.BeginTurn(1, 1), "failed to open root lease");
        var pos = new DriveFrame(1, 1, "root", 1, 0) { RootWorld = new(1, 0, 0), Weight = .5f, HoldUs = 1_000_000 };
        Check(d.Submit(pos) == DriveStatus.Queued, "root command");
        Step(c, 30);
        Check(MathF.Abs(d.Snapshot().RootWorld.X - .5f) < .0001f, "fractional world weight accumulated");
        Check(d.Complete(1, 1), "natural end rejected");
        Step(c, 30);
        Check(d.TimeUs == 1_000_000 && d.ActiveChannels == 0, "session timeline froze between utterances");
        Check(d.BeginTurn(1, 2), "failed to open gait turn");
        var gait = new DriveFrame(1, 2, "gait", 1, d.TimeUs) { Walk = new(Vector3.UnitZ, 35), HoldUs = 1_000_000 };
        Check(d.Submit(gait with { RootWorld = Vector3.Zero }) == DriveStatus.Invalid, "conflicting absolute and gait roots accepted");
        Check(d.Submit(gait) == DriveStatus.Queued, "gait command");
        Step(c, 45);
        var state = d.Snapshot();
        Check(state.RootWorld.Z > .5f && state.YawDegrees > 30 && c.Runtime.Locomotion.CompletedSteps > 0, "walk did not advance");
        Step(c, 160);
        var end = d.Snapshot();
        Check(!c.Runtime.Locomotion.IsEnabled && end.ActiveChannels == 0 && !end.Open, "gait failed to time out");
        Check(end.RootWorld.Z > state.RootWorld.Z && end.RootWorld.Z < 1.5f && Math.Abs(end.YawDegrees - 35) < .1f,
            "gait lost facing or drifted after release");
        Step(c, 60);
        Check(Vector3.Distance(end.RootWorld, d.Snapshot().RootWorld) < .00001f, "stopped gait continued to move");
    }

    public static void WireAndTurnBoundaries()
    {
        var c = Create();
        var d = c.Drive;
        var wire = new AvatarDriveProtocol(c, allowTicks: true);
        JsonElement Exchange(string line, bool expected)
        {
            using var doc = JsonDocument.Parse(wire.Handle(Encoding.UTF8.GetBytes(line)));
            Check(doc.RootElement.GetProperty("ok").GetBoolean() == expected, doc.RootElement.GetRawText());
            return doc.RootElement.Clone();
        }
        Check(d.BeginTurn(1, 1), "wire turn");
        const string mixed = """{"op":"frame","frame":{"session":1,"turn":1,"source":"host","sequence":1,"atUs":0,"holdUs":1000000,"bones":[{"bone":"remoteTail","rotation":{"x":1}}],"expressions":[{"name":"happy","weight":1}]}}""";
        Exchange(mixed.Replace("\"bone\":\"remoteTail\",", ""), false);
        Exchange(mixed.Replace("\"atUs\":0,", ""), false);
        Exchange(mixed.Replace(",\"weight\":1", ""), false);
        Exchange(mixed.Replace("\"remoteTail\"", "0"), false);
        Check(d.Pending == 0, "malformed packet changed queue");
        Exchange(mixed, true);
        var next = Exchange("""{"op":"tick","steps":6}""", true);
        var ack = next.GetProperty("receipts")[0];
        Check(ack.GetProperty("status").GetString() == "partial" && ack.GetProperty("skippedChannels").GetInt32() == 1,
            "unknown wire bone must skip only the unfamiliar joint");
        var pose = c.Runtime.Pose;
        Check(pose.GetExpressionWeight("happy") == 1 && pose.LocalRotations[pose.Document.HumanoidBones[HumanoidBone.Hips]] == Quaternion.Identity,
            "wire joint accidentally targeted hips or lost the other channel");
        Check(d.BeginTurn(1, 2), "same-source interruption");
        Check(d.Submit(new(1, 2, "host", 1, d.TimeUs) { Expressions = [new("happy", 0)] }) == DriveStatus.Queued, "new turn update");
        Step(c, 1);
        Check(pose.GetExpressionWeight("happy") is > .5f and < 1f, "same-source turn change snapped");
        Step(c, 6);
        Check(pose.GetExpressionWeight("happy") == 0, "new source failed to acquire channel");
    }

    private sealed class FailingSink : IInterruptiblePlayback
    {
        public bool Fault, StopAttempted;
        public int Sample;
        public bool TryGetPlaybackHead(out SpeechPlaybackHead head)
        {
            if (Fault) throw new IOException("simulated device removal");
            head = new(Sample, 1000, true, Sample / 1000d);
            return true;
        }
        public void Stop()
        {
            StopAttempted = true;
            if (Fault) throw new InvalidOperationException("simulated reset error");
        }
    }

    public static void PlaybackFaults()
    {
        var c = Create();
        var d = c.Drive;
        var track = SpeechVisemeTrack.FromPinyinAnnotations([new("ni3", 0, .2), new("hao3", .2, .3)]);
        var sink = new FailingSink { Fault = true };
        Check(d.BeginTurn(1, 1) && !d.BindSpeech(1, 1, track, sink), "unreadable playback bound");
        sink.Fault = false;
        Check(d.BindSpeech(1, 1, track, sink), "valid playback not bound");
        sink.Fault = true;
        Step(c, 3);
        Check(d.PlaybackFailures == 4 && c.LipSync.PlaybackState == SpeechPlaybackState.Stalled, "missing playback failure diagnostics");
        sink.Fault = false;
        sink.Sample = 100;
        Step(c, 1);
        Check(c.LipSync.Telemetry.UnderrunRecoveryCount == 1 && c.LipSync.PlaybackSeconds == .1, "device recovery");
        sink.Fault = true;
        Check(d.Cancel(1, 1) && sink.StopAttempted && d.PlaybackFailures == 5 && !c.LipSync.IsSpeaking, "stop failure hidden or prevented cancellation");
        Check(d.BeginTurn(1, 2) && !d.BindSpeech(1, 1, track, sink) && d.PlaybackFailures == 5, "previous clock revived");
        sink.Fault = false;
        Check(d.BindSpeech(1, 2, track, sink), "next turn failed to attach");
        c.StopSpeech();
        Check(!c.LipSync.IsSpeaking && d.IsOpen, "speech-only interrupt closed the entire turn");
    }

    // A real-time device soak observed a 1.21 s scheduling gap. Reproduce the gap, not its
    // unknown cause. Keep audio time authoritative even when the view can only afford four steps.
    public static void PlaybackAcrossPresentationGap()
    {
        var view = new FuFuVrm.Avalonia.VrmCharacterView
        {
            AutoSimulationStepping = false, TrackPointerWithLookAt = false
        };
        var c = view.Controller;
        var d = c.Drive;
        var sink = new FailingSink { Sample = 40 };
        var track = SpeechVisemeTrack.FromPinyinAnnotations(Enumerable.Range(0, 9)
            .Select(i => new SpeechPinyinAnnotation(i == 5 ? "hao3" : "ni3", i * .25d, .20d)));
        Check(d.BeginTurn(1, 1) && d.BindSpeech(1, 1, track, sink), "bind before presentation gap");
        Check(d.Submit(new(1, 1, "face", 1, 0) { Expressions = [new("happy", 1)] }) == DriveStatus.Queued,
            "face lease before gap");
        view.AdvanceSimulation(Dt);
        sink.Sample = 1251;
        var burst = view.AdvanceSimulation(1.21087f);
        var tm = c.LipSync.Telemetry;
        Check(burst.Accepted && burst.Steps == 4 && burst.DroppedSeconds > 1 && d.SkippedTimeUs > 1_000_000,
            "unbounded catch-up or lost gap accounting");
        Check(Math.Abs(c.LipSync.PlaybackSeconds - 1.251) < 1e-8 && tm.SeekCount == 1 && tm.EventsApplied == 2 &&
            tm.EventsDroppedByJump == 4 && tm.EventsMissed == 0 && tm.UnderrunCount == 0,
            "catch-up must not replay old mouth events, advance the device twice or report a frozen device");
        var pose = c.Runtime.Pose;
        Check(pose.GetExpressionWeight("ih") == 0 && pose.GetExpressionWeight("aa") > 0 &&
            Math.Abs(pose.GetExpressionWeight("aa") - track.Sample(1.251).Openness) < 1e-5,
            "not following current vowel after jump");
        sink.Sample = 1268;
        view.AdvanceSimulation(Dt);
        Check(d.IsOpen && d.ActiveChannels == 0 && pose.GetExpressionWeight("happy") == 0,
            "expired expression resurfaced after stall");
        sink.Sample = 1510;
        view.AdvanceSimulation(.242f);
        Check(c.LipSync.Telemetry.EventsApplied == 3 && c.LipSync.Telemetry.EventsDroppedByJump == 4,
            "next valid mouth event was lost or double-counted");
        Check(d.Cancel(1, 1) && sink.StopAttempted && !c.LipSync.IsSpeaking, "cancel after jump");
        tm = c.LipSync.Telemetry;
        Check(tm.EventsDroppedByCancel == 2 && tm.EventsTotal == tm.EventsApplied + tm.EventsDroppedByJump + tm.EventsDroppedByCancel,
            "presentation gap lost event accounting");
    }

    public static void JitterAndContacts()
    {
        var reference = Create();
        var jitter = Create();
        var a = reference.Drive;
        var b = jitter.Drive;
        a.BeginTurn(1, 1);
        b.BeginTurn(1, 1);
        var random = new Random(165);
        var packets = Enumerable.Range(1, 90).Select(i => new DriveFrame(1, 1, "motion", i, 100000 + 30000L * i)
        {
            Expressions = [new("happy", (float)random.NextDouble())],
            Bones = [new(HumanoidBone.LeftUpperArm, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, (float)random.NextDouble()))]
        }).ToArray();
        foreach (var f in packets) Check(a.Submit(f) == DriveStatus.Queued, "reference input");
        var arrivals = packets.Select(f => (Us: f.AtUs - random.Next(30000, 130000), Frame: f)).OrderBy(x => x.Us).ToArray();
        var next = 0;
        for (var step = 0; step < 210; step++)
        {
            while (next < arrivals.Length && arrivals[next].Us <= b.TimeUs)
            {
                var f = arrivals[next++].Frame;
                Check(b.Submit(f) == DriveStatus.Queued && b.Submit(f) == DriveStatus.Stale, "future jitter or duplicate");
            }
            Step(reference, 1);
            Step(jitter, 1);
            Check(a.Applied == b.Applied && reference.Runtime.Pose.WorldMatrices.SequenceEqual(jitter.Runtime.Pose.WorldMatrices) &&
                reference.Runtime.Pose.GetExpressionWeight("happy") == jitter.Runtime.Pose.GetExpressionWeight("happy"), "arrival jitter changed playback");
        }
        Check(a.Applied == 90 && b.Dropped == 90 && b.ActiveChannels == 0, "jitter accounting");
        Check(b.BeginTurn(1, 2), "contact turn");
        var pose = jitter.Runtime.Pose;
        var idx = pose.Document.HumanoidBones[HumanoidBone.LeftFoot];
        var before = pose.GetNodeWorldPosition(idx);
        b.Submit(new(1, 2, "plant", 1, b.TimeUs) { LeftContact = 1f, HoldUs = 1_000_000 });
        Step(jitter, 8);
        b.Submit(new(1, 2, "upper", 1, b.TimeUs) { RootWorld = new(.04f, -.05f, 0), HoldUs = 800_000 });
        Step(jitter, 12);
        Check(Vector3.Distance(pose.GetNodeWorldPosition(idx), before) < .001f && pose.RootPosition.X > .039f, "contact failed to hold across body motion");
        b.Cancel(1, 2);
        Step(jitter, 12);
        Check(b.ActiveChannels == 0 && Vector3.Distance(pose.GetNodeWorldPosition(idx), before) > .03f, "stuck foot lease after cancel");
    }

    public static void StdioReplay()
    {
        const string input = """
            {"op":"begin","session":1,"turn":1}
            {"op":"frame","frame":{"session":1,"turn":1,"source":"test","sequence":1,"atUs":0,"yawDegrees":30,"bones":[{"bone":"head","rotation":{"x":0,"y":0,"z":0,"w":1}}]}}
            {"op":"tick","steps":6}
            {"op":"hit","origin":{"x":100,"y":100,"z":100},"direction":{"x":1}}
            {"op":"notAnOperation"}
            """;
        var c = Create();
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(input + "\n" + new string('x', 65537) + "\n{\"op\":\"state\"}"));
        var output = new StringWriter();
        Check(AvatarDriveProtocol.Run(stream, output, c) == 0 && !c.Drive.IsOpen, "EOF failed to close stream");
        var replies = output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Check(replies.Length == 7, "bad reply count");
        for (var i = 0; i < replies.Length; i++)
        {
            using var doc = JsonDocument.Parse(replies[i]);
            var root = doc.RootElement;
            Check(root.GetProperty("ok").GetBoolean() == (i is not 4 and not 5), replies[i]);
            if (i == 2)
            {
                var state = root.GetProperty("state");
                Check(state.GetProperty("applied").GetInt64() == 1 && Math.Abs(state.GetProperty("yawDegrees").GetSingle() - 30) < .001f, "pose omitted from response");
            }
        }
    }
}

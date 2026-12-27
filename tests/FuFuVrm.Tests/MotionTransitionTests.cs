using System.Numerics;
using FuFuVrm;

internal static class MotionTransitionTests
{
    private const float Dt = 1f / 60f;
    private readonly record struct Frame(Vector3 Hand, Quaternion Arm);

    private sealed class Rig(VrmDocument doc)
    {
        public readonly CharacterMotionMixer Mixer = new();
        public readonly AvatarPose Pose = new(doc);

        public Frame Sample(float seconds = 0f)
        {
            Pose.ResetToRestPose();
            Mixer.StepAndApply(Pose, seconds);
            Pose.EvaluateWorldMatrices();
            return new Frame(Pose.GetNodeWorldPosition(doc.HumanoidBones[HumanoidBone.LeftHand]),
                Pose.LocalRotations[doc.HumanoidBones[HumanoidBone.LeftUpperArm]]);
        }
    }

    private static Quaternion Z(float degrees) => Quaternion.CreateFromAxisAngle(Vector3.UnitZ, degrees * MathF.PI / 180f);

    private static VrmAnimationClip Arm(float start, float? end = null)
    {
        var a = Z(start);
        var b = Z(end ?? start);
        return new VrmAnimationClip
        {
            Name = $"arm_{start}", Duration = 2f,
            Channels = [new VrmAnimationChannel
            {
                TargetHumanoidBone = HumanoidBone.LeftUpperArm, Path = VrmAnimationPath.Rotation,
                InputTimes = [0f, 2f], OutputValues = [a.X, a.Y, a.Z, a.W, b.X, b.Y, b.Z, b.W], ComponentStride = 4
            }]
        };
    }

    private static float Degrees(Quaternion a, Quaternion b)
    {
        if (Quaternion.Dot(a, b) < 0f) b = -b;
        return 4f * MathF.Asin((a - b).Length() * 0.5f) * VrmMath.RadToDeg;
    }

    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    public static void MidpointsAndGrid()
    {
        var doc = ProceduralAvatarBuilder.CreateCyberIdolTestAvatar();
        float worstJump = 0f, worstAngle = 0f, worstNextError = 0f;

        float Measure(int hz, int angle, int tick, bool interrupt)
        {
            var rig = new Rig(doc);
            var dt = 1f / hz;
            rig.Mixer.CrossFadeBase(Arm(-angle), 0f);
            var before = rig.Sample(dt);
            rig.Mixer.CrossFadeBase(Arm(angle), 1f);
            for (var i = 0; i < tick; i++) before = rig.Sample(dt);
            if (interrupt) rig.Mixer.CrossFadeBase(Arm(0f), 1f);
            var same = rig.Sample();
            worstJump = MathF.Max(worstJump, Vector3.Distance(before.Hand, same.Hand));
            worstAngle = MathF.Max(worstAngle, Degrees(before.Arm, same.Arm));
            var next = rig.Sample(dt);
            // Independent analytic control for constant Z rotations; slowing every fade cannot pass.
            static float Ease(float t) => t * t * (3f - 2f * t);
            var expected = interrupt
                ? angle * (2f * Ease(tick * dt) - 1f) * (1f - Ease(dt))
                : angle * (2f * Ease((tick + 1) * dt) - 1f);
            worstNextError = MathF.Max(worstNextError, Degrees(next.Arm, Z(expected)));
            return Vector3.Distance(before.Hand, next.Hand) * 100f;
        }

        foreach (var hz in new[] { 30, 60, 144 })
        {
            var control = Measure(hz, 60, hz / 2, false);
            var interrupted = Measure(hz, 60, hz / 2, true);
            Console.WriteLine($"  {hz} Hz midpoint, next step cm: control={control:F3} interrupted={interrupted:F3}");
        }
        foreach (var interrupt in new[] { false, true })
        {
            var grid = (from angle in new[] { 30, 45, 60, 75, 85 }
                        from k in Enumerable.Range(0, 20)
                        select Measure(60, angle, 10 + 2 * k, interrupt)).Order().ToArray();
            Check(grid.All(float.IsFinite), "Non-finite hand displacement.");
            Console.WriteLine($"  60 Hz n=100 interrupted={interrupt} next cm: p95={grid[94]:F3} max={grid[^1]:F3} over7cm={grid.Count(x => x > 7f)}");
        }
        Console.WriteLine($"  Same-time maxima: {1000f * worstJump:F4} mm, {worstAngle:F4} deg");
        Check(worstJump <= 0.001f && worstAngle <= 0.1f && worstNextError <= 0.1f,
            $"Base transition discontinuity: {worstJump:R} m, {worstAngle:R} deg, next angle error {worstNextError:R} deg.");
    }

    public static void RepeatedInterruptions()
    {
        var rig = new Rig(ProceduralAvatarBuilder.CreateCyberIdolTestAvatar());
        var left = Arm(-60f);
        var right = Arm(60f);
        rig.Mixer.CrossFadeBase(left, 0f);
        var previous = rig.Sample();
        rig.Mixer.CrossFadeBase(right, 1f);
        Vector3 velocity = default;
        float speedPeak = 0f, accelerationPeak = 0f;
        void Advance()
        {
            var frame = rig.Sample(Dt);
            var nextVelocity = (frame.Hand - previous.Hand) / Dt;
            speedPeak = MathF.Max(speedPeak, nextVelocity.Length());
            accelerationPeak = MathF.Max(accelerationPeak, (nextVelocity - velocity).Length() / Dt);
            velocity = nextVelocity;
            previous = frame;
        }

        for (var i = 0; i < 30; i++) Advance();
        var lastOutside = 0;
        for (var i = 0; i < 100; i++)
        {
            rig.Mixer.CrossFadeBase(i % 2 == 0 ? left : right, 1f);
            var same = rig.Sample();
            Check(Vector3.Distance(same.Hand, previous.Hand) <= 0.001f && Degrees(same.Arm, previous.Arm) <= 0.1f,
                $"Jump at consecutive interruption {i + 1}.");
            for (var tick = 1; tick <= (i == 99 ? 65 : 6); tick++)
            {
                Advance();
                if (i == 99 && !(Degrees(previous.Arm, Z(60f)) <= 0.1f)) lastOutside = tick;
            }
        }
        Check(lastOutside is > 0 and < 60 && float.IsFinite(speedPeak) && float.IsFinite(accelerationPeak),
            $"Invalid dynamics or failed to converge after 100 interruptions: last outside tick {lastOutside}.");
        Console.WriteLine($"  100 interruptions at 60 Hz: max speed={speedPeak:F3} m/s, max acceleration={accelerationPeak:F3} m/s², settled by tick {lastOutside + 1} ({(lastOutside + 1) * Dt:F3} s)");
    }

    public static void OverlayAndSparseChannels()
    {
        var rig = new Rig(ProceduralAvatarBuilder.CreateCyberIdolTestAvatar());
        var mixer = rig.Mixer;
        var root = rig.Pose.Document.RootNodeIndices[0];
        var transform = new VrmAnimationClip
        {
            Name = "root", Duration = 2f,
            Channels =
            [
                new VrmAnimationChannel { TargetNodeIndex = root, Path = VrmAnimationPath.Translation, InputTimes = [0f], OutputValues = [2f, 0f, 0f], ComponentStride = 3 },
                new VrmAnimationChannel { TargetNodeIndex = root, Path = VrmAnimationPath.Scale, InputTimes = [0f], OutputValues = [3f, 3f, 3f], ComponentStride = 3 }
            ]
        };
        void CheckRoot(float x, float scale)
        {
            Check(Vector3.Distance(rig.Pose.LocalTranslations[root], new Vector3(x, 0f, 0f)) < 1e-5f &&
                  Vector3.Distance(rig.Pose.LocalScales[root], new Vector3(scale)) < 1e-5f, "Root translation or scale did not blend.");
        }

        mixer.CrossFadeBase(Arm(60f), 0f);
        rig.Sample();
        mixer.CrossFadeBase(transform, 1f);
        mixer.PlayOverlayOneShot(Arm(-30f), 0f, 0f, weight: 0.5f);
        var before = rig.Sample(0.5f);
        CheckRoot(1f, 2f);
        mixer.CrossFadeBase(Arm(90f), 1f);
        Check(Degrees(before.Arm, rig.Sample().Arm) <= 0.1f, "Overlay was baked into the interrupted base.");
        CheckRoot(1f, 2f);
        mixer.StopOverlay();
        Check(Degrees(rig.Sample().Arm, Z(30f)) <= 0.1f, "Stopping overlay must reveal the unmodified base.");
        Check(Degrees(rig.Sample(0.5f).Arm, Z(60f)) <= 0.1f, "Wrong arm trajectory after interruption.");
        CheckRoot(0.5f, 1.5f);
        rig.Sample(0.5f);
        CheckRoot(0f, 1f);
        rig.Sample();
        CheckRoot(0f, 1f);
    }

    public static void PlaybackAndReset()
    {
        var rig = new Rig(ProceduralAvatarBuilder.CreateCyberIdolTestAvatar());
        var mixer = rig.Mixer;
        mixer.CrossFadeBase(Arm(0f, 80f), 0f, loop: false);
        rig.Sample(0.5f);
        mixer.CrossFadeBase(Arm(80f), 1f);
        Check(Degrees(rig.Sample(0.5f).Arm, Z(60f)) <= 0.1f, "Uninterrupted source must keep playing.");
        mixer.CrossFadeBase(Arm(-40f), 1f);
        var target = Arm(0f, -80f);
        mixer.CrossFadeBase(target, 1f, loop: false, speed: 2f);
        // No intervening Step(0). The pending -40° clip was never displayed.
        Check(Degrees(rig.Sample(0.5f).Arm, Z(10f)) <= 0.1f, "Back-to-back requests lost the last mixed pose or target time.");
        mixer.CrossFadeBase(target, 1f, loop: false, speed: 2f);
        Check(Degrees(rig.Sample(0.5f).Arm, Z(-80f)) <= 0.1f, "Same clip restarted the fade.");
        mixer.CrossFadeBase(null, 1f);
        Check(Degrees(rig.Sample(0.5f).Arm, Z(-40f)) <= 0.1f, "Soft release to rest failed.");
        mixer.CrossFadeBase(Arm(20f), 1f);
        Check(Degrees(rig.Sample().Arm, Z(-40f)) <= 0.1f, "Interrupting a release jumped.");
        mixer.CrossFadeBase(Arm(-70f), 0f);
        Check(Degrees(rig.Sample().Arm, Z(-70f)) <= 0.1f, "Hard switch retained a stale source.");
        mixer.CrossFadeBase(Arm(30f), 1f);
        rig.Sample(0.4f);
        mixer.CrossFadeBase(Arm(-20f), 1f);
        mixer.Clear();
        Check(mixer.ActiveBaseClip is null && Degrees(rig.Sample().Arm, Quaternion.Identity) <= 0.1f, "Clear leaked the interrupted pose.");

        // Even equal-length rigs cannot share frozen node indices. Retarget the clip instead.
        mixer.CrossFadeBase(Arm(20f), 0f);
        mixer.CrossFadeBase(Arm(60f), 1f);
        rig.Sample(0.5f);
        mixer.CrossFadeBase(Arm(-45f), 1f);
        var other = new AvatarPose(ProceduralAvatarBuilder.CreateCyberIdolTestAvatar());
        mixer.StepAndApply(other, 0f);
        var arm = other.Document.HumanoidBones[HumanoidBone.LeftUpperArm];
        Check(Degrees(other.LocalRotations[arm], Z(-45f)) <= 0.1f, "Frozen source leaked across documents.");
    }
}

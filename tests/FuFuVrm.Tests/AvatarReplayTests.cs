using System.Numerics;
using FuFuVrm;

internal static class AvatarReplayTests
{
    private const int SimulationHz = 60;

    // Simulation time, not wall time. A cue takes effect at the first step starting at or after
    // its timestamp. The direct-step reference uses the independently specified zero-based ticks.
    private static readonly (int Milliseconds, int ExpectedTick, Action<ICharacterController> Apply)[] Cues =
    [
        (0,   0,  c => c.SetFacingYawDegrees(35f)),
        (125, 8,  c => c.LookAtNormalized(0.8f, 0.5f)),
        (250, 15, c => c.SetArmReach(ArmSide.Left, new Vector3(0.3f, 1.4f, 0.3f))),
        (500, 30, c => c.ClearLookAt()),
        (500, 30, c => c.LookAtNormalized(-0.5f, -0.3f)),
        (517, 32, c => c.ApplyPhysicsImpulse(new Vector3(-4f, 0f, 1f))),
        (565, 34, c => c.ReleaseArm(ArmSide.Left)),
        (580, 35, c => c.SetFacingYawDegrees(-20f)),
        (950, 57, c => c.ClearLookAt())
    ];

    public static void PresentationRates()
    {
        foreach (var hz in new[] { 30, 60, 144 })
            Replay(hz, new AvatarSimulationClock());
    }

    public static void PauseAndCatchUp()
    {
        foreach (var hz in new[] { 30, 60, 144 })
        {
            Replay(hz, new AvatarSimulationClock(maxCatchUpSteps: 6), expectedGapSteps: 6);
            Replay(hz, new AvatarSimulationClock(), expectedGapSteps: 4);
        }
    }

    private static void Replay(int hz, AvatarSimulationClock clock, int expectedGapSteps = 0)
    {
        var pause = expectedGapSteps > 0;
        var scenario = $"{hz} Hz, pause={pause}, budget={clock.MaxCatchUpSteps}";
        var doc = ProceduralAvatarBuilder.CreateCyberIdolTestAvatar();
        var reference = new CharacterController(doc);
        var actual = new CharacterController(doc);
        var hand = doc.HumanoidBones[HumanoidBone.LeftHand];
        var restHand = actual.Runtime.Pose.GetNodeWorldPosition(hand);
        var events = new List<(int Sequence, long Tick)>();
        var nextCue = 0;
        var completed = 0;

        void Simulate(float dt)
        {
            // The oracle bypasses both the clock and timestamp dispatch.
            foreach (var cue in Cues)
                if (cue.ExpectedTick == completed) cue.Apply(reference);
            reference.Step(1f / SimulationHz);

            var tick = clock.TotalSimulationSteps;
            if (tick != completed || dt != 1f / SimulationHz)
                throw new InvalidOperationException($"{scenario}: expected callback {completed} at 60 Hz; got {tick}, dt={dt:R}.");
            while (nextCue < Cues.Length && Cues[nextCue].Milliseconds * SimulationHz <= tick * 1000)
            {
                Cues[nextCue].Apply(actual);
                events.Add((nextCue, tick));
                nextCue++;
            }
            actual.Step(dt);
            ComparePose(reference.Runtime.Pose, actual.Runtime.Pose, scenario, completed);
            completed++;
        }

        var caughtUp = 0;
        var dropped = 0d;
        for (var frame = 1; frame <= hz; frame++)
        {
            var result = clock.Advance(1f / hz, Simulate);
            var expectedSteps = frame * SimulationHz / hz + caughtUp;
            if (completed != expectedSteps || clock.TotalSimulationSteps != completed || result.IsCatchUpLimited)
                throw new InvalidOperationException($"{scenario}, frame {frame}: expected {expectedSteps} ticks, got {completed}, dropped {result.DroppedSeconds:R}s.");

            // Inject one extra 100 ms presentation gap exactly halfway through the one-second stream.
            if (!pause || frame != hz / 2) continue;
            var gap = clock.Advance(0.100f, Simulate);
            caughtUp = expectedGapSteps;
            dropped = (6 - caughtUp) / (double)SimulationHz;
            if (gap.Steps != caughtUp || gap.IsCatchUpLimited != (dropped > 0) ||
                !(Math.Abs(gap.DroppedSeconds - dropped) < 1e-6 && gap.AccumulatorSeconds is >= 0f and < 1e-6f))
                throw new InvalidOperationException($"{scenario}: 100 ms should account for 6 ticks ({caughtUp} executed); got {gap}.");
        }

        if (!(Vector3.Distance(restHand, actual.Runtime.Pose.GetNodeWorldPosition(hand)) > 0.001f))
            throw new InvalidOperationException($"{scenario}: expected a moving avatar, not two copies of the rest pose.");
        var expectedEvents = Cues.Select((cue, i) => (i, (long)cue.ExpectedTick));
        if (!events.SequenceEqual(expectedEvents))
            throw new InvalidOperationException($"{scenario}: unexpected event (index, tick) sequence: {string.Join(", ", events)}.");
        var wallSeconds = pause ? 1.1 : 1.0;
        if (!(Math.Abs(clock.TotalDroppedSeconds - dropped) < 1e-6 &&
              Math.Abs(clock.TotalSimulatedSeconds + clock.TotalDroppedSeconds + clock.AccumulatorSeconds - wallSeconds) < 1e-6))
            throw new InvalidOperationException($"{scenario}: simulated + dropped + remainder must account for {wallSeconds}s.");
    }

    private static void ComparePose(AvatarPose expected, AvatarPose actual, string scenario, int tick)
    {
        for (var i = 0; i < expected.WorldMatrices.Length; i++)
        {
            var distance = Vector3.Distance(expected.GetNodeWorldPosition(i), actual.GetNodeWorldPosition(i));
            var a = Quaternion.Normalize(expected.LocalRotations[i]);
            var b = Quaternion.Normalize(actual.LocalRotations[i]);
            // q and -q encode the same rotation. Chord length avoids acos precision loss near 1.
            if (Quaternion.Dot(a, b) < 0f) b = -b;
            var angle = 4f * MathF.Asin((a - b).Length() * 0.5f) * VrmMath.RadToDeg;
            if (!(distance <= 0.001f && angle <= 0.1f))
                throw new InvalidOperationException($"{scenario}, tick {tick}, node {i}: error {distance:R} m / {angle:R} deg.");
        }
    }
}

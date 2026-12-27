using FuFuVrm;

internal static class AvatarSimulationClockTests
{
    public static void Run()
    {
        var observedSteps = new List<float>();
        var clock = new AvatarSimulationClock(stepSeconds: 0.1f, maxCatchUpSteps: 2);

        var partial = clock.Advance(0.05f, observedSteps.Add);
        Assert(partial.Steps == 0, "A partial frame must not invoke a fixed-step callback.");
        AssertNear(partial.AccumulatorSeconds, 0.05f, 1e-5f, "Partial remainder");
        AssertNear(partial.InterpolationAlpha, 0.5f, 1e-5f, "Interpolation alpha");

        var capped = clock.Advance(0.26f, observedSteps.Add);
        Assert(capped.Steps == 2, "Catch-up must respect the configured step budget.");
        Assert(capped.IsCatchUpLimited, "Over-budget elapsed time must be reported as limited.");
        AssertNear(capped.SimulatedSeconds, 0.2f, 1e-5f, "Simulated time");
        AssertNear(capped.DroppedSeconds, 0.1f, 1e-5f, "Dropped time");
        AssertNear(capped.AccumulatorSeconds, 0.01f, 1e-5f, "Remainder after dropping overdue steps");
        Assert(observedSteps.Count == 2, "Only the bounded number of callbacks should run.");
        AssertNear(observedSteps[0], 0.1f, 1e-5f, "First fixed callback step");
        AssertNear(observedSteps[1], 0.1f, 1e-5f, "Second fixed callback step");
        Assert(clock.TotalSimulationSteps == 2, "Total simulation step telemetry mismatch.");
        AssertNear((float)clock.TotalSimulatedSeconds, 0.2f, 1e-5f, "Total simulated telemetry");
        AssertNear((float)clock.TotalDroppedSeconds, 0.1f, 1e-5f, "Total dropped telemetry");

        var zero = clock.Advance(0f, observedSteps.Add);
        Assert(zero.Steps == 0 && !zero.IsCatchUpLimited, "Zero elapsed time must be a no-op.");

        clock.Reset();
        Assert(clock.TotalSimulationSteps == 0 && clock.TotalDroppedSeconds == 0d, "Reset must clear clock telemetry.");
        AssertNear(clock.AccumulatorSeconds, 0f, 1e-5f, "Reset remainder");

        // Do not round a genuinely short frame up, even one float below the boundary.
        var early = clock.Advance(MathF.BitDecrement(0.1f), observedSteps.Add);
        Assert(early.Steps == 0 && early.InterpolationAlpha < 1f, "A sub-step must remain pending.");
        clock.Reset();
        clock.Advance(0.05f, observedSteps.Add);
        var boundary = clock.Advance(0.25f, observedSteps.Add);
        Assert(boundary.Steps == 2 && boundary.IsCatchUpLimited, "50 + 250 ms should account for three 100 ms ticks.");
        AssertNear(boundary.DroppedSeconds, 0.1f, 1e-6f, "Whole step dropped at exact boundary");
        AssertNear(boundary.AccumulatorSeconds, 0f, 1e-6f, "No pending step after exact boundary");

        AssertThrows<ArgumentOutOfRangeException>(
            () => clock.Advance(float.NaN, observedSteps.Add),
            "NaN elapsed time must be rejected.");
        AssertThrows<ArgumentOutOfRangeException>(
            () => clock.Advance(-0.1f, observedSteps.Add),
            "Negative elapsed time must be rejected.");
        AssertThrows<ArgumentNullException>(
            () => clock.Advance(0.1f, null!),
            "A missing simulation callback must be rejected.");
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void AssertNear(float actual, float expected, float tolerance, string label)
    {
        if (!float.IsFinite(actual) || MathF.Abs(actual - expected) > tolerance)
            throw new InvalidOperationException($"{label}: expected {expected} ± {tolerance}, actual {actual}");
    }

    private static void AssertThrows<TException>(Action action, string message)
        where TException : Exception
    {
        try
        {
            action();
        }
        catch (TException)
        {
            return;
        }

        throw new InvalidOperationException(message);
    }
}

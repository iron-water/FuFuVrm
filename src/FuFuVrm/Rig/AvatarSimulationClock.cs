namespace FuFuVrm;

/// <summary>
/// Result of one <see cref="AvatarSimulationClock.Advance"/> call.
/// </summary>
public readonly record struct AvatarSimulationAdvance(
    int Steps,
    float SimulatedSeconds,
    float DroppedSeconds,
    float AccumulatorSeconds,
    float InterpolationAlpha)
{
    /// <summary>Gets whether the catch-up budget was exhausted and simulation time was discarded.</summary>
    public bool IsCatchUpLimited => DroppedSeconds > 0f;
}

/// <summary>
/// Accumulates host/presentation elapsed time and advances a character with a deterministic fixed step.
/// The adapter is intentionally independent from <see cref="AvatarRuntime"/> so hosts can choose when to
/// sample/render the pose while still bounding catch-up work after a pause or a slow frame.
/// </summary>
/// <remarks>
/// A normal call retains a sub-step remainder for interpolation and invokes the supplied callback zero or
/// more times with exactly <see cref="StepSeconds"/>. If <see cref="MaxCatchUpSteps"/> is reached, whole
/// overdue steps are dropped and reported rather than silently causing an unbounded update loop.
/// Intervals matching the float representation of an integer-Hz period are timed at that rate;
/// the simulation callback still receives the original float step.
/// </remarks>
public sealed class AvatarSimulationClock
{
    public const float DefaultStepSeconds = 1f / 60f;
    public const int DefaultMaxCatchUpSteps = 4;

    private readonly double _stepSeconds;
    private readonly int _maxCatchUpSteps;
    private double _pendingSteps;

    public AvatarSimulationClock(
        float stepSeconds = DefaultStepSeconds,
        int maxCatchUpSteps = DefaultMaxCatchUpSteps)
    {
        if (!float.IsFinite(stepSeconds) || stepSeconds <= 0f)
            throw new ArgumentOutOfRangeException(nameof(stepSeconds), "Fixed simulation step must be finite and greater than zero.");
        if (maxCatchUpSteps < 1)
            throw new ArgumentOutOfRangeException(nameof(maxCatchUpSteps), "Catch-up budget must be at least one step.");

        _stepSeconds = NominalSeconds(stepSeconds);
        _maxCatchUpSteps = maxCatchUpSteps;
    }

    /// <summary>Fixed duration passed to every simulation callback.</summary>
    public float StepSeconds => (float)_stepSeconds;

    /// <summary>Maximum simulation callbacks allowed during one <see cref="Advance"/> call.</summary>
    public int MaxCatchUpSteps => _maxCatchUpSteps;

    /// <summary>Unsimulated sub-step remainder retained for interpolation.</summary>
    public float AccumulatorSeconds => (float)(_pendingSteps * _stepSeconds);

    /// <summary>Remainder expressed as a [0, 1) interpolation factor.</summary>
    public float InterpolationAlpha => Math.Clamp((float)_pendingSteps, 0f, MathF.BitDecrement(1f));

    /// <summary>Total fixed simulation callbacks successfully completed since construction or reset.</summary>
    public long TotalSimulationSteps { get; private set; }

    /// <summary>Nominal duration of all completed steps since construction or reset.</summary>
    public double TotalSimulatedSeconds => TotalSimulationSteps * _stepSeconds;

    /// <summary>Total whole fixed-step time discarded after exhausting the catch-up budget.</summary>
    public double TotalDroppedSeconds { get; private set; }

    /// <summary>
    /// Adds presentation elapsed time and runs up to <see cref="MaxCatchUpSteps"/> fixed simulation steps.
    /// </summary>
    /// <param name="elapsedSeconds">Elapsed wall/presentation time since the previous call.</param>
    /// <param name="simulate">Callback that advances the character by exactly <see cref="StepSeconds"/>.</param>
    /// <returns>Per-call step counts, simulated/dropped time, and the retained interpolation remainder.</returns>
    public AvatarSimulationAdvance Advance(float elapsedSeconds, Action<float> simulate)
    {
        ArgumentNullException.ThrowIfNull(simulate);
        if (!float.IsFinite(elapsedSeconds) || elapsedSeconds < 0f)
            throw new ArgumentOutOfRangeException(nameof(elapsedSeconds), "Elapsed time must be finite and non-negative.");

        _pendingSteps += NominalSeconds(elapsedSeconds) / _stepSeconds;
        // Remove double arithmetic noise at whole ticks (e.g. 12 frames at 144 Hz = 5 steps).
        // This tolerance is in ticks and far smaller than a float ULP at a one-step boundary.
        var nearest = Math.Round(_pendingSteps);
        if (nearest >= 1d && Math.Abs(_pendingSteps - nearest) < 1e-12d)
            _pendingSteps = nearest;

        var steps = 0;
        while (_pendingSteps >= 1d && steps < _maxCatchUpSteps)
        {
            // Subtract only after the callback returns so a callback exception leaves the current
            // fixed step pending instead of losing time silently.
            simulate(StepSeconds);
            _pendingSteps -= 1d;
            steps++;
            TotalSimulationSteps++;
        }

        var overdueSteps = Math.Floor(_pendingSteps);
        _pendingSteps -= overdueSteps;
        var droppedSeconds = overdueSteps * _stepSeconds;
        TotalDroppedSeconds += droppedSeconds;

        return new AvatarSimulationAdvance(
            steps,
            (float)(steps * _stepSeconds),
            (float)droppedSeconds,
            AccumulatorSeconds,
            InterpolationAlpha);
    }

    private static double NominalSeconds(float seconds)
    {
        // Promoting 1f / 60f to double retains float rounding: 0.1f then buys only five steps.
        // Recover the integer rate only when its period round-trips to the exact input float.
        if (seconds == 0f || seconds > 1f) return seconds;
        var period = 1d / Math.Round(1d / seconds);
        return (float)period == seconds ? period : seconds;
    }

    /// <summary>Clears the accumulated remainder and all telemetry counters.</summary>
    public void Reset()
    {
        _pendingSteps = 0d;
        TotalSimulationSteps = 0;
        TotalDroppedSeconds = 0d;
    }
}

namespace FuFuVrm;

/// <summary>Original, procedural base actions, independent of clip names and host UI.</summary>
public enum CharacterAction
{
    Idle, Wave, Nod, ShakeHead, Bow, Think, Cheer, Shy, Present, Shrug, Stretch, Listen, Sit
}

/// <summary>
/// Fits and caches local motion clips for one controller. Call from the simulation thread.
/// Uses the normal base layer, so overlays, speech, live drive, IK and physics still run.
/// </summary>
public sealed class CharacterActionPlayer
{
    public const int MaxSequenceLength = 64;
    private readonly CharacterMotionMixer _mixer;
    private readonly ActionRig _rig;
    private readonly Dictionary<CharacterAction, VrmAnimationClip> _clips = [];

    internal CharacterActionPlayer(VrmDocument document, CharacterMotionMixer mixer)
    {
        _mixer = mixer;
        _rig = new ActionRig(document);
        Available = Array.AsReadOnly(Enum.GetValues<CharacterAction>().Where(_rig.Supports).ToArray());
    }

    /// <summary>Only actions supported by the actual skeleton. A non-humanoid may have none.</summary>
    public IReadOnlyList<CharacterAction> Available { get; }
    /// <summary>Null before the first action or once a regular clip takes the base layer.</summary>
    public CharacterAction? Current => _mixer.BaseAction;
    public bool IsLooping => Current.HasValue && _mixer.BaseLoop;
    /// <summary>Number of scheduled gestures including the current one, or zero outside a sequence.</summary>
    public int SequenceRemaining => _mixer.SequenceRemaining;
    /// <summary>Length of one cycle at normal speed, or zero if not playing a built-in action.</summary>
    public float DurationSeconds => Current.HasValue ? _mixer.ActiveBaseClip?.Duration ?? 0 : 0;
    /// <summary>Normalized phase of the active built-in action, or zero when external motion owns the base.</summary>
    public float Progress => DurationSeconds > 0 ? Math.Clamp(_mixer.BaseTime / DurationSeconds, 0f, 1f) : 0;

    /// <summary>
    /// Starts or replays an action. A one-shot returns to relaxed idle. Request Idle to interrupt.
    /// Speed is a multiplier in [0.1, 4]. Invalid or unavailable requests leave playback untouched.
    /// </summary>
    public bool TryPlay(CharacterAction action, float fadeSeconds = .28f, float speed = 1f, bool repeat = false)
    {
        if (!ValidTiming(fadeSeconds, speed) || !Available.Contains(action)) return false;
        Start(action, fadeSeconds, speed, repeat, null);
        return true;
    }

    /// <summary>
    /// Play 1–64 available gestures once each, then return to idle. Validates and snapshots the
    /// whole sequence before replacing playback. Idle is a destination, not a sequence entry.
    /// </summary>
    public bool TryPlaySequence(ReadOnlySpan<CharacterAction> actions, float fadeSeconds = .28f, float speed = 1f)
    {
        if (!ValidTiming(fadeSeconds, speed) || actions.Length is 0 or > MaxSequenceLength) return false;
        foreach (var action in actions)
            if (action == CharacterAction.Idle || !Available.Contains(action)) return false;
        var steps = new ActionStep[actions.Length];
        for (var i = 0; i < actions.Length; i++) steps[i] = new ActionStep(actions[i], Clip(actions[i]));
        Start(steps[0].Action, fadeSeconds, speed, false, steps);
        return true;
    }

    private static bool ValidTiming(float fade, float speed) =>
        float.IsFinite(fade) && fade >= 0 && speed is >= .1f and <= 4f;

    private void Start(CharacterAction action, float fadeSeconds, float speed, bool repeat, ActionStep[]? steps)
    {
        var idle = Clip(CharacterAction.Idle);
        var clip = Clip(action);
        // Keep a short gesture visible even if the caller requests a fade longer than the gesture.
        var fade = Math.Min(fadeSeconds, clip.Duration / speed * .5f);
        _mixer.StartAction(action, clip, idle, fade, speed, repeat, _rig.Seat, steps);
    }

    /// <summary>Keep phase. Enabling repeat drops any queue and loops this gesture. Idle and external clips are unaffected.</summary>
    public void SetRepeat(bool repeat) => _mixer.SetActionRepeat(repeat);

    private VrmAnimationClip Clip(CharacterAction action)
    {
        if (!_clips.TryGetValue(action, out var clip)) _clips.Add(action, clip = _rig.Bake(action));
        return clip;
    }
}

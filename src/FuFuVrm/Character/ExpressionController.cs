namespace FuFuVrm;

/// <summary>
/// Smoothly damped facial expression controller combining a persistent base mood,
/// temporary timed reactions (e.g., head-pat smile, error frown, surprise), manual expression overrides,
/// and natural periodic blinking without harsh snaps.
/// </summary>
public sealed class ExpressionController
{
    private readonly Dictionary<string, float> _currentWeights = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, float> _manualOverrides = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _aliases = new(StringComparer.OrdinalIgnoreCase);

    private CharacterMood _baseMood = CharacterMood.Neutral;
    private CharacterMood? _transientMood;
    private float _transientRemaining;
    private float _elapsed;
    private float _nextBlinkIn = 2.9f;
    private float _blinkTimer = -1f;

    public bool EnableAutoBlink { get; set; } = true;
    public float BlendSharpness { get; set; } = 12f;
    public CharacterMood BaseMood => _baseMood;
    public CharacterMood EffectiveMood => _transientMood ?? _baseMood;

    public void SetAliases(IReadOnlyDictionary<string, string>? aliases)
    {
        _aliases.Clear();
        if (aliases is null) return;
        foreach (var (k, v) in aliases)
            _aliases[k] = v;
    }

    public void SetBaseMood(CharacterMood mood) => _baseMood = mood;

    public void TriggerTransientMood(CharacterMood mood, float durationSeconds)
    {
        _transientMood = mood;
        _transientRemaining = MathF.Max(0.05f, durationSeconds);
    }

    public void SetManualOverride(string expressionName, float weight)
    {
        if (string.IsNullOrWhiteSpace(expressionName)) return;
        var w = Math.Clamp(weight, 0f, 1f);
        if (w <= 1e-4f) _manualOverrides.Remove(expressionName);
        else _manualOverrides[expressionName] = w;
    }

    public void ClearManualOverrides() => _manualOverrides.Clear();

    public float GetWeight(string expressionName) =>
        _currentWeights.TryGetValue(expressionName, out var w) ? w : 0f;

    public void StepAndApply(AvatarPose pose, float deltaSeconds, LipSyncController? lipSync = null)
    {
        if (deltaSeconds <= 0f) return;
        _elapsed += deltaSeconds;

        if (_transientMood is not null)
        {
            _transientRemaining -= deltaSeconds;
            if (_transientRemaining <= 0f)
            {
                _transientMood = null;
                _transientRemaining = 0f;
            }
        }

        // Compute target weight table for this frame.
        var targets = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
        ApplyMoodTargets(EffectiveMood, targets);

        foreach (var (name, w) in _manualOverrides)
            targets[ResolveAlias(name)] = w;

        // Auto blink (suppressed slightly during Sleepy/Happy closed-eye moods so eyelids don't over-collapse).
        var blink = UpdateAutoBlink(deltaSeconds);
        if (blink > 1e-4f && EffectiveMood != CharacterMood.Sleepy)
        {
            var blinkKey = ResolveAlias("blink");
            targets[blinkKey] = MathF.Max(targets.GetValueOrDefault(blinkKey), blink);
        }

        // Merge live lip-sync vowel channels (aa / ih / ou / ee / oh).
        if (lipSync is not null)
        {
            lipSync.CopyTo(targets, ResolveAlias);
        }

        // Smoothly damp all active and fading channels.
        var factor = VrmMath.ExpDampFactor(BlendSharpness, deltaSeconds);
        var keys = new HashSet<string>(_currentWeights.Keys, StringComparer.OrdinalIgnoreCase);
        keys.UnionWith(targets.Keys);

        pose.ClearExpressions();
        foreach (var key in keys)
        {
            var cur = _currentWeights.GetValueOrDefault(key);
            var dst = targets.GetValueOrDefault(key);
            var next = cur + (dst - cur) * factor;
            if (next < 0.002f && dst <= 0.002f)
            {
                _currentWeights.Remove(key);
            }
            else
            {
                _currentWeights[key] = next;
                pose.SetExpressionWeight(key, next);
            }
        }
    }

    private string ResolveAlias(string name) =>
        _aliases.TryGetValue(name, out var mapped) ? mapped : name;

    private void ApplyMoodTargets(CharacterMood mood, Dictionary<string, float> targets)
    {
        switch (mood)
        {
            case CharacterMood.Happy:
                targets[ResolveAlias("happy")] = 0.85f;
                break;
            case CharacterMood.Relaxed:
                targets[ResolveAlias("relaxed")] = 0.70f;
                targets[ResolveAlias("happy")] = 0.25f;
                break;
            case CharacterMood.Focused:
                targets[ResolveAlias("neutral")] = 1.0f;
                break;
            case CharacterMood.Surprised:
                targets[ResolveAlias("surprised")] = 0.90f;
                targets[ResolveAlias("oh")] = 0.28f;
                break;
            case CharacterMood.Sad:
                targets[ResolveAlias("sad")] = 0.85f;
                break;
            case CharacterMood.Angry:
                targets[ResolveAlias("angry")] = 0.85f;
                break;
            case CharacterMood.Sleepy:
                targets[ResolveAlias("blink")] = 0.72f;
                targets[ResolveAlias("relaxed")] = 0.55f;
                break;
        }
    }

    private float UpdateAutoBlink(float dt)
    {
        if (!EnableAutoBlink) return 0f;

        if (_blinkTimer < 0f)
        {
            _nextBlinkIn -= dt;
            if (_nextBlinkIn <= 0f)
            {
                _blinkTimer = 0f;
                var frac = MathF.Abs(MathF.Sin(_elapsed * 12.9898f) * 43758.5453f) % 1f;
                _nextBlinkIn = 2.6f + frac * 2.8f;
            }
            return 0f;
        }

        const float blinkDuration = 0.16f;
        _blinkTimer += dt;
        if (_blinkTimer >= blinkDuration)
        {
            _blinkTimer = -1f;
            return 0f;
        }

        var phase = _blinkTimer / blinkDuration;
        return Math.Clamp(phase < 0.45f ? phase / 0.45f : (1f - phase) / 0.55f, 0f, 1f);
    }
}

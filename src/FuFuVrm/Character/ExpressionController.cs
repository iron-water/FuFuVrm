namespace FuFuVrm;

/// <summary>
/// Smoothly damped facial expression controller combining a persistent base mood,
/// temporary timed reactions (e.g., head-pat smile, error frown, surprise), manual expression overrides,
/// and natural periodic blinking without harsh snaps.
/// </summary>
public sealed class ExpressionController
{
    private readonly Dictionary<string, float> _currentWeights = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, float> _speechWeights = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, float> _manualOverrides = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _aliases = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, float> _targets = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _allKeys = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _removeKeys = [];

    private static readonly string[] AutoEmotionOrder = ["happy", "angry", "sad", "relaxed", "surprised"];
    private static readonly string[] AutoVowelOrder = ["aa", "ih", "ou", "ee", "oh"];

    private CharacterMood _baseMood = CharacterMood.Neutral;
    private CharacterMood? _transientMood;
    private float _transientRemaining;
    private float _elapsed;
    private float _autoEmotionClock;
    private float _autoLipSyncClock;
    private float _nextBlinkIn = 2.9f;
    private float _blinkTimer = -1f;
    private float _blendSharpness = 12f;

    public bool EnableAutoBlink { get; set; } = true;

    /// <summary>Cycles Happy/Angry/Sad/Relaxed/Surprised automatically (aligned with UniVRM VRM10AutoExpression).</summary>
    public bool EnableAutoEmotions { get; set; }

    /// <summary>Cycles Aa/Ih/Ou/Ee/Oh vowels automatically (aligned with UniVRM VRM10AIUEO).</summary>
    public bool EnableAutoLipSync { get; set; }
    public float BlendSharpness
    {
        get => _blendSharpness;
        set
        {
            if (float.IsFinite(value)) _blendSharpness = value;
        }
    }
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
        if (!float.IsFinite(durationSeconds)) return;
        _transientMood = mood;
        _transientRemaining = MathF.Max(0.05f, durationSeconds);
    }

    public void SetManualOverride(string expressionName, float weight)
    {
        if (string.IsNullOrWhiteSpace(expressionName) || !float.IsFinite(weight)) return;
        var w = Math.Clamp(weight, 0f, 1f);
        if (w <= 1e-4f) _manualOverrides.Remove(expressionName);
        else _manualOverrides[expressionName] = w;
    }

    public void ClearManualOverrides() => _manualOverrides.Clear();

    public float GetManualOverride(string expressionName) =>
        string.IsNullOrWhiteSpace(expressionName) ? 0f : _manualOverrides.GetValueOrDefault(expressionName);

    public float GetWeight(string expressionName)
    {
        var key = ResolveAlias(expressionName);
        return MathF.Max(
            MathF.Max(_currentWeights.GetValueOrDefault(expressionName), _currentWeights.GetValueOrDefault(key)),
            MathF.Max(_speechWeights.GetValueOrDefault(expressionName), _speechWeights.GetValueOrDefault(key)));
    }

    /// <summary>
    /// Reads the pose-level resolved weight for an expression (combines the host controller layer with
    /// VRMA animation channels and applies VRM 1.0 binary / override rules).
    /// </summary>
    public float GetResolvedWeight(AvatarPose pose, string expressionName)
    {
        ArgumentNullException.ThrowIfNull(pose);
        return pose.GetResolvedExpressionWeight(ResolveAlias(expressionName));
    }

    public void StepAndApply(AvatarPose pose, float deltaSeconds, LipSyncController? lipSync = null)
    {
        ArgumentNullException.ThrowIfNull(pose);
        if (!float.IsFinite(deltaSeconds) || deltaSeconds <= 0f) return;
        var nextElapsed = _elapsed + deltaSeconds;
        if (!float.IsFinite(nextElapsed)) return;
        _elapsed = nextElapsed;

        if (_transientMood is not null)
        {
            var remaining = _transientRemaining - deltaSeconds;
            _transientRemaining = float.IsFinite(remaining) ? remaining : 0f;
            if (_transientRemaining <= 0f)
            {
                _transientMood = null;
                _transientRemaining = 0f;
            }
        }

        // Reuse scratch collections to stay allocation-free at 60+ Hz.
        var targets = _targets;
        targets.Clear();
        ApplyMoodTargets(EffectiveMood, targets);

        foreach (var (name, w) in _manualOverrides)
            targets[ResolveAlias(name)] = w;

        if (EnableAutoEmotions)
        {
            _autoEmotionClock += deltaSeconds;
            var (key, w) = EvaluateCycle(AutoEmotionOrder, _autoEmotionClock, rampSeconds: 0.65f, holdSeconds: 0.65f, pauseSeconds: 0.45f);
            if (w > 1e-4f)
            {
                var rk = ResolveAlias(key);
                targets[rk] = MathF.Max(targets.GetValueOrDefault(rk), w);
            }
        }
        else _autoEmotionClock = 0f;

        if (EnableAutoLipSync)
        {
            _autoLipSyncClock += deltaSeconds;
            var (key, w) = EvaluateCycle(AutoVowelOrder, _autoLipSyncClock, rampSeconds: 0.22f, holdSeconds: 0.35f, pauseSeconds: 0.25f);
            if (w > 1e-4f)
            {
                var rk = ResolveAlias(key);
                targets[rk] = MathF.Max(targets.GetValueOrDefault(rk), w);
            }
        }
        else _autoLipSyncClock = 0f;

        // Auto blink (suppressed during Sleepy so eyelids stay relaxed/half-closed).
        if (!float.IsFinite(_nextBlinkIn)) _nextBlinkIn = 2.9f;
        if (!float.IsFinite(_blinkTimer)) _blinkTimer = -1f;
        var blink = UpdateAutoBlink(deltaSeconds);
        if (blink > 1e-4f && EffectiveMood != CharacterMood.Sleepy)
        {
            var blinkKey = ResolveAlias("blink");
            targets[blinkKey] = MathF.Max(targets.GetValueOrDefault(blinkKey), blink);
        }

        _removeKeys.Clear();
        foreach (var (key, value) in targets)
        {
            if (!float.IsFinite(value)) { _removeKeys.Add(key); continue; }
            var clamped = Math.Clamp(value, 0f, 1f);
            if (clamped <= 1e-5f) _removeKeys.Add(key);
            else targets[key] = clamped;
        }
        foreach (var key in _removeKeys) targets.Remove(key);

        // Smoothly damp all active and fading channels.
        var sharpness = float.IsFinite(_blendSharpness) ? _blendSharpness : 12f;
        var factor = VrmMath.ExpDampFactor(sharpness, deltaSeconds);
        if (!float.IsFinite(factor)) factor = 1f;
        factor = Math.Clamp(factor, 0f, 1f);
        var keys = _allKeys;
        keys.Clear();
        foreach (var k in _currentWeights.Keys) keys.Add(k);
        foreach (var k in targets.Keys) keys.Add(k);

        pose.ClearHostExpressionWeights();
        foreach (var key in keys)
        {
            var cur = _currentWeights.GetValueOrDefault(key);
            if (!float.IsFinite(cur)) cur = 0f;
            var dst = targets.GetValueOrDefault(key);
            if (!float.IsFinite(dst)) dst = 0f;
            var next = cur + (dst - cur) * factor;
            if (!float.IsFinite(next)) next = dst;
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

        // LipSyncController already shapes attack/release and snaps to the actual cursor on a
        // seek. Filtering it again with mood history would restore the previous vowel after a
        // jump. Combine the two independent outputs, including aliases shared with a mood.
        _speechWeights.Clear();
        if (lipSync is null) return;
        lipSync.CopyTo(_speechWeights, ResolveAlias);
        foreach (var key in _speechWeights.Keys)
            pose.SetExpressionWeight(key, GetWeight(key));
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
                var seeded = MathF.Sin(_elapsed * 12.9898f) * 43758.5453f;
                var frac = float.IsFinite(seeded) ? MathF.Abs(seeded) % 1f : 0f;
                if (!float.IsFinite(frac)) frac = 0f;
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
        if (!float.IsFinite(phase)) return 0f;
        return Math.Clamp(phase < 0.45f ? phase / 0.45f : (1f - phase) / 0.55f, 0f, 1f);
    }

    private static (string Key, float Weight) EvaluateCycle(
        string[] keys,
        float clock,
        float rampSeconds,
        float holdSeconds,
        float pauseSeconds)
    {
        var slot = rampSeconds * 2f + holdSeconds + pauseSeconds;
        var total = slot * keys.Length;
        var t = clock % total;
        if (t < 0f) t += total;
        var index = Math.Clamp((int)(t / slot), 0, keys.Length - 1);
        var local = t - index * slot;
        float weight;
        if (local < rampSeconds) weight = local / rampSeconds;
        else if (local < rampSeconds + holdSeconds) weight = 1f;
        else if (local < rampSeconds * 2f + holdSeconds) weight = 1f - (local - rampSeconds - holdSeconds) / rampSeconds;
        else weight = 0f;
        return (keys[index], Math.Clamp(weight, 0f, 1f));
    }
}

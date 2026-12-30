using System.Numerics;

using FuFuVrm;
using FuFuVrm.Humanoid;
using FuFuVrm.Spec;
using FuFuVrm.SpringBone;
using FuFuVrm.Vrma;

namespace FuFuVrm.Animator;

public enum AnimatorParameterType
{
    Float,
    Int,
    Bool,
}

/// <summary>
/// Transition condition modes (Unity AnimatorConditionMode names, minus the exit-time modes).
/// Bool parameters accept <see cref="If"/> / <see cref="IfNot"/>; float and int parameters accept
/// <see cref="Greater"/> / <see cref="Less"/> / <see cref="Equal"/> / <see cref="NotEqual"/>.
/// </summary>
public enum AnimatorConditionMode
{
    If,
    IfNot,
    Greater,
    Less,
    Equal,
    NotEqual,
}

/// <summary>One condition of a transition: <c>Parameter Mode Threshold</c>.</summary>
public readonly record struct AnimatorCondition(AnimatorConditionMode Mode, string Parameter, float Threshold = 0f)
{
    public override string ToString()
        => Mode is AnimatorConditionMode.If or AnimatorConditionMode.IfNot
            ? $"{Parameter} {Mode}"
            : $"{Parameter} {Mode} {Threshold}";
}

/// <summary>One animator parameter (float / int / bool). Values are written through the state machine setters.</summary>
public sealed class AnimatorParameter
{
    internal AnimatorParameter(string name, AnimatorParameterType type, float floatValue, int intValue, bool boolValue)
    {
        Name = name;
        Type = type;
        FloatValue = floatValue;
        IntValue = intValue;
        BoolValue = boolValue;
    }

    public string Name { get; }

    public AnimatorParameterType Type { get; }

    public float FloatValue { get; internal set; }

    public int IntValue { get; internal set; }

    public bool BoolValue { get; internal set; }

    public override string ToString() => Type switch
    {
        AnimatorParameterType.Float => $"{Name} (float) = {FloatValue}",
        AnimatorParameterType.Int => $"{Name} (int) = {IntValue}",
        _ => $"{Name} (bool) = {BoolValue}",
    };
}

/// <summary>
/// A pose offset in normalized humanoid space:
/// <list type="bullet">
/// <item><see cref="Rotations"/>: per-bone normalized local rotation (identity == T-pose; the additive
///       "pose offset" relative to the T-pose, in the same space as <see cref="HumanoidPose"/>).</item>
/// <item><see cref="HipsOffset"/>: additive root-local offset on top of the avatar's T-pose hips position.</item>
/// </list>
/// </summary>
public sealed class AnimatorPose
{
    private readonly Dictionary<HumanoidBone, Quaternion> _rotations = new();

    public Vector3 HipsOffset { get; set; }

    public IReadOnlyDictionary<HumanoidBone, Quaternion> Rotations => _rotations;

    /// <summary>Sets the normalized rotation offset of one bone (normalized here; identity == T-pose).</summary>
    public AnimatorPose Set(HumanoidBone bone, Quaternion normalizedOffset)
    {
        _rotations[bone] = VrmMath.NormalizeSafe(normalizedOffset);
        return this;
    }

    public Quaternion Get(HumanoidBone bone)
        => _rotations.TryGetValue(bone, out var rotation) ? rotation : Quaternion.Identity;

    /// <summary>Blends two poses: per-bone slerp over the union of touched bones, lerp of the hips offsets.</summary>
    public static AnimatorPose Blend(AnimatorPose from, AnimatorPose to, float t)
    {
        ArgumentNullException.ThrowIfNull(from);
        ArgumentNullException.ThrowIfNull(to);
        t = Math.Clamp(t, 0f, 1f);

        var result = new AnimatorPose { HipsOffset = Vector3.Lerp(from.HipsOffset, to.HipsOffset, t) };
        foreach (var pair in from._rotations)
        {
            result._rotations[pair.Key] = VrmMath.SlerpUnclamped(pair.Value, to.Get(pair.Key), t);
        }

        foreach (var pair in to._rotations)
        {
            if (!from._rotations.ContainsKey(pair.Key))
            {
                result._rotations[pair.Key] = VrmMath.SlerpUnclamped(Quaternion.Identity, pair.Value, t);
            }
        }

        return result;
    }

    /// <summary>Evaluates the pose against an avatar: every avatar bone gets its normalized rotation
    /// (identity when untouched) and the raw hips position is <c>avatar.TPoseHipsPosition + HipsOffset</c>.</summary>
    public HumanoidPose ToHumanoidPose(HumanoidAvatar avatar)
    {
        ArgumentNullException.ThrowIfNull(avatar);
        var pose = new HumanoidPose { RawHipsPosition = avatar.TPoseHipsPosition + HipsOffset };
        foreach (var bone in avatar.Bones)
        {
            pose.SetNormalizedLocalRotation(bone, Get(bone));
        }

        return pose;
    }
}

/// <summary>A named state: a static normalized pose offset. The pose object is treated as immutable after adding.</summary>
public sealed class AnimatorState
{
    public required string Name { get; init; }

    public AnimatorPose Pose { get; init; } = new();
}

/// <summary>
/// A directed transition <c>From → To</c>: fires when every condition holds, then cross-fades from the
/// current pose to the target state's pose over <see cref="FadeDuration"/> seconds (0 = snap).
/// </summary>
public sealed class AnimatorTransition
{
    public required string From { get; init; }

    public required string To { get; init; }

    public float FadeDuration { get; init; }

    public IReadOnlyList<AnimatorCondition> Conditions { get; init; } = Array.Empty<AnimatorCondition>();

    public override string ToString()
    {
        var conditions = Conditions.Count == 0 ? "(always)" : string.Join(" && ", Conditions);
        return $"{From} -> {To} [{conditions}] fade={FadeDuration}";
    }
}

/// <summary>
/// L8 clean-room minimal locomotion state machine for a <see cref="HumanoidAvatar"/>
/// (the portable part of Unity's Animator/AnimatorController; no Unity Animator, no clips, no blend trees):
/// <list type="bullet">
/// <item>named states, each holding a static normalized pose offset (<see cref="AnimatorPose"/>);</item>
/// <item>float / int / bool parameters;</item>
/// <item>transitions with a condition list and a fade duration;</item>
/// <item><see cref="CrossFade"/> / <see cref="Play"/> and <see cref="Sample"/>.</item>
/// </list>
/// Evaluation order per <see cref="Step"/>: advance time → advance the active cross-fade (slerping the pose
/// snapshot taken when the fade started towards the current state's pose) → if no fade is running, take the
/// first transition of the current state whose conditions all hold and start its cross-fade.
/// A transition triggered by a step starts at progress 0 (the returned pose is the pre-transition pose); the
/// following steps advance it by their dt. <see cref="Sample"/> returns the evaluated pose as a
/// <see cref="HumanoidPose"/> (normalized rotations + raw hips position), ready for
/// <see cref="HumanoidAvatar.ApplyNormalizedPose"/> / a <see cref="HumanoidControlRig"/>.
/// </summary>
public sealed class VrmAnimatorStateMachine
{
    private const float FloatEqualityEpsilon = 1e-6f;

    private readonly HumanoidAvatar _avatar;
    private readonly Dictionary<string, AnimatorState> _states = new(StringComparer.Ordinal);
    private readonly Dictionary<string, AnimatorParameter> _parameters = new(StringComparer.Ordinal);
    private readonly List<AnimatorTransition> _transitions = new();

    private AnimatorState? _current;
    private AnimatorPose _blend = new();
    private AnimatorPose? _fadeFrom;
    private float _fadeDuration;
    private float _fadeElapsed;

    public VrmAnimatorStateMachine(HumanoidAvatar avatar)
    {
        ArgumentNullException.ThrowIfNull(avatar);
        _avatar = avatar;
    }

    public HumanoidAvatar Avatar => _avatar;

    public string? CurrentState => _current?.Name;

    public IReadOnlyDictionary<string, AnimatorState> States => _states;

    public IReadOnlyDictionary<string, AnimatorParameter> Parameters => _parameters;

    public IReadOnlyList<AnimatorTransition> Transitions => _transitions;

    /// <summary>True while a cross-fade (duration &gt; 0) is in progress.</summary>
    public bool IsFading => _fadeFrom is not null;

    /// <summary>0 at the start of a cross-fade, 1 once it completed (also 1 when not fading).</summary>
    public float FadeProgress => _fadeFrom is null ? 1f : Math.Clamp(_fadeElapsed / _fadeDuration, 0f, 1f);

    /// <summary>Seconds spent in the current state since the last Play / transition start.</summary>
    public float StateTime { get; private set; }

    /// <summary>The pose evaluated by the last <see cref="Step"/> (normalized offsets, not yet applied to a skeleton).</summary>
    public AnimatorPose CurrentPose => _blend;

    // ---------- authoring ----------

    public AnimatorState AddState(string name, AnimatorPose? pose = null)
    {
        ValidateName(name, nameof(name));
        if (_states.ContainsKey(name))
        {
            throw new ArgumentException($"state '{name}' already exists", nameof(name));
        }

        var state = new AnimatorState { Name = name, Pose = pose ?? new AnimatorPose() };
        _states[name] = state;
        return state;
    }

    public AnimatorParameter AddFloat(string name, float value = 0f)
        => AddParameter(new AnimatorParameter(name, AnimatorParameterType.Float, value, 0, false));

    public AnimatorParameter AddInt(string name, int value = 0)
        => AddParameter(new AnimatorParameter(name, AnimatorParameterType.Int, 0f, value, false));

    public AnimatorParameter AddBool(string name, bool value = false)
        => AddParameter(new AnimatorParameter(name, AnimatorParameterType.Bool, 0f, 0, value));

    public void SetFloat(string name, float value) => RequireParameter(name, AnimatorParameterType.Float).FloatValue = value;

    public void SetInt(string name, int value) => RequireParameter(name, AnimatorParameterType.Int).IntValue = value;

    public void SetBool(string name, bool value) => RequireParameter(name, AnimatorParameterType.Bool).BoolValue = value;

    public float GetFloat(string name) => RequireParameter(name, AnimatorParameterType.Float).FloatValue;

    public int GetInt(string name) => RequireParameter(name, AnimatorParameterType.Int).IntValue;

    public bool GetBool(string name) => RequireParameter(name, AnimatorParameterType.Bool).BoolValue;

    public AnimatorTransition AddTransition(string from, string to, float fadeDuration = 0f, params AnimatorCondition[] conditions)
    {
        if (!_states.ContainsKey(from))
        {
            throw new ArgumentException($"unknown state '{from}'", nameof(from));
        }

        if (!_states.ContainsKey(to))
        {
            throw new ArgumentException($"unknown state '{to}'", nameof(to));
        }

        if (fadeDuration < 0f || float.IsNaN(fadeDuration))
        {
            throw new ArgumentOutOfRangeException(nameof(fadeDuration), fadeDuration, "fade duration must be >= 0");
        }

        conditions ??= Array.Empty<AnimatorCondition>();
        foreach (var condition in conditions)
        {
            ValidateCondition(condition);
        }

        var transition = new AnimatorTransition
        {
            From = from,
            To = to,
            FadeDuration = fadeDuration,
            Conditions = conditions.ToArray(),
        };
        _transitions.Add(transition);
        return transition;
    }

    // ---------- playback ----------

    /// <summary>Enters a state. The first Play snaps; later calls fade from the current pose (duration 0 snaps).</summary>
    public void Play(string state, float fadeDuration = 0f)
    {
        var target = RequireState(state, nameof(state));
        if (fadeDuration < 0f || float.IsNaN(fadeDuration))
        {
            throw new ArgumentOutOfRangeException(nameof(fadeDuration), fadeDuration, "fade duration must be >= 0");
        }

        if (_current is null)
        {
            _current = target;
            _blend = target.Pose;
            _fadeFrom = null;
            _fadeDuration = 0f;
            _fadeElapsed = 0f;
            StateTime = 0f;
            return;
        }

        BeginFade(target, fadeDuration);
    }

    /// <summary>Explicit cross-fade to a state (same as <see cref="Play"/>).</summary>
    public void CrossFade(string state, float fadeDuration) => Play(state, fadeDuration);

    /// <summary>Advances by <paramref name="dt"/> seconds and returns the evaluated normalized pose.</summary>
    public AnimatorPose Step(float dt)
    {
        if (_current is null)
        {
            throw new InvalidOperationException("no active state: call Play(state) first");
        }

        if (dt < 0f || float.IsNaN(dt))
        {
            throw new ArgumentOutOfRangeException(nameof(dt), dt, "dt must be >= 0");
        }

        StateTime += dt;

        if (_fadeFrom is not null)
        {
            _fadeElapsed += dt;
            if (_fadeElapsed >= _fadeDuration)
            {
                _blend = _current.Pose;
                _fadeFrom = null;
                _fadeDuration = 0f;
                _fadeElapsed = 0f;
            }
            else
            {
                _blend = AnimatorPose.Blend(_fadeFrom, _current.Pose, _fadeElapsed / _fadeDuration);
            }
        }
        else
        {
            _blend = _current.Pose;
        }

        if (_fadeFrom is null)
        {
            foreach (var transition in _transitions)
            {
                if (!string.Equals(transition.From, _current.Name, StringComparison.Ordinal))
                {
                    continue;
                }

                var satisfied = true;
                foreach (var condition in transition.Conditions)
                {
                    if (!EvaluateCondition(condition))
                    {
                        satisfied = false;
                        break;
                    }
                }

                if (!satisfied)
                {
                    continue;
                }

                BeginFade(_states[transition.To], transition.FadeDuration);
                break;
            }
        }

        return _blend;
    }

    /// <summary>Advances by <paramref name="dt"/> and returns the pose as a <see cref="HumanoidPose"/>.</summary>
    public HumanoidPose Sample(float dt) => Step(dt).ToHumanoidPose(_avatar);

    // ---------- internals ----------

    private void BeginFade(AnimatorState next, float duration)
    {
        _current = next;
        StateTime = 0f;
        _fadeElapsed = 0f;

        if (duration <= 0f)
        {
            _blend = next.Pose;
            _fadeFrom = null;
            _fadeDuration = 0f;
            return;
        }

        _fadeFrom = _blend;
        _fadeDuration = duration;
    }

    private bool EvaluateCondition(in AnimatorCondition condition)
    {
        var parameter = _parameters[condition.Parameter];
        return parameter.Type switch
        {
            AnimatorParameterType.Bool => condition.Mode switch
            {
                AnimatorConditionMode.If => parameter.BoolValue,
                AnimatorConditionMode.IfNot => !parameter.BoolValue,
                _ => throw new InvalidOperationException($"mode {condition.Mode} is not valid for bool parameter '{parameter.Name}'"),
            },
            AnimatorParameterType.Int => condition.Mode switch
            {
                AnimatorConditionMode.Greater => parameter.IntValue > condition.Threshold,
                AnimatorConditionMode.Less => parameter.IntValue < condition.Threshold,
                AnimatorConditionMode.Equal => parameter.IntValue == condition.Threshold,
                AnimatorConditionMode.NotEqual => parameter.IntValue != condition.Threshold,
                _ => throw new InvalidOperationException($"mode {condition.Mode} is not valid for int parameter '{parameter.Name}'"),
            },
            _ => condition.Mode switch
            {
                AnimatorConditionMode.Greater => parameter.FloatValue > condition.Threshold,
                AnimatorConditionMode.Less => parameter.FloatValue < condition.Threshold,
                AnimatorConditionMode.Equal => MathF.Abs(parameter.FloatValue - condition.Threshold) <= FloatEqualityEpsilon,
                AnimatorConditionMode.NotEqual => MathF.Abs(parameter.FloatValue - condition.Threshold) > FloatEqualityEpsilon,
                _ => throw new InvalidOperationException($"mode {condition.Mode} is not valid for float parameter '{parameter.Name}'"),
            },
        };
    }

    private void ValidateCondition(in AnimatorCondition condition)
    {
        if (string.IsNullOrWhiteSpace(condition.Parameter) || !_parameters.TryGetValue(condition.Parameter, out var parameter))
        {
            throw new ArgumentException($"unknown parameter '{condition.Parameter}'", nameof(condition));
        }

        var valid = parameter.Type switch
        {
            AnimatorParameterType.Bool => condition.Mode is AnimatorConditionMode.If or AnimatorConditionMode.IfNot,
            AnimatorParameterType.Float => condition.Mode is AnimatorConditionMode.Greater or AnimatorConditionMode.Less
                or AnimatorConditionMode.Equal or AnimatorConditionMode.NotEqual,
            AnimatorParameterType.Int => condition.Mode is AnimatorConditionMode.Greater or AnimatorConditionMode.Less
                or AnimatorConditionMode.Equal or AnimatorConditionMode.NotEqual,
            _ => false,
        };
        if (!valid)
        {
            throw new InvalidOperationException(
                $"condition mode {condition.Mode} is not valid for {parameter.Type} parameter '{parameter.Name}'");
        }
    }

    private AnimatorParameter AddParameter(AnimatorParameter parameter)
    {
        ValidateName(parameter.Name, nameof(parameter));
        if (_parameters.ContainsKey(parameter.Name))
        {
            throw new ArgumentException($"parameter '{parameter.Name}' already exists", nameof(parameter));
        }

        _parameters[parameter.Name] = parameter;
        return parameter;
    }

    private AnimatorParameter RequireParameter(string name, AnimatorParameterType expectedType)
    {
        if (!_parameters.TryGetValue(name, out var parameter))
        {
            throw new ArgumentException($"unknown parameter '{name}'", nameof(name));
        }

        if (parameter.Type != expectedType)
        {
            throw new InvalidOperationException($"parameter '{name}' is {parameter.Type}, not {expectedType}");
        }

        return parameter;
    }

    private AnimatorState RequireState(string name, string parameterName)
        => _states.TryGetValue(name, out var state)
            ? state
            : throw new ArgumentException($"unknown state '{name}'", parameterName);

    private static void ValidateName(string name, string parameterName)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("name must not be empty", parameterName);
        }
    }
}

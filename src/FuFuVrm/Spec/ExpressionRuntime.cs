using System.Numerics;

using FuFuVrm;
using FuFuVrm.SpringBone;

namespace FuFuVrm.Spec;

public sealed class ExpressionValidationResult
{
    public required Dictionary<string, float> ActualWeights { get; init; }
    public LookAtEyeDirection ActualEyeDirection { get; init; }
    public float BlinkOverrideRate { get; init; }
    public float LookAtOverrideRate { get; init; }
    public float MouthOverrideRate { get; init; }
}

/// <summary>
/// VRM 1.0 expression validation (override rules) and binding accumulation formulas.
/// Mirrors DefaultExpressionValidator + ExpressionMerger / *BindingMerger behaviour.
/// </summary>
public static class ExpressionRuntime
{
    public static float OverrideRate(VrmExpressionOverride type, float weight) => type switch
    {
        VrmExpressionOverride.Block => weight > 0f ? 1f : 0f,
        VrmExpressionOverride.Blend => weight,
        _ => 0f,
    };

    public static ExpressionValidationResult Validate(
        VrmDoc doc,
        IReadOnlyDictionary<string, float> inputWeights,
        LookAtEyeDirection inputEyeDirection)
    {
        ArgumentNullException.ThrowIfNull(doc);
        ArgumentNullException.ThrowIfNull(inputWeights);

        var actual = new Dictionary<string, float>(StringComparer.Ordinal);
        float blinkRate = 0f, lookAtRate = 0f, mouthRate = 0f;

        foreach (var (key, expression) in doc.Expressions)
        {
            var input = inputWeights.TryGetValue(key, out var w) ? w : 0f;
            var weight = expression.IsBinary ? MathF.Round(input) : input;
            actual[key] = weight;

            if (!VrmExpressionPresets.IsBlink(expression.Preset))
            {
                blinkRate += OverrideRate(expression.OverrideBlink, weight);
            }

            if (!VrmExpressionPresets.IsLookAt(expression.Preset))
            {
                lookAtRate += OverrideRate(expression.OverrideLookAt, weight);
            }

            if (!VrmExpressionPresets.IsMouth(expression.Preset))
            {
                mouthRate += OverrideRate(expression.OverrideMouth, weight);
            }
        }

        blinkRate = Math.Clamp(blinkRate, 0f, 1f);
        lookAtRate = Math.Clamp(lookAtRate, 0f, 1f);
        mouthRate = Math.Clamp(mouthRate, 0f, 1f);
        var blinkFactor = 1f - blinkRate;
        var lookAtFactor = 1f - lookAtRate;
        var mouthFactor = 1f - mouthRate;

        foreach (var (key, expression) in doc.Expressions)
        {
            float factor;
            if (VrmExpressionPresets.IsBlink(expression.Preset))
            {
                factor = blinkFactor;
            }
            else if (VrmExpressionPresets.IsLookAt(expression.Preset))
            {
                factor = lookAtFactor;
            }
            else if (VrmExpressionPresets.IsMouth(expression.Preset))
            {
                factor = mouthFactor;
            }
            else
            {
                continue;
            }

            if (expression.IsBinary)
            {
                if (factor < 1f)
                {
                    actual[key] = 0f;
                }
            }
            else
            {
                actual[key] *= factor;
            }
        }

        return new ExpressionValidationResult
        {
            ActualWeights = actual,
            ActualEyeDirection = LookAtEyeDirection.Multiply(inputEyeDirection, lookAtFactor),
            BlinkOverrideRate = blinkRate,
            LookAtOverrideRate = lookAtRate,
            MouthOverrideRate = mouthRate,
        };
    }

    /// <summary>Morph target accumulated weight: binding weight × 100 × expression weight.</summary>
    public static float MorphTargetWeight(VrmMorphTargetBind bind, float expressionWeight) =>
        bind.Weight * 100f * expressionWeight;

    /// <summary>Material color target: base + (target − base) × Σ(weights of matching bindings).</summary>
    public static Vector4 MaterialColor(Vector4 baseValue, Vector4 targetValue, float accumulatedWeight) =>
        baseValue + (targetValue - baseValue) * accumulatedWeight;

    /// <summary>Material UV (scale.xy, offset.zw) target: base + (target − base) × Σ(weights).</summary>
    public static Vector4 TextureTransform(Vector4 baseValue, Vector4 targetValue, float accumulatedWeight) =>
        baseValue + (targetValue - baseValue) * accumulatedWeight;

    /// <summary>
    /// Node transform binding: local position = init + offset × weight;
    /// local rotation = Slerp(init, init × offsetRotation, weight);
    /// scale = Lerp(init, targetScale, weight) only when targetScale is non-zero.
    /// </summary>
    public static TransformState ApplyNodeTransform(
        TransformState initial,
        Vector3 offsetTranslation,
        Quaternion offsetRotation,
        Vector3 targetScale,
        float weight)
    {
        var localPosition = initial.LocalPosition + offsetTranslation * weight;
        var localRotation = VrmMath.SlerpUnclamped(initial.LocalRotation, initial.LocalRotation * offsetRotation, Math.Clamp(weight, 0f, 1f));
        var localScale = targetScale != Vector3.Zero
            ? Vector3.Lerp(initial.LocalScale, targetScale, Math.Clamp(weight, 0f, 1f))
            : initial.LocalScale;
        return initial with { LocalPosition = localPosition, LocalRotation = localRotation, LocalScale = localScale };
    }
}

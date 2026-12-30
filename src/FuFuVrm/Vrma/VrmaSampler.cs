using System.Numerics;

using FuFuVrm;
using FuFuVrm.Spec;
using FuFuVrm.Humanoid;
using FuFuVrm.SpringBone;

namespace FuFuVrm.Vrma;

/// <summary>
/// One glTF animation sampler resolved to float arrays.
/// <para>
/// Output layout (glTF 2.0 §Animations): LINEAR / STEP store <c>KeyCount × Components</c> values;
/// CUBICSPLINE stores <c>KeyCount × 3 × Components</c> in (in-tangent, value, out-tangent) order per key.
/// </para>
/// </summary>
public sealed class VrmaSampler
{
    private readonly float[] _times;
    private readonly float[] _values;

    public VrmaSampler(VrmaInterpolation interpolation, float[] times, float[] values, int components)
    {
        ArgumentNullException.ThrowIfNull(times);
        ArgumentNullException.ThrowIfNull(values);
        if (components is < 1 or > 4)
        {
            throw new ArgumentOutOfRangeException(nameof(components), components, "Components must be 1..4.");
        }

        for (var i = 1; i < times.Length; i++)
        {
            if (!(times[i] > times[i - 1]))
            {
                throw new InvalidDataException($"Animation sampler input times must increase strictly (index {i}).");
            }
        }

        var expected = times.Length * components * (interpolation == VrmaInterpolation.CubicSpline ? 3 : 1);
        if (values.Length != expected)
        {
            throw new InvalidDataException(
                $"Animation sampler output has {values.Length} floats, expected {expected} " +
                $"for {times.Length} keyframes × {components} components ({interpolation}).");
        }

        Interpolation = interpolation;
        _times = times;
        _values = values;
        Components = components;
    }

    public VrmaInterpolation Interpolation { get; }

    /// <summary>Floats per keyframe value (3 for translation/scale, 4 for rotation, 1 for scalars).</summary>
    public int Components { get; }

    public int KeyCount => _times.Length;

    /// <summary>Seconds: the last keyframe time (0 when the sampler has no keys).</summary>
    public double Duration => _times.Length == 0 ? 0.0 : _times[^1];

    public ReadOnlySpan<float> Times => _times;

    /// <summary>Component-wise sample (no slerp / no normalisation): use it for scalar channels such as expression weights.</summary>
    public float SampleComponent(double time, int component)
    {
        if (component < 0 || component >= Components)
        {
            throw new ArgumentOutOfRangeException(nameof(component));
        }

        Span<float> buffer = stackalloc float[4];
        Sample(time, buffer);
        return buffer[component];
    }

    public Vector3 SampleVector3(double time)
    {
        if (Components < 3)
        {
            throw new InvalidOperationException($"This sampler has {Components} component(s); a vector3 sample needs at least 3.");
        }

        Span<float> buffer = stackalloc float[4];
        Sample(time, buffer);
        return new Vector3(buffer[0], buffer[1], buffer[2]);
    }

    public Vector4 SampleVector4(double time)
    {
        if (Components < 4)
        {
            throw new InvalidOperationException($"This sampler has {Components} component(s); a vector4 sample needs at least 4.");
        }

        Span<float> buffer = stackalloc float[4];
        Sample(time, buffer);
        return new Vector4(buffer[0], buffer[1], buffer[2], buffer[3]);
    }

    /// <summary>
    /// Rotation sample: LINEAR is slerp over the shortest arc, CUBICSPLINE is component-wise Hermite
    /// followed by a normalisation (both required by the glTF specification), STEP holds the key.
    /// </summary>
    public Quaternion SampleRotation(double time)
    {
        if (Components != 4)
        {
            throw new InvalidOperationException($"Rotation sampling needs 4 components, this sampler has {Components}.");
        }

        if (_times.Length == 0)
        {
            return Quaternion.Identity;
        }

        if (time <= _times[0] || _times.Length == 1)
        {
            return ReadQuaternion(0);
        }

        if (time >= _times[^1])
        {
            return ReadQuaternion(_times.Length - 1);
        }

        var low = FindSegmentStart(time);
        var high = low + 1;
        if (Interpolation == VrmaInterpolation.Step)
        {
            return ReadQuaternion(low);
        }

        var u = ComputeU(time, low, high);
        if (Interpolation == VrmaInterpolation.Linear)
        {
            return VrmMath.SlerpUnclamped(ReadQuaternion(low), ReadQuaternion(high), u);
        }

        Span<float> buffer = stackalloc float[4];
        InterpolateCubic(low, high, u, buffer);
        return VrmMath.NormalizeSafe(new Quaternion(buffer[0], buffer[1], buffer[2], buffer[3]));
    }

    /// <summary>
    /// Samples the sampler at <paramref name="time"/> (clamped to the keyframe range) into
    /// <paramref name="destination"/> (component-wise; rotations need <see cref="SampleRotation"/> for slerp).
    /// </summary>
    public void Sample(double time, Span<float> destination)
    {
        if (destination.Length < Components)
        {
            throw new ArgumentException("Destination is smaller than the sampler component count.", nameof(destination));
        }

        if (_times.Length == 0)
        {
            destination[..Components].Clear();
            return;
        }

        if (time <= _times[0] || _times.Length == 1)
        {
            CopyValue(0, destination);
            return;
        }

        if (time >= _times[^1])
        {
            CopyValue(_times.Length - 1, destination);
            return;
        }

        var low = FindSegmentStart(time);
        var high = low + 1;
        switch (Interpolation)
        {
            case VrmaInterpolation.Step:
                CopyValue(low, destination);
                break;
            case VrmaInterpolation.Linear:
                InterpolateLinear(low, high, ComputeU(time, low, high), destination);
                break;
            default:
                InterpolateCubic(low, high, ComputeU(time, low, high), destination);
                break;
        }
    }

    /// <summary>Largest keyframe index whose time is &lt;= <paramref name="time"/> (times strictly increase).</summary>
    private int FindSegmentStart(double time)
    {
        var low = 0;
        var high = _times.Length - 1;
        while (high - low > 1)
        {
            var mid = (low + high) >> 1;
            if (_times[mid] <= time)
            {
                low = mid;
            }
            else
            {
                high = mid;
            }
        }

        return low;
    }

    private float ComputeU(double time, int low, int high)
    {
        var dt = (double)_times[high] - _times[low];
        return dt > 0.0 ? (float)((time - _times[low]) / dt) : 0f;
    }

    /// <summary>Flat offset of the value of key <paramref name="key"/> (skips the in-tangent for CUBICSPLINE).</summary>
    private int ValueOffset(int key) =>
        Interpolation == VrmaInterpolation.CubicSpline ? key * Components * 3 + Components : key * Components;

    private void CopyValue(int key, Span<float> destination)
    {
        var offset = ValueOffset(key);
        for (var c = 0; c < Components; c++)
        {
            destination[c] = _values[offset + c];
        }
    }

    private Quaternion ReadQuaternion(int key)
    {
        var offset = ValueOffset(key);
        return VrmMath.NormalizeSafe(new Quaternion(_values[offset], _values[offset + 1], _values[offset + 2], _values[offset + 3]));
    }

    private void InterpolateLinear(int low, int high, float u, Span<float> destination)
    {
        var o0 = ValueOffset(low);
        var o1 = ValueOffset(high);
        for (var c = 0; c < Components; c++)
        {
            var a = _values[o0 + c];
            destination[c] = a + (_values[o1 + c] - a) * u;
        }
    }

    private void InterpolateCubic(int low, int high, float u, Span<float> destination)
    {
        var dt = _times[high] - _times[low];
        var u2 = u * u;
        var u3 = u2 * u;
        var h00 = 2f * u3 - 3f * u2 + 1f;
        var h10 = u3 - 2f * u2 + u;
        var h01 = -2f * u3 + 3f * u2;
        var h11 = u3 - u2;
        var o0 = ValueOffset(low);
        var o1 = ValueOffset(high);
        for (var c = 0; c < Components; c++)
        {
            var p0 = _values[o0 + c];
            var m0 = _values[o0 + Components + c]; // out-tangent of the left key
            var p1 = _values[o1 + c];
            var m1 = _values[o1 - Components + c]; // in-tangent of the right key
            destination[c] = h00 * p0 + h10 * dt * m0 + h01 * p1 + h11 * dt * m1;
        }
    }
}

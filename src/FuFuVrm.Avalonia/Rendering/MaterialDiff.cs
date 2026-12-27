using System.Globalization;
using System.Numerics;

namespace FuFuVrm.Avalonia;

/// <summary>One material field that differs between two snapshots (values formatted invariantly).</summary>
public readonly record struct MaterialFieldDelta(string Field, string Before, string After);

/// <summary>
/// Structured material diff used for A1/A2 acceptance: compare materials before/after a translation
/// step (e.g. VRM 0.x overrides or MToon conversion) and print exactly which field changed.
/// </summary>
public static class MaterialDiff
{
    public const float DefaultTolerance = 1e-6f;

    public static IReadOnlyList<MaterialFieldDelta> Compare(
        VrmMaterial before,
        VrmMaterial after,
        float tolerance = DefaultTolerance)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);

        var deltas = new List<MaterialFieldDelta>();
        if (!string.Equals(before.Name, after.Name, StringComparison.Ordinal))
            deltas.Add(new MaterialFieldDelta("Name", before.Name, after.Name));
        AddVector4(deltas, "BaseColorFactor", before.BaseColorFactor, after.BaseColorFactor, tolerance);
        AddVector3(deltas, "ShadeColorFactor", before.ShadeColorFactor, after.ShadeColorFactor, tolerance);
        AddVector3(deltas, "EmissiveFactor", before.EmissiveFactor, after.EmissiveFactor, tolerance);
        AddVector3(deltas, "RimColorFactor", before.RimColorFactor, after.RimColorFactor, tolerance);
        AddFloat(deltas, "RimPower", before.RimPower, after.RimPower, tolerance);
        AddFloat(deltas, "OutlineWidth", before.OutlineWidth, after.OutlineWidth, tolerance);
        AddVector3(deltas, "OutlineColor", before.OutlineColor, after.OutlineColor, tolerance);
        AddInt(deltas, "BaseColorTextureIndex", before.BaseColorTextureIndex, after.BaseColorTextureIndex);
        AddInt(deltas, "ShadeTextureIndex", before.ShadeTextureIndex, after.ShadeTextureIndex);
        if (before.AlphaMode != after.AlphaMode)
            deltas.Add(new MaterialFieldDelta("AlphaMode", before.AlphaMode.ToString(), after.AlphaMode.ToString()));
        AddFloat(deltas, "AlphaCutoff", before.AlphaCutoff, after.AlphaCutoff, tolerance);
        AddBool(deltas, "TransparentWithZWrite", before.TransparentWithZWrite, after.TransparentWithZWrite);
        AddInt(deltas, "RenderQueue", before.RenderQueue, after.RenderQueue);
        AddBool(deltas, "DoubleSided", before.DoubleSided, after.DoubleSided);
        AddBool(deltas, "IsUnlit", before.IsUnlit, after.IsUnlit);
        return deltas;
    }

    public static IReadOnlyList<string> CompareDocuments(
        VrmDocument before,
        VrmDocument after,
        float tolerance = DefaultTolerance)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);

        var lines = new List<string>();
        var shared = Math.Min(before.Materials.Count, after.Materials.Count);
        for (var i = 0; i < shared; i++)
        {
            var a = before.Materials[i];
            var b = after.Materials[i];
            foreach (var delta in Compare(a, b, tolerance))
            {
                lines.Add(string.Create(CultureInfo.InvariantCulture,
                    $"materials[{i}] {a.Name}->{b.Name}: {delta.Field}: {delta.Before} -> {delta.After}"));
            }
        }
        if (before.Materials.Count != after.Materials.Count)
        {
            lines.Add(string.Create(CultureInfo.InvariantCulture,
                $"materials.count: {before.Materials.Count} -> {after.Materials.Count}"));
        }
        return lines;
    }

    private static string Format(float value) => value.ToString("G9", CultureInfo.InvariantCulture);

    private static string Format(Vector3 value) =>
        string.Create(CultureInfo.InvariantCulture, $"({Format(value.X)}, {Format(value.Y)}, {Format(value.Z)})");

    private static string Format(Vector4 value) =>
        string.Create(CultureInfo.InvariantCulture, $"({Format(value.X)}, {Format(value.Y)}, {Format(value.Z)}, {Format(value.W)})");

    private static bool Differs(float a, float b, float tolerance) =>
        float.IsNaN(a) || float.IsNaN(b) ? !(float.IsNaN(a) && float.IsNaN(b)) : MathF.Abs(a - b) > tolerance;

    private static void AddFloat(List<MaterialFieldDelta> deltas, string field, float before, float after, float tolerance)
    {
        if (Differs(before, after, tolerance))
            deltas.Add(new MaterialFieldDelta(field, Format(before), Format(after)));
    }

    private static void AddInt(List<MaterialFieldDelta> deltas, string field, int before, int after)
    {
        if (before != after)
            deltas.Add(new MaterialFieldDelta(field, before.ToString(CultureInfo.InvariantCulture), after.ToString(CultureInfo.InvariantCulture)));
    }

    private static void AddBool(List<MaterialFieldDelta> deltas, string field, bool before, bool after)
    {
        if (before != after)
            deltas.Add(new MaterialFieldDelta(field, before.ToString(), after.ToString()));
    }

    private static void AddVector3(List<MaterialFieldDelta> deltas, string field, Vector3 before, Vector3 after, float tolerance)
    {
        if (Differs(before.X, after.X, tolerance) || Differs(before.Y, after.Y, tolerance) || Differs(before.Z, after.Z, tolerance))
            deltas.Add(new MaterialFieldDelta(field, Format(before), Format(after)));
    }

    private static void AddVector4(List<MaterialFieldDelta> deltas, string field, Vector4 before, Vector4 after, float tolerance)
    {
        if (Differs(before.X, after.X, tolerance) || Differs(before.Y, after.Y, tolerance) ||
            Differs(before.Z, after.Z, tolerance) || Differs(before.W, after.W, tolerance))
            deltas.Add(new MaterialFieldDelta(field, Format(before), Format(after)));
    }
}

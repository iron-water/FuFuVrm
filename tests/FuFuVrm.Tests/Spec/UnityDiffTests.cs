using System.Numerics;
using System.Text.Json;

using FuFuVrm;
using FuFuVrm.Animator;
using FuFuVrm.Cli;
using FuFuVrm.Export;
using FuFuVrm.FirstPerson;
using FuFuVrm.Humanoid;
using FuFuVrm.MeshData;
using FuFuVrm.MToon;
using FuFuVrm.Spec;
using FuFuVrm.SpringBone;
using FuFuVrm.Textures;
using FuFuVrm.Vrma;
using VrmExpression = FuFuVrm.Spec.VrmExpression;

namespace FuFuVrm.Tests.Spec;

/// <summary>
/// Differential tests against the Unity golden dump (unityprobe/unityprobe-out.json) produced by
/// running the *original* compiled UniVRM runtime inside Unity 6000.6.8f1 (see unityprobe/UnityProbe.cs).
/// </summary>
internal static class UnityDiffTests
{
    private const float Tol = 1e-4f;

    public static void RunAll(Action<string, Action> run)
    {
        run("UD-01 humanoid spec table == Unity golden (55 rows)", Test_HumanoidSpec);
        run("UD-02 angle-limit helpers == Unity golden", Test_AngleLimit);
        run("UD-03 lookAt math == Unity golden", Test_LookAt);
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new Exception(message);
        }
    }

    private static void Near(float actual, float expected, string what, float eps = Tol) =>
        Check(MathF.Abs(actual - expected) <= eps, $"{what}: expected {expected}, got {actual}");

    private static void NearVec(Vector3 a, Vector3 b, string what, float eps = Tol) =>
        Check(Vector3.Distance(a, b) <= eps, $"{what}: expected {b}, got {a}");

    private static void NearQuat(Quaternion a, Quaternion b, string what, float eps = Tol)
    {
        var dot = MathF.Abs(Quaternion.Dot(Quaternion.Normalize(a), Quaternion.Normalize(b)));
        Check(1f - dot <= eps, $"{what}: expected {b}, got {a}");
    }

    private static string FindGolden()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var direct = Path.Combine(dir.FullName, "unityprobe", "unityprobe-out.json");
            if (File.Exists(direct))
            {
                return direct;
            }

            var tools = Path.Combine(dir.FullName, "tools", "unityprobe", "unityprobe-out.json");
            if (File.Exists(tools))
            {
                return tools;
            }

            var nested = Path.Combine(dir.FullName, "cleanroom", "unityprobe", "unityprobe-out.json");
            if (File.Exists(nested))
            {
                return nested;
            }

            dir = dir.Parent;
        }

        throw new FileNotFoundException("unityprobe-out.json not found; run unityprobe first.");
    }

    private static Vector3 Vec3(JsonElement a) =>
        new(a[0].GetSingle(), a[1].GetSingle(), a[2].GetSingle());

    private static Quaternion Quat(JsonElement a) =>
        new(a[0].GetSingle(), a[1].GetSingle(), a[2].GetSingle(), a[3].GetSingle());

    // ---------- UD-01 ----------

    private static void Test_HumanoidSpec()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(FindGolden()));
        var rows = doc.RootElement.GetProperty("humanoidSpec").EnumerateArray().ToArray();

        var our = HumanoidBoneSpecification.Definitions;
        Check(rows.Length == our.Count, $"row count: golden {rows.Length}, ours {our.Count}");
        Check(rows.Length == 55, "expected 55 humanoid bones");

        for (var i = 0; i < rows.Length; i++)
        {
            var r = rows[i];
            var d = our[i];
            Check(r.GetProperty("bone").GetString() == d.Bone.ToString(), $"bone[{i}] name: {r.GetProperty("bone")} vs {d.Bone}");
            Check(r.GetProperty("required").GetBoolean() == d.IsRequired, $"required[{i}] {d.Bone}");

            var parentEl = r.GetProperty("parent");
            var goldenParent = parentEl.ValueKind == JsonValueKind.Null ? null : parentEl.GetString();
            var ourParent = d.ParentBone?.ToString();
            Check(goldenParent == ourParent, $"parent[{i}] {d.Bone}: {goldenParent} vs {ourParent}");

            var needsEl = r.GetProperty("needsParent");
            bool? goldenNeeds = needsEl.ValueKind == JsonValueKind.Null ? null : needsEl.GetBoolean();
            Check(goldenNeeds == d.NeedsParentBone, $"needsParent[{i}] {d.Bone}: {goldenNeeds} vs {d.NeedsParentBone}");

            Check(r.GetProperty("unity").GetInt32() == (int)d.UnityBone, $"unity[{i}] {d.Bone}");
        }
    }

    // ---------- UD-02 ----------

    private static void Test_AngleLimit()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(FindGolden()));
        var angle = doc.RootElement.GetProperty("angleLimit");

        var axes = new[]
        {
            new Vector3(0, 1, 0), new Vector3(1, 0, 0), new Vector3(-1, 0, 0),
            new Vector3(0, 0, 1), new Vector3(0, -1, 0), new Vector3(0.3f, 0.8f, 0.4f),
        };
        var goldenAxis = angle.GetProperty("axisRotation").EnumerateArray().ToArray();
        for (var i = 0; i < axes.Length; i++)
        {
            NearQuat(VrmMath.GetAxisRotation(axes[i]), Quat(goldenAxis[i]), $"axisRotation[{i}]", 1e-5f);
        }

        var coneInputs = new[]
        {
            (Vector3.Normalize(new Vector3(0, 0, 1)), 0.5f),
            (Vector3.Normalize(new Vector3(0.5f, 0.5f, 0.70710678f)), 0.4f),
            (Vector3.Normalize(new Vector3(0, 1, 0)), 0.5f),
            (Vector3.Normalize(new Vector3(0, -1, 0)), 0.5f),
            (Vector3.Normalize(new Vector3(0.2f, 0.9f, 0.1f)), 1.2f),
        };
        var goldenCone = angle.GetProperty("cone").EnumerateArray().ToArray();
        for (var i = 0; i < coneInputs.Length; i++)
        {
            var actual = AngleLimitMath.ClampCone(coneInputs[i].Item1, coneInputs[i].Item2);
            NearVec(actual, Vec3(goldenCone[i]), $"cone[{i}]", 1e-5f);
        }

        var hingeInputs = new[]
        {
            (Vector3.Normalize(new Vector3(0.6f, 0.3f, 0.2f)), 0.4f),
            (Vector3.Normalize(new Vector3(0.3f, 0.1f, -0.9f)), 0.7f),
            (Vector3.Normalize(new Vector3(1, 0, 0)), 0.4f),
            (Vector3.Normalize(new Vector3(0, 0.2f, 0.3f)), 0.3f),
        };
        var goldenHinge = angle.GetProperty("hinge").EnumerateArray().ToArray();
        for (var i = 0; i < hingeInputs.Length; i++)
        {
            var actual = AngleLimitMath.ClampHinge(hingeInputs[i].Item1, hingeInputs[i].Item2);
            NearVec(actual, Vec3(goldenHinge[i]), $"hinge[{i}]", 1e-5f);
        }

        var sphInputs = new[]
        {
            (Vector3.Normalize(new Vector3(0.9f, 0.4f, 0.2f)), 0.3f, 0.1f),
            (Vector3.Normalize(new Vector3(-0.6f, 0.5f, -0.5f)), 0.5f, 0.3f),
            (Vector3.Normalize(new Vector3(0, 1, 0)), 0.4f, 0.2f),
            (Vector3.Normalize(new Vector3(0, -1, 0)), 0.4f, 0.2f),
        };
        var goldenSph = angle.GetProperty("spherical").EnumerateArray().ToArray();
        for (var i = 0; i < sphInputs.Length; i++)
        {
            var actual = AngleLimitMath.ClampSpherical(sphInputs[i].Item1, sphInputs[i].Item2, sphInputs[i].Item3);
            NearVec(actual, Vec3(goldenSph[i]), $"spherical[{i}]", 1e-5f);
        }
    }

    // ---------- UD-03 ----------

    private static void Test_LookAt()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(FindGolden()));
        var lookAt = doc.RootElement.GetProperty("lookAt");

        // CurveMapper.Map: golden built with new CurveMapper(90, 10)
        var sources = new[] { 0f, 45f, 90f, 135f, 180f, -45f };
        var goldenCurve = lookAt.GetProperty("curveMapper").EnumerateArray().Select(e => e.GetSingle()).ToArray();
        var mapper = new VrmLookAtRangeMap(90f, 10f);
        for (var i = 0; i < sources.Length; i++)
        {
            Near(mapper.Map(sources[i]), goldenCurve[i], $"curveMapper[{i}]", 1e-4f);
        }

        // CalcYawPitch
        var targets = new[]
        {
            new Vector3(1, 0, 1), new Vector3(0, 1, 1), new Vector3(1, 1, 1),
            new Vector3(-1, 0, 1), new Vector3(0, 0, 1), new Vector3(0, 0, -1),
        };
        var goldenYawPitch = lookAt.GetProperty("calcYawPitch").EnumerateArray().ToArray();
        for (var i = 0; i < targets.Length; i++)
        {
            var yawPitch = LookAtMath.CalcYawPitch(targets[i]);
            Near(yawPitch.Yaw, goldenYawPitch[i][0].GetSingle(), $"yaw[{i}]", 1e-4f);
            Near(yawPitch.Pitch, goldenYawPitch[i][1].GetSingle(), $"pitch[{i}]", 1e-4f);
        }

        // LookAtEyeDirectionApplicableToExpression weights (all four curve mappers were (90, 1) in the probe)
        var ourLookAt = new VrmLookAt
        {
            Type = VrmLookAtType.Expression,
            HorizontalOuter = new VrmLookAtRangeMap(90f, 1f),
            VerticalDown = new VrmLookAtRangeMap(90f, 1f),
            VerticalUp = new VrmLookAtRangeMap(90f, 1f),
        };
        var goldenWeights = lookAt.GetProperty("expressionWeights").EnumerateArray().ToArray();
        foreach (var g in goldenWeights)
        {
            var dir = new LookAtEyeDirection(g.GetProperty("yaw").GetSingle(), g.GetProperty("pitch").GetSingle());
            var w = LookAtMath.ToExpressionWeights(dir, ourLookAt);
            Near(w["lookRight"], g.GetProperty("lookRight").GetSingle(), $"lookRight yaw={dir.Yaw}", 1e-5f);
            Near(w["lookLeft"], g.GetProperty("lookLeft").GetSingle(), $"lookLeft yaw={dir.Yaw}", 1e-5f);
            Near(w["lookUp"], g.GetProperty("lookUp").GetSingle(), $"lookUp pitch={dir.Pitch}", 1e-5f);
            Near(w["lookDown"], g.GetProperty("lookDown").GetSingle(), $"lookDown pitch={dir.Pitch}", 1e-5f);
        }
    }
}

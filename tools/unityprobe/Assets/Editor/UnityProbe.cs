using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using UnityEngine;
using Unity.Mathematics;
using UniGLTF.SpringBoneJobs;
using UniVRM10;

/// <summary>
/// UnityProbe: run the original (compiled) UniVRM runtime inside Unity and dump golden values.
/// Launch: Unity.exe -batchmode -quit -projectPath &lt;this&gt; -executeMethod UnityProbe.Run
/// Output: $UNITYPROBE_OUT (env var) or ./unityprobe-out.json
/// </summary>
public static class UnityProbe
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private static StringBuilder _sb;

    public static void Run()
    {
        var outPath = Environment.GetEnvironmentVariable("UNITYPROBE_OUT");
        if (string.IsNullOrEmpty(outPath))
        {
            outPath = Path.Combine(Directory.GetCurrentDirectory(), "unityprobe-out.json");
        }

        try
        {
            _sb = new StringBuilder();
            _sb.Append("{\n");
            _sb.Append("\"_probe\": \"unityprobe-v1\",\n");
            _sb.Append("\"_unity\": \"6000.6.8f1\",\n");
            AppendHumanoidSpec();
            _sb.Append(",\n");
            AppendAngleLimits();
            _sb.Append(",\n");
            AppendLookAt();
            _sb.Append("\n}\n");
            File.WriteAllText(outPath, _sb.ToString());
            Debug.Log("[UnityProbe] OK -> " + outPath);
        }
        catch (Exception ex)
        {
            File.WriteAllText(outPath + ".error.txt", ex.ToString());
            Debug.LogError("[UnityProbe] FAILED: " + ex);
            throw;
        }
    }

    private static string F(float v) => v.ToString("R", Inv);

    private static void AppendHumanoidSpec()
    {
        _sb.Append("\"humanoidSpec\": [");
        var first = true;
        foreach (Vrm10HumanoidBones bone in Enum.GetValues(typeof(Vrm10HumanoidBones)))
        {
            var d = Vrm10HumanoidBoneSpecification.GetDefine(bone);
            if (!first)
            {
                _sb.Append(',');
            }

            first = false;
            _sb.Append("{\"bone\":\"").Append(d.Bone).Append("\",\"required\":").Append(d.IsRequired ? "true" : "false");
            _sb.Append(",\"parent\":").Append(d.ParentBone.HasValue ? "\"" + d.ParentBone.Value + "\"" : "null");
            _sb.Append(",\"needsParent\":").Append(d.NeedsParentBone.HasValue ? (d.NeedsParentBone.Value ? "true" : "false") : "null");
            _sb.Append(",\"unity\":").Append(((int)d.UnityBone).ToString(Inv));
            _sb.Append('}');
        }

        _sb.Append(']');
    }

    private static float3 F3(float x, float y, float z) => new float3(x, y, z);

    private static float3 Norm(float x, float y, float z)
    {
        var v = new float3(x, y, z);
        return math.normalize(v);
    }

    private static void AppendF3(float3 v)
    {
        _sb.Append('[').Append(F(v.x)).Append(',').Append(F(v.y)).Append(',').Append(F(v.z)).Append(']');
    }

    private static void AppendQuat(quaternion q)
    {
        _sb.Append('[').Append(F(q.value.x)).Append(',').Append(F(q.value.y)).Append(',')
            .Append(F(q.value.z)).Append(',').Append(F(q.value.w)).Append(']');
    }

    private static void AppendAngleLimits()
    {
        _sb.Append("\"angleLimit\": {\n");

        _sb.Append("  \"axisRotation\": [");
        var axes = new[]
        {
            new float3(0f, 1f, 0f), new float3(1f, 0f, 0f), new float3(-1f, 0f, 0f),
            new float3(0f, 0f, 1f), new float3(0f, -1f, 0f), new float3(0.3f, 0.8f, 0.4f),
        };
        for (var i = 0; i < axes.Length; i++)
        {
            if (i > 0) _sb.Append(',');
            AppendQuat(Anglelimit.getAxisRotation(axes[i]));
        }

        _sb.Append("],\n");

        _sb.Append("  \"cone\": [");
        var coneDirs = new[]
        {
            Norm(0f, 0f, 1f), Norm(0.5f, 0.5f, 0.70710678f), Norm(0f, 1f, 0f),
            Norm(0f, -1f, 0f), Norm(0.2f, 0.9f, 0.1f),
        };
        var coneAngles = new[] { 0.5f, 0.4f, 0.5f, 0.5f, 1.2f };
        for (var i = 0; i < coneDirs.Length; i++)
        {
            if (i > 0) _sb.Append(',');
            AppendF3(AnglelimitCone.Apply(coneDirs[i], coneAngles[i]));
        }

        _sb.Append("],\n");

        _sb.Append("  \"hinge\": [");
        var hingeDirs = new[]
        {
            Norm(0.6f, 0.3f, 0.2f), Norm(0.3f, 0.1f, -0.9f), Norm(1f, 0f, 0f), Norm(0f, 0.2f, 0.3f),
        };
        var hingeAngles = new[] { 0.4f, 0.7f, 0.4f, 0.3f };
        for (var i = 0; i < hingeDirs.Length; i++)
        {
            if (i > 0) _sb.Append(',');
            AppendF3(AnglelimitHinge.Apply(hingeDirs[i], hingeAngles[i]));
        }

        _sb.Append("],\n");

        _sb.Append("  \"spherical\": [");
        var sphDirs = new[]
        {
            Norm(0.9f, 0.4f, 0.2f), Norm(-0.6f, 0.5f, -0.5f), Norm(0f, 1f, 0f), Norm(0f, -1f, 0f),
        };
        var sphPitch = new[] { 0.3f, 0.5f, 0.4f, 0.4f };
        var sphYaw = new[] { 0.1f, 0.3f, 0.2f, 0.2f };
        for (var i = 0; i < sphDirs.Length; i++)
        {
            if (i > 0) _sb.Append(',');
            AppendF3(AnglelimitSpherical.Apply(sphDirs[i], sphPitch[i], sphYaw[i]));
        }

        _sb.Append("]\n}");
    }

    private static void AppendLookAt()
    {
        _sb.Append("\"lookAt\": {\n");

        // CurveMapper.Map
        _sb.Append("  \"curveMapper\": [");
        var sources = new[] { 0f, 45f, 90f, 135f, 180f, -45f };
        var mapper = new CurveMapper(90f, 10f);
        for (var i = 0; i < sources.Length; i++)
        {
            if (i > 0) _sb.Append(',');
            _sb.Append(F(mapper.Map(sources[i])));
        }

        _sb.Append("],\n");

        // Matrix4x4.CalcYawPitch
        _sb.Append("  \"calcYawPitch\": [");
        var targets = new[]
        {
            new Vector3(1f, 0f, 1f), new Vector3(0f, 1f, 1f), new Vector3(1f, 1f, 1f),
            new Vector3(-1f, 0f, 1f), new Vector3(0f, 0f, 1f), new Vector3(0f, 0f, -1f),
        };
        for (var i = 0; i < targets.Length; i++)
        {
            if (i > 0) _sb.Append(',');
            Matrix4x4.identity.CalcYawPitch(targets[i], out var yaw, out var pitch);
            _sb.Append('[').Append(F(yaw)).Append(',').Append(F(pitch)).Append(']');
        }

        _sb.Append("],\n");

        // LookAtEyeDirectionApplicableToExpression.Apply (internal class -> reflection)
        _sb.Append("  \"expressionWeights\": [");
        var asm = typeof(ExpressionKey).Assembly;
        var t = asm.GetType("UniVRM10.LookAtEyeDirectionApplicableToExpression", true);
        var inst = Activator.CreateInstance(
            t,
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
            null,
            new object[]
            {
                new CurveMapper(90f, 1f), new CurveMapper(90f, 1f),
                new CurveMapper(90f, 1f), new CurveMapper(90f, 1f),
            },
            null);
        var apply = t.GetMethod("Apply", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

        var dirs = new[] { new Vector2(45f, -30f), new Vector2(-45f, 30f), new Vector2(0f, 0f), new Vector2(-90f, -90f) };
        for (var i = 0; i < dirs.Length; i++)
        {
            if (i > 0) _sb.Append(',');
            var dict = new Dictionary<ExpressionKey, float>();
            var kRight = ExpressionKey.CreateFromPreset(ExpressionPreset.lookRight);
            var kLeft = ExpressionKey.CreateFromPreset(ExpressionPreset.lookLeft);
            var kUp = ExpressionKey.CreateFromPreset(ExpressionPreset.lookUp);
            var kDown = ExpressionKey.CreateFromPreset(ExpressionPreset.lookDown);
            dict[kRight] = 0f;
            dict[kLeft] = 0f;
            dict[kUp] = 0f;
            dict[kDown] = 0f;
            apply.Invoke(inst, new object[] { new LookAtEyeDirection(dirs[i].x, dirs[i].y), dict });
            _sb.Append("{\"yaw\":").Append(F(dirs[i].x)).Append(",\"pitch\":").Append(F(dirs[i].y));
            _sb.Append(",\"lookRight\":").Append(F(dict[kRight]));
            _sb.Append(",\"lookLeft\":").Append(F(dict[kLeft]));
            _sb.Append(",\"lookUp\":").Append(F(dict[kUp]));
            _sb.Append(",\"lookDown\":").Append(F(dict[kDown]));
            _sb.Append('}');
        }

        _sb.Append("]\n}");
    }
}

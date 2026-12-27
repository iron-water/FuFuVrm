using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using FuFuVrm.Avalonia;

namespace FuFuVrm.Preview;

/// <summary>Measure once from the exact pose about to be drawn. Renderer differences are not a conformance verdict.</summary>
internal sealed record PoseComparison(string? AnimationSha256, float? SampleTime, string? ReferenceSha256,
    Dictionary<string, float> PositionErrorMm, Dictionary<string, float> RotationErrorDegrees, Dictionary<string, float> ExpressionError,
    List<string> Missing, List<VrmDiagnostic> Diagnostics)
{
    internal static PoseComparison Prepare(CaptureSession session, StageCamera camera)
    {
        var options = session.Options;
        var pose = session.Controller.Runtime.Pose;
        var diagnostics = new List<VrmDiagnostic>();
        string? clipSha = null;
        if (options.AnimationPath is { } path && options.SampleTime is { } time)
        {
            var bytes = File.ReadAllBytes(path);
            clipSha = Convert.ToHexStringLower(SHA256.HashData(bytes));
            var clip = VrmLoader.LoadAnimationsFromBytes(bytes).FirstOrDefault();
            if (clip is null || clip.Channels.Count == 0 || time > clip.Duration)
                throw new InvalidDataException("No playable clip at requested time.");
            pose.ResetToRestPose();
            AnimationSampler.SampleInto(pose, clip, time, loop: false, diagnostics: diagnostics);
        }
        pose.EvaluateWorldMatrices();
        pose.ResolveMorphWeights();
        if (options.ReferencePath is null) return new(clipSha, options.SampleTime, null, [], [], [], [], diagnostics);
        var data = File.ReadAllBytes(options.ReferencePath);
        using var reference = JsonDocument.Parse(data);
        var root = reference.RootElement;
        var input = root.GetProperty("input");
        if (!root.GetProperty("ok").GetBoolean() || root.GetProperty("schema").GetString() != "fufuvrm.assetcheck.capture/1" ||
            input.GetProperty("vrm").GetProperty("sha256").GetString() != session.AssetReport.ModelSha256 ||
            (clipSha is not null && input.GetProperty("vrma").GetProperty("sha256").GetString() != clipSha))
            throw new InvalidDataException("Reference does not match the selected avatar or clip.");
        var scene = root.GetProperty("scene");
        if (scene.GetProperty("width").GetInt32() != options.Width || scene.GetProperty("height").GetInt32() != options.Height)
            throw new InvalidDataException("Reference and output sizes differ.");
        var lens = scene.GetProperty("camera");
        var front = lens.GetProperty("views").GetProperty("front");
        camera.Eye = Vector(front.GetProperty("position"));
        camera.Target = Vector(front.GetProperty("target"));
        camera.Up = Vector(front.GetProperty("up"));
        camera.FieldOfViewDegrees = lens.GetProperty("fovDeg").GetSingle();
        camera.NearPlane = lens.GetProperty("near").GetSingle();
        camera.FarPlane = lens.GetProperty("far").GetSingle();
        var entry = root.GetProperty("poses").EnumerateArray().Single(p => options.SampleTime is { } stamp
            ? p.GetProperty("kind").GetString() == "vrma" && Math.Abs(p.GetProperty("time").GetSingle() - stamp) < 1e-5f
            : p.GetProperty("id").GetString() == "rest");
        var result = new PoseComparison(clipSha, options.SampleTime, Convert.ToHexStringLower(SHA256.HashData(data)), [], [], [], [], diagnostics);
        foreach (var bone in entry.GetProperty("humanoid").GetProperty("raw").EnumerateObject())
        {
            if (bone.Value.ValueKind == JsonValueKind.Null) continue;
            if (!HumanoidBoneNames.TryParse(bone.Name, out var id) || !pose.TryGetHumanoidWorldPosition(id, out var actual))
            { result.Missing.Add(bone.Name); continue; }
            var expected = Vector(bone.Value.GetProperty("worldPosition"));
            result.PositionErrorMm.Add(bone.Name, 1000 * Vector3.Distance(actual, expected));
            // Positions alone cannot detect rotations of leaf nodes (notably eyes and fingers).
            var q = bone.Value.GetProperty("worldQuaternion");
            var referenceRotation = new Quaternion(Vector(q), q[3].GetSingle());
            if (!VrmMath.IsRotation(referenceRotation) ||
                !Matrix4x4.Decompose(pose.WorldMatrices[pose.Document.HumanoidBones[id]], out _, out var rotation, out _) ||
                !VrmMath.IsRotation(rotation))
            {
                result.Missing.Add(bone.Name + ".worldQuaternion");
                continue;
            }
            var relative = Quaternion.Normalize(Quaternion.Conjugate(referenceRotation) * rotation);
            var sinHalf = new Vector3(relative.X, relative.Y, relative.Z).Length();
            result.RotationErrorDegrees.Add(bone.Name, 2 * MathF.Atan2(sinHalf, MathF.Abs(relative.W)) * VrmMath.RadToDeg);
        }
        foreach (var expression in entry.GetProperty("expressionValues").EnumerateObject())
        {
            if (!pose.Document.Expressions.ContainsKey(expression.Name)) { result.Missing.Add(expression.Name); continue; }
            var expected = expression.Value.GetProperty("outputWeight").GetSingle();
            result.ExpressionError.Add(expression.Name, Math.Abs(pose.GetResolvedExpressionWeight(expression.Name) - expected));
        }
        if (result.PositionErrorMm.Count == 0) throw new InvalidDataException("Reference has no matching bones.");
        return result;
    }

    private static Vector3 Vector(JsonElement element) => new(element[0].GetSingle(), element[1].GetSingle(), element[2].GetSingle());
}

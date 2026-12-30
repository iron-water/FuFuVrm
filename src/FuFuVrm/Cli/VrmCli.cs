using System.Text;
using System.Text.Json;

using FuFuVrm;
using FuFuVrm.Spec;
using FuFuVrm.Humanoid;
using FuFuVrm.SpringBone;

namespace FuFuVrm.Cli;

/// <summary>
/// L7 CLI façade over the clean-room library. Pure function of (args, output): no console access, no
/// environment access. The optional <c>src/VrmCleanRoom.Cli</c> executable is a one-line wrapper
/// (<c>return VrmCli.Run(args, Console.Out);</c>) so tests call this directly.
///
/// Commands:
/// <list type="bullet">
/// <item><c>inspect &lt;glb|json&gt;</c> — reads the document through <see cref="VrmReader"/> (VRM 0.x is migrated)
///       and prints the <see cref="VrmDoc"/> summary: name / version / source / humanoid count / expressions count /
///       lookAt / firstPerson / mtoon count.</item>
/// <item><c>validate &lt;glb|json&gt;</c> — rebuilds the glTF node hierarchy as a <see cref="Skeleton"/>, binds the
///       humanoid map with <see cref="HumanoidRig.FromDoc"/> and prints <see cref="HumanoidRig.Validate"/> issues.</item>
/// <item><c>migrate &lt;glb|json&gt;</c> — shows what the VRM 0.x → VRM 1.0-shaped normalization produced (no-op for 1.0).</item>
/// </list>
///
/// Exit codes: <see cref="ExitOk"/> (0) success / document valid, <see cref="ExitInvalid"/> (1) validate found
/// issues, <see cref="ExitError"/> (2) usage / unknown command / IO / parse error.
/// </summary>
public static class VrmCli
{
    public const int ExitOk = 0;
    public const int ExitInvalid = 1;
    public const int ExitError = 2;

    public const string Usage = "usage: vrmcli <inspect|validate|migrate> <file.glb|file.json>";

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: false);

    public static int Run(string[] args, TextWriter output)
    {
        ArgumentNullException.ThrowIfNull(output);
        args ??= Array.Empty<string>();

        if (args.Length == 0)
        {
            output.WriteLine(Usage);
            return ExitError;
        }

        var command = args[0].ToLowerInvariant();
        switch (command)
        {
            case "help":
            case "--help":
            case "-h":
                output.WriteLine(Usage);
                return ExitOk;
            case "inspect":
            case "validate":
            case "migrate":
                break;
            default:
                output.WriteLine($"error: unknown command '{args[0]}'");
                output.WriteLine(Usage);
                return ExitError;
        }

        if (args.Length < 2)
        {
            output.WriteLine($"error: '{command}' needs a file path");
            output.WriteLine(Usage);
            return ExitError;
        }

        var path = args[1];
        if (!TryLoadJson(path, output, out var json))
        {
            return ExitError;
        }

        VrmDoc doc;
        try
        {
            doc = VrmReader.ReadFromJson(json);
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or FormatException or InvalidOperationException or ArgumentException)
        {
            output.WriteLine($"error: cannot read VRM document '{path}': {ex.Message}");
            return ExitError;
        }

        return command switch
        {
            "inspect" => Inspect(doc, output),
            "validate" => Validate(path, json, doc, output),
            _ => Migrate(doc, output),
        };
    }

    // ---------- commands ----------

    private static int Inspect(VrmDoc doc, TextWriter output)
    {
        var lookAt = doc.LookAt;
        var mtoonCount = doc.Materials.Count(m => m.MToon is not null);

        output.WriteLine($"name: {doc.Name}");
        output.WriteLine($"version: {doc.Version}");
        output.WriteLine($"source: {SourceName(doc.SourceVersion)}");
        output.WriteLine($"humanoid: {doc.HumanoidBones.Count}");
        output.WriteLine($"expressions: {doc.Expressions.Count}");
        output.WriteLine($"lookAt: {lookAt.Type} offset=({F(lookAt.OffsetFromHead.X)}, {F(lookAt.OffsetFromHead.Y)}, {F(lookAt.OffsetFromHead.Z)})");
        output.WriteLine($"firstPerson: {doc.FirstPersonMeshAnnotations.Count}");
        output.WriteLine($"mtoon: {mtoonCount}/{doc.Materials.Count}");
        return ExitOk;
    }

    private static int Validate(string path, string json, VrmDoc doc, TextWriter output)
    {
        HumanoidValidationReport report;
        int validKeys;
        try
        {
            using var document = JsonDocument.Parse(json);
            var build = VrmCliGltf.BuildSkeleton(document.RootElement);

            // Re-index the humanoid map into the rebuilt skeleton order (preorder, parent before child).
            // A bone that points at a node which is not in the glTF nodes array gets the out-of-range
            // sentinel (Count) so HumanoidRig.Validate reports NodeOutOfRange for it.
            var remapped = new VrmDoc
            {
                SourceVersion = doc.SourceVersion,
                Name = doc.Name,
                Version = doc.Version,
                Author = doc.Author,
                License = doc.License,
            };
            foreach (var pair in doc.HumanoidBones)
            {
                remapped.HumanoidBones[pair.Key] = build.OldToNew.TryGetValue(pair.Value, out var mapped)
                    ? mapped
                    : build.Skeleton.Count;
            }

            var rig = HumanoidRig.FromDoc(remapped, build.Skeleton, build.RootNode);
            validKeys = rig.BoneCount;
            report = rig.Validate();
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException)
        {
            output.WriteLine($"error: cannot validate '{path}': {ex.Message}");
            return ExitError;
        }

        output.WriteLine($"file: {path}");
        output.WriteLine($"humanoid: {validKeys} bones ({doc.HumanoidBones.Count} keys)");
        output.WriteLine($"expressions: {doc.Expressions.Count}");
        output.WriteLine($"issues: {report.Issues.Count}");
        foreach (var issue in report.Issues)
        {
            output.WriteLine(issue.ToString());
        }

        output.WriteLine($"result: {(report.IsValid ? "valid" : "invalid")}");
        return report.IsValid ? ExitOk : ExitInvalid;
    }

    private static int Migrate(VrmDoc doc, TextWriter output)
    {
        output.WriteLine($"source: {SourceName(doc.SourceVersion)}");
        output.WriteLine("target: VRM1");
        output.WriteLine(doc.SourceVersion == VrmSpecVersion.Vrm0
            ? "migration: applied (VRM 0.x normalized to the VRM 1.0-shaped document)"
            : "migration: none (already VRM 1.0)");
        output.WriteLine($"humanoid: {doc.HumanoidBones.Count}");
        output.WriteLine($"expressions: {doc.Expressions.Count}");
        output.WriteLine($"expression keys: {string.Join(", ", doc.Expressions.Keys)}");
        output.WriteLine($"mtoon: {doc.Materials.Count(m => m.MToon is not null)}/{doc.Materials.Count}");
        return ExitOk;
    }

    // ---------- IO ----------

    /// <summary>
    /// Reads a GLB or JSON file into its JSON chunk text. GLB is recognised by the 4-byte 'glTF' magic
    /// (not by extension), so a mis-named file still works.
    /// </summary>
    private static bool TryLoadJson(string path, TextWriter output, out string json)
    {
        json = string.Empty;
        byte[] bytes;
        try
        {
            bytes = File.ReadAllBytes(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            output.WriteLine($"error: cannot read file '{path}': {ex.Message}");
            return false;
        }

        try
        {
            if (bytes.Length >= 4 && bytes[0] == (byte)'g' && bytes[1] == (byte)'l' && bytes[2] == (byte)'T' && bytes[3] == (byte)'F')
            {
                json = GlbContainer.Read(bytes).Json;
            }
            else
            {
                var offset = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
                json = StrictUtf8.GetString(bytes, offset, bytes.Length - offset);
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or JsonException or FormatException or ArgumentException)
        {
            output.WriteLine($"error: cannot parse container '{path}': {ex.Message}");
            return false;
        }

        return true;
    }

    // ---------- formatting ----------

    private static string SourceName(VrmSpecVersion version) => version == VrmSpecVersion.Vrm0 ? "VRM0" : "VRM1";

    private static string F(float value) => value.ToString("0.######", System.Globalization.CultureInfo.InvariantCulture);
}

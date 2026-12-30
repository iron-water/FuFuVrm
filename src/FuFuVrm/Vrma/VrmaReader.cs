using System.Numerics;
using System.Text.Json;

using FuFuVrm;
using FuFuVrm.Spec;
using FuFuVrm.Humanoid;
using FuFuVrm.SpringBone;

namespace FuFuVrm.Vrma;

/// <summary>
/// Reads a VRM Animation (VRMA) document: the <c>VRMC_vrm_animation</c> extension
/// (humanoid.humanBones / expressions / lookAt) plus the glTF animations' channels and samplers.
/// <para>
/// Sampler payloads are read through <see cref="GltfAccessors"/>, so data-URI buffers and a GLB BIN
/// chunk both work; sparse accessors are not supported (same limit as the accessor reader).
/// </para>
/// </summary>
public static class VrmaReader
{
    public const string ExtensionName = "VRMC_vrm_animation";

    /// <summary>Preset order of UniVRM's VrmAnimationImporter.IterateExpressions (the 14 VRMA expression presets).</summary>
    private static readonly string[] PresetKeys =
    {
        "happy", "angry", "sad", "relaxed", "surprised",
        "aa", "ih", "ou", "ee", "oh",
        "blink", "blinkLeft", "blinkRight", "neutral",
    };

    public static VrmaDocument ReadFromGlb(ReadOnlySpan<byte> glb)
    {
        var container = GlbContainer.Read(glb);
        return ReadFromJson(container.Json, container.BinaryBuffer);
    }

    public static VrmaDocument ReadFromJson(string json, byte[]? bin = null)
    {
        ArgumentNullException.ThrowIfNull(json);
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("extensions", out var extensions)
            || extensions.ValueKind != JsonValueKind.Object
            || !extensions.TryGetProperty(ExtensionName, out var extension)
            || extension.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException($"No {ExtensionName} extension found.");
        }

        using var accessors = new GltfAccessors(json, bin);
        return ReadCore(root, extension, accessors);
    }

    /// <summary>Parses only the <c>VRMC_vrm_animation</c> extension object (no animations / accessors).</summary>
    public static VrmaDocument ReadExtension(JsonElement extension) => ReadCore(default, extension, accessors: null);

    private static VrmaDocument ReadCore(JsonElement root, JsonElement extension, GltfAccessors? accessors)
    {
        var doc = new VrmaDocument { SpecVersion = Str(extension, "specVersion", "1.0") };
        ReadHumanoid(extension, doc);

        if (extension.TryGetProperty("expressions", out var expressions) && expressions.ValueKind == JsonValueKind.Object)
        {
            ReadExpressions(expressions, doc);
        }

        if (extension.TryGetProperty("lookAt", out var lookAt) && lookAt.ValueKind == JsonValueKind.Object)
        {
            doc.LookAt = ReadLookAt(lookAt);
        }

        if (accessors is not null)
        {
            ReadAnimations(root, doc, accessors);
        }

        return doc;
    }

    // ---------- extension: humanoid / expressions / lookAt ----------

    private static void ReadHumanoid(JsonElement extension, VrmaDocument doc)
    {
        // VRMC_vrm_animation.humanoid.humanBones: { "hips": { "node": 0 }, ... } (VRMC_vrm 1.0 shape).
        if (extension.TryGetProperty("humanoid", out var humanoid)
            && humanoid.ValueKind == JsonValueKind.Object
            && humanoid.TryGetProperty("humanBones", out var humanBones)
            && humanBones.ValueKind == JsonValueKind.Object)
        {
            foreach (var bone in humanBones.EnumerateObject())
            {
                if (TryNode(bone.Value, out var node))
                {
                    doc.HumanBones[bone.Name] = node;
                }
            }
        }
    }

    private static void ReadExpressions(JsonElement expressions, VrmaDocument doc)
    {
        if (expressions.TryGetProperty("preset", out var preset) && preset.ValueKind == JsonValueKind.Object)
        {
            foreach (var key in PresetKeys)
            {
                if (!preset.TryGetProperty(key, out var entry) || !TryNode(entry, out var node))
                {
                    continue;
                }

                doc.Expressions.Add(new VrmaExpressionBinding
                {
                    Key = key,
                    Preset = VrmExpressionPresets.ParseVrm1Key(key),
                    Node = node,
                    PropertyName = "preset_" + key.ToLowerInvariant(),
                });
            }
        }

        if (expressions.TryGetProperty("custom", out var custom) && custom.ValueKind == JsonValueKind.Object)
        {
            var entries = new List<(string Name, int? Node)>();
            foreach (var entry in custom.EnumerateObject())
            {
                entries.Add((entry.Name, TryNode(entry.Value, out var node) ? (int?)node : null));
            }

            // VrmAnimationImporter: animation.Expressions.Custom.OrderBy(kv => kv.Value.Node) — a stable
            // ordering where a missing node sorts first; every entry consumes an index, even without a channel.
            var ordered = entries.OrderBy(e => e.Node).ToList();
            for (var i = 0; i < ordered.Count; i++)
            {
                if (ordered[i].Node is not { } node)
                {
                    continue;
                }

                doc.Expressions.Add(new VrmaExpressionBinding
                {
                    Key = ordered[i].Name,
                    Preset = VrmExpressionPreset.Custom,
                    Node = node,
                    PropertyName = $"custom_{i:D2}",
                });
            }
        }
    }

    private static VrmaLookAtInfo? ReadLookAt(JsonElement lookAt)
    {
        if (!TryNode(lookAt, out var node))
        {
            return null;
        }

        var offset = Vector3.Zero;
        if (lookAt.TryGetProperty("offsetFromHeadBone", out var array)
            && array.ValueKind == JsonValueKind.Array
            && array.GetArrayLength() >= 3)
        {
            offset = new Vector3(array[0].GetSingle(), array[1].GetSingle(), array[2].GetSingle());
        }

        return new VrmaLookAtInfo { Node = node, OffsetFromHeadBone = offset };
    }

    // ---------- glTF animations ----------

    private static void ReadAnimations(JsonElement root, VrmaDocument doc, GltfAccessors accessors)
    {
        if (!root.TryGetProperty("animations", out var animations) || animations.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        foreach (var animationElement in animations.EnumerateArray())
        {
            if (animationElement.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var animation = new VrmaAnimation { Name = Str(animationElement, "name") };
            var samplers = new List<VrmaSampler>();
            if (animationElement.TryGetProperty("samplers", out var samplerElements) && samplerElements.ValueKind == JsonValueKind.Array)
            {
                foreach (var samplerElement in samplerElements.EnumerateArray())
                {
                    samplers.Add(ReadSampler(samplerElement, accessors));
                }
            }

            if (animationElement.TryGetProperty("channels", out var channelElements) && channelElements.ValueKind == JsonValueKind.Array)
            {
                foreach (var channelElement in channelElements.EnumerateArray())
                {
                    if (channelElement.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    var samplerIndex = Int(channelElement, "sampler", -1);
                    if (samplerIndex < 0 || samplerIndex >= samplers.Count)
                    {
                        continue;
                    }

                    if (!channelElement.TryGetProperty("target", out var target) || target.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    if (!TryNode(target, out var node))
                    {
                        continue;
                    }

                    if (ParsePath(Str(target, "path")) is not { } path)
                    {
                        continue; // "weights" (morph targets) and unknown paths are not part of a VRMA clip
                    }

                    animation.Channels.Add(new VrmaChannel
                    {
                        Node = node,
                        Path = path,
                        SamplerIndex = samplerIndex,
                        Sampler = samplers[samplerIndex],
                    });
                }
            }

            doc.Animations.Add(animation);
        }
    }

    private static VrmaSampler ReadSampler(JsonElement element, GltfAccessors accessors)
    {
        var input = Int(element, "input", -1);
        var output = Int(element, "output", -1);
        if (input < 0 || output < 0)
        {
            throw new InvalidDataException("Animation sampler is missing its input or output accessor.");
        }

        var interpolation = ParseInterpolation(Str(element, "interpolation"));
        var times = accessors.ReadFloats(input);
        var values = accessors.ReadFloats(output);
        var perKey = times.Length * (interpolation == VrmaInterpolation.CubicSpline ? 3 : 1);
        if (perKey == 0 || values.Length % perKey != 0)
        {
            throw new InvalidDataException(
                $"Animation sampler output ({values.Length} floats) is not a multiple of its keyframe count ({times.Length}).");
        }

        return new VrmaSampler(interpolation, times, values, values.Length / perKey);
    }

    private static VrmaInterpolation ParseInterpolation(string value)
    {
        if (value.Length == 0)
        {
            return VrmaInterpolation.Linear; // glTF default
        }

        return value.ToUpperInvariant() switch
        {
            "LINEAR" => VrmaInterpolation.Linear,
            "STEP" => VrmaInterpolation.Step,
            "CUBICSPLINE" => VrmaInterpolation.CubicSpline,
            _ => throw new InvalidDataException($"Unknown animation interpolation '{value}'."),
        };
    }

    private static VrmaChannelPath? ParsePath(string value) => value switch
    {
        "translation" => VrmaChannelPath.Translation,
        "rotation" => VrmaChannelPath.Rotation,
        "scale" => VrmaChannelPath.Scale,
        _ => null,
    };

    // ---------- JsonElement helpers ----------

    private static bool TryNode(JsonElement element, out int node)
    {
        node = 0;
        if (element.ValueKind != JsonValueKind.Object
            || !element.TryGetProperty("node", out var value)
            || value.ValueKind != JsonValueKind.Number)
        {
            return false;
        }

        node = value.GetInt32();
        return node >= 0;
    }

    private static string Str(JsonElement element, string name, string fallback = "")
        => element.ValueKind == JsonValueKind.Object
           && element.TryGetProperty(name, out var value)
           && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? fallback
            : fallback;

    private static int Int(JsonElement element, string name, int fallback)
        => element.ValueKind == JsonValueKind.Object
           && element.TryGetProperty(name, out var value)
           && value.ValueKind == JsonValueKind.Number
            ? value.GetInt32()
            : fallback;
}

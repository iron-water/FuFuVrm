using System.Numerics;
using System.Text.Json;

namespace FuFuVrm;

public enum VrmMaterialChannel { Color, EmissionColor, ShadeColor, MatcapColor, RimColor, OutlineColor, TextureTransform }

/// <summary>For texture transforms Target is (scale X, scale Y, offset X, offset Y).</summary>
public readonly record struct VrmMaterialBinding(int MaterialIndex, VrmMaterialChannel Channel, Vector4 Target)
{
    internal static List<VrmMaterialBinding> Read(JsonElement expression, int materialCount, List<VrmDiagnostic> diagnostics)
    {
        var bindings = new List<VrmMaterialBinding>();
        foreach (var key in new[] { "materialColorBinds", "textureTransformBinds" })
        {
            if (!expression.TryGetProperty(key, out var records) || records.ValueKind != JsonValueKind.Array) continue;
            foreach (var item in records.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("material", out var m) ||
                    m.ValueKind != JsonValueKind.Number || !m.TryGetInt32(out var index) || (uint)index >= materialCount)
                {
                    diagnostics.Add(new("invalid_material_bind", $"{key} has no matching material; skipped."));
                    continue;
                }
                if (key == "textureTransformBinds")
                {
                    var scale = Pair(item, "scale", Vector2.One);
                    var offset = Pair(item, "offset", Vector2.Zero);
                    bindings.Add(new(index, VrmMaterialChannel.TextureTransform, new(scale, offset.X, offset.Y)));
                    continue;
                }
                if (!item.TryGetProperty("type", out var type) || type.ValueKind != JsonValueKind.String ||
                    !TryParseColorChannel(type.GetString(), out var channel) ||
                    !item.TryGetProperty("targetValue", out var value) || value.ValueKind != JsonValueKind.Array || value.GetArrayLength() != 4 ||
                    !TryReadFiniteFloat(value[0], out var r) || !TryReadFiniteFloat(value[1], out var g) ||
                    !TryReadFiniteFloat(value[2], out var b) || !TryReadFiniteFloat(value[3], out var a))
                {
                    diagnostics.Add(new("unsupported_material_bind", $"Unsupported or malformed color binding on material {index}."));
                    continue;
                }
                var v = new Vector4(r, g, b, a);
                if (float.IsFinite(v.LengthSquared())) bindings.Add(new(index, channel, v));
            }
        }
        return bindings;
    }

    private static bool TryParseColorChannel(string? name, out VrmMaterialChannel channel)
    {
        switch (name?.Trim().ToLowerInvariant())
        {
            case "color": channel = VrmMaterialChannel.Color; return true;
            case "emissioncolor": channel = VrmMaterialChannel.EmissionColor; return true;
            case "shadecolor": channel = VrmMaterialChannel.ShadeColor; return true;
            case "matcapcolor": channel = VrmMaterialChannel.MatcapColor; return true;
            case "rimcolor": channel = VrmMaterialChannel.RimColor; return true;
            case "outlinecolor": channel = VrmMaterialChannel.OutlineColor; return true;
            default: channel = default; return false;
        }
    }

    private static bool TryReadFiniteFloat(JsonElement e, out float value)
    {
        if (e.ValueKind == JsonValueKind.Number && e.TryGetSingle(out value) && float.IsFinite(value))
            return true;
        value = 0f;
        return false;
    }

    private static Vector2 Pair(JsonElement item, string name, Vector2 fallback)
    {
        if (!item.TryGetProperty(name, out var v) || v.ValueKind != JsonValueKind.Array || v.GetArrayLength() != 2) return fallback;
        if (!TryReadFiniteFloat(v[0], out var x) || !TryReadFiniteFloat(v[1], out var y)) return fallback;
        var pair = new Vector2(x, y);
        return float.IsFinite(pair.LengthSquared()) ? pair : fallback;
    }
}

/// <summary>Per-pose (never shared between two characters using the same document) material parameters.</summary>
public readonly record struct VrmMaterialState(Vector4 BaseColorFactor, Vector3 ShadeColorFactor,
    Vector3 EmissiveFactor, Vector3 RimColorFactor, Vector3 OutlineColor, Vector4 TextureTransform,
    Vector3 MatcapFactor = default)
{
    public static VrmMaterialState Rest(VrmMaterial m) => new(m.BaseColorFactor, m.ShadeColorFactor,
        m.EmissiveFactor, m.RimColorFactor, m.OutlineColor,
        new(m.BaseTextureTransform.Scale, m.BaseTextureTransform.Offset.X, m.BaseTextureTransform.Offset.Y),
        m.MatcapFactor);

    internal VrmMaterialState Apply(VrmMaterial m, VrmMaterialBinding binding, float weight)
    {
        var t = binding.Target;
        var color = new Vector3(t.X, t.Y, t.Z);
        var restUv = new Vector4(m.BaseTextureTransform.Scale, m.BaseTextureTransform.Offset.X, m.BaseTextureTransform.Offset.Y);
        // Always accumulate differences relative to the original material, never the previous frame.
        return binding.Channel switch
        {
            VrmMaterialChannel.Color => this with { BaseColorFactor = BaseColorFactor + (t - m.BaseColorFactor) * weight },
            VrmMaterialChannel.EmissionColor => this with { EmissiveFactor = EmissiveFactor + (color - m.EmissiveFactor) * weight },
            VrmMaterialChannel.ShadeColor => this with { ShadeColorFactor = ShadeColorFactor + (color - m.ShadeColorFactor) * weight },
            VrmMaterialChannel.MatcapColor => this with { MatcapFactor = MatcapFactor + (color - m.MatcapFactor) * weight },
            VrmMaterialChannel.RimColor => this with { RimColorFactor = RimColorFactor + (color - m.RimColorFactor) * weight },
            VrmMaterialChannel.OutlineColor => this with { OutlineColor = OutlineColor + (color - m.OutlineColor) * weight },
            VrmMaterialChannel.TextureTransform => this with { TextureTransform = TextureTransform + (t - restUv) * weight },
            _ => this
        };
    }
}

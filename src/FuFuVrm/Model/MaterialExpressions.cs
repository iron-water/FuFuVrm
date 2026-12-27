using System.Numerics;
using System.Text.Json;

namespace FuFuVrm;

public enum VrmMaterialChannel { Color, EmissionColor, ShadeColor, RimColor, OutlineColor, TextureTransform }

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
                    !Enum.TryParse<VrmMaterialChannel>(type.GetString(), true, out var channel) ||
                    !Enum.IsDefined(channel) || channel == VrmMaterialChannel.TextureTransform ||
                    !item.TryGetProperty("targetValue", out var value) || value.ValueKind != JsonValueKind.Array || value.GetArrayLength() != 4)
                {
                    diagnostics.Add(new("unsupported_material_bind", $"Unsupported or malformed color binding on material {index}."));
                    continue;
                }
                var v = new Vector4(value[0].GetSingle(), value[1].GetSingle(), value[2].GetSingle(), value[3].GetSingle());
                if (float.IsFinite(v.LengthSquared())) bindings.Add(new(index, channel, v));
            }
        }
        return bindings;
    }

    private static Vector2 Pair(JsonElement item, string name, Vector2 fallback)
    {
        if (!item.TryGetProperty(name, out var v) || v.ValueKind != JsonValueKind.Array || v.GetArrayLength() != 2) return fallback;
        var pair = new Vector2(v[0].GetSingle(), v[1].GetSingle());
        return float.IsFinite(pair.LengthSquared()) ? pair : fallback;
    }
}

/// <summary>Per-pose (never shared between two characters using the same document) material parameters.</summary>
public readonly record struct VrmMaterialState(Vector4 BaseColorFactor, Vector3 ShadeColorFactor,
    Vector3 EmissiveFactor, Vector3 RimColorFactor, Vector3 OutlineColor, Vector4 TextureTransform)
{
    public static VrmMaterialState Rest(VrmMaterial m) => new(m.BaseColorFactor, m.ShadeColorFactor,
        m.EmissiveFactor, m.RimColorFactor, m.OutlineColor, new(1, 1, 0, 0));

    internal VrmMaterialState Apply(VrmMaterial m, VrmMaterialBinding binding, float weight)
    {
        var t = binding.Target;
        var color = new Vector3(t.X, t.Y, t.Z);
        // Always accumulate differences relative to the original material, never the previous frame.
        return binding.Channel switch
        {
            VrmMaterialChannel.Color => this with { BaseColorFactor = BaseColorFactor + (t - m.BaseColorFactor) * weight },
            VrmMaterialChannel.EmissionColor => this with { EmissiveFactor = EmissiveFactor + (color - m.EmissiveFactor) * weight },
            VrmMaterialChannel.ShadeColor => this with { ShadeColorFactor = ShadeColorFactor + (color - m.ShadeColorFactor) * weight },
            VrmMaterialChannel.RimColor => this with { RimColorFactor = RimColorFactor + (color - m.RimColorFactor) * weight },
            VrmMaterialChannel.OutlineColor => this with { OutlineColor = OutlineColor + (color - m.OutlineColor) * weight },
            VrmMaterialChannel.TextureTransform => this with { TextureTransform = TextureTransform + (t - new Vector4(1, 1, 0, 0)) * weight },
            _ => this
        };
    }
}

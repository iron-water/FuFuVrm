using System.Numerics;
using System.Text.Json;

using FuFuVrm;

namespace FuFuVrm.Textures;

/// <summary>
/// KHR_texture_transform data (UniGLTF glTF_KHR_texture_transform):
/// offset (default 0,0), rotation in radians (default 0), scale (default 1,1),
/// texCoord (defaults to the owning textureInfo.texCoord per the extension spec).
/// </summary>
public readonly record struct TextureTransformData(Vector2 Offset, Vector2 Scale, float Rotation, int TexCoord)
{
    public static TextureTransformData Identity { get; } = new(Vector2.Zero, Vector2.One, 0f, 0);

    /// <summary>
    /// Unity / UniVRM vertical-flip convention (UniGLTF TextureTransform.VerticalFlipScaleOffset):
    /// scale stays (s.x, s.y), offset becomes (o.x, 1 - o.y - s.y).
    /// Returns (Offset, Scale), the order of GltfTextureImporter.GetTextureOffsetAndScale.
    /// </summary>
    public (Vector2 Offset, Vector2 Scale) ToUnityOffsetAndScale() =>
        (new Vector2(Offset.X, 1f - Offset.Y - Scale.Y), Scale);
}

/// <summary>
/// KHR_texture_transform JSON reader and the Unity offset/scale convention used by
/// GltfTextureImporter.GetTextureOffsetAndScale(textureInfo) (study/decompiled/UniGLTF/UniGLTF/GltfTextureImporter.cs:133-172,
/// TextureTransform.cs:5-14). Rotation is carried in <see cref="TextureTransformData"/> but, like UniGLTF's
/// GetTextureOffsetAndScale, is not folded into the (offset, scale) pair.
/// </summary>
public static class TextureTransform
{
    public const string ExtensionName = "KHR_texture_transform";

    /// <summary>TextureTransform.VerticalFlipScaleOffset: (s, o) → (scale = s, offset = (o.x, 1 - o.y - s.y)).</summary>
    public static (Vector2 Scale, Vector2 Offset) VerticalFlipScaleOffset(Vector2 scale, Vector2 offset) =>
        (new Vector2(scale.X, scale.Y), new Vector2(offset.X, 1f - offset.Y - scale.Y));

    /// <summary>
    /// Reads a glTF textureInfo object:
    /// { "index": ..., "texCoord": n, "extensions": { "KHR_texture_transform": { "offset": [...], "rotation": r, "scale": [...], "texCoord": m } } }.
    /// Without the extension returns Identity with TexCoord = textureInfo.texCoord.
    /// </summary>
    public static TextureTransformData ReadTextureInfo(JsonElement textureInfo)
    {
        if (textureInfo.ValueKind != JsonValueKind.Object)
        {
            return TextureTransformData.Identity;
        }

        var texCoord = 0;
        if (textureInfo.TryGetProperty("texCoord", out var tc) && tc.ValueKind == JsonValueKind.Number)
        {
            texCoord = tc.GetInt32();
        }

        if (textureInfo.TryGetProperty("extensions", out var extensions)
            && extensions.ValueKind == JsonValueKind.Object
            && extensions.TryGetProperty(ExtensionName, out var transform))
        {
            return ReadTransform(transform, texCoord);
        }

        return new TextureTransformData(Vector2.Zero, Vector2.One, 0f, texCoord);
    }

    /// <summary>Reads the KHR_texture_transform extension object (missing fields keep the spec defaults).</summary>
    public static TextureTransformData ReadTransform(JsonElement transform, int fallbackTexCoord = 0)
    {
        if (transform.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException("KHR_texture_transform must be a JSON object.");
        }

        var offset = TryReadFloat2(transform, "offset") ?? Vector2.Zero;
        var scale = TryReadFloat2(transform, "scale") ?? Vector2.One;
        var rotation = transform.TryGetProperty("rotation", out var r) && r.ValueKind == JsonValueKind.Number ? r.GetSingle() : 0f;
        var texCoord = transform.TryGetProperty("texCoord", out var t) && t.ValueKind == JsonValueKind.Number
            ? t.GetInt32()
            : fallbackTexCoord;
        return new TextureTransformData(offset, scale, rotation, texCoord);
    }

    /// <summary>
    /// Equivalent of GltfTextureImporter.GetTextureOffsetAndScale(textureInfo): (offset, scale) in Unity ST
    /// convention; identity (0,0)/(1,1) when the textureInfo carries no KHR_texture_transform.
    /// </summary>
    public static (Vector2 Offset, Vector2 Scale) GetOffsetAndScale(JsonElement textureInfo)
    {
        var transform = ReadTextureInfo(textureInfo);
        var hasExtension = textureInfo.ValueKind == JsonValueKind.Object
            && textureInfo.TryGetProperty("extensions", out var extensions)
            && extensions.ValueKind == JsonValueKind.Object
            && extensions.TryGetProperty(ExtensionName, out _);
        return hasExtension
            ? transform.ToUnityOffsetAndScale()
            : (Vector2.Zero, Vector2.One);
    }

    private static Vector2? TryReadFloat2(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Array || value.GetArrayLength() != 2)
        {
            return null;
        }

        var x = value[0];
        var y = value[1];
        if (x.ValueKind != JsonValueKind.Number || y.ValueKind != JsonValueKind.Number)
        {
            return null;
        }

        return new Vector2(x.GetSingle(), y.GetSingle());
    }
}

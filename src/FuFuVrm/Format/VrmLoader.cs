using System.Buffers.Binary;
using System.IO.Compression;
using System.Numerics;
using System.Text;
using System.Text.Json;
using FuFuVrm.MToon;
using FuFuVrm.Spec;
using FuFuVrm.SpringBone;
using FuFuVrm.Textures;

namespace FuFuVrm;

/// <summary>
/// Loads glTF 2.0 (.glb / .gltf), VRM 0.x (.vrm), VRM 1.0 (.vrm), and VRM Animation (.vrma) files
/// into <see cref="VrmDocument"/> / <see cref="VrmAnimationClip"/> using only .NET BCL APIs.
/// </summary>
public static class VrmLoader
{
    public const int DefaultMaxResourceBytes = 256 * 1024 * 1024;
    private const int MaxAccessorElements = 16_777_216;

    public static VrmDocument LoadFromFile(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var fullPath = Path.GetFullPath(path);
        var bytes = File.ReadAllBytes(fullPath);
        if (IsZipArchive(fullPath, bytes))
            return LoadFromZipBytes(bytes);

        var baseDir = Path.GetDirectoryName(fullPath);
        if (GlbContainer.HasGlbMagic(bytes))
        {
            var chunks = GlbContainer.Read(bytes);
            return ParseDocument(chunks.JsonUtf8, chunks.BinaryBuffer, baseDir);
        }

        // Plain glTF 2.0 JSON (.gltf) support with base-directory-scoped external resource reads.
        return ParseDocument(StripUtf8Bom(bytes), [], baseDir);
    }

    public static async Task<VrmDocument> LoadFromFileAsync(string path, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var fullPath = Path.GetFullPath(path);
        var bytes = await File.ReadAllBytesAsync(fullPath, cancellationToken).ConfigureAwait(false);
        var baseDir = Path.GetDirectoryName(fullPath);
        return await Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (IsZipArchive(fullPath, bytes))
                return LoadFromZipBytes(bytes);
            if (GlbContainer.HasGlbMagic(bytes))
            {
                var chunks = GlbContainer.Read(bytes);
                return ParseDocument(chunks.JsonUtf8, chunks.BinaryBuffer, baseDir);
            }
            return ParseDocument(StripUtf8Bom(bytes), [], baseDir);
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Loads the first VRM/GLB/glTF avatar contained inside a .zip archive (with zip-bomb bounds).</summary>
    public static VrmDocument LoadFromZipBytes(ReadOnlySpan<byte> zipBytes)
    {
        if (zipBytes.Length > GlbContainer.DefaultMaxStreamBytes)
            throw new InvalidDataException($"ZIP archive exceeds maximum allowed size ({GlbContainer.DefaultMaxStreamBytes} bytes).");

        using var ms = new MemoryStream(zipBytes.ToArray(), writable: false);
        using var archive = new ZipArchive(ms, ZipArchiveMode.Read, leaveOpen: false);
        ZipArchiveEntry? target = null;
        var bestRank = int.MaxValue;
        foreach (var entry in archive.Entries)
        {
            if (string.IsNullOrEmpty(entry.Name)) continue;
            var ext = Path.GetExtension(entry.Name).ToLowerInvariant();
            var rank = ext switch { ".vrm" => 0, ".glb" => 1, ".gltf" => 2, _ => int.MaxValue };
            if (rank < bestRank)
            {
                bestRank = rank;
                target = entry;
            }
        }

        if (target is null)
            throw new InvalidDataException("ZIP archive does not contain a .vrm, .glb, or .gltf model.");

        var data = ReadZipEntryBounded(target, DefaultMaxResourceBytes);
        if (GlbContainer.HasGlbMagic(data))
        {
            var chunks = GlbContainer.Read(data);
            return ParseDocument(chunks.JsonUtf8, chunks.BinaryBuffer, null);
        }

        return ParseDocument(StripUtf8Bom(data), [], null);
    }

    private static bool IsZipArchive(string path, ReadOnlySpan<byte> bytes) =>
        Path.GetExtension(path).Equals(".zip", StringComparison.OrdinalIgnoreCase)
        || (bytes.Length >= 4 && bytes[0] == 0x50 && bytes[1] == 0x4B && bytes[2] == 0x03 && bytes[3] == 0x04);

    private static byte[] ReadZipEntryBounded(ZipArchiveEntry entry, int maxBytes)
    {
        if (entry.Length > maxBytes)
            throw new InvalidDataException($"ZIP entry '{entry.Name}' exceeds maximum allowed size ({maxBytes} bytes).");
        using var stream = entry.Open();
        using var ms = new MemoryStream();
        var buf = new byte[81920];
        long total = 0;
        int read;
        while ((read = stream.Read(buf, 0, buf.Length)) > 0)
        {
            total += read;
            if (total > maxBytes)
                throw new InvalidDataException($"ZIP entry '{entry.Name}' exceeds maximum allowed uncompressed size ({maxBytes} bytes).");
            ms.Write(buf, 0, read);
        }
        return ms.ToArray();
    }

    public static VrmDocument LoadFromStream(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        var chunks = GlbContainer.Read(stream);
        return ParseDocument(chunks.JsonUtf8, chunks.BinaryBuffer, null);
    }

    public static async Task<VrmDocument> LoadFromStreamAsync(Stream stream, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using var ms = new MemoryStream();
        var buf = new byte[81920];
        long total = 0;
        int read;
        while ((read = await stream.ReadAsync(buf, cancellationToken).ConfigureAwait(false)) > 0)
        {
            total += read;
            if (total > GlbContainer.DefaultMaxStreamBytes)
                throw new InvalidDataException($"GLB stream exceeds maximum allowed size ({GlbContainer.DefaultMaxStreamBytes} bytes).");
            ms.Write(buf, 0, read);
        }
        return await Task.Run(() => LoadFromBytes(ms.GetBuffer().AsSpan(0, (int)ms.Length)), cancellationToken).ConfigureAwait(false);
    }

    public static VrmDocument LoadFromBytes(ReadOnlySpan<byte> bytes)
    {
        var chunks = GlbContainer.Read(bytes);
        return ParseDocument(chunks.JsonUtf8, chunks.BinaryBuffer, null);
    }

    private static byte[] StripUtf8Bom(byte[] bytes) =>
        bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? bytes[3..] : bytes;

    public static IReadOnlyList<VrmAnimationClip> LoadAnimationsFromBytes(ReadOnlySpan<byte> bytes)
    {
        var doc = LoadFromBytes(bytes);
        return doc.Animations;
    }

    public static IReadOnlyList<VrmAnimationClip> LoadAnimationsFromFile(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return LoadAnimationsFromFileCore(path);
    }

    private static IReadOnlyList<VrmAnimationClip> LoadAnimationsFromFileCore(string path) =>
        LoadFromFile(path).Animations;

    private static VrmDocument ParseDocument(byte[] jsonUtf8, byte[] binBuffer, string? baseDirectory)
    {
        using var json = JsonDocument.Parse(jsonUtf8);
        var root = json.RootElement;

        var diagnostics = new List<VrmDiagnostic>();
        var buffers = ParseBuffers(root, binBuffer, baseDirectory, diagnostics);
        var bufferViews = ParseBufferViews(root);
        var accessors = ParseAccessors(root);
        var reader = new AccessorReader(buffers, bufferViews, accessors, diagnostics);

        var textures = ParseTextures(root, buffers, bufferViews, baseDirectory, diagnostics);
        var materials = ParseMaterials(root);
        var meshes = ParseMeshes(root, reader, diagnostics);
        var nodes = ParseNodes(root, diagnostics);
        var rootNodes = ParseSceneRoots(root, nodes);
        var skins = ParseSkins(root, reader, nodes.Count, diagnostics);

        var humanoid = new Dictionary<HumanoidBone, int>();
        var expressions = new Dictionary<string, VrmExpression>(StringComparer.OrdinalIgnoreCase);
        var colliders = new List<VrmCollider>();
        var springChains = new List<VrmSpringBoneChain>();
        var firstPersonAnnotations = new List<VrmMeshAnnotation>();
        var firstPersonBone = -1;
        var firstPersonOffset = Vector3.Zero;
        var lookAt = new VrmLookAtSpec();
        var spec = VrmSpecVersion.GltfOnly;
        var metadata = new VrmMetadata("Untitled", string.Empty, string.Empty, string.Empty, VrmSpecVersion.GltfOnly);
        var vrmaHumanoid = new Dictionary<HumanoidBone, int>();
        var vrmaExpressionNodes = new Dictionary<int, List<string>>();
        var vrmaLookAtNode = -1;
        var vrmaLookAtOffset = Vector3.Zero;
        var hasVrma = false;

        if (root.TryGetProperty("extensions", out var extensions) && extensions.ValueKind == JsonValueKind.Object)
        {
            if (extensions.TryGetProperty("VRMC_vrm", out var vrm1) && vrm1.ValueKind == JsonValueKind.Object)
            {
                spec = VrmSpecVersion.Vrm1;
                metadata = ParseVrm1Metadata(vrm1);
                ParseVrm1Humanoid(vrm1, humanoid, nodes.Count, diagnostics);
                ParseVrm1Expressions(vrm1, nodes, meshes, materials.Count, expressions, diagnostics);
                lookAt = ParseVrm1LookAt(vrm1);
                ParseVrm1FirstPerson(vrm1, nodes.Count, firstPersonAnnotations);
            }
            else if (extensions.TryGetProperty("VRM", out var vrm0) && vrm0.ValueKind == JsonValueKind.Object)
            {
                spec = VrmSpecVersion.Vrm0;
                metadata = ParseVrm0Metadata(vrm0);
                ParseVrm0Humanoid(vrm0, humanoid, nodes.Count, diagnostics);
                ParseVrm0Expressions(vrm0, meshes, materials, expressions, diagnostics);
                lookAt = ParseVrm0LookAt(vrm0, out firstPersonBone, out firstPersonOffset);
                ParseVrm0FirstPerson(vrm0, nodes, firstPersonAnnotations);
                ParseVrm0SpringBones(vrm0, nodes, colliders, springChains, diagnostics);
                ApplyVrm0MaterialOverrides(vrm0, materials);
            }

            if (extensions.TryGetProperty("VRMC_springBone", out var spring1) && spring1.ValueKind == JsonValueKind.Object)
                ParseVrm1SpringBones(spring1, nodes.Count, colliders, springChains, diagnostics);

            if (extensions.TryGetProperty("VRMC_vrm_animation", out var vrma) && vrma.ValueKind == JsonValueKind.Object)
            {
                hasVrma = true;
                ParseVrm1HumanoidCore(vrma, vrmaHumanoid, nodes.Count, diagnostics, "vrma");
                if (vrmaHumanoid.Count > 0 && humanoid.Count == 0)
                {
                    foreach (var (bone, node) in vrmaHumanoid)
                        humanoid[bone] = node;
                }
                ParseVrmaExpressions(vrma, nodes.Count, vrmaExpressionNodes, diagnostics);
                ParseVrmaLookAt(vrma, nodes.Count, out vrmaLookAtNode, out vrmaLookAtOffset, diagnostics);
            }
        }

        // VRMA channels are tagged from the VRMA humanoid map; embedded VRM/glTF animations use
        // the model's own humanoid map when present.
        var humanoidForAnimation = hasVrma ? vrmaHumanoid : humanoid;
        var nodeToHumanoid = new Dictionary<int, HumanoidBone>();
        foreach (var (bone, nodeIdx) in humanoidForAnimation)
            nodeToHumanoid[nodeIdx] = bone;

        var nodeConstraints = ParseNodeConstraints(root, nodes.Count, diagnostics);
        var animations = ParseAnimations(root, reader, nodes, humanoidForAnimation, spec, nodeToHumanoid,
            vrmaExpressionNodes, vrmaLookAtNode, hasVrma, diagnostics);

        var document = new VrmDocument
        {
            Metadata = metadata,
            Nodes = nodes,
            RootNodeIndices = rootNodes,
            Meshes = meshes,
            Skins = skins,
            Materials = materials,
            Textures = textures,
            HumanoidBones = humanoid,
            Expressions = expressions,
            Colliders = colliders,
            SpringBoneChains = springChains,
            LookAt = lookAt,
            Animations = animations,
            NodeConstraints = nodeConstraints,
            FirstPersonMeshAnnotations = firstPersonAnnotations,
            FirstPersonBoneIndex = firstPersonBone,
            FirstPersonBoneOffset = firstPersonOffset,
            Diagnostics = diagnostics,
            VrmaLookAtNodeIndex = vrmaLookAtNode,
            VrmaLookAtOffsetFromHeadBone = vrmaLookAtOffset
        };
        foreach (var clip in document.Animations)
            clip.SourceDocument = document;
        return document;
    }

    private static byte[] TryReadUriBytes(string uri, string? baseDirectory, string context, List<VrmDiagnostic> diagnostics)
    {
        if (string.IsNullOrWhiteSpace(uri)) return [];
        var comma = uri.IndexOf(',');
        if (uri.StartsWith("data:", StringComparison.OrdinalIgnoreCase) && comma >= 0)
        {
            try
            {
                var header = uri[5..comma];
                var payload = uri[(comma + 1)..];
                if (header.Contains(";base64", StringComparison.OrdinalIgnoreCase))
                {
                    if ((long)payload.Length * 3 / 4 > DefaultMaxResourceBytes)
                    {
                        diagnostics.Add(new("resource_too_large", $"{context} data URI exceeds size cap; skipped."));
                        return [];
                    }
                    return Convert.FromBase64String(payload);
                }
                return Encoding.UTF8.GetBytes(Uri.UnescapeDataString(payload));
            }
            catch (FormatException)
            {
                diagnostics.Add(new("invalid_data_uri", $"{context} has malformed data URI payload; skipped."));
                return [];
            }
        }

        if (baseDirectory is null || uri.Contains("://", StringComparison.Ordinal) || Path.IsPathRooted(uri))
        {
            diagnostics.Add(new("external_uri_unsupported", $"{context} references external URI '{uri}'; skipped."));
            return [];
        }

        try
        {
            var root = Path.GetFullPath(baseDirectory);
            if (!root.EndsWith(Path.DirectorySeparatorChar)) root += Path.DirectorySeparatorChar;
            var candidate = Path.GetFullPath(Path.Combine(root, Uri.UnescapeDataString(uri)));
            if (!candidate.StartsWith(root, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            {
                diagnostics.Add(new("external_uri_blocked", $"{context} URI '{uri}' escapes base directory; skipped."));
                return [];
            }
            var info = new FileInfo(candidate);
            if (!info.Exists)
            {
                diagnostics.Add(new("external_uri_missing", $"{context} URI '{uri}' not found; skipped."));
                return [];
            }
            if (info.Length > DefaultMaxResourceBytes)
            {
                diagnostics.Add(new("resource_too_large", $"{context} URI '{uri}' exceeds size cap; skipped."));
                return [];
            }
            return File.ReadAllBytes(candidate);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or UriFormatException)
        {
            diagnostics.Add(new("external_uri_error", $"{context} URI '{uri}' failed to load: {ex.Message}"));
            return [];
        }
    }

    private static List<byte[]> ParseBuffers(JsonElement root, byte[] binChunk, string? baseDirectory, List<VrmDiagnostic> diagnostics)
    {
        var result = new List<byte[]>();
        if (!root.TryGetProperty("buffers", out var arr) || arr.ValueKind != JsonValueKind.Array)
        {
            if (binChunk.Length > 0) result.Add(binChunk);
            return result;
        }

        var idx = 0;
        foreach (var item in arr.EnumerateArray())
        {
            if (item.TryGetProperty("uri", out var uriEl) && uriEl.ValueKind == JsonValueKind.String)
                result.Add(TryReadUriBytes(uriEl.GetString() ?? string.Empty, baseDirectory, $"buffer[{idx}]", diagnostics));
            else if (idx == 0)
                result.Add(binChunk);
            else
                result.Add([]);
            idx++;
        }
        return result;
    }

    private readonly record struct BufferViewInfo(int Buffer, int ByteOffset, int ByteLength, int ByteStride);
    private readonly record struct SparseAccessorInfo(
        int Count,
        int IndicesBufferView,
        int IndicesByteOffset,
        int IndicesComponentType,
        int ValuesBufferView,
        int ValuesByteOffset);
    private readonly record struct AccessorInfo(
        int BufferView,
        int ByteOffset,
        int ComponentType,
        int Count,
        string Type,
        bool Normalized,
        SparseAccessorInfo? Sparse);

    private static List<BufferViewInfo> ParseBufferViews(JsonElement root)
    {
        var list = new List<BufferViewInfo>();
        if (!root.TryGetProperty("bufferViews", out var arr) || arr.ValueKind != JsonValueKind.Array)
            return list;
        foreach (var item in arr.EnumerateArray())
        {
            list.Add(new BufferViewInfo(
                GetInt(item, "buffer", 0),
                GetInt(item, "byteOffset", 0),
                GetInt(item, "byteLength", 0),
                GetInt(item, "byteStride", 0)));
        }
        return list;
    }

    private static List<AccessorInfo> ParseAccessors(JsonElement root)
    {
        var list = new List<AccessorInfo>();
        if (!root.TryGetProperty("accessors", out var arr) || arr.ValueKind != JsonValueKind.Array)
            return list;
        foreach (var item in arr.EnumerateArray())
        {
            SparseAccessorInfo? sparse = null;
            if (item.TryGetProperty("sparse", out var spEl) && spEl.ValueKind == JsonValueKind.Object)
            {
                var spCount = GetInt(spEl, "count", 0);
                if (spCount > 0 &&
                    spEl.TryGetProperty("indices", out var idxEl) && idxEl.ValueKind == JsonValueKind.Object &&
                    spEl.TryGetProperty("values", out var valEl) && valEl.ValueKind == JsonValueKind.Object)
                {
                    sparse = new SparseAccessorInfo(
                        spCount,
                        GetInt(idxEl, "bufferView", -1),
                        GetInt(idxEl, "byteOffset", 0),
                        GetInt(idxEl, "componentType", 5123),
                        GetInt(valEl, "bufferView", -1),
                        GetInt(valEl, "byteOffset", 0));
                }
            }

            list.Add(new AccessorInfo(
                GetInt(item, "bufferView", -1),
                GetInt(item, "byteOffset", 0),
                GetInt(item, "componentType", 5126),
                GetInt(item, "count", 0),
                GetString(item, "type", "SCALAR"),
                GetBool(item, "normalized", false),
                sparse));
        }
        return list;
    }

    private static List<VrmTextureImage> ParseTextures(
        JsonElement root,
        List<byte[]> buffers,
        List<BufferViewInfo> views,
        string? baseDirectory,
        List<VrmDiagnostic> diagnostics)
    {
        var samplers = new List<VrmTextureSampler>();
        if (root.TryGetProperty("samplers", out var sampArr) && sampArr.ValueKind == JsonValueKind.Array)
        {
            foreach (var s in sampArr.EnumerateArray())
            {
                samplers.Add(new VrmTextureSampler(
                    GetInt(s, "wrapS", 10497),
                    GetInt(s, "wrapT", 10497),
                    GetInt(s, "minFilter", 9987),
                    GetInt(s, "magFilter", 9729)));
            }
        }

        var images = new List<VrmTextureImage>();
        if (root.TryGetProperty("images", out var imgArr) && imgArr.ValueKind == JsonValueKind.Array)
        {
            var i = 0;
            foreach (var img in imgArr.EnumerateArray())
            {
                var name = GetString(img, "name", $"image_{i}");
                string? declaredMime = img.TryGetProperty("mimeType", out var mimeEl) && mimeEl.ValueKind == JsonValueKind.String
                    ? mimeEl.GetString()
                    : null;
                string? uri = img.TryGetProperty("uri", out var uriEl) && uriEl.ValueKind == JsonValueKind.String
                    ? uriEl.GetString()
                    : null;
                byte[] bytes = [];

                var bvIndex = GetInt(img, "bufferView", -1);
                if (bvIndex >= 0 && bvIndex < views.Count)
                {
                    var bv = views[bvIndex];
                    if (bv.Buffer >= 0 && bv.Buffer < buffers.Count && bv.ByteOffset >= 0 && bv.ByteLength >= 0)
                    {
                        var buf = buffers[bv.Buffer];
                        if ((long)bv.ByteOffset + bv.ByteLength <= buf.Length)
                            bytes = buf.AsSpan(bv.ByteOffset, bv.ByteLength).ToArray();
                        else
                            diagnostics.Add(new("image_buffer_out_of_range", $"image[{i}] bufferView exceeds buffer length; skipped."));
                    }
                }
                else if (uri is not null)
                {
                    bytes = TryReadUriBytes(uri, baseDirectory, $"image[{i}]", diagnostics);
                }

                var mime = GltfImageMime.Resolve(declaredMime, uri) ?? SniffImageMime(bytes) ?? "image/png";
                images.Add(new VrmTextureImage { Name = name, MimeType = mime, EncodedBytes = bytes, ImageIndex = i });
                i++;
            }
        }

        // Map glTF textures[] -> source image bytes (preserving glTF texture index addressing + sampler).
        if (!root.TryGetProperty("textures", out var texArr) || texArr.ValueKind != JsonValueKind.Array)
            return images;

        var result = new List<VrmTextureImage>();
        var tIdx = 0;
        foreach (var tex in texArr.EnumerateArray())
        {
            var src = GetInt(tex, "source", -1);
            var sampIdx = GetInt(tex, "sampler", -1);
            var sampler = (uint)sampIdx < samplers.Count ? samplers[sampIdx] : new VrmTextureSampler();
            if (src >= 0 && src < images.Count)
            {
                var img = images[src];
                result.Add(new VrmTextureImage
                {
                    Name = img.Name,
                    MimeType = img.MimeType,
                    EncodedBytes = img.EncodedBytes,
                    ImageIndex = img.ImageIndex,
                    Sampler = sampler
                });
            }
            else
            {
                result.Add(new VrmTextureImage { Name = $"empty_tex_{tIdx}", MimeType = "image/png", EncodedBytes = [], ImageIndex = -1, Sampler = sampler });
            }
            tIdx++;
        }
        return result;
    }

    private static string? SniffImageMime(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length >= 8 && bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47) return GltfImageMime.Png;
        if (bytes.Length >= 3 && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF) return GltfImageMime.Jpeg;
        if (bytes.Length >= 12 && bytes[0] == 0xAB && bytes[1] == 0x4B && bytes[2] == 0x54 && bytes[3] == 0x58) return GltfImageMime.Ktx2;
        if (bytes.Length >= 12 && bytes[0] == (byte)'R' && bytes[1] == (byte)'I' && bytes[2] == (byte)'F' && bytes[3] == (byte)'F' &&
            bytes[8] == (byte)'W' && bytes[9] == (byte)'E' && bytes[10] == (byte)'B' && bytes[11] == (byte)'P') return "image/webp";
        return null;
    }

    private static List<VrmMaterial> ParseMaterials(JsonElement root)
    {
        var list = new List<VrmMaterial>();
        if (!root.TryGetProperty("materials", out var arr) || arr.ValueKind != JsonValueKind.Array)
            return list;

        var idx = 0;
        foreach (var mat in arr.EnumerateArray())
        {
            var name = GetString(mat, "name", $"material_{idx}");
            var baseColor = Vector4.One;
            var baseTex = -1;
            var baseTransform = TextureTransformData.Identity;
            var shadeColor = Vector3.One;
            var shadeTex = -1;
            var shadeTransform = TextureTransformData.Identity;
            var normalTex = -1;
            var normalScale = 1f;
            var emissiveTex = -1;
            var emissiveStrength = 1f;
            var matcapFactor = Vector3.Zero;
            var matcapTex = -1;
            var rimColor = Vector3.Zero;
            var rimTex = -1;
            var rimPower = 5.0f;
            var rimLift = 0f;
            var rimLightingMix = 0f;
            var shadingShift = 0f;
            var shadingShiftTex = -1;
            var shadingShiftScale = 1f;
            var shadingToony = 0.9f;
            var giEqualization = 0.9f;
            var outlineMode = MToonOutlineWidthMode.None;
            var outlineWidth = 0f;
            var outlineTex = -1;
            var outlineColor = Vector3.Zero;
            var outlineLightingMix = 0f;
            var uvAnimMaskTex = -1;
            var uvScrollX = 0f;
            var uvScrollY = 0f;
            var uvRotSpeed = 0f;
            var isUnlit = false;
            var isMToon = false;

            if (mat.TryGetProperty("pbrMetallicRoughness", out var pbr) && pbr.ValueKind == JsonValueKind.Object)
            {
                baseColor = GetVec4(pbr, "baseColorFactor", Vector4.One);
                if (pbr.TryGetProperty("baseColorTexture", out var bct) && bct.ValueKind == JsonValueKind.Object)
                {
                    baseTex = GetInt(bct, "index", -1);
                    baseTransform = TextureTransform.ReadTextureInfo(bct);
                }
            }

            if (mat.TryGetProperty("normalTexture", out var nt) && nt.ValueKind == JsonValueKind.Object)
            {
                normalTex = GetInt(nt, "index", -1);
                normalScale = GetFloat(nt, "scale", 1f);
            }
            if (mat.TryGetProperty("emissiveTexture", out var et) && et.ValueKind == JsonValueKind.Object)
                emissiveTex = GetInt(et, "index", -1);

            var emissive = GetVec3(mat, "emissiveFactor", Vector3.Zero);
            var alphaModeStr = GetString(mat, "alphaMode", "OPAQUE");
            var alphaMode = alphaModeStr.ToUpperInvariant() switch
            {
                "MASK" => VrmAlphaMode.Mask,
                "BLEND" => VrmAlphaMode.Blend,
                _ => VrmAlphaMode.Opaque
            };
            var alphaCutoff = GetFloat(mat, "alphaCutoff", 0.5f);
            var doubleSided = GetBool(mat, "doubleSided", false);
            var cullMode = doubleSided ? 0 : 2;
            var transparentWithZWrite = false;
            var renderQueue = -1;

            if (mat.TryGetProperty("extensions", out var exts) && exts.ValueKind == JsonValueKind.Object)
            {
                if (exts.TryGetProperty("KHR_materials_unlit", out _))
                    isUnlit = true;

                if (exts.TryGetProperty("KHR_materials_emissive_strength", out var es) && es.ValueKind == JsonValueKind.Object)
                    emissiveStrength = MathF.Max(0f, GetFloat(es, "emissiveStrength", 1f));

                if (exts.TryGetProperty("VRMC_materials_mtoon", out var mtoon) && mtoon.ValueKind == JsonValueKind.Object)
                {
                    // KHR_materials_unlit is the fallback for implementations without MToon.
                    isUnlit = false;
                    isMToon = true;
                    var rawOutlineMode = GetString(mtoon, "outlineWidthMode", "none");
                    var resolved = MToonRenderSemantics.Resolve(name, new MToonData
                    {
                        TransparentWithZWrite = mtoon.TryGetProperty("transparentWithZWrite", out var tz) && tz.ValueKind is JsonValueKind.True or JsonValueKind.False ? tz.GetBoolean() : null,
                        RenderQueueOffsetNumber = mtoon.TryGetProperty("renderQueueOffsetNumber", out var rq) && rq.ValueKind == JsonValueKind.Number ? GetInt(mtoon, "renderQueueOffsetNumber", 0) : null,
                        OutlineWidthMode = rawOutlineMode,
                        OutlineWidthFactor = GetFloat(mtoon, "outlineWidthFactor", 0f),
                    }, alphaModeStr.ToUpperInvariant(), doubleSided);

                    if (alphaMode == VrmAlphaMode.Blend)
                    {
                        transparentWithZWrite = resolved.TransparentWithZWriteMode == MToonTransparentWithZWriteMode.On;
                        renderQueue = resolved.RenderQueue;
                    }
                    shadeColor = GetVec3(mtoon, "shadeColorFactor", Vector3.One);
                    if (mtoon.TryGetProperty("shadeMultiplyTexture", out var smt) && smt.ValueKind == JsonValueKind.Object)
                    {
                        shadeTex = GetInt(smt, "index", -1);
                        shadeTransform = TextureTransform.ReadTextureInfo(smt);
                    }
                    shadingShift = GetFloat(mtoon, "shadingShiftFactor", 0f);
                    if (mtoon.TryGetProperty("shadingShiftTexture", out var sst) && sst.ValueKind == JsonValueKind.Object)
                    {
                        shadingShiftTex = GetInt(sst, "index", -1);
                        shadingShiftScale = GetFloat(sst, "scale", 1f);
                    }
                    shadingToony = Math.Clamp(GetFloat(mtoon, "shadingToonyFactor", 0.9f), 0f, 1f);
                    giEqualization = Math.Clamp(GetFloat(mtoon, "giEqualizationFactor", 0.9f), 0f, 1f);
                    matcapFactor = GetVec3(mtoon, "matcapFactor", Vector3.Zero);
                    if (mtoon.TryGetProperty("matcapTexture", out var mct) && mct.ValueKind == JsonValueKind.Object)
                        matcapTex = GetInt(mct, "index", -1);

                    // Respect authored (0,0,0) rim color — do NOT replace black with cyan.
                    if (mtoon.TryGetProperty("parametricRimColorFactor", out _))
                        rimColor = GetVec3(mtoon, "parametricRimColorFactor", Vector3.Zero);
                    if (mtoon.TryGetProperty("rimMultiplyTexture", out var rmt) && rmt.ValueKind == JsonValueKind.Object)
                        rimTex = GetInt(rmt, "index", -1);
                    rimPower = MathF.Max(0f, GetFloat(mtoon, "parametricRimFresnelPowerFactor", rimPower));
                    rimLift = GetFloat(mtoon, "parametricRimLiftFactor", 0f);
                    rimLightingMix = Math.Clamp(GetFloat(mtoon, "rimLightingMixFactor", 0f), 0f, 1f);

                    outlineMode = resolved.OutlineWidth.Mode;
                    outlineWidth = outlineMode == MToonOutlineWidthMode.None ? 0f : MathF.Max(0f, GetFloat(mtoon, "outlineWidthFactor", 0f));
                    if (mtoon.TryGetProperty("outlineWidthMultiplyTexture", out var owt) && owt.ValueKind == JsonValueKind.Object)
                        outlineTex = GetInt(owt, "index", -1);
                    if (mtoon.TryGetProperty("outlineColorFactor", out _))
                        outlineColor = GetVec3(mtoon, "outlineColorFactor", Vector3.Zero);
                    outlineLightingMix = Math.Clamp(GetFloat(mtoon, "outlineLightingMixFactor", 0f), 0f, 1f);

                    if (mtoon.TryGetProperty("uvAnimationMaskTexture", out var uamt) && uamt.ValueKind == JsonValueKind.Object)
                        uvAnimMaskTex = GetInt(uamt, "index", -1);
                    uvScrollX = GetFloat(mtoon, "uvAnimationScrollXSpeedFactor", 0f);
                    uvScrollY = GetFloat(mtoon, "uvAnimationScrollYSpeedFactor", 0f);
                    uvRotSpeed = GetFloat(mtoon, "uvAnimationRotationSpeedFactor", 0f);
                }
            }

            list.Add(new VrmMaterial
            {
                Name = name,
                BaseColorFactor = baseColor,
                ShadeColorFactor = shadeColor,
                EmissiveFactor = emissive,
                EmissiveStrength = emissiveStrength,
                MatcapFactor = matcapFactor,
                RimColorFactor = rimColor,
                RimPower = rimPower,
                ParametricRimLiftFactor = rimLift,
                RimLightingMixFactor = rimLightingMix,
                ShadingShiftFactor = shadingShift,
                ShadingShiftTextureScale = shadingShiftScale,
                ShadingToonyFactor = shadingToony,
                GiEqualizationFactor = giEqualization,
                OutlineWidthMode = outlineMode,
                OutlineWidth = outlineWidth,
                OutlineColor = outlineColor,
                OutlineLightingMixFactor = outlineLightingMix,
                BaseColorTextureIndex = baseTex,
                ShadeTextureIndex = shadeTex,
                NormalTextureIndex = normalTex,
                NormalScale = normalScale,
                EmissiveTextureIndex = emissiveTex,
                MatcapTextureIndex = matcapTex,
                RimMultiplyTextureIndex = rimTex,
                ShadingShiftTextureIndex = shadingShiftTex,
                OutlineWidthMultiplyTextureIndex = outlineTex,
                UvAnimationMaskTextureIndex = uvAnimMaskTex,
                UvAnimationScrollXSpeed = uvScrollX,
                UvAnimationScrollYSpeed = uvScrollY,
                UvAnimationRotationSpeed = uvRotSpeed,
                BaseTextureTransform = baseTransform,
                ShadeTextureTransform = shadeTransform,
                AlphaMode = alphaMode,
                AlphaCutoff = alphaCutoff,
                TransparentWithZWrite = transparentWithZWrite,
                RenderQueue = renderQueue,
                DoubleSided = doubleSided,
                CullMode = cullMode,
                IsUnlit = isUnlit,
                IsMToon = isMToon
            });
            idx++;
        }
        return list;
    }

    private static void ApplyVrm0MaterialOverrides(JsonElement vrm0, List<VrmMaterial> materials)
    {
        if (!vrm0.TryGetProperty("materialProperties", out var props) || props.ValueKind != JsonValueKind.Array)
            return;

        var idx = 0;
        foreach (var mp in props.EnumerateArray())
        {
            if (idx >= materials.Count) break;
            var existing = materials[idx];
            var baseColor = existing.BaseColorFactor;
            var shade = existing.ShadeColorFactor;
            var emissive = existing.EmissiveFactor;
            var rim = existing.RimColorFactor;
            var outlineColor = existing.OutlineColor;
            var outlineMode = existing.OutlineWidthMode;
            var outlineWidth = existing.OutlineWidth;
            var outlineLightingMix = existing.OutlineLightingMixFactor;
            var rimPower = existing.RimPower;
            var rimLift = existing.ParametricRimLiftFactor;
            var rimLightingMix = existing.RimLightingMixFactor;
            var shadingShift = existing.ShadingShiftFactor;
            var shadingToony = existing.ShadingToonyFactor;
            var receiveShadowRate = existing.ReceiveShadowRate;
            var shadingGradeRate = existing.ShadingGradeRate;
            var lightColorAtten = existing.LightColorAttenuation;
            var indirectIntensity = existing.IndirectLightIntensity;
            var normalScale = existing.NormalScale;
            var alphaCutoff = existing.AlphaCutoff;
            var cullMode = existing.CullMode;
            var baseTex = existing.BaseColorTextureIndex;
            var shadeTex = existing.ShadeTextureIndex;
            var normalTex = existing.NormalTextureIndex;
            var emissiveTex = existing.EmissiveTextureIndex;
            var matcapTex = existing.MatcapTextureIndex;
            var matcapFactor = existing.MatcapFactor;
            var rimTex = existing.RimMultiplyTextureIndex;
            var outlineTex = existing.OutlineWidthMultiplyTextureIndex;
            var uvMaskTex = existing.UvAnimationMaskTextureIndex;
            var uvScrollX = existing.UvAnimationScrollXSpeed;
            var uvScrollY = existing.UvAnimationScrollYSpeed;
            var uvRotSpeed = existing.UvAnimationRotationSpeed;

            var shader = GetString(mp, "shader", "");
            var alphaMode = existing.AlphaMode;
            var isUnlit = existing.IsUnlit;
            var isMToon = existing.IsMToon || shader == "VRM/MToon";
            var transparentWithZWrite = shader == "VRM/UnlitTransparentZWrite";
            switch (shader)
            {
                case "VRM/UnlitTexture":
                    isUnlit = true;
                    alphaMode = VrmAlphaMode.Opaque;
                    break;
                case "VRM/UnlitCutout":
                    isUnlit = true;
                    alphaMode = VrmAlphaMode.Mask;
                    break;
                case "VRM/UnlitTransparent":
                    isUnlit = true;
                    alphaMode = VrmAlphaMode.Blend;
                    break;
                case "VRM/UnlitTransparentZWrite":
                    isUnlit = true;
                    alphaMode = VrmAlphaMode.Blend;
                    transparentWithZWrite = true;
                    break;
                case "VRM/MToon":
                    isUnlit = false;
                    break;
            }

            if (mp.TryGetProperty("textureProperties", out var tex) && tex.ValueKind == JsonValueKind.Object)
            {
                baseTex = GetInt(tex, "_MainTex", baseTex);
                shadeTex = GetInt(tex, "_ShadeTexture", shadeTex);
                normalTex = GetInt(tex, "_BumpMap", normalTex);
                emissiveTex = GetInt(tex, "_EmissionMap", emissiveTex);
                if (tex.TryGetProperty("_SphereAdd", out _))
                {
                    matcapTex = GetInt(tex, "_SphereAdd", matcapTex);
                    if (matcapTex >= 0 && matcapFactor == Vector3.Zero) matcapFactor = Vector3.One;
                }
                rimTex = GetInt(tex, "_RimTexture", rimTex);
                outlineTex = GetInt(tex, "_OutlineWidthTexture", outlineTex);
                uvMaskTex = GetInt(tex, "_UvAnimMaskTexture", uvMaskTex);
            }

            if (mp.TryGetProperty("vectorProperties", out var vecs) && vecs.ValueKind == JsonValueKind.Object)
            {
                if (vecs.TryGetProperty("_Color", out _))
                    baseColor = GetVec4(vecs, "_Color", baseColor);
                if (vecs.TryGetProperty("_ShadeColor", out _))
                    shade = GetVec3(vecs, "_ShadeColor", shade);
                if (vecs.TryGetProperty("_EmissionColor", out _))
                    emissive = GetVec3(vecs, "_EmissionColor", emissive);
                if (vecs.TryGetProperty("_RimColor", out _))
                    rim = GetVec3(vecs, "_RimColor", Vector3.Zero); // Respect explicit black (0,0,0)
                if (vecs.TryGetProperty("_OutlineColor", out _))
                    outlineColor = GetVec3(vecs, "_OutlineColor", outlineColor);
            }

            if (mp.TryGetProperty("floatProperties", out var floats) && floats.ValueKind == JsonValueKind.Object)
            {
                if (shader == "VRM/MToon")
                {
                    // VRM 0.x: 0 = Opaque, 1 = Cutout (Mask), 2 = Transparent, 3 = TransparentWithZWrite.
                    var mode = GetFloat(floats, "_BlendMode", -1f);
                    alphaMode = mode switch
                    {
                        0f => VrmAlphaMode.Opaque,
                        1f => VrmAlphaMode.Mask,
                        2f or 3f => VrmAlphaMode.Blend,
                        _ => alphaMode
                    };
                    transparentWithZWrite = alphaMode == VrmAlphaMode.Blend &&
                        GetFloat(floats, "_ZWrite", mode == 3f ? 1f : 0f) > .5f;
                }
                if (floats.TryGetProperty("_Cutoff", out _))
                    alphaCutoff = Math.Clamp(GetFloat(floats, "_Cutoff", alphaCutoff), 0f, 1f);
                if (floats.TryGetProperty("_CullMode", out _))
                    cullMode = (int)Math.Clamp(MathF.Round(GetFloat(floats, "_CullMode", cullMode)), 0f, 2f);
                if (floats.TryGetProperty("_BumpScale", out _))
                    normalScale = GetFloat(floats, "_BumpScale", normalScale);
                if (floats.TryGetProperty("_ShadeShift", out _))
                    shadingShift = GetFloat(floats, "_ShadeShift", shadingShift);
                if (floats.TryGetProperty("_ShadeToony", out _))
                    shadingToony = Math.Clamp(GetFloat(floats, "_ShadeToony", shadingToony), 0f, 1f);
                if (floats.TryGetProperty("_ReceiveShadowRate", out _))
                    receiveShadowRate = Math.Clamp(GetFloat(floats, "_ReceiveShadowRate", receiveShadowRate), 0f, 1f);
                if (floats.TryGetProperty("_ShadingGradeRate", out _))
                    shadingGradeRate = Math.Clamp(GetFloat(floats, "_ShadingGradeRate", shadingGradeRate), 0f, 1f);
                if (floats.TryGetProperty("_LightColorAttenuation", out _))
                    lightColorAtten = Math.Clamp(GetFloat(floats, "_LightColorAttenuation", lightColorAtten), 0f, 1f);
                if (floats.TryGetProperty("_IndirectLightIntensity", out _))
                    indirectIntensity = Math.Clamp(GetFloat(floats, "_IndirectLightIntensity", indirectIntensity), 0f, 1f);
                if (floats.TryGetProperty("_RimFresnelPower", out _))
                    rimPower = MathF.Max(0f, GetFloat(floats, "_RimFresnelPower", rimPower));
                if (floats.TryGetProperty("_RimLift", out _))
                    rimLift = GetFloat(floats, "_RimLift", rimLift);
                if (floats.TryGetProperty("_RimLightingMix", out _))
                    rimLightingMix = Math.Clamp(GetFloat(floats, "_RimLightingMix", rimLightingMix), 0f, 1f);
                if (floats.TryGetProperty("_OutlineLightingMix", out _))
                    outlineLightingMix = Math.Clamp(GetFloat(floats, "_OutlineLightingMix", outlineLightingMix), 0f, 1f);
                if (floats.TryGetProperty("_UvAnimScrollX", out _))
                    uvScrollX = GetFloat(floats, "_UvAnimScrollX", uvScrollX);
                if (floats.TryGetProperty("_UvAnimScrollY", out _))
                    uvScrollY = GetFloat(floats, "_UvAnimScrollY", uvScrollY);
                if (floats.TryGetProperty("_UvAnimRotation", out _))
                    uvRotSpeed = GetFloat(floats, "_UvAnimRotation", uvRotSpeed);

                if (isMToon)
                {
                    var rawOutlineMode = (int)MathF.Round(GetFloat(floats, "_OutlineWidthMode", 0f));
                    outlineMode = rawOutlineMode switch
                    {
                        1 => MToonOutlineWidthMode.WorldCoordinates,
                        2 => MToonOutlineWidthMode.ScreenCoordinates,
                        _ => MToonOutlineWidthMode.None
                    };
                    var converted = MToonOutlineWidth.FromVrm0(outlineMode, MathF.Max(0f, GetFloat(floats, "_OutlineWidth", 0f)));
                    outlineWidth = converted.Factor;
                }
            }

            materials[idx] = new VrmMaterial
            {
                Name = existing.Name,
                BaseColorFactor = baseColor,
                ShadeColorFactor = shade,
                EmissiveFactor = emissive,
                EmissiveStrength = existing.EmissiveStrength,
                MatcapFactor = matcapFactor,
                RimColorFactor = rim,
                RimPower = rimPower,
                ParametricRimLiftFactor = rimLift,
                RimLightingMixFactor = rimLightingMix,
                ShadingShiftFactor = shadingShift,
                ShadingShiftTextureScale = existing.ShadingShiftTextureScale,
                ShadingToonyFactor = shadingToony,
                GiEqualizationFactor = existing.GiEqualizationFactor,
                OutlineWidthMode = outlineMode,
                OutlineWidth = outlineWidth,
                OutlineColor = outlineColor,
                OutlineLightingMixFactor = outlineLightingMix,
                BaseColorTextureIndex = baseTex,
                ShadeTextureIndex = shadeTex,
                NormalTextureIndex = normalTex,
                NormalScale = normalScale,
                EmissiveTextureIndex = emissiveTex,
                MatcapTextureIndex = matcapTex,
                RimMultiplyTextureIndex = rimTex,
                ShadingShiftTextureIndex = existing.ShadingShiftTextureIndex,
                OutlineWidthMultiplyTextureIndex = outlineTex,
                UvAnimationMaskTextureIndex = uvMaskTex,
                UvAnimationScrollXSpeed = uvScrollX,
                UvAnimationScrollYSpeed = uvScrollY,
                UvAnimationRotationSpeed = uvRotSpeed,
                BaseTextureTransform = existing.BaseTextureTransform,
                ShadeTextureTransform = existing.ShadeTextureTransform,
                AlphaMode = alphaMode,
                AlphaCutoff = alphaCutoff,
                TransparentWithZWrite = transparentWithZWrite,
                RenderQueue = alphaMode == VrmAlphaMode.Blend ? GetInt(mp, "renderQueue", -1) : -1,
                DoubleSided = cullMode == 0,
                CullMode = cullMode,
                IsUnlit = isUnlit,
                IsMToon = isMToon,
                ReceiveShadowRate = receiveShadowRate,
                ShadingGradeRate = shadingGradeRate,
                LightColorAttenuation = lightColorAtten,
                IndirectLightIntensity = indirectIntensity
            };
            idx++;
        }
    }

    private static List<VrmMesh> ParseMeshes(JsonElement root, AccessorReader reader, List<VrmDiagnostic> diagnostics)
    {
        var result = new List<VrmMesh>();
        if (!root.TryGetProperty("meshes", out var arr) || arr.ValueKind != JsonValueKind.Array)
            return result;

        var mIdx = 0;
        foreach (var meshEl in arr.EnumerateArray())
        {
            var name = GetString(meshEl, "name", $"mesh_{mIdx}");
            var defaultWeights = GetFloatArray(meshEl, "weights");
            string[] targetNames = [];
            if (meshEl.TryGetProperty("extras", out var extras) &&
                extras.ValueKind == JsonValueKind.Object &&
                extras.TryGetProperty("targetNames", out var tn) &&
                tn.ValueKind == JsonValueKind.Array)
            {
                targetNames = tn.EnumerateArray().Select(e => e.ValueKind == JsonValueKind.String ? e.GetString() ?? string.Empty : string.Empty).ToArray();
            }

            var primitives = new List<VrmPrimitive>();
            if (meshEl.TryGetProperty("primitives", out var primArr) && primArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var primEl in primArr.EnumerateArray())
                {
                    if (!primEl.TryGetProperty("attributes", out var attrs) || attrs.ValueKind != JsonValueKind.Object)
                        continue;

                    var mode = GetInt(primEl, "mode", 4);
                    if (mode != 4)
                    {
                        diagnostics.Add(new("unsupported_primitive_mode",
                            $"Mesh '{name}' primitive uses glTF mode {mode} (only TRIANGLES=4 is fully rasterized).",
                            VrmDiagnosticLevel.Info));
                    }

                    var posAcc = GetInt(attrs, "POSITION", -1);
                    if (posAcc < 0) continue;

                    var positions = reader.ReadVec3(posAcc);
                    var vCount = positions.Length;
                    if (vCount == 0) continue;

                    var indicesAcc = GetInt(primEl, "indices", -1);
                    uint[] indices;
                    if (indicesAcc >= 0)
                    {
                        indices = reader.ReadIndices(indicesAcc);
                        for (var i = 0; i < indices.Length; i++)
                        {
                            if (indices[i] >= (uint)vCount)
                            {
                                diagnostics.Add(new("mesh_index_out_of_range",
                                    $"Mesh '{name}' primitive has index {indices[i]} >= vertex count {vCount}; clamped to 0."));
                                indices[i] = 0;
                            }
                        }
                    }
                    else
                    {
                        indices = new uint[vCount];
                        for (uint i = 0; i < (uint)vCount; i++) indices[i] = i;
                    }

                    var normAcc = GetInt(attrs, "NORMAL", -1);
                    var normals = normAcc >= 0 ? FitLength(reader.ReadVec3(normAcc), vCount, Vector3.UnitY)
                        : mode == 4 ? ComputeSmoothNormals(positions, indices) : new Vector3[vCount];

                    var tanAcc = GetInt(attrs, "TANGENT", -1);
                    var tangents = tanAcc >= 0 ? FitLength(reader.ReadVec4(tanAcc), vCount, new Vector4(1f, 0f, 0f, 1f)) : null;

                    var uvAcc = GetInt(attrs, "TEXCOORD_0", -1);
                    var texCoords = uvAcc >= 0 ? FitLength(reader.ReadVec2(uvAcc), vCount, Vector2.Zero) : new Vector2[vCount];

                    var uv1Acc = GetInt(attrs, "TEXCOORD_1", -1);
                    var texCoords1 = uv1Acc >= 0 ? FitLength(reader.ReadVec2(uv1Acc), vCount, Vector2.Zero) : null;

                    var colAcc = GetInt(attrs, "COLOR_0", -1);
                    var colors = colAcc >= 0 ? FitLength(reader.ReadColorVec4(colAcc), vCount, Vector4.One) : null;

                    var jointAcc = GetInt(attrs, "JOINTS_0", -1);
                    var weightAcc = GetInt(attrs, "WEIGHTS_0", -1);
                    var jointIndices = new ushort[vCount * 4];
                    if (jointAcc >= 0)
                    {
                        var readJoints = reader.ReadJoints4(jointAcc);
                        Array.Copy(readJoints, jointIndices, Math.Min(readJoints.Length, jointIndices.Length));
                    }
                    Vector4[] jointWeights;
                    if (weightAcc >= 0)
                    {
                        jointWeights = FitLength(reader.ReadVec4(weightAcc), vCount, new Vector4(1f, 0f, 0f, 0f));
                        for (var i = 0; i < jointWeights.Length; i++)
                        {
                            var w = Vector4.Max(jointWeights[i], Vector4.Zero);
                            var sum = w.X + w.Y + w.Z + w.W;
                            jointWeights[i] = sum > 1e-6f && float.IsFinite(sum) ? w / sum : new Vector4(1f, 0f, 0f, 0f);
                        }
                    }
                    else
                    {
                        jointWeights = new Vector4[vCount];
                        for (var i = 0; i < vCount; i++) jointWeights[i] = new Vector4(1f, 0f, 0f, 0f);
                    }

                    var morphTargets = new List<VrmMorphTarget>();
                    if (primEl.TryGetProperty("targets", out var targetsEl) && targetsEl.ValueKind == JsonValueKind.Array)
                    {
                        var tIdx = 0;
                        foreach (var target in targetsEl.EnumerateArray())
                        {
                            var tPosAcc = GetInt(target, "POSITION", -1);
                            var tNormAcc = GetInt(target, "NORMAL", -1);
                            var tTanAcc = GetInt(target, "TANGENT", -1);
                            var tPos = tPosAcc >= 0 ? FitLength(reader.ReadVec3(tPosAcc), vCount, Vector3.Zero) : new Vector3[vCount];
                            var tNorm = tNormAcc >= 0 ? FitLength(reader.ReadVec3(tNormAcc), vCount, Vector3.Zero) : null;
                            var tTan = tTanAcc >= 0 ? FitLength(reader.ReadVec3(tTanAcc), vCount, Vector3.Zero) : null;
                            var tName = tIdx < targetNames.Length ? targetNames[tIdx] : $"target_{tIdx}";
                            morphTargets.Add(new VrmMorphTarget
                            {
                                Name = tName,
                                PositionDeltas = tPos,
                                NormalDeltas = tNorm,
                                TangentDeltas = tTan
                            });
                            tIdx++;
                        }
                    }

                    primitives.Add(new VrmPrimitive
                    {
                        Positions = positions,
                        Normals = normals,
                        TexCoords = texCoords,
                        TexCoords1 = texCoords1,
                        Tangents = tangents,
                        Colors = colors,
                        JointIndices = jointIndices,
                        JointWeights = jointWeights,
                        Indices = indices,
                        TopologyMode = mode,
                        MaterialIndex = GetInt(primEl, "material", -1),
                        MorphTargets = morphTargets
                    });
                }
            }

            result.Add(new VrmMesh
            {
                Name = name,
                Primitives = primitives,
                DefaultMorphWeights = defaultWeights
            });
            mIdx++;
        }

        return result;
    }

    private static T[] FitLength<T>(T[] source, int length, T fill)
    {
        if (source.Length == length) return source;
        var result = new T[length];
        var copy = Math.Min(source.Length, length);
        Array.Copy(source, result, copy);
        for (var i = copy; i < length; i++) result[i] = fill;
        return result;
    }

    private static List<VrmNode> ParseNodes(JsonElement root, List<VrmDiagnostic> diagnostics)
    {
        var nodes = new List<VrmNode>();
        if (!root.TryGetProperty("nodes", out var arr) || arr.ValueKind != JsonValueKind.Array)
            return nodes;

        var idx = 0;
        foreach (var nodeEl in arr.EnumerateArray())
        {
            var translation = Vector3.Zero;
            var rotation = Quaternion.Identity;
            var scale = Vector3.One;

            if (nodeEl.TryGetProperty("matrix", out var matEl) && matEl.ValueKind == JsonValueKind.Array)
            {
                var m = ReadMatrixFromJsonArray(matEl);
                if (Matrix4x4.Decompose(m, out var ds, out var dr, out var dt) && VrmMath.IsFinite(dt) && VrmMath.IsFinite(ds))
                {
                    translation = dt;
                    rotation = VrmMath.SafeNormalize(dr);
                    scale = ds;
                }
                else
                {
                    diagnostics.Add(new("node_matrix_decompose_failed",
                        $"Node {idx} matrix could not be cleanly decomposed into TRS; using orthonormal basis.",
                        VrmDiagnosticLevel.Warning, idx));
                    translation = VrmMath.ExtractTranslation(m);
                    rotation = VrmMath.ExtractRotation(m);
                    scale = VrmMath.ExtractLossyScale(m);
                }
            }
            else
            {
                translation = GetVec3(nodeEl, "translation", Vector3.Zero);
                var rot = GetVec4(nodeEl, "rotation", new Vector4(0f, 0f, 0f, 1f));
                rotation = VrmMath.SafeNormalize(new Quaternion(rot.X, rot.Y, rot.Z, rot.W));
                scale = GetVec3(nodeEl, "scale", Vector3.One);
            }

            var children = GetIntArray(nodeEl, "children");
            nodes.Add(new VrmNode
            {
                Index = idx,
                Name = GetString(nodeEl, "name", $"node_{idx}"),
                Children = children,
                LocalTranslation = translation,
                LocalRotation = rotation,
                LocalScale = scale,
                MeshIndex = GetInt(nodeEl, "mesh", -1),
                SkinIndex = GetInt(nodeEl, "skin", -1)
            });
            idx++;
        }

        for (var i = 0; i < nodes.Count; i++)
        {
            foreach (var child in nodes[i].Children)
            {
                if (child >= 0 && child < nodes.Count)
                {
                    if (nodes[child].ParentIndex >= 0 && nodes[child].ParentIndex != i)
                        diagnostics.Add(new("node_multiple_parents", $"Node {child} is referenced as child of both {nodes[child].ParentIndex} and {i}.", VrmDiagnosticLevel.Warning, child));
                    nodes[child].ParentIndex = i;
                }
            }
        }

        return nodes;
    }

    private static int[] ParseSceneRoots(JsonElement root, List<VrmNode> nodes)
    {
        var defaultScene = GetInt(root, "scene", 0);
        if (root.TryGetProperty("scenes", out var scenes) && scenes.ValueKind == JsonValueKind.Array)
        {
            var i = 0;
            foreach (var scene in scenes.EnumerateArray())
            {
                if (i == defaultScene)
                {
                    var roots = GetIntArray(scene, "nodes");
                    if (roots.Length > 0) return roots;
                }
                i++;
            }
        }

        var orphanRoots = new List<int>();
        for (var i = 0; i < nodes.Count; i++)
        {
            if (nodes[i].ParentIndex < 0) orphanRoots.Add(i);
        }
        return orphanRoots.ToArray();
    }

    private static List<VrmSkin> ParseSkins(JsonElement root, AccessorReader reader, int nodeCount, List<VrmDiagnostic> diagnostics)
    {
        var skins = new List<VrmSkin>();
        if (!root.TryGetProperty("skins", out var arr) || arr.ValueKind != JsonValueKind.Array)
            return skins;

        var idx = 0;
        foreach (var skinEl in arr.EnumerateArray())
        {
            var joints = GetIntArray(skinEl, "joints");
            foreach (var j in joints)
            {
                if ((uint)j >= (uint)nodeCount)
                    diagnostics.Add(new("skin_joint_out_of_range", $"Skin {idx} references joint node {j} outside {nodeCount} nodes."));
            }
            var ibmAcc = GetInt(skinEl, "inverseBindMatrices", -1);
            Matrix4x4[] ibms;
            if (ibmAcc >= 0)
            {
                var readIbms = reader.ReadMat4(ibmAcc);
                if (readIbms.Length != joints.Length)
                {
                    diagnostics.Add(new("skin_ibm_count_mismatch", $"Skin {idx} has {readIbms.Length} inverseBindMatrices for {joints.Length} joints."));
                    ibms = FitLength(readIbms, joints.Length, Matrix4x4.Identity);
                }
                else
                {
                    ibms = readIbms;
                }
            }
            else
            {
                ibms = new Matrix4x4[joints.Length];
                Array.Fill(ibms, Matrix4x4.Identity);
            }

            skins.Add(new VrmSkin
            {
                Name = GetString(skinEl, "name", $"skin_{idx}"),
                SkeletonRootNodeIndex = GetInt(skinEl, "skeleton", joints.Length > 0 ? joints[0] : -1),
                JointNodeIndices = joints,
                InverseBindMatrices = ibms
            });
            idx++;
        }
        return skins;
    }

    private static VrmMetadata ParseVrm0Metadata(JsonElement vrm0)
    {
        if (!vrm0.TryGetProperty("meta", out var meta) || meta.ValueKind != JsonValueKind.Object)
            return new VrmMetadata("Untitled", string.Empty, string.Empty, string.Empty, VrmSpecVersion.Vrm0);

        var title = GetString(meta, "title", "Untitled");
        var version = GetString(meta, "version", string.Empty);
        var author = GetString(meta, "author", string.Empty);
        var rawLicense = GetString(meta, "licenseName", string.Empty);
        var otherLicenseUrl = GetString(meta, "otherLicenseUrl", string.Empty);
        var reference = GetString(meta, "reference", string.Empty);
        return new VrmMetadata(title, version, author, rawLicense, VrmSpecVersion.Vrm0)
        {
            ThumbnailImageIndex = GetInt(meta, "texture", -1),
            Authors = string.IsNullOrWhiteSpace(author) ? [] : [author],
            ContactInformation = GetString(meta, "contactInformation", string.Empty),
            References = string.IsNullOrWhiteSpace(reference) ? [] : [reference],
            AvatarPermission = GetString(meta, "allowedUserName", string.Empty),
            AllowExcessivelyViolentUsage = GetString(meta, "violentUssageName", GetString(meta, "violentUsageName", string.Empty)),
            AllowExcessivelySexualUsage = GetString(meta, "sexualUssageName", GetString(meta, "sexualUsageName", string.Empty)),
            CommercialUsage = GetString(meta, "commercialUssageName", GetString(meta, "commercialUsageName", string.Empty)),
            OtherPermissionUrl = GetString(meta, "otherPermissionUrl", string.Empty),
            RawLicenseName = rawLicense,
            LicenseUrl = otherLicenseUrl,
            OtherLicenseUrl = otherLicenseUrl
        };
    }

    private static VrmMetadata ParseVrm1Metadata(JsonElement vrm1)
    {
        if (!vrm1.TryGetProperty("meta", out var meta) || meta.ValueKind != JsonValueKind.Object)
            return new VrmMetadata("Untitled", string.Empty, string.Empty, string.Empty, VrmSpecVersion.Vrm1);

        var title = GetString(meta, "name", "Untitled");
        var version = GetString(meta, "version", string.Empty);
        var authors = GetStringArray(meta, "authors");
        var author = string.Join(", ", authors);
        var licenseUrl = GetString(meta, "licenseUrl", string.Empty);
        var commercial = GetString(meta, "commercialUsage", string.Empty);
        var license = !string.IsNullOrWhiteSpace(licenseUrl) ? licenseUrl : commercial;
        return new VrmMetadata(title, version, author, license, VrmSpecVersion.Vrm1)
        {
            ThumbnailImageIndex = GetInt(meta, "thumbnailImage", -1),
            Authors = authors,
            CopyrightInformation = GetString(meta, "copyrightInformation", string.Empty),
            ContactInformation = GetString(meta, "contactInformation", string.Empty),
            References = GetStringArray(meta, "references"),
            ThirdPartyLicenses = GetString(meta, "thirdPartyLicenses", string.Empty),
            AvatarPermission = GetString(meta, "avatarPermission", string.Empty),
            AllowExcessivelyViolentUsage = GetBoolOrString(meta, "allowExcessivelyViolentUsage"),
            AllowExcessivelySexualUsage = GetBoolOrString(meta, "allowExcessivelySexualUsage"),
            CommercialUsage = commercial,
            AllowPoliticalOrReligiousUsage = GetBoolOrString(meta, "allowPoliticalOrReligiousUsage"),
            AllowAntisocialOrHateUsage = GetBoolOrString(meta, "allowAntisocialOrHateUsage"),
            CreditNotation = GetString(meta, "creditNotation", string.Empty),
            AllowRedistribution = GetBoolOrString(meta, "allowRedistribution"),
            Modification = GetString(meta, "modification", string.Empty),
            LicenseUrl = licenseUrl,
            OtherLicenseUrl = GetString(meta, "otherLicenseUrl", string.Empty)
        };
    }

    private static string[] GetStringArray(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out var arr) || arr.ValueKind != JsonValueKind.Array) return [];
        var list = new List<string>();
        foreach (var item in arr.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String)
            {
                var s = item.GetString();
                if (!string.IsNullOrWhiteSpace(s)) list.Add(s);
            }
        }
        return list.ToArray();
    }

    private static string GetBoolOrString(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out var v)) return string.Empty;
        return v.ValueKind switch
        {
            JsonValueKind.True => "Allow",
            JsonValueKind.False => "Disallow",
            JsonValueKind.String => v.GetString() ?? string.Empty,
            _ => string.Empty
        };
    }

    private static void ParseVrm0Humanoid(JsonElement vrm0, Dictionary<HumanoidBone, int> map, int nodeCount, List<VrmDiagnostic> diagnostics)
    {
        if (!vrm0.TryGetProperty("humanoid", out var h) || !h.TryGetProperty("humanBones", out var bones) || bones.ValueKind != JsonValueKind.Array)
            return;
        foreach (var entry in bones.EnumerateArray())
        {
            var boneName = GetString(entry, "bone", string.Empty);
            var node = GetInt(entry, "node", -1);
            if (!TryParseVrm0HumanoidBone(boneName, out var bone))
            {
                diagnostics.Add(new VrmDiagnostic("vrm0_unknown_humanoid_bone",
                    $"VRM 0.x humanoid bone '{boneName}' is not recognized; entry skipped.", VrmDiagnosticLevel.Warning, node));
                continue;
            }

            if (node < 0 || node >= nodeCount)
            {
                diagnostics.Add(new VrmDiagnostic("vrm0_humanoid_node_out_of_range",
                    $"VRM 0.x humanoid bone '{boneName}' references node {node}, outside the {nodeCount} node(s) of the document; entry skipped.",
                    VrmDiagnosticLevel.Warning, node));
                continue;
            }

            if (map.TryGetValue(bone, out var previous) && previous != node)
            {
                diagnostics.Add(new VrmDiagnostic("vrm0_duplicate_humanoid_bone",
                    $"VRM 0.x humanoid bone '{bone}' was mapped to both node {previous} and node {node}; the last entry wins.",
                    VrmDiagnosticLevel.Warning, node));
            }
            map[bone] = node;
        }
    }

    private static bool TryParseVrm0HumanoidBone(string name, out HumanoidBone bone) =>
        HumanoidBoneNames.TryParseVrm0(name, out bone);

    private static void ParseVrm1Humanoid(JsonElement vrm1, Dictionary<HumanoidBone, int> map, int nodeCount, List<VrmDiagnostic> diagnostics) =>
        ParseVrm1HumanoidCore(vrm1, map, nodeCount, diagnostics, "vrm1");

    private static void ParseVrm1HumanoidCore(
        JsonElement vrm1,
        Dictionary<HumanoidBone, int> map,
        int nodeCount,
        List<VrmDiagnostic> diagnostics,
        string sourceLabel)
    {
        if (!vrm1.TryGetProperty("humanoid", out var h) || !h.TryGetProperty("humanBones", out var bones) || bones.ValueKind != JsonValueKind.Object)
            return;
        foreach (var prop in bones.EnumerateObject())
        {
            var node = GetInt(prop.Value, "node", -1);
            if (!HumanoidBoneNames.TryParse(prop.Name, out var bone))
            {
                diagnostics.Add(new VrmDiagnostic($"{sourceLabel}_unknown_humanoid_bone",
                    $"Humanoid bone '{prop.Name}' is not recognized; entry skipped.", VrmDiagnosticLevel.Warning, node));
                continue;
            }

            if (node < 0 || node >= nodeCount)
            {
                diagnostics.Add(new VrmDiagnostic($"{sourceLabel}_humanoid_node_out_of_range",
                    $"Humanoid bone '{prop.Name}' references node {node}, outside the {nodeCount} node(s) of the document; entry skipped.",
                    VrmDiagnosticLevel.Warning, node));
                continue;
            }

            if (map.TryGetValue(bone, out var previous) && previous != node)
            {
                diagnostics.Add(new VrmDiagnostic($"{sourceLabel}_duplicate_humanoid_bone",
                    $"Humanoid bone '{bone}' was mapped to both node {previous} and node {node}; the last entry wins.",
                    VrmDiagnosticLevel.Warning, node));
            }
            map[bone] = node;
        }
    }

    private static void ParseVrm0Expressions(
        JsonElement vrm0,
        List<VrmMesh> meshes,
        List<VrmMaterial> materials,
        Dictionary<string, VrmExpression> map,
        List<VrmDiagnostic> diagnostics)
    {
        if (!vrm0.TryGetProperty("blendShapeMaster", out var bsm) ||
            !bsm.TryGetProperty("blendShapeGroups", out var groups) ||
            groups.ValueKind != JsonValueKind.Array)
            return;

        var matIndexByName = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < materials.Count; i++)
            matIndexByName.TryAdd(materials[i].Name, i);

        foreach (var group in groups.EnumerateArray())
        {
            var preset = GetString(group, "presetName", string.Empty);
            var groupName = GetString(group, "name", string.Empty);
            var rawName = string.Empty;
            if (!string.IsNullOrWhiteSpace(preset) && !preset.Equals("unknown", StringComparison.OrdinalIgnoreCase))
            {
                var normalized = NormalizeVrm0PresetName(preset);
                if (string.IsNullOrEmpty(normalized))
                {
                    diagnostics.Add(new VrmDiagnostic("vrm0_unknown_expression_preset",
                        $"VRM 0.x expression preset '{preset}' is not a standard preset; group name '{groupName}' is used as a custom key.",
                        VrmDiagnosticLevel.Info));
                }
                rawName = string.IsNullOrEmpty(normalized) ? groupName : normalized;
            }
            else
            {
                rawName = groupName;
            }

            if (string.IsNullOrWhiteSpace(rawName)) continue;
            if (map.ContainsKey(rawName))
            {
                diagnostics.Add(new VrmDiagnostic("vrm0_duplicate_expression",
                    $"VRM 0.x expression key '{rawName}' is declared more than once; the last group wins.",
                    VrmDiagnosticLevel.Warning));
            }

            var bindings = new List<VrmMorphBinding>();
            if (group.TryGetProperty("binds", out var binds) && binds.ValueKind == JsonValueKind.Array)
            {
                var bindIndex = 0;
                foreach (var bind in binds.EnumerateArray())
                {
                    var meshIdx = GetInt(bind, "mesh", -1);
                    var morphIdx = GetInt(bind, "index", -1);
                    var weight = GetFloat(bind, "weight", 100f) / 100f;
                    if (meshIdx >= 0 && morphIdx >= 0)
                    {
                        if (!IsValidMorphTarget(meshes, meshIdx, morphIdx))
                        {
                            diagnostics.Add(new VrmDiagnostic("vrm0_morph_binding_out_of_range",
                                $"VRM 0.x expression '{rawName}' bind #{bindIndex} references mesh {meshIdx} morph target {morphIdx}, which does not exist; bind skipped."));
                        }
                        else
                        {
                            bindings.Add(new VrmMorphBinding(meshIdx, morphIdx, Math.Clamp(weight, 0f, 1f)));
                        }
                    }
                    bindIndex++;
                }
            }

            var matBindings = new List<VrmMaterialBinding>();
            if (group.TryGetProperty("materialValues", out var mvArr) && mvArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var mv in mvArr.EnumerateArray())
                {
                    var matName = GetString(mv, "materialName", string.Empty);
                    var propName = GetString(mv, "propertyName", string.Empty);
                    if (!matIndexByName.TryGetValue(matName, out var matIdx)) continue;
                    var tv = GetFloatArray(mv, "targetValue");
                    if (propName is "_MainTex_ST" or "_MainTex_ST_S" or "_MainTex_ST_T")
                    {
                        if (tv.Length >= 4)
                        {
                            var (s, o) = TextureTransform.VerticalFlipScaleOffset(new(tv[0], tv[1]), new(tv[2], tv[3]));
                            matBindings.Add(new(matIdx, VrmMaterialChannel.TextureTransform, new(s, o.X, o.Y)));
                        }
                        continue;
                    }
                    VrmMaterialChannel? ch = propName switch
                    {
                        "_Color" => VrmMaterialChannel.Color,
                        "_EmissionColor" => VrmMaterialChannel.EmissionColor,
                        "_ShadeColor" => VrmMaterialChannel.ShadeColor,
                        "_RimColor" => VrmMaterialChannel.RimColor,
                        "_OutlineColor" => VrmMaterialChannel.OutlineColor,
                        _ => null
                    };
                    if (ch is { } channel && tv.Length >= 3)
                    {
                        var val = new Vector4(tv[0], tv[1], tv[2], tv.Length >= 4 ? tv[3] : 1f);
                        if (float.IsFinite(val.LengthSquared()))
                            matBindings.Add(new(matIdx, channel, val));
                    }
                }
            }

            map[rawName] = new VrmExpression
            {
                Name = rawName,
                IsBinary = GetBool(group, "isBinary", false),
                MorphBindings = bindings,
                MaterialBindings = matBindings
            };
        }
    }

    private static bool IsValidMorphTarget(List<VrmMesh> meshes, int meshIndex, int morphIndex)
    {
        if (meshIndex < 0 || meshIndex >= meshes.Count || morphIndex < 0) return false;
        var maxTargets = 0;
        foreach (var primitive in meshes[meshIndex].Primitives)
            maxTargets = Math.Max(maxTargets, primitive.MorphTargets.Count);
        return morphIndex < maxTargets;
    }

    private static void ParseVrm1Expressions(
        JsonElement vrm1,
        List<VrmNode> nodes,
        List<VrmMesh> meshes,
        int materialCount,
        Dictionary<string, VrmExpression> map,
        List<VrmDiagnostic> diagnostics)
    {
        if (!vrm1.TryGetProperty("expressions", out var exprs) || exprs.ValueKind != JsonValueKind.Object)
            return;

        ParseExpressionBucket(exprs, "preset", nodes, meshes, materialCount, map, diagnostics);
        ParseExpressionBucket(exprs, "custom", nodes, meshes, materialCount, map, diagnostics);
    }

    private static void ParseExpressionBucket(
        JsonElement expressionsRoot,
        string bucketName,
        List<VrmNode> nodes,
        List<VrmMesh> meshes,
        int materialCount,
        Dictionary<string, VrmExpression> map,
        List<VrmDiagnostic> diagnostics)
    {
        if (!expressionsRoot.TryGetProperty(bucketName, out var bucket) || bucket.ValueKind != JsonValueKind.Object)
            return;

        foreach (var prop in bucket.EnumerateObject())
        {
            var bindings = new List<VrmMorphBinding>();
            if (prop.Value.ValueKind == JsonValueKind.Object &&
                prop.Value.TryGetProperty("morphTargetBinds", out var binds) && binds.ValueKind == JsonValueKind.Array)
            {
                var bindIndex = 0;
                foreach (var bind in binds.EnumerateArray())
                {
                    var nodeIdx = GetInt(bind, "node", -1);
                    var morphIdx = GetInt(bind, "index", -1);
                    var weight = GetFloat(bind, "weight", 1f);
                    if (nodeIdx >= 0 && nodeIdx < nodes.Count && morphIdx >= 0)
                    {
                        var meshIdx = nodes[nodeIdx].MeshIndex;
                        if (meshIdx < 0 || meshIdx >= meshes.Count)
                        {
                            diagnostics.Add(new VrmDiagnostic("expression_bind_node_has_no_mesh",
                                $"Expression '{prop.Name}' bind #{bindIndex} targets node {nodeIdx} which has no mesh; bind skipped.",
                                VrmDiagnosticLevel.Warning, nodeIdx));
                        }
                        else if (!IsValidMorphTarget(meshes, meshIdx, morphIdx))
                        {
                            diagnostics.Add(new VrmDiagnostic("expression_morph_binding_out_of_range",
                                $"Expression '{prop.Name}' bind #{bindIndex} targets mesh {meshIdx} morph target {morphIdx}, which does not exist; bind skipped.",
                                VrmDiagnosticLevel.Warning, nodeIdx));
                        }
                        else
                        {
                            bindings.Add(new VrmMorphBinding(meshIdx, morphIdx, Math.Clamp(weight, 0f, 1f)));
                        }
                    }
                    else
                    {
                        diagnostics.Add(new VrmDiagnostic("expression_bind_node_out_of_range",
                            $"Expression '{prop.Name}' bind #{bindIndex} references invalid node {nodeIdx} or morph index {morphIdx}; bind skipped.",
                            VrmDiagnosticLevel.Warning, nodeIdx));
                    }
                    bindIndex++;
                }
            }

            if (bucketName == "custom" && map.ContainsKey(prop.Name))
            {
                diagnostics.Add(new VrmDiagnostic("expression_duplicate_key",
                    $"Custom expression '{prop.Name}' overrides an existing expression key.",
                    VrmDiagnosticLevel.Warning));
            }

            map[prop.Name] = new VrmExpression
            {
                Name = prop.Name,
                IsBinary = GetBool(prop.Value, "isBinary", false),
                OverrideBlink = ParseExpressionOverride(prop.Value, "overrideBlink", prop.Name, diagnostics),
                OverrideLookAt = ParseExpressionOverride(prop.Value, "overrideLookAt", prop.Name, diagnostics),
                OverrideMouth = ParseExpressionOverride(prop.Value, "overrideMouth", prop.Name, diagnostics),
                MaterialBindings = VrmMaterialBinding.Read(prop.Value, materialCount, diagnostics),
                MorphBindings = bindings
            };
        }
    }

    private static VrmExpressionOverride ParseExpressionOverride(
        JsonElement expression,
        string propertyName,
        string expressionName,
        List<VrmDiagnostic> diagnostics)
    {
        var raw = GetString(expression, propertyName, "none");
        return raw.Trim().ToLowerInvariant() switch
        {
            "block" => VrmExpressionOverride.Block,
            "blend" => VrmExpressionOverride.Blend,
            "none" or "" => VrmExpressionOverride.None,
            _ => LogUnknownOverride(raw, propertyName, expressionName, diagnostics)
        };
    }

    private static VrmExpressionOverride LogUnknownOverride(
        string raw,
        string propertyName,
        string expressionName,
        List<VrmDiagnostic> diagnostics)
    {
        diagnostics.Add(new VrmDiagnostic("expression_unknown_override",
            $"Expression '{expressionName}' has unknown {propertyName} value '{raw}'; treated as none."));
        return VrmExpressionOverride.None;
    }

    private static string NormalizeVrm0PresetName(string preset) => preset.Trim().ToLowerInvariant() switch
    {
        "neutral" => "neutral",
        "joy" => "happy",
        "angry" => "angry",
        "sorrow" => "sad",
        "fun" => "relaxed",
        "surprised" => "surprised",
        "blink" => "blink",
        "blink_l" => "blinkLeft",
        "blink_r" => "blinkRight",
        "lookup" => "lookUp",
        "lookdown" => "lookDown",
        "lookleft" => "lookLeft",
        "lookright" => "lookRight",
        "a" => "aa",
        "i" => "ih",
        "u" => "ou",
        "e" => "ee",
        "o" => "oh",
        _ => string.Empty
    };

    private static VrmLookAtSpec ParseVrm0LookAt(JsonElement vrm0, out int firstPersonBone, out Vector3 firstPersonOffset)
    {
        firstPersonBone = -1;
        firstPersonOffset = Vector3.Zero;
        if (!vrm0.TryGetProperty("firstPerson", out var fp) || fp.ValueKind != JsonValueKind.Object)
            return new VrmLookAtSpec();

        firstPersonBone = GetInt(fp, "firstPersonBone", -1);
        firstPersonOffset = ReadXyzObject(fp, "firstPersonBoneOffset", Vector3.Zero);

        // A first-person camera alone does not declare gaze. Preserve the procedural fallback there.
        if (!fp.TryGetProperty("lookAtTypeName", out _) && !fp.TryGetProperty("lookAtHorizontalInner", out _) &&
            !fp.TryGetProperty("lookAtHorizontalOuter", out _) && !fp.TryGetProperty("lookAtVerticalUp", out _) &&
            !fp.TryGetProperty("lookAtVerticalDown", out _)) return new VrmLookAtSpec() { OffsetFromHeadBone = firstPersonOffset };

        var expressions = GetString(fp, "lookAtTypeName", "Bone").Equals("BlendShape", StringComparison.OrdinalIgnoreCase);
        return ReadLookAtMaps(fp, expressions, "lookAt", "xRange", "yRange", firstPersonOffset);
    }

    private static VrmLookAtSpec ParseVrm1LookAt(JsonElement vrm1)
    {
        if (!vrm1.TryGetProperty("lookAt", out var la) || la.ValueKind != JsonValueKind.Object)
            return new VrmLookAtSpec();

        var expressions = GetString(la, "type", "bone").Equals("expression", StringComparison.OrdinalIgnoreCase);
        var offset = GetVec3(la, "offsetFromHeadBone", Vector3.Zero);
        return ReadLookAtMaps(la, expressions, "rangeMap", "inputMaxValue", "outputScale", offset);
    }

    private static void ParseVrm0FirstPerson(JsonElement vrm0, List<VrmNode> nodes, List<VrmMeshAnnotation> annotations)
    {
        if (!vrm0.TryGetProperty("firstPerson", out var fp) || fp.ValueKind != JsonValueKind.Object) return;
        if (!fp.TryGetProperty("meshAnnotations", out var arr) || arr.ValueKind != JsonValueKind.Array) return;
        foreach (var entry in arr.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Object) continue;
            var meshIdx = GetInt(entry, "mesh", -1);
            var flag = ParseFirstPersonFlag(GetString(entry, "firstPersonFlag", "Auto"));
            for (var n = 0; n < nodes.Count; n++)
            {
                if (nodes[n].MeshIndex == meshIdx)
                    annotations.Add(new VrmMeshAnnotation(n, flag));
            }
        }
    }

    private static void ParseVrm1FirstPerson(JsonElement vrm1, int nodeCount, List<VrmMeshAnnotation> annotations)
    {
        if (!vrm1.TryGetProperty("firstPerson", out var fp) || fp.ValueKind != JsonValueKind.Object) return;
        if (!fp.TryGetProperty("meshAnnotations", out var arr) || arr.ValueKind != JsonValueKind.Array) return;
        foreach (var entry in arr.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Object) continue;
            var nodeIdx = GetInt(entry, "node", -1);
            if ((uint)nodeIdx >= (uint)nodeCount) continue;
            annotations.Add(new VrmMeshAnnotation(nodeIdx, ParseFirstPersonFlag(GetString(entry, "type", "auto"))));
        }
    }

    private static VrmFirstPersonFlag ParseFirstPersonFlag(string raw) => raw.Trim().ToLowerInvariant() switch
    {
        "firstpersononly" => VrmFirstPersonFlag.FirstPersonOnly,
        "thirdpersononly" => VrmFirstPersonFlag.ThirdPersonOnly,
        "both" => VrmFirstPersonFlag.Both,
        _ => VrmFirstPersonFlag.Auto
    };

    // Both formats describe linear input/output ranges. 0.x custom curve tangents are not evaluated.
    private static VrmLookAtSpec ReadLookAtMaps(JsonElement parent, bool expressions, string prefix,
        string inputName, string outputName, Vector3 offsetFromHead)
    {
        var fallback = expressions ? 1f : 10f;
        (float Input, float Output) Read(string direction)
        {
            if (!parent.TryGetProperty(prefix + direction, out var map) || map.ValueKind != JsonValueKind.Object)
                return (90f, fallback);
            return (Math.Clamp(GetFloat(map, inputName, 90f), .0001f, 180f),
                Math.Clamp(GetFloat(map, outputName, fallback), 0f, 180f));
        }
        var inner = Read("HorizontalInner");
        var outer = Read("HorizontalOuter");
        var up = Read("VerticalUp");
        var down = Read("VerticalDown");
        return new VrmLookAtSpec(inner.Output, outer.Output, up.Output, down.Output)
        {
            ExpressionMode = expressions,
            InputMaxDegrees = new(inner.Input, outer.Input, up.Input, down.Input),
            OffsetFromHeadBone = offsetFromHead
        };
    }

    private static void ParseVrm0SpringBones(
        JsonElement vrm0,
        List<VrmNode> nodes,
        List<VrmCollider> colliders,
        List<VrmSpringBoneChain> chains,
        List<VrmDiagnostic> diagnostics)
    {
        if (!vrm0.TryGetProperty("secondaryAnimation", out var sec) || sec.ValueKind != JsonValueKind.Object)
            return;

        var groupIndexToColliderIndices = new Dictionary<int, List<int>>();
        if (sec.TryGetProperty("colliderGroups", out var cgArr) && cgArr.ValueKind == JsonValueKind.Array)
        {
            var gIdx = 0;
            foreach (var cg in cgArr.EnumerateArray())
            {
                var node = GetInt(cg, "node", -1);
                var list = new List<int>();
                if ((uint)node >= (uint)nodes.Count)
                {
                    diagnostics.Add(new("spring_collider_node_out_of_range", $"VRM 0.x colliderGroup {gIdx} references node {node} outside {nodes.Count} nodes; skipped."));
                }
                else if (cg.TryGetProperty("colliders", out var colArr) && colArr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var c in colArr.EnumerateArray())
                    {
                        var offset = ReadXyzObject(c, "offset", Vector3.Zero);
                        var radius = Math.Max(0.001f, GetFloat(c, "radius", 0.05f));
                        list.Add(colliders.Count);
                        colliders.Add(new VrmCollider(node, VrmColliderShape.Sphere, offset, offset, radius));
                    }
                }
                groupIndexToColliderIndices[gIdx] = list;
                gIdx++;
            }
        }

        if (!sec.TryGetProperty("boneGroups", out var bgArr) || bgArr.ValueKind != JsonValueKind.Array)
            return;

        var bIdx = 0;
        foreach (var bg in bgArr.EnumerateArray())
        {
            var comment = GetString(bg, "comment", $"spring_{bIdx}");
            var stiffness = Math.Max(0f, GetFloat(bg, "stiffiness", GetFloat(bg, "stiffness", 1.0f)));
            var gravityPower = Math.Max(0f, GetFloat(bg, "gravityPower", 0.35f));
            var gravityDir = VrmMath.SafeNormalize(ReadXyzObject(bg, "gravityDir", new Vector3(0f, -1f, 0f)), -Vector3.UnitY);
            var dragForce = Math.Clamp(GetFloat(bg, "dragForce", 0.4f), 0f, 1f);
            var hitRadius = Math.Max(0f, GetFloat(bg, "hitRadius", 0.02f));
            var centerNode = GetInt(bg, "center", -1);
            if (centerNode >= nodes.Count || centerNode < -1) centerNode = -1;
            var colliderGroupRefs = GetIntArray(bg, "colliderGroups");
            var resolvedColliders = new List<int>();
            foreach (var cgRef in colliderGroupRefs)
            {
                if (groupIndexToColliderIndices.TryGetValue(cgRef, out var cols))
                    resolvedColliders.AddRange(cols);
            }

            var rootBones = GetIntArray(bg, "bones");
            foreach (var rootBone in rootBones)
            {
                foreach (var expanded in ExpandChainsFromRoot(rootBone, nodes))
                {
                    chains.Add(new VrmSpringBoneChain
                    {
                        Name = comment,
                        JointNodeIndices = expanded,
                        CenterNodeIndex = centerNode,
                        Stiffness = stiffness,
                        GravityPower = gravityPower,
                        GravityDirection = gravityDir,
                        DragForce = dragForce,
                        HitRadius = hitRadius,
                        ColliderIndices = resolvedColliders.ToArray()
                    });
                }
            }
            bIdx++;
        }
    }

    private static List<int[]> ExpandChainsFromRoot(int rootNode, List<VrmNode> nodes)
    {
        var chains = new List<int[]>();
        if (rootNode < 0 || rootNode >= nodes.Count) return chains;

        var visited = new HashSet<int>();

        void Walk(int startNode, int? prefixParent)
        {
            var path = new List<int>();
            if (prefixParent is { } parent) path.Add(parent);
            var current = startNode;
            if (!visited.Add(current)) return;
            path.Add(current);

            while (true)
            {
                var children = nodes[current].Children;
                if (children.Length == 0)
                {
                    if (path.Count >= 2) chains.Add(path.ToArray());
                    return;
                }

                if (children.Length == 1)
                {
                    var next = children[0];
                    if (next < 0 || next >= nodes.Count || !visited.Add(next))
                    {
                        if (path.Count >= 2) chains.Add(path.ToArray());
                        return;
                    }
                    path.Add(next);
                    current = next;
                    continue;
                }

                // Branch point: emit trunk, then start non-leaf child branches at the child (avoiding
                // competing writebacks to the shared branch node), while keeping lone branch leaves.
                if (path.Count >= 2)
                    chains.Add(path.ToArray());

                foreach (var child in children)
                {
                    if (child < 0 || child >= nodes.Count || visited.Contains(child)) continue;
                    var isLeaf = nodes[child].Children.Length == 0;
                    Walk(child, isLeaf ? current : null);
                }
                return;
            }
        }

        Walk(rootNode, null);
        return chains;
    }

    private static void ParseVrm1SpringBones(
        JsonElement spring1,
        int nodeCount,
        List<VrmCollider> colliders,
        List<VrmSpringBoneChain> chains,
        List<VrmDiagnostic> diagnostics)
    {
        var colliderRemap = new Dictionary<int, int>();
        if (spring1.TryGetProperty("colliders", out var colArr) && colArr.ValueKind == JsonValueKind.Array)
        {
            var rawIdx = 0;
            foreach (var col in colArr.EnumerateArray())
            {
                var node = GetInt(col, "node", -1);
                if ((uint)node >= (uint)nodeCount)
                {
                    diagnostics.Add(new("spring_collider_node_out_of_range",
                        $"VRMC_springBone collider {rawIdx} references node {node} outside {nodeCount} nodes; skipped."));
                    rawIdx++;
                    continue;
                }

                VrmCollider? parsed = null;
                if (col.TryGetProperty("extensions", out var colExt) && colExt.ValueKind == JsonValueKind.Object &&
                    colExt.TryGetProperty("VRMC_springBone_extended_collider", out var extCol) && extCol.ValueKind == JsonValueKind.Object &&
                    extCol.TryGetProperty("shape", out var extShape) && extShape.ValueKind == JsonValueKind.Object)
                {
                    if (extShape.TryGetProperty("plane", out var pl) && pl.ValueKind == JsonValueKind.Object)
                    {
                        var offset = GetVec3(pl, "offset", Vector3.Zero);
                        var normal = VrmMath.SafeNormalize(GetVec3(pl, "normal", Vector3.UnitY), Vector3.UnitY);
                        parsed = new VrmCollider(node, VrmColliderShape.Plane, offset, normal, 0f);
                    }
                    else if (extShape.TryGetProperty("sphere", out var sphIn) && sphIn.ValueKind == JsonValueKind.Object)
                    {
                        var offset = GetVec3(sphIn, "offset", Vector3.Zero);
                        var radius = Math.Max(0.001f, GetFloat(sphIn, "radius", 0.05f));
                        var inside = GetBool(sphIn, "inside", false);
                        parsed = new VrmCollider(node, inside ? VrmColliderShape.SphereInside : VrmColliderShape.Sphere, offset, offset, radius);
                    }
                    else if (extShape.TryGetProperty("capsule", out var capIn) && capIn.ValueKind == JsonValueKind.Object)
                    {
                        var offset = GetVec3(capIn, "offset", Vector3.Zero);
                        var tail = GetVec3(capIn, "tail", offset);
                        var radius = Math.Max(0.001f, GetFloat(capIn, "radius", 0.05f));
                        var inside = GetBool(capIn, "inside", false);
                        parsed = new VrmCollider(node, inside ? VrmColliderShape.CapsuleInside : VrmColliderShape.Capsule, offset, tail, radius);
                    }
                }

                if (parsed is null && col.TryGetProperty("shape", out var shape) && shape.ValueKind == JsonValueKind.Object)
                {
                    if (shape.TryGetProperty("capsule", out var cap) && cap.ValueKind == JsonValueKind.Object)
                    {
                        var offset = GetVec3(cap, "offset", Vector3.Zero);
                        var tail = GetVec3(cap, "tail", offset);
                        var radius = Math.Max(0.001f, GetFloat(cap, "radius", 0.05f));
                        parsed = new VrmCollider(node, VrmColliderShape.Capsule, offset, tail, radius);
                    }
                    else if (shape.TryGetProperty("sphere", out var sph) && sph.ValueKind == JsonValueKind.Object)
                    {
                        var offset = GetVec3(sph, "offset", Vector3.Zero);
                        var radius = Math.Max(0.001f, GetFloat(sph, "radius", 0.05f));
                        parsed = new VrmCollider(node, VrmColliderShape.Sphere, offset, offset, radius);
                    }
                }

                if (parsed is null)
                {
                    diagnostics.Add(new("spring_unknown_collider_shape",
                        $"VRMC_springBone collider {rawIdx} has an unsupported or missing shape; skipped (no fallback sphere created)."));
                }
                else
                {
                    colliderRemap[rawIdx] = colliders.Count;
                    colliders.Add(parsed);
                }
                rawIdx++;
            }
        }

        var colliderGroups = new List<int[]>();
        if (spring1.TryGetProperty("colliderGroups", out var cgArr) && cgArr.ValueKind == JsonValueKind.Array)
        {
            foreach (var cg in cgArr.EnumerateArray())
                colliderGroups.Add(GetIntArray(cg, "colliders"));
        }

        if (!spring1.TryGetProperty("springs", out var springs) || springs.ValueKind != JsonValueKind.Array)
            return;

        var sIdx = 0;
        foreach (var sp in springs.EnumerateArray())
        {
            var name = GetString(sp, "name", $"spring1_{sIdx}");
            var joints = new List<int>();
            var settings = new List<VrmSpringJoint>();

            if (sp.TryGetProperty("joints", out var jArr) && jArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var j in jArr.EnumerateArray())
                {
                    var nodeIdx = GetInt(j, "node", -1);
                    if ((uint)nodeIdx >= (uint)nodeCount)
                    {
                        diagnostics.Add(new("spring_joint_node_out_of_range", $"Spring '{name}' joint references node {nodeIdx} outside {nodeCount} nodes; skipped."));
                        continue;
                    }
                    var limit = ParseSpringBoneLimit(j);
                    joints.Add(nodeIdx);
                    settings.Add(new VrmSpringJoint(
                        Math.Max(0f, GetFloat(j, "stiffness", 1f)),
                        Math.Max(0f, GetFloat(j, "gravityPower", 0f)),
                        VrmMath.SafeNormalize(GetVec3(j, "gravityDir", -Vector3.UnitY), -Vector3.UnitY),
                        Math.Clamp(GetFloat(j, "dragForce", 0.5f), 0f, 1f),
                        Math.Max(0f, GetFloat(j, "hitRadius", 0f)))
                    {
                        AngleLimit = limit
                    });
                }
            }

            var resolvedColliders = new List<int>();
            foreach (var cgIdx in GetIntArray(sp, "colliderGroups"))
            {
                if (cgIdx >= 0 && cgIdx < colliderGroups.Count)
                {
                    foreach (var rawColIdx in colliderGroups[cgIdx])
                    {
                        if (colliderRemap.TryGetValue(rawColIdx, out var mappedColIdx))
                            resolvedColliders.Add(mappedColIdx);
                    }
                }
            }

            var centerNode = GetInt(sp, "center", -1);
            if (centerNode >= nodeCount || centerNode < -1) centerNode = -1;

            if (joints.Count >= 2)
            {
                chains.Add(new VrmSpringBoneChain
                {
                    Name = name,
                    JointNodeIndices = joints.ToArray(),
                    CenterNodeIndex = centerNode,
                    Joints = settings.ToArray(),
                    Stiffness = settings[0].Stiffness,
                    GravityPower = settings[0].GravityPower,
                    GravityDirection = settings[0].GravityDirection,
                    DragForce = settings[0].DragForce,
                    HitRadius = settings[0].HitRadius,
                    ColliderIndices = resolvedColliders.ToArray()
                });
            }
            sIdx++;
        }
    }

    private static AngleLimitSettings ParseSpringBoneLimit(JsonElement joint)
    {
        if (!joint.TryGetProperty("extensions", out var jExt) || jExt.ValueKind != JsonValueKind.Object ||
            !jExt.TryGetProperty("VRMC_springBone_limit", out var extLim) || extLim.ValueKind != JsonValueKind.Object ||
            !extLim.TryGetProperty("limit", out var lim) || lim.ValueKind != JsonValueKind.Object)
            return default;

        if (lim.TryGetProperty("cone", out var cone) && cone.ValueKind == JsonValueKind.Object)
        {
            var rot = GetVec4(cone, "rotation", new Vector4(0f, 0f, 0f, 1f));
            return new AngleLimitSettings
            {
                Kind = AngleLimitKind.Cone,
                Limit1 = Math.Clamp(GetFloat(cone, "angle", MathF.PI), 0f, MathF.PI),
                Offset = VrmMath.SafeNormalize(new Quaternion(rot.X, rot.Y, rot.Z, rot.W))
            };
        }
        if (lim.TryGetProperty("hinge", out var hinge) && hinge.ValueKind == JsonValueKind.Object)
        {
            var rot = GetVec4(hinge, "rotation", new Vector4(0f, 0f, 0f, 1f));
            return new AngleLimitSettings
            {
                Kind = AngleLimitKind.Hinge,
                Limit1 = Math.Clamp(GetFloat(hinge, "angle", MathF.PI), 0f, MathF.PI),
                Offset = VrmMath.SafeNormalize(new Quaternion(rot.X, rot.Y, rot.Z, rot.W))
            };
        }
        if (lim.TryGetProperty("spherical", out var sph) && sph.ValueKind == JsonValueKind.Object)
        {
            var rot = GetVec4(sph, "rotation", new Vector4(0f, 0f, 0f, 1f));
            return new AngleLimitSettings
            {
                Kind = AngleLimitKind.Spherical,
                Limit1 = Math.Clamp(GetFloat(sph, "pitch", MathF.PI), 0f, MathF.PI),
                Limit2 = Math.Clamp(GetFloat(sph, "yaw", MathF.PI * 0.5f), 0f, MathF.PI * 0.5f),
                Offset = VrmMath.SafeNormalize(new Quaternion(rot.X, rot.Y, rot.Z, rot.W))
            };
        }
        return default;
    }

    private static (Quaternion[] WorldRots, Quaternion[] ParentWorldRots) ComputeRestOrientations(List<VrmNode> nodes)
    {
        var count = nodes.Count;
        var worldRots = new Quaternion[count];
        var parentRots = new Quaternion[count];
        var computed = new bool[count];

        void Compute(int index)
        {
            if (index < 0 || index >= count || computed[index]) return;
            computed[index] = true;
            var node = nodes[index];
            var pRot = Quaternion.Identity;
            if (node.ParentIndex >= 0 && node.ParentIndex < count)
            {
                Compute(node.ParentIndex);
                pRot = worldRots[node.ParentIndex];
            }
            parentRots[index] = pRot;
            worldRots[index] = VrmMath.SafeNormalize(pRot * node.LocalRotation);
        }

        for (var i = 0; i < count; i++) Compute(i);

        return (worldRots, parentRots);
    }

    private static readonly string[] VrmaPresetKeys =
    {
        "happy", "angry", "sad", "relaxed", "surprised",
        "aa", "ih", "ou", "ee", "oh",
        "blink", "blinkLeft", "blinkRight", "neutral"
    };

    private static void ParseVrmaExpressions(
        JsonElement vrma,
        int nodeCount,
        Dictionary<int, List<string>> expressionNodes,
        List<VrmDiagnostic> diagnostics)
    {
        if (!vrma.TryGetProperty("expressions", out var expressions) || expressions.ValueKind != JsonValueKind.Object)
            return;

        if (expressions.TryGetProperty("preset", out var preset) && preset.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in preset.EnumerateObject())
            {
                if (Array.IndexOf(VrmaPresetKeys, prop.Name) < 0)
                {
                    diagnostics.Add(new VrmDiagnostic("vrma_unknown_expression_preset",
                        $"VRMA expression preset '{prop.Name}' is not one of the 14 standard presets; ignored."));
                    continue;
                }

                var node = GetInt(prop.Value, "node", -1);
                if (node < 0 || node >= nodeCount)
                {
                    diagnostics.Add(new VrmDiagnostic("vrma_expression_node_out_of_range",
                        $"VRMA expression preset '{prop.Name}' references node {node}, outside the {nodeCount} node(s) of the animation document; binding skipped.",
                        VrmDiagnosticLevel.Warning, node));
                    continue;
                }
                AddExpressionNode(expressionNodes, node, prop.Name);
            }
        }

        if (expressions.TryGetProperty("custom", out var custom) && custom.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in custom.EnumerateObject())
            {
                if (string.IsNullOrWhiteSpace(prop.Name)) continue;
                var node = GetInt(prop.Value, "node", -1);
                if (node < 0 || node >= nodeCount)
                {
                    diagnostics.Add(new VrmDiagnostic("vrma_expression_node_out_of_range",
                        $"VRMA custom expression '{prop.Name}' references node {node}, outside the {nodeCount} node(s) of the animation document; binding skipped.",
                        VrmDiagnosticLevel.Warning, node));
                    continue;
                }
                AddExpressionNode(expressionNodes, node, prop.Name);
            }
        }
    }

    private static void AddExpressionNode(Dictionary<int, List<string>> map, int node, string name)
    {
        if (!map.TryGetValue(node, out var list))
        {
            list = new List<string>();
            map[node] = list;
        }
        if (!list.Contains(name, StringComparer.OrdinalIgnoreCase))
            list.Add(name);
    }

    private static void ParseVrmaLookAt(
        JsonElement vrma,
        int nodeCount,
        out int node,
        out Vector3 offset,
        List<VrmDiagnostic> diagnostics)
    {
        node = -1;
        offset = Vector3.Zero;
        if (!vrma.TryGetProperty("lookAt", out var lookAt) || lookAt.ValueKind != JsonValueKind.Object)
            return;

        var candidate = GetInt(lookAt, "node", -1);
        if (candidate < 0 || candidate >= nodeCount)
        {
            diagnostics.Add(new VrmDiagnostic("vrma_lookat_node_out_of_range",
                $"VRMA lookAt node {candidate} is outside the {nodeCount} node(s) of the animation document; lookAt binding skipped.",
                VrmDiagnosticLevel.Warning, candidate));
            return;
        }
        offset = GetVec3(lookAt, "offsetFromHeadBone", Vector3.Zero);
        node = candidate;
    }

    private static List<VrmNodeConstraint> ParseNodeConstraints(
        JsonElement root,
        int nodeCount,
        List<VrmDiagnostic> diagnostics)
    {
        var result = new List<VrmNodeConstraint>();
        // Official VRM 1.0 VRMC_node_constraint is a NODE-level extension:
        // nodes[destination].extensions.VRMC_node_constraint.constraint.{rotation|roll|aim}
        if (root.TryGetProperty("nodes", out var nodesEl) && nodesEl.ValueKind == JsonValueKind.Array)
        {
            var destIdx = 0;
            foreach (var nodeEl in nodesEl.EnumerateArray())
            {
                if (nodeEl.ValueKind == JsonValueKind.Object &&
                    nodeEl.TryGetProperty("extensions", out var nExt) && nExt.ValueKind == JsonValueKind.Object &&
                    nExt.TryGetProperty("VRMC_node_constraint", out var ncExt) && ncExt.ValueKind == JsonValueKind.Object &&
                    ncExt.TryGetProperty("constraint", out var constraint) && constraint.ValueKind == JsonValueKind.Object)
                {
                    var parsed = ParseConstraintObject(constraint, destIdx, nodeCount, $"node {destIdx}", diagnostics);
                    if (parsed is not null) result.Add(parsed);
                }
                destIdx++;
            }
        }

        // Report non-standard root-level declarations instead of silently treating them as compliant.
        if (root.TryGetProperty("extensions", out var extensions) && extensions.ValueKind == JsonValueKind.Object &&
            extensions.TryGetProperty("VRMC_node_constraint", out var rootExt) && rootExt.ValueKind == JsonValueKind.Object)
        {
            diagnostics.Add(new VrmDiagnostic("node_constraint_nonstandard_root_extension",
                "Root-level extensions.VRMC_node_constraint is non-standard; VRM 1.0 defines VRMC_node_constraint per node (nodes[i].extensions.VRMC_node_constraint).",
                VrmDiagnosticLevel.Warning));
        }

        return result;
    }

    private static VrmNodeConstraint? ParseConstraintObject(
        JsonElement constraint,
        int destination,
        int nodeCount,
        string label,
        List<VrmDiagnostic> diagnostics)
    {
        var hasRotation = constraint.TryGetProperty("rotation", out var rotation) && rotation.ValueKind == JsonValueKind.Object;
        var hasRoll = constraint.TryGetProperty("roll", out var roll) && roll.ValueKind == JsonValueKind.Object;
        var hasAim = constraint.TryGetProperty("aim", out var aim) && aim.ValueKind == JsonValueKind.Object;
        var kindCount = (hasRotation ? 1 : 0) + (hasRoll ? 1 : 0) + (hasAim ? 1 : 0);
        if (kindCount != 1)
        {
            diagnostics.Add(new VrmDiagnostic("node_constraint_invalid_kind",
                $"VRMC_node_constraint on {label} must declare exactly one of rotation/roll/aim; skipped.",
                VrmDiagnosticLevel.Warning, destination));
            return null;
        }

        VrmNodeConstraintKind kind;
        JsonElement body;
        if (hasRotation) { kind = VrmNodeConstraintKind.Rotation; body = rotation; }
        else if (hasRoll) { kind = VrmNodeConstraintKind.Roll; body = roll; }
        else { kind = VrmNodeConstraintKind.Aim; body = aim; }

        var source = GetInt(body, "source", -1);
        if (source < 0 || source >= nodeCount || destination < 0 || destination >= nodeCount)
        {
            diagnostics.Add(new VrmDiagnostic("node_constraint_node_out_of_range",
                $"VRMC_node_constraint on {label} ({kind}) references source {source} / destination {destination}, outside the {nodeCount} node(s) of the document; skipped.",
                VrmDiagnosticLevel.Warning, destination));
            return null;
        }

        if (source == destination)
        {
            diagnostics.Add(new VrmDiagnostic("node_constraint_self_reference",
                $"VRMC_node_constraint on {label} ({kind}) cannot reference itself; skipped.",
                VrmDiagnosticLevel.Warning, destination));
            return null;
        }

        var weight = GetFloat(body, "weight", 1f);
        if (!float.IsFinite(weight))
        {
            diagnostics.Add(new VrmDiagnostic("node_constraint_invalid_weight",
                $"VRMC_node_constraint on {label} ({kind}) has a non-finite weight; defaulted to 1.",
                VrmDiagnosticLevel.Warning, destination));
            weight = 1f;
        }
        weight = Math.Clamp(weight, 0f, 1f);

        var rollAxis = VrmRollAxis.X;
        var aimAxis = VrmAimAxis.PositiveZ;
        if (kind == VrmNodeConstraintKind.Roll)
        {
            var rawAxis = GetString(body, "rollAxis", "X").Trim().ToUpperInvariant();
            switch (rawAxis)
            {
                case "X": rollAxis = VrmRollAxis.X; break;
                case "Y": rollAxis = VrmRollAxis.Y; break;
                case "Z": rollAxis = VrmRollAxis.Z; break;
                default:
                    diagnostics.Add(new VrmDiagnostic("node_constraint_unknown_roll_axis",
                        $"VRMC_node_constraint on {label} has unknown rollAxis '{rawAxis}'; defaulted to X.",
                        VrmDiagnosticLevel.Warning, destination));
                    break;
            }
        }
        else if (kind == VrmNodeConstraintKind.Aim)
        {
            var rawAxis = GetString(body, "aimAxis", "PositiveZ").Trim().ToLowerInvariant();
            switch (rawAxis)
            {
                case "positivex": aimAxis = VrmAimAxis.PositiveX; break;
                case "negativex": aimAxis = VrmAimAxis.NegativeX; break;
                case "positivey": aimAxis = VrmAimAxis.PositiveY; break;
                case "negativey": aimAxis = VrmAimAxis.NegativeY; break;
                case "positivez": aimAxis = VrmAimAxis.PositiveZ; break;
                case "negativez": aimAxis = VrmAimAxis.NegativeZ; break;
                default:
                    diagnostics.Add(new VrmDiagnostic("node_constraint_unknown_aim_axis",
                        $"VRMC_node_constraint on {label} has unknown aimAxis '{rawAxis}'; defaulted to PositiveZ.",
                        VrmDiagnosticLevel.Warning, destination));
                    break;
            }
        }

        return new VrmNodeConstraint
        {
            Kind = kind,
            SourceNodeIndex = source,
            TargetNodeIndex = destination,
            Weight = weight,
            RollAxis = rollAxis,
            AimAxis = aimAxis
        };
    }

    private static List<VrmAnimationClip> ParseAnimations(
        JsonElement root,
        AccessorReader reader,
        List<VrmNode> nodes,
        Dictionary<HumanoidBone, int> humanoid,
        VrmSpecVersion spec,
        Dictionary<int, HumanoidBone> nodeToHumanoid,
        Dictionary<int, List<string>> expressionNodes,
        int lookAtNode,
        bool hasVrma,
        List<VrmDiagnostic> diagnostics)
    {
        var clips = new List<VrmAnimationClip>();
        if (!root.TryGetProperty("animations", out var animArr) || animArr.ValueKind != JsonValueKind.Array)
            return clips;

        var (restWorldRots, restParentRots) = ComputeRestOrientations(nodes);
        var srcHipsHeight = 0f;
        Matrix4x4? hipsParent = null;
        if (humanoid.TryGetValue(HumanoidBone.Hips, out var hips) && (uint)hips < nodes.Count)
        {
            hipsParent = VrmMath.RestParentTransform(nodes, hips);
            srcHipsHeight = MathF.Abs(Vector3.Transform(nodes[hips].LocalTranslation, hipsParent.Value).Y);
        }
        var clipSpec = spec == VrmSpecVersion.GltfOnly ? VrmSpecVersion.Vrm1 : spec;

        var idx = 0;
        foreach (var animEl in animArr.EnumerateArray())
        {
            var name = GetString(animEl, "name", $"clip_{idx}");
            var clipDiagnostics = new List<VrmDiagnostic>();
            var samplers = new List<(int Input, int Output, VrmAnimationInterpolation Interp)>();
            if (animEl.TryGetProperty("samplers", out var sArr) && sArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var s in sArr.EnumerateArray())
                {
                    var interpStr = GetString(s, "interpolation", "LINEAR").ToUpperInvariant();
                    var interp = interpStr switch
                    {
                        "STEP" => VrmAnimationInterpolation.Step,
                        "CUBICSPLINE" => VrmAnimationInterpolation.CubicSpline,
                        _ => VrmAnimationInterpolation.Linear
                    };
                    samplers.Add((GetInt(s, "input", -1), GetInt(s, "output", -1), interp));
                }
            }

            var rawChannels = new List<(int SamplerIndex, int NodeIndex, VrmAnimationPath Path, int DefaultStride)>();
            if (animEl.TryGetProperty("channels", out var cArr) && cArr.ValueKind == JsonValueKind.Array)
            {
                var channelIndex = 0;
                foreach (var c in cArr.EnumerateArray())
                {
                    channelIndex++;
                    var samplerIdx = GetInt(c, "sampler", -1);
                    if (samplerIdx < 0 || samplerIdx >= samplers.Count)
                    {
                        clipDiagnostics.Add(new VrmDiagnostic("animation_invalid_sampler",
                            $"Animation channel #{channelIndex} references invalid sampler {samplerIdx}; skipped."));
                        continue;
                    }
                    if (!c.TryGetProperty("target", out var target) || target.ValueKind != JsonValueKind.Object)
                    {
                        clipDiagnostics.Add(new VrmDiagnostic("animation_missing_target",
                            $"Animation channel #{channelIndex} has no target object; skipped."));
                        continue;
                    }

                    var nodeIdx = GetInt(target, "node", -1);
                    var pathStr = GetString(target, "path", string.Empty).ToLowerInvariant();
                    VrmAnimationPath path;
                    int defaultStride;
                    switch (pathStr)
                    {
                        case "translation": path = VrmAnimationPath.Translation; defaultStride = 3; break;
                        case "rotation": path = VrmAnimationPath.Rotation; defaultStride = 4; break;
                        case "scale": path = VrmAnimationPath.Scale; defaultStride = 3; break;
                        case "weights": path = VrmAnimationPath.Weights; defaultStride = 1; break;
                        default:
                            clipDiagnostics.Add(new VrmDiagnostic("animation_unknown_path",
                                $"Animation channel #{channelIndex} targets unknown path '{pathStr}'; skipped.",
                                VrmDiagnosticLevel.Warning, nodeIdx));
                            continue;
                    }
                    rawChannels.Add((samplerIdx, nodeIdx, path, defaultStride));
                }
            }

            var consumed = new bool[rawChannels.Count];
            var channels = new List<VrmAnimationChannel>();
            var maxDuration = 0f;

            void AddChannel(int rawIndex, VrmAnimationChannelKind kind, HumanoidBone? bone, string expressionName)
            {
                var (samplerIndex, nodeIndex, path, defaultStride) = rawChannels[rawIndex];
                var (inAcc, outAcc, interp) = samplers[samplerIndex];
                if (inAcc < 0 || outAcc < 0)
                {
                    clipDiagnostics.Add(new VrmDiagnostic("animation_invalid_sampler",
                        $"Animation sampler {samplerIndex} is missing input/output accessors; channel skipped.", VrmDiagnosticLevel.Warning, nodeIndex));
                    return;
                }

                var times = reader.ReadScalars(inAcc);
                var values = reader.ReadFlatFloats(outAcc);
                if (times.Length == 0 || values.Length == 0)
                {
                    clipDiagnostics.Add(new VrmDiagnostic("animation_empty_sampler",
                        $"Animation sampler {samplerIndex} has no keyframes; channel skipped.", VrmDiagnosticLevel.Warning, nodeIndex));
                    return;
                }

                var stride = path == VrmAnimationPath.Weights
                    ? Math.Max(1, values.Length / Math.Max(1, times.Length * (interp == VrmAnimationInterpolation.CubicSpline ? 3 : 1)))
                    : defaultStride;

                var previous = -1f;
                foreach (var time in times)
                {
                    if (!float.IsFinite(time) || time < 0f || time <= previous)
                    {
                        clipDiagnostics.Add(new("animation_invalid_times", "Key times must be finite, non-negative and strictly increasing.",
                            VrmDiagnosticLevel.Warning, nodeIndex));
                        return;
                    }
                    previous = time;
                }
                maxDuration = MathF.Max(maxDuration, times[^1]);
                var validNode = (uint)nodeIndex < nodes.Count;
                channels.Add(new VrmAnimationChannel
                {
                    TargetNodeIndex = nodeIndex,
                    TargetHumanoidBone = bone,
                    Kind = kind,
                    ExpressionName = expressionName,
                    SourceNodeName = validNode ? nodes[nodeIndex].Name : string.Empty,
                    SourceRestLocalRotation = validNode ? nodes[nodeIndex].LocalRotation : Quaternion.Identity,
                    SourceRestWorldRotation = validNode ? restWorldRots[nodeIndex] : Quaternion.Identity,
                    SourceRestParentWorldRotation = validNode ? restParentRots[nodeIndex] : Quaternion.Identity,
                    SourceRestLocalTranslation = validNode ? nodes[nodeIndex].LocalTranslation : Vector3.Zero,
                    SourceHipsHeight = srcHipsHeight,
                    SourceSpecVersion = clipSpec,
                    Path = path,
                    Interpolation = interp,
                    InputTimes = times,
                    OutputValues = values,
                    ComponentStride = stride
                });
            }

            if (hasVrma)
            {
                // 1) VRMA expression nodes: translation.x is the weight; consume the node's translation channel.
                foreach (var (exprNode, names) in expressionNodes)
                {
                    var foundIndex = -1;
                    for (var i = 0; i < rawChannels.Count; i++)
                    {
                        if (consumed[i]) continue;
                        if (rawChannels[i].NodeIndex == exprNode && rawChannels[i].Path == VrmAnimationPath.Translation)
                        {
                            foundIndex = i;
                            break;
                        }
                    }

                    if (foundIndex < 0)
                    {
                        clipDiagnostics.Add(new VrmDiagnostic("vrma_expression_without_channel",
                            $"VRMA expression node {exprNode} ('{string.Join("', '", names)}') has no translation channel; no expression track emitted.",
                            VrmDiagnosticLevel.Info, exprNode));
                        continue;
                    }

                    consumed[foundIndex] = true;
                    foreach (var exprName in names)
                        AddChannel(foundIndex, VrmAnimationChannelKind.Expression, null, exprName);
                }

                // 2) VRMA lookAt node: its local rotation is a gaze direction, not a raw bone transform.
                if (lookAtNode >= 0 && lookAtNode < nodes.Count)
                {
                    if (nodeToHumanoid.ContainsKey(lookAtNode))
                    {
                        clipDiagnostics.Add(new VrmDiagnostic("vrma_lookat_node_is_humanoid",
                            $"VRMA lookAt node {lookAtNode} is also declared as a humanoid bone; the rotation channel is treated as gaze direction only.",
                            VrmDiagnosticLevel.Warning, lookAtNode));
                    }

                    var foundIndex = -1;
                    for (var i = 0; i < rawChannels.Count; i++)
                    {
                        if (consumed[i]) continue;
                        if (rawChannels[i].NodeIndex == lookAtNode && rawChannels[i].Path == VrmAnimationPath.Rotation)
                        {
                            foundIndex = i;
                            break;
                        }
                    }

                    if (foundIndex >= 0)
                    {
                        consumed[foundIndex] = true;
                        AddChannel(foundIndex, VrmAnimationChannelKind.LookAt, null, string.Empty);
                    }
                }

                // 3) Everything else: humanoid bones retarget by bone; leftover raw nodes stay Node kind
                //    (and the sampler refuses them for another character).
                for (var i = 0; i < rawChannels.Count; i++)
                {
                    if (consumed[i]) continue;
                    var (_, nodeIndex, path, _) = rawChannels[i];
                    if (expressionNodes.ContainsKey(nodeIndex))
                    {
                        clipDiagnostics.Add(new VrmDiagnostic("expression_node_channel_ignored",
                            $"VRMA channel ({path}) on expression node {nodeIndex} is not a translation weight channel; skipped.",
                            VrmDiagnosticLevel.Warning, nodeIndex));
                        continue;
                    }
                    if (nodeIndex == lookAtNode)
                    {
                        clipDiagnostics.Add(new VrmDiagnostic("lookat_node_channel_ignored",
                            $"VRMA channel ({path}) on lookAt node {lookAtNode} is not a rotation gaze channel; skipped.",
                            VrmDiagnosticLevel.Warning, nodeIndex));
                        continue;
                    }

                    if (nodeToHumanoid.TryGetValue(nodeIndex, out var bone))
                    {
                        if (path == VrmAnimationPath.Scale)
                        {
                            clipDiagnostics.Add(new VrmDiagnostic("vrma_humanoid_scale_channel",
                                $"VRMA humanoid channel animates scale on node {nodeIndex} ({bone}); humanoid tracks should not animate scale.",
                                VrmDiagnosticLevel.Warning, nodeIndex));
                        }
                        AddChannel(i, VrmAnimationChannelKind.Humanoid, bone, string.Empty);
                    }
                    else
                    {
                        AddChannel(i, VrmAnimationChannelKind.Node, null, string.Empty);
                    }
                }
            }
            else
            {
                for (var i = 0; i < rawChannels.Count; i++)
                {
                    var nodeIndex = rawChannels[i].NodeIndex;
                    if (nodeToHumanoid.TryGetValue(nodeIndex, out var bone))
                        AddChannel(i, VrmAnimationChannelKind.Humanoid, bone, string.Empty);
                    else
                        AddChannel(i, VrmAnimationChannelKind.Node, null, string.Empty);
                }
            }

            clips.Add(new VrmAnimationClip
            {
                Name = name,
                Duration = maxDuration,
                Channels = channels,
                IsVrma = hasVrma,
                SourceHipsParent = hasVrma ? hipsParent : null,
                Diagnostics = clipDiagnostics
            });
            diagnostics.AddRange(clipDiagnostics);
            idx++;
        }

        return clips;
    }

    private static Vector3[] ComputeSmoothNormals(Vector3[] positions, uint[] indices)
    {
        var normals = new Vector3[positions.Length];
        for (var i = 0; i + 2 < indices.Length; i += 3)
        {
            var a = (int)indices[i];
            var b = (int)indices[i + 1];
            var c = (int)indices[i + 2];
            if (a >= positions.Length || b >= positions.Length || c >= positions.Length) continue;
            var n = Vector3.Cross(positions[b] - positions[a], positions[c] - positions[a]);
            normals[a] += n;
            normals[b] += n;
            normals[c] += n;
        }
        for (var i = 0; i < normals.Length; i++)
            normals[i] = VrmMath.SafeNormalize(normals[i], Vector3.UnitY);
        return normals;
    }

    private sealed class AccessorReader(
        List<byte[]> buffers,
        List<BufferViewInfo> views,
        List<AccessorInfo> accessors,
        List<VrmDiagnostic> diagnostics)
    {
        private static int ComponentCount(string type) => type switch
        {
            "SCALAR" => 1,
            "VEC2" => 2,
            "VEC3" => 3,
            "VEC4" => 4,
            "MAT2" => 4,
            "MAT3" => 9,
            "MAT4" => 16,
            _ => 1
        };

        private static int ComponentByteSize(int componentType) => componentType switch
        {
            5120 or 5121 => 1,
            5122 or 5123 => 2,
            5125 or 5126 => 4,
            _ => 4
        };

        private (byte[] Buffer, long Start, long ViewEnd, int Stride, AccessorInfo Acc, int Comps) Resolve(int accessorIndex)
        {
            if (accessorIndex < 0 || accessorIndex >= accessors.Count)
                throw new InvalidDataException($"Accessor index {accessorIndex} out of bounds.");
            var acc = accessors[accessorIndex];
            if (acc.Count < 0 || acc.Count > MaxAccessorElements)
                throw new InvalidDataException($"Accessor {accessorIndex} element count {acc.Count} is invalid or exceeds safety cap.");
            var comps = ComponentCount(acc.Type);
            if ((long)acc.Count * comps > MaxAccessorElements)
                throw new InvalidDataException($"Accessor {accessorIndex} expanded float count exceeds safety cap.");
            if (acc.BufferView < 0 || acc.BufferView >= views.Count)
                return ([], 0, 0, comps * ComponentByteSize(acc.ComponentType), acc, comps);
            var bv = views[acc.BufferView];
            var buf = bv.Buffer >= 0 && bv.Buffer < buffers.Count ? buffers[bv.Buffer] : [];
            if (bv.ByteOffset < 0 || bv.ByteLength < 0 || acc.ByteOffset < 0)
                throw new InvalidDataException($"Accessor {accessorIndex} has negative byte offset or length.");
            var viewEnd = Math.Min((long)buf.Length, (long)bv.ByteOffset + bv.ByteLength);
            var start = (long)bv.ByteOffset + acc.ByteOffset;
            var elemSize = comps * ComponentByteSize(acc.ComponentType);
            var stride = bv.ByteStride > 0 ? bv.ByteStride : elemSize;
            return (buf, start, viewEnd, stride, acc, comps);
        }

        private static float ReadComponentAsFloat(ReadOnlySpan<byte> src, int componentType, bool normalized) => componentType switch
        {
            5126 => BinaryPrimitives.ReadSingleLittleEndian(src),
            5121 => normalized ? src[0] / 255f : src[0],
            5120 => normalized ? Math.Max(((sbyte)src[0]) / 127f, -1f) : (sbyte)src[0],
            5123 => normalized ? BinaryPrimitives.ReadUInt16LittleEndian(src) / 65535f : BinaryPrimitives.ReadUInt16LittleEndian(src),
            5122 => normalized ? Math.Max(BinaryPrimitives.ReadInt16LittleEndian(src) / 32767f, -1f) : BinaryPrimitives.ReadInt16LittleEndian(src),
            5125 => normalized ? BinaryPrimitives.ReadUInt32LittleEndian(src) / 4294967295f : BinaryPrimitives.ReadUInt32LittleEndian(src),
            _ => 0f
        };

        private static uint ReadComponentAsUInt(ReadOnlySpan<byte> src, int componentType) => componentType switch
        {
            5121 => src[0],
            5123 => BinaryPrimitives.ReadUInt16LittleEndian(src),
            5125 => BinaryPrimitives.ReadUInt32LittleEndian(src),
            _ => 0u
        };

        public float[] ReadScalars(int accessorIndex)
        {
            var (buf, start, viewEnd, stride, acc, _) = Resolve(accessorIndex);
            var result = new float[acc.Count];
            var compSize = ComponentByteSize(acc.ComponentType);
            if (buf.Length > 0)
            {
                for (var i = 0; i < acc.Count; i++)
                {
                    var off = start + (long)i * stride;
                    if (off >= 0 && off + compSize <= viewEnd)
                        result[i] = ReadComponentAsFloat(buf.AsSpan((int)off, compSize), acc.ComponentType, acc.Normalized);
                }
            }
            ApplySparseFloats(acc, 1, result);
            return result;
        }

        public float[] ReadFlatFloats(int accessorIndex)
        {
            var (buf, start, viewEnd, stride, acc, comps) = Resolve(accessorIndex);
            var result = new float[checked(acc.Count * comps)];
            var compSize = ComponentByteSize(acc.ComponentType);
            if (buf.Length > 0)
            {
                for (var i = 0; i < acc.Count; i++)
                {
                    var elemBase = start + (long)i * stride;
                    for (var c = 0; c < comps; c++)
                    {
                        var off = elemBase + (long)c * compSize;
                        if (off >= 0 && off + compSize <= viewEnd)
                            result[i * comps + c] = ReadComponentAsFloat(buf.AsSpan((int)off, compSize), acc.ComponentType, acc.Normalized);
                    }
                }
            }
            ApplySparseFloats(acc, comps, result);
            return result;
        }

        private bool TryResolveSparse(
            SparseAccessorInfo sp,
            out byte[] idxBuf, out long idxStart, out long idxEnd, out int idxCompSize,
            out byte[] valBuf, out long valStart, out long valEnd)
        {
            idxBuf = []; idxStart = 0; idxEnd = 0; idxCompSize = 2;
            valBuf = []; valStart = 0; valEnd = 0;
            if (sp.Count <= 0 || sp.Count > MaxAccessorElements) return false;
            if (sp.IndicesBufferView < 0 || sp.IndicesBufferView >= views.Count) return false;
            if (sp.ValuesBufferView < 0 || sp.ValuesBufferView >= views.Count) return false;
            if (sp.IndicesComponentType is not (5121 or 5123 or 5125))
            {
                diagnostics.Add(new("accessor_sparse_invalid_index_type",
                    $"Sparse accessor uses invalid index componentType {sp.IndicesComponentType}; skipped."));
                return false;
            }
            var idxBv = views[sp.IndicesBufferView];
            var valBv = views[sp.ValuesBufferView];
            if (idxBv.Buffer < 0 || idxBv.Buffer >= buffers.Count || valBv.Buffer < 0 || valBv.Buffer >= buffers.Count) return false;
            if (idxBv.ByteOffset < 0 || idxBv.ByteLength < 0 || sp.IndicesByteOffset < 0 ||
                valBv.ByteOffset < 0 || valBv.ByteLength < 0 || sp.ValuesByteOffset < 0) return false;

            idxBuf = buffers[idxBv.Buffer];
            valBuf = buffers[valBv.Buffer];
            idxStart = (long)idxBv.ByteOffset + sp.IndicesByteOffset;
            idxEnd = Math.Min((long)idxBuf.Length, (long)idxBv.ByteOffset + idxBv.ByteLength);
            valStart = (long)valBv.ByteOffset + sp.ValuesByteOffset;
            valEnd = Math.Min((long)valBuf.Length, (long)valBv.ByteOffset + valBv.ByteLength);
            idxCompSize = ComponentByteSize(sp.IndicesComponentType);
            return true;
        }

        private void ApplySparseFloats(AccessorInfo acc, int comps, float[] destination)
        {
            if (acc.Sparse is not { } sp) return;
            if (!TryResolveSparse(sp, out var idxBuf, out var idxStart, out var idxEnd, out var idxCompSize,
                out var valBuf, out var valStart, out var valEnd)) return;

            var valCompSize = ComponentByteSize(acc.ComponentType);
            var valElemSize = (long)comps * valCompSize;
            for (var i = 0; i < sp.Count; i++)
            {
                var idxOff = idxStart + (long)i * idxCompSize;
                if (idxOff + idxCompSize > idxEnd) break;
                var targetElem = ReadComponentAsUInt(idxBuf.AsSpan((int)idxOff, idxCompSize), sp.IndicesComponentType);
                if (targetElem >= (uint)acc.Count) continue;

                var valElemBase = valStart + i * valElemSize;
                for (var c = 0; c < comps; c++)
                {
                    var off = valElemBase + (long)c * valCompSize;
                    if (off >= 0 && off + valCompSize <= valEnd)
                        destination[(int)targetElem * comps + c] = ReadComponentAsFloat(valBuf.AsSpan((int)off, valCompSize), acc.ComponentType, acc.Normalized);
                }
            }
        }

        public Vector2[] ReadVec2(int accessorIndex)
        {
            var flat = ReadFlatFloats(accessorIndex);
            var count = flat.Length / 2;
            var result = new Vector2[count];
            for (var i = 0; i < count; i++)
                result[i] = new Vector2(flat[i * 2], flat[i * 2 + 1]);
            return result;
        }

        public Vector3[] ReadVec3(int accessorIndex)
        {
            var flat = ReadFlatFloats(accessorIndex);
            var count = flat.Length / 3;
            var result = new Vector3[count];
            for (var i = 0; i < count; i++)
                result[i] = new Vector3(flat[i * 3], flat[i * 3 + 1], flat[i * 3 + 2]);
            return result;
        }

        public Vector4[] ReadVec4(int accessorIndex)
        {
            var flat = ReadFlatFloats(accessorIndex);
            var count = flat.Length / 4;
            var result = new Vector4[count];
            for (var i = 0; i < count; i++)
                result[i] = new Vector4(flat[i * 4], flat[i * 4 + 1], flat[i * 4 + 2], flat[i * 4 + 3]);
            return result;
        }

        public Vector4[] ReadColorVec4(int accessorIndex)
        {
            var (_, _, _, _, acc, comps) = Resolve(accessorIndex);
            var flat = ReadFlatFloats(accessorIndex);
            var result = new Vector4[acc.Count];
            if (comps == 3)
            {
                for (var i = 0; i < acc.Count; i++)
                    result[i] = new Vector4(flat[i * 3], flat[i * 3 + 1], flat[i * 3 + 2], 1f);
            }
            else if (comps >= 4)
            {
                for (var i = 0; i < acc.Count; i++)
                    result[i] = new Vector4(flat[i * comps], flat[i * comps + 1], flat[i * comps + 2], flat[i * comps + 3]);
            }
            else
            {
                diagnostics.Add(new("mesh_invalid_color_type", $"COLOR_0 accessor {accessorIndex} uses unexpected type '{acc.Type}'; defaulted to white."));
                Array.Fill(result, Vector4.One);
            }
            return result;
        }

        public uint[] ReadIndices(int accessorIndex)
        {
            var (buf, start, viewEnd, stride, acc, _) = Resolve(accessorIndex);
            var result = new uint[acc.Count];
            var compSize = ComponentByteSize(acc.ComponentType);
            if (buf.Length > 0)
            {
                for (var i = 0; i < acc.Count; i++)
                {
                    var off = start + (long)i * stride;
                    if (off >= 0 && off + compSize <= viewEnd)
                        result[i] = ReadComponentAsUInt(buf.AsSpan((int)off, compSize), acc.ComponentType);
                }
            }
            if (acc.Sparse is { } sp && TryResolveSparse(sp, out var idxBuf, out var idxStart, out var idxEnd, out var idxCompSize,
                out var valBuf, out var valStart, out var valEnd))
            {
                for (var i = 0; i < sp.Count; i++)
                {
                    var idxOff = idxStart + (long)i * idxCompSize;
                    if (idxOff + idxCompSize > idxEnd) break;
                    var targetElem = ReadComponentAsUInt(idxBuf.AsSpan((int)idxOff, idxCompSize), sp.IndicesComponentType);
                    var valOff = valStart + (long)i * compSize;
                    if (targetElem < (uint)acc.Count && valOff >= 0 && valOff + compSize <= valEnd)
                        result[targetElem] = ReadComponentAsUInt(valBuf.AsSpan((int)valOff, compSize), acc.ComponentType);
                }
            }
            return result;
        }

        public ushort[] ReadJoints4(int accessorIndex)
        {
            var (buf, start, viewEnd, stride, acc, comps) = Resolve(accessorIndex);
            var result = new ushort[checked(acc.Count * 4)];
            var compSize = ComponentByteSize(acc.ComponentType);
            var readComps = Math.Min(comps, 4);
            if (buf.Length > 0)
            {
                for (var i = 0; i < acc.Count; i++)
                {
                    var elemBase = start + (long)i * stride;
                    for (var c = 0; c < readComps; c++)
                    {
                        var off = elemBase + (long)c * compSize;
                        if (off >= 0 && off + compSize <= viewEnd)
                            result[i * 4 + c] = (ushort)Math.Min(ushort.MaxValue, ReadComponentAsUInt(buf.AsSpan((int)off, compSize), acc.ComponentType));
                    }
                }
            }
            if (acc.Sparse is { } sp && TryResolveSparse(sp, out var idxBuf, out var idxStart, out var idxEnd, out var idxCompSize,
                out var valBuf, out var valStart, out var valEnd))
            {
                var valElemSize = (long)comps * compSize;
                for (var i = 0; i < sp.Count; i++)
                {
                    var idxOff = idxStart + (long)i * idxCompSize;
                    if (idxOff + idxCompSize > idxEnd) break;
                    var targetElem = ReadComponentAsUInt(idxBuf.AsSpan((int)idxOff, idxCompSize), sp.IndicesComponentType);
                    if (targetElem >= (uint)acc.Count) continue;
                    var valElemBase = valStart + i * valElemSize;
                    for (var c = 0; c < readComps; c++)
                    {
                        var off = valElemBase + (long)c * compSize;
                        if (off >= 0 && off + compSize <= valEnd)
                            result[(int)targetElem * 4 + c] = (ushort)Math.Min(ushort.MaxValue, ReadComponentAsUInt(valBuf.AsSpan((int)off, compSize), acc.ComponentType));
                    }
                }
            }
            return result;
        }

        public Matrix4x4[] ReadMat4(int accessorIndex)
        {
            var flat = ReadFlatFloats(accessorIndex);
            var count = flat.Length / 16;
            var result = new Matrix4x4[count];
            for (var i = 0; i < count; i++)
            {
                var o = i * 16;
                // glTF stores 4x4 column-major (translation at 12..14), matching System.Numerics row-vector storage directly.
                result[i] = new Matrix4x4(
                    flat[o + 0], flat[o + 1], flat[o + 2], flat[o + 3],
                    flat[o + 4], flat[o + 5], flat[o + 6], flat[o + 7],
                    flat[o + 8], flat[o + 9], flat[o + 10], flat[o + 11],
                    flat[o + 12], flat[o + 13], flat[o + 14], flat[o + 15]);
            }
            return result;
        }
    }

    private static Matrix4x4 ReadMatrixFromJsonArray(JsonElement arr)
    {
        var f = new float[16];
        var i = 0;
        foreach (var item in arr.EnumerateArray())
        {
            if (i >= 16) break;
            if (item.ValueKind == JsonValueKind.Number && item.TryGetSingle(out var v) && float.IsFinite(v))
                f[i] = v;
            i++;
        }
        return i < 16 ? Matrix4x4.Identity : new Matrix4x4(
            f[0], f[1], f[2], f[3],
            f[4], f[5], f[6], f[7],
            f[8], f[9], f[10], f[11],
            f[12], f[13], f[14], f[15]);
    }

    private static int GetInt(JsonElement obj, string name, int fallback) =>
        obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var res) ? res : fallback;

    private static float GetFloat(JsonElement obj, string name, float fallback) =>
        obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetSingle(out var res) && float.IsFinite(res) ? res : fallback;

    private static bool GetBool(JsonElement obj, string name, bool fallback) =>
        obj.TryGetProperty(name, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : fallback;

    private static string GetString(JsonElement obj, string name, string fallback) =>
        obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? fallback : fallback;

    private static int[] GetIntArray(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out var arr) || arr.ValueKind != JsonValueKind.Array) return [];
        var list = new List<int>();
        foreach (var e in arr.EnumerateArray())
            if (e.ValueKind == JsonValueKind.Number && e.TryGetInt32(out var res)) list.Add(res);
        return list.ToArray();
    }

    private static float[] GetFloatArray(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out var arr) || arr.ValueKind != JsonValueKind.Array) return [];
        var list = new List<float>();
        foreach (var e in arr.EnumerateArray())
            if (e.ValueKind == JsonValueKind.Number && e.TryGetSingle(out var res) && float.IsFinite(res)) list.Add(res);
        return list.ToArray();
    }

    private static Vector3 GetVec3(JsonElement obj, string name, Vector3 fallback)
    {
        if (!obj.TryGetProperty(name, out var arr) || arr.ValueKind != JsonValueKind.Array) return fallback;
        var f = GetFloatArray(obj, name);
        return f.Length >= 3 ? new Vector3(f[0], f[1], f[2]) : fallback;
    }

    private static Vector4 GetVec4(JsonElement obj, string name, Vector4 fallback)
    {
        if (!obj.TryGetProperty(name, out var arr) || arr.ValueKind != JsonValueKind.Array) return fallback;
        var f = GetFloatArray(obj, name);
        return f.Length >= 4 ? new Vector4(f[0], f[1], f[2], f[3])
            : f.Length == 3 ? new Vector4(f[0], f[1], f[2], fallback.W)
            : fallback;
    }

    private static Vector3 ReadXyzObject(JsonElement parent, string name, Vector3 fallback)
    {
        if (!parent.TryGetProperty(name, out var obj) || obj.ValueKind != JsonValueKind.Object) return fallback;
        return new Vector3(
            GetFloat(obj, "x", fallback.X),
            GetFloat(obj, "y", fallback.Y),
            GetFloat(obj, "z", fallback.Z));
    }
}

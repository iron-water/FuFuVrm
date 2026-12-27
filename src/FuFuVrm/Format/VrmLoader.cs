using System.Buffers.Binary;
using System.Numerics;
using System.Text.Json;

namespace FuFuVrm;

/// <summary>
/// Loads glTF 2.0 (.glb), VRM 0.x (.vrm), VRM 1.0 (.vrm), and VRM Animation (.vrma) binary files
/// into <see cref="VrmDocument"/> / <see cref="VrmAnimationClip"/> using only .NET BCL APIs.
/// </summary>
public static class VrmLoader
{
    public static VrmDocument LoadFromFile(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var bytes = File.ReadAllBytes(path);
        return LoadFromBytes(bytes);
    }

    public static VrmDocument LoadFromStream(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        var chunks = GlbContainer.Read(stream);
        return ParseDocument(chunks.JsonUtf8, chunks.BinaryBuffer);
    }

    public static VrmDocument LoadFromBytes(ReadOnlySpan<byte> bytes)
    {
        var chunks = GlbContainer.Read(bytes);
        return ParseDocument(chunks.JsonUtf8, chunks.BinaryBuffer);
    }

    public static IReadOnlyList<VrmAnimationClip> LoadAnimationsFromBytes(ReadOnlySpan<byte> bytes)
    {
        var doc = LoadFromBytes(bytes);
        return doc.Animations;
    }

    public static IReadOnlyList<VrmAnimationClip> LoadAnimationsFromFile(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return LoadAnimationsFromBytes(File.ReadAllBytes(path));
    }

    private static VrmDocument ParseDocument(byte[] jsonUtf8, byte[] binBuffer)
    {
        using var json = JsonDocument.Parse(jsonUtf8);
        var root = json.RootElement;

        var buffers = ParseBuffers(root, binBuffer);
        var bufferViews = ParseBufferViews(root);
        var accessors = ParseAccessors(root);
        var reader = new AccessorReader(buffers, bufferViews, accessors);

        var textures = ParseTextures(root, buffers, bufferViews);
        var materials = ParseMaterials(root);
        var meshes = ParseMeshes(root, reader);
        var nodes = ParseNodes(root);
        var rootNodes = ParseSceneRoots(root, nodes);
        var skins = ParseSkins(root, reader);

        var humanoid = new Dictionary<HumanoidBone, int>();
        var expressions = new Dictionary<string, VrmExpression>(StringComparer.OrdinalIgnoreCase);
        var colliders = new List<VrmCollider>();
        var springChains = new List<VrmSpringBoneChain>();
        var diagnostics = new List<VrmDiagnostic>();
        var lookAt = new VrmLookAtSpec();
        var spec = VrmSpecVersion.GltfOnly;
        var title = "Untitled";
        var version = string.Empty;
        var author = string.Empty;
        var license = string.Empty;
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
                ParseVrm1Metadata(vrm1, ref title, ref version, ref author, ref license);
                ParseVrm1Humanoid(vrm1, humanoid, nodes.Count, diagnostics);
                ParseVrm1Expressions(vrm1, nodes, meshes, materials.Count, expressions, diagnostics);
                lookAt = ParseVrm1LookAt(vrm1);
                if (extensions.TryGetProperty("VRMC_springBone", out var spring1))
                    ParseVrm1SpringBones(spring1, colliders, springChains);
            }
            else if (extensions.TryGetProperty("VRM", out var vrm0) && vrm0.ValueKind == JsonValueKind.Object)
            {
                spec = VrmSpecVersion.Vrm0;
                ParseVrm0Metadata(vrm0, ref title, ref version, ref author, ref license);
                ParseVrm0Humanoid(vrm0, humanoid, nodes.Count, diagnostics);
                ParseVrm0Expressions(vrm0, meshes, expressions, diagnostics);
                lookAt = ParseVrm0LookAt(vrm0);
                ParseVrm0SpringBones(vrm0, nodes, colliders, springChains);
                ApplyVrm0MaterialOverrides(vrm0, materials);
            }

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
            Metadata = new VrmMetadata(title, version, author, license, spec),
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
            Diagnostics = diagnostics,
            VrmaLookAtNodeIndex = vrmaLookAtNode,
            VrmaLookAtOffsetFromHeadBone = vrmaLookAtOffset
        };
        foreach (var clip in document.Animations)
            clip.SourceDocument = document;
        return document;
    }

    private static List<byte[]> ParseBuffers(JsonElement root, byte[] binChunk)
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
            {
                var uri = uriEl.GetString() ?? string.Empty;
                var comma = uri.IndexOf(',');
                if (uri.StartsWith("data:", StringComparison.OrdinalIgnoreCase) && comma >= 0)
                    result.Add(Convert.FromBase64String(uri[(comma + 1)..]));
                else
                    result.Add([]);
            }
            else if (idx == 0)
            {
                result.Add(binChunk);
            }
            else
            {
                result.Add([]);
            }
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
        List<BufferViewInfo> views)
    {
        var images = new List<VrmTextureImage>();
        if (root.TryGetProperty("images", out var imgArr) && imgArr.ValueKind == JsonValueKind.Array)
        {
            var i = 0;
            foreach (var img in imgArr.EnumerateArray())
            {
                var name = GetString(img, "name", $"image_{i}");
                var mime = GetString(img, "mimeType", "image/png");
                byte[] bytes = [];

                var bvIndex = GetInt(img, "bufferView", -1);
                if (bvIndex >= 0 && bvIndex < views.Count)
                {
                    var bv = views[bvIndex];
                    if (bv.Buffer >= 0 && bv.Buffer < buffers.Count)
                    {
                        var buf = buffers[bv.Buffer];
                        if (bv.ByteOffset >= 0 && bv.ByteOffset + bv.ByteLength <= buf.Length)
                            bytes = buf.AsSpan(bv.ByteOffset, bv.ByteLength).ToArray();
                    }
                }
                else if (img.TryGetProperty("uri", out var uriEl) && uriEl.ValueKind == JsonValueKind.String)
                {
                    var uri = uriEl.GetString() ?? string.Empty;
                    var comma = uri.IndexOf(',');
                    if (uri.StartsWith("data:", StringComparison.OrdinalIgnoreCase) && comma >= 0)
                        bytes = Convert.FromBase64String(uri[(comma + 1)..]);
                }

                images.Add(new VrmTextureImage { Name = name, MimeType = mime, EncodedBytes = bytes });
                i++;
            }
        }

        // Map glTF textures[] -> source image bytes (preserving glTF texture index addressing).
        if (!root.TryGetProperty("textures", out var texArr) || texArr.ValueKind != JsonValueKind.Array)
            return images;

        var result = new List<VrmTextureImage>();
        var tIdx = 0;
        foreach (var tex in texArr.EnumerateArray())
        {
            var src = GetInt(tex, "source", -1);
            if (src >= 0 && src < images.Count)
                result.Add(images[src]);
            else
                result.Add(new VrmTextureImage { Name = $"empty_tex_{tIdx}", MimeType = "image/png", EncodedBytes = [] });
            tIdx++;
        }
        return result;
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
            var shadeColor = new Vector3(0.62f, 0.70f, 0.84f);
            var shadeTex = -1;
            var rimColor = new Vector3(0.224f, 0.773f, 0.733f);
            var rimPower = 3.2f;
            var outlineWidth = 1.0f;
            var outlineColor = new Vector3(0.04f, 0.06f, 0.11f);
            var isUnlit = false;

            if (mat.TryGetProperty("pbrMetallicRoughness", out var pbr) && pbr.ValueKind == JsonValueKind.Object)
            {
                baseColor = GetVec4(pbr, "baseColorFactor", Vector4.One);
                if (pbr.TryGetProperty("baseColorTexture", out var bct) && bct.ValueKind == JsonValueKind.Object)
                    baseTex = GetInt(bct, "index", -1);
            }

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
            var transparentWithZWrite = false;
            var renderQueue = -1;

            if (mat.TryGetProperty("extensions", out var exts) && exts.ValueKind == JsonValueKind.Object)
            {
                if (exts.TryGetProperty("KHR_materials_unlit", out _))
                    isUnlit = true;

                if (exts.TryGetProperty("VRMC_materials_mtoon", out var mtoon) && mtoon.ValueKind == JsonValueKind.Object)
                {
                    // KHR_materials_unlit is the fallback for implementations without MToon.
                    isUnlit = false;
                    if (alphaMode == VrmAlphaMode.Blend)
                    {
                        transparentWithZWrite = GetBool(mtoon, "transparentWithZWrite", false);
                        var offset = GetInt(mtoon, "renderQueueOffsetNumber", 0);
                        renderQueue = transparentWithZWrite ? 2501 + Math.Clamp(offset, 0, 9) : 3000 + Math.Clamp(offset, -9, 0);
                    }
                    shadeColor = GetVec3(mtoon, "shadeColorFactor", Vector3.One);
                    if (mtoon.TryGetProperty("shadeMultiplyTexture", out var smt) && smt.ValueKind == JsonValueKind.Object)
                        shadeTex = GetInt(smt, "index", -1);
                    var parametricRim = GetVec3(mtoon, "parametricRimColorFactor", Vector3.Zero);
                    if (parametricRim.LengthSquared() > 1e-5f)
                        rimColor = parametricRim;
                    rimPower = GetFloat(mtoon, "parametricRimFresnelPowerFactor", rimPower);
                    var outlineMode = GetString(mtoon, "outlineWidthMode", "none");
                    outlineWidth = outlineMode.Equals("none", StringComparison.OrdinalIgnoreCase)
                        ? 0f
                        : Math.Clamp(GetFloat(mtoon, "outlineWidthFactor", 0.005f) * 200f, 0.25f, 3.0f);
                    outlineColor = GetVec3(mtoon, "outlineColorFactor", outlineColor);
                }
            }

            list.Add(new VrmMaterial
            {
                Name = name,
                BaseColorFactor = baseColor,
                ShadeColorFactor = shadeColor,
                EmissiveFactor = emissive,
                RimColorFactor = rimColor,
                RimPower = rimPower,
                OutlineWidth = outlineWidth,
                OutlineColor = outlineColor,
                BaseColorTextureIndex = baseTex,
                ShadeTextureIndex = shadeTex,
                AlphaMode = alphaMode,
                AlphaCutoff = alphaCutoff,
                TransparentWithZWrite = transparentWithZWrite,
                RenderQueue = renderQueue,
                DoubleSided = doubleSided,
                IsUnlit = isUnlit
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
            var shade = existing.ShadeColorFactor;
            var rim = existing.RimColorFactor;
            var outlineColor = existing.OutlineColor;
            var outlineWidth = existing.OutlineWidth;
            var rimPower = existing.RimPower;
            var shadeTex = existing.ShadeTextureIndex;
            var baseTex = existing.BaseColorTextureIndex;
            var shader = GetString(mp, "shader", "");
            var alphaMode = existing.AlphaMode;
            var transparentWithZWrite = shader == "VRM/UnlitTransparentZWrite";
            if (transparentWithZWrite || shader == "VRM/UnlitTransparent") alphaMode = VrmAlphaMode.Blend;
            if (mp.TryGetProperty("textureProperties", out var tex) && tex.ValueKind == JsonValueKind.Object)
            {
                shadeTex = GetInt(tex, "_ShadeTexture", shadeTex);
                baseTex = GetInt(tex, "_MainTex", baseTex);
            }

            if (mp.TryGetProperty("vectorProperties", out var vecs) && vecs.ValueKind == JsonValueKind.Object)
            {
                if (vecs.TryGetProperty("_ShadeColor", out _))
                    shade = GetVec3(vecs, "_ShadeColor", shade);
                if (vecs.TryGetProperty("_RimColor", out _))
                {
                    var rc = GetVec3(vecs, "_RimColor", Vector3.Zero);
                    if (rc.LengthSquared() > 1e-5f) rim = rc;
                }
                if (vecs.TryGetProperty("_OutlineColor", out _))
                    outlineColor = GetVec3(vecs, "_OutlineColor", outlineColor);
            }

            if (mp.TryGetProperty("floatProperties", out var floats) && floats.ValueKind == JsonValueKind.Object)
            {
                if (shader == "VRM/MToon")
                {
                    // VRM 0.x mode 3 is alpha blending with depth writes, not MASK or OPAQUE.
                    var mode = GetFloat(floats, "_BlendMode", -1f);
                    if (mode is 2f or 3f) alphaMode = VrmAlphaMode.Blend;
                    transparentWithZWrite = alphaMode == VrmAlphaMode.Blend &&
                        GetFloat(floats, "_ZWrite", mode == 3f ? 1f : 0f) > .5f;
                }
                var outlineMode = GetFloat(floats, "_OutlineWidthMode", 1f);
                if (outlineMode < 0.5f)
                    outlineWidth = 0f;
                else if (floats.TryGetProperty("_OutlineWidth", out _))
                    outlineWidth = Math.Clamp(GetFloat(floats, "_OutlineWidth", 0.5f) * 2f, 0.25f, 3.0f);
                if (floats.TryGetProperty("_RimFresnelPower", out _))
                    rimPower = Math.Clamp(GetFloat(floats, "_RimFresnelPower", rimPower), 0.5f, 16f);
            }

            materials[idx] = new VrmMaterial
            {
                Name = existing.Name,
                BaseColorFactor = existing.BaseColorFactor,
                ShadeColorFactor = shade,
                EmissiveFactor = existing.EmissiveFactor,
                RimColorFactor = rim,
                RimPower = rimPower,
                OutlineWidth = outlineWidth,
                OutlineColor = outlineColor,
                BaseColorTextureIndex = baseTex,
                ShadeTextureIndex = shadeTex,
                AlphaMode = alphaMode,
                AlphaCutoff = existing.AlphaCutoff,
                TransparentWithZWrite = transparentWithZWrite,
                RenderQueue = alphaMode == VrmAlphaMode.Blend ? GetInt(mp, "renderQueue", -1) : -1,
                DoubleSided = existing.DoubleSided,
                IsUnlit = existing.IsUnlit && shader != "VRM/MToon"
            };
            idx++;
        }
    }

    private static List<VrmMesh> ParseMeshes(JsonElement root, AccessorReader reader)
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
                targetNames = tn.EnumerateArray().Select(e => e.GetString() ?? string.Empty).ToArray();
            }

            var primitives = new List<VrmPrimitive>();
            if (meshEl.TryGetProperty("primitives", out var primArr) && primArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var primEl in primArr.EnumerateArray())
                {
                    if (!primEl.TryGetProperty("attributes", out var attrs) || attrs.ValueKind != JsonValueKind.Object)
                        continue;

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
                    }
                    else
                    {
                        indices = new uint[vCount];
                        for (uint i = 0; i < (uint)vCount; i++) indices[i] = i;
                    }

                    var normAcc = GetInt(attrs, "NORMAL", -1);
                    var normals = normAcc >= 0 ? reader.ReadVec3(normAcc) : ComputeSmoothNormals(positions, indices);

                    var uvAcc = GetInt(attrs, "TEXCOORD_0", -1);
                    var texCoords = uvAcc >= 0 ? reader.ReadVec2(uvAcc) : new Vector2[vCount];

                    var colAcc = GetInt(attrs, "COLOR_0", -1);
                    var colors = colAcc >= 0 ? reader.ReadColorVec4(colAcc) : null;

                    var jointAcc = GetInt(attrs, "JOINTS_0", -1);
                    var weightAcc = GetInt(attrs, "WEIGHTS_0", -1);
                    var jointIndices = jointAcc >= 0 ? reader.ReadJoints4(jointAcc) : new ushort[vCount * 4];
                    Vector4[] jointWeights;
                    if (weightAcc >= 0)
                    {
                        jointWeights = reader.ReadVec4(weightAcc);
                        for (var i = 0; i < jointWeights.Length; i++)
                        {
                            var w = jointWeights[i];
                            var sum = w.X + w.Y + w.Z + w.W;
                            jointWeights[i] = sum > 1e-6f ? w / sum : new Vector4(1f, 0f, 0f, 0f);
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
                            var tPos = tPosAcc >= 0 ? reader.ReadVec3(tPosAcc) : new Vector3[vCount];
                            var tNorm = tNormAcc >= 0 ? reader.ReadVec3(tNormAcc) : null;
                            var tName = tIdx < targetNames.Length ? targetNames[tIdx] : $"target_{tIdx}";
                            morphTargets.Add(new VrmMorphTarget
                            {
                                Name = tName,
                                PositionDeltas = tPos,
                                NormalDeltas = tNorm
                            });
                            tIdx++;
                        }
                    }

                    primitives.Add(new VrmPrimitive
                    {
                        Positions = positions,
                        Normals = normals,
                        TexCoords = texCoords,
                        Colors = colors,
                        JointIndices = jointIndices,
                        JointWeights = jointWeights,
                        Indices = indices,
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

    private static List<VrmNode> ParseNodes(JsonElement root)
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
                if (Matrix4x4.Decompose(m, out var ds, out var dr, out var dt))
                {
                    translation = dt;
                    rotation = VrmMath.SafeNormalize(dr);
                    scale = ds;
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
                    nodes[child].ParentIndex = i;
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

    private static List<VrmSkin> ParseSkins(JsonElement root, AccessorReader reader)
    {
        var skins = new List<VrmSkin>();
        if (!root.TryGetProperty("skins", out var arr) || arr.ValueKind != JsonValueKind.Array)
            return skins;

        var idx = 0;
        foreach (var skinEl in arr.EnumerateArray())
        {
            var joints = GetIntArray(skinEl, "joints");
            var ibmAcc = GetInt(skinEl, "inverseBindMatrices", -1);
            Matrix4x4[] ibms;
            if (ibmAcc >= 0)
            {
                ibms = reader.ReadMat4(ibmAcc);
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

    private static void ParseVrm0Metadata(JsonElement vrm0, ref string title, ref string version, ref string author, ref string license)
    {
        if (!vrm0.TryGetProperty("meta", out var meta) || meta.ValueKind != JsonValueKind.Object) return;
        title = GetString(meta, "title", title);
        version = GetString(meta, "version", version);
        author = GetString(meta, "author", author);
        license = GetString(meta, "licenseName", license);
    }

    private static void ParseVrm1Metadata(JsonElement vrm1, ref string title, ref string version, ref string author, ref string license)
    {
        if (!vrm1.TryGetProperty("meta", out var meta) || meta.ValueKind != JsonValueKind.Object) return;
        title = GetString(meta, "name", title);
        version = GetString(meta, "version", version);
        if (meta.TryGetProperty("authors", out var authors) && authors.ValueKind == JsonValueKind.Array)
            author = string.Join(", ", authors.EnumerateArray().Select(a => a.GetString()).Where(s => !string.IsNullOrWhiteSpace(s)));
        license = GetString(meta, "licenseUrl", GetString(meta, "commercialUsage", license));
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

    private static bool TryParseVrm0HumanoidBone(string name, out HumanoidBone bone)
    {
        // VRM 0.x thumb chain: Proximal -> Metacarpal, Intermediate -> Proximal, Distal -> Distal.
        switch (name.Trim().ToLowerInvariant())
        {
            case "leftthumbproximal": bone = HumanoidBone.LeftThumbMetacarpal; return true;
            case "leftthumbintermediate": bone = HumanoidBone.LeftThumbProximal; return true;
            case "rightthumbproximal": bone = HumanoidBone.RightThumbMetacarpal; return true;
            case "rightthumbintermediate": bone = HumanoidBone.RightThumbProximal; return true;
        }
        return HumanoidBoneNames.TryParse(name, out bone);
    }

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
        Dictionary<string, VrmExpression> map,
        List<VrmDiagnostic> diagnostics)
    {
        if (!vrm0.TryGetProperty("blendShapeMaster", out var bsm) ||
            !bsm.TryGetProperty("blendShapeGroups", out var groups) ||
            groups.ValueKind != JsonValueKind.Array)
            return;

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

            map[rawName] = new VrmExpression
            {
                Name = rawName,
                IsBinary = GetBool(group, "isBinary", false),
                MorphBindings = bindings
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

    private static VrmLookAtSpec ParseVrm0LookAt(JsonElement vrm0)
    {
        if (!vrm0.TryGetProperty("firstPerson", out var fp) || fp.ValueKind != JsonValueKind.Object)
            return new VrmLookAtSpec();

        // A first-person camera alone does not declare gaze. Preserve the procedural fallback there.
        if (!fp.TryGetProperty("lookAtTypeName", out _) && !fp.TryGetProperty("lookAtHorizontalInner", out _) &&
            !fp.TryGetProperty("lookAtHorizontalOuter", out _) && !fp.TryGetProperty("lookAtVerticalUp", out _) &&
            !fp.TryGetProperty("lookAtVerticalDown", out _)) return new VrmLookAtSpec();

        var expressions = GetString(fp, "lookAtTypeName", "Bone") == "BlendShape";
        return ReadLookAtMaps(fp, expressions, "lookAt", "xRange", "yRange");
    }

    private static VrmLookAtSpec ParseVrm1LookAt(JsonElement vrm1)
    {
        if (!vrm1.TryGetProperty("lookAt", out var la) || la.ValueKind != JsonValueKind.Object)
            return new VrmLookAtSpec();

        var expressions = GetString(la, "type", "bone") == "expression";
        return ReadLookAtMaps(la, expressions, "rangeMap", "inputMaxValue", "outputScale");
    }

    // Both formats describe linear input/output ranges. 0.x custom curve tangents are not evaluated.
    private static VrmLookAtSpec ReadLookAtMaps(JsonElement parent, bool expressions, string prefix,
        string inputName, string outputName)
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
            InputMaxDegrees = new(inner.Input, outer.Input, up.Input, down.Input)
        };
    }

    private static void ParseVrm0SpringBones(
        JsonElement vrm0,
        List<VrmNode> nodes,
        List<VrmCollider> colliders,
        List<VrmSpringBoneChain> chains)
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
                if (cg.TryGetProperty("colliders", out var colArr) && colArr.ValueKind == JsonValueKind.Array)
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
            var stiffness = GetFloat(bg, "stiffiness", GetFloat(bg, "stiffness", 1.0f));
            var gravityPower = GetFloat(bg, "gravityPower", 0.35f);
            var gravityDir = VrmMath.SafeNormalize(ReadXyzObject(bg, "gravityDir", new Vector3(0f, -1f, 0f)), -Vector3.UnitY);
            var dragForce = Math.Clamp(GetFloat(bg, "dragForce", 0.4f), 0.01f, 0.99f);
            var hitRadius = Math.Max(0.002f, GetFloat(bg, "hitRadius", 0.02f));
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
                        CenterNodeIndex = GetInt(bg, "center", -1),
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

        void Walk(int startNode)
        {
            var current = startNode;
            var path = new List<int> { current };
            visited.Add(current);

            var guard = 0;
            while (guard++ < 64)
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

                // Branch point: emit linear trunk (if >= 2 nodes), then start independent chains per branch
                // so sibling chains do not fight over the shared branch node's LocalRotation.
                if (path.Count >= 2)
                    chains.Add(path.ToArray());

                foreach (var child in children)
                {
                    if (child < 0 || child >= nodes.Count || visited.Contains(child)) continue;
                    if (nodes[child].Children.Length > 0)
                    {
                        Walk(child);
                    }
                    else if (path.Count == 1 && visited.Add(child))
                    {
                        chains.Add([current, child]);
                    }
                }
                return;
            }

            if (path.Count >= 2) chains.Add(path.ToArray());
        }

        Walk(rootNode);
        return chains;
    }

    private static void ParseVrm1SpringBones(
        JsonElement spring1,
        List<VrmCollider> colliders,
        List<VrmSpringBoneChain> chains)
    {
        if (spring1.TryGetProperty("colliders", out var colArr) && colArr.ValueKind == JsonValueKind.Array)
        {
            foreach (var col in colArr.EnumerateArray())
            {
                var node = GetInt(col, "node", -1);
                var shapeKind = VrmColliderShape.Sphere;
                var offset = Vector3.Zero;
                var tail = Vector3.Zero;
                var radius = 0.05f;
                if (col.TryGetProperty("shape", out var shape) && shape.ValueKind == JsonValueKind.Object)
                {
                    if (shape.TryGetProperty("capsule", out var cap) && cap.ValueKind == JsonValueKind.Object)
                    {
                        shapeKind = VrmColliderShape.Capsule;
                        offset = GetVec3(cap, "offset", Vector3.Zero);
                        tail = GetVec3(cap, "tail", offset);
                        radius = Math.Max(0.001f, GetFloat(cap, "radius", 0.05f));
                    }
                    else if (shape.TryGetProperty("sphere", out var sph) && sph.ValueKind == JsonValueKind.Object)
                    {
                        shapeKind = VrmColliderShape.Sphere;
                        offset = GetVec3(sph, "offset", Vector3.Zero);
                        tail = offset;
                        radius = Math.Max(0.001f, GetFloat(sph, "radius", 0.05f));
                    }
                }
                colliders.Add(new VrmCollider(node, shapeKind, offset, tail, radius));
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
                    if (nodeIdx < 0) continue;
                    joints.Add(nodeIdx);
                    settings.Add(new VrmSpringJoint(
                        Math.Max(0f, GetFloat(j, "stiffness", 1f)),
                        Math.Max(0f, GetFloat(j, "gravityPower", 0f)),
                        VrmMath.SafeNormalize(GetVec3(j, "gravityDir", -Vector3.UnitY), -Vector3.UnitY),
                        Math.Clamp(GetFloat(j, "dragForce", 0.5f), 0f, 1f),
                        Math.Max(0f, GetFloat(j, "hitRadius", 0f))));
                }
            }

            var resolvedColliders = new List<int>();
            foreach (var cgIdx in GetIntArray(sp, "colliderGroups"))
            {
                if (cgIdx >= 0 && cgIdx < colliderGroups.Count)
                    resolvedColliders.AddRange(colliderGroups[cgIdx]);
            }

            if (joints.Count >= 2)
            {
                chains.Add(new VrmSpringBoneChain
                {
                    Name = name,
                    JointNodeIndices = joints.ToArray(),
                    CenterNodeIndex = GetInt(sp, "center", -1),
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
        offset = GetVec3(lookAt, "offsetFromHeadBone", Vector3.Zero);
        if (candidate < 0 || candidate >= nodeCount)
        {
            diagnostics.Add(new VrmDiagnostic("vrma_lookat_node_out_of_range",
                $"VRMA lookAt node {candidate} is outside the {nodeCount} node(s) of the animation document; lookAt binding skipped.",
                VrmDiagnosticLevel.Warning, candidate));
            return;
        }
        node = candidate;
    }

    private static List<VrmNodeConstraint> ParseNodeConstraints(
        JsonElement root,
        int nodeCount,
        List<VrmDiagnostic> diagnostics)
    {
        var result = new List<VrmNodeConstraint>();
        if (!root.TryGetProperty("extensions", out var extensions) || extensions.ValueKind != JsonValueKind.Object)
            return result;
        if (!extensions.TryGetProperty("VRMC_node_constraint", out var ext) || ext.ValueKind != JsonValueKind.Object)
            return result;
        if (!ext.TryGetProperty("constraints", out var constraints) || constraints.ValueKind != JsonValueKind.Array)
            return result;

        var index = 0;
        foreach (var entry in constraints.EnumerateArray())
        {
            index++;
            if (!entry.TryGetProperty("constraint", out var constraint) || constraint.ValueKind != JsonValueKind.Object)
            {
                diagnostics.Add(new VrmDiagnostic("node_constraint_invalid_entry",
                    $"VRMC_node_constraint entry #{index} has no constraint object; skipped."));
                continue;
            }

            var hasRotation = constraint.TryGetProperty("rotation", out var rotation) && rotation.ValueKind == JsonValueKind.Object;
            var hasRoll = constraint.TryGetProperty("roll", out var roll) && roll.ValueKind == JsonValueKind.Object;
            var hasAim = constraint.TryGetProperty("aim", out var aim) && aim.ValueKind == JsonValueKind.Object;
            var kindCount = (hasRotation ? 1 : 0) + (hasRoll ? 1 : 0) + (hasAim ? 1 : 0);
            if (kindCount != 1)
            {
                diagnostics.Add(new VrmDiagnostic("node_constraint_invalid_kind",
                    $"VRMC_node_constraint entry #{index} must declare exactly one of rotation/roll/aim; skipped."));
                continue;
            }

            VrmNodeConstraintKind kind;
            JsonElement body;
            if (hasRotation) { kind = VrmNodeConstraintKind.Rotation; body = rotation; }
            else if (hasRoll) { kind = VrmNodeConstraintKind.Roll; body = roll; }
            else { kind = VrmNodeConstraintKind.Aim; body = aim; }

            var source = GetInt(body, "source", -1);
            var destination = GetInt(body, "destination", -1);
            if (source < 0 || source >= nodeCount || destination < 0 || destination >= nodeCount)
            {
                diagnostics.Add(new VrmDiagnostic("node_constraint_node_out_of_range",
                    $"VRMC_node_constraint entry #{index} ({kind}) references source {source} / destination {destination}, outside the {nodeCount} node(s) of the document; skipped.",
                    VrmDiagnosticLevel.Warning, destination));
                continue;
            }

            var weight = GetFloat(body, "weight", 1f);
            if (!float.IsFinite(weight))
            {
                diagnostics.Add(new VrmDiagnostic("node_constraint_invalid_weight",
                    $"VRMC_node_constraint entry #{index} ({kind}) has a non-finite weight; defaulted to 1.",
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
                            $"VRMC_node_constraint entry #{index} has unknown rollAxis '{rawAxis}'; defaulted to X."));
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
                            $"VRMC_node_constraint entry #{index} has unknown aimAxis '{rawAxis}'; defaulted to PositiveZ."));
                        break;
                }
            }

            result.Add(new VrmNodeConstraint
            {
                Kind = kind,
                SourceNodeIndex = source,
                TargetNodeIndex = destination,
                Weight = weight,
                RollAxis = rollAxis,
                AimAxis = aimAxis
            });
        }

        return result;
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
        List<AccessorInfo> accessors)
    {
        private static int ComponentCount(string type) => type switch
        {
            "SCALAR" => 1,
            "VEC2" => 2,
            "VEC3" => 3,
            "VEC4" => 4,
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

        private (byte[] Buffer, int Start, int Stride, AccessorInfo Acc, int Comps) Resolve(int accessorIndex)
        {
            if (accessorIndex < 0 || accessorIndex >= accessors.Count)
                throw new InvalidDataException($"Accessor index {accessorIndex} out of bounds.");
            var acc = accessors[accessorIndex];
            var comps = ComponentCount(acc.Type);
            if (acc.BufferView < 0 || acc.BufferView >= views.Count)
                return ([], 0, comps * ComponentByteSize(acc.ComponentType), acc, comps);
            var bv = views[acc.BufferView];
            var buf = bv.Buffer >= 0 && bv.Buffer < buffers.Count ? buffers[bv.Buffer] : [];
            var elemSize = comps * ComponentByteSize(acc.ComponentType);
            var stride = bv.ByteStride > 0 ? bv.ByteStride : elemSize;
            return (buf, bv.ByteOffset + acc.ByteOffset, stride, acc, comps);
        }

        private static float ReadComponentAsFloat(ReadOnlySpan<byte> src, int componentType, bool normalized) => componentType switch
        {
            5126 => BinaryPrimitives.ReadSingleLittleEndian(src),
            5121 => normalized ? src[0] / 255f : src[0],
            5120 => normalized ? Math.Max(((sbyte)src[0]) / 127f, -1f) : (sbyte)src[0],
            5123 => normalized ? BinaryPrimitives.ReadUInt16LittleEndian(src) / 65535f : BinaryPrimitives.ReadUInt16LittleEndian(src),
            5122 => normalized ? Math.Max(BinaryPrimitives.ReadInt16LittleEndian(src) / 32767f, -1f) : BinaryPrimitives.ReadInt16LittleEndian(src),
            5125 => BinaryPrimitives.ReadUInt32LittleEndian(src),
            _ => 0f
        };

        private static uint ReadComponentAsUInt(ReadOnlySpan<byte> src, int componentType) => componentType switch
        {
            5121 => src[0],
            5123 => BinaryPrimitives.ReadUInt16LittleEndian(src),
            5125 => BinaryPrimitives.ReadUInt32LittleEndian(src),
            5122 => (uint)Math.Max((short)0, BinaryPrimitives.ReadInt16LittleEndian(src)),
            5126 => (uint)Math.Max(0f, BinaryPrimitives.ReadSingleLittleEndian(src)),
            _ => 0u
        };

        public float[] ReadScalars(int accessorIndex)
        {
            var (buf, start, stride, acc, _) = Resolve(accessorIndex);
            var result = new float[acc.Count];
            var compSize = ComponentByteSize(acc.ComponentType);
            if (buf.Length > 0)
            {
                for (var i = 0; i < acc.Count; i++)
                {
                    var off = start + i * stride;
                    if (off + compSize <= buf.Length)
                        result[i] = ReadComponentAsFloat(buf.AsSpan(off, compSize), acc.ComponentType, acc.Normalized);
                }
            }
            ApplySparseFloats(acc, 1, result);
            return result;
        }

        public float[] ReadFlatFloats(int accessorIndex)
        {
            var (buf, start, stride, acc, comps) = Resolve(accessorIndex);
            var result = new float[acc.Count * comps];
            var compSize = ComponentByteSize(acc.ComponentType);
            if (buf.Length > 0)
            {
                for (var i = 0; i < acc.Count; i++)
                {
                    var elemBase = start + i * stride;
                    for (var c = 0; c < comps; c++)
                    {
                        var off = elemBase + c * compSize;
                        if (off + compSize <= buf.Length)
                            result[i * comps + c] = ReadComponentAsFloat(buf.AsSpan(off, compSize), acc.ComponentType, acc.Normalized);
                    }
                }
            }
            ApplySparseFloats(acc, comps, result);
            return result;
        }

        private void ApplySparseFloats(AccessorInfo acc, int comps, float[] destination)
        {
            if (acc.Sparse is not { } sp || sp.Count <= 0) return;
            if (sp.IndicesBufferView < 0 || sp.IndicesBufferView >= views.Count) return;
            if (sp.ValuesBufferView < 0 || sp.ValuesBufferView >= views.Count) return;

            var idxBv = views[sp.IndicesBufferView];
            var valBv = views[sp.ValuesBufferView];
            if (idxBv.Buffer < 0 || idxBv.Buffer >= buffers.Count) return;
            if (valBv.Buffer < 0 || valBv.Buffer >= buffers.Count) return;

            var idxBuf = buffers[idxBv.Buffer];
            var valBuf = buffers[valBv.Buffer];
            var idxStart = idxBv.ByteOffset + sp.IndicesByteOffset;
            var valStart = valBv.ByteOffset + sp.ValuesByteOffset;
            var idxCompSize = ComponentByteSize(sp.IndicesComponentType);
            var valCompSize = ComponentByteSize(acc.ComponentType);
            var valElemSize = comps * valCompSize;

            for (var i = 0; i < sp.Count; i++)
            {
                var idxOff = idxStart + i * idxCompSize;
                if (idxOff + idxCompSize > idxBuf.Length) break;
                var targetElem = (int)ReadComponentAsUInt(idxBuf.AsSpan(idxOff, idxCompSize), sp.IndicesComponentType);
                if (targetElem < 0 || targetElem >= acc.Count) continue;

                var valElemBase = valStart + i * valElemSize;
                for (var c = 0; c < comps; c++)
                {
                    var off = valElemBase + c * valCompSize;
                    if (off + valCompSize <= valBuf.Length)
                        destination[targetElem * comps + c] = ReadComponentAsFloat(valBuf.AsSpan(off, valCompSize), acc.ComponentType, acc.Normalized);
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
            var (_, _, _, acc, comps) = Resolve(accessorIndex);
            var flat = ReadFlatFloats(accessorIndex);
            var result = new Vector4[acc.Count];
            if (comps == 3)
            {
                for (var i = 0; i < acc.Count; i++)
                    result[i] = new Vector4(flat[i * 3], flat[i * 3 + 1], flat[i * 3 + 2], 1f);
            }
            else
            {
                for (var i = 0; i < acc.Count; i++)
                    result[i] = new Vector4(flat[i * 4], flat[i * 4 + 1], flat[i * 4 + 2], flat[i * 4 + 3]);
            }
            return result;
        }

        public uint[] ReadIndices(int accessorIndex)
        {
            var (buf, start, stride, acc, _) = Resolve(accessorIndex);
            var result = new uint[acc.Count];
            if (buf.Length == 0) return result;
            var compSize = ComponentByteSize(acc.ComponentType);
            for (var i = 0; i < acc.Count; i++)
            {
                var off = start + i * stride;
                if (off + compSize <= buf.Length)
                    result[i] = ReadComponentAsUInt(buf.AsSpan(off, compSize), acc.ComponentType);
            }
            return result;
        }

        public ushort[] ReadJoints4(int accessorIndex)
        {
            var (buf, start, stride, acc, comps) = Resolve(accessorIndex);
            var result = new ushort[acc.Count * 4];
            if (buf.Length == 0) return result;
            var compSize = ComponentByteSize(acc.ComponentType);
            var readComps = Math.Min(comps, 4);
            for (var i = 0; i < acc.Count; i++)
            {
                var elemBase = start + i * stride;
                for (var c = 0; c < readComps; c++)
                {
                    var off = elemBase + c * compSize;
                    if (off + compSize <= buf.Length)
                        result[i * 4 + c] = (ushort)ReadComponentAsUInt(buf.AsSpan(off, compSize), acc.ComponentType);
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
            f[i++] = item.GetSingle();
        }
        return new Matrix4x4(
            f[0], f[1], f[2], f[3],
            f[4], f[5], f[6], f[7],
            f[8], f[9], f[10], f[11],
            f[12], f[13], f[14], f[15]);
    }

    private static int GetInt(JsonElement obj, string name, int fallback) =>
        obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : fallback;

    private static float GetFloat(JsonElement obj, string name, float fallback) =>
        obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetSingle() : fallback;

    private static bool GetBool(JsonElement obj, string name, bool fallback) =>
        obj.TryGetProperty(name, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : fallback;

    private static string GetString(JsonElement obj, string name, string fallback) =>
        obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? fallback : fallback;

    private static int[] GetIntArray(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out var arr) || arr.ValueKind != JsonValueKind.Array) return [];
        var list = new List<int>();
        foreach (var e in arr.EnumerateArray())
            if (e.ValueKind == JsonValueKind.Number) list.Add(e.GetInt32());
        return list.ToArray();
    }

    private static float[] GetFloatArray(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out var arr) || arr.ValueKind != JsonValueKind.Array) return [];
        var list = new List<float>();
        foreach (var e in arr.EnumerateArray())
            if (e.ValueKind == JsonValueKind.Number) list.Add(e.GetSingle());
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

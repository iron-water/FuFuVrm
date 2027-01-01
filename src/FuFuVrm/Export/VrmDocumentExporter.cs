using System.Buffers.Binary;
using System.Numerics;
using System.Text.Encodings.Web;
using System.Text.Json;
using FuFuVrm.MToon;
using FuFuVrm.Spec;

namespace FuFuVrm.Export;

using SpecExpression = FuFuVrm.Spec.VrmExpression;

public sealed record VrmExportResult(
    string Vrm1Json,
    byte[] GlbBytes,
    IReadOnlyList<string> RoundTripDifferences,
    int MeshCount,
    int MaterialCount,
    int ExpressionCount,
    int SpringChainCount)
{
    public bool IsRoundTripClean => RoundTripDifferences.Count == 0;
}

/// <summary>
/// Bridges runtime <see cref="VrmDocument"/> to normalized <see cref="VrmDoc"/>, <see cref="VrmWriter"/>,
/// <see cref="VrmDocComparer"/> round-trip verification, and standalone VRM 1.0 binary (.vrm GLB) export.
/// </summary>
public static class VrmDocumentExporter
{
    private static readonly JsonWriterOptions JsonOpts = new()
    {
        Indented = false,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    /// <summary>Converts a runtime <see cref="VrmDocument"/> into a normalized VRM 1.0 <see cref="VrmDoc"/>.</summary>
    public static VrmDoc ToSpecDoc(VrmDocument document, AvatarPose? livePose = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        var meta = document.Metadata;
        var doc = new VrmDoc
        {
            SourceVersion = VrmSpecVersion.Vrm1,
            Name = string.IsNullOrWhiteSpace(meta.Title) ? "Untitled" : meta.Title,
            Version = meta.Version,
            Author = meta.Authors.Count > 0 ? meta.Authors[0] : meta.Author,
            License = !string.IsNullOrWhiteSpace(meta.LicenseUrl) ? meta.LicenseUrl : meta.License
        };

        foreach (var (bone, nodeIdx) in document.HumanoidBones)
            doc.HumanoidBones[HumanoidBoneNames.ToVrmCamelCase(bone)] = nodeIdx;

        var meshToNode = new Dictionary<int, int>();
        foreach (var node in document.Nodes)
            if (node.MeshIndex >= 0 && !meshToNode.ContainsKey(node.MeshIndex))
                meshToNode[node.MeshIndex] = node.Index;

        foreach (var (key, expr) in document.Expressions)
        {
            var preset = VrmExpressionPresets.ParseVrm1Key(key);
            var normalizedKey = preset != VrmExpressionPreset.Custom
                ? VrmExpressionPresets.ToVrm1Key(preset)
                : key;
            var rule = livePose is not null ? livePose.GetEffectiveExpressionRule(expr) : ExpressionRuleOverride.FromExpression(expr);
            var specExpr = new SpecExpression
            {
                Key = normalizedKey,
                Preset = preset,
                IsBinary = rule.IsBinary,
                OverrideBlink = rule.OverrideBlink,
                OverrideLookAt = rule.OverrideLookAt,
                OverrideMouth = rule.OverrideMouth
            };

            foreach (var bind in expr.MorphBindings)
            {
                var nodeIdx = meshToNode.GetValueOrDefault(bind.MeshIndex, bind.MeshIndex);
                specExpr.MorphTargetBinds.Add(new VrmMorphTargetBind(nodeIdx, bind.MorphTargetIndex, bind.Weight));
            }

            foreach (var mb in expr.MaterialBindings)
            {
                if (mb.Channel == VrmMaterialChannel.TextureTransform)
                {
                    specExpr.TextureTransformBinds.Add(new VrmTextureTransformBind(
                        mb.MaterialIndex,
                        new Vector2(mb.Target.X, mb.Target.Y),
                        new Vector2(mb.Target.Z, mb.Target.W)));
                }
                else
                {
                    var colorType = mb.Channel switch
                    {
                        VrmMaterialChannel.EmissionColor => VrmMaterialColorType.EmissionColor,
                        VrmMaterialChannel.ShadeColor => VrmMaterialColorType.ShadeColor,
                        VrmMaterialChannel.MatcapColor => VrmMaterialColorType.MatcapColor,
                        VrmMaterialChannel.RimColor => VrmMaterialColorType.RimColor,
                        VrmMaterialChannel.OutlineColor => VrmMaterialColorType.OutlineColor,
                        _ => VrmMaterialColorType.Color
                    };
                    specExpr.MaterialColorBinds.Add(new VrmMaterialColorBind(mb.MaterialIndex, colorType, mb.Target));
                }
            }

            doc.Expressions[normalizedKey] = specExpr;
        }

        var la = document.LookAt;
        var inLimits = la.InputMaxDegrees ?? new Vector4(90f, 90f, 90f, 90f);
        doc.LookAt = new VrmLookAt
        {
            Type = la.ExpressionMode ? VrmLookAtType.Expression : VrmLookAtType.Bone,
            OffsetFromHead = la.OffsetFromHeadBone,
            HorizontalInner = new VrmLookAtRangeMap(inLimits.X, la.HorizontalInnerMaxDegrees),
            HorizontalOuter = new VrmLookAtRangeMap(inLimits.Y, la.HorizontalOuterMaxDegrees),
            VerticalUp = new VrmLookAtRangeMap(inLimits.Z, la.VerticalUpMaxDegrees),
            VerticalDown = new VrmLookAtRangeMap(inLimits.W, la.VerticalDownMaxDegrees)
        };

        foreach (var ann in document.FirstPersonMeshAnnotations)
        {
            var effectiveFlag = livePose?.GetEffectiveFirstPersonFlag(ann.Node, ann.Flag) ?? ann.Flag;
            doc.FirstPersonMeshAnnotations.Add(new VrmMeshAnnotation(ann.Node, effectiveFlag));
        }

        for (var i = 0; i < document.Materials.Count; i++)
        {
            var m = livePose is not null ? livePose.GetEffectiveMaterial(i) : document.Materials[i];
            MToonData? mtoon = m.IsMToon
                ? new MToonData
                {
                    SpecVersion = "1.0",
                    TransparentWithZWrite = m.TransparentWithZWrite,
                    RenderQueueOffsetNumber = m.RenderQueue >= 2500 ? m.RenderQueue - 3000 : 0,
                    ShadeColorFactor = m.ShadeColorFactor,
                    ShadingShiftFactor = m.ShadingShiftFactor,
                    ShadingToonyFactor = m.ShadingToonyFactor,
                    GiEqualizationFactor = m.GiEqualizationFactor,
                    MatcapFactor = m.MatcapFactor,
                    ParametricRimColorFactor = m.RimColorFactor,
                    RimLightingMixFactor = m.RimLightingMixFactor,
                    ParametricRimFresnelPowerFactor = m.RimPower,
                    ParametricRimLiftFactor = m.ParametricRimLiftFactor,
                    OutlineWidthMode = m.OutlineWidthMode switch
                    {
                        MToonOutlineWidthMode.WorldCoordinates => "worldCoordinates",
                        MToonOutlineWidthMode.ScreenCoordinates => "screenCoordinates",
                        _ => "none"
                    },
                    OutlineWidthFactor = m.OutlineWidth,
                    OutlineColorFactor = m.OutlineColor,
                    OutlineLightingMixFactor = m.OutlineLightingMixFactor,
                    UvAnimationScrollXSpeedFactor = m.UvAnimationScrollXSpeed,
                    UvAnimationScrollYSpeedFactor = m.UvAnimationScrollYSpeed,
                    UvAnimationRotationSpeedFactor = m.UvAnimationRotationSpeed
                }
                : null;

            doc.Materials.Add(new VrmMaterialInfo
            {
                Name = m.Name,
                BaseColorFactor = m.BaseColorFactor,
                MToon = mtoon
            });
        }

        return doc;
    }

    /// <summary>
    /// Exports VRM 1.0 JSON via <see cref="VrmWriter"/>, validates round-trip via <see cref="VrmDocComparer"/>,
    /// and packs a complete loadable VRM 1.0 binary (.vrm GLB) preserving geometry, skins, textures, and SpringBones.
    /// </summary>
    public static VrmExportResult Export(VrmDocument document, AvatarPose? livePose = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        var specDoc = ToSpecDoc(document, livePose);
        var vrm1Json = VrmWriter.Write(specDoc);
        var reRead = VrmReader.ReadFromJson(vrm1Json);
        var diffs = VrmDocComparer.Differences(specDoc, reRead);
        var glb = BuildVrm1Glb(document, livePose);
        return new VrmExportResult(
            vrm1Json,
            glb,
            diffs,
            document.Meshes.Count,
            document.Materials.Count,
            document.Expressions.Count,
            document.SpringBoneChains.Count);
    }

    /// <summary>Builds a complete self-contained VRM 1.0 GLB from a runtime <see cref="VrmDocument"/>.</summary>
    public static byte[] BuildVrm1Glb(VrmDocument doc, AvatarPose? livePose = null)
    {
        ArgumentNullException.ThrowIfNull(doc);
        using var bin = new MemoryStream();
        var bufferViews = new List<(int Offset, int Length, int Target)>();
        var accessors = new List<(int View, int ComponentType, int Count, string Type, float[]? Min, float[]? Max)>();

        int AppendAligned(ReadOnlySpan<byte> raw, int target = 0)
        {
            while ((bin.Position & 3) != 0) bin.WriteByte(0);
            var offset = (int)bin.Position;
            bin.Write(raw);
            var idx = bufferViews.Count;
            bufferViews.Add((offset, raw.Length, target));
            return idx;
        }

        int AddVec3Accessor(Vector3[] data, bool computeBounds, int target = 34962)
        {
            var bytes = new byte[data.Length * 12];
            var min = new Vector3(float.PositiveInfinity);
            var max = new Vector3(float.NegativeInfinity);
            for (var i = 0; i < data.Length; i++)
            {
                var v = data[i];
                BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(i * 12 + 0, 4), v.X);
                BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(i * 12 + 4, 4), v.Y);
                BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(i * 12 + 8, 4), v.Z);
                if (computeBounds)
                {
                    min = Vector3.Min(min, v);
                    max = Vector3.Max(max, v);
                }
            }
            var bv = AppendAligned(bytes, target);
            var idx = accessors.Count;
            accessors.Add((bv, 5126, data.Length, "VEC3",
                computeBounds && data.Length > 0 ? [min.X, min.Y, min.Z] : null,
                computeBounds && data.Length > 0 ? [max.X, max.Y, max.Z] : null));
            return idx;
        }

        int AddVec2Accessor(Vector2[] data)
        {
            var bytes = new byte[data.Length * 8];
            for (var i = 0; i < data.Length; i++)
            {
                BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(i * 8 + 0, 4), data[i].X);
                BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(i * 8 + 4, 4), data[i].Y);
            }
            var bv = AppendAligned(bytes, 34962);
            var idx = accessors.Count;
            accessors.Add((bv, 5126, data.Length, "VEC2", null, null));
            return idx;
        }

        int AddVec4Accessor(Vector4[] data)
        {
            var bytes = new byte[data.Length * 16];
            for (var i = 0; i < data.Length; i++)
            {
                BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(i * 16 + 0, 4), data[i].X);
                BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(i * 16 + 4, 4), data[i].Y);
                BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(i * 16 + 8, 4), data[i].Z);
                BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(i * 16 + 12, 4), data[i].W);
            }
            var bv = AppendAligned(bytes, 34962);
            var idx = accessors.Count;
            accessors.Add((bv, 5126, data.Length, "VEC4", null, null));
            return idx;
        }

        int AddUShort4Accessor(ushort[] data)
        {
            var count = data.Length / 4;
            var bytes = new byte[count * 8];
            for (var i = 0; i < count * 4; i++)
                BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(i * 2, 2), data[i]);
            var bv = AppendAligned(bytes, 34962);
            var idx = accessors.Count;
            accessors.Add((bv, 5123, count, "VEC4", null, null));
            return idx;
        }

        int AddIndicesAccessor(uint[] data)
        {
            var bytes = new byte[data.Length * 4];
            for (var i = 0; i < data.Length; i++)
                BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(i * 4, 4), data[i]);
            var bv = AppendAligned(bytes, 34963);
            var idx = accessors.Count;
            accessors.Add((bv, 5125, data.Length, "SCALAR", null, null));
            return idx;
        }

        int AddMat4Accessor(Matrix4x4[] mats)
        {
            var bytes = new byte[mats.Length * 64];
            for (var i = 0; i < mats.Length; i++)
            {
                var m = mats[i];
                ReadOnlySpan<float> vals =
                [
                    m.M11, m.M12, m.M13, m.M14,
                    m.M21, m.M22, m.M23, m.M24,
                    m.M31, m.M32, m.M33, m.M34,
                    m.M41, m.M42, m.M43, m.M44
                ];
                for (var k = 0; k < 16; k++)
                    BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(i * 64 + k * 4, 4), vals[k]);
            }
            var bv = AppendAligned(bytes, 0);
            var idx = accessors.Count;
            accessors.Add((bv, 5126, mats.Length, "MAT4", null, null));
            return idx;
        }

        // Pack textures as images + textures + samplers.
        var imageViews = new List<(int View, string Mime, string Name)>();
        for (var t = 0; t < doc.Textures.Count; t++)
        {
            var tex = doc.Textures[t];
            var bv = AppendAligned(tex.EncodedBytes, 0);
            imageViews.Add((bv, string.IsNullOrWhiteSpace(tex.MimeType) ? "image/png" : tex.MimeType, tex.Name));
        }

        // Pack meshes & morph targets.
        var meshAccessors = new List<List<(int Pos, int Norm, int Uv, int Joints, int Weights, int Color, int Indices, int Mat, int Mode, List<(int Pos, int Norm)> Morphs)>>();
        foreach (var mesh in doc.Meshes)
        {
            var primList = new List<(int, int, int, int, int, int, int, int, int, List<(int, int)>)>();
            foreach (var p in mesh.Primitives)
            {
                var posA = AddVec3Accessor(p.Positions, computeBounds: true);
                var normA = p.Normals.Length == p.Positions.Length ? AddVec3Accessor(p.Normals, computeBounds: false) : -1;
                var uvA = p.TexCoords.Length == p.Positions.Length ? AddVec2Accessor(p.TexCoords) : -1;
                var jA = p.JointIndices.Length == p.Positions.Length * 4 ? AddUShort4Accessor(p.JointIndices) : -1;
                var wA = p.JointWeights.Length == p.Positions.Length ? AddVec4Accessor(p.JointWeights) : -1;
                var cA = p.Colors is not null && p.Colors.Length == p.Positions.Length ? AddVec4Accessor(p.Colors) : -1;
                var idxA = AddIndicesAccessor(p.Indices);
                var morphs = new List<(int, int)>();
                foreach (var mt in p.MorphTargets)
                {
                    var mp = AddVec3Accessor(mt.PositionDeltas, computeBounds: true);
                    var mn = mt.NormalDeltas is not null && mt.NormalDeltas.Length == p.Positions.Length
                        ? AddVec3Accessor(mt.NormalDeltas, computeBounds: false)
                        : -1;
                    morphs.Add((mp, mn));
                }
                primList.Add((posA, normA, uvA, jA, wA, cA, idxA, p.MaterialIndex, p.TopologyMode, morphs));
            }
            meshAccessors.Add(primList);
        }

        // Pack skin IBMs.
        var skinIbms = new int[doc.Skins.Count];
        for (var s = 0; s < doc.Skins.Count; s++)
            skinIbms[s] = doc.Skins[s].InverseBindMatrices.Length > 0 ? AddMat4Accessor(doc.Skins[s].InverseBindMatrices) : -1;

        var binBytes = bin.ToArray();
        using var jsonMs = new MemoryStream();
        using (var w = new Utf8JsonWriter(jsonMs, JsonOpts))
        {
            w.WriteStartObject();
            w.WritePropertyName("asset");
            w.WriteStartObject();
            w.WriteString("version", "2.0");
            w.WriteString("generator", "FuFuVrm VrmDocumentExporter");
            w.WriteEndObject();

            w.WritePropertyName("extensionsUsed");
            w.WriteStartArray();
            w.WriteStringValue("VRMC_vrm");
            if (doc.Materials.Any(m => m.IsMToon)) w.WriteStringValue("VRMC_materials_mtoon");
            if (doc.SpringBoneChains.Count > 0 || doc.Colliders.Count > 0) w.WriteStringValue("VRMC_springBone");
            w.WriteEndArray();

            w.WriteNumber("scene", 0);
            w.WritePropertyName("scenes");
            w.WriteStartArray();
            w.WriteStartObject();
            w.WritePropertyName("nodes");
            w.WriteStartArray();
            foreach (var r in doc.RootNodeIndices) w.WriteNumberValue(r);
            w.WriteEndArray();
            w.WriteEndObject();
            w.WriteEndArray();

            // Nodes
            w.WritePropertyName("nodes");
            w.WriteStartArray();
            foreach (var n in doc.Nodes)
            {
                w.WriteStartObject();
                if (!string.IsNullOrEmpty(n.Name)) w.WriteString("name", n.Name);
                if (n.Children.Length > 0)
                {
                    w.WritePropertyName("children");
                    w.WriteStartArray();
                    foreach (var c in n.Children) w.WriteNumberValue(c);
                    w.WriteEndArray();
                }
                if (n.LocalTranslation != Vector3.Zero) WriteVec3(w, "translation", n.LocalTranslation);
                if (n.LocalRotation != Quaternion.Identity) WriteQuat(w, "rotation", n.LocalRotation);
                if (n.LocalScale != Vector3.One) WriteVec3(w, "scale", n.LocalScale);
                if (n.MeshIndex >= 0) w.WriteNumber("mesh", n.MeshIndex);
                if (n.SkinIndex >= 0) w.WriteNumber("skin", n.SkinIndex);
                w.WriteEndObject();
            }
            w.WriteEndArray();

            // Meshes
            if (doc.Meshes.Count > 0)
            {
                w.WritePropertyName("meshes");
                w.WriteStartArray();
                for (var mi = 0; mi < doc.Meshes.Count; mi++)
                {
                    var mesh = doc.Meshes[mi];
                    w.WriteStartObject();
                    w.WriteString("name", mesh.Name);
                    w.WritePropertyName("primitives");
                    w.WriteStartArray();
                    foreach (var p in meshAccessors[mi])
                    {
                        w.WriteStartObject();
                        w.WritePropertyName("attributes");
                        w.WriteStartObject();
                        w.WriteNumber("POSITION", p.Pos);
                        if (p.Norm >= 0) w.WriteNumber("NORMAL", p.Norm);
                        if (p.Uv >= 0) w.WriteNumber("TEXCOORD_0", p.Uv);
                        if (p.Joints >= 0) w.WriteNumber("JOINTS_0", p.Joints);
                        if (p.Weights >= 0) w.WriteNumber("WEIGHTS_0", p.Weights);
                        if (p.Color >= 0) w.WriteNumber("COLOR_0", p.Color);
                        w.WriteEndObject();
                        w.WriteNumber("indices", p.Indices);
                        if (p.Mat >= 0) w.WriteNumber("material", p.Mat);
                        if (p.Mode != 4) w.WriteNumber("mode", p.Mode);
                        if (p.Morphs.Count > 0)
                        {
                            w.WritePropertyName("targets");
                            w.WriteStartArray();
                            foreach (var (mp, mn) in p.Morphs)
                            {
                                w.WriteStartObject();
                                w.WriteNumber("POSITION", mp);
                                if (mn >= 0) w.WriteNumber("NORMAL", mn);
                                w.WriteEndObject();
                            }
                            w.WriteEndArray();
                        }
                        w.WriteEndObject();
                    }
                    w.WriteEndArray();

                    if (mesh.Primitives.Count > 0 && mesh.Primitives[0].MorphTargets.Count > 0)
                    {
                        w.WritePropertyName("extras");
                        w.WriteStartObject();
                        w.WritePropertyName("targetNames");
                        w.WriteStartArray();
                        foreach (var mt in mesh.Primitives[0].MorphTargets) w.WriteStringValue(mt.Name);
                        w.WriteEndArray();
                        w.WriteEndObject();
                    }
                    w.WriteEndObject();
                }
                w.WriteEndArray();
            }

            // Skins
            if (doc.Skins.Count > 0)
            {
                w.WritePropertyName("skins");
                w.WriteStartArray();
                for (var s = 0; s < doc.Skins.Count; s++)
                {
                    var skin = doc.Skins[s];
                    w.WriteStartObject();
                    if (!string.IsNullOrEmpty(skin.Name)) w.WriteString("name", skin.Name);
                    if (skin.SkeletonRootNodeIndex >= 0) w.WriteNumber("skeleton", skin.SkeletonRootNodeIndex);
                    if (skinIbms[s] >= 0) w.WriteNumber("inverseBindMatrices", skinIbms[s]);
                    w.WritePropertyName("joints");
                    w.WriteStartArray();
                    foreach (var j in skin.JointNodeIndices) w.WriteNumberValue(j);
                    w.WriteEndArray();
                    w.WriteEndObject();
                }
                w.WriteEndArray();
            }

            // Images & Textures
            if (imageViews.Count > 0)
            {
                w.WritePropertyName("images");
                w.WriteStartArray();
                foreach (var img in imageViews)
                {
                    w.WriteStartObject();
                    if (!string.IsNullOrEmpty(img.Name)) w.WriteString("name", img.Name);
                    w.WriteNumber("bufferView", img.View);
                    w.WriteString("mimeType", img.Mime);
                    w.WriteEndObject();
                }
                w.WriteEndArray();

                w.WritePropertyName("textures");
                w.WriteStartArray();
                for (var t = 0; t < imageViews.Count; t++)
                {
                    w.WriteStartObject();
                    w.WriteNumber("source", t);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
            }

            // Materials
            if (doc.Materials.Count > 0)
            {
                w.WritePropertyName("materials");
                w.WriteStartArray();
                for (var i = 0; i < doc.Materials.Count; i++)
                {
                    var m = livePose is not null ? livePose.GetEffectiveMaterial(i) : doc.Materials[i];
                    w.WriteStartObject();
                    w.WriteString("name", m.Name);
                    w.WriteBoolean("doubleSided", m.DoubleSided);
                    w.WriteString("alphaMode", m.AlphaMode switch
                    {
                        VrmAlphaMode.Mask => "MASK",
                        VrmAlphaMode.Blend => "BLEND",
                        _ => "OPAQUE"
                    });
                    if (m.AlphaMode == VrmAlphaMode.Mask) w.WriteNumber("alphaCutoff", m.AlphaCutoff);
                    w.WritePropertyName("pbrMetallicRoughness");
                    w.WriteStartObject();
                    WriteVec4(w, "baseColorFactor", m.BaseColorFactor);
                    if ((uint)m.BaseColorTextureIndex < (uint)imageViews.Count)
                    {
                        w.WritePropertyName("baseColorTexture");
                        w.WriteStartObject();
                        w.WriteNumber("index", m.BaseColorTextureIndex);
                        w.WriteEndObject();
                    }
                    w.WriteEndObject();
                    if (m.EmissiveFactor != Vector3.Zero) WriteVec3(w, "emissiveFactor", m.EmissiveFactor);
                    if (m.IsMToon)
                    {
                        w.WritePropertyName("extensions");
                        w.WriteStartObject();
                        w.WritePropertyName("VRMC_materials_mtoon");
                        w.WriteStartObject();
                        w.WriteString("specVersion", "1.0");
                        w.WriteBoolean("transparentWithZWrite", m.TransparentWithZWrite);
                        WriteVec3(w, "shadeColorFactor", m.ShadeColorFactor);
                        if ((uint)m.ShadeTextureIndex < (uint)imageViews.Count)
                        {
                            w.WritePropertyName("shadeMultiplyTexture");
                            w.WriteStartObject();
                            w.WriteNumber("index", m.ShadeTextureIndex);
                            w.WriteEndObject();
                        }
                        w.WriteNumber("shadingShiftFactor", m.ShadingShiftFactor);
                        w.WriteNumber("shadingToonyFactor", m.ShadingToonyFactor);
                        w.WriteNumber("giEqualizationFactor", m.GiEqualizationFactor);
                        WriteVec3(w, "matcapFactor", m.MatcapFactor);
                        WriteVec3(w, "parametricRimColorFactor", m.RimColorFactor);
                        w.WriteNumber("parametricRimFresnelPowerFactor", m.RimPower);
                        w.WriteNumber("parametricRimLiftFactor", m.ParametricRimLiftFactor);
                        w.WriteNumber("rimLightingMixFactor", m.RimLightingMixFactor);
                        w.WriteString("outlineWidthMode", m.OutlineWidthMode switch
                        {
                            MToonOutlineWidthMode.WorldCoordinates => "worldCoordinates",
                            MToonOutlineWidthMode.ScreenCoordinates => "screenCoordinates",
                            _ => "none"
                        });
                        w.WriteNumber("outlineWidthFactor", m.OutlineWidth);
                        WriteVec3(w, "outlineColorFactor", m.OutlineColor);
                        w.WriteNumber("outlineLightingMixFactor", m.OutlineLightingMixFactor);
                        w.WriteNumber("uvAnimationScrollXSpeedFactor", m.UvAnimationScrollXSpeed);
                        w.WriteNumber("uvAnimationScrollYSpeedFactor", m.UvAnimationScrollYSpeed);
                        w.WriteNumber("uvAnimationRotationSpeedFactor", m.UvAnimationRotationSpeed);
                        w.WriteEndObject();
                        w.WriteEndObject();
                    }
                    w.WriteEndObject();
                }
                w.WriteEndArray();
            }

            // Buffers / BufferViews / Accessors
            w.WritePropertyName("buffers");
            w.WriteStartArray();
            w.WriteStartObject();
            w.WriteNumber("byteLength", binBytes.Length);
            w.WriteEndObject();
            w.WriteEndArray();

            w.WritePropertyName("bufferViews");
            w.WriteStartArray();
            foreach (var bv in bufferViews)
            {
                w.WriteStartObject();
                w.WriteNumber("buffer", 0);
                w.WriteNumber("byteOffset", bv.Offset);
                w.WriteNumber("byteLength", bv.Length);
                if (bv.Target != 0) w.WriteNumber("target", bv.Target);
                w.WriteEndObject();
            }
            w.WriteEndArray();

            w.WritePropertyName("accessors");
            w.WriteStartArray();
            foreach (var a in accessors)
            {
                w.WriteStartObject();
                w.WriteNumber("bufferView", a.View);
                w.WriteNumber("componentType", a.ComponentType);
                w.WriteNumber("count", a.Count);
                w.WriteString("type", a.Type);
                if (a.Min is not null)
                {
                    w.WritePropertyName("min");
                    w.WriteStartArray();
                    foreach (var v in a.Min) w.WriteNumberValue(v);
                    w.WriteEndArray();
                }
                if (a.Max is not null)
                {
                    w.WritePropertyName("max");
                    w.WriteStartArray();
                    foreach (var v in a.Max) w.WriteNumberValue(v);
                    w.WriteEndArray();
                }
                w.WriteEndObject();
            }
            w.WriteEndArray();

            // Extensions: VRMC_vrm + VRMC_springBone
            w.WritePropertyName("extensions");
            w.WriteStartObject();
            WriteVrm1Extension(w, doc, livePose, imageViews.Count);
            if (doc.SpringBoneChains.Count > 0 || doc.Colliders.Count > 0)
                WriteSpringBoneExtension(w, doc);
            w.WriteEndObject();

            w.WriteEndObject();
        }

        return GlbContainer.Write(System.Text.Encoding.UTF8.GetString(jsonMs.ToArray()), binBytes);
    }

    private static void WriteVrm1Extension(Utf8JsonWriter w, VrmDocument doc, AvatarPose? livePose, int imageCount)
    {
        var meta = doc.Metadata;
        w.WritePropertyName("VRMC_vrm");
        w.WriteStartObject();
        w.WriteString("specVersion", "1.0");

        w.WritePropertyName("meta");
        w.WriteStartObject();
        w.WriteString("name", string.IsNullOrWhiteSpace(meta.Title) ? "Untitled" : meta.Title);
        if (!string.IsNullOrWhiteSpace(meta.Version)) w.WriteString("version", meta.Version);
        w.WritePropertyName("authors");
        w.WriteStartArray();
        var authors = meta.Authors.Count > 0 ? meta.Authors : [string.IsNullOrWhiteSpace(meta.Author) ? "Unknown" : meta.Author];
        foreach (var a in authors) w.WriteStringValue(a);
        w.WriteEndArray();
        if (!string.IsNullOrWhiteSpace(meta.CopyrightInformation)) w.WriteString("copyrightInformation", meta.CopyrightInformation);
        if (!string.IsNullOrWhiteSpace(meta.ContactInformation)) w.WriteString("contactInformation", meta.ContactInformation);
        if (meta.References.Count > 0)
        {
            w.WritePropertyName("references");
            w.WriteStartArray();
            foreach (var r in meta.References) w.WriteStringValue(r);
            w.WriteEndArray();
        }
        w.WriteString("licenseUrl", string.IsNullOrWhiteSpace(meta.LicenseUrl) ? "https://vrm.dev/licenses/1.0/" : meta.LicenseUrl);
        if (!string.IsNullOrWhiteSpace(meta.AvatarPermission)) w.WriteString("avatarPermission", meta.AvatarPermission);
        if (!string.IsNullOrWhiteSpace(meta.CommercialUsage)) w.WriteString("commercialUsage", meta.CommercialUsage);
        if (!string.IsNullOrWhiteSpace(meta.Modification)) w.WriteString("modification", meta.Modification);
        if ((uint)meta.ThumbnailImageIndex < (uint)imageCount) w.WriteNumber("thumbnailImage", meta.ThumbnailImageIndex);
        w.WriteEndObject();

        w.WritePropertyName("humanoid");
        w.WriteStartObject();
        w.WritePropertyName("humanBones");
        w.WriteStartObject();
        foreach (var (bone, nodeIdx) in doc.HumanoidBones.OrderBy(kv => (int)kv.Key))
        {
            w.WritePropertyName(HumanoidBoneNames.ToVrmCamelCase(bone));
            w.WriteStartObject();
            w.WriteNumber("node", nodeIdx);
            w.WriteEndObject();
        }
        w.WriteEndObject();
        w.WriteEndObject();

        w.WritePropertyName("lookAt");
        w.WriteStartObject();
        w.WriteString("type", doc.LookAt.ExpressionMode ? "expression" : "bone");
        WriteVec3(w, "offsetFromHeadBone", doc.LookAt.OffsetFromHeadBone);
        var lim = doc.LookAt.InputMaxDegrees ?? new Vector4(90f, 90f, 90f, 90f);
        WriteRangeMap(w, "rangeMapHorizontalInner", lim.X, doc.LookAt.HorizontalInnerMaxDegrees);
        WriteRangeMap(w, "rangeMapHorizontalOuter", lim.Y, doc.LookAt.HorizontalOuterMaxDegrees);
        WriteRangeMap(w, "rangeMapVerticalDown", lim.W, doc.LookAt.VerticalDownMaxDegrees);
        WriteRangeMap(w, "rangeMapVerticalUp", lim.Z, doc.LookAt.VerticalUpMaxDegrees);
        w.WriteEndObject();

        if (doc.FirstPersonMeshAnnotations.Count > 0)
        {
            w.WritePropertyName("firstPerson");
            w.WriteStartObject();
            w.WritePropertyName("meshAnnotations");
            w.WriteStartArray();
            foreach (var ann in doc.FirstPersonMeshAnnotations)
            {
                var flag = livePose?.GetEffectiveFirstPersonFlag(ann.Node, ann.Flag) ?? ann.Flag;
                w.WriteStartObject();
                w.WriteNumber("node", ann.Node);
                w.WriteString("type", flag switch
                {
                    VrmFirstPersonFlag.Both => "both",
                    VrmFirstPersonFlag.ThirdPersonOnly => "thirdPersonOnly",
                    VrmFirstPersonFlag.FirstPersonOnly => "firstPersonOnly",
                    _ => "auto"
                });
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteEndObject();
        }

        if (doc.Expressions.Count > 0)
        {
            var meshToNode = new Dictionary<int, int>();
            foreach (var n in doc.Nodes)
                if (n.MeshIndex >= 0 && !meshToNode.ContainsKey(n.MeshIndex)) meshToNode[n.MeshIndex] = n.Index;

            w.WritePropertyName("expressions");
            w.WriteStartObject();
            var presets = doc.Expressions.Where(kv => VrmExpressionPresets.ParseVrm1Key(kv.Key) != VrmExpressionPreset.Custom).ToList();
            var customs = doc.Expressions.Where(kv => VrmExpressionPresets.ParseVrm1Key(kv.Key) == VrmExpressionPreset.Custom).ToList();

            void WriteExprMap(string propName, List<KeyValuePair<string, VrmExpression>> items)
            {
                if (items.Count == 0) return;
                w.WritePropertyName(propName);
                w.WriteStartObject();
                foreach (var (key, expr) in items)
                {
                    var rule = livePose is not null ? livePose.GetEffectiveExpressionRule(expr) : ExpressionRuleOverride.FromExpression(expr);
                    w.WritePropertyName(key);
                    w.WriteStartObject();
                    w.WriteBoolean("isBinary", rule.IsBinary);
                    w.WriteString("overrideBlink", rule.OverrideBlink.ToString().ToLowerInvariant());
                    w.WriteString("overrideLookAt", rule.OverrideLookAt.ToString().ToLowerInvariant());
                    w.WriteString("overrideMouth", rule.OverrideMouth.ToString().ToLowerInvariant());
                    if (expr.MorphBindings.Count > 0)
                    {
                        w.WritePropertyName("morphTargetBinds");
                        w.WriteStartArray();
                        foreach (var b in expr.MorphBindings)
                        {
                            w.WriteStartObject();
                            w.WriteNumber("node", meshToNode.GetValueOrDefault(b.MeshIndex, 0));
                            w.WriteNumber("index", b.MorphTargetIndex);
                            w.WriteNumber("weight", b.Weight);
                            w.WriteEndObject();
                        }
                        w.WriteEndArray();
                    }
                    w.WriteEndObject();
                }
                w.WriteEndObject();
            }

            WriteExprMap("preset", presets);
            WriteExprMap("custom", customs);
            w.WriteEndObject();
        }

        w.WriteEndObject();
    }

    private static void WriteSpringBoneExtension(Utf8JsonWriter w, VrmDocument doc)
    {
        w.WritePropertyName("VRMC_springBone");
        w.WriteStartObject();
        w.WriteString("specVersion", "1.0");
        if (doc.Colliders.Count > 0)
        {
            w.WritePropertyName("colliders");
            w.WriteStartArray();
            foreach (var c in doc.Colliders)
            {
                w.WriteStartObject();
                w.WriteNumber("node", c.NodeIndex);
                w.WritePropertyName("shape");
                w.WriteStartObject();
                if (c.Shape == VrmColliderShape.Capsule || c.Shape == VrmColliderShape.CapsuleInside)
                {
                    w.WritePropertyName("capsule");
                    w.WriteStartObject();
                    WriteVec3(w, "offset", c.Offset);
                    WriteVec3(w, "tail", c.Tail);
                    w.WriteNumber("radius", c.Radius);
                    w.WriteEndObject();
                }
                else
                {
                    w.WritePropertyName("sphere");
                    w.WriteStartObject();
                    WriteVec3(w, "offset", c.Offset);
                    w.WriteNumber("radius", c.Radius);
                    w.WriteEndObject();
                }
                w.WriteEndObject();
                w.WriteEndObject();
            }
            w.WriteEndArray();
        }

        if (doc.SpringBoneChains.Count > 0)
        {
            w.WritePropertyName("colliderGroups");
            w.WriteStartArray();
            for (var i = 0; i < doc.SpringBoneChains.Count; i++)
            {
                w.WriteStartObject();
                w.WritePropertyName("colliders");
                w.WriteStartArray();
                foreach (var ci in doc.SpringBoneChains[i].ColliderIndices) w.WriteNumberValue(ci);
                w.WriteEndArray();
                w.WriteEndObject();
            }
            w.WriteEndArray();

            w.WritePropertyName("springs");
            w.WriteStartArray();
            for (var i = 0; i < doc.SpringBoneChains.Count; i++)
            {
                var ch = doc.SpringBoneChains[i];
                w.WriteStartObject();
                w.WriteString("name", ch.Name);
                if (ch.CenterNodeIndex >= 0) w.WriteNumber("center", ch.CenterNodeIndex);
                w.WritePropertyName("colliderGroups");
                w.WriteStartArray();
                if (ch.ColliderIndices.Length > 0) w.WriteNumberValue(i);
                w.WriteEndArray();
                w.WritePropertyName("joints");
                w.WriteStartArray();
                for (var j = 0; j < ch.JointNodeIndices.Length; j++)
                {
                    var js = j < ch.Joints.Length ? ch.Joints[j] : new VrmSpringJoint(ch.Stiffness, ch.GravityPower, ch.GravityDirection, ch.DragForce, ch.HitRadius);
                    w.WriteStartObject();
                    w.WriteNumber("node", ch.JointNodeIndices[j]);
                    w.WriteNumber("hitRadius", js.HitRadius);
                    w.WriteNumber("stiffness", js.Stiffness);
                    w.WriteNumber("gravityPower", js.GravityPower);
                    WriteVec3(w, "gravityDir", js.GravityDirection);
                    w.WriteNumber("dragForce", js.DragForce);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                w.WriteEndObject();
            }
            w.WriteEndArray();
        }
        w.WriteEndObject();
    }

    private static void WriteRangeMap(Utf8JsonWriter w, string name, float inputMax, float outputScale)
    {
        w.WritePropertyName(name);
        w.WriteStartObject();
        w.WriteNumber("inputMaxValue", inputMax);
        w.WriteNumber("outputScale", outputScale);
        w.WriteEndObject();
    }

    private static void WriteVec3(Utf8JsonWriter w, string name, Vector3 v)
    {
        w.WritePropertyName(name);
        w.WriteStartArray();
        w.WriteNumberValue(v.X);
        w.WriteNumberValue(v.Y);
        w.WriteNumberValue(v.Z);
        w.WriteEndArray();
    }

    private static void WriteVec4(Utf8JsonWriter w, string name, Vector4 v)
    {
        w.WritePropertyName(name);
        w.WriteStartArray();
        w.WriteNumberValue(v.X);
        w.WriteNumberValue(v.Y);
        w.WriteNumberValue(v.Z);
        w.WriteNumberValue(v.W);
        w.WriteEndArray();
    }

    private static void WriteQuat(Utf8JsonWriter w, string name, Quaternion q)
    {
        w.WritePropertyName(name);
        w.WriteStartArray();
        w.WriteNumberValue(q.X);
        w.WriteNumberValue(q.Y);
        w.WriteNumberValue(q.Z);
        w.WriteNumberValue(q.W);
        w.WriteEndArray();
    }
}

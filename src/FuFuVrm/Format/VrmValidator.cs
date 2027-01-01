using System.Text;
using System.Text.Json;
using FuFuVrm.Humanoid;
using FuFuVrm.MToon;

namespace FuFuVrm;

public enum VrmValidationCategory
{
    Meta,
    Humanoid,
    Hierarchy,
    Names,
    Materials,
    Expressions,
    SpringBone,
    FirstPerson
}

public sealed record VrmValidationIssue(
    VrmDiagnosticLevel Severity,
    VrmValidationCategory Category,
    string Code,
    string Message,
    int TargetIndex = -1);

public sealed record ArKit52AuditEntry(string Key, bool Matched, string MatchedSource);

public sealed record ArKit52AuditReport(
    IReadOnlyList<ArKit52AuditEntry> Entries,
    int MatchedCount)
{
    public int TotalCount => Entries.Count;
    public float CoveragePercent => TotalCount > 0 ? MatchedCount * 100f / TotalCount : 0f;
}

public sealed record VrmValidationReport(
    IReadOnlyList<VrmValidationIssue> Issues,
    ArKit52AuditReport ArKit52,
    int RequiredHumanoidMapped,
    int RequiredHumanoidTotal,
    int OptionalHumanoidMapped,
    int OptionalHumanoidTotal)
{
    public int ErrorCount => Issues.Count(i => i.Severity == VrmDiagnosticLevel.Error);
    public int WarningCount => Issues.Count(i => i.Severity == VrmDiagnosticLevel.Warning);
    public int InfoCount => Issues.Count(i => i.Severity == VrmDiagnosticLevel.Info);
    public bool IsValid => ErrorCount == 0;

    public string ToJson() => JsonSerializer.Serialize(new
    {
        isValid = IsValid,
        errors = ErrorCount,
        warnings = WarningCount,
        infos = InfoCount,
        requiredHumanoid = $"{RequiredHumanoidMapped}/{RequiredHumanoidTotal}",
        optionalHumanoid = $"{OptionalHumanoidMapped}/{OptionalHumanoidTotal}",
        arkit52Coverage = $"{ArKit52.MatchedCount}/{ArKit52.TotalCount}",
        issues = Issues.Select(i => new
        {
            severity = i.Severity.ToString(),
            category = i.Category.ToString(),
            code = i.Code,
            message = i.Message,
            targetIndex = i.TargetIndex
        })
    }, new JsonSerializerOptions { WriteIndented = true });

    public string ToSummaryText()
    {
        var sb = new StringBuilder();
        sb.AppendLine($"状态: {(IsValid ? "通过" : "存在错误")}  (Error={ErrorCount}, Warning={WarningCount}, Info={InfoCount})");
        sb.AppendLine($"必需人形骨骼: {RequiredHumanoidMapped}/{RequiredHumanoidTotal}  |  可选骨骼: {OptionalHumanoidMapped}/{OptionalHumanoidTotal}");
        sb.AppendLine($"ARKit 52 覆盖: {ArKit52.MatchedCount}/{ArKit52.TotalCount} ({ArKit52.CoveragePercent:F0}%)");
        return sb.ToString().TrimEnd();
    }
}

/// <summary>
/// Comprehensive UniVRM-aligned document validator covering Meta, Humanoid, Hierarchy, Names,
/// Materials, Expressions, ARKit 52 blendshape audit, SpringBone, and FirstPerson checks.
/// </summary>
public static class VrmValidator
{
    /// <summary>Canonical 52 Apple ARKit face blendshape keys (matches UniVRM BlendShapeMenu).</summary>
    public static readonly IReadOnlyList<string> ArKit52Keys =
    [
        "BrowInnerUp", "BrowDownLeft", "BrowDownRight", "BrowOuterUpLeft", "BrowOuterUpRight",
        "EyeLookUpLeft", "EyeLookUpRight", "EyeLookDownLeft", "EyeLookDownRight",
        "EyeLookInLeft", "EyeLookInRight", "EyeLookOutLeft", "EyeLookOutRight",
        "EyeBlinkLeft", "EyeBlinkRight", "EyeSquintRight", "EyeSquintLeft", "EyeWideLeft", "EyeWideRight",
        "CheekPuff", "CheekSquintLeft", "CheekSquintRight", "NoseSneerLeft", "NoseSneerRight",
        "JawOpen", "JawForward", "JawLeft", "JawRight",
        "MouthFunnel", "MouthPucker", "MouthLeft", "MouthRight",
        "MouthRollUpper", "MouthRollLower", "MouthShrugUpper", "MouthShrugLower", "MouthClose",
        "MouthSmileLeft", "MouthSmileRight", "MouthFrownLeft", "MouthFrownRight",
        "MouthDimpleLeft", "MouthDimpleRight", "MouthUpperUpLeft", "MouthUpperUpRight",
        "MouthLowerDownLeft", "MouthLowerDownRight", "MouthPressLeft", "MouthPressRight",
        "MouthStretchLeft", "MouthStretchRight", "TongueOut"
    ];

    public static readonly IReadOnlyList<HumanoidBone> RequiredHumanoidBones =
    [
        HumanoidBone.Hips, HumanoidBone.Spine, HumanoidBone.Head,
        HumanoidBone.LeftUpperLeg, HumanoidBone.LeftLowerLeg, HumanoidBone.LeftFoot,
        HumanoidBone.RightUpperLeg, HumanoidBone.RightLowerLeg, HumanoidBone.RightFoot,
        HumanoidBone.LeftUpperArm, HumanoidBone.LeftLowerArm, HumanoidBone.LeftHand,
        HumanoidBone.RightUpperArm, HumanoidBone.RightLowerArm, HumanoidBone.RightHand
    ];

    public static VrmValidationReport Validate(VrmDocument doc)
    {
        ArgumentNullException.ThrowIfNull(doc);
        var issues = new List<VrmValidationIssue>();

        ValidateMeta(doc, issues);
        var (reqMapped, optMapped) = ValidateHumanoid(doc, issues);
        ValidateHierarchy(doc, issues);
        ValidateNames(doc, issues);
        ValidateMaterials(doc, issues);
        ValidateExpressions(doc, issues);
        ValidateSpringBones(doc, issues);
        ValidateFirstPerson(doc, issues);

        foreach (var d in doc.Diagnostics)
            issues.Add(new VrmValidationIssue(d.Level, VrmValidationCategory.Hierarchy, d.Code, d.Message, d.NodeIndex));

        var arkit = AuditArKit52(doc);
        var totalBones = Enum.GetValues<HumanoidBone>().Length;
        return new VrmValidationReport(
            issues,
            arkit,
            reqMapped,
            RequiredHumanoidBones.Count,
            optMapped,
            totalBones - RequiredHumanoidBones.Count);
    }

    public static ArKit52AuditReport AuditArKit52(VrmDocument doc)
    {
        ArgumentNullException.ThrowIfNull(doc);
        var normalizedExpr = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var key in doc.Expressions.Keys)
            normalizedExpr.TryAdd(NormalizeBlendKey(key), $"Expression:{key}");

        var normalizedMorph = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var m = 0; m < doc.Meshes.Count; m++)
        {
            var mesh = doc.Meshes[m];
            foreach (var prim in mesh.Primitives)
            {
                for (var t = 0; t < prim.MorphTargets.Count; t++)
                {
                    var name = prim.MorphTargets[t].Name;
                    if (!string.IsNullOrWhiteSpace(name))
                        normalizedMorph.TryAdd(NormalizeBlendKey(name), $"Morph:{mesh.Name}.{name}");
                }
            }
        }

        var entries = new List<ArKit52AuditEntry>(ArKit52Keys.Count);
        var matched = 0;
        foreach (var key in ArKit52Keys)
        {
            var norm = NormalizeBlendKey(key);
            if (normalizedExpr.TryGetValue(norm, out var src) || normalizedMorph.TryGetValue(norm, out src))
            {
                entries.Add(new ArKit52AuditEntry(key, true, src));
                matched++;
            }
            else
            {
                entries.Add(new ArKit52AuditEntry(key, false, string.Empty));
            }
        }

        return new ArKit52AuditReport(entries, matched);
    }

    private static string NormalizeBlendKey(string key)
    {
        var sb = new StringBuilder(key.Length);
        foreach (var ch in key)
            if (char.IsLetterOrDigit(ch)) sb.Append(char.ToLowerInvariant(ch));
        return sb.ToString();
    }

    private static void ValidateMeta(VrmDocument doc, List<VrmValidationIssue> issues)
    {
        var m = doc.Metadata;
        if (string.IsNullOrWhiteSpace(m.Title) || m.Title.Equals("Untitled", StringComparison.OrdinalIgnoreCase))
            issues.Add(new(VrmDiagnosticLevel.Warning, VrmValidationCategory.Meta, "meta_missing_title", "Model title/name is empty or default 'Untitled'."));
        if (string.IsNullOrWhiteSpace(m.Author) && m.Authors.Count == 0)
            issues.Add(new(VrmDiagnosticLevel.Warning, VrmValidationCategory.Meta, "meta_missing_author", "Model author(s) field is empty."));
        if (m.SpecVersion == VrmSpecVersion.Vrm1 && string.IsNullOrWhiteSpace(m.LicenseUrl))
            issues.Add(new(VrmDiagnosticLevel.Warning, VrmValidationCategory.Meta, "meta_missing_license_url", "VRM 1.0 requires meta.licenseUrl."));
        if (m.SpecVersion == VrmSpecVersion.Vrm0 && string.IsNullOrWhiteSpace(m.RawLicenseName) && string.IsNullOrWhiteSpace(m.License))
            issues.Add(new(VrmDiagnosticLevel.Warning, VrmValidationCategory.Meta, "meta_missing_license", "VRM 0.x meta.licenseName is empty."));
        CheckUrl(m.LicenseUrl, "licenseUrl", issues);
        CheckUrl(m.OtherLicenseUrl, "otherLicenseUrl", issues);
        CheckUrl(m.OtherPermissionUrl, "otherPermissionUrl", issues);
        if (m.ThumbnailImageIndex < 0)
            issues.Add(new(VrmDiagnosticLevel.Info, VrmValidationCategory.Meta, "meta_no_thumbnail", "No embedded thumbnail image declared."));
    }

    private static void CheckUrl(string url, string field, List<VrmValidationIssue> issues)
    {
        if (string.IsNullOrWhiteSpace(url)) return;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != "http" && uri.Scheme != "https"))
            issues.Add(new(VrmDiagnosticLevel.Warning, VrmValidationCategory.Meta, "meta_invalid_url", $"Meta '{field}' is not a valid http(s) URL: '{url}'."));
    }

    private static (int RequiredMapped, int OptionalMapped) ValidateHumanoid(VrmDocument doc, List<VrmValidationIssue> issues)
    {
        var reqSet = new HashSet<HumanoidBone>(RequiredHumanoidBones);
        var reqMapped = 0;
        var optMapped = 0;
        foreach (var bone in RequiredHumanoidBones)
        {
            if (doc.HumanoidBones.ContainsKey(bone)) reqMapped++;
            else issues.Add(new(VrmDiagnosticLevel.Error, VrmValidationCategory.Humanoid, "humanoid_missing_required", $"Missing required humanoid bone '{bone}'."));
        }

        var nodeToBone = new Dictionary<int, HumanoidBone>();
        foreach (var (bone, nodeIdx) in doc.HumanoidBones)
        {
            if (!reqSet.Contains(bone)) optMapped++;
            if ((uint)nodeIdx >= (uint)doc.Nodes.Count)
            {
                issues.Add(new(VrmDiagnosticLevel.Error, VrmValidationCategory.Humanoid, "humanoid_node_oob", $"Bone '{bone}' maps to invalid node {nodeIdx}.", nodeIdx));
                continue;
            }
            if (nodeToBone.TryGetValue(nodeIdx, out var existing))
                issues.Add(new(VrmDiagnosticLevel.Error, VrmValidationCategory.Humanoid, "humanoid_duplicate_node", $"Node {nodeIdx} is assigned to both '{existing}' and '{bone}'.", nodeIdx));
            else
                nodeToBone[nodeIdx] = bone;
        }

        // Check required ancestor chains via HumanoidBoneSpecification.
        foreach (var (bone, nodeIdx) in doc.HumanoidBones)
        {
            if ((uint)nodeIdx >= (uint)doc.Nodes.Count) continue;
            var parentBone = HumanoidBoneSpecification.GetDefine(bone).ParentBone;
            while (parentBone is { } pb && !doc.HumanoidBones.ContainsKey(pb))
                parentBone = HumanoidBoneSpecification.GetDefine(pb).ParentBone;
            if (parentBone is { } expectedParent && doc.HumanoidBones.TryGetValue(expectedParent, out var expectedNode))
            {
                if (!IsDescendantOf(doc.Nodes, nodeIdx, expectedNode))
                    issues.Add(new(VrmDiagnosticLevel.Error, VrmValidationCategory.Humanoid, "humanoid_parent_order", $"Bone '{bone}' (node {nodeIdx}) is not a descendant of '{expectedParent}' (node {expectedNode}).", nodeIdx));
            }
        }

        return (reqMapped, optMapped);
    }

    private static bool IsDescendantOf(IReadOnlyList<VrmNode> nodes, int child, int ancestor)
    {
        var cur = nodes[child].ParentIndex;
        var guard = nodes.Count;
        while ((uint)cur < (uint)nodes.Count && guard-- > 0)
        {
            if (cur == ancestor) return true;
            cur = nodes[cur].ParentIndex;
        }
        return false;
    }

    private static void ValidateHierarchy(VrmDocument doc, List<VrmValidationIssue> issues)
    {
        if (doc.Nodes.Count == 0)
            issues.Add(new(VrmDiagnosticLevel.Error, VrmValidationCategory.Hierarchy, "hierarchy_empty", "Document has zero scene nodes."));
        if (doc.RootNodeIndices.Length == 0 && doc.Nodes.Count > 0)
            issues.Add(new(VrmDiagnosticLevel.Warning, VrmValidationCategory.Hierarchy, "hierarchy_no_roots", "No root nodes declared in scene."));

        var state = new byte[doc.Nodes.Count];
        for (var i = 0; i < doc.Nodes.Count; i++)
        {
            var cur = i;
            var steps = 0;
            while ((uint)cur < (uint)doc.Nodes.Count && steps <= doc.Nodes.Count)
            {
                if (state[cur] == 2) break;
                if (state[cur] == 1)
                {
                    issues.Add(new(VrmDiagnosticLevel.Error, VrmValidationCategory.Hierarchy, "hierarchy_cycle", $"Cycle detected involving node {cur} ('{doc.Nodes[cur].Name}').", cur));
                    break;
                }
                state[cur] = 1;
                cur = doc.Nodes[cur].ParentIndex;
                steps++;
            }
            cur = i;
            while ((uint)cur < (uint)doc.Nodes.Count && state[cur] == 1)
            {
                state[cur] = 2;
                cur = doc.Nodes[cur].ParentIndex;
            }
        }
    }

    private static void ValidateNames(VrmDocument doc, List<VrmValidationIssue> issues)
    {
        CheckDuplicateNames(doc.Materials.Select(m => m.Name), "material", issues);
        CheckDuplicateNames(doc.Meshes.Select(m => m.Name), "mesh", issues);
        var unnamedNodes = doc.Nodes.Count(n => string.IsNullOrWhiteSpace(n.Name));
        if (unnamedNodes > 0)
            issues.Add(new(VrmDiagnosticLevel.Info, VrmValidationCategory.Names, "names_empty_nodes", $"{unnamedNodes} node(s) have empty names."));
    }

    private static void CheckDuplicateNames(IEnumerable<string> names, string kind, List<VrmValidationIssue> issues)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var idx = 0;
        foreach (var name in names)
        {
            if (string.IsNullOrWhiteSpace(name))
                issues.Add(new(VrmDiagnosticLevel.Warning, VrmValidationCategory.Names, $"names_empty_{kind}", $"{kind} #{idx} has an empty name.", idx));
            else if (!seen.Add(name))
                issues.Add(new(VrmDiagnosticLevel.Warning, VrmValidationCategory.Names, $"names_duplicate_{kind}", $"Duplicate {kind} name '{name}'.", idx));
            idx++;
        }
    }

    private static void ValidateMaterials(VrmDocument doc, List<VrmValidationIssue> issues)
    {
        var texCount = doc.Textures.Count;
        for (var i = 0; i < doc.Materials.Count; i++)
        {
            var m = doc.Materials[i];
            void CheckTex(int t, string slot)
            {
                if (t >= 0 && t >= texCount)
                    issues.Add(new(VrmDiagnosticLevel.Error, VrmValidationCategory.Materials, "material_tex_oob", $"Material '{m.Name}' {slot} references texture {t} outside 0..{texCount - 1}.", i));
            }
            CheckTex(m.BaseColorTextureIndex, "baseColor");
            CheckTex(m.ShadeTextureIndex, "shade");
            CheckTex(m.NormalTextureIndex, "normal");
            CheckTex(m.EmissiveTextureIndex, "emissive");
            CheckTex(m.MatcapTextureIndex, "matcap");
            CheckTex(m.RimMultiplyTextureIndex, "rimMultiply");
            CheckTex(m.ShadingShiftTextureIndex, "shadingShift");
            CheckTex(m.OutlineWidthMultiplyTextureIndex, "outlineWidthMultiply");
            if (m.OutlineWidthMode != MToonOutlineWidthMode.None && m.OutlineWidth > 0.25f && m.OutlineWidthMode == MToonOutlineWidthMode.WorldCoordinates)
                issues.Add(new(VrmDiagnosticLevel.Warning, VrmValidationCategory.Materials, "material_huge_outline", $"Material '{m.Name}' world outline width {m.OutlineWidth:F3}m looks unusually large.", i));
            if (m.AlphaMode == VrmAlphaMode.Mask && (m.AlphaCutoff < 0f || m.AlphaCutoff > 1f))
                issues.Add(new(VrmDiagnosticLevel.Warning, VrmValidationCategory.Materials, "material_cutoff_range", $"Material '{m.Name}' alphaCutoff {m.AlphaCutoff:F2} is outside [0, 1].", i));
        }
    }

    private static void ValidateExpressions(VrmDocument doc, List<VrmValidationIssue> issues)
    {
        foreach (var (key, expr) in doc.Expressions)
        {
            foreach (var bind in expr.MorphBindings)
            {
                if ((uint)bind.MeshIndex >= (uint)doc.Meshes.Count)
                    issues.Add(new(VrmDiagnosticLevel.Error, VrmValidationCategory.Expressions, "expr_mesh_oob", $"Expression '{key}' references mesh {bind.MeshIndex} outside {doc.Meshes.Count}.", bind.MeshIndex));
                else
                {
                    var maxMorph = doc.Meshes[bind.MeshIndex].Primitives.Count > 0
                        ? doc.Meshes[bind.MeshIndex].Primitives.Max(p => p.MorphTargets.Count)
                        : 0;
                    if (bind.MorphTargetIndex < 0 || bind.MorphTargetIndex >= maxMorph)
                        issues.Add(new(VrmDiagnosticLevel.Error, VrmValidationCategory.Expressions, "expr_morph_oob", $"Expression '{key}' references morph target {bind.MorphTargetIndex} on mesh {bind.MeshIndex} (max {maxMorph}).", bind.MeshIndex));
                }
            }
            foreach (var mb in expr.MaterialBindings)
            {
                if ((uint)mb.MaterialIndex >= (uint)doc.Materials.Count)
                    issues.Add(new(VrmDiagnosticLevel.Error, VrmValidationCategory.Expressions, "expr_mat_oob", $"Expression '{key}' references material {mb.MaterialIndex} outside {doc.Materials.Count}.", mb.MaterialIndex));
            }
        }
    }

    private static void ValidateSpringBones(VrmDocument doc, List<VrmValidationIssue> issues)
    {
        for (var i = 0; i < doc.SpringBoneChains.Count; i++)
        {
            var chain = doc.SpringBoneChains[i];
            if (chain.JointNodeIndices.Length < 2)
                issues.Add(new(VrmDiagnosticLevel.Warning, VrmValidationCategory.SpringBone, "spring_short_chain", $"Spring chain '{chain.Name}' has fewer than 2 joints.", i));
            foreach (var j in chain.JointNodeIndices)
                if ((uint)j >= (uint)doc.Nodes.Count)
                    issues.Add(new(VrmDiagnosticLevel.Error, VrmValidationCategory.SpringBone, "spring_joint_oob", $"Spring chain '{chain.Name}' references node {j} outside {doc.Nodes.Count}.", j));
            foreach (var c in chain.ColliderIndices)
                if ((uint)c >= (uint)doc.Colliders.Count)
                    issues.Add(new(VrmDiagnosticLevel.Error, VrmValidationCategory.SpringBone, "spring_collider_oob", $"Spring chain '{chain.Name}' references collider {c} outside {doc.Colliders.Count}.", c));
        }

        for (var i = 0; i < doc.Colliders.Count; i++)
        {
            var col = doc.Colliders[i];
            if ((uint)col.NodeIndex >= (uint)doc.Nodes.Count)
                issues.Add(new(VrmDiagnosticLevel.Error, VrmValidationCategory.SpringBone, "collider_node_oob", $"Collider #{i} references node {col.NodeIndex} outside {doc.Nodes.Count}.", col.NodeIndex));
            if (col.Radius < 0f || !float.IsFinite(col.Radius))
                issues.Add(new(VrmDiagnosticLevel.Warning, VrmValidationCategory.SpringBone, "collider_bad_radius", $"Collider #{i} has invalid radius {col.Radius}.", i));
        }
    }

    private static void ValidateFirstPerson(VrmDocument doc, List<VrmValidationIssue> issues)
    {
        if (!doc.HumanoidBones.ContainsKey(HumanoidBone.Head))
            issues.Add(new(VrmDiagnosticLevel.Warning, VrmValidationCategory.FirstPerson, "fp_no_head", "Head bone missing; FirstPerson viewpoint cannot anchor to head."));
        foreach (var ann in doc.FirstPersonMeshAnnotations)
        {
            if ((uint)ann.Node >= (uint)doc.Nodes.Count)
                issues.Add(new(VrmDiagnosticLevel.Error, VrmValidationCategory.FirstPerson, "fp_node_oob", $"FirstPerson annotation references node {ann.Node} outside {doc.Nodes.Count}.", ann.Node));
        }
    }
}

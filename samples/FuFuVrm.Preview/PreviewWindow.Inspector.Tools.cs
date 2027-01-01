using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using FuFuVrm.Export;
using static FuFuVrm.Preview.ShowcaseStyle;

namespace FuFuVrm.Preview;

internal sealed partial class PreviewWindow
{
    private VrmExportResult? _lastExportResult;
    private string _lastMeshUtilityNote = string.Empty;

    private void RebuildToolsTab()
    {
        _toolsTab.Children.Clear();
        var doc = _view.Runtime.Document;
        var pose = _view.Runtime.Pose;

        // 1. Comprehensive Validator (Meta / Humanoid / Hierarchy / Names / Materials / Expressions / SpringBone / FirstPerson / ARKit52)
        _toolsTab.Children.Add(SectionTitle("合规校验器 (VrmValidator + ARKit 52)"));
        var validation = VrmValidator.Validate(doc);
        _toolsTab.Children.Add(WrapText(validation.ToSummaryText(), 11.5, validation.IsValid ? _style.Accent : Brush.Parse("#EF4444")));

        var issueList = new StackPanel { Spacing = 3 };
        if (validation.Issues.Count == 0)
        {
            issueList.Children.Add(WrapText("零错误、零告警。", 11, _style.Muted));
        }
        else
        {
            foreach (var issue in validation.Issues.Take(40))
            {
                var brush = issue.Severity switch
                {
                    VrmDiagnosticLevel.Error => Brush.Parse("#EF4444"),
                    VrmDiagnosticLevel.Warning => Brush.Parse("#F59E0B"),
                    _ => _style.Muted
                };
                issueList.Children.Add(WrapText($"[{issue.Severity}/{issue.Category}] {issue.Code}: {issue.Message}", 10.5, brush));
            }
            if (validation.Issues.Count > 40)
                issueList.Children.Add(WrapText($"… 其余 {validation.Issues.Count - 40} 条问题（可导出完整 JSON 查看）", 10.5, _style.Muted));
        }
        _toolsTab.Children.Add(new Expander
        {
            Header = $"展开问题明细（{validation.Issues.Count} 条）",
            FontSize = 11.5,
            Content = issueList
        });

        _toolsTab.Children.Add(Row(6,
            MakeButton("重新校验", RebuildToolsTab),
            MakeButton("导出校验 JSON…", async () => await SaveTextFileAsync("vrm-validation.json", validation.ToJson(), "JSON 报告", "*.json"))));

        // 2. Runtime VRM 1.0 Exporter + VrmWriter + VrmDocComparer round-trip check
        _toolsTab.Children.Add(new Separator());
        _toolsTab.Children.Add(SectionTitle("VRM 1.0 运行时导出 (VrmWriter + Round-Trip Diff)"));
        _toolsTab.Children.Add(WrapText("将当前模型（含实时材质/表情规则/FirstPerson 覆写）导出为 VRM 1.0 并执行往返校验。", 11, _style.Muted));

        _toolsTab.Children.Add(Row(6,
            MakeButton("执行导出 + 往返校验", () =>
            {
                try
                {
                    _lastExportResult = VrmDocumentExporter.Export(doc, pose);
                    Notify(_lastExportResult.IsRoundTripClean
                        ? $"导出就绪：GLB {_lastExportResult.GlbBytes.Length / 1024:N0} KB，Round-Trip Diff = 0。"
                        : $"导出完成，往返差异 {_lastExportResult.RoundTripDifferences.Count} 条。", seconds: 3);
                    RebuildToolsTab();
                }
                catch (Exception ex)
                {
                    Notify($"导出失败：{ex.Message}", true);
                }
            }),
            MakeButton("保存 .vrm…", async () => await SaveExportedGlbAsync()),
            MakeButton("保存 JSON…", async () => await SaveExportedJsonAsync())));

        if (_lastExportResult is { } exp)
        {
            _toolsTab.Children.Add(WrapText(
                $"最近导出：GLB {exp.GlbBytes.Length / 1024.0:F1} KB · 网格 {exp.MeshCount} · 材质 {exp.MaterialCount} · 表情 {exp.ExpressionCount} · 弹簧链 {exp.SpringChainCount}\n" +
                $"VrmDocComparer Round-Trip Diff：{exp.RoundTripDifferences.Count} 条（{(exp.IsRoundTripClean ? "无损一致" : "存在差异")}）",
                11, exp.IsRoundTripClean ? _style.Accent : Brush.Parse("#F59E0B")));
            foreach (var diff in exp.RoundTripDifferences.Take(12))
                _toolsTab.Children.Add(WrapText(diff, 10.5, _style.Muted));
        }

        // 3. MeshUtility (CombineMeshes + ExpressionUpdater, StripUnusedSkinJoints, FirstPerson Headless Split)
        _toolsTab.Children.Add(new Separator());
        _toolsTab.Children.Add(SectionTitle("网格工具 MeshUtility (对齐 UniGLTF / VRM10)"));
        var stats = MeshUtility.Analyze(doc);
        _toolsTab.Children.Add(KeyValue("网格 / 图元", $"{stats.MeshCount} / {stats.PrimitiveCount}"));
        _toolsTab.Children.Add(KeyValue("顶点 / 三角面", $"{stats.VertexCount:N0} / {stats.TriangleCount:N0}"));
        _toolsTab.Children.Add(KeyValue("Morph 变形体", stats.MorphTargetCount.ToString()));
        _toolsTab.Children.Add(KeyValue("蒙皮关节/未用", $"{stats.TotalSkinJoints} / {stats.UnusedSkinJoints}"));
        _toolsTab.Children.Add(KeyValue("头骨关联三角面", $"{stats.HeadBoundTriangles:N0}"));

        _toolsTab.Children.Add(Row(5,
            MakeButton("合并网格", () => ApplyMeshUtility(MeshUtility.CombineMeshes)),
            MakeButton("精简未用骨", () => ApplyMeshUtility(MeshUtility.StripUnusedSkinJoints)),
            MakeButton("去头网格(FP)", () => ApplyMeshUtility(MeshUtility.CreateFirstPersonHeadlessVariant))));

        if (_originalDocumentBeforeMeshUtility is not null)
        {
            _toolsTab.Children.Add(MakeButton("恢复原模型（撤销网格操作）", RestoreOriginalDocument));
        }
        if (!string.IsNullOrWhiteSpace(_lastMeshUtilityNote))
            _toolsTab.Children.Add(WrapText(_lastMeshUtilityNote, 11, _style.Accent));
    }

    private void ApplyMeshUtility(Func<VrmDocument, MeshUtilityOperationResult> op)
    {
        try
        {
            var curDoc = _view.Runtime.Document;
            _originalDocumentBeforeMeshUtility ??= curDoc;
            _originalReportBeforeMeshUtility ??= _view.LoadedAssetReport;
            var res = op(curDoc);
            _lastMeshUtilityNote = res.Summary;
            if (!ReferenceEquals(res.Document, curDoc))
            {
                _view.LoadController(new CharacterController(res.Document), _view.LoadedAssetReport with { Message = res.Summary });
                Present(null, null);
            }
            Notify(res.Summary, seconds: 3);
            if (_inspector.IsVisible) RebuildInspector();
        }
        catch (Exception ex)
        {
            Notify($"MeshUtility 失败：{ex.Message}", true);
        }
    }

    private void RestoreOriginalDocument()
    {
        if (_originalDocumentBeforeMeshUtility is null) return;
        var origDoc = _originalDocumentBeforeMeshUtility;
        var origReport = _originalReportBeforeMeshUtility ?? _view.LoadedAssetReport;
        _originalDocumentBeforeMeshUtility = null;
        _originalReportBeforeMeshUtility = null;
        _lastMeshUtilityNote = "已恢复原始模型。";
        _view.LoadController(new CharacterController(origDoc), origReport);
        Present(null, null);
        Notify("已恢复原始模型。", seconds: 2);
        if (_inspector.IsVisible) RebuildInspector();
    }

    private async Task SaveExportedGlbAsync()
    {
        _lastExportResult ??= VrmDocumentExporter.Export(_view.Runtime.Document, _view.Runtime.Pose);
        if (!StorageProvider.CanSave) { Notify("文件保存对话框不可用。", true); return; }
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "导出 VRM 1.0 文件",
            SuggestedFileName = $"{SanitizeFileName(_view.Runtime.Document.Metadata.Title)}-vrm1.vrm",
            DefaultExtension = "vrm",
            FileTypeChoices = [new FilePickerFileType("VRM 1.0") { Patterns = ["*.vrm"] }]
        });
        if (file is null) return;
        await using var stream = await file.OpenWriteAsync();
        await stream.WriteAsync(_lastExportResult.GlbBytes);
        Notify($"已导出 VRM 1.0（{_lastExportResult.GlbBytes.Length / 1024:N0} KB）。", seconds: 2.5);
    }

    private async Task SaveExportedJsonAsync()
    {
        _lastExportResult ??= VrmDocumentExporter.Export(_view.Runtime.Document, _view.Runtime.Pose);
        await SaveTextFileAsync($"{SanitizeFileName(_view.Runtime.Document.Metadata.Title)}-vrm1.json",
            _lastExportResult.Vrm1Json, "VRM 1.0 JSON", "*.json");
    }

    private async Task SaveTextFileAsync(string suggestedName, string content, string typeLabel, string pattern)
    {
        if (!StorageProvider.CanSave) { Notify("文件保存对话框不可用。", true); return; }
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = $"保存 {typeLabel}",
            SuggestedFileName = suggestedName,
            FileTypeChoices = [new FilePickerFileType(typeLabel) { Patterns = [pattern] }]
        });
        if (file is null) return;
        await using var stream = await file.OpenWriteAsync();
        await using var writer = new StreamWriter(stream);
        await writer.WriteAsync(content);
        Notify($"已保存 {file.Name}。", seconds: 2);
    }

    private static string SanitizeFileName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "avatar";
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim();
        return string.IsNullOrEmpty(cleaned) ? "avatar" : cleaned;
    }
}

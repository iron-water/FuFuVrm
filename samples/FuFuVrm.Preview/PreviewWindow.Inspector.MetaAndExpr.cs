using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using static FuFuVrm.Preview.ShowcaseStyle;

namespace FuFuVrm.Preview;

internal sealed partial class PreviewWindow
{
    private void RebuildMetaTab()
    {
        _metaTab.Children.Clear();
        var doc = _view.Runtime.Document;
        var report = _view.LoadedAssetReport;
        var meta = doc.Metadata;

        var thumb = DecodeThumbnail(doc);
        if (thumb is not null)
        {
            _thumbnailBitmap = thumb;
            _metaTab.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(10),
                ClipToBounds = true,
                BorderThickness = new Thickness(1),
                BorderBrush = _style.Selection,
                HorizontalAlignment = HorizontalAlignment.Left,
                Child = new Image { Source = thumb, Width = 128, Height = 128, Stretch = Stretch.UniformToFill }
            });
        }
        else
        {
            _metaTab.Children.Add(WrapText("无内嵌缩略图", 11.5, _style.Muted));
        }

        _metaTab.Children.Add(WrapText(_name.Text ?? meta.Title, 16, _style.Ink, FontWeight.SemiBold));
        _metaTab.Children.Add(KeyValue("格式", Format));
        _metaTab.Children.Add(KeyValue("版本", meta.Version));
        _metaTab.Children.Add(KeyValue("作者", meta.Authors.Count > 0 ? string.Join(", ", meta.Authors) : meta.Author));
        _metaTab.Children.Add(KeyValue("版权", meta.CopyrightInformation));
        _metaTab.Children.Add(KeyValue("联系", meta.ContactInformation));
        _metaTab.Children.Add(KeyValue("引用", meta.References.Count > 0 ? string.Join(" ; ", meta.References) : string.Empty));
        if (!string.IsNullOrWhiteSpace(meta.ThirdPartyLicenses))
            _metaTab.Children.Add(KeyValue("第三方许可", meta.ThirdPartyLicenses));
        _metaTab.Children.Add(KeyValue("来源", report.SourceName));
        if (!string.IsNullOrEmpty(report.ModelPath))
            _metaTab.Children.Add(KeyValue("文件", Path.GetFileName(report.ModelPath)));
        if (!string.IsNullOrEmpty(report.ModelSha256))
            _metaTab.Children.Add(KeyValue("SHA-256", report.ModelSha256[..Math.Min(16, report.ModelSha256.Length)] + "…"));

        _metaTab.Children.Add(new Separator());
        _metaTab.Children.Add(SectionTitle("角色权限与分发许可 (VRM 0.x / 1.0 Meta)"));
        _metaTab.Children.Add(KeyValue("允许使用人", meta.AvatarPermission));
        _metaTab.Children.Add(KeyValue("暴力表现", meta.AllowExcessivelyViolentUsage));
        _metaTab.Children.Add(KeyValue("色情表现", meta.AllowExcessivelySexualUsage));
        _metaTab.Children.Add(KeyValue("商业用途", meta.CommercialUsage));
        if (!string.IsNullOrWhiteSpace(meta.AllowPoliticalOrReligiousUsage))
            _metaTab.Children.Add(KeyValue("政治/宗教", meta.AllowPoliticalOrReligiousUsage));
        if (!string.IsNullOrWhiteSpace(meta.AllowAntisocialOrHateUsage))
            _metaTab.Children.Add(KeyValue("反社会/仇恨", meta.AllowAntisocialOrHateUsage));
        if (!string.IsNullOrWhiteSpace(meta.CreditNotation))
            _metaTab.Children.Add(KeyValue("署名要求", meta.CreditNotation));
        if (!string.IsNullOrWhiteSpace(meta.AllowRedistribution))
            _metaTab.Children.Add(KeyValue("允许再分发", meta.AllowRedistribution));
        _metaTab.Children.Add(KeyValue("修改/分发", !string.IsNullOrWhiteSpace(meta.Modification) ? meta.Modification : meta.RawLicenseName));
        _metaTab.Children.Add(KeyValue("许可 URL", !string.IsNullOrWhiteSpace(meta.LicenseUrl) ? meta.LicenseUrl : meta.License));
        if (!string.IsNullOrWhiteSpace(meta.OtherLicenseUrl))
            _metaTab.Children.Add(KeyValue("其他许可 URL", meta.OtherLicenseUrl));
        if (!string.IsNullOrWhiteSpace(meta.OtherPermissionUrl))
            _metaTab.Children.Add(KeyValue("其他权限 URL", meta.OtherPermissionUrl));

        _metaTab.Children.Add(new Separator());
        var triangles = doc.Meshes.SelectMany(m => m.Primitives).Sum(p => p.Indices.Length / 3L);
        var morphCount = doc.Meshes.SelectMany(m => m.Primitives).Sum(p => p.MorphTargets.Count);
        _metaTab.Children.Add(SectionTitle("资产统计"));
        _metaTab.Children.Add(KeyValue("节点 / 根", $"{doc.Nodes.Count} / {doc.RootNodeIndices.Length}"));
        _metaTab.Children.Add(KeyValue("人形骨骼", $"{doc.HumanoidBones.Count} / 55"));
        _metaTab.Children.Add(KeyValue("网格 / 蒙皮", $"{doc.Meshes.Count} / {doc.Skins.Count}"));
        _metaTab.Children.Add(KeyValue("三角面 / Morph", $"{triangles:N0} / {morphCount}"));
        _metaTab.Children.Add(KeyValue("材质 / 纹理", $"{doc.Materials.Count} / {doc.Textures.Count}"));
        _metaTab.Children.Add(KeyValue("表情 / 动画轨", $"{doc.Expressions.Count} / {doc.Animations.Count}"));
        _metaTab.Children.Add(KeyValue("物理链 / 碰撞体", $"{doc.SpringBoneChains.Count} / {doc.Colliders.Count}"));
        _metaTab.Children.Add(KeyValue("节点约束 / FP", $"{doc.NodeConstraints.Count} / {doc.FirstPersonMeshAnnotations.Count}"));

        var current = _view.IsPlaceholderAvatar ? null : report.RequestedPath;
        var canPin = ViewerPreferences.IsLocalModel(current) && !string.Equals(current, _settings.DefaultAvatar,
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
        if (canPin || _settings.DefaultAvatar is not null)
        {
            _metaTab.Children.Add(new Separator());
            _metaTab.Children.Add(MakeButton(
                canPin ? "将此角色设为启动默认" : "恢复内置示例为启动默认",
                () =>
                {
                    var updated = _settings with { DefaultAvatar = canPin ? current : null };
                    if (!updated.TrySave(ViewerPreferences.FilePath))
                    {
                        Notify("无法保存默认角色，请检查本机设置目录。", true);
                        return;
                    }
                    _settings = updated;
                    Notify(canPin ? "下次启动将打开此角色。" : "下次启动将显示内置示例。", seconds: 2);
                    RebuildMetaTab();
                }));
        }
    }

    private void RebuildExpressionTab()
    {
        _expressionTab.Children.Clear();
        _exprSliders.Clear();
        _vowelMeters.Clear();

        var doc = _view.Runtime.Document;
        var ctrl = _view.Controller;

        _expressionTab.Children.Add(SectionTitle("自动演示 (对齐 VRM10Viewer)"));
        _expressionTab.Children.Add(Row(8,
            MakeCheck("自动情绪", ctrl.Expressions.EnableAutoEmotions, v => { EnsurePlayingForDebug(); ctrl.Expressions.EnableAutoEmotions = v; }),
            MakeCheck("自动口型 AIUEO", ctrl.Expressions.EnableAutoLipSync, v => { EnsurePlayingForDebug(); ctrl.Expressions.EnableAutoLipSync = v; }),
            MakeCheck("自动眨眼", _view.Runtime.EnableAutoBlink, v => _view.Runtime.EnableAutoBlink = v)));

        var moodBox = new ComboBox
        {
            ItemsSource = Enum.GetValues<CharacterMood>(),
            SelectedItem = ctrl.Expressions.BaseMood,
            MinWidth = 112,
            FontSize = 12
        };
        moodBox.SelectionChanged += (_, _) =>
        {
            if (_syncingInspector || moodBox.SelectedItem is not CharacterMood mood) return;
            ctrl.SetBaseMood(mood);
            _view.RequestRedraw();
        };

        var clearBtn = MakeButton("全部归零", () =>
        {
            ctrl.Expressions.EnableAutoEmotions = false;
            ctrl.Expressions.EnableAutoLipSync = false;
            ctrl.Expressions.ClearManualOverrides();
            ctrl.SetBaseMood(CharacterMood.Neutral);
            _view.Runtime.Pose.ClearExpressions();
            _view.Runtime.Pose.ClearExpressionRuleOverrides();
            _view.Runtime.Pose.ResolveMorphWeights();
            RebuildExpressionTab();
            _view.RequestRedraw();
        });
        _expressionTab.Children.Add(Row(8, _style.Label("基础情绪", 12, _style.Muted), moodBox, clearBtn));

        if (doc.Expressions.Count == 0)
        {
            _expressionTab.Children.Add(WrapText("当前模型未声明任何表情（expressions）。", 12, _style.Muted));
        }
        else
        {
            var presets = VrmExpressionPresetOrder
                .Where(name => doc.Expressions.ContainsKey(name))
                .Select(name => doc.Expressions[name])
                .ToList();
            var customs = doc.Expressions.Values
                .Where(e => !VrmExpressionPresetSet.Contains(e.Name))
                .OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (presets.Count > 0)
            {
                _expressionTab.Children.Add(SectionTitle($"预设 Preset（{presets.Count}，可实时改 Binary / Override）"));
                foreach (var expr in presets) AddExpressionRow(expr);
            }
            if (customs.Count > 0)
            {
                _expressionTab.Children.Add(SectionTitle($"自定义 Custom（{customs.Count}）"));
                foreach (var expr in customs) AddExpressionRow(expr);
            }
        }

        _expressionTab.Children.Add(new Separator());
        _expressionTab.Children.Add(SectionTitle("口型与语音驱动 (LipSync)"));
        _lipStateText = WrapText("状态：Idle  |  开合度：0.00", 11.5, _style.Muted);
        _expressionTab.Children.Add(_lipStateText);

        foreach (var vowel in SpeechPinyin.VrmVowelKeys)
        {
            var bar = new ProgressBar { Minimum = 0, Maximum = 1, Value = 0, Height = 9, MinWidth = 140 };
            var valText = _style.Label("0.00", 11, _style.Muted);
            valText.Width = 34;
            valText.HorizontalAlignment = HorizontalAlignment.Right;
            var row = new Grid { ColumnDefinitions = new("32,*,38"), Margin = new Thickness(0, 1) };
            row.Children.Add(_style.Label(vowel, 11.5, _style.Ink, FontWeight.Medium));
            Grid.SetColumn(bar, 1);
            Grid.SetColumn(valText, 2);
            row.Children.Add(bar);
            row.Children.Add(valText);
            _vowelMeters[vowel] = (bar, valText);
            _expressionTab.Children.Add(row);
        }

        var textInput = new TextBox { Text = "你好，欢迎使用 FuFuVrm 模型调试台。", FontSize = 12 };
        _expressionTab.Children.Add(textInput);
        var speakBtn = MakeButton("试播文本", () =>
        {
            if (string.IsNullOrWhiteSpace(textInput.Text)) return;
            EnsurePlayingForDebug();
            _view.Controller.FeedSpeechText(textInput.Text);
        });
        var pinyinBtn = MakeButton("拼音轨", () =>
        {
            EnsurePlayingForDebug();
            var track = SpeechVisemeTrack.FromPinyinAnnotations(
            [
                new("ni3", 0.00, 0.22, 0.85f), new("hao3", 0.22, 0.28, 0.95f),
                new("huan1", 0.54, 0.24, 0.85f), new("ying2", 0.78, 0.24, 0.80f),
                new("yu3", 1.06, 0.26, 0.90f), new("wo3", 1.32, 0.26, 0.90f)
            ]);
            _view.Controller.LipSync.PlayTrack(track);
        });
        var stopBtn = MakeButton("停止", () => _view.Controller.StopSpeech());
        _expressionTab.Children.Add(Row(6, speakBtn, pinyinBtn, stopBtn));

        _expressionTab.Children.Add(MakeValueSlider("RMS 振幅直驱", 0, 1, 0, amp =>
        {
            EnsurePlayingForDebug();
            _view.Controller.SetSpeechAmplitude(Math.Clamp(amp, 0f, 1f));
        }));

        _expressionTab.Children.Add(new Separator());
        var arkit = VrmValidator.AuditArKit52(doc);
        var arkitBody = new StackPanel { Spacing = 3 };
        arkitBody.Children.Add(WrapText($"命中 {arkit.MatchedCount} / {arkit.TotalCount} ({arkit.CoveragePercent:F0}%)", 11.5, _style.Ink, FontWeight.SemiBold));
        var matchedText = string.Join(", ", arkit.Entries.Where(e => e.Matched).Select(e => e.Key));
        var missingText = string.Join(", ", arkit.Entries.Where(e => !e.Matched).Select(e => e.Key));
        if (!string.IsNullOrEmpty(matchedText)) arkitBody.Children.Add(WrapText("已有：" + matchedText, 10.5, _style.Accent));
        if (!string.IsNullOrEmpty(missingText)) arkitBody.Children.Add(WrapText("缺失：" + missingText, 10.5, _style.Muted));
        _expressionTab.Children.Add(new Expander
        {
            Header = $"ARKit 52 表情键检测 ({arkit.MatchedCount}/52)",
            FontSize = 11.5,
            Content = arkitBody
        });
    }

    private void AddExpressionRow(VrmExpression expr)
    {
        var pose = _view.Runtime.Pose;
        var rule = pose.GetEffectiveExpressionRule(expr);
        var bindInfo = $"M:{expr.MorphBindings.Count} C:{expr.MaterialBindings.Count}";

        var header = new Grid { ColumnDefinitions = new("*,Auto,Auto") };
        header.Children.Add(WrapText($"{expr.Name}  ({bindInfo})", 11.5, _style.Ink));
        var binCb = new CheckBox
        {
            Content = "Bin",
            IsChecked = rule.IsBinary,
            FontSize = 10.5,
            Foreground = _style.Muted,
            Margin = new Thickness(4, 0)
        };
        Grid.SetColumn(binCb, 1);
        var readout = _style.Label("0.00", 11, _style.Muted);
        Grid.SetColumn(readout, 2);
        header.Children.Add(binCb);
        header.Children.Add(readout);

        var initial = _view.Controller.Expressions.GetManualOverride(expr.Name);
        var slider = new Slider { Minimum = 0, Maximum = 1, Value = initial, TickFrequency = 0.05 };
        slider.ValueChanged += (_, e) =>
        {
            if (_syncingInspector) return;
            var w = (float)Math.Clamp(e.NewValue, 0.0, 1.0);
            _view.Controller.Expressions.SetManualOverride(expr.Name, w);
            if (!_playing)
            {
                pose.SetExpressionWeight(expr.Name, w);
                pose.ResolveMorphWeights();
            }
            readout.Text = pose.GetResolvedExpressionWeight(expr.Name).ToString("0.00", CultureInfo.InvariantCulture);
            _view.RequestRedraw();
        };

        void CommitRule(ExpressionRuleOverride updated)
        {
            pose.SetExpressionRuleOverride(expr.Name, updated);
            pose.ResolveMorphWeights();
            _view.RequestRedraw();
        }

        binCb.IsCheckedChanged += (_, _) =>
        {
            if (_syncingInspector) return;
            var cur = pose.GetEffectiveExpressionRule(expr);
            CommitRule(cur with { IsBinary = binCb.IsChecked == true });
        };

        var stack = new StackPanel { Spacing = 0, Children = { header, slider } };

        // Show Override dropdowns (Mouth / Blink / LookAt) for non-blink/non-mouth/non-lookat expressions (matches EmotionElement).
        if (!VrmExpressionKinds.IsBlink(expr.Name) && !VrmExpressionKinds.IsMouth(expr.Name) && !VrmExpressionKinds.IsLookAt(expr.Name))
        {
            var overrideValues = Enum.GetValues<VrmExpressionOverride>();
            ComboBox MakeOverrideBox(string prefix, VrmExpressionOverride val, Func<ExpressionRuleOverride, VrmExpressionOverride, ExpressionRuleOverride> set)
            {
                var box = new ComboBox
                {
                    ItemsSource = overrideValues.Select(v => $"{prefix}:{v}").ToArray(),
                    SelectedIndex = (int)val,
                    FontSize = 10,
                    MinWidth = 96,
                    Padding = new Thickness(4, 2)
                };
                box.SelectionChanged += (_, _) =>
                {
                    if (_syncingInspector || box.SelectedIndex < 0) return;
                    CommitRule(set(pose.GetEffectiveExpressionRule(expr), (VrmExpressionOverride)box.SelectedIndex));
                };
                return box;
            }
            stack.Children.Add(Row(4,
                MakeOverrideBox("口", rule.OverrideMouth, (r, v) => r with { OverrideMouth = v }),
                MakeOverrideBox("眨", rule.OverrideBlink, (r, v) => r with { OverrideBlink = v }),
                MakeOverrideBox("视", rule.OverrideLookAt, (r, v) => r with { OverrideLookAt = v })));
        }

        _exprSliders.Add((expr.Name, slider, readout));
        _expressionTab.Children.Add(stack);
    }
}

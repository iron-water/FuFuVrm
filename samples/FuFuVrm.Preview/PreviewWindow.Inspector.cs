using System.Globalization;
using System.Numerics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using FuFuVrm.Avalonia;
using static FuFuVrm.Preview.ShowcaseStyle;

namespace FuFuVrm.Preview;

internal sealed partial class PreviewWindow
{
    private enum LookAtMode { Off, Pointer, Manual }

    private static readonly string[] VrmExpressionPresetOrder =
    [
        "happy", "angry", "sad", "relaxed", "surprised",
        "aa", "ih", "ou", "ee", "oh",
        "blink", "blinkLeft", "blinkRight",
        "lookUp", "lookDown", "lookLeft", "lookRight",
        "neutral"
    ];

    private static readonly HashSet<string> VrmExpressionPresetSet =
        new(VrmExpressionPresetOrder, StringComparer.OrdinalIgnoreCase);

    private readonly Border _inspector = new()
    {
        Width = 348,
        HorizontalAlignment = HorizontalAlignment.Right,
        VerticalAlignment = VerticalAlignment.Stretch,
        Margin = new Thickness(0, 10, 14, 10),
        CornerRadius = new CornerRadius(16),
        BorderThickness = new Thickness(1),
        Padding = new Thickness(12, 10, 12, 12),
        IsVisible = false
    };

    private Button? _inspectorButton;
    private readonly TabControl _inspectorTabs = new() { Padding = new Thickness(0, 6, 0, 0) };
    private readonly StackPanel _metaTab = new() { Spacing = 8 };
    private readonly StackPanel _expressionTab = new() { Spacing = 6 };
    private readonly StackPanel _lipSyncTab = new() { Spacing = 8 };
    private readonly StackPanel _lookAtTab = new() { Spacing = 8 };
    private readonly StackPanel _physicsTab = new() { Spacing = 8 };
    private readonly StackPanel _renderTab = new() { Spacing = 8 };

    private readonly List<(string Name, Slider Slider, TextBlock Readout)> _exprSliders = [];
    private readonly Dictionary<string, (ProgressBar Bar, TextBlock Value)> _vowelMeters = new(StringComparer.OrdinalIgnoreCase);
    private TextBlock? _lipStateText;
    private TextBlock? _lookAtReadout;
    private TextBlock? _physicsStateText;
    private TextBlock? _renderStatsText;
    private TextBlock? _renderDiagText;
    private LookAtMode _lookAtMode = LookAtMode.Off;
    private float _manualLookYaw;
    private float _manualLookPitch;
    private bool _syncingInspector;
    private Bitmap? _thumbnailBitmap;

    private void InitializeInspector()
    {
        var title = _style.Label("模型调试面板", 15, _style.Ink, FontWeight.SemiBold);
        var subtitle = _style.Label("VRM10Viewer 对齐  ·  F2", 11, _style.Muted);
        var titleStack = new StackPanel { Spacing = 1, Children = { title, subtitle } };
        var close = _style.ActionButton(Icon(ClosePanel, _style.Muted, 16), "收起调试面板  ·  F2", ToggleInspector);
        Grid.SetColumn(close, 1);
        var header = new Grid
        {
            ColumnDefinitions = new("*,Auto"),
            Margin = new Thickness(2, 0, 0, 4),
            Children = { titleStack, close }
        };

        _inspectorTabs.Items.Add(MakeTab("信息", _metaTab));
        _inspectorTabs.Items.Add(MakeTab("表情", _expressionTab));
        _inspectorTabs.Items.Add(MakeTab("口型", _lipSyncTab));
        _inspectorTabs.Items.Add(MakeTab("视线", _lookAtTab));
        _inspectorTabs.Items.Add(MakeTab("物理", _physicsTab));
        _inspectorTabs.Items.Add(MakeTab("渲染", _renderTab));

        Grid.SetRow(_inspectorTabs, 1);
        _inspector.Child = new Grid
        {
            RowDefinitions = new("Auto,*"),
            Children = { header, _inspectorTabs }
        };
    }

    private static TabItem MakeTab(string header, Control body) => new()
    {
        Header = header,
        FontSize = 12,
        Padding = new Thickness(7, 4),
        Content = new ScrollViewer
        {
            Content = new Border { Padding = new Thickness(2, 6, 8, 8), Child = body },
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        }
    };

    private void ToggleInspector() => SetInspectorVisible(!_inspector.IsVisible);

    private void SetInspectorVisible(bool visible)
    {
        if (_inspector.IsVisible == visible) return;
        _inspector.IsVisible = visible;
        if (_inspectorButton is not null)
            _inspectorButton.Background = visible ? _style.Selection : Brushes.Transparent;
        if (visible)
        {
            RebuildInspector();
            UpdateInspectorReadout();
        }
        UpdateReadback();
    }

    private void RebuildInspector()
    {
        _syncingInspector = true;
        try
        {
            DisposeThumbnail();
            RebuildMetaTab();
            RebuildExpressionTab();
            RebuildLipSyncTab();
            RebuildLookAtTab();
            RebuildPhysicsTab();
            RebuildRenderTab();
        }
        finally
        {
            _syncingInspector = false;
        }
    }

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
            _metaTab.Children.Add(WrapText("无内嵌缩略图", 12, _style.Muted));
        }

        _metaTab.Children.Add(WrapText(_name.Text ?? meta.Title, 16, _style.Ink, FontWeight.SemiBold));
        _metaTab.Children.Add(KeyValue("格式", Format));
        _metaTab.Children.Add(KeyValue("版本", string.IsNullOrWhiteSpace(meta.Version) ? "未声明" : meta.Version));
        _metaTab.Children.Add(KeyValue("作者", string.IsNullOrWhiteSpace(meta.Author) ? "未声明" : meta.Author));
        _metaTab.Children.Add(KeyValue("许可", string.IsNullOrWhiteSpace(meta.License) ? "未声明" : meta.License));
        _metaTab.Children.Add(KeyValue("来源", report.SourceName));
        if (!string.IsNullOrEmpty(report.ModelPath))
            _metaTab.Children.Add(KeyValue("文件", Path.GetFileName(report.ModelPath)));
        if (!string.IsNullOrEmpty(report.ModelSha256))
            _metaTab.Children.Add(KeyValue("SHA-256", report.ModelSha256[..Math.Min(16, report.ModelSha256.Length)] + "…"));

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
        _metaTab.Children.Add(KeyValue("节点约束", doc.NodeConstraints.Count.ToString(CultureInfo.InvariantCulture)));
        _metaTab.Children.Add(KeyValue("视线模式", doc.LookAt.ExpressionMode ? "Expression" : "Bone"));
        _metaTab.Children.Add(KeyValue("FirstPerson 标记", doc.FirstPersonMeshAnnotations.Count.ToString(CultureInfo.InvariantCulture)));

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

        var doc = _view.Runtime.Document;
        var ctrl = _view.Controller;

        var autoBlink = new CheckBox
        {
            Content = "自动眨眼",
            IsChecked = _view.Runtime.EnableAutoBlink,
            Foreground = _style.Ink,
            FontSize = 12
        };
        autoBlink.IsCheckedChanged += (_, _) =>
        {
            if (_syncingInspector) return;
            _view.Runtime.EnableAutoBlink = autoBlink.IsChecked == true;
        };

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
            ctrl.Expressions.ClearManualOverrides();
            ctrl.SetBaseMood(CharacterMood.Neutral);
            _view.Runtime.Pose.ClearExpressions();
            _view.Runtime.Pose.ResolveMorphWeights();
            _syncingInspector = true;
            try
            {
                moodBox.SelectedItem = CharacterMood.Neutral;
                foreach (var (_, slider, readout) in _exprSliders)
                {
                    slider.Value = 0;
                    readout.Text = "0.00";
                }
            }
            finally { _syncingInspector = false; }
            _view.RequestRedraw();
        });

        _expressionTab.Children.Add(Row(8, autoBlink, clearBtn));
        _expressionTab.Children.Add(Row(8, _style.Label("基础情绪", 12, _style.Muted), moodBox));

        if (doc.Expressions.Count == 0)
        {
            _expressionTab.Children.Add(WrapText("当前模型未声明任何表情（expressions）。", 12, _style.Muted));
            return;
        }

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
            _expressionTab.Children.Add(SectionTitle($"预设 Preset（{presets.Count}）"));
            foreach (var expr in presets)
                AddExpressionRow(expr);
        }

        if (customs.Count > 0)
        {
            _expressionTab.Children.Add(SectionTitle($"自定义 Custom（{customs.Count}）"));
            foreach (var expr in customs)
                AddExpressionRow(expr);
        }
    }

    private void AddExpressionRow(VrmExpression expr)
    {
        var flags = new List<string>();
        if (expr.IsBinary) flags.Add("binary");
        if (expr.OverrideBlink != VrmExpressionOverride.None) flags.Add($"blink:{expr.OverrideBlink}");
        if (expr.OverrideLookAt != VrmExpressionOverride.None) flags.Add($"look:{expr.OverrideLookAt}");
        if (expr.OverrideMouth != VrmExpressionOverride.None) flags.Add($"mouth:{expr.OverrideMouth}");
        var label = flags.Count > 0 ? $"{expr.Name}  [{string.Join(", ", flags)}]" : expr.Name;

        var header = new Grid { ColumnDefinitions = new("*,Auto") };
        header.Children.Add(WrapText(label, 12, _style.Ink));
        var readout = _style.Label("0.00", 11, _style.Muted);
        Grid.SetColumn(readout, 1);
        header.Children.Add(readout);

        var initial = _view.Controller.Expressions.GetManualOverride(expr.Name);
        var slider = new Slider
        {
            Minimum = 0,
            Maximum = 1,
            Value = initial,
            TickFrequency = 0.05
        };
        slider.ValueChanged += (_, e) =>
        {
            if (_syncingInspector) return;
            var w = (float)Math.Clamp(e.NewValue, 0.0, 1.0);
            _view.Controller.Expressions.SetManualOverride(expr.Name, w);
            if (!_playing)
            {
                _view.Runtime.Pose.SetExpressionWeight(expr.Name, w);
                _view.Runtime.Pose.ResolveMorphWeights();
            }
            readout.Text = w.ToString("0.00", CultureInfo.InvariantCulture);
            _view.RequestRedraw();
        };

        _exprSliders.Add((expr.Name, slider, readout));
        _expressionTab.Children.Add(new StackPanel { Spacing = 0, Children = { header, slider } });
    }

    private void RebuildLipSyncTab()
    {
        _lipSyncTab.Children.Clear();
        _vowelMeters.Clear();

        _lipStateText = WrapText("状态：Idle  |  开合度：0.00", 12, _style.Muted);
        _lipSyncTab.Children.Add(_lipStateText);

        _lipSyncTab.Children.Add(SectionTitle("元音输出（aa / ih / ou / ee / oh）"));
        foreach (var vowel in SpeechPinyin.VrmVowelKeys)
        {
            var bar = new ProgressBar { Minimum = 0, Maximum = 1, Value = 0, Height = 10, MinWidth = 140 };
            var valText = _style.Label("0.00", 11, _style.Muted);
            valText.Width = 34;
            var row = new Grid { ColumnDefinitions = new("36,*,38"), Margin = new Thickness(0, 2) };
            var keyText = _style.Label(vowel, 12, _style.Ink, FontWeight.Medium);
            Grid.SetColumn(bar, 1);
            Grid.SetColumn(valText, 2);
            valText.HorizontalAlignment = HorizontalAlignment.Right;
            row.Children.Add(keyText);
            row.Children.Add(bar);
            row.Children.Add(valText);
            _vowelMeters[vowel] = (bar, valText);
            _lipSyncTab.Children.Add(row);
        }

        _lipSyncTab.Children.Add(new Separator());
        _lipSyncTab.Children.Add(SectionTitle("文本流口型估计（非 ASR）"));
        var textInput = new TextBox
        {
            Text = "你好，欢迎使用 FuFuVrm 模型调试台。",
            FontSize = 12
        };
        _lipSyncTab.Children.Add(textInput);

        var speakBtn = MakeButton("试播文本", () =>
        {
            if (string.IsNullOrWhiteSpace(textInput.Text)) return;
            EnsurePlayingForDebug();
            _view.Controller.FeedSpeechText(textInput.Text);
        });
        var pinyinBtn = MakeButton("试播拼音时间轨", () =>
        {
            EnsurePlayingForDebug();
            var track = SpeechVisemeTrack.FromPinyinAnnotations(
            [
                new("ni3", 0.00, 0.22, 0.85f),
                new("hao3", 0.22, 0.28, 0.95f),
                new("huan1", 0.54, 0.24, 0.85f),
                new("ying2", 0.78, 0.24, 0.80f),
                new("yu3", 1.06, 0.26, 0.90f),
                new("wo3", 1.32, 0.26, 0.90f)
            ]);
            _view.Controller.LipSync.PlayTrack(track);
        });
        var stopBtn = MakeButton("停止", () => _view.Controller.StopSpeech());
        _lipSyncTab.Children.Add(Row(6, speakBtn, pinyinBtn, stopBtn));

        _lipSyncTab.Children.Add(SectionTitle("RMS 振幅直驱测试"));
        var ampSlider = new Slider { Minimum = 0, Maximum = 1, Value = 0 };
        ampSlider.ValueChanged += (_, e) =>
        {
            if (_syncingInspector) return;
            EnsurePlayingForDebug();
            _view.Controller.SetSpeechAmplitude((float)Math.Clamp(e.NewValue, 0.0, 1.0));
        };
        _lipSyncTab.Children.Add(ampSlider);
    }

    private void RebuildLookAtTab()
    {
        _lookAtTab.Children.Clear();
        var doc = _view.Runtime.Document;

        var modeBox = new ComboBox
        {
            ItemsSource = new[] { "关闭 / 归正", "跟随鼠标", "手动角度" },
            SelectedIndex = (int)_lookAtMode,
            MinWidth = 140,
            FontSize = 12
        };

        var yawRow = MakeValueSlider("目标 Yaw (°)", -60, 60, _manualLookYaw, val =>
        {
            _manualLookYaw = val;
            if (_lookAtMode == LookAtMode.Manual)
                ApplyManualLookAt();
        });
        var pitchRow = MakeValueSlider("目标 Pitch (°)", -45, 45, _manualLookPitch, val =>
        {
            _manualLookPitch = val;
            if (_lookAtMode == LookAtMode.Manual)
                ApplyManualLookAt();
        });

        modeBox.SelectionChanged += (_, _) =>
        {
            if (_syncingInspector) return;
            _lookAtMode = (LookAtMode)Math.Clamp(modeBox.SelectedIndex, 0, 2);
            _view.TrackPointerWithLookAt = _lookAtMode == LookAtMode.Pointer;
            yawRow.IsEnabled = pitchRow.IsEnabled = _lookAtMode == LookAtMode.Manual;
            if (_lookAtMode == LookAtMode.Off)
                _view.Controller.ClearLookAt();
            else if (_lookAtMode == LookAtMode.Manual)
                ApplyManualLookAt();
            _view.RequestRedraw();
        };

        yawRow.IsEnabled = pitchRow.IsEnabled = _lookAtMode == LookAtMode.Manual;

        var resetBtn = MakeButton("归正视线", () =>
        {
            _syncingInspector = true;
            try
            {
                _manualLookYaw = 0;
                _manualLookPitch = 0;
                _lookAtMode = LookAtMode.Off;
                _view.TrackPointerWithLookAt = false;
                modeBox.SelectedIndex = 0;
                yawRow.IsEnabled = pitchRow.IsEnabled = false;
            }
            finally { _syncingInspector = false; }
            _view.Controller.ClearLookAt();
            RebuildLookAtTab();
            _view.RequestRedraw();
        });

        _lookAtTab.Children.Add(Row(8, _style.Label("目标模式", 12, _style.Muted), modeBox));
        _lookAtTab.Children.Add(yawRow);
        _lookAtTab.Children.Add(pitchRow);
        _lookAtTab.Children.Add(resetBtn);
        _lookAtTab.Children.Add(new Separator());
        _lookAtTab.Children.Add(KeyValue("类型", doc.LookAt.ExpressionMode ? "Expression（表情驱动）" : "Bone（眼球骨驱动）"));
        var off = doc.LookAt.OffsetFromHeadBone;
        _lookAtTab.Children.Add(KeyValue("头骨偏移", $"({off.X:F3}, {off.Y:F3}, {off.Z:F3}) m"));
        _lookAtTab.Children.Add(KeyValue("水平/垂直上限",
            $"±{doc.LookAt.HeadMaxYawDegrees:F0}° / ±{doc.LookAt.HeadMaxPitchDegrees:F0}°"));
        _lookAtReadout = WrapText("", 12, _style.Muted);
        _lookAtTab.Children.Add(_lookAtReadout);
    }

    private void ApplyManualLookAt()
    {
        var spec = _view.Runtime.Document.LookAt;
        var nx = spec.HeadMaxYawDegrees > 1e-3f ? _manualLookYaw / spec.HeadMaxYawDegrees : 0f;
        var ny = spec.HeadMaxPitchDegrees > 1e-3f ? _manualLookPitch / spec.HeadMaxPitchDegrees : 0f;
        _view.Controller.LookAtNormalized(nx, ny);
    }

    private void RebuildPhysicsTab()
    {
        _physicsTab.Children.Clear();
        var rt = _view.Runtime;
        var doc = rt.Document;

        var enableCb = new CheckBox { Content = "启用物理 (SpringBone)", IsChecked = rt.EnableSpringBones, Foreground = _style.Ink, FontSize = 12 };
        enableCb.IsCheckedChanged += (_, _) => { if (!_syncingInspector) rt.EnableSpringBones = enableCb.IsChecked == true; };

        var writebackCb = new CheckBox { Content = "停止写回 (StopWriteback)", IsChecked = rt.SpringBones.StopWriteback, Foreground = _style.Ink, FontSize = 12 };
        writebackCb.IsCheckedChanged += (_, _) => { if (!_syncingInspector) rt.SpringBones.StopWriteback = writebackCb.IsChecked == true; };

        var scaleCb = new CheckBox { Content = "运行时缩放跟随", IsChecked = rt.SpringBones.SupportsScalingAtRuntime, Foreground = _style.Ink, FontSize = 12 };
        scaleCb.IsCheckedChanged += (_, _) => { if (!_syncingInspector) rt.SpringBones.SupportsScalingAtRuntime = scaleCb.IsChecked == true; };

        var breathCb = new CheckBox { Content = "微呼吸", IsChecked = rt.EnableSubtleBreathing, Foreground = _style.Ink, FontSize = 12 };
        breathCb.IsCheckedChanged += (_, _) => { if (!_syncingInspector) rt.EnableSubtleBreathing = breathCb.IsChecked == true; };

        _physicsTab.Children.Add(enableCb);
        _physicsTab.Children.Add(writebackCb);
        _physicsTab.Children.Add(scaleCb);
        _physicsTab.Children.Add(breathCb);
        _physicsTab.Children.Add(new Separator());

        _physicsTab.Children.Add(SectionTitle("恒定外力 External Force (对齐 VRM10Viewer)"));
        _physicsTab.Children.Add(MakeValueSlider("External X", -15, 15, rt.ConstantExternalForce.X,
            x => rt.ConstantExternalForce = rt.ConstantExternalForce with { X = x }));
        _physicsTab.Children.Add(MakeValueSlider("External Y", -15, 15, rt.ConstantExternalForce.Y,
            y => rt.ConstantExternalForce = rt.ConstantExternalForce with { Y = y }));
        _physicsTab.Children.Add(MakeValueSlider("External Z", -15, 15, rt.ConstantExternalForce.Z,
            z => rt.ConstantExternalForce = rt.ConstantExternalForce with { Z = z }));

        _physicsTab.Children.Add(SectionTitle("脉动环境风 Ambient Wind"));
        _physicsTab.Children.Add(MakeValueSlider("Wind X", -10, 10, rt.AmbientWind.X,
            x => rt.AmbientWind = rt.AmbientWind with { X = x }));
        _physicsTab.Children.Add(MakeValueSlider("Wind Y", -10, 10, rt.AmbientWind.Y,
            y => rt.AmbientWind = rt.AmbientWind with { Y = y }));
        _physicsTab.Children.Add(MakeValueSlider("Wind Z", -10, 10, rt.AmbientWind.Z,
            z => rt.AmbientWind = rt.AmbientWind with { Z = z }));

        var zeroForce = MakeButton("外力归零", () =>
        {
            rt.ConstantExternalForce = Vector3.Zero;
            rt.AmbientWind = Vector3.Zero;
            RebuildPhysicsTab();
        });
        var gust = MakeButton("风冲击", () =>
        {
            EnsurePlayingForDebug();
            _view.Controller.ApplyPhysicsImpulse(new Vector3(6f, 0.8f, -1.5f));
        });
        var resetPhys = MakeButton("重置尾巴", () =>
        {
            rt.SpringBones.Reset(rt.Pose);
            _view.RequestRedraw();
        });
        _physicsTab.Children.Add(Row(6, zeroForce, gust, resetPhys));

        _physicsTab.Children.Add(new Separator());
        _physicsStateText = WrapText("", 12, _style.Muted);
        _physicsTab.Children.Add(_physicsStateText);

        var colCounts = doc.Colliders
            .GroupBy(c => c.Shape)
            .OrderBy(g => g.Key.ToString(), StringComparer.Ordinal)
            .Select(g => $"{g.Key}={g.Count()}")
            .ToArray();
        _physicsTab.Children.Add(SectionTitle($"碰撞体（{doc.Colliders.Count}）"));
        _physicsTab.Children.Add(WrapText(colCounts.Length == 0 ? "无" : string.Join(" · ", colCounts), 11, _style.Muted));

        _physicsTab.Children.Add(SectionTitle($"弹簧链（{doc.SpringBoneChains.Count}）"));
        if (doc.SpringBoneChains.Count == 0)
        {
            _physicsTab.Children.Add(WrapText("无 SpringBone 链", 11, _style.Muted));
        }
        else
        {
            foreach (var chain in doc.SpringBoneChains.Take(32))
            {
                var limitCount = chain.Joints.Count(j => j.AngleLimit.Kind != FuFuVrm.SpringBone.AngleLimitKind.None);
                var label = string.IsNullOrWhiteSpace(chain.Name) ? "chain" : chain.Name;
                var info = $"{label} · {chain.JointNodeIndices.Length} 骨 · k={chain.Stiffness:F2} g={chain.GravityPower:F2} d={chain.DragForce:F2} col={chain.ColliderIndices.Length}" +
                           (limitCount > 0 ? $" limit={limitCount}" : "");
                _physicsTab.Children.Add(WrapText(info, 11, _style.Muted));
            }
            if (doc.SpringBoneChains.Count > 32)
                _physicsTab.Children.Add(WrapText($"… 其余 {doc.SpringBoneChains.Count - 32} 条链已折叠", 11, _style.Muted));
        }

        if (doc.NodeConstraints.Count > 0)
        {
            _physicsTab.Children.Add(SectionTitle($"节点约束（{doc.NodeConstraints.Count}）"));
            var byKind = doc.NodeConstraints.GroupBy(c => c.Kind).Select(g => $"{g.Key}={g.Count()}");
            _physicsTab.Children.Add(WrapText(string.Join(" · ", byKind), 11, _style.Muted));
        }
    }

    private void RebuildRenderTab()
    {
        _renderTab.Children.Clear();
        var s = _view.ShaderStyle;
        var diag = _view.GetDiagnostics();

        _renderTab.Children.Add(SectionTitle("着色预设（V 键循环）"));
        var styleBox = new ComboBox
        {
            ItemsSource = RenderStyles.Select(r => r.Label).ToArray(),
            SelectedIndex = _renderStyleIndex,
            MinWidth = 150,
            FontSize = 12
        };
        styleBox.SelectionChanged += (_, _) =>
        {
            if (_syncingInspector || styleBox.SelectedIndex < 0) return;
            SetRenderStyle(styleBox.SelectedIndex);
            RebuildRenderTab();
        };
        _renderTab.Children.Add(styleBox);

        void AddToggle(string label, bool value, Action<bool> set)
        {
            var cb = new CheckBox { Content = label, IsChecked = value, Foreground = _style.Ink, FontSize = 12 };
            cb.IsCheckedChanged += (_, _) =>
            {
                if (_syncingInspector) return;
                set(cb.IsChecked == true);
                _view.RequestRedraw();
            };
            _renderTab.Children.Add(cb);
        }

        AddToggle("忠实 MToon 1.0 分支", s.UseFaithfulMToon, v => s.UseFaithfulMToon = v);
        AddToggle("sRGB 纹理/输出", s.EnableSrgb, v => s.EnableSrgb = v);
        AddToggle("描边 (Outline)", s.OutlineEnabled, v => s.OutlineEnabled = v);
        AddToggle("地面阴影", s.GroundShadowEnabled, v => s.GroundShadowEnabled = v);
        AddToggle("AlphaToCoverage (MASK)", s.AlphaToCoverage, v => s.AlphaToCoverage = v);
        AddToggle("强制 2D Skia 回退", _view.Force2DFallback, v => _view.Force2DFallback = v);

        var fpsOptions = new[] { 24, 30, 60, 120 };
        var fpsBox = new ComboBox
        {
            ItemsSource = fpsOptions.Select(f => $"{f} FPS").ToArray(),
            SelectedIndex = Math.Max(0, Array.IndexOf(fpsOptions, _view.TargetFps)),
            MinWidth = 100,
            FontSize = 12
        };
        fpsBox.SelectionChanged += (_, _) =>
        {
            if (_syncingInspector || fpsBox.SelectedIndex < 0) return;
            _view.TargetFps = fpsOptions[fpsBox.SelectedIndex];
        };
        _renderTab.Children.Add(Row(8, _style.Label("帧率上限", 12, _style.Muted), fpsBox));

        _renderTab.Children.Add(new Separator());
        _renderTab.Children.Add(SectionTitle("后端与仿真时钟"));
        _renderTab.Children.Add(KeyValue("后端", diag.BackendKind));
        if (!string.IsNullOrWhiteSpace(diag.GlRenderer))
            _renderTab.Children.Add(KeyValue("GPU", diag.GlRenderer));
        if (!string.IsNullOrWhiteSpace(diag.GlApiVersion))
            _renderTab.Children.Add(KeyValue("API", diag.GlApiVersion));
        _renderStatsText = WrapText("", 11, _style.Muted);
        _renderTab.Children.Add(_renderStatsText);

        _renderTab.Children.Add(new Separator());
        _renderTab.Children.Add(SectionTitle("材质诊断"));
        _renderDiagText = WrapText(string.IsNullOrWhiteSpace(diag.MaterialDiagnostics) ? "等待首帧材质探测…" : diag.MaterialDiagnostics, 11, _style.Muted);
        _renderTab.Children.Add(_renderDiagText);

        var docDiags = _view.Runtime.Document.Diagnostics;
        _renderTab.Children.Add(SectionTitle($"加载器诊断（{docDiags.Count}）"));
        if (docDiags.Count == 0)
        {
            _renderTab.Children.Add(WrapText("无告警或错误。", 11, _style.Muted));
        }
        else
        {
            foreach (var d in docDiags.Take(40))
                _renderTab.Children.Add(WrapText($"[{d.Level}] {d.Code}: {d.Message}", 11, _style.Muted));
            if (docDiags.Count > 40)
                _renderTab.Children.Add(WrapText($"… 其余 {docDiags.Count - 40} 条已折叠", 11, _style.Muted));
        }
    }

    private void UpdateInspectorReadout()
    {
        if (!_inspector.IsVisible) return;
        var pose = _view.Runtime.Pose;

        if (_exprSliders.Count > 0)
        {
            foreach (var (name, _, readout) in _exprSliders)
                readout.Text = pose.GetResolvedExpressionWeight(name).ToString("0.00", CultureInfo.InvariantCulture);
        }

        if (_lipStateText is not null)
        {
            var lip = _view.Controller.LipSync;
            _lipStateText.Text = $"状态：{lip.PlaybackState}  |  开合度：{lip.CurrentOpenness:0.00}";
            foreach (var (vowel, pair) in _vowelMeters)
            {
                var w = pose.GetResolvedExpressionWeight(vowel);
                pair.Bar.Value = w;
                pair.Value.Text = w.ToString("0.00", CultureInfo.InvariantCulture);
            }
        }

        if (_lookAtReadout is not null)
        {
            var la = _view.Runtime.LookAt;
            _lookAtReadout.Text =
                $"Target：Yaw {la.TargetYawDegrees:0.0}° / Pitch {la.TargetPitchDegrees:0.0}°\n" +
                $"Head/Neck：Yaw {la.CurrentYawDegrees:0.0}° / Pitch {la.CurrentPitchDegrees:0.0}°\n" +
                $"Eyes：Yaw {la.EyeYawDegrees:0.0}° / Pitch {la.EyePitchDegrees:0.0}°\n" +
                $"OverrideFactor：{pose.LookAtOverrideFactor:0.00}";
        }

        if (_physicsStateText is not null)
        {
            var rt = _view.Runtime;
            _physicsStateText.Text =
                $"活跃链：{rt.SpringBones.ChainCount}  |  Ext：({rt.ConstantExternalForce.X:0.0}, {rt.ConstantExternalForce.Y:0.0}, {rt.ConstantExternalForce.Z:0.0})";
        }

        if (_renderStatsText is not null)
        {
            var diag = _view.GetDiagnostics();
            var sim = diag.Simulation;
            _renderStatsText.Text =
                $"FixedSteps：{sim.FixedSteps}  |  Sim：{sim.SimulatedSeconds:0.0}s  |  Drop：{sim.DroppedSeconds:0.00}s";
            if (_renderDiagText is not null && !string.IsNullOrWhiteSpace(diag.MaterialDiagnostics))
                _renderDiagText.Text = diag.MaterialDiagnostics;
        }
    }

    private void EnsurePlayingForDebug()
    {
        if (_playing) return;
        _playing = true;
        SyncPlayback();
    }

    private StackPanel MakeValueSlider(string label, double min, double max, float initial, Action<float> onChanged)
    {
        var header = new Grid { ColumnDefinitions = new("*,Auto") };
        header.Children.Add(_style.Label(label, 12, _style.Ink));
        var val = _style.Label(initial.ToString("0.00", CultureInfo.InvariantCulture), 11, _style.Muted);
        Grid.SetColumn(val, 1);
        header.Children.Add(val);

        var slider = new Slider { Minimum = min, Maximum = max, Value = initial };
        slider.ValueChanged += (_, e) =>
        {
            if (_syncingInspector) return;
            var f = (float)e.NewValue;
            val.Text = f.ToString("0.00", CultureInfo.InvariantCulture);
            onChanged(f);
            _view.RequestRedraw();
        };
        return new StackPanel { Spacing = 0, Children = { header, slider } };
    }

    private TextBlock SectionTitle(string text) => new()
    {
        Text = text,
        Foreground = _style.Accent,
        FontSize = 12,
        FontWeight = FontWeight.SemiBold,
        Margin = new Thickness(0, 4, 0, 2),
        TextWrapping = TextWrapping.Wrap
    };

    private TextBlock WrapText(string text, double size, IBrush? brush = null, FontWeight? weight = null) => new()
    {
        Text = text,
        Foreground = brush ?? _style.Ink,
        FontSize = size,
        FontWeight = weight ?? FontWeight.Normal,
        TextWrapping = TextWrapping.Wrap
    };

    private Grid KeyValue(string key, string value)
    {
        var grid = new Grid { ColumnDefinitions = new("92,*") };
        grid.Children.Add(_style.Label(key, 12, _style.Muted));
        var val = WrapText(value, 12, _style.Ink);
        Grid.SetColumn(val, 1);
        grid.Children.Add(val);
        return grid;
    }

    private Button MakeButton(string text, Action click)
    {
        var btn = new Button
        {
            Content = text,
            FontSize = 12,
            Padding = new Thickness(10, 5),
            CornerRadius = new CornerRadius(8)
        };
        btn.Click += (_, _) => click();
        return btn;
    }

    internal static Bitmap? DecodeThumbnail(VrmDocument doc)
    {
        var idx = doc.Metadata.ThumbnailImageIndex;
        if (idx < 0 || doc.Textures.Count == 0) return null;

        VrmTextureImage? tex = doc.Metadata.SpecVersion == VrmSpecVersion.Vrm0
            ? ((uint)idx < (uint)doc.Textures.Count ? doc.Textures[idx] : null)
            : doc.Textures.FirstOrDefault(t => t.ImageIndex == idx);
        if (tex is null || tex.EncodedBytes.Length == 0) return null;
        try
        {
            using var ms = new MemoryStream(tex.EncodedBytes, writable: false);
            return new Bitmap(ms);
        }
        catch
        {
            return null;
        }
    }

    private void DisposeThumbnail()
    {
        _thumbnailBitmap?.Dispose();
        _thumbnailBitmap = null;
    }
}

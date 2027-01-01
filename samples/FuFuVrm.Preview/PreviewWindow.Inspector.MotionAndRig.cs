using System.Numerics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Media;
using FuFuVrm.Avalonia;
using FuFuVrm.Humanoid;
using FuFuVrm.Spec;
using static FuFuVrm.Preview.ShowcaseStyle;

namespace FuFuVrm.Preview;

internal sealed partial class PreviewWindow
{
    private void RebuildMotionTab()
    {
        _motionTab.Children.Clear();
        var rt = _view.Runtime;
        var doc = rt.Document;
        var mixer = _view.Controller.MotionMixer;

        _motionTab.Children.Add(SectionTitle("动作加载与姿态控制 (对齐 VRM10Viewer)"));
        var openMotionBtn = MakeButton("打开 VRMA / BVH…", () => PickFile(true));
        var pastePoseBtn = MakeButton("PastePose (剪贴板)", async () => await PastePoseFromClipboardAsync());
        var copyPoseBtn = MakeButton("CopyPose", async () => await CopyPoseToClipboardAsync());
        _motionTab.Children.Add(Row(6, openMotionBtn, pastePoseBtn, copyPoseBtn));

        _motionTab.Children.Add(Row(8,
            MakeCheck("强制 T-Pose", rt.ForceTPose, v =>
            {
                rt.ForceTPose = v;
                if (v)
                {
                    rt.Pose.ResetToRestPose();
                    rt.Pose.EvaluateWorldMatrices();
                    rt.Pose.ResolveMorphWeights();
                }
            }),
            MakeCheck("循环播放", mixer.BaseLooping, v =>
            {
                mixer.BaseLooping = v;
                rt.LoopActiveClip = v;
            })));

        _motionTab.Children.Add(SectionTitle("动作时间轴与播放速度"));
        _timelineLabel = WrapText("无时间轨", 11.5, _style.Muted);
        _timelineSlider = new Slider { Minimum = 0, Maximum = Math.Max(0.01, rt.ClipDurationSeconds), Value = 0 };
        _timelineSlider.ValueChanged += (_, e) =>
        {
            if (_syncingInspector) return;
            rt.SeekClip((float)e.NewValue);
            _view.RequestRedraw();
        };
        _motionTab.Children.Add(_timelineLabel);
        _motionTab.Children.Add(_timelineSlider);

        _motionTab.Children.Add(MakeValueSlider("播放倍率 Speed", 0.1, 2.5, mixer.BaseSpeed, sp =>
        {
            mixer.BaseSpeed = sp;
            rt.ClipPlaybackSpeed = sp;
        }));

        _motionTab.Children.Add(new Separator());
        _motionTab.Children.Add(SectionTitle($"人形骨骼映射与 ControlRig（{doc.HumanoidBones.Count} / 55）"));
        var reqMissing = VrmValidator.RequiredHumanoidBones.Where(b => !doc.HumanoidBones.ContainsKey(b)).ToArray();
        _motionTab.Children.Add(WrapText(
            reqMissing.Length == 0 ? "15 根必需人形骨骼全部映射正常。" : "缺失必需骨骼：" + string.Join(", ", reqMissing),
            11, reqMissing.Length == 0 ? _style.Accent : Brush.Parse("#EF4444")));

        var allBones = Enum.GetValues<HumanoidBone>();
        var boneBox = new ComboBox
        {
            ItemsSource = allBones.Select(b =>
            {
                var def = HumanoidBoneSpecification.GetDefine(b);
                var mark = doc.HumanoidBones.TryGetValue(b, out var idx)
                    ? $"[#{idx} {doc.Nodes[idx].Name}]"
                    : (def.IsRequired ? "[缺失-必需!]" : "[未映射]");
                return $"{b}  {mark}";
            }).ToArray(),
            SelectedIndex = (int)_selectedControlBone,
            MinWidth = 220,
            FontSize = 11.5
        };
        boneBox.SelectionChanged += (_, _) =>
        {
            if (_syncingInspector || boneBox.SelectedIndex < 0) return;
            _selectedControlBone = (HumanoidBone)boneBox.SelectedIndex;
            _view.DebugOverlay.SelectedBone = _selectedControlBone;
            _view.DebugOverlay.ShowSkeleton = true;
            RebuildMotionTab();
            _view.RequestRedraw();
        };
        _motionTab.Children.Add(boneBox);

        var curEuler = rt.ManualBoneEulerDegrees.GetValueOrDefault(_selectedControlBone);
        void SetBoneAxis(int axis, float deg)
        {
            var e = rt.ManualBoneEulerDegrees.GetValueOrDefault(_selectedControlBone);
            e = axis switch { 0 => e with { X = deg }, 1 => e with { Y = deg }, _ => e with { Z = deg } };
            if (e == Vector3.Zero) rt.ManualBoneEulerDegrees.Remove(_selectedControlBone);
            else rt.ManualBoneEulerDegrees[_selectedControlBone] = e;
            EnsurePlayingForDebug();
            _view.RequestRedraw();
        }
        _motionTab.Children.Add(MakeValueSlider($"{_selectedControlBone} Pitch (X°)", -90, 90, curEuler.X, v => SetBoneAxis(0, v)));
        _motionTab.Children.Add(MakeValueSlider($"{_selectedControlBone} Yaw (Y°)", -90, 90, curEuler.Y, v => SetBoneAxis(1, v)));
        _motionTab.Children.Add(MakeValueSlider($"{_selectedControlBone} Roll (Z°)", -90, 90, curEuler.Z, v => SetBoneAxis(2, v)));

        _motionTab.Children.Add(Row(6,
            MakeButton("复位此骨", () => { rt.ManualBoneEulerDegrees.Remove(_selectedControlBone); RebuildMotionTab(); _view.RequestRedraw(); }),
            MakeButton("复位全部骨骼", () => { rt.ManualBoneEulerDegrees.Clear(); RebuildMotionTab(); _view.RequestRedraw(); }),
            MakeButton("取消高亮", () => { _view.DebugOverlay.SelectedBone = null; _view.RequestRedraw(); })));
    }

    private async Task PastePoseFromClipboardAsync()
    {
        if (Clipboard is null) { Notify("系统剪贴板不可用。", true); return; }
        try
        {
            var text = await Clipboard.TryGetTextAsync();
            if (string.IsNullOrWhiteSpace(text)) { Notify("剪贴板为空，请先复制 VRM Pose JSON。", true); return; }
            var clip = VrmPoseSerializer.ParsePoseClip(text);
            _view.Runtime.ForceTPose = false;
            Play(_external = new Motion("剪贴板姿态 (Pose)", clip));
            Notify($"已应用姿态 JSON（{clip.Channels.Count} 条轨道）。", seconds: 2.2);
            if (_inspector.IsVisible) RebuildMotionTab();
        }
        catch (Exception ex)
        {
            Notify($"PastePose 解析失败：{ex.Message}", true);
        }
    }

    private async Task CopyPoseToClipboardAsync()
    {
        if (Clipboard is null) { Notify("系统剪贴板不可用。", true); return; }
        try
        {
            var json = VrmPoseSerializer.ExportPoseJson(_view.Runtime.Pose);
            await Clipboard.SetTextAsync(json);
            Notify("已复制当前姿态 JSON 到剪贴板（可用 PastePose 还原）。", seconds: 2.2);
        }
        catch (Exception ex)
        {
            Notify($"CopyPose 失败：{ex.Message}", true);
        }
    }

    private void RebuildLookAtAndFirstPersonTab()
    {
        _lookAtTab.Children.Clear();
        var doc = _view.Runtime.Document;
        var pose = _view.Runtime.Pose;

        _lookAtTab.Children.Add(SectionTitle("视线追踪 LookAt (含 TargetMover)"));
        var modeBox = new ComboBox
        {
            ItemsSource = new[] { "关闭 / 归正", "跟随鼠标", "手动角度", "TargetMover 自动巡游" },
            SelectedIndex = (int)_lookAtMode,
            MinWidth = 175,
            FontSize = 12
        };

        var yawRow = MakeValueSlider("目标 Yaw (°)", -90, 90, _manualLookYaw, val =>
        {
            _manualLookYaw = val;
            if (_lookAtMode == LookAtMode.Manual) ApplyManualLookAt();
        });
        var pitchRow = MakeValueSlider("目标 Pitch (°)", -60, 60, _manualLookPitch, val =>
        {
            _manualLookPitch = val;
            if (_lookAtMode == LookAtMode.Manual) ApplyManualLookAt();
        });

        modeBox.SelectionChanged += (_, _) =>
        {
            if (_syncingInspector) return;
            _lookAtMode = (LookAtMode)Math.Clamp(modeBox.SelectedIndex, 0, 3);
            _view.TrackPointerWithLookAt = _lookAtMode == LookAtMode.Pointer;
            _view.DebugOverlay.EnableTargetMover = _lookAtMode == LookAtMode.TargetMover;
            if (_lookAtMode == LookAtMode.TargetMover)
            {
                _view.DebugOverlay.ShowLookAt = true;
                EnsurePlayingForDebug();
            }
            yawRow.IsEnabled = pitchRow.IsEnabled = _lookAtMode == LookAtMode.Manual;
            if (_lookAtMode == LookAtMode.Off) _view.Controller.ClearLookAt();
            else if (_lookAtMode == LookAtMode.Manual) ApplyManualLookAt();
            _view.RequestRedraw();
        };

        yawRow.IsEnabled = pitchRow.IsEnabled = _lookAtMode == LookAtMode.Manual;

        var resetBtn = MakeButton("归正视线", () =>
        {
            _manualLookYaw = 0;
            _manualLookPitch = 0;
            _lookAtMode = LookAtMode.Off;
            _view.TrackPointerWithLookAt = false;
            _view.DebugOverlay.EnableTargetMover = false;
            _view.Controller.ClearLookAt();
            RebuildLookAtAndFirstPersonTab();
            _view.RequestRedraw();
        });

        _lookAtTab.Children.Add(Row(8, _style.Label("目标模式", 12, _style.Muted), modeBox));
        _lookAtTab.Children.Add(yawRow);
        _lookAtTab.Children.Add(pitchRow);
        _lookAtTab.Children.Add(resetBtn);
        _lookAtTab.Children.Add(KeyValue("类型", doc.LookAt.ExpressionMode ? "Expression（表情驱动）" : "Bone（眼球骨驱动）"));
        var off = doc.LookAt.OffsetFromHeadBone;
        _lookAtTab.Children.Add(KeyValue("头骨偏移", $"({off.X:F3}, {off.Y:F3}, {off.Z:F3}) m"));
        _lookAtTab.Children.Add(KeyValue("范围上限",
            $"In/Out ±{doc.LookAt.HorizontalInnerMaxDegrees:F0}°/{doc.LookAt.HorizontalOuterMaxDegrees:F0}° · Up/Dn {doc.LookAt.VerticalUpMaxDegrees:F0}°/{doc.LookAt.VerticalDownMaxDegrees:F0}°"));
        _lookAtReadout = WrapText("", 11.5, _style.Muted);
        _lookAtTab.Children.Add(_lookAtReadout);

        _lookAtTab.Children.Add(new Separator());
        _lookAtTab.Children.Add(SectionTitle("第一人称视图 FirstPerson (对齐 VRM10FirstPersonSample)"));
        var fpBox = new ComboBox
        {
            ItemsSource = new[] { "第三人称 ThirdPerson（默认）", "第一人称 POV (隐藏 ThirdPersonOnly)", "双视角全显 Both" },
            SelectedIndex = (int)_view.DebugOverlay.FirstPersonMode,
            MinWidth = 220,
            FontSize = 11.5
        };
        fpBox.SelectionChanged += (_, _) =>
        {
            if (_syncingInspector || fpBox.SelectedIndex < 0) return;
            _view.DebugOverlay.FirstPersonMode = (FirstPersonViewMode)fpBox.SelectedIndex;
            _view.RequestRedraw();
        };
        _lookAtTab.Children.Add(fpBox);

        var meshNodes = doc.Nodes.Where(n => n.MeshIndex >= 0).ToList();
        var flagOptions = Enum.GetValues<VrmFirstPersonFlag>();
        _lookAtTab.Children.Add(WrapText($"网格节点可见性标记（共 {meshNodes.Count} 个网格节点）", 11, _style.Muted));
        foreach (var node in meshNodes.Take(24))
        {
            var nodeIdx = node.Index;
            var curFlag = pose.GetEffectiveFirstPersonFlag(nodeIdx, VrmFirstPersonFlag.Auto);
            var flagBox = new ComboBox
            {
                ItemsSource = flagOptions.Select(f => f.ToString()).ToArray(),
                SelectedIndex = (int)curFlag,
                FontSize = 10.5,
                MinWidth = 122,
                Padding = new Thickness(5, 2)
            };
            flagBox.SelectionChanged += (_, _) =>
            {
                if (_syncingInspector || flagBox.SelectedIndex < 0) return;
                pose.SetFirstPersonFlagOverride(nodeIdx, (VrmFirstPersonFlag)flagBox.SelectedIndex);
                _view.RequestRedraw();
            };
            var row = new Grid { ColumnDefinitions = new("*,Auto") };
            var label = string.IsNullOrWhiteSpace(node.Name) ? $"Node #{nodeIdx}" : $"{node.Name} (#{nodeIdx})";
            row.Children.Add(WrapText(label, 11, _style.Ink));
            Grid.SetColumn(flagBox, 1);
            row.Children.Add(flagBox);
            _lookAtTab.Children.Add(row);
        }
        if (meshNodes.Count > 0)
        {
            _lookAtTab.Children.Add(MakeButton("恢复默认 FirstPerson 标记", () =>
            {
                pose.ClearFirstPersonFlagOverrides();
                RebuildLookAtAndFirstPersonTab();
                _view.RequestRedraw();
            }));
        }
    }

    private void ApplyManualLookAt()
    {
        var spec = _view.Runtime.Document.LookAt;
        var nx = spec.HeadMaxYawDegrees > 1e-3f ? _manualLookYaw / spec.HeadMaxYawDegrees : 0f;
        var ny = spec.HeadMaxPitchDegrees > 1e-3f ? _manualLookPitch / spec.HeadMaxPitchDegrees : 0f;
        _view.Controller.LookAtNormalized(nx, ny);
    }
}

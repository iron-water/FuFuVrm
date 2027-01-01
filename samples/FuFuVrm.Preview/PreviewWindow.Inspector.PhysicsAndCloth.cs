using System.Numerics;
using Avalonia.Controls;
using static FuFuVrm.Preview.ShowcaseStyle;

namespace FuFuVrm.Preview;

internal sealed partial class PreviewWindow
{
    private void RebuildPhysicsAndClothTab()
    {
        _physicsTab.Children.Clear();
        var rt = _view.Runtime;
        var doc = rt.Document;
        var ov = _view.DebugOverlay;

        _physicsTab.Children.Add(SectionTitle("3D 调试图层与画中画 (Gizmos & FaceCamera)"));
        _physicsTab.Children.Add(Row(8,
            MakeCheck("骨骼线框", ov.ShowSkeleton, v => ov.ShowSkeleton = v),
            MakeCheck("BoxMan 假人", ov.ShowBoxMan, v => ov.ShowBoxMan = v),
            MakeCheck("面部画中画", ov.ShowFaceCameraPiP, v => ov.ShowFaceCameraPiP = v)));
        _physicsTab.Children.Add(Row(8,
            MakeCheck("SpringBone 链", ov.ShowSpringBones, v => ov.ShowSpringBones = v),
            MakeCheck("碰撞体线框", ov.ShowColliders, v => ov.ShowColliders = v),
            MakeCheck("LookAt 射线", ov.ShowLookAt, v => ov.ShowLookAt = v)));

        _physicsTab.Children.Add(new Separator());
        _physicsTab.Children.Add(SectionTitle("SpringBone 物理控制"));
        _physicsTab.Children.Add(Row(8,
            MakeCheck("启用物理", rt.EnableSpringBones, v => rt.EnableSpringBones = v),
            MakeCheck("停止写回", rt.SpringBones.StopWriteback, v => rt.SpringBones.StopWriteback = v)));
        _physicsTab.Children.Add(Row(8,
            MakeCheck("缩放跟随", rt.SpringBones.SupportsScalingAtRuntime, v => rt.SpringBones.SupportsScalingAtRuntime = v),
            MakeCheck("微呼吸", rt.EnableSubtleBreathing, v => rt.EnableSubtleBreathing = v)));

        _physicsTab.Children.Add(MakeValueSlider("External X", -15, 15, rt.ConstantExternalForce.X,
            x => rt.ConstantExternalForce = rt.ConstantExternalForce with { X = x }));
        _physicsTab.Children.Add(MakeValueSlider("External Y", -15, 15, rt.ConstantExternalForce.Y,
            y => rt.ConstantExternalForce = rt.ConstantExternalForce with { Y = y }));
        _physicsTab.Children.Add(MakeValueSlider("External Z", -15, 15, rt.ConstantExternalForce.Z,
            z => rt.ConstantExternalForce = rt.ConstantExternalForce with { Z = z }));

        _physicsTab.Children.Add(MakeValueSlider("Ambient Wind X", -10, 10, rt.AmbientWind.X,
            x => rt.AmbientWind = rt.AmbientWind with { X = x }));
        _physicsTab.Children.Add(MakeValueSlider("Ambient Wind Y", -10, 10, rt.AmbientWind.Y,
            y => rt.AmbientWind = rt.AmbientWind with { Y = y }));
        _physicsTab.Children.Add(MakeValueSlider("Ambient Wind Z", -10, 10, rt.AmbientWind.Z,
            z => rt.AmbientWind = rt.AmbientWind with { Z = z }));

        _physicsTab.Children.Add(Row(5,
            MakeButton("外力归零", () => { rt.ConstantExternalForce = Vector3.Zero; rt.AmbientWind = Vector3.Zero; RebuildPhysicsAndClothTab(); }),
            MakeButton("风冲击", () => { EnsurePlayingForDebug(); _view.Controller.ApplyPhysicsImpulse(new Vector3(6f, 0.8f, -1.5f)); }),
            MakeButton("Reset", () => { rt.SpringBones.Reset(rt.Pose); _view.RequestRedraw(); }),
            MakeButton("Reconstruct", () => { rt.SpringBones.Reconstruct(rt.Pose); Notify("已重建 SpringBone 缓冲。", seconds: 1.8); _view.RequestRedraw(); })));

        _physicsStateText = WrapText("", 11.5, _style.Muted);
        _physicsTab.Children.Add(_physicsStateText);

        _physicsTab.Children.Add(new Separator());
        _physicsTab.Children.Add(SectionTitle($"逐链调参（共 {doc.SpringBoneChains.Count} 条链）"));
        if (doc.SpringBoneChains.Count == 0)
        {
            _physicsTab.Children.Add(WrapText("当前模型无 SpringBone 链。", 11, _style.Muted));
        }
        else
        {
            var chainItems = new List<string> { "（不选中特定链）" };
            for (var i = 0; i < doc.SpringBoneChains.Count; i++)
            {
                var c = doc.SpringBoneChains[i];
                var nm = string.IsNullOrWhiteSpace(c.Name) ? $"chain_{i}" : c.Name;
                var lim = c.Joints.Count(j => j.AngleLimit.Kind != FuFuVrm.SpringBone.AngleLimitKind.None);
                chainItems.Add($"#{i} {nm} ({c.JointNodeIndices.Length}骨, col={c.ColliderIndices.Length}{(lim > 0 ? $", lim={lim}" : "")})");
            }
            var chainBox = new ComboBox
            {
                ItemsSource = chainItems,
                SelectedIndex = _selectedSpringChainIndex + 1,
                MinWidth = 240,
                FontSize = 11.5
            };
            chainBox.SelectionChanged += (_, _) =>
            {
                if (_syncingInspector) return;
                _selectedSpringChainIndex = chainBox.SelectedIndex - 1;
                ov.SelectedSpringChainIndex = _selectedSpringChainIndex;
                if (_selectedSpringChainIndex >= 0) ov.ShowSpringBones = true;
                RebuildPhysicsAndClothTab();
                _view.RequestRedraw();
            };
            _physicsTab.Children.Add(chainBox);

            if ((uint)_selectedSpringChainIndex < (uint)doc.SpringBoneChains.Count)
            {
                var idx = _selectedSpringChainIndex;
                var spec = doc.SpringBoneChains[idx];
                var cur = rt.SpringBones.GetChainOverride(idx) ?? SpringChainOverride.FromChain(spec);
                void UpdateChain(Func<SpringChainOverride, SpringChainOverride> mut)
                {
                    var latest = rt.SpringBones.GetChainOverride(idx) ?? SpringChainOverride.FromChain(spec);
                    rt.SpringBones.SetChainOverride(idx, mut(latest));
                    EnsurePlayingForDebug();
                }

                _physicsTab.Children.Add(MakeCheck("启用此链", cur.Enabled, v => UpdateChain(o => o with { Enabled = v })));
                _physicsTab.Children.Add(MakeValueSlider("Stiffness 刚度", 0, 4, cur.Stiffness, v => UpdateChain(o => o with { Stiffness = v })));
                _physicsTab.Children.Add(MakeValueSlider("GravityPower 重力", 0, 3, cur.GravityPower, v => UpdateChain(o => o with { GravityPower = v })));
                _physicsTab.Children.Add(MakeValueSlider("DragForce 阻力", 0, 1, cur.DragForce, v => UpdateChain(o => o with { DragForce = v })));
                _physicsTab.Children.Add(MakeValueSlider("HitRadius 碰撞半径", 0, 0.25, cur.HitRadius, v => UpdateChain(o => o with { HitRadius = v })));
                _physicsTab.Children.Add(Row(6,
                    MakeButton("恢复此链", () => { rt.SpringBones.SetChainOverride(idx, null); RebuildPhysicsAndClothTab(); }),
                    MakeButton("恢复全部链", () => { rt.SpringBones.ClearChainOverrides(); RebuildPhysicsAndClothTab(); })));
            }
        }

        var colCounts = doc.Colliders
            .GroupBy(c => c.Shape)
            .OrderBy(g => g.Key.ToString(), StringComparer.Ordinal)
            .Select(g => $"{g.Key}={g.Count()}")
            .ToArray();
        _physicsTab.Children.Add(KeyValue($"碰撞体 ({doc.Colliders.Count})", colCounts.Length == 0 ? "无" : string.Join(" · ", colCounts)));
        if (doc.NodeConstraints.Count > 0)
        {
            var byKind = doc.NodeConstraints.GroupBy(c => c.Kind).Select(g => $"{g.Key}={g.Count()}");
            _physicsTab.Children.Add(KeyValue($"节点约束 ({doc.NodeConstraints.Count})", string.Join(" · ", byKind)));
        }

        _physicsTab.Children.Add(new Separator());
        _physicsTab.Children.Add(SectionTitle("布料网格模拟 ClothWarp (实验性预览)"));
        _physicsTab.Children.Add(Row(8,
            MakeCheck("启用布料模拟", rt.Cloth.Enabled, v =>
            {
                rt.Cloth.Enabled = v;
                ov.ShowCloth = v;
                if (v) { rt.Cloth.Reset(rt.Pose); EnsurePlayingForDebug(); }
            }),
            MakeCheck("挂接到 Hips", rt.Cloth.AttachToHips, v =>
            {
                rt.Cloth.AttachToHips = v;
                if (rt.Cloth.Enabled) rt.Cloth.Reset(rt.Pose);
            })));
        _physicsTab.Children.Add(MakeValueSlider("布料重力", 0, 12, rt.Cloth.Gravity, v => rt.Cloth.Gravity = v));
        _physicsTab.Children.Add(MakeValueSlider("布料阻力", 0, 0.4, rt.Cloth.Drag, v => rt.Cloth.Drag = v));
        _physicsTab.Children.Add(MakeButton("重置布料网格", () => { rt.Cloth.Reset(rt.Pose); _view.RequestRedraw(); }));
    }
}

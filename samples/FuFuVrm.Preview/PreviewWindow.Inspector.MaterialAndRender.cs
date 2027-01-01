using System.Numerics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using FuFuVrm.MToon;
using static FuFuVrm.Preview.ShowcaseStyle;

namespace FuFuVrm.Preview;

internal sealed partial class PreviewWindow
{
    private void RebuildMaterialTab()
    {
        _materialTab.Children.Clear();
        DisposeMaterialBitmaps();
        var doc = _view.Runtime.Document;
        var pose = _view.Runtime.Pose;

        _materialTab.Children.Add(Row(6,
            MakeButton("打开 MToon10Showcase (14项对照墙)", () => new MToonShowcaseWindow().Show(this)),
            MakeButton("重置全部材质", () => { pose.ClearMaterialOverrides(); RebuildMaterialTab(); _view.RequestRedraw(); })));

        if (doc.Materials.Count == 0)
        {
            _materialTab.Children.Add(WrapText("当前模型无材质。", 11.5, _style.Muted));
            return;
        }

        _selectedMaterialIndex = Math.Clamp(_selectedMaterialIndex, 0, doc.Materials.Count - 1);
        var matBox = new ComboBox
        {
            ItemsSource = doc.Materials.Select((m, i) => $"#{i} {m.Name} ({(m.IsMToon ? "MToon" : (m.IsUnlit ? "Unlit" : "PBR"))}/{m.AlphaMode})").ToArray(),
            SelectedIndex = _selectedMaterialIndex,
            MinWidth = 260,
            FontSize = 11.5
        };
        matBox.SelectionChanged += (_, _) =>
        {
            if (_syncingInspector || matBox.SelectedIndex < 0) return;
            _selectedMaterialIndex = matBox.SelectedIndex;
            RebuildMaterialTab();
        };
        _materialTab.Children.Add(matBox);

        var matIdx = _selectedMaterialIndex;
        var m = pose.GetEffectiveMaterial(matIdx);

        // Texture slot thumbnails (Base, Shade, Normal, Emissive, Matcap)
        var texRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        void AddTexThumb(string slot, int texIdx)
        {
            if ((uint)texIdx >= (uint)doc.Textures.Count) return;
            var bmp = DecodeTextureBitmap(doc.Textures[texIdx]);
            if (bmp is null) return;
            _materialPreviewBitmaps.Add(bmp);
            texRow.Children.Add(new StackPanel
            {
                Spacing = 2,
                Children =
                {
                    new Border
                    {
                        CornerRadius = new CornerRadius(6),
                        ClipToBounds = true,
                        BorderThickness = new Thickness(1),
                        BorderBrush = _style.Selection,
                        Child = new Image { Source = bmp, Width = 48, Height = 48, Stretch = Stretch.UniformToFill }
                    },
                    _style.Label(slot, 10, _style.Muted)
                }
            });
        }
        AddTexThumb("Base", m.BaseColorTextureIndex);
        AddTexThumb("Shade", m.ShadeTextureIndex);
        AddTexThumb("Normal", m.NormalTextureIndex);
        AddTexThumb("Emiss", m.EmissiveTextureIndex);
        AddTexThumb("Matcap", m.MatcapTextureIndex);
        if (texRow.Children.Count > 0)
            _materialTab.Children.Add(new ScrollViewer { Content = texRow, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto });

        void Mutate(Func<VrmMaterial, VrmMaterial> updater)
        {
            var cur = pose.GetEffectiveMaterial(matIdx);
            pose.SetMaterialOverride(matIdx, updater(cur));
            _view.RequestRedraw();
        }

        static VrmMaterial CloneWith(
            VrmMaterial src,
            Vector4? baseColor = null, Vector3? shadeColor = null, Vector3? emissive = null, float? emissiveStrength = null,
            Vector3? matcap = null, Vector3? rimColor = null, float? rimPower = null, float? rimLift = null, float? rimMix = null,
            float? shift = null, float? toony = null, float? gi = null,
            MToonOutlineWidthMode? outMode = null, float? outWidth = null, Vector3? outColor = null, float? outMix = null,
            VrmAlphaMode? alphaMode = null, float? alphaCutoff = null, bool? doubleSided = null, bool? zWrite = null,
            float? uvX = null, float? uvY = null) => new()
        {
            Name = src.Name,
            BaseColorFactor = baseColor ?? src.BaseColorFactor,
            ShadeColorFactor = shadeColor ?? src.ShadeColorFactor,
            EmissiveFactor = emissive ?? src.EmissiveFactor,
            EmissiveStrength = emissiveStrength ?? src.EmissiveStrength,
            MatcapFactor = matcap ?? src.MatcapFactor,
            RimColorFactor = rimColor ?? src.RimColorFactor,
            RimPower = rimPower ?? src.RimPower,
            ParametricRimLiftFactor = rimLift ?? src.ParametricRimLiftFactor,
            RimLightingMixFactor = rimMix ?? src.RimLightingMixFactor,
            ShadingShiftFactor = shift ?? src.ShadingShiftFactor,
            ShadingShiftTextureScale = src.ShadingShiftTextureScale,
            ShadingToonyFactor = toony ?? src.ShadingToonyFactor,
            GiEqualizationFactor = gi ?? src.GiEqualizationFactor,
            OutlineWidthMode = outMode ?? src.OutlineWidthMode,
            OutlineWidth = outWidth ?? src.OutlineWidth,
            OutlineColor = outColor ?? src.OutlineColor,
            OutlineLightingMixFactor = outMix ?? src.OutlineLightingMixFactor,
            BaseColorTextureIndex = src.BaseColorTextureIndex,
            ShadeTextureIndex = src.ShadeTextureIndex,
            NormalTextureIndex = src.NormalTextureIndex,
            NormalScale = src.NormalScale,
            EmissiveTextureIndex = src.EmissiveTextureIndex,
            MatcapTextureIndex = src.MatcapTextureIndex,
            RimMultiplyTextureIndex = src.RimMultiplyTextureIndex,
            ShadingShiftTextureIndex = src.ShadingShiftTextureIndex,
            OutlineWidthMultiplyTextureIndex = src.OutlineWidthMultiplyTextureIndex,
            UvAnimationMaskTextureIndex = src.UvAnimationMaskTextureIndex,
            UvAnimationScrollXSpeed = uvX ?? src.UvAnimationScrollXSpeed,
            UvAnimationScrollYSpeed = uvY ?? src.UvAnimationScrollYSpeed,
            UvAnimationRotationSpeed = src.UvAnimationRotationSpeed,
            BaseTextureTransform = src.BaseTextureTransform,
            ShadeTextureTransform = src.ShadeTextureTransform,
            AlphaMode = alphaMode ?? src.AlphaMode,
            AlphaCutoff = alphaCutoff ?? src.AlphaCutoff,
            TransparentWithZWrite = zWrite ?? src.TransparentWithZWrite,
            RenderQueue = src.RenderQueue,
            DoubleSided = doubleSided ?? src.DoubleSided,
            CullMode = (doubleSided ?? src.DoubleSided) ? 0 : 2,
            IsUnlit = src.IsUnlit,
            IsMToon = src.IsMToon,
            ReceiveShadowRate = src.ReceiveShadowRate,
            ShadingGradeRate = src.ShadingGradeRate,
            LightColorAttenuation = src.LightColorAttenuation,
            IndirectLightIntensity = src.IndirectLightIntensity
        };

        _materialTab.Children.Add(SectionTitle("渲染模式 (Alpha / Cull)"));
        var alphaBox = new ComboBox { ItemsSource = Enum.GetNames<VrmAlphaMode>(), SelectedIndex = (int)m.AlphaMode, MinWidth = 105, FontSize = 11.5 };
        alphaBox.SelectionChanged += (_, _) => { if (!_syncingInspector && alphaBox.SelectedIndex >= 0) Mutate(x => CloneWith(x, alphaMode: (VrmAlphaMode)alphaBox.SelectedIndex)); };
        var outModeBox = new ComboBox { ItemsSource = Enum.GetNames<MToonOutlineWidthMode>(), SelectedIndex = (int)m.OutlineWidthMode, MinWidth = 135, FontSize = 11.5 };
        outModeBox.SelectionChanged += (_, _) => { if (!_syncingInspector && outModeBox.SelectedIndex >= 0) Mutate(x => CloneWith(x, outMode: (MToonOutlineWidthMode)outModeBox.SelectedIndex)); };
        _materialTab.Children.Add(Row(6, alphaBox, outModeBox));
        _materialTab.Children.Add(Row(8,
            MakeCheck("双面 DoubleSided", m.DoubleSided, v => Mutate(x => CloneWith(x, doubleSided: v))),
            MakeCheck("TransparentZWrite", m.TransparentWithZWrite, v => Mutate(x => CloneWith(x, zWrite: v)))));
        _materialTab.Children.Add(MakeValueSlider("Alpha Cutoff", 0, 1, m.AlphaCutoff, v => Mutate(x => CloneWith(x, alphaCutoff: v))));

        _materialTab.Children.Add(SectionTitle("MToon 明暗与阴影"));
        _materialTab.Children.Add(MakeValueSlider("BaseColor Alpha", 0, 1, m.BaseColorFactor.W, v => Mutate(x => CloneWith(x, baseColor: x.BaseColorFactor with { W = v }))));
        _materialTab.Children.Add(MakeValueSlider("ShadingToony", 0, 1, m.ShadingToonyFactor, v => Mutate(x => CloneWith(x, toony: v))));
        _materialTab.Children.Add(MakeValueSlider("ShadingShift", -1, 1, m.ShadingShiftFactor, v => Mutate(x => CloneWith(x, shift: v))));
        _materialTab.Children.Add(MakeValueSlider("GIEqualization", 0, 1, m.GiEqualizationFactor, v => Mutate(x => CloneWith(x, gi: v))));
        _materialTab.Children.Add(MakeValueSlider("Shade Tint R", 0, 1, m.ShadeColorFactor.X, v => Mutate(x => CloneWith(x, shadeColor: x.ShadeColorFactor with { X = v }))));
        _materialTab.Children.Add(MakeValueSlider("Shade Tint G", 0, 1, m.ShadeColorFactor.Y, v => Mutate(x => CloneWith(x, shadeColor: x.ShadeColorFactor with { Y = v }))));
        _materialTab.Children.Add(MakeValueSlider("Shade Tint B", 0, 1, m.ShadeColorFactor.Z, v => Mutate(x => CloneWith(x, shadeColor: x.ShadeColorFactor with { Z = v }))));

        _materialTab.Children.Add(SectionTitle("轮廓光、自发光、描边与 UV 动画"));
        _materialTab.Children.Add(MakeValueSlider("Rim Power", 0.5, 16, m.RimPower, v => Mutate(x => CloneWith(x, rimPower: v))));
        _materialTab.Children.Add(MakeValueSlider("Rim Lift", 0, 1, m.ParametricRimLiftFactor, v => Mutate(x => CloneWith(x, rimLift: v))));
        _materialTab.Children.Add(MakeValueSlider("Rim LightingMix", 0, 1, m.RimLightingMixFactor, v => Mutate(x => CloneWith(x, rimMix: v))));
        _materialTab.Children.Add(MakeValueSlider("EmissiveStrength", 0, 3, m.EmissiveStrength, v => Mutate(x => CloneWith(x, emissiveStrength: v))));
        _materialTab.Children.Add(MakeValueSlider("OutlineWidth", 0, 0.05, m.OutlineWidth, v => Mutate(x => CloneWith(x, outWidth: v))));
        _materialTab.Children.Add(MakeValueSlider("OutlineLightMix", 0, 1, m.OutlineLightingMixFactor, v => Mutate(x => CloneWith(x, outMix: v))));
        _materialTab.Children.Add(MakeValueSlider("UV Scroll X", -2, 2, m.UvAnimationScrollXSpeed, v => Mutate(x => CloneWith(x, uvX: v))));
        _materialTab.Children.Add(MakeValueSlider("UV Scroll Y", -2, 2, m.UvAnimationScrollYSpeed, v => Mutate(x => CloneWith(x, uvY: v))));

        _materialTab.Children.Add(MakeButton("恢复此材质默认", () => { pose.SetMaterialOverride(matIdx, null); RebuildMaterialTab(); _view.RequestRedraw(); }));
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
            MinWidth = 170,
            FontSize = 12
        };
        styleBox.SelectionChanged += (_, _) =>
        {
            if (_syncingInspector || styleBox.SelectedIndex < 0) return;
            SetRenderStyle(styleBox.SelectedIndex);
            RebuildRenderTab();
        };
        _renderTab.Children.Add(styleBox);

        _renderTab.Children.Add(Row(8,
            MakeCheck("忠实 MToon 1.0", s.UseFaithfulMToon, v => s.UseFaithfulMToon = v),
            MakeCheck("sRGB 色彩", s.EnableSrgb, v => s.EnableSrgb = v)));
        _renderTab.Children.Add(Row(8,
            MakeCheck("描边 Outline", s.OutlineEnabled, v => s.OutlineEnabled = v),
            MakeCheck("地面阴影", s.GroundShadowEnabled, v => s.GroundShadowEnabled = v)));
        _renderTab.Children.Add(Row(8,
            MakeCheck("AlphaToCoverage", s.AlphaToCoverage, v => s.AlphaToCoverage = v),
            MakeCheck("2D Skia 回退", _view.Force2DFallback, v => _view.Force2DFallback = v)));

        var fpsOptions = new[] { 24, 30, 60, 120 };
        var fpsBox = new ComboBox
        {
            ItemsSource = fpsOptions.Select(f => $"{f} FPS").ToArray(),
            SelectedIndex = Math.Max(0, Array.IndexOf(fpsOptions, _view.TargetFps)),
            MinWidth = 100,
            FontSize = 12
        };
        fpsBox.SelectionChanged += (_, _) => { if (!_syncingInspector && fpsBox.SelectedIndex >= 0) _view.TargetFps = fpsOptions[fpsBox.SelectedIndex]; };
        _renderTab.Children.Add(Row(8, _style.Label("帧率上限", 12, _style.Muted), fpsBox));

        _renderTab.Children.Add(new Separator());
        _renderTab.Children.Add(SectionTitle("相机 FOV、主光与舞台背景"));
        _renderTab.Children.Add(MakeValueSlider("相机 FOV (°)", 15, 75, _view.Camera.FieldOfViewDegrees, fov => _view.Camera.FieldOfViewDegrees = fov));
        _renderTab.Children.Add(MakeValueSlider("主光方位 Azimuth (°)", -180, 180, _lightAzimuthDegrees, az => { _lightAzimuthDegrees = az; ApplyLightControls(); }));
        _renderTab.Children.Add(MakeValueSlider("主光仰角 Elevation (°)", -45, 85, _lightElevationDegrees, el => { _lightElevationDegrees = el; ApplyLightControls(); }));
        _renderTab.Children.Add(MakeValueSlider("主光强度", 0, 2, _lightIntensity, v => { _lightIntensity = v; ApplyLightControls(); }));
        _renderTab.Children.Add(MakeValueSlider("环境光强度", 0, 1, _ambientIntensity, v => { _ambientIntensity = v; ApplyLightControls(); }));

        var bgBox = new ComboBox
        {
            ItemsSource = new[] { "工作室渐变（默认）", "纯深色 #0F141F", "绿幕抠像 #00B140", "中性灰 #2E323C", "纯白 #F5F6F8" },
            SelectedIndex = _stageBackdropMode,
            MinWidth = 190,
            FontSize = 12
        };
        bgBox.SelectionChanged += (_, _) => { if (!_syncingInspector && bgBox.SelectedIndex >= 0) ApplyStageBackdropMode(bgBox.SelectedIndex); };
        _renderTab.Children.Add(Row(8, _style.Label("舞台背景", 12, _style.Muted), bgBox));

        _renderTab.Children.Add(new Separator());
        _renderTab.Children.Add(SectionTitle("后端、材质与加载器诊断"));
        _renderTab.Children.Add(KeyValue("后端 / API", $"{diag.BackendKind}  {diag.GlApiVersion}".Trim()));
        if (!string.IsNullOrWhiteSpace(diag.GlRenderer))
            _renderTab.Children.Add(KeyValue("GPU", diag.GlRenderer));
        _renderStatsText = WrapText("", 11, _style.Muted);
        _renderTab.Children.Add(_renderStatsText);
        _renderDiagText = WrapText(string.IsNullOrWhiteSpace(diag.MaterialDiagnostics) ? "等待首帧材质探测…" : diag.MaterialDiagnostics, 11, _style.Muted);
        _renderTab.Children.Add(_renderDiagText);

        var docDiags = _view.Runtime.Document.Diagnostics;
        if (docDiags.Count > 0)
        {
            _renderTab.Children.Add(SectionTitle($"加载器诊断（{docDiags.Count}）"));
            foreach (var d in docDiags.Take(24))
                _renderTab.Children.Add(WrapText($"[{d.Level}] {d.Code}: {d.Message}", 10.5, _style.Muted));
        }
    }
}

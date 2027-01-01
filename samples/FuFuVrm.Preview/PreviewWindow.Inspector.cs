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
    private enum LookAtMode { Off, Pointer, Manual, TargetMover }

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
        Width = 408,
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
    private readonly StackPanel _metaTab = new() { Spacing = 6 };
    private readonly StackPanel _expressionTab = new() { Spacing = 6 };
    private readonly StackPanel _motionTab = new() { Spacing = 7 };
    private readonly StackPanel _lookAtTab = new() { Spacing = 7 };
    private readonly StackPanel _physicsTab = new() { Spacing = 7 };
    private readonly StackPanel _materialTab = new() { Spacing = 7 };
    private readonly StackPanel _renderTab = new() { Spacing = 7 };
    private readonly StackPanel _toolsTab = new() { Spacing = 7 };

    private readonly List<(string Name, Slider Slider, TextBlock Readout)> _exprSliders = [];
    private readonly Dictionary<string, (ProgressBar Bar, TextBlock Value)> _vowelMeters = new(StringComparer.OrdinalIgnoreCase);
    private TextBlock? _lipStateText;
    private TextBlock? _lookAtReadout;
    private TextBlock? _physicsStateText;
    private TextBlock? _renderStatsText;
    private TextBlock? _renderDiagText;
    private Slider? _timelineSlider;
    private TextBlock? _timelineLabel;
    private LookAtMode _lookAtMode = LookAtMode.Off;
    private float _manualLookYaw;
    private float _manualLookPitch;
    private float _lightAzimuthDegrees = 28f;
    private float _lightElevationDegrees = 38f;
    private float _lightIntensity = 1.0f;
    private float _ambientIntensity = 0.28f;
    private int _selectedMaterialIndex;
    private int _selectedSpringChainIndex = -1;
    private HumanoidBone _selectedControlBone = HumanoidBone.Head;
    private bool _syncingInspector;
    private Bitmap? _thumbnailBitmap;
    private readonly List<Bitmap> _materialPreviewBitmaps = [];

    private void InitializeInspector()
    {
        var title = _style.Label("模型调试台", 15, _style.Ink, FontWeight.SemiBold);
        var subtitle = _style.Label("UniVRM 全功能对齐  ·  F2 / Tab 隐藏全部", 11, _style.Muted);
        var titleStack = new StackPanel { Spacing = 1, Children = { title, subtitle } };
        var close = _style.ActionButton(Icon(ClosePanel, _style.Muted, 16), "收起调试台  ·  F2", ToggleInspector);
        Grid.SetColumn(close, 1);
        var header = new Grid
        {
            ColumnDefinitions = new("*,Auto"),
            Margin = new Thickness(2, 0, 0, 4),
            Children = { titleStack, close }
        };

        _inspectorTabs.Items.Add(MakeTab("信息", _metaTab));
        _inspectorTabs.Items.Add(MakeTab("表情", _expressionTab));
        _inspectorTabs.Items.Add(MakeTab("动作", _motionTab));
        _inspectorTabs.Items.Add(MakeTab("视角", _lookAtTab));
        _inspectorTabs.Items.Add(MakeTab("物理", _physicsTab));
        _inspectorTabs.Items.Add(MakeTab("材质", _materialTab));
        _inspectorTabs.Items.Add(MakeTab("渲染", _renderTab));
        _inspectorTabs.Items.Add(MakeTab("工具", _toolsTab));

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
        FontSize = 11.5,
        Padding = new Thickness(5, 4),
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
            DisposeInspectorBitmaps();
            _selectedMaterialIndex = Math.Clamp(_selectedMaterialIndex, 0, Math.Max(0, _view.Runtime.Document.Materials.Count - 1));
            _selectedSpringChainIndex = Math.Clamp(_selectedSpringChainIndex, -1, _view.Runtime.Document.SpringBoneChains.Count - 1);
            RebuildMetaTab();
            RebuildExpressionTab();
            RebuildMotionTab();
            RebuildLookAtAndFirstPersonTab();
            RebuildPhysicsAndClothTab();
            RebuildMaterialTab();
            RebuildRenderTab();
            RebuildToolsTab();
        }
        finally
        {
            _syncingInspector = false;
        }
    }

    private void UpdateInspectorReadout()
    {
        if (!_inspector.IsVisible) return;
        var rt = _view.Runtime;
        var pose = rt.Pose;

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

        if (_timelineSlider is not null && _timelineLabel is not null)
        {
            var dur = rt.ClipDurationSeconds;
            var cur = dur > 1e-4f ? rt.ClipTimeSeconds % MathF.Max(dur, 1e-4f) : 0f;
            if (rt.ClipTimeSeconds >= dur && dur > 0f && !_view.Controller.MotionMixer.BaseLooping) cur = dur;
            _syncingInspector = true;
            try
            {
                _timelineSlider.Maximum = Math.Max(0.01, dur);
                _timelineSlider.Value = Math.Clamp(cur, 0, Math.Max(0.01, dur));
                _timelineSlider.IsEnabled = dur > 1e-4f;
                _timelineLabel.Text = dur > 1e-4f
                    ? $"{cur:0.00}s / {dur:0.00}s  ·  {(rt.ForceTPose ? "T-Pose" : _current.Label)}"
                    : $"无时间轨  ·  {(rt.ForceTPose ? "T-Pose" : _current.Label)}";
            }
            finally { _syncingInspector = false; }
        }

        if (_lookAtReadout is not null)
        {
            var la = rt.LookAt;
            _lookAtReadout.Text =
                $"Target：Yaw {la.TargetYawDegrees:0.0}° / Pitch {la.TargetPitchDegrees:0.0}°\n" +
                $"Head/Neck：Yaw {la.CurrentYawDegrees:0.0}° / Pitch {la.CurrentPitchDegrees:0.0}°\n" +
                $"Eyes：Yaw {la.EyeYawDegrees:0.0}° / Pitch {la.EyePitchDegrees:0.0}°\n" +
                $"OverrideFactor：{pose.LookAtOverrideFactor:0.00}";
        }

        if (_physicsStateText is not null)
        {
            _physicsStateText.Text =
                $"活跃链：{rt.SpringBones.ChainCount}  |  Ext：({rt.ConstantExternalForce.X:0.0}, {rt.ConstantExternalForce.Y:0.0}, {rt.ConstantExternalForce.Z:0.0})  |  Cloth：{(rt.Cloth.Enabled ? "On" : "Off")}";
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

    private void ApplyLightControls()
    {
        var az = _lightAzimuthDegrees * VrmMath.DegToRad;
        var el = _lightElevationDegrees * VrmMath.DegToRad;
        var dir = new Vector3(
            MathF.Sin(az) * MathF.Cos(el),
            MathF.Sin(el),
            MathF.Cos(az) * MathF.Cos(el));
        _view.ShaderStyle.LightDirection = VrmMath.NormalizeSafe(dir);
        _view.ShaderStyle.LightColor = Vector3.One * _lightIntensity;
        _view.ShaderStyle.AmbientColor = Vector3.One * _ambientIntensity;
        _view.RequestRedraw();
    }

    private StackPanel MakeValueSlider(string label, double min, double max, float initial, Action<float> onChanged)
    {
        var header = new Grid { ColumnDefinitions = new("*,Auto") };
        header.Children.Add(_style.Label(label, 12, _style.Ink));
        var val = _style.Label(initial.ToString("0.00", CultureInfo.InvariantCulture), 11, _style.Muted);
        Grid.SetColumn(val, 1);
        header.Children.Add(val);

        var slider = new Slider { Minimum = min, Maximum = max, Value = Math.Clamp(initial, min, max) };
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

    private CheckBox MakeCheck(string label, bool value, Action<bool> onChanged)
    {
        var cb = new CheckBox { Content = label, IsChecked = value, Foreground = _style.Ink, FontSize = 12 };
        cb.IsCheckedChanged += (_, _) =>
        {
            if (_syncingInspector) return;
            onChanged(cb.IsChecked == true);
            _view.RequestRedraw();
        };
        return cb;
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
        var grid = new Grid { ColumnDefinitions = new("102,*") };
        grid.Children.Add(_style.Label(key, 11.5, _style.Muted));
        var val = WrapText(string.IsNullOrWhiteSpace(value) ? "—" : value, 11.5, _style.Ink);
        Grid.SetColumn(val, 1);
        grid.Children.Add(val);
        return grid;
    }

    private Button MakeButton(string text, Action click)
    {
        var btn = new Button
        {
            Content = text,
            FontSize = 11.5,
            Padding = new Thickness(9, 4),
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
        return DecodeTextureBitmap(tex);
    }

    internal static Bitmap? DecodeTextureBitmap(VrmTextureImage? tex)
    {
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

    private void DisposeMaterialBitmaps()
    {
        foreach (var b in _materialPreviewBitmaps) b.Dispose();
        _materialPreviewBitmaps.Clear();
    }

    private void DisposeInspectorBitmaps()
    {
        _thumbnailBitmap?.Dispose();
        _thumbnailBitmap = null;
        DisposeMaterialBitmaps();
    }
}

using System.Numerics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using FuFuVrm;
using FuFuVrm.Avalonia;

namespace FuFuVrm.Preview;

/// <summary>
/// Frameless transparent pixel-neon stage preview sandbox for validating FuFuVrm rendering,
/// shaders, SpringBone physics, LookAt gaze, 2-Bone IK control projection, and 2D fallback.
/// Contains zero installer workflow or choreography scripts.
/// </summary>
internal sealed class PreviewWindow : Window
{
    private readonly PixelNeonStageCanvas _stageBackdrop;
    private readonly VrmStageControl _vrmStage;
    private readonly PixelEqualizerBar _eqBar;
    private readonly ElectroSynthAudio _audio = new();
    private readonly TextBlock _diagText;
    private readonly Button _ikProbeButton;
    private bool _ikPinned;

    public PreviewWindow(string? initialVrmPath)
    {
        Title = "FuFuVrm Stage Preview";
        Width = 1040;
        Height = 600;
        CanResize = true;
        WindowDecorations = WindowDecorations.None;
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
        Background = Brushes.Transparent;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        _stageBackdrop = new PixelNeonStageCanvas
        {
            FrameInset = 36f,
            SpectrumAnchorX = 0.29f,
            SpectrumAnchorY = 0.53f,
            Mood = StageMood.DeepSpace
        };

        _vrmStage = new VrmStageControl
        {
            TrackPointerWithLookAt = true
        };
        _vrmStage.Camera.Eye = new Vector3(0.45f, 1.24f, 2.35f);
        _vrmStage.Camera.Target = new Vector3(0.45f, 1.12f, 0f);

        if (!string.IsNullOrWhiteSpace(initialVrmPath) && File.Exists(initialVrmPath))
        {
            try { _vrmStage.LoadAvatarFromFile(initialVrmPath); }
            catch { _vrmStage.LoadProceduralPlaceholder(); }
        }

        _eqBar = new PixelEqualizerBar
        {
            Height = 76,
            Progress = 0.68,
            Energy = 0.85f
        };

        _diagText = new TextBlock
        {
            Text = _vrmStage.RendererDiagnostics,
            FontFamily = new FontFamily("Consolas, Cascadia Mono, monospace"),
            FontSize = 11,
            Foreground = new SolidColorBrush(Color.Parse("#9BEAE3")),
            TextTrimming = TextTrimming.CharacterEllipsis
        };

        _vrmStage.DiagnosticsChanged += text => _diagText.Text = text;

        var titleText = new TextBlock
        {
            Text = "FuFuVrm",
            FontFamily = new FontFamily("Segoe UI, Inter, sans-serif"),
            FontSize = 34,
            FontWeight = FontWeight.Black,
            FontStyle = FontStyle.Italic,
            Foreground = Brushes.White
        };

        var muteBtn = CreateChromeButton("SFX", "#39C5BB");
        muteBtn.Click += (_, _) =>
        {
            _audio.IsMuted = !_audio.IsMuted;
            muteBtn.Content = _audio.IsMuted ? "MUTE" : "SFX";
            if (!_audio.IsMuted) _audio.Play(SynthCue.Click);
        };

        var minBtn = CreateChromeButton("—", "#94A3B8");
        minBtn.Click += (_, _) => WindowState = WindowState.Minimized;

        var closeBtn = CreateChromeButton("✕", "#FF2A85");
        closeBtn.Click += (_, _) => Close();

        var chromeBar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Right,
            Children = { muteBtn, minBtn, closeBtn }
        };

        // Turnaround yaw slider (tests 3D full-body rotation & SpringBone inertia).
        var yawSlider = new Slider
        {
            Minimum = -180,
            Maximum = 180,
            Value = 0,
            Height = 26
        };
        yawSlider.PropertyChanged += (_, args) =>
        {
            if (args.Property == Slider.ValueProperty)
                _vrmStage.Runtime.TargetTurnYawDegrees = (float)yawSlider.Value;
        };

        // Shader presets.
        var styleRow = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 8, LineSpacing = 8 };
        styleRow.Children.Add(CreatePillButton("Pop-Art", () => ApplyStyle(ToonShaderStyle.CreatePopArtAnime(), SynthCue.TabSwitch)));
        styleRow.Children.Add(CreatePillButton("Classic Cel", () => ApplyStyle(ToonShaderStyle.CreateClassicCel(), SynthCue.TabSwitch)));
        styleRow.Children.Add(CreatePillButton("Hologram", () => ApplyStyle(ToonShaderStyle.CreateHologramCyber(), SynthCue.TabSwitch)));

        // Stage mood presets.
        var moodRow = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 6, LineSpacing = 6 };
        foreach (var mood in Enum.GetValues<StageMood>())
        {
            var captured = mood;
            moodRow.Children.Add(CreatePillButton(mood.ToString(), () =>
            {
                _stageBackdrop.Mood = captured;
                _stageBackdrop.ExternalPulse = 1f;
                _audio.Play(SynthCue.StepAdvance);
            }));
        }

        // Foundation capability triggers (IK target probe, 2D fallback toggle, load .vrm).
        _ikProbeButton = CreatePillButton("IK Reach Target", () => { });
        _ikProbeButton.Click += (_, _) =>
        {
            _ikPinned = !_ikPinned;
            if (_ikPinned)
            {
                _vrmStage.ReachControl(ArmSide.Left, _ikProbeButton, 1f);
                _ikProbeButton.Content = "Release IK";
                _audio.Play(SynthCue.ModulePulse, 3);
            }
            else
            {
                _vrmStage.ReleaseArm(ArmSide.Left);
                _ikProbeButton.Content = "IK Reach Target";
                _audio.Play(SynthCue.Click);
            }
        };

        var fallbackBtn = CreatePillButton("Toggle 2D Fallback", () =>
        {
            _vrmStage.Force2DFallback = !_vrmStage.Force2DFallback;
            _audio.Play(SynthCue.Click);
        });

        var loadVrmBtn = CreatePillButton("Load .vrm", async () =>
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Select VRM / GLB Model",
                AllowMultiple = false,
                FileTypeFilter = [new FilePickerFileType("VRM / GLB") { Patterns = ["*.vrm", "*.glb"] }]
            });
            if (files.Count > 0 && files[0].TryGetLocalPath() is { } localPath)
            {
                _vrmStage.LoadAvatarFromFile(localPath);
                _audio.Play(SynthCue.EncoreChord);
            }
        });

        var actionRow = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            ItemSpacing = 8,
            LineSpacing = 8,
            Children = { _ikProbeButton, fallbackBtn, loadVrmBtn }
        };

        var rightColumn = new StackPanel
        {
            Spacing = 12,
            Margin = new Thickness(0, 56, 62, 52),
            VerticalAlignment = VerticalAlignment.Stretch,
            Children =
            {
                chromeBar,
                titleText,
                _eqBar,
                BuildRow("YAW", yawSlider),
                BuildRow("SHADER", styleRow),
                BuildRow("MOOD", moodRow),
                actionRow,
                _diagText
            }
        };

        var layout = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("48*,52*")
        };
        Grid.SetColumn(rightColumn, 1);
        layout.Children.Add(rightColumn);

        // Layer order: transparent pixel-neon stage backdrop -> full-bounds 3D VRM layer (allows twin-tail overflow) -> interactive right panel.
        var root = new Grid();
        root.Children.Add(_stageBackdrop);
        root.Children.Add(_vrmStage);
        root.Children.Add(layout);

        root.PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed && e.Source == root || e.Source == _vrmStage)
                BeginMoveDrag(e);
        };
        root.PointerMoved += (_, e) =>
        {
            _vrmStage.UpdatePointerGaze(e.GetPosition(_vrmStage));
        };

        Content = root;
    }

    private void ApplyStyle(ToonShaderStyle style, SynthCue cue)
    {
        _vrmStage.ShaderStyle = style;
        _audio.Play(cue);
    }

    private static Control BuildRow(string label, Control body) => new StackPanel
    {
        Spacing = 4,
        Children =
        {
            new TextBlock
            {
                Text = label,
                FontFamily = new FontFamily("Consolas, Cascadia Mono, monospace"),
                FontSize = 11,
                FontWeight = FontWeight.Bold,
                Foreground = new SolidColorBrush(Color.Parse("#39C5BB"))
            },
            body
        }
    };

    private static Button CreateChromeButton(string label, string hex) => new()
    {
        Content = label,
        Padding = new Thickness(10, 4),
        FontFamily = new FontFamily("Consolas, Cascadia Mono, monospace"),
        FontSize = 12,
        FontWeight = FontWeight.Bold,
        Foreground = new SolidColorBrush(Color.Parse(hex)),
        Background = new SolidColorBrush(Color.Parse("#141E33")),
        BorderBrush = new SolidColorBrush(Color.Parse(hex)),
        BorderThickness = new Thickness(1)
    };

    private static Button CreatePillButton(string label, Action onClick)
    {
        var btn = new Button
        {
            Content = label,
            Padding = new Thickness(11, 5),
            FontFamily = new FontFamily("Consolas, Cascadia Mono, monospace"),
            FontSize = 12,
            Foreground = Brushes.White,
            Background = new SolidColorBrush(Color.Parse("#122136")),
            BorderBrush = new SolidColorBrush(Color.Parse("#39C5BB")),
            BorderThickness = new Thickness(1)
        };
        btn.Click += (_, _) => onClick();
        return btn;
    }
}

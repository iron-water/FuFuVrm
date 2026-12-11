using System.Numerics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using FuFuVrm;
using FuFuVrm.Avalonia;
using FuFuVrm.Stage;

namespace FuFuVrm.Preview;

/// <summary>
/// Frameless transparent preview sandbox for validating FuFuVrm's character infrastructure
/// in both Pure Desktop-Pet mode (zero stage chrome, full-body framing, part hit-testing, lip-sync)
/// and optional Pixel-Neon Stage mode. Contains zero product choreography scripts.
/// </summary>
internal sealed class PreviewWindow : Window
{
    private readonly PixelNeonStageCanvas _stageBackdrop;
    private readonly VrmCharacterView _characterView;
    private readonly PixelEqualizerBar _eqBar;
    private readonly ElectroSynthAudio _audio = new();
    private readonly TextBlock _diagText;
    private readonly TextBlock _hitText;
    private readonly Button _ikProbeButton;
    private bool _ikPinned;
    private bool _petOnlyMode;

    public PreviewWindow(string? initialVrmPath)
    {
        Title = "FuFuVrm Character Preview";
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

        _characterView = new VrmCharacterView
        {
            TrackPointerWithLookAt = true
        };
        _characterView.Camera.Eye = new Vector3(0.45f, 1.24f, 2.35f);
        _characterView.Camera.Target = new Vector3(0.45f, 1.12f, 0f);

        if (!string.IsNullOrWhiteSpace(initialVrmPath) && File.Exists(initialVrmPath))
        {
            try
            {
                if (initialVrmPath.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                    _characterView.LoadFromManifest(initialVrmPath);
                else
                    _characterView.LoadAvatarFromFile(initialVrmPath);
            }
            catch
            {
                _characterView.LoadProceduralPlaceholder();
            }
        }

        _eqBar = new PixelEqualizerBar
        {
            Height = 72,
            Progress = 0.68,
            Energy = 0.85f
        };

        _diagText = new TextBlock
        {
            Text = _characterView.RendererDiagnostics,
            FontFamily = new FontFamily("Consolas, Cascadia Mono, monospace"),
            FontSize = 11,
            Foreground = new SolidColorBrush(Color.Parse("#9BEAE3")),
            TextTrimming = TextTrimming.CharacterEllipsis
        };

        _hitText = new TextBlock
        {
            Text = "HIT: None",
            FontFamily = new FontFamily("Consolas, Cascadia Mono, monospace"),
            FontSize = 11,
            Foreground = new SolidColorBrush(Color.Parse("#FF6EB4"))
        };

        _characterView.DiagnosticsChanged += text => _diagText.Text = text;
        _characterView.PartClicked += hit =>
        {
            _hitText.Text = $"HIT: {hit.Part} ({hit.WorldPoint.X:F2}, {hit.WorldPoint.Y:F2}, {hit.WorldPoint.Z:F2})";
            if (hit.Part is CharacterHitPart.Head or CharacterHitPart.Face)
                _characterView.Controller.TriggerMoodReaction(CharacterMood.Happy, 1.4f);
            _audio.Play(SynthCue.Click);
        };

        var titleText = new TextBlock
        {
            Text = "FuFuVrm",
            FontFamily = new FontFamily("Segoe UI, Inter, sans-serif"),
            FontSize = 32,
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
                _characterView.Controller.SetFacingYawDegrees((float)yawSlider.Value);
        };

        var styleRow = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 8, LineSpacing = 8 };
        styleRow.Children.Add(CreatePillButton("Pop-Art", () => ApplyStyle(ToonShaderStyle.CreatePopArtAnime(), SynthCue.TabSwitch)));
        styleRow.Children.Add(CreatePillButton("Classic Cel", () => ApplyStyle(ToonShaderStyle.CreateClassicCel(), SynthCue.TabSwitch)));
        styleRow.Children.Add(CreatePillButton("Hologram", () => ApplyStyle(ToonShaderStyle.CreateHologramCyber(), SynthCue.TabSwitch)));

        var frameRow = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 6, LineSpacing = 6 };
        frameRow.Children.Add(CreatePillButton("FullBody", () => { _characterView.AutoFrame(AvatarFramingMode.FullBody, _petOnlyMode ? 0f : 0.45f); _audio.Play(SynthCue.Click); }));
        frameRow.Children.Add(CreatePillButton("UpperBody", () => { _characterView.AutoFrame(AvatarFramingMode.UpperBody, _petOnlyMode ? 0f : 0.45f); _audio.Play(SynthCue.Click); }));
        frameRow.Children.Add(CreatePillButton("Bust", () => { _characterView.AutoFrame(AvatarFramingMode.Bust, _petOnlyMode ? 0f : 0.45f); _audio.Play(SynthCue.Click); }));
        frameRow.Children.Add(CreatePillButton("Pure Pet Mode", () =>
        {
            _petOnlyMode = !_petOnlyMode;
            _stageBackdrop.IsVisible = !_petOnlyMode;
            _eqBar.IsVisible = !_petOnlyMode;
            _characterView.AutoFrame(_petOnlyMode ? AvatarFramingMode.FullBody : AvatarFramingMode.UpperBody, _petOnlyMode ? 0f : 0.45f);
            _audio.Play(SynthCue.StepAdvance);
        }));

        _ikProbeButton = CreatePillButton("IK Reach Target", () => { });
        _ikProbeButton.Click += (_, _) =>
        {
            _ikPinned = !_ikPinned;
            if (_ikPinned)
            {
                _characterView.ReachControl(ArmSide.Left, _ikProbeButton, 1f);
                _ikProbeButton.Content = "Release IK";
                _audio.Play(SynthCue.ModulePulse, 3);
            }
            else
            {
                _characterView.ReleaseArm(ArmSide.Left);
                _ikProbeButton.Content = "IK Reach Target";
                _audio.Play(SynthCue.Click);
            }
        };

        var speakBtn = CreatePillButton("Bot LipSync", () =>
        {
            _characterView.Controller.TriggerMoodReaction(CharacterMood.Happy, 2.0f);
            _characterView.Controller.FeedSpeechText("こんにちは、FuFuVrm 角色基础架构已就绪！");
            _audio.Play(SynthCue.ModulePulse, 5);
        });

        var impulseBtn = CreatePillButton("Drag Impulse", () =>
        {
            _characterView.Controller.ApplyPhysicsImpulse(new Vector3(9.5f, 1.5f, 0f));
            _audio.Play(SynthCue.Click);
        });

        var fallbackBtn = CreatePillButton("2D Fallback", () =>
        {
            _characterView.Force2DFallback = !_characterView.Force2DFallback;
            _audio.Play(SynthCue.Click);
        });

        var loadVrmBtn = CreatePillButton("Load .vrm/.json", async () =>
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Select VRM / GLB / Character Manifest",
                AllowMultiple = false,
                FileTypeFilter = [new FilePickerFileType("VRM / GLB / Manifest") { Patterns = ["*.vrm", "*.glb", "*.json"] }]
            });
            if (files.Count > 0 && files[0].TryGetLocalPath() is { } localPath)
            {
                if (localPath.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                    _characterView.LoadFromManifest(localPath);
                else
                    _characterView.LoadAvatarFromFile(localPath);
                _characterView.AutoFrame(AvatarFramingMode.UpperBody, _petOnlyMode ? 0f : 0.45f);
                _audio.Play(SynthCue.EncoreChord);
            }
        });

        var actionRow = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            ItemSpacing = 8,
            LineSpacing = 8,
            Children = { _ikProbeButton, speakBtn, impulseBtn, fallbackBtn, loadVrmBtn }
        };

        var rightColumn = new StackPanel
        {
            Spacing = 11,
            Margin = new Thickness(0, 54, 62, 50),
            VerticalAlignment = VerticalAlignment.Stretch,
            Children =
            {
                chromeBar,
                titleText,
                _eqBar,
                BuildRow("YAW", yawSlider),
                BuildRow("SHADER", styleRow),
                BuildRow("FRAMING / HOST MODE", frameRow),
                actionRow,
                _hitText,
                _diagText
            }
        };

        var layout = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("48*,52*")
        };
        Grid.SetColumn(rightColumn, 1);
        layout.Children.Add(rightColumn);

        var root = new Grid();
        root.Children.Add(_stageBackdrop);
        root.Children.Add(_characterView);
        root.Children.Add(layout);

        root.PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed && (e.Source == root || e.Source == _characterView))
                BeginMoveDrag(e);
        };
        root.PointerMoved += (_, e) =>
        {
            _characterView.UpdatePointerGaze(e.GetPosition(_characterView));
        };

        Content = root;
    }

    private void ApplyStyle(ToonShaderStyle style, SynthCue cue)
    {
        _characterView.ShaderStyle = style;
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
            Padding = new Thickness(10, 5),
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

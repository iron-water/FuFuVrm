using System.Diagnostics;
using System.Numerics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using FuFuVrm.Avalonia;
using static FuFuVrm.Preview.ShowcaseStyle;

namespace FuFuVrm.Preview;

/// <summary>Read-only desktop viewer. Composition, camera and playback policy belong to this host.</summary>
internal sealed class PreviewWindow : Window
{
    private readonly VrmCharacterView _view = new()
    {
        ShaderStyle = ToonShaderStyle.CreateClassicCel(), ClipToBounds = true,
        PauseWhenHidden = true, TrackPointerWithLookAt = false
    };
    private readonly Grid _stage = new() { ClipToBounds = true };
    private readonly StudioBackdrop _backdrop = new() { IsHitTestVisible = false };
    private readonly Grid _header = new() { ColumnDefinitions = new("Auto,*,Auto"), Margin = new(24, 16, 24, 4) };
    private readonly Border _dock = new()
    {
        Background = Brush.Parse("#F7FFFFFF"), BorderBrush = Brushes.White, BorderThickness = new(1),
        CornerRadius = new(20), HorizontalAlignment = HorizontalAlignment.Center,
        Padding = new(8), Margin = new(0, 4, 0, 18), BoxShadow = BoxShadows.Parse("0 5 20 0 #1925325C")
    };
    private readonly TextBlock _name = Label("", 18, Ink, FontWeight.SemiBold);
    private readonly TextBlock _byline = Label("", 12, Muted);
    private readonly TextBlock _selection = Label("", 13, Ink, FontWeight.Medium);
    private readonly TextBlock _notice = Label("", 13, Brushes.White);
    private readonly Border _toast;
    private readonly Button _play, _rotate, _open, _info, _motion;
    private readonly Dictionary<AvatarFramingMode, Button> _frames = [];
    private readonly DispatcherTimer _orbit = new() { Interval = TimeSpan.FromMilliseconds(16) };
    private readonly DispatcherTimer _hideToast = new() { Interval = TimeSpan.FromSeconds(6) };
    private AvatarFramingMode _framing = AvatarFramingMode.FullBody;
    private DisplayBounds _subject;
    private float _homeYaw;
    private Motion[] _choices = [];
    private Motion? _external;
    private Motion _current = Showcase.Original;
    private bool _busy, _closed, _presenting, _playing = true;
    private WindowState _previousWindowState;
    private long _lastOrbit;

    public PreviewWindow(string? model, string? motion)
    {
        Title = "FuFuVrm 展示台";
        Width = 1060;
        Height = 770;
        MinWidth = 440;
        MinHeight = 440;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        if (Screens.Primary is { } screen)
        {
            Width = Math.Min(Width, screen.WorkingArea.Width / screen.Scaling * .94);
            Height = Math.Min(Height, screen.WorkingArea.Height / screen.Scaling * .90);
        }
        Background = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(.25, 1, RelativeUnit.Relative),
            GradientStops = [new(Color.Parse("#F6F8FF"), 0), new(Color.Parse("#E1E6F7"), .62), new(Color.Parse("#D7DBF0"), 1)]
        };
        _view.ShaderStyle.GroundShadowEnabled = true;
        _view.ShaderStyle.GroundShadowOpacity = .19f;
        _info = ActionButton(Icon(Info, Muted), "角色信息与快捷键  ·  I", Details);
        _open = ActionButton(Row(8, Icon(Folder, Brushes.White, 19), Label("打开角色", 13, Brushes.White, FontWeight.Medium)),
            "打开角色  ·  Ctrl+O", () => PickFile(false), true);
        _open.Padding = new Thickness(15, 0);
        var focus = ActionButton(Icon(Expand, Ink), "全屏展示  ·  F11，Esc 退出", TogglePresentation);
        var text = new StackPanel { Spacing = 2, Margin = new(12, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center,
            Children = { _name, _byline } };
        var tools = Row(5, _info, focus, _open);
        Grid.SetColumn(text, 1);
        Grid.SetColumn(tools, 2);
        _header.Children.Add(Mark());
        _header.Children.Add(text);
        _header.Children.Add(tools);

        _play = ActionButton(Icon(Pause, Brushes.White), "暂停  ·  空格", TogglePlayback, true);
        _play.CornerRadius = new CornerRadius(20);
        _motion = ActionButton(Row(5, _selection, Icon(Down, Muted, 16)), "姿态与动作  ·  Ctrl+M 加载 VRMA", MotionMenu);
        _rotate = ActionButton(Icon(Rotate, Ink), "自动环视", () => SetOrbit(!_orbit.IsEnabled));
        var home = ActionButton(Icon(ShowcaseStyle.Reset, Ink), "重置镜头和站位  ·  R", Reset);
        var bar = Row(3, _play, _motion, Divider());
        foreach (var (mode, label, key) in new[]
        {
            (AvatarFramingMode.FullBody, "全身", 1), (AvatarFramingMode.UpperBody, "半身", 2), (AvatarFramingMode.Bust, "特写", 3)
        })
        {
            var button = ActionButton(Label(label, 13), $"{label}  ·  {key}", () => Frame(mode));
            _frames.Add(mode, button);
            bar.Children.Add(button);
        }
        bar.Children.Add(Divider());
        bar.Children.Add(_rotate);
        bar.Children.Add(home);
        _dock.Child = bar;
        _notice.MaxLines = 3;
        _notice.TextWrapping = TextWrapping.Wrap;
        _toast = new Border
        {
            IsVisible = false, Child = _notice, MaxWidth = 500, Margin = new(16, 10), Padding = new(16, 10),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top,
            CornerRadius = new(12), IsHitTestVisible = false, Background = Ink
        };
        _stage.Children.Add(_backdrop);
        _stage.Children.Add(_view);
        _stage.Children.Add(_toast);
        Grid.SetRow(_stage, 1);
        Grid.SetRow(_dock, 2);
        Content = new Grid { RowDefinitions = new("Auto,*,Auto"), Children = { _header, _stage, _dock } };
        _hideToast.Tick += (_, _) => { _toast.IsVisible = false; _hideToast.Stop(); };
        _orbit.Tick += (_, _) =>
        {
            var now = Stopwatch.GetTimestamp();
            var seconds = Math.Min(.08, Stopwatch.GetElapsedTime(_lastOrbit, now).TotalSeconds);
            _lastOrbit = now;
            _view.OrbitCamera((float)(seconds * 20), 0);
        };
        _view.AddHandler(PointerPressedEvent, (_, _) => SetOrbit(false), RoutingStrategies.Tunnel);
        _view.AddHandler(PointerWheelChangedEvent, (_, _) => SetOrbit(false), RoutingStrategies.Tunnel);
        _view.DiagnosticsChanged += _ => RefreshByline();
        _view.CameraChanged += _ => UpdateBackdrop();
        _view.SizeChanged += (_, _) =>
        {
            if (!_view.Camera.IsViewModified && !_orbit.IsEnabled) Frame(_framing);
        };
        SizeChanged += (_, _) =>
        {
            var compact = ClientSize.Width < 600;
            _header.Margin = compact ? new(12, 10, 12, 4) : new(24, 16, 24, 4);
            _selection.MaxWidth = compact ? 60 : 132;
            foreach (var b in _frames.Values) b.Padding = compact ? new(7, 0) : new(14, 0);
        };
        AddHandler(KeyDownEvent, Keys, RoutingStrategies.Tunnel);
        KeyUp += (_, e) => { if (e.Key is Key.W or Key.A or Key.S or Key.D) _view.Runtime.Locomotion.Stop(); };
        Deactivated += (_, _) => _view.Runtime.Locomotion.Stop();
        PropertyChanged += (_, e) => { if (e.Property == WindowStateProperty) SyncPlayback(); };
        DragDrop.SetAllowDrop(this, true);
        DragDrop.AddDragOverHandler(this, (_, e) =>
        {
            e.DragEffects = !_busy && e.DataTransfer.Contains(DataFormat.File) ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        });
        DragDrop.AddDropHandler(this, async (_, e) =>
        {
            e.Handled = true;
            if (!_busy && e.DataTransfer.TryGetFiles() is { } files)
                await OpenFilesAsync(files.Select(item => item.TryGetLocalPath() ?? "").ToArray());
        });
        Closed += (_, _) => { _closed = true; _hideToast.Stop(); _orbit.Stop(); };
        Opened += async (_, _) =>
        {
            Present(null);
            if (model is not null || motion is not null)
                await OpenFilesAsync(new[] { model, motion }.OfType<string>().ToArray());
        };
    }

    private async void PickFile(bool animation)
    {
        if (_busy) return;
        if (!StorageProvider.CanOpen) { Notify("文件选择器不可用，请将本地文件拖入窗口。", true); return; }
        var kind = animation ? new FilePickerFileType("VRM 动作") { Patterns = ["*.vrma"] }
            : new FilePickerFileType("角色文件") { Patterns = ["*.vrm", "*.glb", "*.json"] };
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = animation ? "打开动作" : "打开角色", AllowMultiple = false, FileTypeFilter = [kind]
            });
            if (files.Count > 0 && !_closed) await OpenFilesAsync([files[0].TryGetLocalPath() ?? ""]);
        }
        catch (Exception) { if (!_closed) Notify("无法使用文件选择器，请将本地文件拖入窗口。", true); }
    }

    private async Task OpenFilesAsync(string[] paths)
    {
        if (_busy || _closed) return;
        _busy = true;
        _open.IsEnabled = _motion.IsEnabled = false;
        try
        {
            var (model, motion) = Showcase.SelectFiles(paths);
            var currentDocument = _view.Runtime.Document;
            Notify(model is null ? "正在读取动作…" : "正在读取角色…");
            // Parse a model and its optional clip together before committing either to the UI.
            var (character, report, clip) = await Task.Run(() =>
            {
                var (candidate, asset) = model is null ? (null, null) : Showcase.LoadModel(model);
                var loaded = motion is null ? null : Showcase.LoadMotion(motion, candidate?.Runtime.Document ?? currentDocument);
                return (candidate, asset, loaded);
            });
            if (_closed) return;
            _toast.IsVisible = false;
            if (character is not null)
            {
                _view.LoadController(character, report);
                Present(clip);
            }
            else if (clip is not null) Play(_external = clip);
        }
        catch (Exception ex)
        {
            if (!_closed) Notify(Showcase.OpenError(ex), true);
        }
        finally
        {
            _busy = false;
            if (!_closed) _open.IsEnabled = _motion.IsEnabled = true;
        }
    }

    private void Present(Motion? clip)
    {
        var doc = _view.Runtime.Document;
        _name.Text = _view.IsPlaceholderAvatar ? "内置示例" : string.IsNullOrWhiteSpace(doc.Metadata.Title)
            ? Path.GetFileNameWithoutExtension(_view.LoadedAssetReport.ModelPath) : doc.Metadata.Title;
        Title = $"{_name.Text}  —  FuFuVrm 展示台";
        _choices = Showcase.Motions(_view.Controller);
        _external = clip;
        _framing = AvatarFramingMode.FullBody;
        _homeYaw = _view.Runtime.CurrentTurnYawDegrees;
        Play(clip ?? _choices[0]);
        RefreshByline();
    }

    private string Format => _view.Runtime.Document.Metadata.SpecVersion switch
    {
        VrmSpecVersion.Vrm0 => "VRM 0.x", VrmSpecVersion.Vrm1 => "VRM 1.0", _ => "GLB"
    };

    private void RefreshByline()
    {
        var author = _view.Runtime.Document.Metadata.Author;
        var line = _view.IsPlaceholderAvatar ? "可拖入 VRM 角色或 VRMA 动作"
            : string.IsNullOrWhiteSpace(author) ? Format : $"{author}   ·   {Format}";
        _byline.Text = _view.IsUsing2DFallback ? "2D 回退   ·   " + line : line;
    }

    private void MotionMenu()
    {
        var menu = new MenuFlyout { Placement = PlacementMode.Top };
        void Add(Motion entry)
        {
            var item = new MenuItem
            {
                Header = entry.Label, MaxWidth = 320, IsChecked = ReferenceEquals(_current, entry),
                ToggleType = MenuItemToggleType.Radio
            };
            item.Click += (_, _) => Play(entry);
            menu.Items.Add(item);
        }
        foreach (var choice in _choices) Add(choice);
        if (_external is not null) Add(_external);
        menu.Items.Add(new Separator());
        var load = new MenuItem { Header = "打开动作文件…", InputGesture = new KeyGesture(Key.M, KeyModifiers.Control) };
        load.Click += (_, _) => PickFile(true);
        menu.Items.Add(load);
        menu.ShowAt(_motion);
    }

    private void Play(Motion entry)
    {
        SetOrbit(false);
        _current = entry;
        _selection.Text = entry.Label;
        var controller = _view.Controller;
        Showcase.Start(controller, entry, _homeYaw);
        _playing = entry != Showcase.Original;
        SyncPlayback();
        _subject = DisplayBounds.Measure(controller.Runtime.Pose);
        Frame(_framing);
    }

    private void SyncPlayback()
    {
        var visible = WindowState != WindowState.Minimized;
        _view.AutoSimulationStepping = _playing && visible;
        _play.Content = Icon(_playing ? Pause : ShowcaseStyle.Play, Brushes.White);
        Hint(_play, _playing ? "暂停  ·  空格" : "播放  ·  空格");
        if (!visible) SetOrbit(false);
    }

    private void TogglePlayback()
    {
        _playing = !_playing;
        if (!_playing) _view.Runtime.Locomotion.Stop();
        SyncPlayback();
    }

    private void Frame(AvatarFramingMode mode)
    {
        _framing = mode;
        // In close-ups let the image bleed behind the floating dock, not end at a hard crop above it.
        Grid.SetRowSpan(_stage, mode == AvatarFramingMode.FullBody ? 1 : 2);
        var bounds = _view.Bounds;
        _subject.Frame(_view.Camera, _view.Runtime.Pose, mode, bounds.Height > 1 ? (float)(bounds.Width / bounds.Height) : 1f);
        UpdateBackdrop();
        foreach (var (preset, button) in _frames)
        {
            button.Background = preset == mode ? Selection : Brushes.Transparent;
            ((TextBlock)button.Content!).Foreground = preset == mode ? Accent : Muted;
        }
        _view.RequestRedraw();
    }

    private void UpdateBackdrop() => _backdrop.IsVisible = _framing == AvatarFramingMode.FullBody &&
        Math.Abs(_view.Camera.ZoomScale - 1f) < .01f && Math.Abs(_view.Camera.OrbitPitchDegrees) < 3f;

    private void Reset()
    {
        SetOrbit(false);
        _view.Runtime.Locomotion.Reset();
        _view.Runtime.Pose.RootPosition = Vector3.Zero;
        _view.Controller.SetFacingYawDegrees(_homeYaw, immediate: true);
        _view.Runtime.Pose.EvaluateWorldMatrices();
        Frame(_framing);
    }

    private void SetOrbit(bool enabled)
    {
        if (_orbit.IsEnabled == enabled) return;
        _lastOrbit = Stopwatch.GetTimestamp();
        _orbit.IsEnabled = enabled;
        _rotate.Background = enabled ? Selection : Brushes.Transparent;
        Hint(_rotate, enabled ? "停止环视" : "自动环视");
    }

    private void TogglePresentation()
    {
        if (!_presenting) _previousWindowState = WindowState;
        _presenting = !_presenting;
        _header.IsVisible = _dock.IsVisible = !_presenting;
        WindowState = _presenting ? WindowState.FullScreen : _previousWindowState;
        if (_presenting) Notify("Esc 退出全屏", seconds: 1.6);
        else _toast.IsVisible = false;
    }

    private void Details()
    {
        var doc = _view.Runtime.Document;
        var backend = _view.GetDiagnostics();
        var triangles = doc.Meshes.SelectMany(m => m.Primitives).Sum(p => p.Indices.Length / 3L);
        var details = new StackPanel { Spacing = 8, Width = 275 };
        details.Children.Add(Label(_name.Text ?? "", 17, Ink, FontWeight.SemiBold));
        if (!_view.IsPlaceholderAvatar)
        {
            details.Children.Add(Label($"{Format}   ·   {doc.Metadata.Author}", 13, Muted));
            details.Children.Add(Label(Path.GetFileName(_view.LoadedAssetReport.ModelPath), 13, Muted));
        }
        details.Children.Add(Label($"{doc.HumanoidBones.Count} 人形骨   ·   {triangles:N0} 三角面   ·   {doc.Expressions.Count} 表情", 13));
        details.Children.Add(Label($"{doc.Materials.Count} 材质   ·   {doc.Textures.Count} 纹理   ·   {backend.BackendKind}", 13));
        details.Children.Add(new Separator());
        details.Children.Add(Label("右键 / 中键拖动旋转，滚轮缩放", 13));
        details.Children.Add(Label("空格 播放或暂停     1 / 2 / 3 取景", 13));
        details.Children.Add(Label("W / S 前后走    A / D 转向    R 复位", 13));
        details.Children.Add(Label("Ctrl+M 打开 VRMA     F11 全屏展示", 13));
        new Flyout { Content = details, Placement = PlacementMode.BottomEdgeAlignedRight }.ShowAt(_info);
    }

    private void Keys(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers == KeyModifiers.Control && e.Key is Key.O or Key.M)
        {
            PickFile(e.Key == Key.M);
            e.Handled = true;
            return;
        }
        if (e.KeyModifiers != KeyModifiers.None) return;
        var runtime = _view.Runtime;
        var gait = runtime.Locomotion;
        var yaw = runtime.CurrentTurnYawDegrees;
        switch (e.Key)
        {
            case Key.F11: TogglePresentation(); break;
            case Key.Space: TogglePlayback(); break;
            case Key.D1: Frame(AvatarFramingMode.FullBody); break;
            case Key.D2: Frame(AvatarFramingMode.UpperBody); break;
            case Key.D3: Frame(AvatarFramingMode.Bust); break;
            case Key.R: Reset(); break;
            case Key.I when !_presenting: Details(); break;
            case Key.W when _playing: gait.SetTarget(new(0, 0, .5f), yaw); break;
            case Key.S when _playing: gait.SetTarget(new(0, 0, -.5f), yaw); break;
            case Key.A when _playing: gait.SetTarget(Vector3.Zero, yaw - 45); break;
            case Key.D when _playing: gait.SetTarget(Vector3.Zero, yaw + 45); break;
            case Key.Escape when _presenting: TogglePresentation(); break;
            case Key.Escape:
                SetOrbit(false);
                _view.Controller.StopSpeech();
                Play(_choices[0]);
                break;
            default: return;
        }
        e.Handled = true;
    }

    private void Notify(string message, bool error = false, double seconds = 6)
    {
        _notice.Text = message;
        _toast.Background = error ? Brush.Parse("#852A46") : Ink;
        _toast.IsVisible = true;
        _hideToast.Stop();
        _hideToast.Interval = TimeSpan.FromSeconds(seconds);
        _hideToast.Start();
    }
}

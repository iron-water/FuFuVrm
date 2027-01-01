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
using Avalonia.Styling;
using Avalonia.Threading;
using FuFuVrm.Avalonia;
using static FuFuVrm.Preview.ShowcaseStyle;

namespace FuFuVrm.Preview;

/// <summary>Read-only desktop viewer. Composition, camera and playback policy belong to this host.</summary>
internal sealed partial class PreviewWindow : Window
{
    private readonly ShowcaseStyle _style = new();
    private ViewerPreferences _settings = ViewerPreferences.Load(ViewerPreferences.FilePath);
    private readonly VrmCharacterView _view = new()
    {
        ShaderStyle = ToonShaderStyle.CreateMToon(), ClipToBounds = true,
        PauseWhenHidden = true, TrackPointerWithLookAt = false
    };
    private readonly HashSet<Key> _heldMoveKeys = [];
    private int _renderStyleIndex;
    private static readonly (string Label, Func<ToonShaderStyle> Factory)[] RenderStyles =
    [
        ("MToon 1.0", ToonShaderStyle.CreateMToon),
        ("经典赛璐璐", ToonShaderStyle.CreateClassicCel),
        ("波普霓虹", ToonShaderStyle.CreatePopArtAnime),
        ("全息赛博", ToonShaderStyle.CreateHologramCyber)
    ];
    private readonly Grid _stage = new() { ClipToBounds = true };
    private readonly StudioBackdrop _backdrop = new() { IsHitTestVisible = false };
    private readonly Grid _header = new() { ColumnDefinitions = new("Auto,*,Auto"), Margin = new(24, 16, 24, 4) };
    private readonly Border _dock = new()
    {
        BorderThickness = new(1),
        CornerRadius = new(20), HorizontalAlignment = HorizontalAlignment.Center,
        Padding = new(8), Margin = new(0, 4, 0, 18)
    };
    private readonly TextBlock _name, _byline, _selection, _notice;
    private readonly Border _toast;
    private readonly Button _play, _rotate, _open, _info, _motion, _theme;
    private readonly Dictionary<AvatarFramingMode, Button> _frames = [];
    private readonly DispatcherTimer _orbit = new() { Interval = TimeSpan.FromMilliseconds(16) };
    private readonly DispatcherTimer _hideToast = new() { Interval = TimeSpan.FromSeconds(6) };
    private AvatarFramingMode _framing = AvatarFramingMode.FullBody;
    private DisplayBounds _subject;
    private float _homeYaw;
    private Motion[] _choices = [];
    private Motion? _external;
    private Motion _current = Showcase.Original;
    private bool _busy, _closed, _presenting, _chromeHidden, _playing = true;
    private CancellationTokenSource? _loadCts;
    private VrmDocument? _originalDocumentBeforeMeshUtility;
    private ViewLoadReport? _originalReportBeforeMeshUtility;
    private int _stageBackdropMode;
    private WindowState _previousWindowState;
    private long _lastOrbit;

    public PreviewWindow(string? model, string? motion, CharacterAction? action, bool tour)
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
        _name = _style.Label("", 18, _style.Ink, FontWeight.SemiBold);
        _byline = _style.Label("", 12, _style.Muted);
        _selection = _style.Label("", 13, _style.Ink, FontWeight.Medium);
        _notice = _style.Label("", 13, Brushes.White);
        _view.ShaderStyle.GroundShadowEnabled = true;
        _view.ShaderStyle.GroundShadowOpacity = .19f;
        _info = _style.ActionButton(Icon(Info, _style.Muted), "角色信息与快捷键  ·  I", Details);
        _inspectorButton = _style.ActionButton(Icon(Sliders, _style.Ink), "模型调试面板  ·  F2", ToggleInspector);
        _open = _style.ActionButton(Row(8, Icon(Folder, Brushes.White, 19), _style.Label("打开角色", 13, Brushes.White, FontWeight.Medium)),
            "打开角色  ·  Ctrl+O", () => PickFile(false), true);
        _open.Padding = new Thickness(15, 0);
        var focus = _style.ActionButton(Icon(Expand, _style.Ink), "全屏展示  ·  F11，Esc 退出", TogglePresentation);
        var text = new StackPanel { Spacing = 2, Margin = new(12, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center,
            Children = { _name, _byline } };
        _theme = _style.ActionButton(Icon(Moon, _style.Ink), "外观", ThemeMenu);
        ActualThemeVariantChanged += (_, _) => ApplyPalette();
        SetTheme(_settings.Theme, persist: false);
        var tools = Row(5, _inspectorButton, _info, _theme, focus, _open);
        Grid.SetColumn(text, 1);
        Grid.SetColumn(tools, 2);
        _header.Children.Add(_style.Mark());
        _header.Children.Add(text);
        _header.Children.Add(tools);

        _play = _style.ActionButton(Icon(Pause, Brushes.White), "暂停  ·  空格", TogglePlayback, true);
        _play.CornerRadius = new CornerRadius(20);
        _motion = BuildMotionButton();
        _replay = _style.ActionButton(Icon(ShowcaseStyle.Replay, _style.Ink), "重播  ·  P", Replay);
        _repeat = _style.ActionButton(_style.Label("单次", 13), "切换循环  ·  L", ToggleRepeat);
        _rotate = _style.ActionButton(Icon(Rotate, _style.Ink), "自动环视", () => SetOrbit(!_orbit.IsEnabled));
        var home = _style.ActionButton(Icon(ShowcaseStyle.Reset, _style.Ink), "重置镜头和站位  ·  R", Reset);
        var leftDivider = _style.Divider();
        var rightDivider = _style.Divider();
        var bar = Row(3, _play, _motion, _replay, _repeat, leftDivider);
        foreach (var (mode, label, key) in new[]
        {
            (AvatarFramingMode.FullBody, "全身", 1), (AvatarFramingMode.UpperBody, "半身", 2), (AvatarFramingMode.Bust, "特写", 3)
        })
        {
            var button = _style.ActionButton(_style.Label(label, 13), $"{label}  ·  {key}", () => Frame(mode));
            _frames.Add(mode, button);
            bar.Children.Add(button);
        }
        bar.Children.Add(rightDivider);
        bar.Children.Add(_rotate);
        bar.Children.Add(home);
        _dock.Child = bar;
        _notice.MaxLines = 3;
        _notice.TextWrapping = TextWrapping.Wrap;
        _toast = new Border
        {
            IsVisible = false, Child = _notice, MaxWidth = 500, Margin = new(16, 10), Padding = new(16, 10),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top,
            CornerRadius = new(12), IsHitTestVisible = false, Background = _style.Notice
        };
        InitializeInspector();
        _stage.Children.Add(_backdrop);
        _stage.Children.Add(_view);
        _stage.Children.Add(_actionPanel);
        _stage.Children.Add(_inspector);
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
        _readback.Tick += (_, _) => ReadPlayback();
        _view.AddHandler(PointerPressedEvent, (_, _) => { SetOrbit(false); HideActions(); }, RoutingStrategies.Tunnel);
        _view.AddHandler(PointerWheelChangedEvent, (_, _) => SetOrbit(false), RoutingStrategies.Tunnel);
        _view.DiagnosticsChanged += _ => RefreshByline();
        _view.CameraChanged += _ => UpdateBackdrop();
        _view.SizeChanged += (_, _) =>
        {
            if (!_view.Camera.IsViewModified && !_orbit.IsEnabled) Frame(_framing);
        };
        SizeChanged += (_, _) =>
        {
            var compact = ClientSize.Width < 660;
            _header.Margin = compact ? new(12, 10, 12, 4) : new(24, 16, 24, 4);
            _inspector.Width = compact ? Math.Max(280, ClientSize.Width - 28) : 408;
            _selection.Width = compact ? 54 : 88;
            _motion.Padding = compact ? new(3, 0) : new(10, 0);
            leftDivider.IsVisible = rightDivider.IsVisible = !compact;
            bar.Spacing = compact ? 1 : 3;
            foreach (var button in new[] { _replay, _repeat, _rotate, home })
            {
                button.MinWidth = compact ? 32 : 38;
                button.Padding = compact ? new(3, 0) : new(8, 0);
            }
            _open.Padding = compact ? new(9, 0) : new(15, 0);
            tools.Spacing = compact ? 1 : 5;
            foreach (var b in _frames.Values) b.Padding = compact ? new(4, 0) : new(14, 0);
        };
        AddHandler(KeyDownEvent, Keys, RoutingStrategies.Tunnel);
        KeyUp += (_, e) =>
        {
            if (e.Key is Key.W or Key.A or Key.S or Key.D)
            {
                _heldMoveKeys.Remove(e.Key);
                ApplyHeldMovement();
            }
        };
        Deactivated += (_, _) =>
        {
            _heldMoveKeys.Clear();
            _view.Runtime.Locomotion.Stop();
        };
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
        Closed += (_, _) =>
        {
            _closed = true;
            _loadCts?.Cancel();
            _loadCts?.Dispose();
            _hideToast.Stop();
            _orbit.Stop();
            _readback.Stop();
            DisposeInspectorBitmaps();
        };
        // Keep the demo out of the first rendered frame when a local default is available.
        var startup = model ?? _settings.DefaultAvatar;
        _view.IsVisible = startup is null;
        Opened += async (_, _) =>
        {
            if (startup is null) Present(null, action);
            else _name.Text = "正在打开角色…";
            if (startup is not null || motion is not null)
                await OpenFilesAsync(new[] { startup, motion }.OfType<string>().ToArray(), action);
            if (_closed) return;
            if (_choices.Length == 0)
            {
                Present(null, action);
                Notify(model is null
                    ? "默认角色或动作无法打开，暂用内置示例。可在角色信息中更换默认角色。"
                    : "指定的角色或动作无法打开，暂用内置示例。", true);
            }
            _view.IsVisible = true;
            if (tour) PlayAll();
        };
    }

    private async void PickFile(bool animation)
    {
        if (_busy) return;
        if (!StorageProvider.CanOpen) { Notify("文件选择器不可用，请将本地文件拖入窗口。", true); return; }
        var kind = animation
            ? new FilePickerFileType("VRM / BVH 动作") { Patterns = ["*.vrma", "*.bvh"] }
            : new FilePickerFileType("角色文件") { Patterns = ["*.vrm", "*.glb", "*.gltf", "*.zip", "*.json"] };
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = animation ? "打开动作 (VRMA / BVH)" : "打开角色 (VRM / GLB / glTF / ZIP)", AllowMultiple = false, FileTypeFilter = [kind]
            });
            if (files.Count > 0 && !_closed) await OpenFilesAsync([files[0].TryGetLocalPath() ?? ""]);
        }
        catch (Exception) { if (!_closed) Notify("无法使用文件选择器，请将本地文件拖入窗口。", true); }
    }

    private void CancelPendingLoad()
    {
        if (!_busy) return;
        _loadCts?.Cancel();
        Notify("已取消加载。", seconds: 2);
    }

    private async Task OpenFilesAsync(string[] paths, CharacterAction? action = null)
    {
        if (_busy || _closed) return;
        HideActions();
        _busy = true;
        _open.IsEnabled = _motion.IsEnabled = false;
        _loadCts?.Dispose();
        _loadCts = new CancellationTokenSource();
        var ct = _loadCts.Token;
        try
        {
            var (model, motion) = Showcase.SelectFiles(paths);
            var currentDocument = _view.Runtime.Document;
            Notify(model is null ? "正在读取动作…（Esc 可取消）" : "正在读取角色…（Esc 可取消）");
            // Parse a model and its optional clip together before committing either to the UI.
            var (character, report, clip) = await Task.Run(() =>
            {
                ct.ThrowIfCancellationRequested();
                var (candidate, asset) = model is null ? (null, null) : Showcase.LoadModel(model);
                ct.ThrowIfCancellationRequested();
                var loaded = motion is null ? null : Showcase.LoadMotion(motion, candidate?.Runtime.Document ?? currentDocument);
                ct.ThrowIfCancellationRequested();
                return (candidate, asset, loaded);
            }, ct);
            if (_closed || ct.IsCancellationRequested) return;
            _toast.IsVisible = false;
            if (character is not null)
            {
                _originalDocumentBeforeMeshUtility = null;
                _originalReportBeforeMeshUtility = null;
                _view.LoadController(character, report);
                Present(clip, action);
            }
            else if (clip is not null)
            {
                Play(_external = clip);
                if (_inspector.IsVisible) RebuildMotionTab();
            }
        }
        catch (OperationCanceledException)
        {
            if (!_closed) Notify("已取消加载。", seconds: 2);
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

    private void Present(Motion? clip, CharacterAction? action)
    {
        var doc = _view.Runtime.Document;
        _name.Text = _view.IsPlaceholderAvatar ? "内置示例" : string.IsNullOrWhiteSpace(doc.Metadata.Title)
            ? Path.GetFileNameWithoutExtension(_view.LoadedAssetReport.ModelPath) : doc.Metadata.Title;
        Title = $"{_name.Text}  —  FuFuVrm 展示台";
        _choices = Showcase.Motions(_view.Controller);
        _external = clip;
        _framing = AvatarFramingMode.FullBody;
        _homeYaw = _view.Runtime.CurrentTurnYawDegrees;
        SetOrbit(false);
        _replayEntry = null;
        // A manifest may change root yaw after the pose's initial world matrices were built.
        _view.Runtime.Pose.EvaluateWorldMatrices();
        _subject = DisplayBounds.Measure(_view.Runtime.Pose);
        var selected = action is null ? null : _choices.FirstOrDefault(entry => entry.Action == action);
        _loop = selected is not null;
        Play(clip ?? selected ?? DefaultMotion, initial: true);
        Frame(_framing);
        if (action is { } requested && selected is null)
            Notify($"此角色不支持「{Showcase.Label(requested)}」，已显示{_current.Label}。", true);
        if (_inspector.IsVisible) RebuildInspector();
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

    private void SyncPlayback()
    {
        var visible = WindowState != WindowState.Minimized;
        _view.AutoSimulationStepping = _playing && visible;
        UpdateReadback();
        _play.Content = Icon(_playing ? Pause : ShowcaseStyle.Play, Brushes.White);
        Hint(_play, _playing ? "暂停  ·  空格" : "播放  ·  空格");
        if (!visible) SetOrbit(false);
    }

    private void TogglePlayback()
    {
        _playing = !_playing;
        if (!_playing) _view.Runtime.Locomotion.Stop();
        ReadPlayback();
        SyncPlayback();
    }

    private void Frame(AvatarFramingMode mode)
    {
        _framing = mode;
        // In close-ups let the image bleed behind the floating dock, not end at a hard crop above it.
        Grid.SetRowSpan(_stage, mode == AvatarFramingMode.FullBody ? 1 : 2);
        _actionPanel.Margin = new(12, 6, 12, mode == AvatarFramingMode.FullBody ? 6 : 82);
        _subject.Frame(_view.Camera, _view.Runtime.Pose, mode, Aspect);
        UpdateReadback();
        UpdateBackdrop();
        foreach (var (preset, button) in _frames)
        {
            button.Background = preset == mode ? _style.Selection : Brushes.Transparent;
            ((TextBlock)button.Content!).Foreground = preset == mode ? _style.Accent : _style.Muted;
        }
        _view.RequestRedraw();
    }

    private void UpdateBackdrop() => _backdrop.IsVisible = _stageBackdropMode == 0 && _framing == AvatarFramingMode.FullBody &&
        Math.Abs(_view.Camera.ZoomScale - 1f) < .01f && Math.Abs(_view.Camera.OrbitPitchDegrees) < 3f;

    private void ApplyStageBackdropMode(int mode)
    {
        _stageBackdropMode = Math.Clamp(mode, 0, 4);
        _stage.Background = _stageBackdropMode switch
        {
            1 => Brush.Parse("#0F141F"),
            2 => Brush.Parse("#00B140"),
            3 => Brush.Parse("#2E323C"),
            4 => Brush.Parse("#F5F6F8"),
            _ => Brushes.Transparent
        };
        UpdateBackdrop();
    }

    private void ToggleAllChrome()
    {
        _chromeHidden = !_chromeHidden;
        _header.IsVisible = !_chromeHidden && !_presenting;
        _dock.IsVisible = !_chromeHidden && !_presenting;
        if (_chromeHidden)
        {
            HideActions();
            _inspector.IsVisible = false;
            Notify("已隐藏全部界面（按 Tab 恢复）", seconds: 1.6);
        }
    }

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
        _rotate.Background = enabled ? _style.Selection : Brushes.Transparent;
        Hint(_rotate, enabled ? "停止环视" : "自动环视");
    }

    private void TogglePresentation()
    {
        HideActions();
        if (!_presenting) _previousWindowState = WindowState;
        _presenting = !_presenting;
        _header.IsVisible = _dock.IsVisible = !_presenting;
        WindowState = _presenting ? WindowState.FullScreen : _previousWindowState;
        if (_presenting) Notify("Esc 退出全屏", seconds: 1.6);
        else _toast.IsVisible = false;
    }

    private void ApplyPalette() => _style.Apply(this, _dock, _actionPanel, _backdrop, ActualThemeVariant == ThemeVariant.Dark, _inspector);

    private static string ThemeTitle(ViewerTheme theme) => theme switch
    {
        ViewerTheme.Light => "浅色",
        ViewerTheme.Dark => "深色",
        _ => "跟随系统"
    };

    private void SetTheme(ViewerTheme theme, bool persist = true)
    {
        RequestedThemeVariant = theme switch
        {
            ViewerTheme.Dark => ThemeVariant.Dark,
            ViewerTheme.Light => ThemeVariant.Light,
            _ => ThemeVariant.Default
        };
        ApplyPalette();
        _theme.Content = Icon(theme switch
        {
            ViewerTheme.Light => Sun,
            ViewerTheme.Dark => Moon,
            _ => ShowcaseStyle.Monitor
        }, _style.Ink);
        Hint(_theme, $"外观：{ThemeTitle(theme)}  ·  T 切换明暗");
        _settings = _settings with { Theme = theme };
        if (persist && !_settings.TrySave(ViewerPreferences.FilePath))
            Notify("无法保存外观，此次切换仅在当前窗口有效。", true);
    }

    private void ThemeMenu()
    {
        var menu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedRight };
        foreach (var theme in Enum.GetValues<ViewerTheme>())
        {
            var item = new MenuItem
            {
                Header = ThemeTitle(theme), IsChecked = _settings.Theme == theme, ToggleType = MenuItemToggleType.Radio
            };
            item.Click += (_, _) => SetTheme(theme);
            menu.Items.Add(item);
        }
        menu.ShowAt(_theme);
    }

    private void Details()
    {
        var doc = _view.Runtime.Document;
        var backend = _view.GetDiagnostics();
        var triangles = doc.Meshes.SelectMany(m => m.Primitives).Sum(p => p.Indices.Length / 3L);
        var details = new StackPanel { Spacing = 8, Width = 275 };
        details.Children.Add(_style.Label(_name.Text ?? "", 17, _style.Ink, FontWeight.SemiBold));
        if (!_view.IsPlaceholderAvatar)
        {
            details.Children.Add(_style.Label($"{Format}   ·   {doc.Metadata.Author}", 13, _style.Muted));
            details.Children.Add(_style.Label(Path.GetFileName(_view.LoadedAssetReport.ModelPath), 13, _style.Muted));
        }
        details.Children.Add(_style.Label($"{doc.HumanoidBones.Count} 人形骨   ·   {triangles:N0} 三角面   ·   {doc.Expressions.Count} 表情", 13));
        details.Children.Add(_style.Label($"{doc.Materials.Count} 材质   ·   {doc.Textures.Count} 纹理   ·   {backend.BackendKind}", 13));
        var styleRow = Row(4, _style.Label("着色：", 13, _style.Muted));
        for (var i = 0; i < RenderStyles.Length; i++)
        {
            var idx = i;
            var (label, _) = RenderStyles[i];
            var btn = new Button
            {
                Content = label,
                Padding = new Thickness(6, 2),
                FontSize = 11,
                Background = idx == _renderStyleIndex ? _style.Selection : Brushes.Transparent
            };
            btn.Click += (_, _) => SetRenderStyle(idx);
            styleRow.Children.Add(btn);
        }
        details.Children.Add(new ScrollViewer { Content = styleRow, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto });
        var flyout = new Flyout
        {
            Content = new ScrollViewer { Content = details, MaxHeight = Math.Max(180, ClientSize.Height - 110) },
            Placement = PlacementMode.BottomEdgeAlignedRight
        };
        var current = _view.IsPlaceholderAvatar ? null : _view.LoadedAssetReport.RequestedPath;
        var canPin = ViewerPreferences.IsLocalModel(current) && !string.Equals(current, _settings.DefaultAvatar,
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
        if (canPin || _settings.DefaultAvatar is not null)
        {
            var button = new Button
            {
                Content = canPin ? "将此角色设为启动默认" : "恢复内置示例为启动默认",
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center
            };
            button.Click += (_, _) =>
            {
                flyout.Hide();
                var updated = _settings with { DefaultAvatar = canPin ? current : null };
                if (!updated.TrySave(ViewerPreferences.FilePath)) { Notify("无法保存默认角色，请检查本机设置目录。", true); return; }
                _settings = updated;
                Notify(canPin ? "下次启动将打开此角色。" : "下次启动将显示内置示例。", seconds: 2);
            };
            details.Children.Add(button);
        }
        details.Children.Add(new Separator());
        details.Children.Add(_style.Label("右键旋转 / 中键平移 / 滚轮缩放", 13));
        details.Children.Add(_style.Label("M 动作面板    ← / → 切换    P 重播", 13));
        details.Children.Add(_style.Label("L 单次或循环    Esc 退出全屏或回待机", 13));
        details.Children.Add(_style.Label("空格 播放或暂停     1 / 2 / 3 取景", 13));
        details.Children.Add(_style.Label("W / S 前后走    A / D 转向    R 复位", 13));
        details.Children.Add(_style.Label("F2 调试面板    Tab 隐藏全部 UI", 13));
        details.Children.Add(_style.Label("V 切换着色    Ctrl+M VRMA / BVH", 13));
        details.Children.Add(_style.Label("F11 全屏展示    T 切换明暗", 13));
        flyout.ShowAt(_info);
    }

    private void Keys(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers == KeyModifiers.Control && e.Key is Key.O or Key.M)
        {
            PickFile(e.Key == Key.M);
            e.Handled = true;
            return;
        }
        if (FocusManager?.GetFocusedElement() is TextBox)
        {
            if (e.Key == Key.Escape)
            {
                Focus();
                e.Handled = true;
            }
            return;
        }
        if (_busy && e.Key == Key.Escape)
        {
            CancelPendingLoad();
            e.Handled = true;
            return;
        }
        if (e.KeyModifiers != KeyModifiers.None || _choices.Length == 0) return;
        var runtime = _view.Runtime;
        var gait = runtime.Locomotion;
        var yaw = runtime.CurrentTurnYawDegrees;
        switch (e.Key)
        {
            case Key.Tab when !_presenting: ToggleAllChrome(); break;
            case Key.F2 when !_presenting && !_chromeHidden: ToggleInspector(); break;
            case Key.F11: TogglePresentation(); break;
            case Key.T: SetTheme(ActualThemeVariant == ThemeVariant.Dark ? ViewerTheme.Light : ViewerTheme.Dark); break;
            case Key.V: SetRenderStyle((_renderStyleIndex + 1) % RenderStyles.Length); break;
            case Key.Space: TogglePlayback(); break;
            case Key.M when !_presenting: ToggleActions(); break;
            case Key.Left: Cycle(-1); break;
            case Key.Right: Cycle(1); break;
            case Key.P: Replay(); break;
            case Key.L: ToggleRepeat(); break;
            case Key.D1: Frame(AvatarFramingMode.FullBody); break;
            case Key.D2: Frame(AvatarFramingMode.UpperBody); break;
            case Key.D3: Frame(AvatarFramingMode.Bust); break;
            case Key.R: Reset(); break;
            case Key.I when !_presenting: Details(); break;
            case Key.W or Key.S or Key.A or Key.D when _view.Controller.Actions.Current == CharacterAction.Sit: break;
            case Key.W or Key.S or Key.A or Key.D when _playing:
                _heldMoveKeys.Add(e.Key);
                ApplyHeldMovement();
                break;
            case Key.Escape when _presenting: TogglePresentation(); break;
            case Key.Escape when _inspector.IsVisible: SetInspectorVisible(false); break;
            case Key.Escape:
                gait.Stop();
                _view.Controller.StopSpeech();
                Play(DefaultMotion);
                break;
            default: return;
        }
        e.Handled = true;
    }

    private void ApplyHeldMovement()
    {
        var gait = _view.Runtime.Locomotion;
        if (!_playing || _heldMoveKeys.Count == 0 || _view.Controller.Actions.Current == CharacterAction.Sit)
        {
            gait.Stop();
            return;
        }
        var z = (_heldMoveKeys.Contains(Key.W) ? 0.5f : 0f) - (_heldMoveKeys.Contains(Key.S) ? 0.5f : 0f);
        var turn = (_heldMoveKeys.Contains(Key.D) ? 45f : 0f) - (_heldMoveKeys.Contains(Key.A) ? 45f : 0f);
        gait.SetTarget(new Vector3(0f, 0f, z), _view.Runtime.CurrentTurnYawDegrees + turn);
    }

    private void SetRenderStyle(int index)
    {
        _renderStyleIndex = Math.Clamp(index, 0, RenderStyles.Length - 1);
        var (label, factory) = RenderStyles[_renderStyleIndex];
        var next = factory();
        next.GroundShadowEnabled = true;
        next.GroundShadowOpacity = .19f;
        _view.ShaderStyle = next;
        _view.RequestRedraw();
        Notify($"着色模式：{label}", seconds: 1.6);
    }

    private void Notify(string message, bool error = false, double seconds = 6)
    {
        _notice.Text = message;
        _toast.Background = error ? Brush.Parse("#852A46") : _style.Notice;
        _toast.IsVisible = true;
        _hideToast.Stop();
        _hideToast.Interval = TimeSpan.FromSeconds(seconds);
        _hideToast.Start();
    }
}

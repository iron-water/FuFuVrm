using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using FuFuVrm.Avalonia;
using static FuFuVrm.Preview.ShowcaseStyle;

namespace FuFuVrm.Preview;

internal sealed partial class PreviewWindow
{
    private readonly Button _repeat, _replay;
    private readonly Border _actionPanel = new()
    {
        Width = 312, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom,
        Padding = new(12, 8, 12, 12), CornerRadius = new(18), BorderThickness = new(1), IsVisible = false
    };
    private readonly Dictionary<Button, Motion> _tiles = [];
    private readonly Border _track = new() { Height = 3, VerticalAlignment = VerticalAlignment.Bottom, IsVisible = false };
    private readonly ScaleTransform _progress = new(0, 1);
    private readonly DispatcherTimer _readback = new() { Interval = TimeSpan.FromMilliseconds(32) };
    private Motion? _replayEntry;
    private bool _loop;

    private Motion DefaultMotion => _choices.FirstOrDefault(item => item.Action == CharacterAction.Idle) ?? Showcase.Original;
    private float Aspect => _view.Bounds.Height > 1 ? (float)(_view.Bounds.Width / _view.Bounds.Height) : 1f;

    private Button BuildMotionButton()
    {
        _track.Background = _style.Selection;
        _track.Child = new Border
        {
            Background = _style.Accent, RenderTransform = _progress, RenderTransformOrigin = RelativePoint.TopLeft
        };
        var caption = Row(4, _style.Label("动作", 13, _style.Accent, FontWeight.SemiBold), _selection, Icon(Up, _style.Muted, 14));
        return _style.ActionButton(new Grid { Height = 32, Children = { caption, _track } }, "动作面板  ·  M", ToggleActions);
    }

    private void ToggleActions()
    {
        if (_actionPanel.IsVisible) { HideActions(); return; }
        if (_busy || _choices.Length == 0) return;
        var title = _style.Label("动作", 15, _style.Ink, FontWeight.SemiBold);
        var close = _style.ActionButton(Icon(ClosePanel, _style.Muted, 16), "收起动作面板  ·  M", HideActions);
        var keys = _style.Label("← → 切换   P 重播   L 循环", 12, _style.Muted);
        Grid.SetColumn(keys, 1);
        Grid.SetColumn(close, 2);
        var header = new Grid { ColumnDefinitions = new("*,Auto,Auto"), Children = { title, keys, close } };
        var body = new StackPanel { Spacing = 5 };
        var grid = new UniformGrid { Columns = 4 };
        Button Tile(Motion entry, string? text = null)
        {
            var hint = entry.Action switch
            {
                CharacterAction.Sit => "坐下、停留后站起  ·  期间暂停行走",
                CharacterAction.Idle => "返回自然待机  ·  Esc",
                _ => entry.Label
            };
            var button = _style.ActionButton(_style.Label(text ?? entry.Label, 13), hint, () => Play(entry));
            button.Margin = new(1);
            button.Height = 34;
            button.HorizontalAlignment = HorizontalAlignment.Stretch;
            _tiles.Add(button, entry);
            return button;
        }

        foreach (var entry in _choices)
            if (entry.Action is not null and not CharacterAction.Idle) grid.Children.Add(Tile(entry));
        if (grid.Children.Count > 0)
        {
            body.Children.Add(grid);
            var tour = _style.ActionButton(Row(8, Icon(ShowcaseStyle.Play, _style.Accent, 14),
                _style.Label($"依次演示全部 {grid.Children.Count} 个动作", 13, _style.Accent, FontWeight.SemiBold)),
                "依次演示，结束后回到待机  ·  Esc 中断", PlayAll);
            tour.HorizontalAlignment = HorizontalAlignment.Stretch;
            tour.Background = _style.Selection;
            body.Children.Add(tour);
        }
        else body.Children.Add(_style.Label("当前角色没有可用的内置动作", 13, _style.Muted));
        var poses = new UniformGrid { Columns = 2 };
        if (DefaultMotion != Showcase.Original) poses.Children.Add(Tile(DefaultMotion, "自然待机  ·  Esc"));
        poses.Children.Add(Tile(Showcase.Original));
        body.Children.Add(poses);
        body.Children.Add(new Separator());
        var open = _style.ActionButton(Row(8, Icon(Folder, _style.Accent, 16), _style.Label("打开 VRMA…   Ctrl+M", 13, _style.Accent)),
            "打开 VRMA 动作文件  ·  Ctrl+M", () => { HideActions(); PickFile(true); });
        body.Children.Add(open);
        if (_external is not null) body.Children.Add(Tile(_external, "VRMA   ·   " + _external.Label));
        foreach (var slot in _choices.Where(item => item.Clip is not null))
            body.Children.Add(Tile(slot, "角色动作   ·   " + slot.Label));

        var scroll = new ScrollViewer { Content = body, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        Grid.SetRow(scroll, 1);
        _actionPanel.Child = new Grid { RowDefinitions = new("Auto,*"), Children = { header, scroll } };
        _actionPanel.IsVisible = true;
        HighlightTiles();
        _tiles.Keys.FirstOrDefault()?.Focus();
    }

    private void HighlightTiles()
    {
        foreach (var (button, entry) in _tiles)
        {
            var active = ReferenceEquals(entry, _current);
            button.Background = active ? _style.Selection : Brushes.Transparent;
            ((TextBlock)button.Content!).Foreground = active ? _style.Accent : _style.Ink;
        }
    }

    private void HideActions()
    {
        if (!_actionPanel.IsVisible) return;
        if (_actionPanel.IsKeyboardFocusWithin) _motion.Focus();
        _actionPanel.IsVisible = false;
        _actionPanel.Child = null;
        _tiles.Clear();
    }

    private void Play(Motion entry, bool initial = false)
    {
        HideActions();
        if (!Showcase.Start(_view.Controller, entry, _loop, initial))
        {
            Notify("当前角色不支持这个动作。", true);
            return;
        }
        if (entry != Showcase.Original && entry.Action != CharacterAction.Idle) _replayEntry = entry;
        _current = entry;
        _playing = entry != Showcase.Original;
        RefreshMotion();
        SyncPlayback();
        ReadPlayback();
        _view.RequestRedraw();
    }

    private void PlayAll()
    {
        var controller = _view.Controller;
        if (!Showcase.PlayAll(controller)) { Notify("当前角色没有可演示的内置动作。", true); return; }
        HideActions();
        _loop = false;
        _playing = true;
        _current = _replayEntry = _choices.First(item => item.Action == controller.Actions.Current);
        RefreshMotion();
        SyncPlayback();
        ReadPlayback();
        _view.RequestRedraw();
    }

    private void Cycle(int direction)
    {
        var actions = _choices.Where(entry => entry.Action is not null and not CharacterAction.Idle).ToArray();
        if (actions.Length == 0) return;
        var index = Array.IndexOf(actions, _replayEntry);
        if (index < 0 && direction < 0) index = 0;
        Play(actions[(index + direction + actions.Length) % actions.Length]);
    }

    private void Replay()
    {
        if (_replayEntry is not null) Play(_replayEntry);
    }

    private void ToggleRepeat()
    {
        if (!_repeat.IsEnabled) return;
        _loop = !_loop;
        if (_view.Controller.Actions.Current is not null and not CharacterAction.Idle)
            _view.Controller.Actions.SetRepeat(_loop);
        RefreshMotion();
    }

    private void RefreshMotion()
    {
        _selection.Text = _current.Label;
        Hint(_motion, $"动作面板  ·  M     当前为{_current.Label}");
        _replay.IsEnabled = _replayEntry is not null;
        Hint(_replay, _replayEntry is null ? "选择动作后可重播  ·  P" : $"重播{_replayEntry.Label}  ·  P");
        _track.IsVisible = _current.Action is not null and not CharacterAction.Idle;
        _repeat.IsEnabled = _current.Action.HasValue && _choices.Any(item => item.Action is not null and not CharacterAction.Idle);
        var looping = _current.Clip is not null || (_current.Action.HasValue && _loop);
        var touring = _view.Controller.Actions.SequenceRemaining > 0;
        var label = (TextBlock)_repeat.Content!;
        label.Text = _current == Showcase.Original ? "静态" : touring ? "连播" : looping ? "循环" : "单次";
        label.Foreground = looping ? _style.Accent : _style.Ink;
        _repeat.Background = looping ? _style.Selection : Brushes.Transparent;
        Hint(_repeat, _current switch
        {
            { Clip: not null } => "文件动作循环播放",
            { Action: null } => "原始姿态",
            _ when touring => "正在依次演示  ·  L 改为循环当前动作",
            _ when _loop => "内置动作循环播放  ·  L 切为单次",
            _ => "内置动作播完回待机  ·  L 切为循环"
        });
        HighlightTiles();
    }

    // Observe the controller only. The viewport owns simulation time, including pause and catch-up.
    private void UpdateReadback() => _readback.IsEnabled = _view.AutoSimulationStepping &&
        (_track.IsVisible || _framing != AvatarFramingMode.FullBody || _inspector.IsVisible);

    private void ReadPlayback()
    {
        var actions = _view.Controller.Actions;
        if (_track.IsVisible && actions.Current is { } current && _current.Action != current)
        {
            _current = _choices.First(item => item.Action == current);
            if (current != CharacterAction.Idle) _replayEntry = _current;
            RefreshMotion();
            UpdateReadback();
        }
        if (_track.IsVisible) _progress.ScaleX = actions.Progress;
        _subject.FollowHead(_view.Camera, _view.Runtime.Pose, _framing, Aspect);
        UpdateInspectorReadout();
    }
}

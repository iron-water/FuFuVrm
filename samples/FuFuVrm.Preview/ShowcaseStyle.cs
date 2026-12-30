using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Glyph = Avalonia.Controls.Shapes.Path;

namespace FuFuVrm.Preview;

/// <summary>Window-local brushes. Updating them leaves focus, camera, avatar and playback intact.</summary>
internal sealed class ShowcaseStyle
{
    internal readonly SolidColorBrush Ink = new();
    internal readonly SolidColorBrush Muted = new();
    internal readonly SolidColorBrush Accent = new();
    internal readonly SolidColorBrush Selection = new();
    internal readonly SolidColorBrush Notice = new();
    private readonly SolidColorBrush _line = new();
    private readonly SolidColorBrush _hover = new();
    private readonly SolidColorBrush _pressed = new();
    private readonly SolidColorBrush _primary = new();

    internal void Apply(Window window, Border dock, Border actions, StudioBackdrop studio, bool dark, Border? inspector = null)
    {
        Color Tone(string day, string night) => Color.Parse(dark ? night : day);
        Ink.Color = Tone("#21243A", "#F1F3FF");
        Muted.Color = Tone("#586079", "#BBC3DA");
        Accent.Color = Tone("#5346CD", "#C6BCFF");
        Selection.Color = Tone("#EAE8FF", "#403969");
        Notice.Color = Tone("#21243A", "#383F60");
        _line.Color = Tone("#D9DEEB", "#424964");
        _hover.Color = Tone("#E6E9F4", "#343D59");
        _pressed.Color = Tone("#DADDEE", "#454E6E");
        _primary.Color = Tone("#5346CD", "#6655D4");
        dock.Background = actions.Background = new SolidColorBrush(Tone("#F7FFFFFF", "#FA1C2236"));
        dock.BorderBrush = actions.BorderBrush = new SolidColorBrush(Tone("#FFFFFF", "#414966"));
        dock.BoxShadow = actions.BoxShadow = BoxShadows.Parse(dark ? "0 7 24 0 #50030813" : "0 5 20 0 #1925325C");
        if (inspector is not null)
        {
            inspector.Background = new SolidColorBrush(Tone("#F2FFFFFF", "#F2171D30"));
            inspector.BorderBrush = new SolidColorBrush(Tone("#D9DEEB", "#414966"));
            inspector.BoxShadow = BoxShadows.Parse(dark ? "0 8 28 0 #66030813" : "0 6 22 0 #1F25325C");
        }
        window.Background = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(.25, 1, RelativeUnit.Relative),
            GradientStops = [new(Tone("#F6F8FF", "#0D1120"), 0), new(Tone("#E1E6F7", "#191F38"), .62),
                new(Tone("#D7DBF0", "#101727"), 1)]
        };
        studio.Apply(dark);
    }

    // Stroke icons in a single 24-unit coordinate system; no icon font, images or web content.
    internal const string Folder = "M3 17V5Q3 4 4 4H9L12 7H19Q20 7 20 8V10 M3 18L6 10H22L19 19Q18.7 20 17.5 20H4Q2.3 20 3 18Z";
    internal const string Info = "M12 2.4A9.6 9.6 0 1 0 12.01 2.4Z M11 11H12V16H13 M12 7.6V7.9";
    internal const string Expand = "M3 9V4H8 M16 4H21V9 M21 15V20H16 M8 20H3V15";
    internal const string Rotate = "M6 9C2 10 1 12 2 14C4 18 15 19 20 16C24 13 22 10 17 9 M7 5L10 8L7 11 M12 13V5 M12 20V17";
    internal const string Reset = "M4 10A8.4 8.4 0 1 1 5 16 M4 4V10H10";
    internal const string Up = "M6 15L12 9L18 15";
    internal const string Replay = "M4 10A8.5 8.5 0 1 1 4 16 M4 4V10H10 M11 9L15 12L11 15Z";
    internal const string ClosePanel = "M6 6L18 18 M18 6L6 18";
    internal const string Play = "M6 3.5V20.5L20 12Z";
    internal const string Pause = "M6 4H10V20H6Z M14 4H18V20H14Z";

    internal const string Moon = "M20.7 14A9.2 9.2 0 0 1 10 3.3A9.2 9.2 0 1 0 20.7 14Z";
    internal const string Sun = "M12 7.5A4.5 4.5 0 1 0 12.01 7.5Z M12 1V4 M12 20V23 M1 12H4 M20 12H23 M4.2 4.2L6.3 6.3 M17.7 17.7L19.8 19.8 M4.2 19.8L6.3 17.7 M17.7 6.3L19.8 4.2";
    internal const string Monitor = "M4 4H20Q22 4 22 6V15Q22 17 20 17H4Q2 17 2 15V6Q2 4 4 4Z M12 17V21 M8 21H16";
    internal const string Sliders = "M4 6H20 M4 12H20 M4 18H20 M9 4V8 M15 10V14 M11 16V20";

    internal Control Mark() => new Viewbox
    {
        Width = 35, Height = 35,
        Child = new Canvas
        {
            Width = 36, Height = 36,
            Children =
            {
                new Glyph { Fill = Accent, Data = Geometry.Parse("M0 5H11L20 23L16 32H13Z") },
                new Glyph { Fill = Brush.Parse("#837AF3"), Data = Geometry.Parse("M14 5H35L20 32H14L25 12H17Z") }
            }
        }
    };

    internal static Control Icon(string figure, IBrush color, double size = 20) => new Viewbox
    {
        Width = size, Height = size, VerticalAlignment = VerticalAlignment.Center,
        Child = new Canvas
        {
            Width = 24, Height = 24,
            Children =
            {
                new Glyph
                {
                    Data = Geometry.Parse(figure), StrokeThickness = 1.85, StrokeLineCap = PenLineCap.Round,
                    StrokeJoin = PenLineJoin.Round, Fill = figure is Play or Pause ? color : null,
                    Stroke = figure is Play or Pause ? null : color
                }
            }
        }
    };

    internal TextBlock Label(string text, double size = 14, IBrush? brush = null, FontWeight? weight = null) => new()
    {
        Text = text, Foreground = brush ?? Ink, FontWeight = weight ?? FontWeight.Normal, FontSize = size,
        VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1
    };

    internal static StackPanel Row(double gap, params Control[] elements)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = gap, VerticalAlignment = VerticalAlignment.Center };
        foreach (var element in elements) panel.Children.Add(element);
        return panel;
    }

    internal Border Divider() => new()
    {
        Height = 21, Width = 1, Background = _line, Margin = new Thickness(5, 0), VerticalAlignment = VerticalAlignment.Center
    };

    internal static void Hint(Control control, string text)
    {
        ToolTip.SetTip(control, text);
        AutomationProperties.SetName(control, text);
    }

    internal Button ActionButton(Control child, string hint, Action click, bool primary = false)
    {
        var button = new Button
        {
            Content = child, Height = 38, MinWidth = 38, Padding = new Thickness(8, 0),
            CornerRadius = new CornerRadius(11), Background = primary ? _primary : Brushes.Transparent,
            BorderThickness = new Thickness(0), HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
        };
        button.Resources["ButtonBackgroundPointerOver"] = primary ? Brush.Parse("#493FB9") : _hover;
        button.Resources["ButtonBackgroundPressed"] = primary ? Brush.Parse("#372AA6") : _pressed;
        Hint(button, hint);
        button.Click += (_, _) => click();
        return button;
    }
}

/// <summary>A static studio sweep behind the viewport. It never advances the simulation.</summary>
internal sealed class StudioBackdrop : Control
{
    private readonly RadialGradientBrush _light = new();
    private readonly Pen _ring = new() { Thickness = 1.4 };
    private readonly Pen _registration = new() { Thickness = 1.4 };
    private readonly Pen _floor = new() { Thickness = 1 };
    private IBrush _platform = Brushes.Transparent;

    internal void Apply(bool dark)
    {
        _light.GradientStops = dark
            ? [new(Color.Parse("#CF44446F"), 0), new(Color.Parse("#9C2B3158"), .65), new(Color.Parse("#002B3158"), 1)]
            : [new(Color.Parse("#EAFFFFFF"), 0), new(Color.Parse("#91FFFFFF"), .65), new(Colors.Transparent, 1)];
        _ring.Brush = Brush.Parse(dark ? "#338F97D0" : "#39FFFFFF");
        _registration.Brush = Brush.Parse(dark ? "#8BA8B2F7" : "#637E83BA");
        _floor.Brush = Brush.Parse(dark ? "#668691D5" : "#86FFFFFF");
        _platform = Brush.Parse(dark ? "#307585D3" : "#48FFFFFF");
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        var w = Bounds.Width;
        var h = Bounds.Height;
        var centre = new Point(w * .5, h * .48);
        var r = Math.Min(w * .42, h * .414);
        context.DrawEllipse(_light, null, centre, r * 1.4, r * 1.15);
        if (r < 60) return;
        context.DrawEllipse(null, _ring, centre, r, r);
        for (var i = 0; i < 4; i++)
        {
            var unit = new Vector(Math.Cos(i * Math.PI / 2), Math.Sin(i * Math.PI / 2));
            context.DrawLine(_registration, centre + unit * (r - 4), centre + unit * (r + 4));
        }
        var floor = new Point(w * .5, h * .907);
        context.DrawEllipse(_platform, _floor, floor, r * .97, r * .132);
        context.DrawEllipse(null, _floor, floor, r * 1.10, r * .16);
    }
}

using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Glyph = Avalonia.Controls.Shapes.Path;

namespace FuFuVrm.Preview;

internal static class ShowcaseStyle
{
    internal static readonly IBrush Ink = Brush.Parse("#21243A");
    internal static readonly IBrush Muted = Brush.Parse("#586079");
    internal static readonly IBrush Accent = Brush.Parse("#5346CD");
    internal static readonly IBrush Selection = Brush.Parse("#EAE8FF");
    internal static readonly IBrush Line = Brush.Parse("#D9DEEB");

    // Stroke icons in a single 24-unit coordinate system; no icon font, images or web content.
    internal const string Folder = "M3 17V5Q3 4 4 4H9L12 7H19Q20 7 20 8V10 M3 18L6 10H22L19 19Q18.7 20 17.5 20H4Q2.3 20 3 18Z";
    internal const string Info = "M12 2.4A9.6 9.6 0 1 0 12.01 2.4Z M11 11H12V16H13 M12 7.6V7.9";
    internal const string Expand = "M3 9V4H8 M16 4H21V9 M21 15V20H16 M8 20H3V15";
    internal const string Rotate = "M6 9C2 10 1 12 2 14C4 18 15 19 20 16C24 13 22 10 17 9 M7 5L10 8L7 11 M12 13V5 M12 20V17";
    internal const string Reset = "M4 10A8.4 8.4 0 1 1 5 16 M4 4V10H10";
    internal const string Down = "M6 9L12 15L18 9";
    internal const string Play = "M6 3.5V20.5L20 12Z";
    internal const string Pause = "M6 4H10V20H6Z M14 4H18V20H14Z";

    internal static Control Mark() => new Viewbox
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

    internal static TextBlock Label(string text, double size = 14, IBrush? brush = null, FontWeight? weight = null) => new()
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

    internal static Border Divider() => new()
    {
        Height = 21, Width = 1, Background = Line, Margin = new Thickness(5, 0), VerticalAlignment = VerticalAlignment.Center
    };

    internal static void Hint(Control control, string text)
    {
        ToolTip.SetTip(control, text);
        AutomationProperties.SetName(control, text);
    }

    internal static Button ActionButton(Control child, string hint, Action click, bool primary = false)
    {
        var button = new Button
        {
            Content = child, Height = 38, MinWidth = 38, Padding = new Thickness(8, 0),
            CornerRadius = new CornerRadius(11), Background = primary ? Accent : Brushes.Transparent,
            BorderThickness = new Thickness(0), HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
        };
        button.Resources["ButtonBackgroundPointerOver"] = Brush.Parse(primary ? "#4539BC" : "#E6E9F4");
        button.Resources["ButtonBackgroundPressed"] = Brush.Parse(primary ? "#372AA6" : "#DADDEE");
        Hint(button, hint);
        button.Click += (_, _) => click();
        return button;
    }
}

/// <summary>A static studio sweep behind the viewport. It never advances the simulation.</summary>
internal sealed class StudioBackdrop : Control
{
    private readonly RadialGradientBrush _light = new()
    {
        GradientStops = [new(Color.Parse("#EAFFFFFF"), 0), new(Color.Parse("#91FFFFFF"), .65), new(Colors.Transparent, 1)]
    };
    private readonly Pen _ring = new(Brush.Parse("#39FFFFFF"), 1.4);
    private readonly Pen _registration = new(Brush.Parse("#637E83BA"), 1.4);
    private readonly Pen _floor = new(Brush.Parse("#86FFFFFF"), 1);
    private readonly IBrush _platform = Brush.Parse("#48FFFFFF");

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

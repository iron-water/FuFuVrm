using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using FuFuVrm.MToon;
using FuFuVrm.Textures;

namespace FuFuVrm.Preview;

/// <summary>
/// Standalone pop-out showcase mirroring UniVRM's <c>MToon10Showcase</c> (14 parameter categories × 4 variants),
/// rendered directly by <see cref="MToonShowcaseRenderer"/>.
/// </summary>
internal sealed class MToonShowcaseWindow : Window
{
    private readonly Image _image = new() { Stretch = Stretch.Uniform };
    private readonly StackPanel _legend = new() { Spacing = 4 };
    private WriteableBitmap? _bitmap;
    private MToonShowcaseImage? _lastShot;
    private float _uvPhase = 0.35f;

    public MToonShowcaseWindow()
    {
        Title = "MToon 1.0 参数对照墙 (14 项)";
        Width = 760;
        Height = 760;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var phaseSlider = new Slider { Minimum = 0, Maximum = 2, Value = _uvPhase, Width = 160 };
        var phaseLabel = new TextBlock { Text = "UV 相位: 0.35", VerticalAlignment = VerticalAlignment.Center, FontSize = 12 };
        phaseSlider.ValueChanged += (_, e) =>
        {
            _uvPhase = (float)e.NewValue;
            phaseLabel.Text = $"UV 相位: {_uvPhase:0.00}";
            RenderMatrix();
        };

        var saveBtn = new Button { Content = "保存 PNG…", Padding = new Thickness(12, 5), FontSize = 12 };
        saveBtn.Click += async (_, _) => await SavePngAsync();

        var topBar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 12,
            Margin = new Thickness(14, 10, 14, 8),
            Children =
            {
                new TextBlock { Text = "MToon10Showcase（14 类 × 4 档，基于 FuFuVrm.MToon CPU 参考着色）", FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center },
                phaseLabel,
                phaseSlider,
                saveBtn
            }
        };

        var contentGrid = new Grid
        {
            ColumnDefinitions = new("Auto,*"),
            Margin = new Thickness(14, 0, 14, 14),
            Children = { _legend, _image }
        };
        Grid.SetColumn(_image, 1);

        var scroller = new ScrollViewer { Content = contentGrid };
        Grid.SetRow(scroller, 1);
        Content = new Grid
        {
            RowDefinitions = new("Auto,*"),
            Children = { topBar, scroller }
        };

        Closed += (_, _) => { _bitmap?.Dispose(); _bitmap = null; };
        RenderMatrix();
    }

    private void RenderMatrix()
    {
        var shot = MToonShowcaseRenderer.Render(cellSize: 64, uvTimeSeconds: _uvPhase);
        _lastShot = shot;
        var wb = new WriteableBitmap(
            new PixelSize(shot.Width, shot.Height),
            new Vector(96, 96),
            PixelFormat.Bgra8888,
            AlphaFormat.Premul);
        using (var fb = wb.Lock())
        {
            Marshal.Copy(shot.BgraPixels, 0, fb.Address, shot.BgraPixels.Length);
        }

        _bitmap?.Dispose();
        _bitmap = wb;
        _image.Source = wb;
        _image.Width = shot.Width;
        _image.Height = shot.Height;

        if (_legend.Children.Count == 0)
        {
            foreach (var row in shot.Rows)
            {
                var panel = new StackPanel
                {
                    Height = shot.CellSize,
                    Width = 220,
                    Margin = new Thickness(0, 0, 10, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    Children =
                    {
                        new TextBlock { Text = row.Title, FontSize = 12, FontWeight = FontWeight.SemiBold },
                        new TextBlock { Text = string.Join(" · ", row.VariantLabels), FontSize = 10, Opacity = 0.72, TextWrapping = TextWrapping.Wrap }
                    }
                };
                _legend.Children.Add(panel);
            }
        }
    }

    private async Task SavePngAsync()
    {
        if (_lastShot is null || !StorageProvider.CanSave) return;
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "保存 MToon10Showcase 图像",
            SuggestedFileName = "mtoon10-showcase.png",
            DefaultExtension = "png",
            FileTypeChoices = [new FilePickerFileType("PNG 图像") { Patterns = ["*.png"] }]
        });
        if (file is null) return;
        var bgra = _lastShot.BgraPixels;
        var rgba = new byte[bgra.Length];
        for (var i = 0; i < bgra.Length; i += 4)
        {
            rgba[i + 0] = bgra[i + 2];
            rgba[i + 1] = bgra[i + 1];
            rgba[i + 2] = bgra[i + 0];
            rgba[i + 3] = bgra[i + 3];
        }
        var png = PngCodec.Encode(new TextureImage(_lastShot.Width, _lastShot.Height, rgba));
        await using var stream = await file.OpenWriteAsync();
        await stream.WriteAsync(png);
    }
}

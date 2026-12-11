using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;

namespace FuFuVrm.Preview;

internal sealed class PreviewApp : Application
{
    private readonly string? _initialVrmPath;

    public PreviewApp(string? initialVrmPath)
    {
        _initialVrmPath = initialVrmPath;
    }

    public override void Initialize()
    {
        RequestedThemeVariant = ThemeVariant.Dark;
        Styles.Add(new FluentTheme());
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.MainWindow = new PreviewWindow(_initialVrmPath);
        }
        base.OnFrameworkInitializationCompleted();
    }
}

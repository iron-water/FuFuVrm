using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;

namespace FuFuVrm.Preview;

internal sealed class PreviewApp(string? model, string? motion, bool driveWindow, CharacterAction? action, bool tour) : Application
{
    public override void Initialize()
    {
        RequestedThemeVariant = driveWindow ? ThemeVariant.Dark : ThemeVariant.Default;
        Styles.Add(new FluentTheme());
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.MainWindow = driveWindow ? new DriveWindow(model) : new PreviewWindow(model, motion, action, tour);
        }
        base.OnFrameworkInitializationCompleted();
    }
}

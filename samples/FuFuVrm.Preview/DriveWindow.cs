using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using FuFuVrm.Avalonia;

namespace FuFuVrm.Preview;

/// <summary>Redirected stdio drives the actual auto-stepped window, never a second copy of its pose.</summary>
internal sealed class DriveWindow : Window
{
    private readonly VrmCharacterView _view = new() { TrackPointerWithLookAt = false };
    private readonly CancellationTokenSource _closed = new();

    public DriveWindow(string? file)
    {
        Title = "FuFuVrm · Live input";
        Width = 640;
        Height = 720;
        Background = Brushes.Transparent;
        Content = _view;
        if (file is not null)
        {
            if (file.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) _view.LoadFromManifest(file);
            else _view.LoadAvatarFromFile(file);
        }
        Opened += (_, _) =>
        {
            _view.AutoFrame();
            var protocol = new AvatarDriveProtocol(_view.Controller);
            var token = _closed.Token;
            _ = Task.Run(() => ServeAsync(protocol, token));
        };
        Closed += (_, _) =>
        {
            _closed.Cancel();
            var drive = _view.Controller.Drive;
            drive.Disconnect(drive.Session, drive.Turn);
            _closed.Dispose();
        };
    }

    private async Task ServeAsync(AvatarDriveProtocol protocol, CancellationToken token)
    {
        try
        {
            await AvatarDriveProtocol.PumpAsync(Console.OpenStandardInput(), Console.Out,
                async bytes => await Dispatcher.UIThread.InvokeAsync(() => protocol.Handle(bytes.Span)), token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (IOException ex) { Console.Error.WriteLine(ex.Message); }
        finally
        {
            if (!token.IsCancellationRequested) Dispatcher.UIThread.Post(Close);
        }
    }
}

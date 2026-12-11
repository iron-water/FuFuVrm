using System.Numerics;
using Avalonia;
using FuFuVrm;
using FuFuVrm.Avalonia;
using SkiaSharp;

namespace FuFuVrm.Preview;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Any(a => a.Equals("--selftest-headless", StringComparison.OrdinalIgnoreCase)))
            return RunHeadlessSmokeTest();

        string? vrmPath = null;
        for (var i = 0; i < args.Length - 1; i++)
        {
            if (args[i].Equals("--vrm", StringComparison.OrdinalIgnoreCase))
                vrmPath = args[i + 1];
        }

        AppBuilder.Configure(() => new PreviewApp(vrmPath))
            .UsePlatformDetect()
            .LogToTrace()
            .StartWithClassicDesktopLifetime(args);
        return 0;
    }

    private static int RunHeadlessSmokeTest()
    {
        var doc = ProceduralAvatarBuilder.CreateCyberIdolTestAvatar();
        var runtime = new AvatarRuntime(doc);
        runtime.TargetTurnYawDegrees = 35f;
        runtime.LookAt.SetNormalizedTarget(0.5f, 0.2f, doc.LookAt);
        runtime.LeftArmReach.SetTarget(new Vector3(0.42f, 1.18f, 0.36f), 1f);

        for (var i = 0; i < 30; i++)
            runtime.Step(1f / 60f);

        var camera = new StageCamera();
        var style = ToonShaderStyle.CreatePopArtAnime();

        using var surface = SKSurface.Create(new SKImageInfo(640, 360, SKColorType.Rgba8888, SKAlphaType.Premul));
        if (surface is null) return 2;

        surface.Canvas.Clear(SKColors.Transparent);
        Fallback2DAvatarPainter.Draw(surface.Canvas, runtime, camera, style, 640, 360);

        using var snapshot = surface.Snapshot();
        using var bmp = SKBitmap.FromImage(snapshot);
        var nonTransparentPixels = 0;
        for (var y = 0; y < bmp.Height; y += 2)
        {
            for (var x = 0; x < bmp.Width; x += 2)
            {
                if (bmp.GetPixel(x, y).Alpha > 16)
                    nonTransparentPixels++;
            }
        }

        if (nonTransparentPixels < 200)
        {
            Console.Error.WriteLine($"Headless fallback render produced too few visible pixels ({nonTransparentPixels}).");
            return 3;
        }

        var wav = ElectroSynthAudio.GeneratePcmWav(SynthCue.EncoreChord);
        if (wav.Length <= 44)
        {
            Console.Error.WriteLine("Audio synthesizer produced empty WAV.");
            return 4;
        }

        Console.WriteLine(
            $"FuFuVrm headless smoke OK: nodes={doc.Nodes.Count}, chains={runtime.SpringBones.ChainCount}, " +
            $"skslAurora={PixelNeonStageCanvas.CanCompileAuroraShader()}, visibleSamples={nonTransparentPixels}, wavBytes={wav.Length}");
        return 0;
    }
}

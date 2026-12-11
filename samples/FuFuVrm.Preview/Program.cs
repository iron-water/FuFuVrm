using System.Numerics;
using Avalonia;
using FuFuVrm;
using FuFuVrm.Avalonia;
using FuFuVrm.Stage;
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
        var controller = new CharacterController(doc);
        controller.SetFacingYawDegrees(30f);
        controller.SetBaseMood(CharacterMood.Happy);
        controller.FeedSpeechText("Hello FUFU!");
        controller.LookAtNormalized(0.4f, 0.15f);
        controller.SetArmReach(ArmSide.Left, new Vector3(0.42f, 1.18f, 0.36f), 1f);
        controller.ApplyPhysicsImpulse(new Vector3(4f, 0f, 0f));

        for (var i = 0; i < 30; i++)
            controller.Step(1f / 60f);

        var camera = new StageCamera();
        camera.AutoFrame(controller.Runtime.Pose, AvatarFramingMode.FullBody, aspect: 640f / 360f);
        var style = ToonShaderStyle.CreatePopArtAnime();

        using var surface = SKSurface.Create(new SKImageInfo(640, 360, SKColorType.Rgba8888, SKAlphaType.Premul));
        if (surface is null) return 2;

        surface.Canvas.Clear(SKColors.Transparent);
        Fallback2DAvatarPainter.Draw(surface.Canvas, controller.Runtime, camera, style, 640, 360);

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
            $"FuFuVrm headless smoke OK: nodes={doc.Nodes.Count}, chains={controller.Runtime.SpringBones.ChainCount}, " +
            $"lipOpen={controller.LipSync.CurrentOpenness:F2}, skslAurora={PixelNeonStageCanvas.CanCompileAuroraShader()}, visibleSamples={nonTransparentPixels}, wavBytes={wav.Length}");
        return 0;
    }
}

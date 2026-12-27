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
        if (args.Contains("--drive-stdio"))
        {
            var index = Array.IndexOf(args, "--vrm");
            if (index == args.Length - 1) return 2;
            try
            {
                var controller = index < 0 ? new CharacterController(ProceduralAvatarBuilder.CreateCyberIdolTestAvatar()) :
                    args[index + 1].EndsWith(".json", StringComparison.OrdinalIgnoreCase)
                        ? CharacterController.LoadFromManifestStrict(args[index + 1])
                        : new CharacterController(VrmLoader.LoadFromFile(args[index + 1]));
                return AvatarDriveProtocol.Run(Console.OpenStandardInput(), Console.Out, controller);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or System.Text.Json.JsonException)
            {
                Console.Error.WriteLine(ex.Message);
                return 3;
            }
        }

        if (args.Any(a => a.Equals("--selftest-headless", StringComparison.OrdinalIgnoreCase)))
            return RunHeadlessSmokeTest();

        if (args.Any(a => a.Equals("--capture", StringComparison.OrdinalIgnoreCase)
            || a.StartsWith("--capture=", StringComparison.OrdinalIgnoreCase)))
            return CaptureCli.Run(args);

        if (args.Length > 0 && (args[0] is "--help" or "-h" or "/?"))
        {
            Console.WriteLine(CaptureCli.UsageText);
            return 0;
        }

        var driveWindow = args.Contains("--drive-window", StringComparer.OrdinalIgnoreCase);
        string? vrmPath = null, vrmaPath = null;
        for (var i = 0; i < args.Length; i++)
        {
            var hasPath = i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal);
            switch (args[i].ToLowerInvariant())
            {
                case "--drive-window": break;
                case "--vrm" when vrmPath is null && hasPath: vrmPath = args[++i]; break;
                case "--vrma" when !driveWindow && vrmaPath is null && hasPath: vrmaPath = args[++i]; break;
                case var file when !file.StartsWith('-') && vrmPath is null && !driveWindow: vrmPath = args[i]; break;
                default:
                    Console.Error.WriteLine(CaptureCli.UsageText);
                    return 2;
            }
        }
        try
        {
            return AppBuilder.Configure(() => new PreviewApp(vrmPath, vrmaPath, driveWindow))
                .UsePlatformDetect()
                .LogToTrace()
                .StartWithClassicDesktopLifetime(args);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or System.Text.Json.JsonException)
        {
            Console.Error.WriteLine(ex.Message);
            return 3;
        }
    }

    // Exercise the persisted format without reading or writing the desktop user's profile.
    private static bool CheckViewerPreferences()
    {
        var temp = Directory.CreateTempSubdirectory("FuFuVrm-viewer-");
        try
        {
            var file = Path.Combine(temp.FullName, "profile", "settings.json");
            if (ViewerPreferences.Load(file) != new ViewerPreferences()) return false;
            foreach (var (theme, name) in new[]
            {
                (ViewerTheme.System, "角色 1.VRM"), (ViewerTheme.Light, "avatar.glb"), (ViewerTheme.Dark, "cast.json")
            })
            {
                var settings = new ViewerPreferences(theme, Path.Combine(temp.FullName, name));
                if (!settings.TrySave(file) || ViewerPreferences.Load(file) != settings) return false;
            }
            var pinned = ViewerPreferences.Load(file);
            foreach (var invalid in new[] { "relative.vrm", "//host/share/model.vrm", @"\\host\share\model.vrm",
                Path.Combine(temp.FullName, "clip.vrma"), pinned.DefaultAvatar + "\0.vrm" })
            {
                if ((pinned with { DefaultAvatar = invalid }).TrySave(file) || ViewerPreferences.Load(file) != pinned) return false;
            }
            var cleared = pinned with { DefaultAvatar = null };
            if (!cleared.TrySave(file) || ViewerPreferences.Load(file) != new ViewerPreferences(ViewerTheme.Dark)) return false;
            File.WriteAllText(file, """{"Theme":"Light","DefaultAvatar":"relative.vrm"}""");
            if (ViewerPreferences.Load(file) != new ViewerPreferences(ViewerTheme.Light)) return false;
            File.WriteAllText(file, "{");
            return ViewerPreferences.Load(file) == new ViewerPreferences() && !pinned.TrySave(null);
        }
        finally { temp.Delete(recursive: true); }
    }

    private static int RunHeadlessSmokeTest()
    {
        if (!CheckViewerPreferences())
        {
            Console.Error.WriteLine("Viewer preference round-trip or fallback failed.");
            return 4;
        }
        var (model, motion) = Showcase.SelectFiles(["action.VRMA", "avatar.VRM"]);
        if (model != Path.GetFullPath("avatar.VRM") || motion != Path.GetFullPath("action.VRMA")) return 4;
        try { Showcase.SelectFiles(["one.vrm", "two.glb"]); return 4; }
        catch (InvalidDataException) { /* ambiguous selection must leave the last subject intact */ }
        if (Showcase.OpenError(new FileNotFoundException("private-path")).Contains("private-path")) return 4;
        var doc = ProceduralAvatarBuilder.CreateCyberIdolTestAvatar();
        var controller = new CharacterController(doc);
        var choices = Showcase.Motions(controller);
        if (choices.Length < 2 || choices[0].Clip?.Channels.Count != 4 || !choices.Contains(Showcase.Original)) return 4;
        Showcase.Start(controller, choices[0], 0);
        var pose = controller.Runtime.Pose;
        if (!pose.TryGetHumanoidWorldPosition(HumanoidBone.RightHand, out var low) ||
            !pose.TryGetHumanoidWorldPosition(HumanoidBone.RightUpperArm, out var shoulder) || low.Y >= shoulder.Y - .3f) return 4;
        pose.SetExpressionWeight("blink", 1);
        Showcase.Start(controller, Showcase.Original, 0);
        if (pose.GetExpressionWeight("blink") != 0 || controller.Runtime.ElapsedSeconds != 0) return 4;
        if (!pose.TryGetHumanoidWorldPosition(HumanoidBone.RightHand, out var restored) || restored.Y <= low.Y + .1f) return 4;
        Showcase.Start(controller, choices[0], 0);
        controller.SetFacingYawDegrees(30f);
        controller.SetBaseMood(CharacterMood.Happy);
        controller.FeedSpeechText("Hello avatar!");
        controller.LookAtNormalized(0.4f, 0.15f);
        controller.SetArmReach(ArmSide.Left, new Vector3(0.42f, 1.18f, 0.36f), 1f);
        controller.ApplyPhysicsImpulse(new Vector3(4f, 0f, 0f));

        for (var i = 0; i < 30; i++)
            controller.Step(1f / 60f);

        var camera = new StageCamera();
        var bounds = DisplayBounds.Measure(pose);
        bounds.Frame(camera, pose, AvatarFramingMode.Bust, 640f / 360f);
        var portraitDistance = camera.HomeDistance;
        bounds.Frame(camera, pose, AvatarFramingMode.FullBody, 640f / 360f);
        if (!(portraitDistance > 0 && portraitDistance < camera.HomeDistance)) return 4;
        foreach (var corner in new[] { bounds.Min, bounds.Max })
            if (!camera.TryProjectToScreen(corner, 640, 360, out var xy) || xy.X is < 0 or > 640 || xy.Y is < 0 or > 360)
                return 4;
        var style = ToonShaderStyle.CreateClassicCel();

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

        Console.WriteLine(
            $"FuFuVrm headless smoke OK: nodes={doc.Nodes.Count}, chains={controller.Runtime.SpringBones.ChainCount}, " +
            $"lipOpen={controller.LipSync.CurrentOpenness:F2}, visibleSamples={nonTransparentPixels}, stance=restored, framing=ok, preferences=ok");
        return 0;
    }
}

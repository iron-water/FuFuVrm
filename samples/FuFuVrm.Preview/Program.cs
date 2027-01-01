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
        if (args.Any(a => a.Equals("--action", StringComparison.OrdinalIgnoreCase) || a.StartsWith("--action=", StringComparison.OrdinalIgnoreCase))
            && args.Any(a => a.ToLowerInvariant() is "--drive-stdio" or "--drive-window" or "--selftest-headless" or "--capture"
                || a.StartsWith("--capture=", StringComparison.OrdinalIgnoreCase)))
        {
            Console.Error.WriteLine("--action is available only in the interactive viewer.");
            return 2;
        }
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

        if (ParseViewer(args) is not { } launch)
        {
            Console.Error.WriteLine(CaptureCli.UsageText);
            return 2;
        }
        try
        {
            return AppBuilder.Configure(() => new PreviewApp(launch.Model, launch.Motion, launch.DriveWindow, launch.Action, launch.Tour))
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

    private readonly record struct ViewerLaunch(string? Model, string? Motion, bool DriveWindow, CharacterAction? Action, bool Tour);

    private static ViewerLaunch? ParseViewer(string[] args)
    {
        var drive = args.Contains("--drive-window", StringComparer.OrdinalIgnoreCase);
        string? model = null, motion = null;
        CharacterAction? action = null;
        bool tour = false;
        for (var i = 0; i < args.Length; i++)
        {
            var hasValue = i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal);
            switch (args[i].ToLowerInvariant())
            {
                case "--drive-window": break;
                case "--vrm" when model is null && hasValue: model = args[++i]; break;
                case "--vrma" when !drive && !tour && action is null && motion is null && hasValue: motion = args[++i]; break;
                case "--action" when !drive && !tour && action is null && motion is null && hasValue:
                    var name = args[++i];
                    if (name.Equals("all", StringComparison.OrdinalIgnoreCase)) { tour = true; break; }
                    foreach (var candidate in Enum.GetValues<CharacterAction>())
                        if (candidate.ToString().Equals(name, StringComparison.OrdinalIgnoreCase) || Showcase.Label(candidate) == name)
                            action = candidate;
                    if (action is null) return null;
                    break;
                case var file when !file.StartsWith('-') && model is null && !drive: model = args[i]; break;
                default: return null;
            }
        }
        return new ViewerLaunch(model, motion, drive, action, tour);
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

    private static bool CheckViewerActions(VrmDocument document)
    {
        if (ParseViewer(["--action", "sHaKeHeAd", "avatar.vrm"]) is not { Action: CharacterAction.ShakeHead, Model: "avatar.vrm" } ||
            ParseViewer(["--action", "挥手"])?.Action != CharacterAction.Wave ||
            ParseViewer(["--action", "all"]) is not { Tour: true, Action: null } ||
            ParseViewer(["--action", "all", "--vrma", "a.vrma"]) is not null ||
            ParseViewer(["--action", "1"]) is not null || ParseViewer(["--action"]) is not null ||
            ParseViewer(["--action", "wave", "--vrma", "a.vrma"]) is not null ||
            ParseViewer(["--vrma", "a.vrma", "--action", "wave"]) is not null ||
            ParseViewer(["--drive-window", "--action", "wave"]) is not null) return false;

        var prop = new CharacterController(new VrmDocument
        {
            Metadata = document.Metadata, Nodes = [new VrmNode()], RootNodeIndices = [0],
            Meshes = [], Skins = [], Materials = [], Textures = [], HumanoidBones = new Dictionary<HumanoidBone, int>(),
            Expressions = new Dictionary<string, VrmExpression>(), Colliders = [], SpringBoneChains = []
        });
        if (Showcase.PlayAll(prop) || Showcase.Motions(prop) is not [var only] || only != Showcase.Original ||
            !Showcase.Start(prop, only, initial: true) || prop.Actions.Current is not null) return false;

        var controller = new CharacterController(document);
        var pose = controller.Runtime.Pose;
        var actions = controller.Actions;
        var choices = Showcase.Motions(controller);
        if (!choices.Where(c => c.Action.HasValue).Select(c => c.Action!.Value).SequenceEqual(actions.Available) ||
            !choices.Contains(Showcase.Original) || !choices.Any(c => c.Action == CharacterAction.Sit)) return false;
        var bounds = DisplayBounds.Measure(pose);
        var full = new StageCamera();
        var bust = new StageCamera();
        const float aspect = 640f / 360f;
        bounds.Frame(full, pose, AvatarFramingMode.FullBody, aspect);
        bounds.Frame(bust, pose, AvatarFramingMode.Bust, aspect);
        bust.Orbit(12, 3);
        bust.ZoomByFactor(.95f);
        bool Visible(StageCamera camera, HumanoidBone bone) => pose.TryGetHumanoidWorldPosition(bone, out var point) &&
            camera.TryProjectToScreen(point, 640, 360, out var xy) && xy.X is > 1 and < 639 && xy.Y is > 1 and < 359;

        var wave = choices.First(c => c.Action == CharacterAction.Wave);
        if (!Showcase.Start(controller, wave, repeat: true, initial: true) || !actions.IsLooping) return false;
        controller.Step(1f / 60f);
        if (actions.Progress <= 0 || !Showcase.Start(controller, wave) || actions.Progress != 0 || actions.IsLooping) return false;
        controller.RegisterClipSlot("sample", controller.MotionMixer.ActiveBaseClip!);
        var slot = Showcase.Motions(controller).Single(c => c.Label == "sample");
        if (!Showcase.Start(controller, slot) || actions.Current is not null || controller.Runtime.EnableAutoBlink) return false;
        foreach (var action in new[] { CharacterAction.Cheer, CharacterAction.Stretch, CharacterAction.Bow, CharacterAction.Sit })
        {
            if (action == CharacterAction.Sit) controller.Runtime.Locomotion.SetTarget(new(0, 0, .5f), 0);
            if (!Showcase.Start(controller, choices.First(c => c.Action == action)) || controller.Runtime.Locomotion.IsEnabled) return false;
            var frames = (int)Math.Ceiling(actions.DurationSeconds * 30) + 2;
            for (var i = 0; i < frames; i++)
            {
                controller.Step(1f / 30f);
                bounds.FollowHead(bust, pose, AvatarFramingMode.Bust, aspect);
                if (!Visible(full, HumanoidBone.LeftHand) || !Visible(full, HumanoidBone.RightHand) || !Visible(bust, HumanoidBone.Head))
                    return false;
            }
            if (actions.Current != CharacterAction.Idle || !actions.IsLooping || !controller.Runtime.EnableAutoBlink) return false;
        }
        if (!Showcase.PlayAll(controller) || actions.SequenceRemaining != actions.Available.Count - 1) return false;
        pose.RootPosition = new Vector3(.2f, 0, .1f);
        controller.SetFacingYawDegrees(15, immediate: true);
        var time = controller.Runtime.ElapsedSeconds;
        return Showcase.Start(controller, wave) && actions.SequenceRemaining == 0 && controller.Runtime.ElapsedSeconds == time &&
            pose.RootPosition == new Vector3(.2f, 0, .1f) && Math.Abs(controller.Runtime.CurrentTurnYawDegrees - 15) < .001f &&
            Math.Abs(bust.ZoomScale - .95f) < .001f && Math.Abs(bust.OrbitYawDegrees - 12) < .01f;
    }

    private static bool CheckViewerInspector(VrmDocument doc)
    {
        // Thumbnail decoding must safely return null when absent or out of range.
        if (PreviewWindow.DecodeThumbnail(doc) is not null) return false;

        var ctrl = new CharacterController(doc);
        ctrl.Expressions.SetManualOverride("happy", 0.65f);
        if (MathF.Abs(ctrl.Expressions.GetManualOverride("happy") - 0.65f) > 1e-4f) return false;
        ctrl.Expressions.ClearManualOverrides();
        if (ctrl.Expressions.GetManualOverride("happy") != 0f) return false;

        // AutoEmotions & AutoLipSync (AIUEO) cycling + runtime expression rule override
        ctrl.Expressions.EnableAutoEmotions = true;
        ctrl.Expressions.EnableAutoLipSync = true;
        for (var i = 0; i < 45; i++) ctrl.Step(1f / 30f);
        if (ctrl.Runtime.Pose.GetResolvedExpressionWeight("happy") <= 0.1f) return false;
        ctrl.Expressions.EnableAutoEmotions = false;
        ctrl.Expressions.EnableAutoLipSync = false;

        ctrl.Runtime.Pose.SetExpressionRuleOverride("happy", new ExpressionRuleOverride(true, VrmExpressionOverride.Block, VrmExpressionOverride.None, VrmExpressionOverride.None));
        ctrl.Runtime.Pose.SetExpressionWeight("happy", 0.6f);
        ctrl.Runtime.Pose.SetExpressionWeight("blink", 1f);
        if (ctrl.Runtime.Pose.GetResolvedExpressionWeight("happy") < 0.99f || ctrl.Runtime.Pose.GetResolvedExpressionWeight("blink") > 0.01f) return false;
        ctrl.Runtime.Pose.ClearExpressionRuleOverrides();
        ctrl.Runtime.Pose.ClearExpressions();

        // T-Pose, PastePose round-trip, Cloth, Reconstruct, Material override, Validator, Exporter, MeshUtility, Showcase
        var poseJson = VrmPoseSerializer.ExportPoseJson(ctrl.Runtime.Pose);
        var pastedClip = VrmPoseSerializer.ParsePoseClip(poseJson);
        if (pastedClip.Channels.Count == 0) return false;

        ctrl.Runtime.Cloth.Enabled = true;
        ctrl.Runtime.Cloth.Reset(ctrl.Runtime.Pose);
        ctrl.Step(1f / 60f);
        if (!ctrl.Runtime.Cloth.IsInitialized) return false;
        ctrl.Runtime.Cloth.Enabled = false;

        var springCtrl = new CharacterController(doc);
        var tail = doc.SpringBoneChains.First(c => c.Name == "TwinTailLeft");
        var tipIdx = tail.JointNodeIndices[^1];
        springCtrl.Runtime.AmbientWind = Vector3.Zero;
        springCtrl.Runtime.EnableSubtleBreathing = false;
        springCtrl.Runtime.EnableSpringBones = false;
        var restTip = springCtrl.Runtime.Pose.GetNodeWorldPosition(tipIdx);
        springCtrl.Runtime.ConstantExternalForce = new Vector3(12f, 0f, 0f);
        for (var i = 0; i < 15; i++) springCtrl.Step(1f / 60f);
        var disabledTip = springCtrl.Runtime.Pose.GetNodeWorldPosition(tipIdx);
        if (Vector3.Distance(restTip, disabledTip) > 1e-4f) return false;

        springCtrl.Runtime.EnableSpringBones = true;
        springCtrl.Runtime.SpringBones.Reconstruct(springCtrl.Runtime.Pose);
        for (var i = 0; i < 30; i++) springCtrl.Step(1f / 60f);
        var blownTip = springCtrl.Runtime.Pose.GetNodeWorldPosition(tipIdx);
        if (blownTip.X <= restTip.X + 0.02f) return false;

        var report = VrmValidator.Validate(doc);
        if (!report.IsValid || report.ArKit52.TotalCount != 52) return false;

        var exported = FuFuVrm.Export.VrmDocumentExporter.Export(doc, ctrl.Runtime.Pose);
        if (!exported.IsRoundTripClean || exported.GlbBytes.Length < 1024) return false;

        var combined = MeshUtility.CombineMeshes(doc);
        if (combined.After.MeshCount < 1) return false;

        var showcase = FuFuVrm.MToon.MToonShowcaseRenderer.Render(cellSize: 32);
        if (showcase.Rows.Count != 14 || showcase.BgraPixels.Length != showcase.Width * showcase.Height * 4) return false;

        var (mZip, mBvh) = Showcase.SelectFiles(["avatar.zip", "walk.bvh"]);
        if (mZip is null || mBvh is null) return false;

        return true;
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
        if (!CheckViewerInspector(doc))
        {
            Console.Error.WriteLine("Viewer inspector hooks (spring toggle, external force, manual override, thumbnail fallback) failed.");
            return 4;
        }
        if (!CheckViewerActions(doc))
        {
            Console.Error.WriteLine("Viewer action selection, playback or framing failed.");
            return 4;
        }
        var controller = new CharacterController(doc);
        var idle = Showcase.Motions(controller).First(c => c.Action == CharacterAction.Idle);
        if (!Showcase.Start(controller, idle, initial: true) || !controller.Runtime.EnableSubtleBreathing) return 4;
        var pose = controller.Runtime.Pose;
        if (!pose.TryGetHumanoidWorldPosition(HumanoidBone.RightHand, out var low) ||
            !pose.TryGetHumanoidWorldPosition(HumanoidBone.RightUpperArm, out var shoulder) || low.Y >= shoulder.Y - .3f) return 4;
        pose.SetExpressionWeight("blink", 1);
        Showcase.Start(controller, Showcase.Original);
        if (controller.Actions.Current is not null || pose.GetExpressionWeight("blink") != 0 || controller.Runtime.ElapsedSeconds != 0) return 4;
        if (!pose.TryGetHumanoidWorldPosition(HumanoidBone.RightHand, out var restored) || restored.Y <= low.Y + .1f) return 4;
        Showcase.Start(controller, idle);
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
            $"lipOpen={controller.LipSync.CurrentOpenness:F2}, visibleSamples={nonTransparentPixels}, stance=restored, framing=ok, preferences=ok, actions=ok");
        return 0;
    }
}

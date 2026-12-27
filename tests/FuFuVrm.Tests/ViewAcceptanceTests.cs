using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FuFuVrm;
using FuFuVrm.Avalonia;

internal static class ViewAcceptanceTests
{
    // Registered by the main test runner through ViewAcceptanceTests.Run().
    public static void Run()
    {
        StageCamera_OrbitZoomClampAndReset();
        ViewSimulationDriver_FixedClockPauseAndDriveModes();
        View_ExternalSteppingPauseCameraAndDiagnostics();
        View_LoadFailuresAndStrictManifestProvenance();
    }

    private static void StageCamera_OrbitZoomClampAndReset()
    {
        var camera = new StageCamera();
        Assert(!camera.IsViewModified, "A new camera should be at its home view.");
        Assert(!camera.ResetView(), "ResetView at the home view should report no change.");

        var pose = new AvatarPose(ProceduralAvatarBuilder.CreateCyberIdolTestAvatar());
        camera.AutoFrame(pose, AvatarFramingMode.FullBody, aspect: 1f);
        var homeEye = camera.Eye;
        var homeTarget = camera.Target;
        Assert(Vector3.Distance(homeEye, camera.HomeEye) < 1e-5f, "AutoFrame should capture HomeEye.");
        Assert(Vector3.Distance(homeTarget, camera.HomeTarget) < 1e-5f, "AutoFrame should capture HomeTarget.");
        var homeDistance = camera.DistanceToTarget;

        Assert(camera.Orbit(30f, 15f), "Orbit should move the camera.");
        Assert(Vector3.Distance(camera.Target, homeTarget) < 1e-5f, "Orbit must keep the pivot target fixed.");
        AssertNear(camera.DistanceToTarget, homeDistance, 1e-3f, "Orbit distance preservation");
        AssertNear(camera.OrbitYawDegrees, 30f, 0.05f, "Orbit yaw readout");
        AssertNear(camera.OrbitPitchDegrees, 15f, 0.05f, "Orbit pitch readout");
        AssertNear(camera.ZoomScale, 1f, 1e-3f, "Orbit must not change zoom scale");
        Assert(camera.IsViewModified, "Orbited camera must report modified.");

        // Pitch is clamped even for an extreme request.
        Assert(camera.Orbit(0f, 1000f), "Large pitch request should clamp instead of exploding.");
        var offset = camera.Eye - camera.Target;
        var pitchDeg = MathF.Asin(Math.Clamp(offset.Y / offset.Length(), -1f, 1f)) * VrmMath.RadToDeg;
        Assert(pitchDeg <= StageCamera.MaxOrbitPitchDegrees + 0.05f, $"Orbit pitch exceeded max clamp: {pitchDeg}.");
        Assert(pitchDeg >= StageCamera.MinOrbitPitchDegrees - 0.05f, $"Orbit pitch below min clamp: {pitchDeg}.");
        Assert(camera.Orbit(0f, -1000f), "Large negative pitch request should clamp.");
        offset = camera.Eye - camera.Target;
        pitchDeg = MathF.Asin(Math.Clamp(offset.Y / offset.Length(), -1f, 1f)) * VrmMath.RadToDeg;
        Assert(pitchDeg >= StageCamera.MinOrbitPitchDegrees - 0.05f, $"Orbit pitch fell below min clamp: {pitchDeg}.");

        Assert(!camera.Orbit(float.NaN, 0f), "NaN orbit must be rejected.");
        Assert(!camera.ZoomByFactor(float.NaN) && !camera.ZoomByFactor(0f) && !camera.ZoomByFactor(-1f), "Invalid zoom factors must be rejected.");

        Assert(camera.ResetView(), "ResetView after orbit must report a change.");
        Assert(Vector3.Distance(camera.Eye, homeEye) < 1e-5f && Vector3.Distance(camera.Target, homeTarget) < 1e-5f, "ResetView must restore exact home Eye/Target.");
        Assert(!camera.IsViewModified, "Reset camera must not be marked modified.");
        AssertNear(camera.OrbitYawDegrees, 0f, 1e-3f, "Reset orbit yaw");
        AssertNear(camera.OrbitPitchDegrees, 0f, 1e-3f, "Reset orbit pitch");
        AssertNear(camera.ZoomScale, 1f, 1e-4f, "Reset zoom scale");

        Assert(camera.ZoomByFactor(0.5f), "ZoomByFactor(0.5) should zoom in.");
        AssertNear(camera.DistanceToTarget, homeDistance * 0.5f, 1e-3f, "Zoom in distance");
        AssertNear(camera.ZoomScale, 0.5f, 1e-3f, "Zoom scale");
        Assert(camera.ZoomByFactor(10000f), "Extreme zoom out should clamp to max.");
        AssertNear(camera.DistanceToTarget, StageCamera.MaxZoomDistance, 1e-3f, "Max zoom clamp");
        Assert(camera.ZoomByFactor(1e-6f), "Extreme zoom in should clamp to min.");
        AssertNear(camera.DistanceToTarget, StageCamera.MinZoomDistance, 1e-3f, "Min zoom clamp");
        camera.ResetView();

        var customEye = new Vector3(0.5f, 1.6f, 3.0f);
        var customTarget = new Vector3(0f, 1.2f, 0f);
        Assert(camera.SetView(customEye, customTarget), "SetView should accept finite values.");
        Assert(Vector3.Distance(camera.HomeEye, customEye) < 1e-5f && Vector3.Distance(camera.HomeTarget, customTarget) < 1e-5f, "SetView should capture home.");
        Assert(!camera.SetView(new Vector3(float.NaN, 0f, 0f), customTarget), "SetView must reject non-finite eye.");
        Assert(Vector3.Distance(camera.Eye, customEye) < 1e-5f, "Rejected SetView must not modify Eye.");

        var snapshot = camera.Snapshot();
        Assert(snapshot.Eye == camera.Eye && snapshot.Target == camera.Target, "Snapshot must mirror live camera values.");
        Assert(snapshot.FieldOfViewDegrees > 0f && snapshot.NearPlane > 0f && snapshot.FarPlane > snapshot.NearPlane, "Snapshot lens values invalid.");
    }

    private static void ViewSimulationDriver_FixedClockPauseAndDriveModes()
    {
        var driver = new ViewSimulationDriver();
        AssertNear(driver.StepSeconds, 1f / 60f, 1e-6f, "Default fixed step");
        Assert(driver.MaxCatchUpSteps == AvatarSimulationClock.DefaultMaxCatchUpSteps, "Default catch-up budget");
        Assert(driver.Stats.AutoStepping && !driver.Stats.Paused, "Driver should default to auto stepping and not paused.");

        var dts = new List<float>();
        for (var frame = 0; frame < 30; frame++)
        {
            var advance = driver.AdvanceAuto(1f / 30f, dts.Add);
            Assert(advance.Accepted && advance.Rejection == ViewAdvanceRejection.None, "Auto advance at 30 Hz should be accepted.");
        }
        Assert(dts.Count == 60, $"30 Hz over one second should produce 60 fixed steps, got {dts.Count}.");
        Assert(dts.All(dt => MathF.Abs(dt - 1f / 60f) < 1e-7f), "All fixed callbacks must receive the 60 Hz step.");
        Assert(driver.Stats.FixedSteps == 60, "Fixed step counter mismatch.");
        AssertNear((float)driver.Stats.SimulatedSeconds, 1f, 1e-4f, "Simulated seconds after one second");
        Assert(driver.Stats.DroppedSeconds == 0d, "Normal 30 Hz injection must not drop time.");

        // 144 Hz injection should also equal 60 fixed steps per second.
        var driver144 = new ViewSimulationDriver();
        for (var frame = 0; frame < 144; frame++)
        {
            var advance = driver144.AdvanceAuto(1f / 144f, _ => { });
            Assert(advance.Accepted, "144 Hz auto advance must be accepted.");
        }
        Assert(driver144.Stats.FixedSteps == 60, $"144 Hz over one second should produce 60 fixed steps, got {driver144.Stats.FixedSteps}.");
        Assert(driver144.Stats.DroppedSeconds == 0d, "144 Hz injection must not drop time.");

        // External advance is rejected while auto stepping is enabled (prevents double stepping).
        var rejectedExternal = driver.AdvanceExternal(1f / 60f, dts.Add);
        Assert(!rejectedExternal.Accepted && rejectedExternal.Rejection == ViewAdvanceRejection.AutoSteppingEnabled && rejectedExternal.Steps == 0,
            "External advance must be rejected while auto stepping is active.");
        Assert(driver.Stats.RejectedExternalAdvances == 1, "Rejected external advance should be counted.");

        // Pending remainder is discarded on pause and resume (no catch-up burst across a pause).
        var partial = driver.AdvanceAuto(0.01f, dts.Add);
        Assert(partial.Steps == 0 && partial.AccumulatorSeconds > 0f, "Partial frame should remain pending.");
        var clearedBefore = driver.Stats.ClearedBacklogSeconds;
        driver.Paused = true;
        Assert(driver.Stats.ClearedBacklogSeconds > clearedBefore, "Pausing should clear and record pending backlog.");
        AssertNear(driver.AccumulatorSeconds, 0f, 1e-6f, "Paused accumulator");
        var pausedAuto = driver.AdvanceAuto(1f / 60f, dts.Add);
        Assert(!pausedAuto.Accepted && pausedAuto.Rejection == ViewAdvanceRejection.Paused, "Auto advance must be rejected while paused.");
        Assert(driver.Stats.SuppressedAutoAdvances >= 1, "Suppressed auto advances should be counted.");

        driver.AutoStepping = false;
        AssertNear(driver.AccumulatorSeconds, 0f, 1e-6f, "Mode switch clears backlog");
        var pausedExternal = driver.AdvanceExternal(1f / 60f, dts.Add);
        Assert(!pausedExternal.Accepted && pausedExternal.Rejection == ViewAdvanceRejection.Paused, "External advance must be rejected while paused.");

        driver.Paused = false;
        var external = driver.AdvanceExternal(1f / 60f, dts.Add);
        Assert(external.Accepted && external.Steps == 1, "External advance should step once after resume in external mode.");
        var autoWhileManual = driver.AdvanceAuto(1f / 60f, dts.Add);
        Assert(!autoWhileManual.Accepted && autoWhileManual.Rejection == ViewAdvanceRejection.ManualSteppingEnabled,
            "Auto advance must be rejected while external stepping is active.");

        // Catch-up budget is bounded and dropped time is reported.
        var burst = driver.AdvanceExternal(0.5f, dts.Add);
        Assert(burst.Accepted && burst.Steps == 4, $"Burst advance must respect the 4-step budget, got {burst.Steps}.");
        AssertNear(burst.DroppedSeconds, 26f / 60f, 1e-4f, "Burst dropped seconds");
        Assert(driver.Stats.DroppedSeconds > 0.4d, "Dropped telemetry must accumulate.");
        Assert(driver.Stats.MaxStepsInOneAdvance == 4, "Max steps per advance telemetry");

        var stepsBeforeInvalid = driver.Stats.FixedSteps;
        var nanAdvance = driver.AdvanceExternal(float.NaN, dts.Add);
        Assert(!nanAdvance.Accepted && nanAdvance.Rejection == ViewAdvanceRejection.InvalidElapsed, "NaN elapsed must be rejected.");
        var negativeAdvance = driver.AdvanceExternal(-0.1f, dts.Add);
        Assert(!negativeAdvance.Accepted && negativeAdvance.Rejection == ViewAdvanceRejection.InvalidElapsed, "Negative elapsed must be rejected.");
        Assert(driver.Stats.FixedSteps == stepsBeforeInvalid, "Rejected advances must not step simulation.");

        driver.AutoStepping = true;
        var autoAgain = driver.AdvanceAuto(1f / 60f, dts.Add);
        Assert(autoAgain.Accepted && autoAgain.Steps == 1, "Switching back to auto should clear backlog and accept auto advance.");
        Assert(driver.Stats.AutoStepping && !driver.Stats.Paused, "Driver mode flags mismatch.");
    }

    private static void View_ExternalSteppingPauseCameraAndDiagnostics()
    {
        var view = new VrmCharacterView { TrackPointerWithLookAt = false };
        Assert(view.LoadedAssetReport.Succeeded && view.LoadedAssetReport.Source == ViewAssetSource.ProceduralPlaceholder, "Default view should report procedural placeholder provenance.");
        Assert(view.LoadedAssetReport.IsPlaceholder && view.IsPlaceholderAvatar, "Default view must be explicit placeholder.");
        Assert(view.AutoSimulationStepping, "Default view should auto-step.");
        AssertNear(view.SimulationStats.StepSeconds, 1f / 60f, 1e-6f, "View fixed step");
        Assert(view.SimulationStats.MaxCatchUpSteps == 4, "View catch-up budget");

        var initialDiagnostics = view.GetDiagnostics();
        Assert(initialDiagnostics.BackendKind == "Uninitialized", $"Uninitialized view must not claim OpenGL, got {initialDiagnostics.BackendKind}.");
        Assert(!initialDiagnostics.GlAvailable && !initialDiagnostics.GlInitAttempted && !initialDiagnostics.IsUsing2DFallback, "Initial GL state should be pending, not ready or fallback.");
        Assert(initialDiagnostics.IsPlaceholderAvatar && initialDiagnostics.LoadedAsset.IsPlaceholder, "Diagnostics should expose placeholder state.");
        Assert(!view.RendererDiagnostics.Contains("GPU NPR Ready", StringComparison.Ordinal), "Diagnostics must not claim GPU NPR Ready before GL init.");

        // External stepping is rejected while the default auto clock owns the controller.
        var rejected = view.AdvanceSimulation(1f / 60f);
        Assert(!rejected.Accepted && rejected.Rejection == ViewAdvanceRejection.AutoSteppingEnabled, "External advance must be rejected while auto stepping is enabled.");
        Assert(view.Runtime.ElapsedSeconds == 0f, "Rejected external advance must not step the runtime.");

        view.AutoSimulationStepping = false;
        var reference = new CharacterController(ProceduralAvatarBuilder.CreateCyberIdolTestAvatar());
        const int steps = 12;
        for (var i = 0; i < steps; i++)
        {
            var advance = view.AdvanceSimulation(view.SimulationDriver.StepSeconds);
            Assert(advance.Accepted && advance.Steps == 1, $"External step {i} should advance exactly one fixed step.");
            reference.Step(1f / 60f);
        }
        AssertNear(view.Runtime.ElapsedSeconds, reference.Runtime.ElapsedSeconds, 1e-5f, "External view stepping must call Controller.Step(dt).");
        Assert(view.SimulationStats.FixedSteps == steps, "View fixed step statistics mismatch.");
        for (var node = 0; node < reference.Runtime.Pose.WorldMatrices.Length; node++)
        {
            var expected = reference.Runtime.Pose.GetNodeWorldPosition(node);
            var actual = view.Runtime.Pose.GetNodeWorldPosition(node);
            Assert(Vector3.Distance(expected, actual) < 1e-5f, $"View external stepping diverged from direct Controller.Step at node {node}.");
        }

        // Pause freezes stepping; resume clears backlog.
        view.IsPaused = true;
        var paused = view.AdvanceSimulation(1f / 60f);
        Assert(!paused.Accepted && paused.Rejection == ViewAdvanceRejection.Paused, "Paused view must reject external stepping.");
        Assert(view.GetDiagnostics().Simulation.Paused, "Diagnostics should report paused state.");
        view.IsPaused = false;
        var resumed = view.AdvanceSimulation(1f / 60f);
        Assert(resumed.Accepted && resumed.Steps == 1, "Resumed view should accept external stepping again.");

        // Dropped catch-up time must be forwarded to the controller's drive clock.
        Assert(view.Controller.Drive.BeginTurn(1, 1), "Drive turn should open for SkipElapsed verification.");
        var skippedBefore = view.Controller.Drive.SkippedTimeUs;
        var burstAdvance = view.AdvanceSimulation(0.5f);
        Assert(burstAdvance.Accepted && burstAdvance.Steps == 4 && burstAdvance.DroppedSeconds > 0f,
            "Burst advance should execute the bounded budget and report dropped time.");
        Assert(view.Controller.Drive.SkippedTimeUs > skippedBefore,
            "Dropped seconds must be forwarded to Controller.Drive.SkipElapsed.");

        // Programmatic camera orbit/zoom/reset and home framing.
        view.AutoFrame(AvatarFramingMode.UpperBody);
        var home = view.Camera.Snapshot();
        Assert(view.OrbitCamera(25f, 10f), "OrbitCamera should move the view camera.");
        Assert(view.ZoomCamera(0.8f), "ZoomCamera should change distance.");
        Assert(view.Camera.IsViewModified, "View camera should report modified after orbit/zoom.");
        Assert(view.ResetCamera(), "ResetCamera should restore the home view.");
        var reset = view.Camera.Snapshot();
        Assert(Vector3.Distance(home.Eye, reset.Eye) < 1e-4f && Vector3.Distance(home.Target, reset.Target) < 1e-4f, "ResetCamera must restore the framed home view.");
        Assert(!view.Camera.IsViewModified, "Camera should not be modified after reset.");

        // Forced 2D fallback must fail capture explicitly and never claim GL success.
        view.Force2DFallback = true;
        var fallbackDiagnostics = view.GetDiagnostics();
        Assert(fallbackDiagnostics.BackendKind == "Skia2D" && fallbackDiagnostics.IsUsing2DFallback, "Forced fallback diagnostics must report Skia2D.");
        Assert(fallbackDiagnostics.BackendDetail.Contains("forced", StringComparison.OrdinalIgnoreCase), "Forced fallback detail should say forced.");
        var captureTask = view.CaptureFrameAsync();
        Assert(captureTask.IsCompleted, "2D fallback capture should fail synchronously without waiting for GL.");
        var capture = captureTask.GetAwaiter().GetResult();
        Assert(!capture.Success && !capture.VerifiedGlReadback && capture.Status == "fallback-2d", "2D fallback capture must be an explicit failure.");
        Assert(capture.Error.Contains("2D", StringComparison.OrdinalIgnoreCase), "Fallback capture error should explain the 2D backend.");
        Assert(capture.IsPlaceholder && capture.Scene.Asset.IsPlaceholder, "Placeholder provenance must survive capture failure metadata.");
        Assert(capture.Scene.Backend.Kind == "Skia2D" && capture.Scene.Backend.IsFallback2D, "Capture backend metadata must report Skia2D fallback.");
        Assert(capture.Scene.Asset.Source == "procedural-placeholder", $"Capture asset source mismatch: {capture.Scene.Asset.Source}");

        var json = capture.ToJson();
        using var parsed = JsonDocument.Parse(json);
        var root = parsed.RootElement;
        Assert(!root.GetProperty("success").GetBoolean(), "Serialized capture failure must not claim success.");
        Assert(root.GetProperty("status").GetString() == "fallback-2d", "Serialized status mismatch.");
        var scene = root.GetProperty("scene");
        Assert(scene.GetProperty("backend").GetProperty("kind").GetString() == "Skia2D", "Serialized backend kind mismatch.");
        Assert(scene.GetProperty("backend").GetProperty("isFallback2D").GetBoolean(), "Serialized isFallback2D mismatch.");
        Assert(scene.GetProperty("asset").GetProperty("isPlaceholder").GetBoolean(), "Serialized placeholder flag missing.");
        Assert(scene.GetProperty("lighting").GetProperty("lightDirection").GetArrayLength() == 3, "Serialized lighting direction missing.");
        Assert(scene.GetProperty("camera").GetProperty("eye").GetArrayLength() == 3, "Serialized camera eye missing.");
        Assert(scene.GetProperty("materials").GetProperty("items").GetArrayLength() >= 1, "Serialized material list missing.");
        Assert(!string.IsNullOrEmpty(scene.GetProperty("colorSpace").GetString()), "Serialized color space missing.");
        view.Force2DFallback = false;
    }

    private static void View_LoadFailuresAndStrictManifestProvenance()
    {
        var view = new VrmCharacterView { TrackPointerWithLookAt = false };
        var tempDir = Path.Combine(Path.GetTempPath(), "fufuvrm-viewaccept-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            ViewLoadReport? failedEventReport = null;
            view.LoadFailed += report => failedEventReport = report;

            // Missing manifest file: throw + explicit failed report, current placeholder provenance unchanged.
            var missingManifest = Path.Combine(tempDir, "missing.json");
            var threw = false;
            try { view.LoadFromManifest(missingManifest); }
            catch (Exception) { threw = true; }
            Assert(threw, "Missing manifest must throw.");
            Assert(!view.LastLoadReport.Succeeded && view.LastLoadReport.Source == ViewAssetSource.Manifest, "Missing manifest failure report mismatch.");
            Assert(view.LastLoadReport.RequestedPath == Path.GetFullPath(missingManifest), "Failure report should retain requested path.");
            Assert(!string.IsNullOrEmpty(view.LastLoadReport.Message) && failedEventReport?.Message == view.LastLoadReport.Message, "LoadFailed event should carry the failure report.");
            Assert(view.LoadedAssetReport.Source == ViewAssetSource.ProceduralPlaceholder && view.IsPlaceholderAvatar, "Failed manifest load must not fake a real asset.");

            // Manifest whose model file is missing: strict loader must throw, no silent placeholder swap.
            var missingModelManifest = Path.Combine(tempDir, "missing-model.json");
            File.WriteAllText(missingModelManifest, """{"schemaVersion":1,"id":"missing","modelPath":"does-not-exist.vrm"}""");
            threw = false;
            try { view.LoadFromManifest(missingModelManifest); }
            catch (Exception) { threw = true; }
            Assert(threw, "Manifest with missing model must throw under strict load.");
            Assert(!view.LastLoadReport.Succeeded && view.LastLoadReport.ModelPath.EndsWith("does-not-exist.vrm", StringComparison.OrdinalIgnoreCase), "Failed manifest report should retain resolved model path.");
            Assert(view.LoadedAssetReport.Source == ViewAssetSource.ProceduralPlaceholder, "Missing-model manifest must not replace current placeholder provenance silently.");

            // Invalid VRM bytes: throw + explicit failed report.
            var badVrm = Path.Combine(tempDir, "bad.vrm");
            File.WriteAllBytes(badVrm, [1, 2, 3, 4]);
            threw = false;
            try { view.LoadAvatarFromFile(badVrm); }
            catch (Exception) { threw = true; }
            Assert(threw && !view.LastLoadReport.Succeeded && view.LastLoadReport.Source == ViewAssetSource.VrmFile, "Invalid VRM file load should fail explicitly.");

            // Valid minimal VRM 1.0 GLB + strict manifest.
            var vrmJson = """
            {
              "asset": { "version": "2.0" },
              "scene": 0,
              "scenes": [ { "nodes": [0] } ],
              "nodes": [
                { "name": "Root", "children": [1] },
                { "name": "Head", "translation": [0, 1.4, 0] }
              ],
              "extensions": {
                "VRMC_vrm": {
                  "specVersion": "1.0",
                  "meta": { "name": "StrictManifestTest", "authors": ["FuFuVrmTests"], "licenseUrl": "https://vrm.dev" },
                  "humanoid": { "humanBones": { "head": { "node": 1 } } }
                }
              }
            }
            """;
            var glbBytes = GlbContainer.Write(vrmJson, ReadOnlySpan<byte>.Empty);
            var vrmPath = Path.Combine(tempDir, "model.vrm");
            File.WriteAllBytes(vrmPath, glbBytes);
            var expectedVrmSha = Convert.ToHexStringLower(SHA256.HashData(glbBytes));

            view.LoadAvatarFromFile(vrmPath);
            Assert(view.LoadedAssetReport.Succeeded && view.LastLoadReport.Source == ViewAssetSource.VrmFile, "Direct VRM file load should report success and source.");
            Assert(!view.IsPlaceholderAvatar && !view.LoadedAssetReport.IsPlaceholder, "Loaded real VRM fixture must not be marked placeholder.");
            Assert(view.LoadedAssetReport.ModelPath == Path.GetFullPath(vrmPath), "Direct load model path mismatch.");
            Assert(view.LoadedAssetReport.ModelSha256 == expectedVrmSha, "Direct load model SHA-256 mismatch.");
            Assert(view.Runtime.Document.Metadata.Title == "StrictManifestTest", "Loaded document title mismatch.");

            var manifestPath = Path.Combine(tempDir, "character.json");
            const string manifestJson = """{"schemaVersion":1,"id":"strict","displayName":"Strict","modelPath":"model.vrm","scale":1.0,"defaultYawDegrees":0,"animationSlots":{}}""";
            File.WriteAllText(manifestPath, manifestJson);
            var expectedManifestSha = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(manifestJson)));

            view.LoadFromManifest(manifestPath);
            Assert(view.LastLoadReport.Succeeded && view.LastLoadReport.Source == ViewAssetSource.Manifest, "Strict manifest load should succeed.");
            Assert(!view.IsPlaceholderAvatar && !view.LoadedAssetReport.IsPlaceholder, "Strict manifest model must not be placeholder.");
            Assert(view.LoadedAssetReport.ManifestPath == Path.GetFullPath(manifestPath), "Manifest path mismatch.");
            Assert(view.LoadedAssetReport.ManifestSha256 == expectedManifestSha, "Manifest SHA-256 mismatch.");
            Assert(view.LoadedAssetReport.ModelPath == Path.GetFullPath(vrmPath), "Manifest resolved model path mismatch.");
            Assert(view.LoadedAssetReport.ModelSha256 == expectedVrmSha, "Manifest model SHA-256 mismatch.");
            Assert(view.LoadedAssetReport.RequestedPath == Path.GetFullPath(manifestPath), "Manifest requested path mismatch.");

            // A later failed strict load keeps the previously loaded real asset and only marks LastLoadReport failed.
            var priorLoaded = view.LoadedAssetReport;
            var brokenManifest = Path.Combine(tempDir, "broken.json");
            File.WriteAllText(brokenManifest, """{"schemaVersion":1,"id":"broken","modelPath":"absent.vrm"}""");
            threw = false;
            try { view.LoadFromManifest(brokenManifest); }
            catch (Exception) { threw = true; }
            Assert(threw, "Broken manifest must throw.");
            Assert(!view.LastLoadReport.Succeeded, "Broken manifest LastLoadReport must be a failure.");
            Assert(ReferenceEquals(view.LoadedAssetReport, priorLoaded), "Failed load must not overwrite the successfully loaded asset report.");
            Assert(!view.IsPlaceholderAvatar, "Previously loaded real model must remain non-placeholder after failed replacement.");

            view.LoadProceduralPlaceholder();
            Assert(view.LoadedAssetReport.Succeeded && view.LoadedAssetReport.Source == ViewAssetSource.ProceduralPlaceholder, "Explicit placeholder load report mismatch.");
            Assert(view.LoadedAssetReport.IsPlaceholder && view.IsPlaceholderAvatar, "Explicit placeholder must be marked placeholder.");
        }
        finally
        {
            try { Directory.Delete(tempDir, true); }
            catch { }
        }
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void AssertNear(float actual, float expected, float tolerance, string label)
    {
        if (!float.IsFinite(actual) || MathF.Abs(actual - expected) > tolerance)
            throw new InvalidOperationException($"{label}: expected {expected} ± {tolerance}, actual {actual}");
    }
}

using FuFuVrm;
using FuFuVrm.Animator;
using FuFuVrm.Cli;
using FuFuVrm.Export;
using FuFuVrm.FirstPerson;
using FuFuVrm.Humanoid;
using FuFuVrm.MeshData;
using FuFuVrm.MToon;
using FuFuVrm.Spec;
using FuFuVrm.SpringBone;
using FuFuVrm.Textures;
using FuFuVrm.Vrma;
using VrmExpression = FuFuVrm.Spec.VrmExpression;

namespace FuFuVrm.Tests.Spec;

/// <summary>
/// FP-* tests for the FirstPerson slice: flag visibility semantics, the Auto head split,
/// layer allocation (VRM 0.x one-shot / VRM 1.0), VrmDoc annotation resolution and the VRM 0.x
/// first-person camera preview slots.
/// </summary>
internal static class FirstPersonTests
{
    public static void RunAll(Action<string, Action> run)
    {
        run("FP-01 flag visibility matrix: both/firstPersonOnly/thirdPersonOnly × self/other", Test_VisibilityMatrix);
        run("FP-02 auto rule: head-weighted skinned split / mesh under head / other renderer", Test_AutoRules);
        run("FP-03 auto split: erase bones by head ancestry + triangle erase by bone weights", Test_AutoSplit);
        run("FP-04 visibility pair → SetVisibility action (keep / layer / disable)", Test_VisibilityActions);
        run("FP-05 VRM 1.0 layer allocation: explicit / named layer / default 9,10", Test_LayersVrm1);
        run("FP-06 VRM 0.x layer bootstrap is one-shot (TriedSetupLayer)", Test_LayersVrm0);
        run("FP-07 VrmDoc.FirstPersonMeshAnnotations → per-renderer plans (annotated + default auto)", Test_DocResolution);
        run("FP-08 camera manager: reset classification + half-screen render targets", Test_CameraManager);
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new Exception(message);
        }
    }

    private static void CheckEq<T>(T actual, T expected, string what)
    {
        if (!EqualityComparer<T>.Default.Equals(actual, expected))
        {
            throw new Exception($"{what}: expected {expected}, got {actual}");
        }
    }

    // ---------- FP-01 ----------

    private static void Test_VisibilityMatrix()
    {
        foreach (var isSelf in new[] { true, false })
        {
            var tag = isSelf ? "self" : "other";
            CheckEq(FirstPersonSemantics.GetVisibility(VrmFirstPersonFlag.Both, isSelf), FirstPersonVisibility.Both, $"Both ({tag})");
            CheckEq(FirstPersonSemantics.GetVisibility(VrmFirstPersonFlag.ThirdPersonOnly, isSelf),
                FirstPersonVisibility.ThirdPersonOnly, $"ThirdPersonOnly ({tag})");
            CheckEq(FirstPersonSemantics.GetVisibility(VrmFirstPersonFlag.FirstPersonOnly, isSelf),
                isSelf ? FirstPersonVisibility.FirstPersonOnly : FirstPersonVisibility.None, $"FirstPersonOnly ({tag})");
            CheckEq(FirstPersonSemantics.GetVisibility(VrmFirstPersonFlag.Auto, isSelf), FirstPersonVisibility.Both, $"Auto base ({tag})");
        }

        Check(!FirstPersonVisibility.None.IsVisible, "None is not visible");
        Check(FirstPersonVisibility.FirstPersonOnly.IsVisible && FirstPersonVisibility.ThirdPersonOnly.IsVisible,
            "one-sided visibility is still visible");
    }

    // ---------- FP-02 ----------

    private static void Test_AutoRules()
    {
        // Skinned mesh with head-weighted bones: original → third person, erased headless mesh → first person.
        var split = FirstPersonSemantics.Resolve(VrmFirstPersonFlag.Auto, isSelf: true, FirstPersonRendererKind.SkinnedMesh, headAffected: true);
        CheckEq(split.Primary, FirstPersonVisibility.ThirdPersonOnly, "split primary");
        CheckEq(split.Headless, FirstPersonVisibility.FirstPersonOnly, "split headless");
        Check(split.GeneratesHeadlessMesh, "split generates headless mesh");

        // Skinned mesh with no bone under the head: no erase, visible in both.
        var whole = FirstPersonSemantics.Resolve(VrmFirstPersonFlag.Auto, isSelf: true, FirstPersonRendererKind.SkinnedMesh, headAffected: false);
        CheckEq(whole.Primary, FirstPersonVisibility.Both, "no head bones primary");
        Check(!whole.GeneratesHeadlessMesh, "no head bones → no headless");
        CheckEq(whole.Headless, FirstPersonVisibility.None, "no head bones headless");

        // MeshRenderer: under the first-person bone → third person only; elsewhere → both.
        var attached = FirstPersonSemantics.Resolve(VrmFirstPersonFlag.Auto, isSelf: true, FirstPersonRendererKind.Mesh, headAffected: true);
        CheckEq(attached.Primary, FirstPersonVisibility.ThirdPersonOnly, "mesh under head");
        Check(!attached.GeneratesHeadlessMesh, "mesh under head → no headless");
        var loose = FirstPersonSemantics.Resolve(VrmFirstPersonFlag.Auto, isSelf: true, FirstPersonRendererKind.Mesh, headAffected: false);
        CheckEq(loose.Primary, FirstPersonVisibility.Both, "mesh outside head");

        // Non-auto flags ignore the renderer shape.
        foreach (var kind in new[] { FirstPersonRendererKind.SkinnedMesh, FirstPersonRendererKind.Mesh, FirstPersonRendererKind.Other })
        {
            CheckEq(FirstPersonSemantics.Resolve(VrmFirstPersonFlag.FirstPersonOnly, isSelf: true, kind, headAffected: true).Primary,
                FirstPersonVisibility.FirstPersonOnly, $"FirstPersonOnly self {kind}");
            CheckEq(FirstPersonSemantics.Resolve(VrmFirstPersonFlag.Both, isSelf: true, kind, headAffected: true).Primary,
                FirstPersonVisibility.Both, $"Both self {kind}");
            CheckEq(FirstPersonSemantics.Resolve(VrmFirstPersonFlag.ThirdPersonOnly, isSelf: false, kind, headAffected: true).Primary,
                FirstPersonVisibility.ThirdPersonOnly, $"ThirdPersonOnly other {kind}");
        }

        // VRM 0.x: an erased mesh with zero kept triangles is not instantiated (original still moves to third person only).
        var vrm0Empty = FirstPersonSemantics.Resolve(
            VrmFirstPersonFlag.Auto, isSelf: true, FirstPersonRendererKind.SkinnedMesh, headAffected: true,
            version: VrmSpecVersion.Vrm0, keptTriangles: false);
        CheckEq(vrm0Empty.Primary, FirstPersonVisibility.ThirdPersonOnly, "vrm0 empty erased primary");
        Check(!vrm0Empty.GeneratesHeadlessMesh, "vrm0 empty erased → no headless renderer");
        CheckEq(vrm0Empty.Headless, FirstPersonVisibility.None, "vrm0 empty erased headless");

        // VRM 1.0 always creates the headless mesh when a bone is erased (no zero-triangle gate).
        var vrm1Empty = FirstPersonSemantics.Resolve(
            VrmFirstPersonFlag.Auto, isSelf: true, FirstPersonRendererKind.SkinnedMesh, headAffected: true,
            version: VrmSpecVersion.Vrm1, keptTriangles: false);
        Check(vrm1Empty.GeneratesHeadlessMesh, "vrm1 always generates headless");

        // VRM 0.x leaves other renderer kinds untouched; VRM 1.0 throws (NotImplementedException in UniVRM).
        var other0 = FirstPersonSemantics.Resolve(
            VrmFirstPersonFlag.Auto, isSelf: true, FirstPersonRendererKind.Other, headAffected: false, version: VrmSpecVersion.Vrm0);
        CheckEq(other0.Primary, FirstPersonVisibility.Both, "vrm0 other kind untouched");

        var threw = false;
        try
        {
            FirstPersonSemantics.Resolve(VrmFirstPersonFlag.Auto, isSelf: true, FirstPersonRendererKind.Other, headAffected: true);
        }
        catch (NotSupportedException)
        {
            threw = true;
        }

        Check(threw, "vrm1 auto other kind throws NotSupportedException");

        // Other viewers never split: Auto is visible in both for them.
        var viewer = FirstPersonSemantics.Resolve(VrmFirstPersonFlag.Auto, isSelf: false, FirstPersonRendererKind.SkinnedMesh, headAffected: true);
        CheckEq(viewer.Primary, FirstPersonVisibility.Both, "viewer auto primary");
        Check(!viewer.GeneratesHeadlessMesh, "viewer auto → no headless");
    }

    // ---------- FP-03 ----------

    private static void Test_AutoSplit()
    {
        var skeleton = new Skeleton(new[]
        {
            new SkeletonNode(),                                   // 0 root
            new SkeletonNode { ParentIndex = 0 },                 // 1 hips
            new SkeletonNode { ParentIndex = 1 },                 // 2 head
            new SkeletonNode { ParentIndex = 2 },                 // 3 hair (under head)
            new SkeletonNode { ParentIndex = 1 },                 // 4 hand
            new SkeletonNode { ParentIndex = 0 },                 // 5 renderer node
        });
        const int head = 2;

        Check(FirstPersonHierarchy.IsSelfOrDescendant(skeleton, head, head), "head counts as under the first-person bone");
        Check(FirstPersonHierarchy.IsSelfOrDescendant(skeleton, 3, head), "hair is under the head");
        Check(!FirstPersonHierarchy.IsSelfOrDescendant(skeleton, 4, head), "hand is not under the head");
        Check(!FirstPersonHierarchy.IsSelfOrDescendant(skeleton, 0, head), "root is above the head");
        Check(!FirstPersonHierarchy.IsSelfOrDescendant(skeleton, -1, head), "missing bone node is never under the head");

        var bones = new[] { 3, 2, 4, 1 };
        var erase = FirstPersonAutoSplit.GetEraseBoneIndices(skeleton, bones, head);
        Check(erase.SequenceEqual(new[] { 0, 1 }), $"erase bone indices: [{string.Join(",", erase)}]");

        var eraseSet = new HashSet<int>(erase);
        SkinnedVertexWeights W(int b0, float w0, int b1 = 0, float w1 = 0f, int b2 = 0, float w2 = 0f, int b3 = 0, float w3 = 0f)
            => new(b0, w0, b1, w1, b2, w2, b3, w3);

        var weights = new[]
        {
            W(0, 1f),             // v0: hair (erased bone index 0)
            W(2, 1f),             // v1: hand (kept bone index 2)
            W(1, 0.5f, 3, 0.5f),  // v2: head + hips (erased bone index 1)
            W(3, 1f),             // v3: hips (kept)
            W(1, 0f, 3, 1f),      // v4: erased bone index with weight 0 does not erase
        };
        var triangles = new[] { 0, 1, 4, 1, 3, 4, 1, 2, 3 };
        var kept = FirstPersonAutoSplit.EraseTriangles(triangles, weights, eraseSet);
        Check(kept.SequenceEqual(new[] { 1, 3, 4 }), $"kept triangles: [{string.Join(",", kept)}]");

        Check(FirstPersonAutoSplit.EraseTriangles(triangles, Array.Empty<SkinnedVertexWeights>(), eraseSet).Length == 0,
            "empty bone weights erase every triangle (BoneMeshEraser)");
        Check(FirstPersonAutoSplit.EraseTriangles(triangles, weights, new HashSet<int>()).SequenceEqual(triangles),
            "nothing erased when the erase set is empty");
    }

    // ---------- FP-04 ----------

    private static void Test_VisibilityActions()
    {
        CheckEq(FirstPersonSemantics.GetAction(FirstPersonVisibility.Both), FirstPersonVisibilityAction.Keep, "Both → Keep");
        CheckEq(FirstPersonSemantics.GetAction(FirstPersonVisibility.FirstPersonOnly),
            FirstPersonVisibilityAction.SetFirstPersonLayer, "FirstPersonOnly → SetFirstPersonLayer");
        CheckEq(FirstPersonSemantics.GetAction(FirstPersonVisibility.ThirdPersonOnly),
            FirstPersonVisibilityAction.SetThirdPersonLayer, "ThirdPersonOnly → SetThirdPersonLayer");
        CheckEq(FirstPersonSemantics.GetAction(FirstPersonVisibility.None), FirstPersonVisibilityAction.Disable, "None → Disable");

        var layers = new FirstPersonLayerPair(9, 10);

        var state = new FirstPersonRendererState { Layer = 0 };
        state.Apply(FirstPersonSemantics.GetAction(FirstPersonSemantics.GetVisibility(VrmFirstPersonFlag.FirstPersonOnly, isSelf: true)), layers);
        Check(state.Enabled && state.Layer == 9, "self FirstPersonOnly → layer 9, still enabled");

        state.Apply(FirstPersonSemantics.GetAction(FirstPersonSemantics.GetVisibility(VrmFirstPersonFlag.ThirdPersonOnly, isSelf: true)), layers);
        Check(state.Enabled && state.Layer == 10, "self ThirdPersonOnly → layer 10, still enabled");

        state.Apply(FirstPersonSemantics.GetAction(FirstPersonSemantics.GetVisibility(VrmFirstPersonFlag.Both, isSelf: true)), layers);
        Check(state.Enabled && state.Layer == 10, "Both → untouched");

        state.Apply(FirstPersonSemantics.GetAction(FirstPersonSemantics.GetVisibility(VrmFirstPersonFlag.FirstPersonOnly, isSelf: false)), layers);
        Check(!state.Enabled && state.Layer == 10, "other viewer FirstPersonOnly → disabled, layer unchanged");

        // The Auto split is driven through the same SetVisibility action pair.
        var split = FirstPersonSemantics.Resolve(VrmFirstPersonFlag.Auto, isSelf: true, FirstPersonRendererKind.SkinnedMesh, headAffected: true);
        CheckEq(FirstPersonSemantics.GetAction(split.Primary), FirstPersonVisibilityAction.SetThirdPersonLayer, "auto primary action");
        CheckEq(FirstPersonSemantics.GetAction(split.Headless), FirstPersonVisibilityAction.SetFirstPersonLayer, "auto headless action");
    }

    // ---------- FP-05 ----------

    private static void Test_LayersVrm1()
    {
        CheckEq(FirstPersonLayerSettings.ResolveVrm1(), new FirstPersonLayerPair(9, 10), "defaults without a layer table");
        CheckEq(FirstPersonLayerSettings.ResolveVrm1(null, null, _ => -1), new FirstPersonLayerPair(9, 10), "missing names → 9/10");
        CheckEq(
            FirstPersonLayerSettings.ResolveVrm1(null, null, name => name switch
            {
                "VRMFirstPersonOnly" => 21,
                "VRMThirdPersonOnly" => 22,
                _ => -1,
            }),
            new FirstPersonLayerPair(21, 22),
            "project-defined layers win over defaults");

        var queried = 0;
        var explicitPair = FirstPersonLayerSettings.ResolveVrm1(31, 32, _ =>
        {
            queried++;
            return 99;
        });
        CheckEq(explicitPair, new FirstPersonLayerPair(31, 32), "explicit layers");
        Check(queried == 0, "explicit layers skip the layer-table lookup");

        var mixed = FirstPersonLayerSettings.ResolveVrm1(31, null, name => name == "VRMThirdPersonOnly" ? 12 : -1);
        CheckEq(mixed, new FirstPersonLayerPair(31, 12), "explicit first + named third");
        CheckEq(FirstPersonLayerSettings.ResolveLayer(null, "Custom", 9, name => name == "Custom" ? 0 : -1),
            0, "layer 0 is a valid named layer");
    }

    // ---------- FP-06 ----------

    private static void Test_LayersVrm0()
    {
        var bootstrap = new FirstPersonLayerBootstrap();
        Check(!bootstrap.HasResolved, "not resolved yet");
        CheckEq(bootstrap.Layers, new FirstPersonLayerPair(9, 10), "initial static layer values");

        var calls = new List<string>();
        var resolved = bootstrap.EnsureLayers(name =>
        {
            calls.Add(name);
            return name == "VRMFirstPersonOnly" ? 21 : -1;
        });

        CheckEq(resolved, new FirstPersonLayerPair(21, 10), "named first-person layer overrides 9, missing third keeps 10");
        Check(calls.SequenceEqual(new[] { "VRMFirstPersonOnly", "VRMThirdPersonOnly" }),
            $"looked up once each: [{string.Join(",", calls)}]");
        Check(bootstrap.HasResolved, "TriedSetupLayer set");

        var secondCalls = 0;
        var again = bootstrap.EnsureLayers(_ =>
        {
            secondCalls++;
            return 33;
        });
        Check(secondCalls == 0, "second SetupLayers call does not query the layer table");
        CheckEq(again, resolved, "cached layers returned");

        CheckEq(new FirstPersonLayerBootstrap().EnsureLayers(_ => -1), new FirstPersonLayerPair(9, 10), "all names missing → 9/10");
        CheckEq(new FirstPersonLayerBootstrap().EnsureLayers(), new FirstPersonLayerPair(9, 10), "null layer table → 9/10");
    }

    // ---------- FP-07 ----------

    private static void Test_DocResolution()
    {
        var skeleton = new Skeleton(new[]
        {
            new SkeletonNode(),                     // 0 root
            new SkeletonNode { ParentIndex = 0 },   // 1 head
            new SkeletonNode { ParentIndex = 0 },   // 2 body
            new SkeletonNode { ParentIndex = 1 },   // 3 face (under head)
            new SkeletonNode { ParentIndex = 1 },   // 4 glasses (under head)
            new SkeletonNode { ParentIndex = 0 },   // 5 prop
            new SkeletonNode { ParentIndex = 0 },   // 6 backpack
        });

        var doc = new VrmDoc();
        doc.FirstPersonMeshAnnotations.Add(new VrmMeshAnnotation(3, VrmFirstPersonFlag.Auto));
        doc.FirstPersonMeshAnnotations.Add(new VrmMeshAnnotation(5, VrmFirstPersonFlag.FirstPersonOnly));
        doc.FirstPersonMeshAnnotations.Add(new VrmMeshAnnotation(4, VrmFirstPersonFlag.ThirdPersonOnly));
        doc.FirstPersonMeshAnnotations.Add(new VrmMeshAnnotation(2, VrmFirstPersonFlag.Both));
        doc.FirstPersonMeshAnnotations.Add(new VrmMeshAnnotation(99, VrmFirstPersonFlag.FirstPersonOnly)); // not a renderer

        var scene = new FirstPersonScene(skeleton, firstPersonBoneNode: 1, new[]
        {
            new FirstPersonRendererInfo { Node = 2, Name = "body", Kind = FirstPersonRendererKind.SkinnedMesh, Bones = new[] { 0 } },
            new FirstPersonRendererInfo { Node = 3, Name = "face", Kind = FirstPersonRendererKind.SkinnedMesh, Bones = new[] { 1 } },
            new FirstPersonRendererInfo { Node = 4, Name = "glasses", Kind = FirstPersonRendererKind.Mesh },
            new FirstPersonRendererInfo { Node = 5, Name = "prop", Kind = FirstPersonRendererKind.Mesh },
            new FirstPersonRendererInfo { Node = 6, Name = "backpack", Kind = FirstPersonRendererKind.Mesh },
        });

        var self = scene.Resolve(doc, isSelf: true);
        Check(self.Renderers.Count == 5, "all renderers resolved");
        Check(self.Unresolved.Count == 1 && self.Unresolved[0].Node == 99, "annotation for a non-renderer node is unresolved");

        var face = Find(self, 3);
        Check(face.Annotated && face.Flag == VrmFirstPersonFlag.Auto, "face annotated auto");
        CheckEq(face.Decision.Primary, FirstPersonVisibility.ThirdPersonOnly, "face self primary");
        CheckEq(face.Decision.Headless, FirstPersonVisibility.FirstPersonOnly, "face self headless");
        Check(face.HeadlessName == "_headless_face", $"headless renderer name: {face.HeadlessName}");
        CheckEq(face.PrimaryAction, FirstPersonVisibilityAction.SetThirdPersonLayer, "face primary action");
        CheckEq(face.HeadlessAction, FirstPersonVisibilityAction.SetFirstPersonLayer, "face headless action");

        var body = Find(self, 2);
        Check(body.Annotated && body.Flag == VrmFirstPersonFlag.Both, "body annotated both");
        CheckEq(body.Decision.Primary, FirstPersonVisibility.Both, "body self");
        Check(body.HeadlessName is null && !body.Decision.GeneratesHeadlessMesh, "body no headless");

        CheckEq(Find(self, 4).Decision.Primary, FirstPersonVisibility.ThirdPersonOnly, "glasses third-person-only");
        CheckEq(Find(self, 5).Decision.Primary, FirstPersonVisibility.FirstPersonOnly, "prop first-person-only");

        var backpack = Find(self, 6);
        Check(!backpack.Annotated && backpack.Flag == VrmFirstPersonFlag.Auto, "unannotated renderer defaults to auto");
        CheckEq(backpack.Decision.Primary, FirstPersonVisibility.Both, "backpack auto (mesh, not under head)");
        Check(!backpack.Decision.GeneratesHeadlessMesh, "backpack no split");

        // Other viewers: only FirstPersonOnly disappears; Auto is never split for them.
        var viewer = scene.Resolve(doc, isSelf: false);
        var faceOther = Find(viewer, 3);
        CheckEq(faceOther.Decision.Primary, FirstPersonVisibility.Both, "face other viewers");
        Check(!faceOther.Decision.GeneratesHeadlessMesh, "face other viewers no split");
        CheckEq(Find(viewer, 5).PrimaryAction, FirstPersonVisibilityAction.Disable, "prop disabled for other viewers");
        CheckEq(Find(viewer, 4).Decision.Primary, FirstPersonVisibility.ThirdPersonOnly, "glasses other viewers");
        CheckEq(Find(viewer, 6).Decision.Primary, FirstPersonVisibility.Both, "backpack other viewers");

        // Duplicate annotations: the first entry wins.
        var dup = new VrmDoc();
        dup.FirstPersonMeshAnnotations.Add(new VrmMeshAnnotation(5, VrmFirstPersonFlag.Both));
        dup.FirstPersonMeshAnnotations.Add(new VrmMeshAnnotation(5, VrmFirstPersonFlag.FirstPersonOnly));
        CheckEq(scene.Resolve(dup, isSelf: true).Renderers.Single(r => r.Node == 5).Flag,
            VrmFirstPersonFlag.Both, "first duplicate annotation wins");
    }

    private static FirstPersonAppliedRenderer Find(FirstPersonResolution resolution, int node) =>
        resolution.Renderers.Single(r => r.Node == node);

    // ---------- FP-08 ----------

    private static void Test_CameraManager()
    {
        var manager = new FirstPersonCameraManager();
        manager.Reset(new[] { 11, 12, 13 }, mainCameraId: 11);
        Check(manager.FirstPersonCameraId == 11, "main camera → first-person camera");
        Check(manager.ThirdPersonCameraIds.SequenceEqual(new[] { 12, 13 }),
            $"third-person cameras: [{string.Join(",", manager.ThirdPersonCameraIds)}]");

        manager.Reset(new[] { 11, 12 }, mainCameraId: null);
        Check(manager.FirstPersonCameraId is null, "no main camera");
        Check(manager.ThirdPersonCameraIds.SequenceEqual(new[] { 11, 12 }), "without a main camera every camera is third person");

        manager.TopLeft.HasCamera = true;
        manager.TopLeft.HasImage = true;
        manager.TopRight.HasCamera = true;
        manager.TopRight.HasImage = false; // no RawImage → skipped
        manager.BottomRight.HasCamera = true;
        manager.BottomRight.HasImage = true;

        manager.Update(1920, 1080);
        var topLeft = manager.TopLeft;
        Check(topLeft.TextureId != 0, "top-left got a render texture");
        Check(topLeft.TextureWidth == 960 && topLeft.TextureHeight == 540,
            $"top-left half screen: {topLeft.TextureWidth}x{topLeft.TextureHeight}");
        Check(topLeft.TextureDepth == 16, "depth 16");
        Check(topLeft.CameraTargetTextureId == topLeft.TextureId, "camera.targetTexture bound to the new texture");
        Check(topLeft.ImageTextureId == topLeft.TextureId, "RawImage.texture bound to the new texture");
        Check(topLeft.TextureAllocationCount == 1, "allocated once");

        Check(manager.TopRight.TextureId == 0 && manager.TopRight.TextureAllocationCount == 0, "slot missing the image is skipped");
        Check(manager.BottomRight.TextureWidth == 960 && manager.BottomRight.TextureHeight == 540
            && manager.BottomRight.TextureAllocationCount == 1, "bottom-right also gets a half-screen texture");

        // Same screen size → texture kept (no new allocation, bindings unchanged).
        var firstId = topLeft.TextureId;
        manager.Update(1920, 1080);
        Check(topLeft.TextureAllocationCount == 1 && topLeft.TextureId == firstId, "same size → no reallocation");

        // Size change → new texture; camera and image are rebound to it.
        manager.Update(1280, 720);
        Check(topLeft.TextureAllocationCount == 2 && topLeft.TextureId != firstId, "size change → new texture");
        Check(topLeft.TextureWidth == 640 && topLeft.TextureHeight == 360, "new half-screen size");
        Check(topLeft.CameraTargetTextureId == topLeft.TextureId && topLeft.ImageTextureId == topLeft.TextureId,
            "bindings follow the new texture");

        // Integer division truncates odd screen sizes.
        manager.Update(1001, 601);
        Check(manager.BottomRight.TextureWidth == 500 && manager.BottomRight.TextureHeight == 300, "odd size halves truncate");

        // A slot without a camera is skipped as well.
        var noCamera = new FirstPersonCameraSlot { HasCamera = false, HasImage = true };
        Check(!FirstPersonCameraManager.SetupRenderTarget(noCamera, 100, 100) && noCamera.TextureId == 0,
            "slot missing the camera is skipped");
        var ready = new FirstPersonCameraSlot { HasCamera = true, HasImage = true };
        Check(FirstPersonCameraManager.SetupRenderTarget(ready, 100, 100), "ready slot allocates");
        Check(ready.TextureWidth == 100 && ready.TextureHeight == 100 && ready.TextureDepth == 16, "allocated size / depth");
        Check(!FirstPersonCameraManager.SetupRenderTarget(ready, 100, 100), "same size does not reallocate");
        Check(FirstPersonCameraManager.SetupRenderTarget(ready, 101, 100), "width change reallocates");
    }
}

using System.Numerics;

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
/// FP2-* regression tests for the L6 first-person gap fill.
/// Ground truth: study/decompiled VRM/VRM/VRMFirstPerson.cs, VRMFirstPersonCameraManager.cs,
/// VRM10/UniVRM10/VRM10ObjectFirstPerson.cs, Vrm10FirstPersonLayerSettings.cs, Vrm10RuntimeLookAt.cs,
/// UniGLTF/UniGLTF.MeshUtility/BoneMeshEraser.cs, UniGLTF/UniGLTF/RuntimeGltfInstance.cs and the two shipped
/// first-person sample scenes (VRM/Samples~/FirstPersonSample, VRM10/Samples~/VRM10FirstPersonSample).
/// </summary>
internal static class FirstPersonFixTests
{
    public static void RunAll(Action<string, Action> run)
    {
        run("FP2-01 camera rig: culling masks + clip planes match both shipped first-person samples", Test_CameraProfiles);
        run("FP2-02 other-viewer pass: only firstPersonOnly is disabled, thirdPersonOnly keeps its layer", Test_OtherViewerPass);
        run("FP2-03 one-shot setup guard: VRM1 resolves layers on every call, VRM0 SetupLayers is lazy one-shot", Test_SetupGuard);
        run("FP2-04 headless renderer lifecycle: VRM0 enabled at creation, VRM1 created disabled until ShowMeshes", Test_HeadlessLifecycle);
        run("FP2-05 first-person viewpoint: head-local offset, default (0, 0.06, 0), HumanBodyBones.Head == 10", Test_Viewpoint);
        run("FP2-06 auto split: per-submesh erase + VRM 0.x zero-triangle gate", Test_SubmeshErase);
        run("FP2-07 rig end-to-end: FP camera draws the headless mesh, third-person cameras draw the head", Test_RigEndToEnd);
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

    private static void CheckVec(Vector3 actual, Vector3 expected, string what)
    {
        if (Vector3.Distance(actual, expected) > 1e-5f)
        {
            throw new Exception($"{what}: expected {expected}, got {actual}");
        }
    }

    private static bool Near(Vector3 a, Vector3 b) => Vector3.Distance(a, b) <= 1e-5f;

    // ---------- shared scene ----------

    /// <summary>
    /// 0 root · 1 head · 2 body · 3 face (skinned, bone 7 under the head) · 4 glasses (mesh, under head) ·
    /// 5 prop (mesh, outside head) · 6 backpack (mesh, unannotated → auto) · 7 hair (bone under the head).
    /// </summary>
    private static (FirstPersonScene Scene, VrmDoc Doc) BuildHeadScene(VrmSpecVersion version, bool keptTriangles = true)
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
            new SkeletonNode { ParentIndex = 1 },   // 7 hair bone (under head)
        });

        var doc = new VrmDoc();
        doc.FirstPersonMeshAnnotations.Add(new VrmMeshAnnotation(3, VrmFirstPersonFlag.Auto));
        doc.FirstPersonMeshAnnotations.Add(new VrmMeshAnnotation(4, VrmFirstPersonFlag.ThirdPersonOnly));
        doc.FirstPersonMeshAnnotations.Add(new VrmMeshAnnotation(5, VrmFirstPersonFlag.FirstPersonOnly));

        var scene = new FirstPersonScene(skeleton, firstPersonBoneNode: 1, new[]
        {
            new FirstPersonRendererInfo
            {
                Node = 3, Name = "face", Kind = FirstPersonRendererKind.SkinnedMesh,
                Bones = new[] { 7 }, KeptTriangles = keptTriangles,
            },
            new FirstPersonRendererInfo { Node = 4, Name = "glasses", Kind = FirstPersonRendererKind.Mesh },
            new FirstPersonRendererInfo { Node = 5, Name = "prop", Kind = FirstPersonRendererKind.Mesh },
            new FirstPersonRendererInfo { Node = 6, Name = "backpack", Kind = FirstPersonRendererKind.Mesh },
        }, version);

        return (scene, doc);
    }

    private static FirstPersonAppliedRenderer Find(FirstPersonResolution resolution, int node) =>
        resolution.Renderers.Single(r => r.Node == node);

    // ---------- FP2-01 ----------

    private static void Test_CameraProfiles()
    {
        var layers = FirstPersonLayerSettings.ResolveVrm1(); // no layer table → 9 / 10
        CheckEq(layers, new FirstPersonLayerPair(9, 10), "default layer pair (9 = first-person-only, 10 = third-person-only)");

        // Shipped sample scenes (VRM + VRM10 first-person samples, identical rig):
        //   FirstPerson near 0.3  far 1000 m_Bits 4294966271 = ~(1 << 10)
        //   OutPov      near 0.3  far 1000 m_Bits 4294966783 = ~(1 << 9)
        //   OutFace     near 0.01 far 2    m_Bits 4294966783 = ~(1 << 9)
        var fp = FirstPersonCameraCulling.ProfileFor(FirstPersonCameraRole.FirstPerson, layers);
        CheckEq(unchecked((uint)fp.CullingMask), 4294966271u, "FirstPerson camera m_Bits");
        CheckEq(fp.CullingMask, FirstPersonCameraCulling.MaskExcluding(10), "FP camera culls the third-person-only layer (10)");
        Check(fp.NearClipPlane == 0.3f && fp.FarClipPlane == 1000f, $"FirstPerson clip planes: {fp.NearClipPlane}/{fp.FarClipPlane}");
        Check(fp.Renders(9) && fp.Renders(0), "FP camera draws first-person-only (9) and default (0)");
        Check(!fp.Renders(10), "FP camera does not draw the third-person-only (10) head");

        var tp = FirstPersonCameraCulling.ProfileFor(FirstPersonCameraRole.ThirdPerson, layers);
        CheckEq(unchecked((uint)tp.CullingMask), 4294966783u, "OutPov camera m_Bits");
        CheckEq(tp.CullingMask, FirstPersonCameraCulling.MaskExcluding(9), "third-person camera culls the first-person-only layer (9)");
        Check(tp.NearClipPlane == 0.3f && tp.FarClipPlane == 1000f, "OutPov clip planes");
        Check(tp.Renders(10) && tp.Renders(0) && !tp.Renders(9), "third-person camera draws the head, not the headless layer");

        var face = FirstPersonCameraCulling.ProfileFor(FirstPersonCameraRole.FaceCloseup, layers);
        CheckEq(unchecked((uint)face.CullingMask), 4294966783u, "OutFace camera m_Bits");
        Check(face.NearClipPlane == 0.01f && face.FarClipPlane == 2f, $"OutFace clip planes: {face.NearClipPlane}/{face.FarClipPlane}");
        Check(face.Renders(10) && !face.Renders(9), "face close-up camera draws the head, culls the headless layer");

        // The masks follow the resolved layer pair, not the 9/10 constants.
        var custom = FirstPersonLayerSettings.ResolveVrm1(nameToLayer: name => name == "VRMFirstPersonOnly" ? 21 : 22);
        CheckEq(custom, new FirstPersonLayerPair(21, 22), "project layers 21/22");
        var customFp = FirstPersonCameraCulling.ProfileFor(FirstPersonCameraRole.FirstPerson, custom);
        Check(!customFp.Renders(22) && customFp.Renders(21) && customFp.Renders(9) && customFp.Renders(10),
            "custom rig culls 22 only; 9/10 stay drawable");
        var customTp = FirstPersonCameraCulling.ProfileFor(FirstPersonCameraRole.ThirdPerson, custom);
        Check(!customTp.Renders(21) && customTp.Renders(22), "custom third-person camera culls 21");

        // Unity masks are 32 bits wide.
        var threw = false;
        try
        {
            FirstPersonCameraCulling.MaskExcluding(32);
        }
        catch (ArgumentOutOfRangeException)
        {
            threw = true;
        }

        Check(threw, "MaskExcluding(32) rejected");
        CheckEq(FirstPersonCameraCulling.AllLayers, -1, "all layers = 0xFFFFFFFF");
        Check(FirstPersonCameraCulling.Renders(FirstPersonCameraCulling.AllLayers, 0), "all layers renders layer 0");
    }

    // ---------- FP2-02 ----------

    private static void Test_OtherViewerPass()
    {
        CheckEq(FirstPersonSemantics.GetOtherViewerAction(VrmFirstPersonFlag.FirstPersonOnly),
            FirstPersonVisibilityAction.Disable, "other viewer: firstPersonOnly → Disable");
        foreach (var flag in new[] { VrmFirstPersonFlag.Auto, VrmFirstPersonFlag.Both, VrmFirstPersonFlag.ThirdPersonOnly })
        {
            CheckEq(FirstPersonSemantics.GetOtherViewerAction(flag), FirstPersonVisibilityAction.Keep,
                $"other viewer: {flag} → Keep");
        }

        // The naive derivation GetAction(GetVisibility(flag, isSelf:false)) is wrong for thirdPersonOnly: it says
        // SetThirdPersonLayer although neither UniVRM path touches that renderer for other viewers
        // (VRM 0.x: setVisibility(true, true) → no-op; VRM 1.0: no branch at all).
        CheckEq(
            FirstPersonSemantics.GetAction(FirstPersonSemantics.GetVisibility(VrmFirstPersonFlag.ThirdPersonOnly, isSelf: false)),
            FirstPersonVisibilityAction.SetThirdPersonLayer,
            "naive derivation of the viewer action");
        CheckEq(
            FirstPersonSemantics.GetOtherViewerAction(VrmFirstPersonFlag.ThirdPersonOnly),
            FirstPersonVisibilityAction.Keep,
            "real viewer action for thirdPersonOnly");

        var (scene, doc) = BuildHeadScene(VrmSpecVersion.Vrm1);
        var viewer = scene.Resolve(doc, isSelf: false);

        CheckEq(Find(viewer, 4).ViewerAction, FirstPersonVisibilityAction.Keep, "glasses (thirdPersonOnly) kept for other viewers");
        CheckEq(Find(viewer, 4).PrimaryAction, FirstPersonVisibilityAction.SetThirdPersonLayer,
            "PrimaryAction is the owner-pass action; for thirdPersonOnly it is NOT the viewer action");
        CheckEq(Find(viewer, 5).ViewerAction, FirstPersonVisibilityAction.Disable, "prop (firstPersonOnly) disabled for other viewers");
        CheckEq(Find(viewer, 5).PrimaryAction, FirstPersonVisibilityAction.Disable, "prop PrimaryAction agrees for firstPersonOnly");
        CheckEq(Find(viewer, 3).ViewerAction, FirstPersonVisibilityAction.Keep, "face (auto) kept for other viewers");
        CheckEq(Find(viewer, 6).ViewerAction, FirstPersonVisibilityAction.Keep, "backpack (auto) kept for other viewers");

        var glasses = new FirstPersonRendererState { Layer = 0 };
        CheckEq(glasses.ApplyOtherViewer(VrmFirstPersonFlag.ThirdPersonOnly, VrmSpecVersion.Vrm1),
            FirstPersonVisibilityAction.Keep, "apply viewer action: thirdPersonOnly");
        Check(glasses.Enabled && glasses.Layer == 0 && glasses.InVisibleRenderers, "thirdPersonOnly untouched (layer 0 kept)");

        var vrm1Prop = new FirstPersonRendererState { Layer = 0 };
        CheckEq(vrm1Prop.ApplyOtherViewer(VrmFirstPersonFlag.FirstPersonOnly, VrmSpecVersion.Vrm1),
            FirstPersonVisibilityAction.Disable, "apply viewer action: firstPersonOnly (VRM1)");
        Check(!vrm1Prop.Enabled && vrm1Prop.Layer == 0, "VRM1 viewer: disabled, layer untouched");
        Check(!vrm1Prop.InVisibleRenderers, "VRM1 viewer: removed from VisibleRenderers (SetupAsync isSelf:false)");

        var vrm0Prop = new FirstPersonRendererState { Layer = 0 };
        CheckEq(vrm0Prop.ApplyOtherViewer(VrmFirstPersonFlag.FirstPersonOnly, VrmSpecVersion.Vrm0),
            FirstPersonVisibilityAction.Disable, "apply viewer action: firstPersonOnly (VRM0)");
        Check(!vrm0Prop.Enabled && vrm0Prop.Layer == 0 && vrm0Prop.InVisibleRenderers, "VRM0 viewer: disabled only");

        // RuntimeGltfInstance.ShowMeshes() enables every renderer still registered.
        vrm0Prop.ShowMeshes();
        Check(vrm0Prop.Enabled, "VRM0: a later ShowMeshes re-enables the renderer (VRM0 sample order is ShowMeshes → Setup)");
        vrm1Prop.ShowMeshes();
        Check(!vrm1Prop.Enabled, "VRM1: the removed renderer stays disabled (VRM10 sample order is SetupAsync → ShowMeshes)");
    }

    // ---------- FP2-03 ----------

    private static void Test_SetupGuard()
    {
        // VRM 1.0 SetupAsync: the layer pair is resolved BEFORE the m_done guard, i.e. on every call.
        var guard1 = new FirstPersonSetupGuard();
        var calls = 0;
        FirstPersonLayerPair Resolve()
        {
            calls++;
            return new FirstPersonLayerPair(30 + calls, 40 + calls);
        }

        Check(!guard1.Done, "guard starts open");
        Check(guard1.TryBeginVrm1(Resolve, out var first), "first VRM1 setup runs");
        CheckEq(first, new FirstPersonLayerPair(31, 41), "first layer resolution");
        Check(guard1.Done, "guard claimed");

        Check(!guard1.TryBeginVrm1(Resolve, out var second), "second VRM1 setup is guarded (m_done)");
        CheckEq(second, new FirstPersonLayerPair(32, 42), "layers are still resolved on the guarded call");
        CheckEq(calls, 2, "layer lookups happen on every SetupAsync call, guarded or not");

        // Same through the real resolver: with only one explicit layer, the other name is still looked up
        // on the guarded call (VRM10ObjectFirstPerson.SetupAsync resolves both before `if (m_done) return;`).
        var guard1b = new FirstPersonSetupGuard();
        var lookups = new List<string>();
        FirstPersonLayerPair ResolveReal() => FirstPersonLayerSettings.ResolveVrm1(31, null, name =>
        {
            lookups.Add(name);
            return name == "VRMThirdPersonOnly" ? 12 : -1;
        });

        Check(guard1b.TryBeginVrm1(ResolveReal, out var layers1), "VRM1 first call runs");
        CheckEq(layers1, new FirstPersonLayerPair(31, 12), "explicit 31 + named third-person 12");
        Check(!guard1b.TryBeginVrm1(ResolveReal, out var layers2), "VRM1 second call guarded");
        CheckEq(layers2, layers1, "same pair resolved again");
        Check(lookups.SequenceEqual(new[] { "VRMThirdPersonOnly", "VRMThirdPersonOnly" }),
            $"only the non-explicit name is looked up, twice: [{string.Join(",", lookups)}]");

        // VRM 0.x VRMFirstPerson.Setup(): SetupLayers() first (its own process-wide one-shot), then the guard.
        var guard0 = new FirstPersonSetupGuard();
        var bootstrap = new FirstPersonLayerBootstrap();
        var layerLookups = new List<string>();
        int Lookup(string name)
        {
            layerLookups.Add(name);
            return name == "VRMFirstPersonOnly" ? 21 : -1;
        }

        Check(guard0.TryBeginVrm0(bootstrap, Lookup, out var vrm0Layers), "first VRM0 setup runs");
        CheckEq(vrm0Layers, new FirstPersonLayerPair(21, 10), "VRM0 layers: named 21, missing third keeps 10");
        Check(layerLookups.SequenceEqual(new[] { "VRMFirstPersonOnly", "VRMThirdPersonOnly" }),
            $"SetupLayers looked up both names once: [{string.Join(",", layerLookups)}]");
        Check(bootstrap.HasResolved, "TriedSetupLayer set");

        Check(!guard0.TryBeginVrm0(bootstrap, Lookup, out var vrm0Again), "second VRM0 setup is guarded (m_done)");
        CheckEq(layerLookups.Count, 2, "the guarded call does not query the layer table again");
        CheckEq(vrm0Again, vrm0Layers, "layers unchanged on the guarded call");
    }

    // ---------- FP2-04 ----------

    private static void Test_HeadlessLifecycle()
    {
        Check(FirstPersonSemantics.HeadlessRendererStartsEnabled(VrmSpecVersion.Vrm0),
            "VRM0: headless renderer enabled at creation (AddComponent default)");
        Check(!FirstPersonSemantics.HeadlessRendererStartsEnabled(VrmSpecVersion.Vrm1),
            "VRM1: headless renderer created with enabled = false");

        var layers = new FirstPersonLayerPair(9, 10);

        var (scene0, doc0) = BuildHeadScene(VrmSpecVersion.Vrm0);
        var face0 = Find(scene0.Resolve(doc0, isSelf: true), 3);
        Check(face0.Decision.GeneratesHeadlessMesh, "VRM0 auto split generates the headless mesh");
        Check(face0.HeadlessStartsEnabled, "VRM0 headless starts enabled");
        var headless0 = FirstPersonRendererState.ForHeadless(face0, layers);
        CheckEq(headless0.Layer, 9, "VRM0 headless → first-person-only layer");
        Check(headless0.Enabled, "VRM0 headless is enabled right away");
        var original0 = new FirstPersonRendererState { Layer = 0 };
        original0.Apply(face0.PrimaryAction, layers);
        Check(original0.Enabled && original0.Layer == 10, "VRM0 original → third-person-only layer, still enabled");

        var (scene1, doc1) = BuildHeadScene(VrmSpecVersion.Vrm1);
        var face1 = Find(scene1.Resolve(doc1, isSelf: true), 3);
        Check(face1.Decision.GeneratesHeadlessMesh, "VRM1 auto split generates the headless mesh");
        Check(!face1.HeadlessStartsEnabled, "VRM1 headless starts disabled");
        var headless1 = FirstPersonRendererState.ForHeadless(face1, layers);
        CheckEq(headless1.Layer, 9, "VRM1 headless → first-person-only layer");
        Check(!headless1.Enabled, "VRM1 headless created disabled");
        Check(headless1.InVisibleRenderers, "VRM1 headless is runtime.AddRenderer'ed → still in VisibleRenderers");
        headless1.ShowMeshes();
        Check(headless1.Enabled, "ShowMeshes() after SetupAsync enables the headless renderer (VRM10 sample order)");

        var threw = false;
        try
        {
            FirstPersonRendererState.ForHeadless(Find(scene0.Resolve(doc0, isSelf: true), 6), layers);
        }
        catch (InvalidOperationException)
        {
            threw = true;
        }

        Check(threw, "ForHeadless on a renderer without a split is rejected");

        // VRM 1.0 has no zero-triangle gate; VRM 0.x drops an erased mesh with no triangle left.
        var (scene1Empty, doc1Empty) = BuildHeadScene(VrmSpecVersion.Vrm1, keptTriangles: false);
        var face1Empty = Find(scene1Empty.Resolve(doc1Empty, isSelf: true), 3);
        Check(face1Empty.Decision.GeneratesHeadlessMesh, "VRM1: headless generated even when every triangle was erased");

        var (scene0Empty, doc0Empty) = BuildHeadScene(VrmSpecVersion.Vrm0, keptTriangles: false);
        var face0Empty = Find(scene0Empty.Resolve(doc0Empty, isSelf: true), 3);
        Check(!face0Empty.Decision.GeneratesHeadlessMesh, "VRM0: erased mesh with zero triangles is dropped");
        CheckEq(face0Empty.Decision.Primary, FirstPersonVisibility.ThirdPersonOnly, "VRM0 dropped headless → original still third-person-only");
        CheckEq(face0Empty.PrimaryAction, FirstPersonVisibilityAction.SetThirdPersonLayer, "VRM0 dropped headless: original still moves to layer 10");
        Check(!face0Empty.HeadlessStartsEnabled, "no headless → no headless enabled state");
    }

    // ---------- FP2-05 ----------

    private static void Test_Viewpoint()
    {
        CheckEq(FirstPersonViewpoint.HumanBodyBonesHead, 10,
            "VRMFirstPerson.SetDefault → Animator.GetBoneTransform((HumanBodyBones)10) = Head");
        CheckVec(FirstPersonViewpoint.DefaultOffset, new Vector3(0f, 0.06f, 0f), "SetDefault FirstPersonOffset (0, 0.06, 0)");

        // 0 root, 1 head at (0, 1.5, 0), unrotated → TransformPoint((0, 0.06, 0)) = (0, 1.56, 0)
        var upright = new Skeleton(new[]
        {
            new SkeletonNode(),
            new SkeletonNode { ParentIndex = 0, LocalPosition = new Vector3(0f, 1.5f, 0f) },
        });
        CheckVec(FirstPersonViewpoint.EyePoint(upright, 1, FirstPersonViewpoint.DefaultOffset),
            new Vector3(0f, 1.56f, 0f), "eye = head.TransformPoint(head-local offset)");

        // Head rotated +90° about X and scaled 2:
        // (0, 0.06, 0) → scale → (0, 0.12, 0) → rotate → (0, 0, 0.12) → translate (0, 1.5, 0).
        var tilted = new Skeleton(new[]
        {
            new SkeletonNode(),
            new SkeletonNode
            {
                ParentIndex = 0,
                LocalPosition = new Vector3(0f, 1.5f, 0f),
                LocalRotation = Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 2f),
                LocalScale = new Vector3(2f, 2f, 2f),
            },
        });
        CheckVec(FirstPersonViewpoint.EyePoint(tilted, 1, FirstPersonViewpoint.DefaultOffset),
            new Vector3(0f, 1.5f, 0.12f), "offset lives in the first-person bone's local space (scaled + rotated)");

        // ... not in root space: VrmGeometryBackup's root-local round-trip would put the eye at (0, 0.06, 0) here.
        // Known inconsistency inside UniVRM; the clean-room follows the editor gizmo + VRM 1.0 look-at origin.
        Check(!Near(FirstPersonViewpoint.EyePoint(tilted, 1, FirstPersonViewpoint.DefaultOffset), new Vector3(0f, 0.06f, 0f)),
            "offset is not root-local (VrmGeometryBackup treats it as root space — documented UniVRM inconsistency)");

        // Doc overload: VRM 0.x firstPersonBoneOffset and VRM 1.0 lookAt.offsetFromHeadBone both land in
        // VrmDoc.LookAt.OffsetFromHead.
        var doc = new VrmDoc();
        doc.LookAt.OffsetFromHead = new Vector3(0f, 0.05f, 0.02f);
        CheckVec(FirstPersonViewpoint.EyePoint(tilted, 1, doc),
            FirstPersonViewpoint.EyePoint(tilted, 1, new Vector3(0f, 0.05f, 0.02f)),
            "doc overload uses VrmDoc.LookAt.OffsetFromHead");
        CheckVec(FirstPersonViewpoint.EyePoint(upright, 1, doc), new Vector3(0f, 1.55f, 0.02f), "doc eye point on the upright head");

        var threw = false;
        try
        {
            FirstPersonViewpoint.EyePoint(upright, 7, FirstPersonViewpoint.DefaultOffset);
        }
        catch (ArgumentOutOfRangeException)
        {
            threw = true;
        }

        Check(threw, "first-person bone index outside the skeleton is rejected");
    }

    // ---------- FP2-06 ----------

    private static void Test_SubmeshErase()
    {
        var skeleton = new Skeleton(new[]
        {
            new SkeletonNode(),                     // 0 root
            new SkeletonNode { ParentIndex = 0 },   // 1 hips
            new SkeletonNode { ParentIndex = 1 },   // 2 head
            new SkeletonNode { ParentIndex = 2 },   // 3 hair (under head)
            new SkeletonNode { ParentIndex = 1 },   // 4 hand
        });
        const int head = 2;

        // SkinnedMeshRenderer.bones → SMR-local bone indices: 0 = hair, 1 = head, 2 = hand, 3 = hips.
        var bones = new[] { 3, 2, 4, 1 };
        var erase = new HashSet<int>(FirstPersonAutoSplit.GetEraseBoneIndices(skeleton, bones, head));
        Check(erase.SetEquals(new[] { 0, 1 }), $"erase bone indices: [{string.Join(",", erase)}]");

        // vertex → bone index: v0 hair (erased), v1 hand (kept), v2 hips (kept), v3 head (erased)
        var weights = new[]
        {
            SkinnedVertexWeights.FromBone(0),
            SkinnedVertexWeights.FromBone(2),
            SkinnedVertexWeights.FromBone(3),
            SkinnedVertexWeights.FromBone(1),
        };

        IReadOnlyList<int>[] submeshes =
        {
            new[] { 0, 1, 2 }, // touches the erased hair vertex → whole triangle dropped
            new[] { 1, 2, 1 }, // all kept → survives in order
        };

        var erased = FirstPersonAutoSplit.EraseSubmeshes(submeshes, weights, erase);
        CheckEq(erased.Length, 2, "submesh count preserved");
        Check(erased[0].Length == 0, "submesh 0 fully erased");
        Check(erased[1].SequenceEqual(submeshes[1]), "submesh 1 kept in triangle order (vertices never re-indexed)");
        Check(FirstPersonAutoSplit.KeptAnyTriangle(erased), "one triangle survives → VRM0 headless mesh is kept");

        // Every submesh loses everything → VRM 0.x drops the erased mesh; VRM 1.0 does not.
        IReadOnlyList<int>[] allErased = { new[] { 0, 3, 1 }, new[] { 0, 1, 2 } };
        var none = FirstPersonAutoSplit.EraseSubmeshes(allErased, weights, erase);
        Check(!FirstPersonAutoSplit.KeptAnyTriangle(none), "nothing survives");
        var kept = FirstPersonAutoSplit.KeptAnyTriangle(erased);
        Check(FirstPersonSemantics.Resolve(VrmFirstPersonFlag.Auto, isSelf: true, FirstPersonRendererKind.SkinnedMesh,
            headAffected: true, VrmSpecVersion.Vrm0, keptTriangles: kept).GeneratesHeadlessMesh, "VRM0 keeps the headless mesh");
        var vrm0Dropped = FirstPersonSemantics.Resolve(VrmFirstPersonFlag.Auto, isSelf: true, FirstPersonRendererKind.SkinnedMesh,
            headAffected: true, VrmSpecVersion.Vrm0, keptTriangles: false);
        Check(!vrm0Dropped.GeneratesHeadlessMesh && vrm0Dropped.Primary == FirstPersonVisibility.ThirdPersonOnly,
            "VRM0: gate false → no headless renderer, original still third-person-only");
        var vrm1Kept = FirstPersonSemantics.Resolve(VrmFirstPersonFlag.Auto, isSelf: true, FirstPersonRendererKind.SkinnedMesh,
            headAffected: true, VrmSpecVersion.Vrm1, keptTriangles: false);
        Check(vrm1Kept.GeneratesHeadlessMesh, "VRM1: no zero-triangle gate");

        // Missing bone weights erase every triangle (BoneMeshEraser.ExcludeTriangles leaves result = 0).
        var noWeights = FirstPersonAutoSplit.EraseSubmeshes(submeshes, Array.Empty<SkinnedVertexWeights>(), erase);
        Check(noWeights[0].Length == 0 && noWeights[1].Length == 0, "empty weight buffer erases every submesh");
        Check(!FirstPersonAutoSplit.KeptAnyTriangle(noWeights), "empty weight buffer → nothing kept");

        // An empty submesh stays empty, and an empty erase set keeps everything.
        IReadOnlyList<int>[] withEmpty = { Array.Empty<int>(), new[] { 1, 2, 1 } };
        var withEmptyErased = FirstPersonAutoSplit.EraseSubmeshes(withEmpty, weights, erase);
        Check(withEmptyErased[0].Length == 0 && withEmptyErased[1].SequenceEqual(withEmpty[1]), "empty submesh stays empty");
        var noErase = FirstPersonAutoSplit.EraseSubmeshes(submeshes, weights, new HashSet<int>());
        Check(noErase[0].SequenceEqual(submeshes[0]) && noErase[1].SequenceEqual(submeshes[1]), "empty erase set keeps everything");
    }

    // ---------- FP2-07 ----------

    private static void Test_RigEndToEnd()
    {
        // Sample rig: Camera.main is the first-person camera, every other camera is third-person.
        var manager = new FirstPersonCameraManager();
        manager.Reset(new[] { 11, 12, 13 }, mainCameraId: 11);
        CheckEq(manager.FirstPersonCameraId, 11, "Camera.main → first-person camera");
        Check(manager.ThirdPersonCameraIds.SequenceEqual(new[] { 12, 13 }),
            $"other cameras are third-person: [{string.Join(",", manager.ThirdPersonCameraIds)}]");

        var layers = FirstPersonLayerSettings.ResolveVrm1();
        var fp = FirstPersonCameraCulling.ProfileFor(FirstPersonCameraRole.FirstPerson, layers);
        var tp = FirstPersonCameraCulling.ProfileFor(FirstPersonCameraRole.ThirdPerson, layers);

        var (scene, doc) = BuildHeadScene(VrmSpecVersion.Vrm1);
        var face = Find(scene.Resolve(doc, isSelf: true), 3);

        var head = new FirstPersonRendererState { Layer = 0 };
        head.Apply(face.PrimaryAction, layers);
        var headless = FirstPersonRendererState.ForHeadless(face, layers);
        headless.ShowMeshes(); // VRM10 sample order: SetupAsync → ShowMeshes

        CheckEq(head.Layer, layers.ThirdPersonOnly, "head layer = VRMThirdPersonOnly (10)");
        CheckEq(headless.Layer, layers.FirstPersonOnly, "headless layer = VRMFirstPersonOnly (9)");
        Check(head.Enabled && headless.Enabled, "both renderers enabled after ShowMeshes");

        // Anti head clipping: the first-person camera cannot draw the head (culled by layer) but draws the
        // erased headless mesh; the third-person cameras are the mirror image.
        Check(!fp.Renders(head.Layer), "FP camera culls the third-person-only head layer");
        Check(fp.Renders(headless.Layer), "FP camera draws the first-person-only headless mesh");
        Check(tp.Renders(head.Layer), "third-person camera draws the head");
        Check(!tp.Renders(headless.Layer), "third-person camera culls the headless mesh");
        Check(fp.Renders(0), "default layer (everything else) stays visible to the FP camera");

        var faceCamera = FirstPersonCameraCulling.ProfileFor(FirstPersonCameraRole.FaceCloseup, layers);
        Check(faceCamera.Renders(head.Layer) && !faceCamera.Renders(headless.Layer),
            "face close-up camera sees the head, not the headless mesh");
    }
}

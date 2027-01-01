using System.Globalization;
using System.Numerics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace FuFuVrm.Avalonia;

/// <summary>
/// Screen-projected 3D debug gizmo overlay drawn cleanly above both OpenGL and 2D fallback viewports:
/// Humanoid Skeleton &amp; BoxMan, SpringBone chains, 5 Collider shapes, LookAt ray/TargetMover ball,
/// ClothGrid mesh wireframe, and FaceCamera PiP chrome frame.
/// </summary>
internal sealed class DebugGizmoOverlay(VrmCharacterView owner) : Control
{
    private static readonly Pen SecondaryBonePen = new(new SolidColorBrush(Color.FromArgb(120, 148, 163, 184)), 1.0);
    private static readonly Pen HumanoidBonePen = new(new SolidColorBrush(Color.FromArgb(220, 57, 197, 187)), 2.0);
    private static readonly Pen SelectedBonePen = new(new SolidColorBrush(Color.FromArgb(255, 251, 191, 36)), 3.2);
    private static readonly Pen BoxManPen = new(new SolidColorBrush(Color.FromArgb(215, 56, 189, 248)), 1.5);
    private static readonly IBrush BoxManFill = new SolidColorBrush(Color.FromArgb(58, 56, 189, 248));
    private static readonly Pen SpringPen = new(new SolidColorBrush(Color.FromArgb(230, 245, 158, 11)), 2.0);
    private static readonly Pen SpringSelectedPen = new(new SolidColorBrush(Color.FromArgb(255, 255, 42, 133)), 3.0);
    private static readonly Pen ColliderPen = new(new SolidColorBrush(Color.FromArgb(205, 34, 211, 238)), 1.25);
    private static readonly Pen ColliderInsidePen = new(new SolidColorBrush(Color.FromArgb(210, 192, 132, 252)), 1.25);
    private static readonly Pen LookAtRayPen = new(new SolidColorBrush(Color.FromArgb(235, 74, 222, 128)), 2.0);
    private static readonly IBrush LookAtBallFill = new SolidColorBrush(Color.FromArgb(180, 74, 222, 128));
    private static readonly Pen ClothPen = new(new SolidColorBrush(Color.FromArgb(220, 244, 114, 182)), 1.4);
    private static readonly IBrush ClothQuadFill = new SolidColorBrush(Color.FromArgb(72, 244, 114, 182));
    private static readonly Pen PipBorderPen = new(new SolidColorBrush(Color.FromArgb(210, 57, 197, 187)), 1.6);
    private static readonly IBrush PipLabelBg = new SolidColorBrush(Color.FromArgb(175, 15, 23, 42));
    private static readonly IBrush JointFill = new SolidColorBrush(Color.FromArgb(230, 57, 197, 187));
    private static readonly IBrush SelectedFill = new SolidColorBrush(Color.FromArgb(255, 251, 191, 36));

    public override void Render(DrawingContext context)
    {
        var opts = owner.DebugOverlay;
        if (!opts.AnyOverlayVisible) return;
        var w = Bounds.Width;
        var h = Bounds.Height;
        if (w <= 4 || h <= 4) return;

        var runtime = owner.Runtime;
        var pose = runtime.Pose;
        var camera = owner.GetActiveRenderCamera();

        bool Project(Vector3 world, out Point pt)
        {
            if (camera.TryProjectToScreen(world, w, h, out var sp) &&
                float.IsFinite(sp.X) && float.IsFinite(sp.Y))
            {
                pt = new Point(sp.X, sp.Y);
                return true;
            }
            pt = default;
            return false;
        }

        if (opts.ShowBoxMan) DrawBoxMan(context, pose, Project);
        if (opts.ShowSkeleton) DrawSkeleton(context, pose, opts.SelectedBone, Project);
        if (opts.ShowColliders) DrawColliders(context, pose, Project);
        if (opts.ShowSpringBones) DrawSpringBones(context, runtime, opts.SelectedSpringChainIndex, Project);
        if (opts.ShowCloth && runtime.Cloth.Enabled) DrawCloth(context, runtime, Project);
        if (opts.ShowLookAt) DrawLookAt(context, runtime, opts, Project);
        if (opts.ShowFaceCameraPiP) DrawFaceCameraFrame(context, opts, w, h);
    }

    private static void DrawSkeleton(DrawingContext ctx, AvatarPose pose, HumanoidBone? selectedBone, ProjectFn project)
    {
        var doc = pose.Document;
        var humanoidNodes = new Dictionary<int, HumanoidBone>();
        foreach (var (bone, idx) in doc.HumanoidBones) humanoidNodes[idx] = bone;

        for (var i = 0; i < doc.Nodes.Count; i++)
        {
            var parent = doc.Nodes[i].ParentIndex;
            if ((uint)parent >= (uint)doc.Nodes.Count) continue;
            var p0 = pose.GetNodeWorldPosition(parent);
            var p1 = pose.GetNodeWorldPosition(i);
            if (!project(p0, out var s0) || !project(p1, out var s1)) continue;
            var isHuman = humanoidNodes.ContainsKey(i) && humanoidNodes.ContainsKey(parent);
            var isSelected = selectedBone is { } sb &&
                             ((humanoidNodes.TryGetValue(i, out var bi) && bi == sb) ||
                              (humanoidNodes.TryGetValue(parent, out var bp) && bp == sb));
            ctx.DrawLine(isSelected ? SelectedBonePen : (isHuman ? HumanoidBonePen : SecondaryBonePen), s0, s1);
        }

        foreach (var (bone, nodeIdx) in doc.HumanoidBones)
        {
            if ((uint)nodeIdx >= (uint)pose.WorldMatrices.Length) continue;
            if (!project(pose.GetNodeWorldPosition(nodeIdx), out var pt)) continue;
            var isSel = selectedBone == bone;
            ctx.DrawEllipse(isSel ? SelectedFill : JointFill, null, pt, isSel ? 5.5 : 3.0, isSel ? 5.5 : 3.0);
            if (isSel)
            {
                var ft = new FormattedText(bone.ToString(), CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                    Typeface.Default, 11, SelectedFill);
                ctx.DrawText(ft, new Point(pt.X + 8, pt.Y - 7));
            }
        }
    }

    private static void DrawBoxMan(DrawingContext ctx, AvatarPose pose, ProjectFn project)
    {
        var doc = pose.Document;
        ReadOnlySpan<(HumanoidBone A, HumanoidBone B, float Width)> segments =
        [
            (HumanoidBone.Hips, HumanoidBone.Spine, 0.14f),
            (HumanoidBone.Spine, HumanoidBone.Chest, 0.16f),
            (HumanoidBone.Chest, HumanoidBone.Neck, 0.14f),
            (HumanoidBone.Neck, HumanoidBone.Head, 0.11f),
            (HumanoidBone.LeftUpperArm, HumanoidBone.LeftLowerArm, 0.055f),
            (HumanoidBone.LeftLowerArm, HumanoidBone.LeftHand, 0.045f),
            (HumanoidBone.RightUpperArm, HumanoidBone.RightLowerArm, 0.055f),
            (HumanoidBone.RightLowerArm, HumanoidBone.RightHand, 0.045f),
            (HumanoidBone.LeftUpperLeg, HumanoidBone.LeftLowerLeg, 0.075f),
            (HumanoidBone.LeftLowerLeg, HumanoidBone.LeftFoot, 0.06f),
            (HumanoidBone.RightUpperLeg, HumanoidBone.RightLowerLeg, 0.075f),
            (HumanoidBone.RightLowerLeg, HumanoidBone.RightFoot, 0.06f)
        ];

        var scale = pose.RootScale;
        foreach (var (a, b, halfW) in segments)
        {
            if (!pose.TryGetHumanoidWorldPosition(a, out var pa) || !pose.TryGetHumanoidWorldPosition(b, out var pb)) continue;
            if (!project(pa, out var sa) || !project(pb, out var sb)) continue;
            var dir = sb - sa;
            var len = Math.Sqrt(dir.X * dir.X + dir.Y * dir.Y);
            if (len < 2.0) continue;
            var perp = new global::Avalonia.Vector(-dir.Y / len, dir.X / len);
            var pxHalf = Math.Clamp(len * (halfW * scale / MathF.Max(0.05f, Vector3.Distance(pa, pb))), 4.0, 26.0);
            var geo = new StreamGeometry();
            using (var g = geo.Open())
            {
                g.BeginFigure(sa + perp * pxHalf, true);
                g.LineTo(sb + perp * (pxHalf * 0.78));
                g.LineTo(sb - perp * (pxHalf * 0.78));
                g.LineTo(sa - perp * pxHalf);
                g.EndFigure(true);
            }
            ctx.DrawGeometry(BoxManFill, BoxManPen, geo);
        }
    }

    private static void DrawSpringBones(DrawingContext ctx, AvatarRuntime runtime, int selectedChain, ProjectFn project)
    {
        var segs = runtime.SpringBones.GetDebugSegments(runtime.Pose);
        foreach (var s in segs)
        {
            if (!project(s.HeadWorld, out var p0) || !project(s.TailWorld, out var p1)) continue;
            var pen = s.ChainIndex == selectedChain ? SpringSelectedPen : SpringPen;
            ctx.DrawLine(pen, p0, p1);
            var rPx = EstimateScreenRadius(s.TailWorld, s.HitRadius * runtime.Pose.RootScale, project, p1);
            ctx.DrawEllipse(null, pen, p1, Math.Clamp(rPx, 2.5, 22.0), Math.Clamp(rPx, 2.5, 22.0));
        }
    }

    private static void DrawColliders(DrawingContext ctx, AvatarPose pose, ProjectFn project)
    {
        var doc = pose.Document;
        foreach (var col in doc.Colliders)
        {
            if ((uint)col.NodeIndex >= (uint)pose.WorldMatrices.Length) continue;
            var world = pose.WorldMatrices[col.NodeIndex];
            var scale = MathF.Max(0.001f, VrmMath.MaxAbsComponent(VrmMath.ExtractLossyScale(world)));
            var p0 = Vector3.Transform(col.Offset, world);
            var r = col.Radius * scale;
            var isInside = col.Shape is VrmColliderShape.SphereInside or VrmColliderShape.CapsuleInside;
            var pen = isInside ? ColliderInsidePen : ColliderPen;

            switch (col.Shape)
            {
                case VrmColliderShape.Sphere:
                case VrmColliderShape.SphereInside:
                    DrawWireSphere(ctx, p0, r, pen, project);
                    break;
                case VrmColliderShape.Capsule:
                case VrmColliderShape.CapsuleInside:
                    var p1 = Vector3.Transform(col.Tail, world);
                    DrawWireSphere(ctx, p0, r, pen, project);
                    DrawWireSphere(ctx, p1, r, pen, project);
                    if (project(p0, out var sp0) && project(p1, out var sp1))
                        ctx.DrawLine(pen, sp0, sp1);
                    break;
                case VrmColliderShape.Plane:
                    var normal = VrmMath.SafeNormalize(Vector3.TransformNormal(col.Tail, world), Vector3.UnitY);
                    var tangent = VrmMath.NormalizeSafe(Vector3.Cross(normal, MathF.Abs(normal.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX));
                    var bitangent = Vector3.Cross(normal, tangent);
                    const float e = 0.16f;
                    Span<Vector3> corners =
                    [
                        p0 + (tangent + bitangent) * e,
                        p0 + (tangent - bitangent) * e,
                        p0 + (-tangent - bitangent) * e,
                        p0 + (-tangent + bitangent) * e
                    ];
                    for (var k = 0; k < 4; k++)
                        if (project(corners[k], out var a) && project(corners[(k + 1) % 4], out var b))
                            ctx.DrawLine(pen, a, b);
                    if (project(p0, out var pc) && project(p0 + normal * 0.15f, out var pn))
                        ctx.DrawLine(pen, pc, pn);
                    break;
            }
        }
    }

    private static void DrawWireSphere(DrawingContext ctx, Vector3 center, float radius, Pen pen, ProjectFn project)
    {
        if (radius <= 1e-4f) return;
        const int segs = 16;
        DrawCircle(ctx, center, Vector3.UnitX * radius, Vector3.UnitY * radius, segs, pen, project);
        DrawCircle(ctx, center, Vector3.UnitX * radius, Vector3.UnitZ * radius, segs, pen, project);
        DrawCircle(ctx, center, Vector3.UnitY * radius, Vector3.UnitZ * radius, segs, pen, project);
    }

    private static void DrawCircle(DrawingContext ctx, Vector3 center, Vector3 u, Vector3 v, int segs, Pen pen, ProjectFn project)
    {
        Point prev = default;
        var hasPrev = false;
        for (var i = 0; i <= segs; i++)
        {
            var a = i * (MathF.PI * 2f / segs);
            var world = center + u * MathF.Cos(a) + v * MathF.Sin(a);
            if (project(world, out var pt))
            {
                if (hasPrev) ctx.DrawLine(pen, prev, pt);
                prev = pt;
                hasPrev = true;
            }
            else hasPrev = false;
        }
    }

    private static void DrawCloth(DrawingContext ctx, AvatarRuntime runtime, ProjectFn project)
    {
        var cloth = runtime.Cloth;
        if (!cloth.IsInitialized) return;
        var pts = cloth.WorldPositions;
        var rows = cloth.Rows;
        var cols = cloth.Cols;
        for (var r = 0; r < rows - 1; r++)
        {
            for (var c = 0; c < cols - 1; c++)
            {
                if (!project(pts[r * cols + c], out var p00) ||
                    !project(pts[r * cols + c + 1], out var p01) ||
                    !project(pts[(r + 1) * cols + c + 1], out var p11) ||
                    !project(pts[(r + 1) * cols + c], out var p10)) continue;

                var geo = new StreamGeometry();
                using (var g = geo.Open())
                {
                    g.BeginFigure(p00, true);
                    g.LineTo(p01);
                    g.LineTo(p11);
                    g.LineTo(p10);
                    g.EndFigure(true);
                }
                ctx.DrawGeometry(ClothQuadFill, ClothPen, geo);
            }
        }
    }

    private static void DrawLookAt(DrawingContext ctx, AvatarRuntime runtime, VrmDebugOverlayOptions opts, ProjectFn project)
    {
        var pose = runtime.Pose;
        if (!pose.Document.TryGetHumanoidNode(HumanoidBone.Head, out var headIdx) ||
            (uint)headIdx >= (uint)pose.WorldMatrices.Length) return;

        var origin = Vector3.Transform(pose.Document.LookAt.OffsetFromHeadBone, pose.WorldMatrices[headIdx]);
        var yaw = runtime.LookAt.CurrentYawDegrees * VrmMath.DegToRad + pose.RootYawRadians;
        var pitch = runtime.LookAt.CurrentPitchDegrees * VrmMath.DegToRad;
        var dir = new Vector3(
            MathF.Sin(yaw) * MathF.Cos(pitch),
            MathF.Sin(pitch),
            MathF.Cos(yaw) * MathF.Cos(pitch));
        var target = opts.EnableTargetMover ? opts.TargetMoverWorldPosition : origin + dir * 1.1f;

        if (project(origin, out var s0) && project(target, out var s1))
        {
            ctx.DrawEllipse(LookAtBallFill, LookAtRayPen, s0, 4, 4);
            ctx.DrawLine(LookAtRayPen, s0, s1);
            ctx.DrawEllipse(LookAtBallFill, LookAtRayPen, s1, 7, 7);
        }
    }

    private static void DrawFaceCameraFrame(DrawingContext ctx, VrmDebugOverlayOptions opts, double w, double h)
    {
        var size = Math.Clamp(opts.FaceCameraSizeDip, 96, (int)Math.Min(w, h) / 2);
        var rect = new Rect(14, h - size - 14, size, size);
        ctx.DrawRectangle(null, PipBorderPen, rect, 8, 8);
        var badgeRect = new Rect(rect.X + 6, rect.Y + 6, 86, 20);
        ctx.DrawRectangle(PipLabelBg, null, badgeRect, 4, 4);
        var ft = new FormattedText("Face Camera", CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            Typeface.Default, 11, Brushes.White);
        ctx.DrawText(ft, new Point(badgeRect.X + 8, badgeRect.Y + 3));
    }

    private static double EstimateScreenRadius(Vector3 center, float worldRadius, ProjectFn project, Point centerScreen)
    {
        if (worldRadius <= 1e-4f) return 3.0;
        if (project(center + Vector3.UnitY * worldRadius, out var edge))
        {
            var dx = edge.X - centerScreen.X;
            var dy = edge.Y - centerScreen.Y;
            return Math.Sqrt(dx * dx + dy * dy);
        }
        return 4.0;
    }

    private delegate bool ProjectFn(Vector3 world, out Point pt);
}

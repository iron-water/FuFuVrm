using System.Numerics;
using SkiaSharp;

namespace FuFuVrm.Avalonia;

/// <summary>
/// Lightweight SkiaSharp 2D articulated fallback renderer used when hardware OpenGL/ANGLE
/// is unavailable, software rendering is enabled, or reduced-motion mode is forced.
/// Projects the live 3D skeleton, SpringBone twin-tails, LookAt gaze, and 2-Bone IK arms
/// so the character remains expressive and interactive without a GPU.
/// </summary>
public static class Fallback2DAvatarPainter
{
    public static void Draw(
        SKCanvas canvas,
        AvatarRuntime runtime,
        StageCamera camera,
        ToonShaderStyle style,
        float width,
        float height)
    {
        if (width <= 2 || height <= 2) return;
        var pose = runtime.Pose;

        bool P(HumanoidBone bone, out SKPoint pt)
        {
            if (pose.TryGetHumanoidWorldPosition(bone, out var w) &&
                camera.TryProjectToScreen(w, width, height, out var s))
            {
                pt = new SKPoint(s.X, s.Y);
                return true;
            }
            pt = default;
            return false;
        }

        bool PNode(int nodeIdx, out SKPoint pt)
        {
            var w = pose.GetNodeWorldPosition(nodeIdx);
            if (camera.TryProjectToScreen(w, width, height, out var s))
            {
                pt = new SKPoint(s.X, s.Y);
                return true;
            }
            pt = default;
            return false;
        }

        var inkColor = ToSkColor(style.OutlineColor, 255);
        var tealColor = new SKColor(0x39, 0xC5, 0xBB);
        var tealShade = new SKColor(0x1B, 0x76, 0x8F);
        var magentaColor = new SKColor(0xFF, 0x2A, 0x85);
        var skinColor = new SKColor(0xFC, 0xE6, 0xDA);
        var blouseColor = new SKColor(0xDE, 0xE8, 0xF5);
        var darkOutfit = new SKColor(0x1D, 0x22, 0x33);

        var scale = MathF.Min(width, height) / 420f;

        using var inkStroke = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            Color = inkColor,
            StrokeCap = SKStrokeCap.Round,
            StrokeJoin = SKStrokeJoin.Round
        };
        using var fill = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill };

        // 1. Back SpringBone chains (twin-tails).
        foreach (var chain in runtime.Document.SpringBoneChains)
        {
            if (!chain.Name.Contains("Tail", StringComparison.OrdinalIgnoreCase) && chain.JointNodeIndices.Length < 4)
                continue;
            DrawSpringRibbon(canvas, chain, PNode, tealColor, tealShade, inkColor, 22f * scale, 6f * scale);
        }

        // 2. Torso & Cyber Skirt.
        if (P(HumanoidBone.Hips, out var hips) && P(HumanoidBone.UpperChest, out var chest))
        {
            using var skirtPath = new SKPath();
            skirtPath.MoveTo(hips.X - 24f * scale, hips.Y - 4f * scale);
            skirtPath.LineTo(hips.X + 24f * scale, hips.Y - 4f * scale);
            skirtPath.LineTo(hips.X + 46f * scale, hips.Y + 56f * scale);
            skirtPath.LineTo(hips.X - 46f * scale, hips.Y + 56f * scale);
            skirtPath.Close();
            fill.Color = darkOutfit;
            canvas.DrawPath(skirtPath, fill);
            inkStroke.StrokeWidth = 3f * scale;
            canvas.DrawPath(skirtPath, inkStroke);

            using var torsoPath = new SKPath();
            torsoPath.MoveTo(chest.X - 24f * scale, chest.Y);
            torsoPath.LineTo(chest.X + 24f * scale, chest.Y);
            torsoPath.LineTo(hips.X + 22f * scale, hips.Y + 2f * scale);
            torsoPath.LineTo(hips.X - 22f * scale, hips.Y + 2f * scale);
            torsoPath.Close();
            fill.Color = blouseColor;
            canvas.DrawPath(torsoPath, fill);
            canvas.DrawPath(torsoPath, inkStroke);

            // Cyan tie.
            foreach (var chain in runtime.Document.SpringBoneChains)
            {
                if (chain.Name.Contains("Tie", StringComparison.OrdinalIgnoreCase))
                    DrawSpringRibbon(canvas, chain, PNode, tealColor, tealShade, inkColor, 10f * scale, 13f * scale);
            }
        }

        // 3. Articulated IK Arms.
        DrawArm(canvas, P, HumanoidBone.LeftUpperArm, HumanoidBone.LeftLowerArm, HumanoidBone.LeftHand, skinColor, darkOutfit, tealColor, inkColor, scale);
        DrawArm(canvas, P, HumanoidBone.RightUpperArm, HumanoidBone.RightLowerArm, HumanoidBone.RightHand, skinColor, darkOutfit, tealColor, inkColor, scale);

        // 4. Head, Hair, Headset, Blinking Eyes & Rim Glow.
        if (P(HumanoidBone.Head, out var head))
        {
            var headR = 30f * scale;
            var center = new SKPoint(head.X, head.Y - 12f * scale);

            // Hair ties.
            fill.Color = magentaColor;
            canvas.DrawRect(center.X - headR * 1.38f, center.Y - headR * 0.9f, 12f * scale, 16f * scale, fill);
            canvas.DrawRect(center.X + headR * 1.0f, center.Y - headR * 0.9f, 12f * scale, 16f * scale, fill);

            // Face oval.
            fill.Color = skinColor;
            canvas.DrawOval(center, new SKSize(headR * 0.94f, headR * 1.02f), fill);
            inkStroke.StrokeWidth = 3f * scale;
            canvas.DrawOval(center, new SKSize(headR * 0.94f, headR * 1.02f), inkStroke);

            // Stylized bangs cap.
            using var bangs = new SKPath();
            bangs.AddArc(new SKRect(center.X - headR * 1.08f, center.Y - headR * 1.12f, center.X + headR * 1.08f, center.Y + headR * 0.35f), 185, 170);
            bangs.LineTo(center.X + headR * 0.65f, center.Y - headR * 0.1f);
            bangs.LineTo(center.X + headR * 0.25f, center.Y - headR * 0.32f);
            bangs.LineTo(center.X, center.Y - headR * 0.05f);
            bangs.LineTo(center.X - headR * 0.32f, center.Y - headR * 0.34f);
            bangs.LineTo(center.X - headR * 0.72f, center.Y - headR * 0.1f);
            bangs.Close();
            fill.Color = tealColor;
            canvas.DrawPath(bangs, fill);
            canvas.DrawPath(bangs, inkStroke);

            // Eyes reacting to LookAt + Blink expression.
            var blink = pose.GetExpressionWeight("blink");
            var gazeX = (runtime.LookAt.CurrentYawDegrees / 28f) * 4.5f * scale;
            var gazeY = -(runtime.LookAt.CurrentPitchDegrees / 18f) * 3.5f * scale;
            var eyeH = MathF.Max(1.8f * scale, 7.2f * scale * (1f - blink * 0.85f));
            fill.Color = tealColor;
            canvas.DrawOval(new SKPoint(center.X - 11f * scale + gazeX, center.Y + 4f * scale + gazeY), new SKSize(5.5f * scale, eyeH), fill);
            canvas.DrawOval(new SKPoint(center.X + 11f * scale + gazeX, center.Y + 4f * scale + gazeY), new SKSize(5.5f * scale, eyeH), fill);

            // Rim glow arc.
            using var rimPaint = new SKPaint
            {
                IsAntialias = true,
                Style = SKPaintStyle.Stroke,
                StrokeWidth = 2.2f * scale,
                Color = ToSkColor(style.RimColor, 185)
            };
            canvas.DrawArc(new SKRect(center.X - headR * 1.12f, center.Y - headR * 1.15f, center.X + headR * 1.12f, center.Y + headR * 1.05f), 210, 120, false, rimPaint);
        }
    }

    private delegate bool ProjectBoneDelegate(HumanoidBone bone, out SKPoint pt);
    private delegate bool ProjectNodeDelegate(int nodeIdx, out SKPoint pt);

    private static void DrawArm(
        SKCanvas canvas,
        ProjectBoneDelegate project,
        HumanoidBone upper,
        HumanoidBone lower,
        HumanoidBone hand,
        SKColor skin,
        SKColor sleeve,
        SKColor cuff,
        SKColor ink,
        float scale)
    {
        if (!project(upper, out var a) || !project(lower, out var b) || !project(hand, out var c))
            return;

        DrawLimbSegment(canvas, a, b, 13f * scale, skin, ink, 2.6f * scale);
        DrawLimbSegment(canvas, b, c, 16f * scale, sleeve, ink, 2.8f * scale);
        using var cuffPaint = new SKPaint { IsAntialias = true, Color = cuff, Style = SKPaintStyle.Fill };
        using var handPaint = new SKPaint { IsAntialias = true, Color = skin, Style = SKPaintStyle.Fill };
        using var outline = new SKPaint { IsAntialias = true, Color = ink, Style = SKPaintStyle.Stroke, StrokeWidth = 2.4f * scale };
        canvas.DrawCircle(c, 9.5f * scale, cuffPaint);
        canvas.DrawCircle(c, 7.2f * scale, handPaint);
        canvas.DrawCircle(c, 7.2f * scale, outline);
    }

    private static void DrawLimbSegment(SKCanvas canvas, SKPoint a, SKPoint b, float width, SKColor fillColor, SKColor ink, float outlineWidth)
    {
        using var outer = new SKPaint { IsAntialias = true, Color = ink, Style = SKPaintStyle.Stroke, StrokeCap = SKStrokeCap.Round, StrokeWidth = width + outlineWidth * 2f };
        using var inner = new SKPaint { IsAntialias = true, Color = fillColor, Style = SKPaintStyle.Stroke, StrokeCap = SKStrokeCap.Round, StrokeWidth = width };
        canvas.DrawLine(a, b, outer);
        canvas.DrawLine(a, b, inner);
    }

    private static void DrawSpringRibbon(
        SKCanvas canvas,
        VrmSpringBoneChain chain,
        ProjectNodeDelegate project,
        SKColor primary,
        SKColor shade,
        SKColor ink,
        float startW,
        float endW)
    {
        var pts = new List<SKPoint>(chain.JointNodeIndices.Length);
        foreach (var nodeIdx in chain.JointNodeIndices)
        {
            if (project(nodeIdx, out var pt))
                pts.Add(pt);
        }
        if (pts.Count < 2) return;

        for (var i = 0; i < pts.Count - 1; i++)
        {
            var t = i / (float)(pts.Count - 1);
            var w = startW + (endW - startW) * t;
            var col = i >= pts.Count / 2 ? shade : primary;
            DrawLimbSegment(canvas, pts[i], pts[i + 1], w, col, ink, 2.2f);
        }
    }

    private static SKColor ToSkColor(Vector3 rgb, byte alpha) =>
        new((byte)Math.Clamp(rgb.X * 255f, 0f, 255f),
            (byte)Math.Clamp(rgb.Y * 255f, 0f, 255f),
            (byte)Math.Clamp(rgb.Z * 255f, 0f, 255f),
            alpha);
}

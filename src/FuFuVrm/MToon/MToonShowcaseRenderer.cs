using System.Numerics;

namespace FuFuVrm.MToon;

public sealed record MToonShowcaseRow(string Title, string[] VariantLabels);

public sealed record MToonShowcaseImage(
    int Width,
    int Height,
    byte[] BgraPixels,
    IReadOnlyList<MToonShowcaseRow> Rows,
    int CellSize,
    int Columns);

/// <summary>
/// Renders all 14 UniVRM <c>MToon10Showcase</c> parameter categories (4 variants each = 56 spheres/quads)
/// using <see cref="MToonCpuShading"/> into a deterministic BGRA8888 software image.
/// Zero third-party dependencies; suitable for both desktop Preview showcase windows and headless tests.
/// </summary>
public static class MToonShowcaseRenderer
{
    public const int Columns = 4;

    private readonly record struct ShowcaseCell(
        Vector3 BaseColor,
        Vector3 ShadeColor,
        float Alpha,
        float Shift,
        float Toony,
        float GiEq,
        Vector3 Emissive,
        Vector3 RimColor,
        float RimPower,
        float RimLift,
        float RimLightingMix,
        float MatcapStrength,
        float OutlineRatio,
        Vector3 OutlineColor,
        float OutlineLightMix,
        bool NormalBump,
        bool UvChecker,
        float UvPhase,
        bool CutoutMask);

    private static ShowcaseCell BaseCell() => new(
        BaseColor: new(0.88f, 0.85f, 0.92f),
        ShadeColor: new(0.32f, 0.34f, 0.52f),
        Alpha: 1f,
        Shift: 0f,
        Toony: 0.9f,
        GiEq: 0.9f,
        Emissive: Vector3.Zero,
        RimColor: Vector3.Zero,
        RimPower: 5f,
        RimLift: 0f,
        RimLightingMix: 0f,
        MatcapStrength: 0f,
        OutlineRatio: 0f,
        OutlineColor: new(0.06f, 0.08f, 0.14f),
        OutlineLightMix: 0f,
        NormalBump: false,
        UvChecker: false,
        UvPhase: 0f,
        CutoutMask: false);

    public static MToonShowcaseImage Render(int cellSize = 68, float uvTimeSeconds = 0.35f)
    {
        cellSize = Math.Clamp(cellSize, 32, 128);
        var specs = BuildAll14Categories(uvTimeSeconds);
        var rows = specs.Select(s => new MToonShowcaseRow(s.Title, s.Labels)).ToArray();

        var width = Columns * cellSize;
        var height = specs.Length * cellSize;
        var bgra = new byte[width * height * 4];
        var lightDir = VrmMath.NormalizeSafe(new Vector3(0.45f, 0.55f, 0.70f));

        for (var r = 0; r < specs.Length; r++)
        {
            for (var c = 0; c < Columns; c++)
            {
                RenderCell(bgra, width, c * cellSize, r * cellSize, cellSize, specs[r].Cells[c], lightDir);
            }
        }

        return new MToonShowcaseImage(width, height, bgra, rows, cellSize, Columns);
    }

    private static (string Title, string[] Labels, ShowcaseCell[] Cells)[] BuildAll14Categories(float t)
    {
        var b = BaseCell();
        return
        [
            ("1. AlphaMode", ["Opaque", "Cutout 0.3", "Cutout 0.7", "Blend 0.55"],
                [b, b with { CutoutMask = true, Alpha = 0.7f }, b with { CutoutMask = true, Alpha = 0.35f }, b with { Alpha = 0.55f }]),
            ("2. RenderQueueOffset", ["q=0 (α0.9)", "q=+1 (α0.7)", "q=+2 (α0.5)", "q=+3 (α0.3)"],
                [b with { Alpha = 0.9f }, b with { Alpha = 0.7f }, b with { Alpha = 0.5f }, b with { Alpha = 0.3f }]),
            ("3. Lit (BaseColor)", ["Warm Peach", "Mint Teal", "Sky Cyan", "Coral Rose"],
                [b with { BaseColor = new(0.98f, 0.80f, 0.70f) }, b with { BaseColor = new(0.28f, 0.84f, 0.78f) },
                 b with { BaseColor = new(0.40f, 0.76f, 0.98f) }, b with { BaseColor = new(0.96f, 0.42f, 0.58f) }]),
            ("4. Shade (ShadeColor)", ["Cool Navy", "Warm Plum", "Deep Teal", "Flat Light"],
                [b with { ShadeColor = new(0.18f, 0.24f, 0.48f) }, b with { ShadeColor = new(0.54f, 0.22f, 0.38f) },
                 b with { ShadeColor = new(0.12f, 0.42f, 0.45f) }, b with { ShadeColor = new(0.75f, 0.72f, 0.80f) }]),
            ("5. NormalMap", ["Smooth", "Bump Low", "Bump Med", "Bump High"],
                [b, b with { NormalBump = true, RimLift = 0.05f }, b with { NormalBump = true, Shift = -0.1f }, b with { NormalBump = true, Toony = 1f }]),
            ("6. ShadingToony", ["0.0 Lambert", "0.35 Soft", "0.75 Anime", "1.0 Hard Cel"],
                [b with { Toony = 0f }, b with { Toony = 0.35f }, b with { Toony = 0.75f }, b with { Toony = 1f }]),
            ("7. ShadingShift", ["-0.6 Dark", "-0.2", "+0.2", "+0.6 Bright"],
                [b with { Shift = -0.6f }, b with { Shift = -0.2f }, b with { Shift = 0.2f }, b with { Shift = 0.6f }]),
            ("8. GIEqualization", ["0.0 Contrast", "0.35", "0.70", "1.0 Uniform"],
                [b with { GiEq = 0f }, b with { GiEq = 0.35f }, b with { GiEq = 0.7f }, b with { GiEq = 1f }]),
            ("9. Emission", ["0.0 Off", "0.35 Glow", "0.75 Neon", "1.2 HDR"],
                [b, b with { Emissive = new(0.10f, 0.35f, 0.32f) }, b with { Emissive = new(0.22f, 0.75f, 0.70f) }, b with { Emissive = new(0.95f, 0.35f, 0.68f) }]),
            ("10. RimLightingMix", ["Mix 0.0", "Mix 0.33", "Mix 0.66", "Mix 1.0"],
                [b with { RimColor = new(0.25f, 0.90f, 0.85f), RimPower = 3f, RimLightingMix = 0f },
                 b with { RimColor = new(0.25f, 0.90f, 0.85f), RimPower = 3f, RimLightingMix = 0.33f },
                 b with { RimColor = new(0.25f, 0.90f, 0.85f), RimPower = 3f, RimLightingMix = 0.66f },
                 b with { RimColor = new(0.25f, 0.90f, 0.85f), RimPower = 3f, RimLightingMix = 1f }]),
            ("11. Matcap", ["0.0 Off", "0.35 Gloss", "0.70 Metal", "1.0 Full"],
                [b, b with { MatcapStrength = 0.35f }, b with { MatcapStrength = 0.70f }, b with { MatcapStrength = 1.0f }]),
            ("12. ParametricRim", ["P=8 Tight", "P=3 Med", "P=1.5 Wide", "Lift +0.4"],
                [b with { RimColor = new(1f, 0.35f, 0.62f), RimPower = 8f },
                 b with { RimColor = new(1f, 0.35f, 0.62f), RimPower = 3f },
                 b with { RimColor = new(1f, 0.35f, 0.62f), RimPower = 1.5f },
                 b with { RimColor = new(1f, 0.35f, 0.62f), RimPower = 3f, RimLift = 0.4f }]),
            ("13. Outline", ["None", "Thin Ink", "Thick Ink", "Lit Mix 1.0"],
                [b, b with { OutlineRatio = 0.06f }, b with { OutlineRatio = 0.12f },
                 b with { OutlineRatio = 0.11f, OutlineColor = new(0.95f, 0.45f, 0.65f), OutlineLightMix = 1f }]),
            ("14. UVAnimation", ["Static", "Scroll X", "Scroll Y", "Rotate"],
                [b with { UvChecker = true, UvPhase = 0f }, b with { UvChecker = true, UvPhase = t },
                 b with { UvChecker = true, UvPhase = t * 1.7f }, b with { UvChecker = true, UvPhase = t * 2.4f }])
        ];
    }

    private static void RenderCell(byte[] bgra, int stridePx, int ox, int oy, int size, in ShowcaseCell cell, Vector3 lightDir)
    {
        var inv = 2f / size;
        var radius = 0.78f;
        var outlineR = radius + cell.OutlineRatio;

        for (var py = 0; py < size; py++)
        {
            var ny = 1f - (py + 0.5f) * inv;
            for (var px = 0; px < size; px++)
            {
                var nx = (px + 0.5f) * inv - 1f;
                var checker = ((px >> 3) + (py >> 3)) & 1;
                var bg = checker == 0 ? new Vector3(0.14f, 0.15f, 0.19f) : new Vector3(0.18f, 0.19f, 0.24f);
                var r2 = nx * nx + ny * ny;

                Vector3 rgb;
                if (r2 <= radius * radius)
                {
                    var u = nx / radius;
                    var v = ny / radius;
                    var z = MathF.Sqrt(MathF.Max(0f, 1f - u * u - v * v));
                    var normal = new Vector3(u, v, z);
                    if (cell.NormalBump)
                    {
                        var bx = MathF.Sin(u * 18f) * 0.25f;
                        var by = MathF.Cos(v * 18f) * 0.25f;
                        normal = VrmMath.NormalizeSafe(normal + new Vector3(bx, by, 0f));
                    }

                    var alpha = cell.Alpha;
                    if (cell.CutoutMask)
                    {
                        var band = 0.5f + 0.5f * MathF.Sin((u * 3f + v * 3f) * MathF.PI);
                        if (band < 1f - cell.Alpha)
                        {
                            WritePixel(bgra, stridePx, ox + px, oy + py, bg);
                            continue;
                        }
                        alpha = 1f;
                    }

                    var baseCol = cell.BaseColor;
                    if (cell.UvChecker)
                    {
                        var su = u + cell.UvPhase;
                        var sv = v + cell.UvPhase * 0.6f;
                        var tile = ((int)MathF.Floor(su * 4f) + (int)MathF.Floor(sv * 4f)) & 1;
                        baseCol = tile == 0 ? cell.BaseColor : cell.BaseColor * 0.55f;
                    }

                    var lit = MToonCpuShading.LitFactor(normal, lightDir, cell.Shift, cell.Toony);
                    var shaded = Vector3.Lerp(cell.ShadeColor, baseCol, lit);
                    var gi = Vector3.Lerp(shaded, (baseCol + cell.ShadeColor) * 0.5f, cell.GiEq * 0.18f);

                    var rim = Vector3.Zero;
                    if (cell.RimColor != Vector3.Zero)
                    {
                        var fresnel = MathF.Pow(Math.Clamp(1f - MathF.Max(0f, normal.Z) + cell.RimLift, 0f, 1f), cell.RimPower);
                        rim = MToonCpuShading.ApplyLightingMix(cell.RimColor * fresnel, cell.RimLightingMix, lit);
                    }

                    var matcap = Vector3.Zero;
                    if (cell.MatcapStrength > 0f)
                    {
                        var mc = MathF.Pow(MathF.Max(0f, Vector3.Dot(normal, VrmMath.NormalizeSafe(new Vector3(-0.35f, 0.55f, 0.75f)))), 10f);
                        matcap = new Vector3(0.95f, 0.98f, 1f) * (mc * cell.MatcapStrength);
                    }

                    var linear = gi + rim + matcap + cell.Emissive;
                    rgb = Vector3.Lerp(bg, linear, Math.Clamp(alpha, 0f, 1f));
                }
                else if (cell.OutlineRatio > 0f && r2 <= outlineR * outlineR)
                {
                    var outNormal = VrmMath.NormalizeSafe(new Vector3(nx, ny, 0.15f));
                    var lit = MToonCpuShading.LitFactor(outNormal, lightDir, cell.Shift, cell.Toony);
                    rgb = MToonCpuShading.ApplyLightingMix(cell.OutlineColor, cell.OutlineLightMix, lit);
                }
                else
                {
                    rgb = bg;
                }

                WritePixel(bgra, stridePx, ox + px, oy + py, rgb);
            }
        }
    }

    private static void WritePixel(byte[] bgra, int stridePx, int x, int y, Vector3 linearRgb)
    {
        var idx = (y * stridePx + x) * 4;
        bgra[idx + 0] = ToByte(LinearToSrgb(linearRgb.Z));
        bgra[idx + 1] = ToByte(LinearToSrgb(linearRgb.Y));
        bgra[idx + 2] = ToByte(LinearToSrgb(linearRgb.X));
        bgra[idx + 3] = 255;
    }

    private static float LinearToSrgb(float c)
    {
        c = Math.Clamp(float.IsFinite(c) ? c : 0f, 0f, 1f);
        return c <= 0.0031308f ? c * 12.92f : 1.055f * MathF.Pow(c, 1f / 2.4f) - 0.055f;
    }

    private static byte ToByte(float v) => (byte)Math.Clamp((int)MathF.Round(v * 255f), 0, 255);
}

using System.Numerics;
using System.Text.RegularExpressions;
using FuFuVrm;
using FuFuVrm.Avalonia;
using SkiaSharp;

internal static class MaterialRenderingTests
{
    public static void Run()
    {
        ShaderContractAndDualDialect();
        ShadeTextureRouting();
        MissingTextureDiagnostics();
        AlphaOutlineAndProceduralCompatibility();
        BlendOrdering();
        MaterialDiffChecks();
        StyleBackwardCompatibility();
        Console.WriteLine("  material rendering checks complete");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void Near(float actual, float expected, float tolerance, string label)
    {
        if (!float.IsFinite(actual) || MathF.Abs(actual - expected) > tolerance)
            throw new InvalidOperationException($"{label}: expected {expected} ± {tolerance}, actual {actual}");
    }

    private static VrmDocument Doc(IReadOnlyList<VrmMaterial> materials, IReadOnlyList<VrmTextureImage> textures) => new()
    {
        Metadata = new("MaterialTest", "1.0", "Tests", "MIT", VrmSpecVersion.Vrm1),
        Nodes = [],
        RootNodeIndices = [],
        Meshes = [],
        Skins = [],
        Materials = materials,
        Textures = textures,
        HumanoidBones = new Dictionary<HumanoidBone, int>(),
        Expressions = new Dictionary<string, VrmExpression>(),
        Colliders = [],
        SpringBoneChains = []
    };

    private static VrmTextureImage Png(string name, int width, int height)
    {
        using var bmp = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Unpremul));
        using (var canvas = new SKCanvas(bmp))
            canvas.Clear(new SKColor(200, 60, 120, 255));
        using var image = SKImage.FromBitmap(bmp);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return new VrmTextureImage { Name = name, MimeType = "image/png", EncodedBytes = data.ToArray() };
    }

    private static string StripPreamble(string source)
    {
        var lines = source.Split('\n')
            .Where(line => !line.TrimStart().StartsWith("#version", StringComparison.Ordinal)
                        && !line.TrimStart().StartsWith("precision ", StringComparison.Ordinal));
        return string.Join('\n', lines).Trim();
    }

    private static SortedSet<string> ExtractUniformNames(string source)
    {
        var names = new SortedSet<string>(StringComparer.Ordinal);
        var matches = Regex.Matches(source, @"\buniform\s+\w+\s+(\w+)\s*(?:\[\s*\d+\s*\])?\s*;");
        foreach (Match match in matches)
            names.Add(match.Groups[1].Value);
        return names;
    }

    private static void CheckUniforms(string label, string source, IReadOnlyList<string> expected, bool isEs)
    {
        var declared = ExtractUniformNames(source);
        var wanted = new SortedSet<string>(expected, StringComparer.Ordinal);
        Check(declared.SetEquals(wanted),
            $"{label} uniform contract mismatch (isEs={isEs}): declared=[{string.Join(",", declared)}] contracted=[{string.Join(",", wanted)}]");
    }

    private static void ShaderContractAndDualDialect()
    {
        foreach (var isEs in new[] { true, false })
        {
            var expectedHeader = isEs ? "#version 300 es" : "#version 330 core";
            var toonV = ToonShaderSource.BuildToonVertex(isEs);
            var toonF = ToonShaderSource.BuildToonFragment(isEs);
            var outlineV = ToonShaderSource.BuildOutlineVertex(isEs);
            var outlineF = ToonShaderSource.BuildOutlineFragment(isEs);
            var groundV = ToonShaderSource.BuildGroundShadowVertex(isEs);
            var groundF = ToonShaderSource.BuildGroundShadowFragment(isEs);

            foreach (var source in new[] { toonV, toonF, outlineV, outlineF, groundV, groundF })
                Check(source.StartsWith(expectedHeader, StringComparison.Ordinal), $"Dialect header mismatch (isEs={isEs}).");

            CheckUniforms("toon", toonV + "\n" + toonF, MaterialShaderContract.ToonUniforms, isEs);
            CheckUniforms("outline", outlineV + "\n" + outlineF, MaterialShaderContract.OutlineUniforms, isEs);
            CheckUniforms("ground", groundV + "\n" + groundF, MaterialShaderContract.GroundShadowUniforms, isEs);

            Check(toonV.Contains($"layout(location = {MaterialShaderContract.VertexColorAttributeLocation}) in vec4 aColor;", StringComparison.Ordinal),
                "Toon vertex shader must declare the COLOR_0 attribute at the contracted location.");
            Check(toonV.Contains("vColor = aColor;", StringComparison.Ordinal), "Toon vertex shader must forward vertex color.");
            Check(toonF.Contains("in vec4 vColor;", StringComparison.Ordinal), "Toon fragment shader must consume vertex color.");
            Check(toonF.Contains("vec4 albedo = tex * uBaseColor * vColor;", StringComparison.Ordinal),
                "Base color must fold texture, baseColorFactor and COLOR_0.");
            Check(Regex.IsMatch(toonF, @"else if \(alpha <= 0\.0\)\s*\{\s*(?://[^\n]*\s*)?discard;"),
                "Zero-alpha blend fragments must not occlude later surfaces through depth writes.");
            Check(toonF.Contains("uniform sampler2D uShadeTex;", StringComparison.Ordinal),
                "Toon fragment shader must declare the MToon shade texture sampler.");
            Check(toonF.Contains("if (uUseShadeTexture != 0)", StringComparison.Ordinal)
                  && toonF.Contains("texture(uShadeTex, vTexCoord)", StringComparison.Ordinal),
                "Toon fragment shader must sample the shade texture when ShadeTextureIndex resolves.");
            Check(toonF.Contains("shadedBase = shadeTexel * uShadeColor * vColor.rgb;", StringComparison.Ordinal),
                "Shade-texture path must multiply shadeTexel by shadeColorFactor.");
            Check(toonF.Contains("mix(vec3(1.0), uShadeColor, uShadowTintStrength)", StringComparison.Ordinal),
                "Legacy derived shade path must be preserved for materials without a shade texture.");
            Check(toonF.Contains("if (uAlphaMode == 1)", StringComparison.Ordinal)
                  && toonF.Contains("alpha = 1.0;", StringComparison.Ordinal),
                "MASK fragments that pass the cutoff must resolve to opaque alpha.");
            Check(toonF.Contains("fwidth(alpha)", StringComparison.Ordinal)
                  && toonF.Contains("if (uAlphaToCoverage != 0)", StringComparison.Ordinal),
                "Alpha-to-coverage branch must be present for MASK materials.");
            Check(outlineF.Contains("uAlphaToCoverage", StringComparison.Ordinal), "Outline shader must expose alpha-to-coverage switch.");
            Check(groundV.Contains("gl_VertexID", StringComparison.Ordinal), "Ground shadow vertex shader must be VBO-free via gl_VertexID.");
            Check(groundF.Contains("smoothstep(0.25, 1.0, length(p))", StringComparison.Ordinal),
                "Ground shadow fragment shader must fade radially.");
        }

        // Both dialects must share one body; only the version/precision preamble differs.
        string[] names = ["toon-v", "toon-f", "outline-v", "outline-f", "ground-v", "ground-f"];
        string[] es = [
            ToonShaderSource.BuildToonVertex(true), ToonShaderSource.BuildToonFragment(true),
            ToonShaderSource.BuildOutlineVertex(true), ToonShaderSource.BuildOutlineFragment(true),
            ToonShaderSource.BuildGroundShadowVertex(true), ToonShaderSource.BuildGroundShadowFragment(true)
        ];
        string[] desktop = [
            ToonShaderSource.BuildToonVertex(false), ToonShaderSource.BuildToonFragment(false),
            ToonShaderSource.BuildOutlineVertex(false), ToonShaderSource.BuildOutlineFragment(false),
            ToonShaderSource.BuildGroundShadowVertex(false), ToonShaderSource.BuildGroundShadowFragment(false)
        ];
        for (var i = 0; i < names.Length; i++)
        {
            Check(StripPreamble(es[i]) == StripPreamble(desktop[i]),
                $"GLSL body drifted between ES and desktop dialects for {names[i]}.");
        }

        Check(MaterialShaderContract.ToonUniforms.Distinct(StringComparer.Ordinal).Count() == MaterialShaderContract.ToonUniforms.Count,
            "Toon uniform contract contains duplicates.");
        Check(MaterialShaderContract.OutlineUniforms.Distinct(StringComparer.Ordinal).Count() == MaterialShaderContract.OutlineUniforms.Count,
            "Outline uniform contract contains duplicates.");
        Check(MaterialShaderContract.GroundShadowUniforms.Distinct(StringComparer.Ordinal).Count() == MaterialShaderContract.GroundShadowUniforms.Count,
            "Ground shadow uniform contract contains duplicates.");

        Console.WriteLine(
            $"  shader contract: toon={MaterialShaderContract.ToonUniforms.Count} outline={MaterialShaderContract.OutlineUniforms.Count} ground={MaterialShaderContract.GroundShadowUniforms.Count} uniforms, dual dialect bodies identical");
    }

    private static void ShadeTextureRouting()
    {
        var doc = Doc(
            [
                new VrmMaterial { Name = "ShadedTextured", BaseColorTextureIndex = 0, ShadeTextureIndex = 1 },
                new VrmMaterial { Name = "UnlitWithShade", ShadeTextureIndex = 1, IsUnlit = true },
                new VrmMaterial { Name = "NoShadeTexture", ShadeTextureIndex = -1 },
                new VrmMaterial { Name = "NoBaseTexture", BaseColorTextureIndex = -1, ShadeTextureIndex = 1 }
            ],
            [Png("base", 2, 2), Png("shade", 2, 3)]);

        var probes = MaterialDiagnostics.ProbeTextures(doc);
        Check(probes.Count == 2 && probes[0].IsUsable && probes[1].IsUsable, "Fixture PNG textures should probe as usable.");
        Check(probes[0].Width == 2 && probes[0].Height == 2 && probes[1].Width == 2 && probes[1].Height == 3,
            "Probe dimensions must match the encoded PNGs.");

        var shaded = MaterialPlan.Resolve(doc.Materials[0], 0, probes);
        Check(shaded.BaseColor.TextureIndex == 0 && shaded.BaseColor.IsBound && !shaded.BaseColor.UsesWhiteFallback,
            "Base color texture index 0 must bind directly.");
        Check(shaded.Shade.TextureIndex == 1 && shaded.Shade.IsBound && !shaded.Shade.UsesWhiteFallback,
            "ShadeTextureIndex must resolve to the shade texture slot.");
        Check(shaded.UsesShadeTexture, "A lit material with an authored shade texture must enable MToon shade sampling.");
        Check(MaterialPlan.BaseColorTextureUnit == 0 && MaterialPlan.ShadeTextureUnit == 1,
            "Base texture must use unit 0 and shade texture unit 1.");

        var unlit = MaterialPlan.Resolve(doc.Materials[1], 1, probes);
        Check(unlit.IsUnlit && !unlit.UsesShadeTexture && !unlit.Shade.IsBound,
            "Unlit materials must not sample the shade texture.");

        var none = MaterialPlan.Resolve(doc.Materials[2], 2, probes);
        Check(!none.UsesShadeTexture && none.Shade.TextureIndex == -1 && !none.Shade.IsBound
              && !none.Shade.UsesWhiteFallback && none.Shade.Issue == MaterialTextureIssue.None,
            "Materials without a shade texture must stay on the legacy derived shade path without diagnostics.");

        var noBase = MaterialPlan.Resolve(doc.Materials[3], 3, probes);
        Check(!noBase.BaseColor.IsBound && !noBase.BaseColor.UsesWhiteFallback && noBase.UsesShadeTexture,
            "A missing base texture (index -1) is expected and must not be reported as a fallback.");

        var report = MaterialDiagnostics.Inspect(doc, probes);
        Check(!report.HasIssues && report.MaterialCount == 4 && report.TextureCount == 2,
            "Valid textures must not report material issues.");

        var viaDocument = MaterialPlan.Resolve(doc.Materials[0], 0, doc);
        Check(viaDocument.UsesShadeTexture && viaDocument.Shade.TextureIndex == 1,
            "Document convenience overload must resolve shade textures identically.");
    }

    private static void MissingTextureDiagnostics()
    {
        var valid = Png("ok", 2, 2);
        var empty = new VrmTextureImage { Name = "empty", MimeType = "image/png", EncodedBytes = [] };
        var broken = new VrmTextureImage { Name = "broken", MimeType = "image/png", EncodedBytes = [0x13, 0x37, 0x00, 0x01, 0x02, 0x03] };

        var doc = Doc(
            [
                new VrmMaterial { Name = "MissingBaseIndex", BaseColorTextureIndex = 7 },
                new VrmMaterial { Name = "EmptyShade", BaseColorTextureIndex = 0, ShadeTextureIndex = 1 },
                new VrmMaterial { Name = "BrokenBase", BaseColorTextureIndex = 2 },
                new VrmMaterial { Name = "Fine", BaseColorTextureIndex = 0, ShadeTextureIndex = 0 }
            ],
            [valid, empty, broken]);

        Check(MaterialDiagnostics.ClassifyDecodedPayload(0, 10, 10) == MaterialTextureIssue.EmptyPayload, "Zero-length payload must classify as EmptyPayload.");
        Check(MaterialDiagnostics.ClassifyDecodedPayload(10, 0, 0) == MaterialTextureIssue.DecodeFailed, "Undecoded payload must classify as DecodeFailed.");
        Check(MaterialDiagnostics.ClassifyDecodedPayload(10, 4, 4) == MaterialTextureIssue.None, "Decoded payload must classify as usable.");
        Check(MaterialDiagnostics.ProbeTexture(0, null).Issue == MaterialTextureIssue.EmptyPayload, "Null image probe must report EmptyPayload.");

        var probes = MaterialDiagnostics.ProbeTextures(doc);
        Check(probes[0].IsUsable, "Valid texture must probe usable.");
        Check(probes[1].Issue == MaterialTextureIssue.EmptyPayload, "Empty texture must probe as EmptyPayload.");
        Check(probes[2].Issue == MaterialTextureIssue.DecodeFailed, "Garbage texture must probe as DecodeFailed.");

        var report = MaterialDiagnostics.Inspect(doc, probes);
        Check(report.Issues.Count == 3, $"Expected 3 material issues, got {report.Issues.Count}.");

        var outOfRange = report.Issues.Single(i => i.MaterialIndex == 0);
        Check(outOfRange.MaterialName == "MissingBaseIndex"
              && outOfRange.Role == MaterialTextureRole.BaseColor
              && outOfRange.TextureIndex == 7
              && outOfRange.Issue == MaterialTextureIssue.IndexOutOfRange
              && outOfRange.Detail.Contains("out of range", StringComparison.Ordinal),
            $"Out-of-range diagnostic mismatch: {outOfRange}");

        var emptyIssue = report.Issues.Single(i => i.MaterialIndex == 1);
        Check(emptyIssue.Role == MaterialTextureRole.Shade
              && emptyIssue.TextureIndex == 1
              && emptyIssue.Issue == MaterialTextureIssue.EmptyPayload
              && emptyIssue.Detail.Contains("encoded bytes", StringComparison.Ordinal),
            $"Empty shade payload diagnostic mismatch: {emptyIssue}");

        var brokenIssue = report.Issues.Single(i => i.MaterialIndex == 2);
        Check(brokenIssue.Role == MaterialTextureRole.BaseColor
              && brokenIssue.TextureIndex == 2
              && brokenIssue.Issue == MaterialTextureIssue.DecodeFailed
              && brokenIssue.Detail.Contains("decoded", StringComparison.Ordinal),
            $"Decode failure diagnostic mismatch: {brokenIssue}");

        var text = report.ToText();
        Check(text.Contains("4 material(s), 3 texture(s), 3 issue(s)", StringComparison.Ordinal), $"Report header mismatch: {text}");
        Check(text.Split('\n').Length == 4, "Report text must contain a header plus one line per issue.");
        Check(text.Contains("MissingBaseIndex", StringComparison.Ordinal)
              && text.Contains("IndexOutOfRange", StringComparison.Ordinal)
              && text.Contains("EmptyPayload", StringComparison.Ordinal)
              && text.Contains("DecodeFailed", StringComparison.Ordinal),
            "Report text must name materials and all issue codes.");

        var planMissing = MaterialPlan.Resolve(doc.Materials[0], 0, probes);
        Check(!planMissing.BaseColor.IsBound && planMissing.BaseColor.UsesWhiteFallback
              && planMissing.BaseColor.Issue == MaterialTextureIssue.IndexOutOfRange,
            "Out-of-range base texture must route to the white fallback with an issue.");
        var planEmptyShade = MaterialPlan.Resolve(doc.Materials[1], 1, probes);
        Check(planEmptyShade.BaseColor.IsBound && !planEmptyShade.UsesShadeTexture
              && planEmptyShade.Shade.UsesWhiteFallback && planEmptyShade.Shade.Issue == MaterialTextureIssue.EmptyPayload,
            "Empty shade texture must disable shade sampling and fall back to white.");
        var planBroken = MaterialPlan.Resolve(doc.Materials[2], 2, probes);
        Check(planBroken.BaseColor.UsesWhiteFallback && planBroken.BaseColor.Issue == MaterialTextureIssue.DecodeFailed,
            "Undecodable base texture must route to the white fallback with DecodeFailed.");
        var planFine = MaterialPlan.Resolve(doc.Materials[3], 3, probes);
        Check(planFine.BaseColor.IsBound && planFine.Shade.IsBound && planFine.UsesShadeTexture
              && planFine.BaseColor.Issue == MaterialTextureIssue.None && planFine.Shade.Issue == MaterialTextureIssue.None,
            "Usable textures must bind both slots without issues.");

        Console.WriteLine($"  diagnostics: {report.ToText().Split('\n')[0]}");
    }

    private static void AlphaOutlineAndProceduralCompatibility()
    {
        Check(MaterialPlan.ResolvePass(VrmAlphaMode.Opaque) == MaterialPass.Opaque, "OPAQUE must render in the opaque bucket.");
        Check(MaterialPlan.ResolvePass(VrmAlphaMode.Mask) == MaterialPass.Opaque, "MASK must render in the opaque bucket.");
        Check(MaterialPlan.ResolvePass(VrmAlphaMode.Blend) == MaterialPass.Blend, "BLEND must render in the blend bucket.");

        var probes = Array.Empty<MaterialTextureProbe>();
        var opaque = MaterialPlan.Resolve(new VrmMaterial { Name = "O", AlphaMode = VrmAlphaMode.Opaque, OutlineWidth = 1f }, 0, probes);
        Check(opaque.Pass == MaterialPass.Opaque && opaque.DrawsOutline, "Opaque material with outline factor must draw the outline pass.");

        var mask = MaterialPlan.Resolve(new VrmMaterial { Name = "M", AlphaMode = VrmAlphaMode.Mask, OutlineWidth = 0.5f }, 0, probes);
        Check(mask.Pass == MaterialPass.Opaque && mask.DrawsOutline, "Masked material must draw in the opaque bucket with outline.");

        var blend = MaterialPlan.Resolve(new VrmMaterial { Name = "B", AlphaMode = VrmAlphaMode.Blend, OutlineWidth = 1f }, 0, probes);
        Check(blend.Pass == MaterialPass.Blend && !blend.DrawsOutline, "Blended material must skip the inverted-hull outline.");

        var zeroWidth = MaterialPlan.Resolve(new VrmMaterial { Name = "Z", OutlineWidth = 0f }, 0, probes);
        Check(!zeroWidth.DrawsOutline, "Zero outline factor must skip the outline pass.");

        var threshold = MaterialPlan.Resolve(new VrmMaterial { Name = "T", OutlineWidth = 1e-4f }, 0, probes);
        Check(!threshold.DrawsOutline, "Outline factor at the 1e-4 cutoff must be skipped.");

        var justAbove = MaterialPlan.Resolve(new VrmMaterial { Name = "A", OutlineWidth = 1.01e-4f }, 0, probes);
        Check(justAbove.DrawsOutline, "Outline factor above the 1e-4 cutoff must draw.");

        var flags = MaterialPlan.Resolve(new VrmMaterial { Name = "F", DoubleSided = true, IsUnlit = true }, 3, probes);
        Check(flags.DoubleSided && flags.IsUnlit && flags.MaterialIndex == 3 && flags.MaterialName == "F",
            "Plan must mirror double-sided/unlit flags and material identity.");

        // Procedural avatar: existing materials must not trigger diagnostics or take the shade-texture path.
        var procedural = ProceduralAvatarBuilder.CreateCyberIdolTestAvatar();
        var proceduralProbes = MaterialDiagnostics.ProbeTextures(procedural);
        var proceduralReport = MaterialDiagnostics.Inspect(procedural, proceduralProbes);
        Check(!proceduralReport.HasIssues, "Procedural avatar must not report material texture issues.");
        for (var i = 0; i < procedural.Materials.Count; i++)
        {
            var plan = MaterialPlan.Resolve(procedural.Materials[i], i, proceduralProbes);
            Check(plan.Pass == MaterialPass.Opaque, $"Procedural material {plan.MaterialName} must stay in the opaque bucket.");
            Check(plan.DrawsOutline, $"Procedural material {plan.MaterialName} must keep its outline.");
            Check(!plan.UsesShadeTexture && !plan.BaseColor.IsBound && !plan.Shade.IsBound,
                $"Procedural material {plan.MaterialName} must keep the legacy untextured shade path.");
        }
    }

    private static void BlendOrdering()
    {
        var centers = new[]
        {
            new Vector3(0f, 0f, -2f), // distance 4
            new Vector3(0f, 0f, 5f),  // distance 25
            new Vector3(0f, 0f, 5f),  // distance 25 (tie with 1)
            new Vector3(0f, 0f, -1f)  // distance 1
        };

        var order = MaterialDrawOrder.SortBackToFront(centers, Vector3.Zero);
        Check(order.SequenceEqual([1, 2, 0, 3]), $"Expected far-to-near [1,2,0,3], got [{string.Join(",", order)}].");

        var flipped = MaterialDrawOrder.SortBackToFront(centers, new Vector3(0f, 0f, 10f));
        Check(flipped.SequenceEqual([0, 3, 1, 2]), $"Camera moved: expected [0,3,1,2], got [{string.Join(",", flipped)}].");

        var buffer = new int[8];
        MaterialDrawOrder.SortBackToFront(centers.AsSpan(), Vector3.Zero, buffer.AsSpan());
        Check(buffer.Take(4).SequenceEqual(order), "Buffered overload must match the allocating overload.");

        var tooSmall = new int[3];
        var threw = false;
        try { MaterialDrawOrder.SortBackToFront(centers.AsSpan(), Vector3.Zero, tooSmall.AsSpan()); }
        catch (ArgumentException) { threw = true; }
        Check(threw, "Order buffer smaller than the center list must throw.");

        var empty = MaterialDrawOrder.SortBackToFront(ReadOnlySpan<Vector3>.Empty, Vector3.Zero);
        Check(empty.Length == 0, "Empty input must yield an empty order.");
    }

    public static void TransparentDepth()
    {
        const string legacy = """
            {"asset":{"version":"2.0"},"nodes":[{}],"materials":[{}, {"alphaMode":"BLEND"}, {}, {}, {"alphaMode":"BLEND"}],
             "extensions":{"VRM":{"materialProperties":[
                {"shader":"VRM/MToon","renderQueue":2504,"floatProperties":{"_BlendMode":3}},
                {"shader":"VRM/MToon","renderQueue":3000,"floatProperties":{"_BlendMode":2,"_ZWrite":0}},
                {"shader":"VRM/UnlitTransparentZWrite","renderQueue":-1},
                {"shader":"VRM/MToon","floatProperties":{"_BlendMode":3,"_ZWrite":0}},
                {"shader":"VRM/MToon","floatProperties":{"_ZWrite":1}}
             ]}}}
            """;
        const string current = """
            {"asset":{"version":"2.0"},"nodes":[{}],"materials":[
              {"alphaMode":"BLEND","extensions":{"VRMC_materials_mtoon":{"transparentWithZWrite":true,"renderQueueOffsetNumber":4}}},
              {"alphaMode":"BLEND","extensions":{"VRMC_materials_mtoon":{"renderQueueOffsetNumber":-2}}},
              {"alphaMode":"MASK","extensions":{"VRMC_materials_mtoon":{"transparentWithZWrite":true}}},
              {"alphaMode":"BLEND"}]}
            """;
        static MaterialRenderPlan[] Load(string json) => VrmLoader.LoadFromBytes(GlbContainer.Write(json, [])).Materials
            .Select((m, i) => MaterialPlan.Resolve(m, i, Array.Empty<MaterialTextureProbe>())).ToArray();
        var a = Load(legacy);
        Check(a.All(p => p.Pass == MaterialPass.Blend && !p.DrawsOutline), "Depth-writing transparency became a cutout");
        Check(a.Select(p => p.WritesDepth).SequenceEqual([true, false, true, false, true]), "0.x ZWrite routing");
        Check(a.Select(p => p.RenderQueue).SequenceEqual([2504, 3000, 2501, 3000, 2501]), "0.x queue/defaults");
        var b = Load(current);
        Check(b[0] is { Pass: MaterialPass.Blend, WritesDepth: true, RenderQueue: 2505 } &&
              b[1] is { Pass: MaterialPass.Blend, WritesDepth: false, RenderQueue: 2998 } &&
              b[2] is { Pass: MaterialPass.Opaque, WritesDepth: true, RenderQueue: 2450 } &&
              b[3] is { Pass: MaterialPass.Blend, WritesDepth: false, RenderQueue: 3000 }, "1.0 queues or plain glTF routing");
        Span<int> order = stackalloc int[5];
        MaterialDrawOrder.SortBackToFront([new(0,0,9), new(0,0,1), new(0,0,2), new(0,0,2), new(0,0,5)],
            Vector3.Zero, order, [3000, 2501, 2501, 2501, 2999]);
        Check(order.SequenceEqual([2, 3, 1, 4, 0]), "Queue takes precedence over distance, then stable back-to-front");
    }

    private static void MaterialDiffChecks()
    {
        var before = new VrmMaterial
        {
            Name = "Face",
            BaseColorFactor = new Vector4(0.9f, 0.8f, 0.7f, 1f),
            ShadeColorFactor = new Vector3(0.5f, 0.5f, 0.5f),
            AlphaMode = VrmAlphaMode.Opaque,
            AlphaCutoff = 0.5f,
            BaseColorTextureIndex = 0,
            ShadeTextureIndex = -1,
            OutlineWidth = 1f
        };
        var identical = new VrmMaterial
        {
            Name = "Face",
            BaseColorFactor = new Vector4(0.9f, 0.8f, 0.7f, 1f),
            ShadeColorFactor = new Vector3(0.5f, 0.5f, 0.5f),
            AlphaMode = VrmAlphaMode.Opaque,
            AlphaCutoff = 0.5f,
            BaseColorTextureIndex = 0,
            ShadeTextureIndex = -1,
            OutlineWidth = 1f
        };
        Check(MaterialDiff.Compare(before, identical).Count == 0, "Identical materials must produce an empty diff.");

        var tiny = new VrmMaterial
        {
            Name = "Face",
            BaseColorFactor = new Vector4(0.9f, 0.8f, 0.7f, 1f),
            ShadeColorFactor = new Vector3(0.5f, 0.5f, 0.5f),
            AlphaMode = VrmAlphaMode.Opaque,
            AlphaCutoff = 0.5f + 2e-7f,
            BaseColorTextureIndex = 0,
            ShadeTextureIndex = -1,
            OutlineWidth = 1f
        };
        Check(MaterialDiff.Compare(before, tiny).Count == 0, "Changes below tolerance must be ignored.");
        Check(MaterialDiff.Compare(before, tiny, tolerance: 1e-9f).Count == 1, "Tighter tolerance must detect the tiny change.");

        var after = new VrmMaterial
        {
            Name = "Face",
            BaseColorFactor = new Vector4(0.9f, 0.8f, 0.7f, 1f),
            ShadeColorFactor = new Vector3(0.5f, 0.25f, 0.125f),
            AlphaMode = VrmAlphaMode.Blend,
            AlphaCutoff = 0.5f,
            BaseColorTextureIndex = 0,
            ShadeTextureIndex = 3,
            OutlineWidth = 1f,
            DoubleSided = true
        };
        var deltas = MaterialDiff.Compare(before, after);
        var fields = deltas.Select(d => d.Field).OrderBy(f => f, StringComparer.Ordinal).ToArray();
        Check(fields.SequenceEqual(["AlphaMode", "DoubleSided", "ShadeColorFactor", "ShadeTextureIndex"]),
            $"Unexpected diff fields: [{string.Join(",", fields)}]");
        Check(deltas.Single(d => d.Field == "ShadeTextureIndex") is { Before: "-1", After: "3" }, "ShadeTextureIndex delta formatting mismatch.");
        Check(deltas.Single(d => d.Field == "AlphaMode") is { Before: "Opaque", After: "Blend" }, "AlphaMode delta formatting mismatch.");
        Check(deltas.Single(d => d.Field == "DoubleSided") is { Before: "False", After: "True" }, "DoubleSided delta formatting mismatch.");
        var shadeDelta = deltas.Single(d => d.Field == "ShadeColorFactor");
        Check(shadeDelta.Before == "(0.5, 0.5, 0.5)" && shadeDelta.After == "(0.5, 0.25, 0.125)",
            $"ShadeColorFactor delta formatting mismatch: {shadeDelta}");

        var docBefore = Doc([before], []);
        var docAfter = Doc([after, before], []);
        var lines = MaterialDiff.CompareDocuments(docBefore, docAfter);
        Check(lines.Count == deltas.Count + 1, $"Expected {deltas.Count + 1} document diff lines, got {lines.Count}.");
        Check(lines.Any(l => l.Contains("materials.count: 1 -> 2", StringComparison.Ordinal)), "Material count diff missing.");
        Check(lines.Any(l => l.Contains("Face->Face", StringComparison.Ordinal) && l.Contains("ShadeTextureIndex: -1 -> 3", StringComparison.Ordinal)),
            "Document diff must include the ShadeTextureIndex change.");
        Check(MaterialDiff.CompareDocuments(docBefore, Doc([identical], [])).Count == 0, "Identical documents must diff empty.");
    }

    private static void StyleBackwardCompatibility()
    {
        var pop = ToonShaderStyle.CreatePopArtAnime();
        Near(pop.LightDirection.Length(), 1f, 1e-4f, "PopArt light direction normalized");
        Near(pop.ShadowThreshold, 0.08f, 1e-6f, "PopArt ShadowThreshold");
        Near(pop.RimIntensity, 0.68f, 1e-6f, "PopArt RimIntensity");
        Near(pop.SecondaryRimIntensity, 0.34f, 1e-6f, "PopArt SecondaryRimIntensity");
        Check(pop.OutlineEnabled, "PopArt outline must stay enabled.");
        Near(pop.OutlineWidth, 0.0042f, 1e-6f, "PopArt OutlineWidth");
        Near(pop.HalftoneStrength, 0.34f, 1e-6f, "PopArt HalftoneStrength");
        Near(pop.HalftoneScale, 6f, 1e-6f, "PopArt HalftoneScale");
        Near(pop.ScanlineStrength, 0.05f, 1e-6f, "PopArt ScanlineStrength");
        Near(pop.SaturationBoost, 1.12f, 1e-6f, "PopArt SaturationBoost");
        Check(!pop.AlphaToCoverage && !pop.GroundShadowEnabled,
            "New optional passes must default to off so legacy output is unchanged.");
        Check(pop.GroundShadowOpacity is > 0f and <= 1f, "Ground shadow default opacity must be in (0,1].");

        var classic = ToonShaderStyle.CreateClassicCel();
        Check(!classic.AlphaToCoverage && !classic.GroundShadowEnabled, "ClassicCel must keep new passes off.");
        Near(classic.HalftoneStrength, 0f, 1e-6f, "ClassicCel HalftoneStrength");
        Near(classic.OutlineWidth, 0.0032f, 1e-6f, "ClassicCel OutlineWidth");
        Near(classic.SecondaryRimIntensity, 0.10f, 1e-6f, "ClassicCel SecondaryRimIntensity");
        Near(classic.SaturationBoost, 1.05f, 1e-6f, "ClassicCel SaturationBoost");

        var holo = ToonShaderStyle.CreateHologramCyber();
        Check(!holo.AlphaToCoverage && !holo.GroundShadowEnabled, "HologramCyber must keep new passes off.");
        Near(holo.ScanlineStrength, 0.18f, 1e-6f, "HologramCyber ScanlineStrength");
        Near(holo.SecondaryRimIntensity, 0.55f, 1e-6f, "HologramCyber SecondaryRimIntensity");
        Check(Vector3.Distance(holo.OutlineColor, new Vector3(0.224f, 0.773f, 0.733f)) < 1e-6f, "HologramCyber outline color mismatch.");

        // New opt-in knobs must not leak into the legacy preset values.
        var tuned = ToonShaderStyle.CreatePopArtAnime();
        tuned.AlphaToCoverage = true;
        tuned.GroundShadowEnabled = true;
        Check(tuned.AlphaToCoverage && tuned.GroundShadowEnabled, "New style switches must be settable.");
        Near(tuned.OutlineWidth, pop.OutlineWidth, 1e-6f, "Tuning new switches must not change legacy fields.");
    }
}

using System.Numerics;
using Avalonia.OpenGL;

namespace FuFuVrm.Avalonia;

/// <summary>
/// OpenGL ES 3.0 / Desktop OpenGL 3.3 GPU renderer for <see cref="VrmDocument"/> with
/// two-pass inverted-hull comic ink outlines + NPR Pop-Art / Cel-Toon shading, MToon shade-texture
/// (ShadeTextureIndex) shading, glTF vertex colors, morph target updates, back-to-front sorted
/// alpha-blend compositing, an optional ground shadow pass, and automatic CPU skinning fallback
/// when a single skin exceeds 128 GPU joints.
/// </summary>
internal sealed unsafe class GlAvatarRenderer : IDisposable
{
    private const int FloatsPerVertex = 20; // pos(3) + norm(3) + uv(2) + joints(4) + weights(4) + color(4)
    private const int VertexStrideBytes = FloatsPerVertex * sizeof(float);

    private readonly GlProcTable _procs;
    private readonly int _toonProgram;
    private readonly int _outlineProgram;
    private readonly int _toonUv, _outlineUv;
    private readonly int _groundProgram;
    private readonly int _whiteTexture;
    private readonly int _groundVao;

    private readonly ToonUniforms _toonLoc;
    private readonly OutlineUniforms _outlineLoc;
    private readonly GroundShadowUniforms _groundLoc;

    private VrmDocument? _uploadedDocument;
    private bool _uploadedSrgb;
    private int _maxTextureSize = 4096;
    private readonly List<int> _textures = [];
    private readonly List<MaterialTextureProbe> _textureProbes = [];
    private readonly List<GpuPrimitive> _primitives = [];
    private readonly Dictionary<int, Matrix4x4[]> _skinFrameCache = [];
    private Matrix4x4[] _bonePalette = new Matrix4x4[ToonShaderSource.MaxGpuBones];
    private GpuPrimitive[] _blended = [];
    private int[] _drawQueues = [];
    private Vector3[] _drawCenters = [];
    private int[] _drawOrder = [];
    private bool _disposed;

    /// <summary>Missing/undecodable texture diagnostics for the last uploaded document (view-facing hook).</summary>
    internal MaterialDiagnosticsReport LastMaterialReport { get; private set; } = MaterialDiagnosticsReport.Empty;

    private sealed class GpuPrimitive
    {
        public required int MeshIndex;
        public required int NodeIndex;
        public required int SkinIndex;
        public required VrmPrimitive Source;
        public required VrmMaterial Material;
        public required MaterialRenderPlan Plan;
        public required int Vao;
        public required int Vbo;
        public required int Ebo;
        public required int IndexCount;
        public required bool DynamicVertexBuffer;
        public required bool UseCpuSkinning;
        public required int BaseTextureId;
        public required int ShadeTextureId;
        public required int MatcapTextureId;
        public required int NormalTextureId;
        public required int EmissiveTextureId;
        public required bool UsesMatcap;
        public required bool UsesNormalMap;
        public required bool UsesEmissiveTexture;
        public required Vector3 BindSpaceCenter;
        public float[]? ScratchVertices;
        public float[]? LastMorphWeights;
        public bool MorphDirty;
    }

    private readonly record struct ToonUniforms(
        int ViewProj, int Model, int UseSkinning, int Bones,
        int BaseTex, int ShadeTex, int UseShadeTexture,
        int MatcapTex, int UseMatcap, int MatcapFactor,
        int NormalTex, int UseNormalMap, int NormalScale,
        int EmissiveTex, int UseEmissiveTexture, int EmissiveStrength,
        int BaseColor, int ShadeColor, int EmissiveColor,
        int AlphaMode, int AlphaCutoff, int AlphaToCoverage, int IsUnlit, int IsMToon,
        int CameraPos, int LightDir, int LightColor, int AmbientColor, int SpecularIntensity,
        int ShadowThreshold, int ShadowSmoothness, int ShadowTintStrength,
        int ShadingShift, int ShadingToony, int GiEqualization,
        int RimColor, int RimIntensity, int RimPower, int RimLift, int RimLightingMix,
        int SecondaryRimColor, int SecondaryRimIntensity,
        int HalftoneStrength, int HalftoneScale, int ScanlineStrength, int SaturationBoost, int SrgbOutput, int Time);

    private readonly record struct OutlineUniforms(
        int ViewProj, int Model, int UseSkinning, int Bones,
        int OutlineWidth, int OutlineWidthMode, int OutlineLightingMix, int ViewportHeight,
        int LightDir, int LightColor, int BaseTex, int BaseColor, int OutlineColor,
        int AlphaMode, int AlphaCutoff, int AlphaToCoverage, int SrgbOutput);

    private readonly record struct GroundShadowUniforms(
        int ViewProj, int GroundCenter, int GroundHalfExtent, int ShadowColor, int ShadowOpacity)
    {
        public static GroundShadowUniforms Unavailable { get; } = new(-1, -1, -1, -1, -1);
    }

    private GlAvatarRenderer(
        GlProcTable procs,
        int toonProgram,
        int outlineProgram,
        int groundProgram,
        int whiteTexture,
        int groundVao)
    {
        _procs = procs;
        _toonProgram = toonProgram;
        _outlineProgram = outlineProgram;
        _groundProgram = groundProgram;
        _whiteTexture = whiteTexture;
        _groundVao = groundVao;

        var maxTex = procs.GetInteger(GlProcTable.GL_MAX_TEXTURE_SIZE, 4096);
        _maxTextureSize = maxTex >= 256 ? maxTex : 4096;

        var gl = procs.Gl;
        _toonUv = gl.GetUniformLocationString(toonProgram, MaterialShaderContract.ExpressionST);
        _outlineUv = gl.GetUniformLocationString(outlineProgram, MaterialShaderContract.ExpressionST);
        _toonLoc = new ToonUniforms(
            gl.GetUniformLocationString(toonProgram, MaterialShaderContract.ViewProj),
            gl.GetUniformLocationString(toonProgram, MaterialShaderContract.Model),
            gl.GetUniformLocationString(toonProgram, MaterialShaderContract.UseSkinning),
            gl.GetUniformLocationString(toonProgram, MaterialShaderContract.Bones + "[0]"),
            gl.GetUniformLocationString(toonProgram, MaterialShaderContract.BaseTex),
            gl.GetUniformLocationString(toonProgram, MaterialShaderContract.ShadeTex),
            gl.GetUniformLocationString(toonProgram, MaterialShaderContract.UseShadeTexture),
            gl.GetUniformLocationString(toonProgram, MaterialShaderContract.MatcapTex),
            gl.GetUniformLocationString(toonProgram, MaterialShaderContract.UseMatcap),
            gl.GetUniformLocationString(toonProgram, MaterialShaderContract.MatcapFactor),
            gl.GetUniformLocationString(toonProgram, MaterialShaderContract.NormalTex),
            gl.GetUniformLocationString(toonProgram, MaterialShaderContract.UseNormalMap),
            gl.GetUniformLocationString(toonProgram, MaterialShaderContract.NormalScale),
            gl.GetUniformLocationString(toonProgram, MaterialShaderContract.EmissiveTex),
            gl.GetUniformLocationString(toonProgram, MaterialShaderContract.UseEmissiveTexture),
            gl.GetUniformLocationString(toonProgram, MaterialShaderContract.EmissiveStrength),
            gl.GetUniformLocationString(toonProgram, MaterialShaderContract.BaseColor),
            gl.GetUniformLocationString(toonProgram, MaterialShaderContract.ShadeColor),
            gl.GetUniformLocationString(toonProgram, MaterialShaderContract.EmissiveColor),
            gl.GetUniformLocationString(toonProgram, MaterialShaderContract.AlphaMode),
            gl.GetUniformLocationString(toonProgram, MaterialShaderContract.AlphaCutoff),
            gl.GetUniformLocationString(toonProgram, MaterialShaderContract.AlphaToCoverage),
            gl.GetUniformLocationString(toonProgram, MaterialShaderContract.IsUnlit),
            gl.GetUniformLocationString(toonProgram, MaterialShaderContract.IsMToon),
            gl.GetUniformLocationString(toonProgram, MaterialShaderContract.CameraPos),
            gl.GetUniformLocationString(toonProgram, MaterialShaderContract.LightDir),
            gl.GetUniformLocationString(toonProgram, MaterialShaderContract.LightColor),
            gl.GetUniformLocationString(toonProgram, MaterialShaderContract.AmbientColor),
            gl.GetUniformLocationString(toonProgram, MaterialShaderContract.SpecularIntensity),
            gl.GetUniformLocationString(toonProgram, MaterialShaderContract.ShadowThreshold),
            gl.GetUniformLocationString(toonProgram, MaterialShaderContract.ShadowSmoothness),
            gl.GetUniformLocationString(toonProgram, MaterialShaderContract.ShadowTintStrength),
            gl.GetUniformLocationString(toonProgram, MaterialShaderContract.ShadingShift),
            gl.GetUniformLocationString(toonProgram, MaterialShaderContract.ShadingToony),
            gl.GetUniformLocationString(toonProgram, MaterialShaderContract.GiEqualization),
            gl.GetUniformLocationString(toonProgram, MaterialShaderContract.RimColor),
            gl.GetUniformLocationString(toonProgram, MaterialShaderContract.RimIntensity),
            gl.GetUniformLocationString(toonProgram, MaterialShaderContract.RimPower),
            gl.GetUniformLocationString(toonProgram, MaterialShaderContract.RimLift),
            gl.GetUniformLocationString(toonProgram, MaterialShaderContract.RimLightingMix),
            gl.GetUniformLocationString(toonProgram, MaterialShaderContract.SecondaryRimColor),
            gl.GetUniformLocationString(toonProgram, MaterialShaderContract.SecondaryRimIntensity),
            gl.GetUniformLocationString(toonProgram, MaterialShaderContract.HalftoneStrength),
            gl.GetUniformLocationString(toonProgram, MaterialShaderContract.HalftoneScale),
            gl.GetUniformLocationString(toonProgram, MaterialShaderContract.ScanlineStrength),
            gl.GetUniformLocationString(toonProgram, MaterialShaderContract.SaturationBoost),
            gl.GetUniformLocationString(toonProgram, MaterialShaderContract.SrgbOutput),
            gl.GetUniformLocationString(toonProgram, MaterialShaderContract.Time));

        _outlineLoc = new OutlineUniforms(
            gl.GetUniformLocationString(outlineProgram, MaterialShaderContract.ViewProj),
            gl.GetUniformLocationString(outlineProgram, MaterialShaderContract.Model),
            gl.GetUniformLocationString(outlineProgram, MaterialShaderContract.UseSkinning),
            gl.GetUniformLocationString(outlineProgram, MaterialShaderContract.Bones + "[0]"),
            gl.GetUniformLocationString(outlineProgram, MaterialShaderContract.OutlineWidth),
            gl.GetUniformLocationString(outlineProgram, MaterialShaderContract.OutlineWidthMode),
            gl.GetUniformLocationString(outlineProgram, MaterialShaderContract.OutlineLightingMix),
            gl.GetUniformLocationString(outlineProgram, MaterialShaderContract.ViewportHeight),
            gl.GetUniformLocationString(outlineProgram, MaterialShaderContract.LightDir),
            gl.GetUniformLocationString(outlineProgram, MaterialShaderContract.LightColor),
            gl.GetUniformLocationString(outlineProgram, MaterialShaderContract.BaseTex),
            gl.GetUniformLocationString(outlineProgram, MaterialShaderContract.BaseColor),
            gl.GetUniformLocationString(outlineProgram, MaterialShaderContract.OutlineColor),
            gl.GetUniformLocationString(outlineProgram, MaterialShaderContract.AlphaMode),
            gl.GetUniformLocationString(outlineProgram, MaterialShaderContract.AlphaCutoff),
            gl.GetUniformLocationString(outlineProgram, MaterialShaderContract.AlphaToCoverage),
            gl.GetUniformLocationString(outlineProgram, MaterialShaderContract.SrgbOutput));

        _groundLoc = groundProgram != 0
            ? new GroundShadowUniforms(
                gl.GetUniformLocationString(groundProgram, MaterialShaderContract.ViewProj),
                gl.GetUniformLocationString(groundProgram, MaterialShaderContract.GroundCenter),
                gl.GetUniformLocationString(groundProgram, MaterialShaderContract.GroundHalfExtent),
                gl.GetUniformLocationString(groundProgram, MaterialShaderContract.ShadowColor),
                gl.GetUniformLocationString(groundProgram, MaterialShaderContract.ShadowOpacity))
            : GroundShadowUniforms.Unavailable;
    }

    public static bool TryCreate(GlInterface gl, GlVersion version, out GlAvatarRenderer? renderer, out string diagnostics)
    {
        renderer = null;
        var procs = new GlProcTable(gl);
        var missingProcs = procs.MissingRequiredProcs;
        if (missingProcs.Count > 0)
        {
            diagnostics = $"OpenGL context missing required procs ({string.Join(", ", missingProcs)}; {version.Type} {version.Major}.{version.Minor}).";
            return false;
        }

        if (!procs.HasRequiredExtensions)
        {
            diagnostics = $"OpenGL context missing required VAO procs ({version.Type} {version.Major}.{version.Minor}).";
            return false;
        }

        var isEs = version.Type == GlProfileType.OpenGLES;
        if (version.Major < 3)
        {
            diagnostics = $"OpenGL {version.Type} {version.Major}.{version.Minor} < 3.0; falling back to 2D renderer.";
            return false;
        }

        if (!TryCompileProgram(gl, ToonShaderSource.BuildToonVertex(isEs), ToonShaderSource.BuildToonFragment(isEs), out var toonProg, out var err))
        {
            diagnostics = $"Toon shader compilation failed: {err}";
            return false;
        }

        if (!TryCompileProgram(gl, ToonShaderSource.BuildOutlineVertex(isEs), ToonShaderSource.BuildOutlineFragment(isEs), out var outlineProg, out err))
        {
            gl.DeleteProgram(toonProg);
            diagnostics = $"Outline shader compilation failed: {err}";
            return false;
        }

        // Optional ground shadow pass: a compile failure keeps the avatar renderer alive and is reported
        // as a limitation instead of disabling the main NPR path.
        var groundNote = string.Empty;
        if (!TryCompileProgram(gl, ToonShaderSource.BuildGroundShadowVertex(isEs), ToonShaderSource.BuildGroundShadowFragment(isEs), out var groundProg, out err))
        {
            groundProg = 0;
            groundNote = $" Ground shadow pass disabled: {err}";
        }

        var whiteTex = CreateSolidWhiteTexture(gl);
        var groundVao = gl.GenVertexArray();
        renderer = new GlAvatarRenderer(procs, toonProg, outlineProg, groundProg, whiteTex, groundVao);
        diagnostics = $"GPU NPR Ready ({version.Type} {version.Major}.{version.Minor}, {gl.Renderer ?? "GL"}){groundNote}";
        return true;
    }

    public void EnsureUploaded(VrmDocument document, bool enableSrgb = false)
    {
        if (ReferenceEquals(_uploadedDocument, document) && _uploadedSrgb == enableSrgb) return;
        ClearUploadedDocument();
        _uploadedDocument = document;
        _uploadedSrgb = enableSrgb;

        var gl = _procs.Gl;

        // Track texture indices used strictly as linear normal maps so we never apply sRGB decode to them.
        var normalOnly = new bool[document.Textures.Count];
        var usedAsColor = new bool[document.Textures.Count];
        foreach (var mat in document.Materials)
        {
            MarkUsed(usedAsColor, mat.BaseColorTextureIndex);
            MarkUsed(usedAsColor, mat.ShadeTextureIndex);
            MarkUsed(usedAsColor, mat.MatcapTextureIndex);
            MarkUsed(usedAsColor, mat.EmissiveTextureIndex);
            MarkUsed(normalOnly, mat.NormalTextureIndex);
        }

        var probes = new MaterialTextureProbe[document.Textures.Count];
        for (var i = 0; i < document.Textures.Count; i++)
        {
            var isSrgb = enableSrgb && !(normalOnly[i] && !usedAsColor[i]);
            var (textureId, probe) = UploadEncodedTexture(document.Textures[i], i, isSrgb);
            _textures.Add(textureId);
            _textureProbes.Add(probe);
            probes[i] = probe;
        }
        LastMaterialReport = MaterialDiagnostics.Inspect(document, probes);

        var defaultMat = new VrmMaterial { Name = "Default" };

        for (var nodeIdx = 0; nodeIdx < document.Nodes.Count; nodeIdx++)
        {
            var node = document.Nodes[nodeIdx];
            if (node.MeshIndex < 0 || node.MeshIndex >= document.Meshes.Count) continue;

            var mesh = document.Meshes[node.MeshIndex];
            var skinIdx = node.SkinIndex >= 0 && node.SkinIndex < document.Skins.Count ? node.SkinIndex : -1;
            var tooManyBones = skinIdx >= 0 && document.Skins[skinIdx].JointNodeIndices.Length > ToonShaderSource.MaxGpuBones;

            foreach (var prim in mesh.Primitives)
            {
                if (prim.Positions.Length == 0 || prim.Indices.Length == 0) continue;
                var materialIndex = prim.MaterialIndex >= 0 && prim.MaterialIndex < document.Materials.Count
                    ? prim.MaterialIndex
                    : -1;
                var mat = materialIndex >= 0 ? document.Materials[materialIndex] : defaultMat;
                var plan = MaterialPlan.Resolve(mat, materialIndex, probes);

                var hasMorphs = prim.MorphTargets.Count > 0;
                var dynamic = hasMorphs || tooManyBones;
                var interleaved = BuildVertexData(prim, ReadOnlySpan<float>.Empty, null);

                var vao = gl.GenVertexArray();
                var vbo = gl.GenBuffer();
                var ebo = gl.GenBuffer();

                gl.BindVertexArray(vao);
                gl.BindBuffer(GlProcTable.GL_ARRAY_BUFFER, vbo);
                fixed (float* vPtr = interleaved)
                {
                    gl.BufferData(
                        GlProcTable.GL_ARRAY_BUFFER,
                        (nint)(interleaved.Length * sizeof(float)),
                        (nint)vPtr,
                        dynamic ? GlProcTable.GL_DYNAMIC_DRAW : GlProcTable.GL_STATIC_DRAW);
                }

                gl.BindBuffer(GlProcTable.GL_ELEMENT_ARRAY_BUFFER, ebo);
                fixed (uint* iPtr = prim.Indices)
                {
                    gl.BufferData(
                        GlProcTable.GL_ELEMENT_ARRAY_BUFFER,
                        (nint)(prim.Indices.Length * sizeof(uint)),
                        (nint)iPtr,
                        GlProcTable.GL_STATIC_DRAW);
                }

                gl.EnableVertexAttribArray(0);
                gl.VertexAttribPointer(0, 3, GlProcTable.GL_FLOAT, 0, VertexStrideBytes, IntPtr.Zero);
                gl.EnableVertexAttribArray(1);
                gl.VertexAttribPointer(1, 3, GlProcTable.GL_FLOAT, 0, VertexStrideBytes, (nint)(3 * sizeof(float)));
                gl.EnableVertexAttribArray(2);
                gl.VertexAttribPointer(2, 2, GlProcTable.GL_FLOAT, 0, VertexStrideBytes, (nint)(6 * sizeof(float)));
                gl.EnableVertexAttribArray(3);
                gl.VertexAttribPointer(3, 4, GlProcTable.GL_FLOAT, 0, VertexStrideBytes, (nint)(8 * sizeof(float)));
                gl.EnableVertexAttribArray(4);
                gl.VertexAttribPointer(4, 4, GlProcTable.GL_FLOAT, 0, VertexStrideBytes, (nint)(12 * sizeof(float)));
                gl.EnableVertexAttribArray(MaterialShaderContract.VertexColorAttributeLocation);
                gl.VertexAttribPointer(
                    MaterialShaderContract.VertexColorAttributeLocation,
                    4,
                    GlProcTable.GL_FLOAT,
                    0,
                    VertexStrideBytes,
                    (nint)(16 * sizeof(float)));
                gl.BindVertexArray(0);

                var matcapId = ResolveTextureIndex(mat.MatcapTextureIndex, out var usesMatcap);
                var normalId = ResolveTextureIndex(mat.NormalTextureIndex, out var usesNormal);
                var emissiveId = ResolveTextureIndex(mat.EmissiveTextureIndex, out var usesEmissive);

                _primitives.Add(new GpuPrimitive
                {
                    MeshIndex = node.MeshIndex,
                    NodeIndex = nodeIdx,
                    SkinIndex = skinIdx,
                    Source = prim,
                    Material = mat,
                    Plan = plan,
                    Vao = vao,
                    Vbo = vbo,
                    Ebo = ebo,
                    IndexCount = prim.Indices.Length,
                    DynamicVertexBuffer = dynamic,
                    UseCpuSkinning = tooManyBones,
                    BaseTextureId = ResolveTextureId(plan.BaseColor),
                    ShadeTextureId = ResolveTextureId(plan.Shade),
                    MatcapTextureId = matcapId,
                    NormalTextureId = normalId,
                    EmissiveTextureId = emissiveId,
                    UsesMatcap = usesMatcap,
                    UsesNormalMap = usesNormal,
                    UsesEmissiveTexture = usesEmissive,
                    BindSpaceCenter = ComputeCentroid(prim.Positions),
                    ScratchVertices = dynamic ? interleaved : null,
                    LastMorphWeights = hasMorphs ? new float[prim.MorphTargets.Count] : null,
                    MorphDirty = hasMorphs
                });
            }
        }

        _blended = _primitives.Where(p => p.Plan.Pass == MaterialPass.Blend).ToArray();
        _drawQueues = _blended.Select(p => p.Plan.RenderQueue).ToArray();
        _drawCenters = new Vector3[_blended.Length];
        _drawOrder = new int[_blended.Length];
    }

    public void Render(
        AvatarRuntime runtime,
        StageCamera camera,
        ToonShaderStyle style,
        int pixelWidth,
        int pixelHeight,
        VrmDebugOverlayOptions? overlay = null,
        double renderScaling = 1.0)
    {
        if (_disposed || pixelWidth <= 0 || pixelHeight <= 0) return;

        EnsureUploaded(runtime.Document, style.EnableSrgb);
        var gl = _procs.Gl;
        var pose = runtime.Pose;
        var lightDir = VrmMath.SafeNormalize(style.LightDirection, new Vector3(0.4f, 0.6f, 0.7f));
        var overrideBlend = Math.Clamp(style.StyleOverrideBlend, 0f, 1f);

        gl.Viewport(0, 0, pixelWidth, pixelHeight);
        gl.ClearColor(0f, 0f, 0f, 0f);
        gl.ClearDepth(1f);
        gl.DepthMask(1);
        gl.Clear(GlProcTable.GL_COLOR_BUFFER_BIT | GlProcTable.GL_DEPTH_BUFFER_BIT);

        gl.Enable(GlProcTable.GL_DEPTH_TEST);
        gl.DepthFunc(GlProcTable.GL_LEQUAL);
        gl.Enable(GlProcTable.GL_BLEND);
        // Premultiplied alpha blending matches Avalonia's OpenGlControlBase composition surface.
        _procs.BlendFuncSeparate(
            GlProcTable.GL_ONE,
            GlProcTable.GL_ONE_MINUS_SRC_ALPHA,
            GlProcTable.GL_ONE,
            GlProcTable.GL_ONE_MINUS_SRC_ALPHA);
        _procs.FrontFace(GlProcTable.GL_CCW);

        // Refresh dynamic vertex buffers (morph targets or >52-bone CPU skinning) once per frame.
        UpdateDynamicVertexBuffers(gl, pose);

        var fpMode = overlay?.FirstPersonMode ?? FirstPersonViewMode.ThirdPerson;
        var mainVp = camera.CreateViewProjection(pixelWidth / (float)pixelHeight);
        if (style.GroundShadowEnabled && fpMode != FirstPersonViewMode.FirstPerson)
            DrawGroundShadow(gl, pose, style, mainVp);

        DrawAvatarPass(gl, runtime, pose, camera, style, mainVp, pixelHeight, lightDir, overrideBlend, fpMode);

        // Optional FaceCamera Picture-in-Picture pass (matches UniVRM VRM10Viewer FaceCameraTarget).
        if (overlay is { ShowFaceCameraPiP: true } && _procs.HasScissor)
        {
            var scale = Math.Max(1.0, renderScaling);
            var pipSize = Math.Clamp((int)Math.Round(overlay.FaceCameraSizeDip * scale), 64, Math.Min(pixelWidth, pixelHeight) / 2);
            var margin = (int)Math.Round(14 * scale);
            var pipX = margin;
            var pipY = margin; // OpenGL origin is bottom-left.
            var faceCam = StageCamera.CreateFaceCamera(pose);
            var faceVp = faceCam.CreateViewProjection(1f);

            gl.Enable(GlProcTable.GL_SCISSOR_TEST);
            _procs.Scissor(pipX, pipY, pipSize, pipSize);
            gl.Viewport(pipX, pipY, pipSize, pipSize);
            gl.ClearColor(0.07f, 0.09f, 0.14f, 0.86f);
            gl.DepthMask(1);
            gl.Clear(GlProcTable.GL_COLOR_BUFFER_BIT | GlProcTable.GL_DEPTH_BUFFER_BIT);

            DrawAvatarPass(gl, runtime, pose, faceCam, style, faceVp, pipSize, lightDir, overrideBlend, FirstPersonViewMode.ThirdPerson);

            gl.Disable(GlProcTable.GL_SCISSOR_TEST);
            gl.Viewport(0, 0, pixelWidth, pixelHeight);
        }

        // Restore clean GL state for Avalonia compositor.
        gl.DepthMask(1);
        gl.Disable(GlProcTable.GL_CULL_FACE);
        gl.Disable(GlProcTable.GL_DEPTH_TEST);
        gl.ActiveTexture(GlProcTable.GL_TEXTURE4);
        gl.BindTexture(GlProcTable.GL_TEXTURE_2D, 0);
        gl.ActiveTexture(GlProcTable.GL_TEXTURE3);
        gl.BindTexture(GlProcTable.GL_TEXTURE_2D, 0);
        gl.ActiveTexture(GlProcTable.GL_TEXTURE2);
        gl.BindTexture(GlProcTable.GL_TEXTURE_2D, 0);
        gl.ActiveTexture(GlProcTable.GL_TEXTURE1);
        gl.BindTexture(GlProcTable.GL_TEXTURE_2D, 0);
        gl.ActiveTexture(GlProcTable.GL_TEXTURE0);
        gl.BindTexture(GlProcTable.GL_TEXTURE_2D, 0);
        gl.BindVertexArray(0);
        gl.UseProgram(0);
    }

    private void UpdateDynamicVertexBuffers(GlInterface gl, AvatarPose pose)
    {
        var computedSkins = new HashSet<int>();
        foreach (var gpu in _primitives)
        {
            if (!gpu.DynamicVertexBuffer || gpu.ScratchVertices is null) continue;
            var morphWeights = pose.GetResolvedMorphWeights(gpu.MeshIndex);

            if (!gpu.UseCpuSkinning)
            {
                if (!gpu.MorphDirty && !HasMorphChanged(morphWeights, gpu.LastMorphWeights))
                    continue;
                CopyMorphCache(morphWeights, gpu.LastMorphWeights);
                gpu.MorphDirty = false;
            }

            Matrix4x4[]? cpuBones = null;
            if (gpu.UseCpuSkinning && gpu.SkinIndex >= 0)
            {
                cpuBones = GetOrComputeSkinMatrices(pose, gpu.SkinIndex, computedSkins);
            }

            FillVertexData(gpu.Source, morphWeights, cpuBones, gpu.ScratchVertices);
            gl.BindBuffer(GlProcTable.GL_ARRAY_BUFFER, gpu.Vbo);
            fixed (float* vPtr = gpu.ScratchVertices)
            {
                _procs.BufferSubData(
                    GlProcTable.GL_ARRAY_BUFFER,
                    IntPtr.Zero,
                    (nint)(gpu.ScratchVertices.Length * sizeof(float)),
                    (nint)vPtr);
            }
        }
    }

    private static bool IsPrimitiveVisibleInView(AvatarPose pose, GpuPrimitive gpu, FirstPersonViewMode mode)
    {
        if (mode == FirstPersonViewMode.Both) return true;
        var flag = pose.GetEffectiveFirstPersonFlag(gpu.NodeIndex, FuFuVrm.Spec.VrmFirstPersonFlag.Auto);
        var vis = FuFuVrm.FirstPerson.FirstPersonSemantics.GetVisibility(flag, isSelf: true);
        return mode == FirstPersonViewMode.FirstPerson ? vis.FirstPerson : vis.ThirdPerson;
    }

    private void DrawAvatarPass(
        GlInterface gl,
        AvatarRuntime runtime,
        AvatarPose pose,
        StageCamera camera,
        ToonShaderStyle style,
        Matrix4x4 vp,
        int viewportHeight,
        Vector3 lightDir,
        float overrideBlend,
        FirstPersonViewMode fpMode)
    {
        var alphaToCoverage = style.AlphaToCoverage;
        if (alphaToCoverage)
        {
            gl.Enable(GlProcTable.GL_SAMPLE_ALPHA_TO_COVERAGE);
        }

        // --- Pass 1: Inverted-hull comic ink outline (opaque & masked surfaces only) ---
        if (style.OutlineEnabled && style.OutlineWidth > 1e-5f)
        {
            gl.UseProgram(_outlineProgram);
            gl.UniformMatrix4fv(_outlineLoc.ViewProj, 1, false, &vp);
            gl.Uniform1i(_outlineLoc.BaseTex, MaterialPlan.BaseColorTextureUnit);
            gl.Uniform1i(_outlineLoc.AlphaToCoverage, alphaToCoverage ? 1 : 0);
            gl.Uniform1i(_outlineLoc.SrgbOutput, style.EnableSrgb ? 1 : 0);
            gl.Uniform1f(_outlineLoc.ViewportHeight, viewportHeight);
            _procs.Uniform3f(_outlineLoc.LightDir, lightDir.X, lightDir.Y, lightDir.Z);
            _procs.Uniform3f(_outlineLoc.LightColor, style.LightColor.X, style.LightColor.Y, style.LightColor.Z);
            gl.Enable(GlProcTable.GL_CULL_FACE);
            _procs.CullFace(GlProcTable.GL_FRONT);
            gl.DepthMask(1);

            foreach (var gpu in _primitives)
            {
                if (!IsPrimitiveVisibleInView(pose, gpu, fpMode)) continue;
                var mat = pose.GetEffectiveMaterial(gpu.Plan.MaterialIndex);
                if (mat.AlphaMode == VrmAlphaMode.Blend) continue;
                if (mat.IsMToon && mat.OutlineWidthMode == FuFuVrm.MToon.MToonOutlineWidthMode.None) continue;

                BindSkinOrModel(gl, pose, gpu, _outlineLoc.Model, _outlineLoc.UseSkinning, _outlineLoc.Bones);
                var outlineWidth = style.UseFaithfulMToon
                    ? style.OutlineWidth * mat.OutlineWidth
                    : style.OutlineWidth;
                if (outlineWidth <= 1e-6f) continue;

                gl.Uniform1f(_outlineLoc.OutlineWidth, outlineWidth);
                gl.Uniform1i(_outlineLoc.OutlineWidthMode, (int)mat.OutlineWidthMode);
                gl.Uniform1f(_outlineLoc.OutlineLightingMix, mat.OutlineLightingMixFactor);
                var colors = pose.GetMaterial(gpu.Plan.MaterialIndex, mat);
                var st = ComputeAnimatedUvST(colors.TextureTransform, mat, runtime.ElapsedSeconds);
                _procs.Uniform4f(_outlineUv, st.X, st.Y, st.Z, st.W);
                _procs.Uniform4f(_outlineLoc.BaseColor, colors.BaseColorFactor.X, colors.BaseColorFactor.Y, colors.BaseColorFactor.Z, colors.BaseColorFactor.W);
                var oc = Vector3.Lerp(colors.OutlineColor, style.OutlineColor, overrideBlend);
                _procs.Uniform3f(_outlineLoc.OutlineColor, oc.X, oc.Y, oc.Z);
                gl.Uniform1i(_outlineLoc.AlphaMode, (int)mat.AlphaMode);
                gl.Uniform1f(_outlineLoc.AlphaCutoff, mat.AlphaCutoff);
                BindBaseTexture(gl, gpu.BaseTextureId);

                gl.BindVertexArray(gpu.Vao);
                gl.DrawElements(ResolveTopologyMode(gpu.Source.TopologyMode), gpu.IndexCount, GlProcTable.GL_UNSIGNED_INT, IntPtr.Zero);
            }
        }

        // --- Pass 2: Faithfully lit MToon 1.0 or optional NPR Pop-Art / Cel-Toon Fill ---
        gl.UseProgram(_toonProgram);
        gl.UniformMatrix4fv(_toonLoc.ViewProj, 1, false, &vp);
        gl.Uniform1i(_toonLoc.BaseTex, MaterialPlan.BaseColorTextureUnit);
        gl.Uniform1i(_toonLoc.ShadeTex, MaterialPlan.ShadeTextureUnit);
        gl.Uniform1i(_toonLoc.MatcapTex, MaterialPlan.MatcapTextureUnit);
        gl.Uniform1i(_toonLoc.NormalTex, MaterialPlan.NormalTextureUnit);
        gl.Uniform1i(_toonLoc.EmissiveTex, MaterialPlan.EmissiveTextureUnit);
        _procs.Uniform3f(_toonLoc.CameraPos, camera.Eye.X, camera.Eye.Y, camera.Eye.Z);
        _procs.Uniform3f(_toonLoc.LightDir, lightDir.X, lightDir.Y, lightDir.Z);
        _procs.Uniform3f(_toonLoc.LightColor, style.LightColor.X, style.LightColor.Y, style.LightColor.Z);
        _procs.Uniform3f(_toonLoc.AmbientColor, style.AmbientColor.X, style.AmbientColor.Y, style.AmbientColor.Z);
        gl.Uniform1f(_toonLoc.SpecularIntensity, style.SpecularIntensity);
        gl.Uniform1f(_toonLoc.ShadowThreshold, style.ShadowThreshold);
        gl.Uniform1f(_toonLoc.ShadowSmoothness, MathF.Max(0.002f, style.ShadowSmoothness));
        gl.Uniform1f(_toonLoc.ShadowTintStrength, style.ShadowTintStrength);
        _procs.Uniform3f(_toonLoc.SecondaryRimColor, style.SecondaryRimColor.X, style.SecondaryRimColor.Y, style.SecondaryRimColor.Z);
        gl.Uniform1f(_toonLoc.SecondaryRimIntensity, style.SecondaryRimIntensity);
        gl.Uniform1f(_toonLoc.HalftoneStrength, style.HalftoneStrength);
        gl.Uniform1f(_toonLoc.HalftoneScale, style.HalftoneScale);
        gl.Uniform1f(_toonLoc.ScanlineStrength, style.ScanlineStrength);
        gl.Uniform1f(_toonLoc.SaturationBoost, style.SaturationBoost);
        gl.Uniform1i(_toonLoc.SrgbOutput, style.EnableSrgb ? 1 : 0);
        gl.Uniform1f(_toonLoc.Time, runtime.ElapsedSeconds);

        DrawToonBucket(gl, pose, style, blendPass: false, alphaToCoverage, camera.Eye, fpMode, runtime.ElapsedSeconds);

        if (alphaToCoverage)
        {
            gl.Disable(GlProcTable.GL_SAMPLE_ALPHA_TO_COVERAGE);
        }

        DrawToonBucket(gl, pose, style, blendPass: true, alphaToCoverage: false, camera.Eye, fpMode, runtime.ElapsedSeconds);
    }

    private static Vector4 ComputeAnimatedUvST(Vector4 st, VrmMaterial mat, float elapsed)
    {
        if (MathF.Abs(mat.UvAnimationScrollXSpeed) <= 1e-5f && MathF.Abs(mat.UvAnimationScrollYSpeed) <= 1e-5f)
            return st;
        return new Vector4(st.X, st.Y, st.Z + mat.UvAnimationScrollXSpeed * elapsed, st.W + mat.UvAnimationScrollYSpeed * elapsed);
    }

    private void DrawGroundShadow(GlInterface gl, AvatarPose pose, ToonShaderStyle style, Matrix4x4 vp)
    {
        if (_groundProgram == 0) return;
        var opacity = Math.Clamp(style.GroundShadowOpacity, 0f, 1f);
        if (opacity <= 1e-4f) return;

        var (min, max) = CharacterHitTester.ComputeSkeletonWorldBounds(pose);
        var width = MathF.Max(0.12f, max.X - min.X);
        var depth = MathF.Max(0.12f, max.Z - min.Z);
        var center = new Vector3((min.X + max.X) * 0.5f, min.Y + 0.002f, (min.Z + max.Z) * 0.5f);
        var halfX = width * 0.5f * 1.18f;
        var halfZ = depth * 0.5f * 1.18f;

        gl.UseProgram(_groundProgram);
        gl.UniformMatrix4fv(_groundLoc.ViewProj, 1, false, &vp);
        _procs.Uniform3f(_groundLoc.GroundCenter, center.X, center.Y, center.Z);
        _procs.Uniform2f(_groundLoc.GroundHalfExtent, halfX, halfZ);
        var shadowColor = style.GroundShadowColor;
        _procs.Uniform3f(_groundLoc.ShadowColor, shadowColor.X, shadowColor.Y, shadowColor.Z);
        gl.Uniform1f(_groundLoc.ShadowOpacity, opacity);

        gl.Disable(GlProcTable.GL_CULL_FACE);
        gl.Disable(GlProcTable.GL_DEPTH_TEST);
        gl.DepthMask(0);
        gl.BindVertexArray(_groundVao);
        gl.DrawArrays(GlProcTable.GL_TRIANGLE_STRIP, 0, 4);
        gl.BindVertexArray(0);
        gl.DepthMask(1);
        gl.Enable(GlProcTable.GL_DEPTH_TEST);
    }

    private void DrawToonBucket(
        GlInterface gl,
        AvatarPose pose,
        ToonShaderStyle style,
        bool blendPass,
        bool alphaToCoverage,
        Vector3 cameraEye,
        FirstPersonViewMode fpMode,
        float elapsedSeconds)
    {
        gl.Uniform1i(_toonLoc.AlphaToCoverage, alphaToCoverage ? 1 : 0);

        if (!blendPass)
        {
            gl.DepthMask(1);
            for (var i = 0; i < _primitives.Count; i++)
            {
                var gpu = _primitives[i];
                var mat = pose.GetEffectiveMaterial(gpu.Plan.MaterialIndex);
                if (mat.AlphaMode == VrmAlphaMode.Blend) continue;
                if (!IsPrimitiveVisibleInView(pose, gpu, fpMode)) continue;
                DrawToonPrimitive(gl, pose, style, gpu, mat, elapsedSeconds);
            }
            return;
        }

        // Collect currently blended primitives (supports live AlphaMode override to Blend).
        var blendedList = new List<GpuPrimitive>();
        for (var i = 0; i < _primitives.Count; i++)
        {
            var gpu = _primitives[i];
            var mat = pose.GetEffectiveMaterial(gpu.Plan.MaterialIndex);
            if (mat.AlphaMode != VrmAlphaMode.Blend) continue;
            if (!IsPrimitiveVisibleInView(pose, gpu, fpMode)) continue;
            blendedList.Add(gpu);
        }
        if (blendedList.Count == 0) return;
        if (_drawCenters.Length < blendedList.Count)
        {
            _drawCenters = new Vector3[blendedList.Count];
            _drawOrder = new int[blendedList.Count];
            _drawQueues = new int[blendedList.Count];
        }
        for (var i = 0; i < blendedList.Count; i++)
        {
            var gpu = blendedList[i];
            var mat = pose.GetEffectiveMaterial(gpu.Plan.MaterialIndex);
            _drawCenters[i] = Vector3.Transform(gpu.BindSpaceCenter, pose.WorldMatrices[gpu.NodeIndex]);
            _drawQueues[i] = MaterialPlan.ResolveQueue(mat);
        }
        MaterialDrawOrder.SortBackToFront(
            _drawCenters.AsSpan(0, blendedList.Count),
            cameraEye,
            _drawOrder.AsSpan(0, blendedList.Count),
            _drawQueues.AsSpan(0, blendedList.Count));
        for (var k = 0; k < blendedList.Count; k++)
        {
            var gpu = blendedList[_drawOrder[k]];
            var mat = pose.GetEffectiveMaterial(gpu.Plan.MaterialIndex);
            gl.DepthMask(MaterialPlan.WritesDepth(mat) ? 1 : 0);
            DrawToonPrimitive(gl, pose, style, gpu, mat, elapsedSeconds);
        }
    }

    private Matrix4x4[] GetOrComputeSkinMatrices(AvatarPose pose, int skinIndex, HashSet<int> computedThisFrame)
    {
        var jointCount = pose.Document.Skins[skinIndex].JointNodeIndices.Length;
        if (!_skinFrameCache.TryGetValue(skinIndex, out var palette) || palette.Length < jointCount)
        {
            palette = new Matrix4x4[jointCount];
            _skinFrameCache[skinIndex] = palette;
        }
        if (computedThisFrame.Add(skinIndex))
            pose.ComputeSkinningMatrices(skinIndex, palette.AsSpan(0, jointCount));
        return palette;
    }

    private static int ResolveTopologyMode(int mode) => mode is >= 0 and <= 6 ? mode : GlProcTable.GL_TRIANGLES;

    private static void MarkUsed(bool[] flags, int textureIndex)
    {
        if ((uint)textureIndex < (uint)flags.Length) flags[textureIndex] = true;
    }

    private void DrawToonPrimitive(GlInterface gl, AvatarPose pose, ToonShaderStyle style, GpuPrimitive gpu, VrmMaterial mat, float elapsedSeconds)
    {
        if (mat.DoubleSided || mat.CullMode == 0)
        {
            gl.Disable(GlProcTable.GL_CULL_FACE);
        }
        else
        {
            gl.Enable(GlProcTable.GL_CULL_FACE);
            _procs.CullFace(mat.CullMode == 1 ? GlProcTable.GL_FRONT : GlProcTable.GL_BACK);
        }

        BindSkinOrModel(gl, pose, gpu, _toonLoc.Model, _toonLoc.UseSkinning, _toonLoc.Bones);
        var colors = pose.GetMaterial(gpu.Plan.MaterialIndex, mat);
        var st = ComputeAnimatedUvST(colors.TextureTransform, mat, elapsedSeconds);
        _procs.Uniform4f(_toonUv, st.X, st.Y, st.Z, st.W);
        _procs.Uniform4f(_toonLoc.BaseColor, colors.BaseColorFactor.X, colors.BaseColorFactor.Y, colors.BaseColorFactor.Z, colors.BaseColorFactor.W);
        _procs.Uniform3f(_toonLoc.ShadeColor, colors.ShadeColorFactor.X, colors.ShadeColorFactor.Y, colors.ShadeColorFactor.Z);
        _procs.Uniform3f(_toonLoc.EmissiveColor, colors.EmissiveFactor.X, colors.EmissiveFactor.Y, colors.EmissiveFactor.Z);
        gl.Uniform1i(_toonLoc.AlphaMode, (int)mat.AlphaMode);
        gl.Uniform1f(_toonLoc.AlphaCutoff, mat.AlphaCutoff);
        gl.Uniform1i(_toonLoc.IsUnlit, mat.IsUnlit ? 1 : 0);
        gl.Uniform1i(_toonLoc.IsMToon, style.UseFaithfulMToon && mat.IsMToon ? 1 : 0);
        gl.Uniform1i(_toonLoc.UseShadeTexture, gpu.Plan.UsesShadeTexture ? 1 : 0);
        gl.Uniform1i(_toonLoc.UseMatcap, gpu.UsesMatcap ? 1 : 0);
        _procs.Uniform3f(_toonLoc.MatcapFactor, colors.MatcapFactor.X, colors.MatcapFactor.Y, colors.MatcapFactor.Z);
        gl.Uniform1i(_toonLoc.UseNormalMap, gpu.UsesNormalMap ? 1 : 0);
        gl.Uniform1f(_toonLoc.NormalScale, mat.NormalScale);
        gl.Uniform1i(_toonLoc.UseEmissiveTexture, gpu.UsesEmissiveTexture ? 1 : 0);
        gl.Uniform1f(_toonLoc.EmissiveStrength, mat.EmissiveStrength);
        gl.Uniform1f(_toonLoc.ShadingShift, mat.ShadingShiftFactor);
        gl.Uniform1f(_toonLoc.ShadingToony, mat.ShadingToonyFactor);
        gl.Uniform1f(_toonLoc.GiEqualization, mat.GiEqualizationFactor);
        gl.Uniform1f(_toonLoc.RimLift, mat.ParametricRimLiftFactor);
        gl.Uniform1f(_toonLoc.RimLightingMix, mat.RimLightingMixFactor);

        var overrideBlend = Math.Clamp(style.StyleOverrideBlend, 0f, 1f);
        var rim = Vector3.Lerp(colors.RimColorFactor, style.RimColor, overrideBlend);
        _procs.Uniform3f(_toonLoc.RimColor, rim.X, rim.Y, rim.Z);
        gl.Uniform1f(_toonLoc.RimIntensity, style.RimIntensity);
        gl.Uniform1f(_toonLoc.RimPower, style.UseFaithfulMToon && mat.IsMToon
            ? MathF.Max(0.001f, mat.RimPower)
            : MathF.Max(0.5f, (mat.RimPower + style.RimPower) * 0.5f));

        BindMaterialTextures(gl, gpu.BaseTextureId, gpu.ShadeTextureId, gpu.MatcapTextureId, gpu.NormalTextureId, gpu.EmissiveTextureId);
        gl.BindVertexArray(gpu.Vao);
        gl.DrawElements(ResolveTopologyMode(gpu.Source.TopologyMode), gpu.IndexCount, GlProcTable.GL_UNSIGNED_INT, IntPtr.Zero);
    }

    private void BindSkinOrModel(
        GlInterface gl,
        AvatarPose pose,
        GpuPrimitive gpu,
        int modelLoc,
        int useSkinLoc,
        int bonesLoc)
    {
        if (gpu.SkinIndex >= 0 && !gpu.UseCpuSkinning)
        {
            var jointCount = Math.Min(
                pose.Document.Skins[gpu.SkinIndex].JointNodeIndices.Length,
                ToonShaderSource.MaxGpuBones);
            pose.ComputeSkinningMatrices(gpu.SkinIndex, _bonePalette.AsSpan(0, jointCount));
            gl.Uniform1i(useSkinLoc, 1);
            fixed (Matrix4x4* bPtr = _bonePalette)
            {
                gl.UniformMatrix4fv(bonesLoc, jointCount, false, bPtr);
            }
            var identity = Matrix4x4.Identity;
            gl.UniformMatrix4fv(modelLoc, 1, false, &identity);
        }
        else
        {
            var model = gpu.UseCpuSkinning ? Matrix4x4.Identity : pose.WorldMatrices[gpu.NodeIndex];
            gl.Uniform1i(useSkinLoc, 0);
            gl.UniformMatrix4fv(modelLoc, 1, false, &model);
        }
    }

    private void BindBaseTexture(GlInterface gl, int baseTextureId)
    {
        gl.ActiveTexture(GlProcTable.GL_TEXTURE0);
        gl.BindTexture(GlProcTable.GL_TEXTURE_2D, baseTextureId);
    }

    private void BindMaterialTextures(GlInterface gl, int baseTextureId, int shadeTextureId, int matcapTextureId, int normalTextureId, int emissiveTextureId)
    {
        gl.ActiveTexture(GlProcTable.GL_TEXTURE0);
        gl.BindTexture(GlProcTable.GL_TEXTURE_2D, baseTextureId);
        gl.ActiveTexture(GlProcTable.GL_TEXTURE1);
        gl.BindTexture(GlProcTable.GL_TEXTURE_2D, shadeTextureId);
        gl.ActiveTexture(GlProcTable.GL_TEXTURE2);
        gl.BindTexture(GlProcTable.GL_TEXTURE_2D, matcapTextureId);
        gl.ActiveTexture(GlProcTable.GL_TEXTURE3);
        gl.BindTexture(GlProcTable.GL_TEXTURE_2D, normalTextureId);
        gl.ActiveTexture(GlProcTable.GL_TEXTURE4);
        gl.BindTexture(GlProcTable.GL_TEXTURE_2D, emissiveTextureId);
        gl.ActiveTexture(GlProcTable.GL_TEXTURE0);
    }

    private int ResolveTextureIndex(int textureIndex, out bool isBound)
    {
        if (textureIndex >= 0 && textureIndex < _textures.Count && textureIndex < _textureProbes.Count && _textureProbes[textureIndex].IsUsable)
        {
            var id = _textures[textureIndex];
            if (id != 0)
            {
                isBound = true;
                return id;
            }
        }
        isBound = false;
        return _whiteTexture;
    }

    private int ResolveTextureId(MaterialTextureSlot slot)
    {
        if (!slot.IsBound || slot.TextureIndex < 0 || slot.TextureIndex >= _textures.Count)
            return _whiteTexture;
        var id = _textures[slot.TextureIndex];
        return id != 0 ? id : _whiteTexture;
    }

    private static Vector3 ComputeCentroid(Vector3[] positions)
    {
        if (positions.Length == 0) return Vector3.Zero;
        var sum = Vector3.Zero;
        for (var i = 0; i < positions.Length; i++) sum += positions[i];
        return sum / positions.Length;
    }

    private (int TextureId, MaterialTextureProbe Probe) UploadEncodedTexture(VrmTextureImage image, int textureIndex, bool isSrgb)
    {
        var bytes = image.EncodedBytes;
        if (bytes.Length == 0)
            return (_whiteTexture, new MaterialTextureProbe(textureIndex, MaterialTextureIssue.EmptyPayload, 0, 0));
        try
        {
            using var rgba = MaterialDiagnostics.DecodeTexture(bytes);
            var issue = MaterialDiagnostics.ClassifyDecodedPayload(bytes.Length, rgba?.Width ?? 0, rgba?.Height ?? 0);
            if (issue != MaterialTextureIssue.None || rgba is null)
                return (_whiteTexture, new MaterialTextureProbe(textureIndex, issue, 0, 0));

            SkiaSharp.SKBitmap uploadBitmap = rgba;
            SkiaSharp.SKBitmap? resized = null;
            if (rgba.Width > _maxTextureSize || rgba.Height > _maxTextureSize)
            {
                var scale = _maxTextureSize / (float)Math.Max(rgba.Width, rgba.Height);
                var targetW = Math.Max(1, (int)MathF.Floor(rgba.Width * scale));
                var targetH = Math.Max(1, (int)MathF.Floor(rgba.Height * scale));
                resized = rgba.Resize(new SkiaSharp.SKImageInfo(targetW, targetH, SkiaSharp.SKColorType.Rgba8888, rgba.AlphaType), SkiaSharp.SKSamplingOptions.Default);
                if (resized is null)
                    return (_whiteTexture, new MaterialTextureProbe(textureIndex, MaterialTextureIssue.DecodeFailed, 0, 0));
                uploadBitmap = resized;
            }

            try
            {
                var gl = _procs.Gl;
                var texId = gl.GenTexture();
                if (texId == 0)
                    return (_whiteTexture, new MaterialTextureProbe(textureIndex, MaterialTextureIssue.DecodeFailed, 0, 0));

                // Drain stale errors before texture upload.
                for (var i = 0; i < 4; i++)
                    if (_procs.GetError() == 0) break;

                gl.ActiveTexture(GlProcTable.GL_TEXTURE0);
                gl.BindTexture(GlProcTable.GL_TEXTURE_2D, texId);
                _procs.PixelStorei(GlProcTable.GL_UNPACK_ALIGNMENT, 1);
                var internalFormat = isSrgb ? GlProcTable.GL_SRGB8_ALPHA8 : GlProcTable.GL_RGBA;
                gl.TexImage2D(
                    GlProcTable.GL_TEXTURE_2D,
                    0,
                    internalFormat,
                    uploadBitmap.Width,
                    uploadBitmap.Height,
                    0,
                    GlProcTable.GL_RGBA,
                    GlProcTable.GL_UNSIGNED_BYTE,
                    uploadBitmap.GetPixels());

                if (_procs.GetError() != 0 && isSrgb)
                {
                    gl.TexImage2D(
                        GlProcTable.GL_TEXTURE_2D,
                        0,
                        GlProcTable.GL_RGBA,
                        uploadBitmap.Width,
                        uploadBitmap.Height,
                        0,
                        GlProcTable.GL_RGBA,
                        GlProcTable.GL_UNSIGNED_BYTE,
                        uploadBitmap.GetPixels());
                }

                var sampler = image.Sampler;
                var magFilter = sampler.MagFilter > 0 ? sampler.MagFilter : GlProcTable.GL_LINEAR;
                var minFilter = sampler.MinFilter > 0 ? sampler.MinFilter : GlProcTable.GL_LINEAR_MIPMAP_LINEAR;
                var wrapS = sampler.WrapS > 0 ? sampler.WrapS : GlProcTable.GL_REPEAT;
                var wrapT = sampler.WrapT > 0 ? sampler.WrapT : GlProcTable.GL_REPEAT;

                gl.TexParameteri(GlProcTable.GL_TEXTURE_2D, GlProcTable.GL_TEXTURE_MIN_FILTER, minFilter);
                gl.TexParameteri(GlProcTable.GL_TEXTURE_2D, GlProcTable.GL_TEXTURE_MAG_FILTER, magFilter);
                gl.TexParameteri(GlProcTable.GL_TEXTURE_2D, GlProcTable.GL_TEXTURE_WRAP_S, wrapS);
                gl.TexParameteri(GlProcTable.GL_TEXTURE_2D, GlProcTable.GL_TEXTURE_WRAP_T, wrapT);
                if (minFilter is >= 0x2700 and <= 0x2703)
                    _procs.GenerateMipmap(GlProcTable.GL_TEXTURE_2D);
                gl.BindTexture(GlProcTable.GL_TEXTURE_2D, 0);
                return (texId, new MaterialTextureProbe(textureIndex, MaterialTextureIssue.None, rgba.Width, rgba.Height));
            }
            finally
            {
                resized?.Dispose();
            }
        }
        catch
        {
            return (_whiteTexture, new MaterialTextureProbe(textureIndex, MaterialTextureIssue.DecodeFailed, 0, 0));
        }
    }

    private static int CreateSolidWhiteTexture(GlInterface gl)
    {
        gl.ActiveTexture(GlProcTable.GL_TEXTURE0);
        var texId = gl.GenTexture();
        gl.BindTexture(GlProcTable.GL_TEXTURE_2D, texId);
        uint whitePixel = 0xFFFFFFFF;
        gl.TexImage2D(
            GlProcTable.GL_TEXTURE_2D,
            0,
            GlProcTable.GL_RGBA,
            1,
            1,
            0,
            GlProcTable.GL_RGBA,
            GlProcTable.GL_UNSIGNED_BYTE,
            (nint)(&whitePixel));
        gl.TexParameteri(GlProcTable.GL_TEXTURE_2D, GlProcTable.GL_TEXTURE_MIN_FILTER, GlProcTable.GL_LINEAR);
        gl.TexParameteri(GlProcTable.GL_TEXTURE_2D, GlProcTable.GL_TEXTURE_MAG_FILTER, GlProcTable.GL_LINEAR);
        gl.BindTexture(GlProcTable.GL_TEXTURE_2D, 0);
        return texId;
    }

    private static float[] BuildVertexData(VrmPrimitive prim, ReadOnlySpan<float> morphWeights, Matrix4x4[]? cpuBones)
    {
        var data = new float[prim.Positions.Length * FloatsPerVertex];
        FillVertexData(prim, morphWeights, cpuBones, data);
        return data;
    }

    private static bool HasMorphChanged(ReadOnlySpan<float> current, float[]? previous)
    {
        if (previous is null) return false;
        var len = Math.Min(current.Length, previous.Length);
        for (var i = 0; i < len; i++)
        {
            if (MathF.Abs(current[i] - previous[i]) > 1e-5f)
                return true;
        }
        for (var i = len; i < previous.Length; i++)
        {
            if (previous[i] > 1e-5f)
                return true;
        }
        return false;
    }

    private static void CopyMorphCache(ReadOnlySpan<float> current, float[]? cache)
    {
        if (cache is null) return;
        var len = Math.Min(current.Length, cache.Length);
        current[..len].CopyTo(cache);
        if (len < cache.Length)
            Array.Clear(cache, len, cache.Length - len);
    }

    private static void FillVertexData(VrmPrimitive prim, ReadOnlySpan<float> morphWeights, Matrix4x4[]? cpuBones, float[] dst)
    {
        var count = prim.Positions.Length;
        var morphLimit = Math.Min(prim.MorphTargets.Count, morphWeights.Length);
        Span<int> activeIndices = morphLimit <= 128 ? stackalloc int[morphLimit] : new int[morphLimit];
        Span<float> activeWeights = morphLimit <= 128 ? stackalloc float[morphLimit] : new float[morphLimit];
        var activeCount = 0;
        for (var m = 0; m < morphLimit; m++)
        {
            var w = morphWeights[m];
            if (w > 1e-4f)
            {
                activeIndices[activeCount] = m;
                activeWeights[activeCount] = w;
                activeCount++;
            }
        }
        var colors = prim.Colors;

        for (var i = 0; i < count; i++)
        {
            var pos = prim.Positions[i];
            var norm = prim.Normals[i];
            for (var a = 0; a < activeCount; a++)
            {
                var w = activeWeights[a];
                var target = prim.MorphTargets[activeIndices[a]];
                if (i < target.PositionDeltas.Length) pos += target.PositionDeltas[i] * w;
                if (target.NormalDeltas is not null && i < target.NormalDeltas.Length) norm += target.NormalDeltas[i] * w;
            }

            var jBase = i * 4;
            var j0 = prim.JointIndices[jBase];
            var j1 = prim.JointIndices[jBase + 1];
            var j2 = prim.JointIndices[jBase + 2];
            var j3 = prim.JointIndices[jBase + 3];
            var jw = prim.JointWeights[i];

            if (cpuBones is not null)
            {
                var m0 = j0 < cpuBones.Length ? cpuBones[j0] : Matrix4x4.Identity;
                var m1 = j1 < cpuBones.Length ? cpuBones[j1] : Matrix4x4.Identity;
                var m2 = j2 < cpuBones.Length ? cpuBones[j2] : Matrix4x4.Identity;
                var m3 = j3 < cpuBones.Length ? cpuBones[j3] : Matrix4x4.Identity;
                var skin = m0 * jw.X + m1 * jw.Y + m2 * jw.Z + m3 * jw.W;
                pos = Vector3.Transform(pos, skin);
                norm = VrmMath.SafeNormalize(Vector3.TransformNormal(norm, skin), Vector3.UnitY);
            }
            else if (activeCount > 0)
            {
                norm = VrmMath.SafeNormalize(norm, Vector3.UnitY);
            }

            var o = i * FloatsPerVertex;
            var uv = prim.TexCoords[i];
            dst[o + 0] = pos.X;
            dst[o + 1] = pos.Y;
            dst[o + 2] = pos.Z;
            dst[o + 3] = norm.X;
            dst[o + 4] = norm.Y;
            dst[o + 5] = norm.Z;
            dst[o + 6] = uv.X;
            dst[o + 7] = uv.Y;
            dst[o + 8] = j0;
            dst[o + 9] = j1;
            dst[o + 10] = j2;
            dst[o + 11] = j3;
            dst[o + 12] = jw.X;
            dst[o + 13] = jw.Y;
            dst[o + 14] = jw.Z;
            dst[o + 15] = jw.W;
            var color = colors is not null && i < colors.Length ? colors[i] : Vector4.One;
            dst[o + 16] = color.X;
            dst[o + 17] = color.Y;
            dst[o + 18] = color.Z;
            dst[o + 19] = color.W;
        }
    }

    private static bool TryCompileProgram(GlInterface gl, string vertexSrc, string fragmentSrc, out int program, out string error)
    {
        program = 0;
        var vs = gl.CreateShader(GlProcTable.GL_VERTEX_SHADER);
        var vsErr = gl.CompileShaderAndGetError(vs, vertexSrc);
        if (!string.IsNullOrWhiteSpace(vsErr))
        {
            gl.DeleteShader(vs);
            error = $"VS: {vsErr}";
            return false;
        }

        var fs = gl.CreateShader(GlProcTable.GL_FRAGMENT_SHADER);
        var fsErr = gl.CompileShaderAndGetError(fs, fragmentSrc);
        if (!string.IsNullOrWhiteSpace(fsErr))
        {
            gl.DeleteShader(vs);
            gl.DeleteShader(fs);
            error = $"FS: {fsErr}";
            return false;
        }

        var prog = gl.CreateProgram();
        gl.AttachShader(prog, vs);
        gl.AttachShader(prog, fs);
        var linkErr = gl.LinkProgramAndGetError(prog);
        gl.DeleteShader(vs);
        gl.DeleteShader(fs);
        if (!string.IsNullOrWhiteSpace(linkErr))
        {
            gl.DeleteProgram(prog);
            error = $"Link: {linkErr}";
            return false;
        }

        program = prog;
        error = string.Empty;
        return true;
    }

    private void ClearUploadedDocument()
    {
        var gl = _procs.Gl;
        foreach (var gpu in _primitives)
        {
            gl.DeleteVertexArray(gpu.Vao);
            gl.DeleteBuffer(gpu.Vbo);
            gl.DeleteBuffer(gpu.Ebo);
        }
        _primitives.Clear();
        _skinFrameCache.Clear();
        _textureProbes.Clear();
        _blended = [];

        foreach (var tex in _textures)
        {
            if (tex != 0 && tex != _whiteTexture)
                gl.DeleteTexture(tex);
        }
        _textures.Clear();
        _uploadedDocument = null;
        LastMaterialReport = MaterialDiagnosticsReport.Empty;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        ClearUploadedDocument();
        var gl = _procs.Gl;
        if (_groundVao != 0) gl.DeleteVertexArray(_groundVao);
        if (_groundProgram != 0) gl.DeleteProgram(_groundProgram);
        if (_whiteTexture != 0) gl.DeleteTexture(_whiteTexture);
        if (_toonProgram != 0) gl.DeleteProgram(_toonProgram);
        if (_outlineProgram != 0) gl.DeleteProgram(_outlineProgram);
    }
}

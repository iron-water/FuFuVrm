using System.Runtime.InteropServices;
using Avalonia.OpenGL;

namespace FuFuVrm.Avalonia;

/// <summary>
/// Thin, zero-external-dependency OpenGL / OpenGL ES 3.0 proc wrapper over Avalonia's native
/// <see cref="GlInterface"/>. Eliminates heavy third-party GL binding dependencies.
/// </summary>
internal sealed class GlProcTable
{
    public const int GL_COLOR_BUFFER_BIT = 0x00004000;
    public const int GL_DEPTH_BUFFER_BIT = 0x00000100;
    public const int GL_TRIANGLES = 0x0004;
    public const int GL_TRIANGLE_STRIP = 0x0005;
    public const int GL_UNSIGNED_BYTE = 0x1401;
    public const int GL_UNSIGNED_INT = 0x1405;
    public const int GL_FLOAT = 0x1406;
    public const int GL_DEPTH_TEST = 0x0B71;
    public const int GL_CULL_FACE = 0x0B44;
    public const int GL_BLEND = 0x0BE2;
    public const int GL_SCISSOR_TEST = 0x0C11;
    public const int GL_FRONT = 0x0404;
    public const int GL_BACK = 0x0405;
    public const int GL_CCW = 0x0901;
    public const int GL_LEQUAL = 0x0203;
    public const int GL_ONE = 1;
    public const int GL_SRC_ALPHA = 0x0302;
    public const int GL_ONE_MINUS_SRC_ALPHA = 0x0303;
    public const int GL_SAMPLE_ALPHA_TO_COVERAGE = 0x809E;
    public const int GL_SAMPLE_ALPHA_TO_ONE = 0x8091;
    public const int GL_TEXTURE_2D = 0x0DE1;
    public const int GL_TEXTURE0 = 0x84C0;
    public const int GL_TEXTURE1 = 0x84C1;
    public const int GL_TEXTURE2 = 0x84C2;
    public const int GL_TEXTURE3 = 0x84C3;
    public const int GL_TEXTURE4 = 0x84C4;
    public const int GL_RGBA = 0x1908;
    public const int GL_SRGB8_ALPHA8 = 0x8C43;
    public const int GL_UNPACK_ALIGNMENT = 0x0CF5;
    public const int GL_MAX_TEXTURE_SIZE = 0x0D33;
    public const int GL_TEXTURE_MIN_FILTER = 0x2801;
    public const int GL_TEXTURE_MAG_FILTER = 0x2800;
    public const int GL_TEXTURE_WRAP_S = 0x2802;
    public const int GL_TEXTURE_WRAP_T = 0x2803;
    public const int GL_NEAREST = 0x2600;
    public const int GL_LINEAR = 0x2601;
    public const int GL_LINEAR_MIPMAP_LINEAR = 0x2703;
    public const int GL_REPEAT = 0x2901;
    public const int GL_CLAMP_TO_EDGE = 0x812F;
    public const int GL_MIRRORED_REPEAT = 0x8370;
    public const int GL_ARRAY_BUFFER = 0x8892;
    public const int GL_ELEMENT_ARRAY_BUFFER = 0x8893;
    public const int GL_STATIC_DRAW = 0x88E4;
    public const int GL_DYNAMIC_DRAW = 0x88E8;
    public const int GL_FRAGMENT_SHADER = 0x8B30;
    public const int GL_VERTEX_SHADER = 0x8B31;

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate void GlCullFaceDelegate(int mode);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate void GlFrontFaceDelegate(int mode);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate void GlBlendFuncSeparateDelegate(int srcRgb, int dstRgb, int srcAlpha, int dstAlpha);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate void GlUniform2fDelegate(int location, float x, float y);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate void GlUniform3fDelegate(int location, float x, float y, float z);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate void GlUniform4fDelegate(int location, float x, float y, float z, float w);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate void GlBufferSubDataDelegate(int target, nint offset, nint size, nint data);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate void GlGenerateMipmapDelegate(int target);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate void GlPixelStoreiDelegate(int pname, int param);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int GlGetErrorDelegate();

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate void GlGetIntegervDelegate(int pname, out int data);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate void GlScissorDelegate(int x, int y, int width, int height);

    private readonly GlCullFaceDelegate? _cullFace;
    private readonly GlFrontFaceDelegate? _frontFace;
    private readonly GlBlendFuncSeparateDelegate? _blendFuncSeparate;
    private readonly GlUniform2fDelegate? _uniform2f;
    private readonly GlUniform3fDelegate? _uniform3f;
    private readonly GlUniform4fDelegate? _uniform4f;
    private readonly GlBufferSubDataDelegate? _bufferSubData;
    private readonly GlGenerateMipmapDelegate? _generateMipmap;
    private readonly GlPixelStoreiDelegate? _pixelStorei;
    private readonly GlGetErrorDelegate? _getError;
    private readonly GlGetIntegervDelegate? _getIntegerv;
    private readonly GlScissorDelegate? _scissor;

    public GlProcTable(GlInterface gl)
    {
        Gl = gl ?? throw new ArgumentNullException(nameof(gl));
        _cullFace = Load<GlCullFaceDelegate>(gl, "glCullFace");
        _frontFace = Load<GlFrontFaceDelegate>(gl, "glFrontFace");
        _blendFuncSeparate = Load<GlBlendFuncSeparateDelegate>(gl, "glBlendFuncSeparate");
        _uniform2f = Load<GlUniform2fDelegate>(gl, "glUniform2f");
        _uniform3f = Load<GlUniform3fDelegate>(gl, "glUniform3f");
        _uniform4f = Load<GlUniform4fDelegate>(gl, "glUniform4f");
        _bufferSubData = Load<GlBufferSubDataDelegate>(gl, "glBufferSubData");
        _generateMipmap = Load<GlGenerateMipmapDelegate>(gl, "glGenerateMipmap");
        _pixelStorei = Load<GlPixelStoreiDelegate>(gl, "glPixelStorei");
        _getError = Load<GlGetErrorDelegate>(gl, "glGetError");
        _getIntegerv = Load<GlGetIntegervDelegate>(gl, "glGetIntegerv");
        _scissor = Load<GlScissorDelegate>(gl, "glScissor");
    }

    public GlInterface Gl { get; }

    public bool HasRequiredExtensions =>
        Gl.IsGenVertexArraysAvailable
        && Gl.IsBindVertexArrayAvailable
        && _cullFace is not null
        && _uniform3f is not null
        && _uniform4f is not null;

    /// <summary>
    /// Procs the renderer calls unconditionally. Previously only a subset was checked, so a missing
    /// glBlendFuncSeparate / glBufferSubData / glGenerateMipmap silently produced unblended, stale or
    /// black (incomplete mip chain) output while still reporting "GPU NPR Ready".
    /// </summary>
    public IReadOnlyList<string> MissingRequiredProcs
    {
        get
        {
            var missing = new List<string>();
            if (_cullFace is null) missing.Add("glCullFace");
            if (_frontFace is null) missing.Add("glFrontFace");
            if (_blendFuncSeparate is null) missing.Add("glBlendFuncSeparate");
            if (_uniform2f is null) missing.Add("glUniform2f");
            if (_uniform3f is null) missing.Add("glUniform3f");
            if (_uniform4f is null) missing.Add("glUniform4f");
            if (_bufferSubData is null) missing.Add("glBufferSubData");
            if (_generateMipmap is null) missing.Add("glGenerateMipmap");
            return missing;
        }
    }

    public void CullFace(int mode) => _cullFace?.Invoke(mode);
    public void FrontFace(int mode) => _frontFace?.Invoke(mode);
    public void BlendFuncSeparate(int srcRgb, int dstRgb, int srcAlpha, int dstAlpha) =>
        _blendFuncSeparate?.Invoke(srcRgb, dstRgb, srcAlpha, dstAlpha);
    public void Uniform2f(int loc, float x, float y) { if (loc >= 0) _uniform2f?.Invoke(loc, x, y); }
    public void Uniform3f(int loc, float x, float y, float z) { if (loc >= 0) _uniform3f?.Invoke(loc, x, y, z); }
    public void Uniform4f(int loc, float x, float y, float z, float w) { if (loc >= 0) _uniform4f?.Invoke(loc, x, y, z, w); }
    public void BufferSubData(int target, nint offset, nint size, nint data) =>
        _bufferSubData?.Invoke(target, offset, size, data);
    public void GenerateMipmap(int target) => _generateMipmap?.Invoke(target);
    public void PixelStorei(int pname, int param) => _pixelStorei?.Invoke(pname, param);
    public bool HasScissor => _scissor is not null;
    public void Scissor(int x, int y, int width, int height) => _scissor?.Invoke(x, y, width, height);
    public int GetError() => _getError?.Invoke() ?? 0;
    public int GetInteger(int pname, int fallback = 0)
    {
        if (_getIntegerv is null) return fallback;
        _getIntegerv(pname, out var value);
        return value;
    }

    private static T? Load<T>(GlInterface gl, string name) where T : Delegate
    {
        var ptr = gl.GetProcAddress(name);
        return ptr == IntPtr.Zero ? null : Marshal.GetDelegateForFunctionPointer<T>(ptr);
    }
}

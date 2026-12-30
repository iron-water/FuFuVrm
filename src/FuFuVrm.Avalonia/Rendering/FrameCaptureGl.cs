using System.Runtime.InteropServices;
using Avalonia.OpenGL;

namespace FuFuVrm.Avalonia;

/// <summary>
/// Minimal GL readback helper for real framebuffer capture. Functions not wrapped by Avalonia's
/// <see cref="GlInterface"/> are resolved through <see cref="GlInterface.GetProcAddress"/>.
/// </summary>
internal static unsafe class FrameCaptureGl
{
    private const int GlFramebuffer = 0x8D40;
    private const int GlFramebufferComplete = 0x8CD5;
    private const int GlBack = 0x0405;
    private const int GlColorAttachment0 = 0x8CE0;
    private const int GlRgba = 0x1908;
    private const int GlUnsignedByte = 0x1401;

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate void GlReadPixelsDelegate(int x, int y, int width, int height, int format, int type, void* pixels);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int GlGetErrorDelegate();

    public static bool TryReadRgba(
        GlInterface gl,
        int framebuffer,
        int width,
        int height,
        out byte[] topDownRgba,
        out string error)
    {
        topDownRgba = [];
        error = string.Empty;

        if (width <= 0 || height <= 0)
        {
            error = $"Invalid capture size {width}x{height}.";
            return false;
        }

        var readPixelsPtr = gl.GetProcAddress("glReadPixels");
        if (readPixelsPtr == IntPtr.Zero)
        {
            error = "glReadPixels is not available (GlInterface.GetProcAddress returned null).";
            return false;
        }

        var getErrorPtr = gl.GetProcAddress("glGetError");
        if (getErrorPtr == IntPtr.Zero)
        {
            error = "glGetError is not available; cannot verify the GL readback.";
            return false;
        }

        var readPixels = Marshal.GetDelegateForFunctionPointer<GlReadPixelsDelegate>(readPixelsPtr);
        var getError = Marshal.GetDelegateForFunctionPointer<GlGetErrorDelegate>(getErrorPtr);

        gl.BindFramebuffer(GlFramebuffer, framebuffer);
        var status = gl.CheckFramebufferStatus(GlFramebuffer);
        if (status != GlFramebufferComplete)
        {
            error = $"Framebuffer {framebuffer} is not complete (status=0x{status:X4}).";
            return false;
        }

        // Drain previous errors before ReadBuffer so errors reported below belong strictly to readback.
        for (var i = 0; i < 8; i++)
        {
            if (getError() == 0) break;
        }

        if (gl.IsReadBufferAvailable)
            gl.ReadBuffer(framebuffer == 0 ? GlBack : GlColorAttachment0);

        var bottomUp = new byte[checked(width * height * 4)];
        fixed (byte* ptr = bottomUp)
        {
            readPixels(0, 0, width, height, GlRgba, GlUnsignedByte, ptr);
        }

        gl.Finish();
        var glError = getError();
        if (glError != 0)
        {
            error = $"glReadPixels failed with GL error 0x{glError:X4}.";
            return false;
        }

        var stride = width * 4;
        var topDown = new byte[bottomUp.Length];
        for (var y = 0; y < height; y++)
            Buffer.BlockCopy(bottomUp, (height - 1 - y) * stride, topDown, y * stride, stride);

        topDownRgba = topDown;
        return true;
    }
}

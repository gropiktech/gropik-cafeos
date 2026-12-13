using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using static Gropik.Launcher.RemoteNative;

namespace Gropik.Launcher;

/// <summary>
/// Captures the primary monitor with plain GDI at the requested width (shrunk with the Windows "halftone" filter, which keeps text
/// readable). Limits: primary monitor only; cannot see the secure desktop (UAC prompts, Ctrl+Alt+Del screen).
/// A faster capture (DXGI desktop duplication) can replace this later without changing anything else.
/// </summary>
sealed class ScreenGrabber
{
    public (byte[] pixels, int w, int h)? Capture(int maxWidth)
    {
        var sw = GetSystemMetrics(SM_CXSCREEN); var sh = GetSystemMetrics(SM_CYSCREEN);
        if (sw <= 0 || sh <= 0) return null;
        var scale = Math.Min(1.0, maxWidth / (double)sw);
        var w = Math.Max(16, (int)(sw * scale)); var h = Math.Max(16, (int)(sh * scale));

        var screen = GetDC(IntPtr.Zero);
        var mem = CreateCompatibleDC(screen);
        var bmp = CreateCompatibleBitmap(screen, w, h);
        var old = SelectObject(mem, bmp);
        var pixels = new byte[w * h * 4];
        try
        {
            SetStretchBltMode(mem, scale < 1.0 ? HALFTONE : 3 /* COLORONCOLOR: no filtering needed at full size */);
            StretchBlt(mem, 0, 0, w, h, screen, 0, 0, sw, sh, SRCCOPY | CAPTUREBLT);

            var ci = new CURSORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<CURSORINFO>() };
            if (GetCursorInfo(ref ci) && (ci.flags & CURSOR_SHOWING) != 0)
                DrawIconEx(mem, (int)(ci.pt.x * scale), (int)(ci.pt.y * scale), ci.hCursor, 0, 0, 0, IntPtr.Zero, DI_NORMAL);

            var bi = new BITMAPINFO { header = new BITMAPINFOHEADER { biSize = (uint)System.Runtime.InteropServices.Marshal.SizeOf<BITMAPINFOHEADER>(), biWidth = w, biHeight = -h, biPlanes = 1, biBitCount = 32 } };
            if (GetDIBits(mem, bmp, 0, (uint)h, pixels, ref bi, 0) == 0) return null;
        }
        finally { SelectObject(mem, old); DeleteObject(bmp); DeleteDC(mem); ReleaseDC(IntPtr.Zero, screen); }
        return (pixels, w, h);
    }

    /// <summary>JPEG of one rectangle of a captured frame.</summary>
    public static byte[] Jpeg(byte[] pixels, int frameW, int x, int y, int w, int h, int quality)
    {
        var strip = new byte[w * h * 4];
        for (var r = 0; r < h; r++) Buffer.BlockCopy(pixels, ((y + r) * frameW + x) * 4, strip, r * w * 4, w * 4);
        var src = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgr32, null, strip, w * 4);
        src.Freeze();
        var enc = new JpegBitmapEncoder { QualityLevel = Math.Clamp(quality, 10, 100) };
        enc.Frames.Add(BitmapFrame.Create(src));
        using var ms = new MemoryStream();
        enc.Save(ms);
        return ms.ToArray();
    }
}

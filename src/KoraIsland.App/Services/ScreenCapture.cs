using System;
using System.Runtime.InteropServices;
using KoraIsland.App.Platform;
using KoraIsland.Core;

namespace KoraIsland.App.Services;

/// <summary>
/// Copies a block of the screen into a reusable 32-bit DIB with GDI. The island excludes itself from capture first
/// (<see cref="Native.WdaExcludeFromCapture"/>), so the copy is what is behind it. Pixels stay in memory, never saved.
/// One <see cref="Grab"/> at a time; it may run on any thread.
/// </summary>
internal sealed class ScreenCapture : IDisposable
{
    private IntPtr _dc, _bitmap, _bits, _previous;
    private int _width, _height;

    /// <summary>
    /// Copies <paramref name="area"/> into <paramref name="bgra"/> (width × height × 4 bytes), repeating the edge of
    /// <paramref name="screen"/> where the area reaches past it. False when Windows refused this frame (e.g. a UAC prompt).
    /// </summary>
    public bool Grab(PixelRect area, PixelRect screen, byte[] bgra)
    {
        var visible = Backdrop.Visible(area, screen);
        if (visible.Width <= 0 || visible.Height <= 0) return false;
        Ensure(area.Width, area.Height);
        var desktop = Native.GetDC(IntPtr.Zero);
        try
        {
            if (!Native.BitBlt(_dc, visible.Left - area.Left, visible.Top - area.Top, visible.Width, visible.Height,
                desktop, visible.Left, visible.Top, Native.SrcCopy)) return false;
        }
        finally { Native.ReleaseDC(IntPtr.Zero, desktop); }
        Native.GdiFlush();
        Marshal.Copy(_bits, bgra, 0, area.Width * area.Height * 4);
        Backdrop.ExtendEdges(bgra, area.Width, area.Height, new PixelRect(visible.Left - area.Left, visible.Top - area.Top,
            visible.Right - area.Left, visible.Bottom - area.Top));
        return true;
    }

    private void Ensure(int width, int height)
    {
        if (_bitmap != IntPtr.Zero && width == _width && height == _height) return;
        Release();
        if (_dc == IntPtr.Zero) _dc = Native.CreateCompatibleDC(IntPtr.Zero);
        // Negative height: top-down rows, matching WPF's pixel order.
        var info = new Native.BitmapInfo { Size = Marshal.SizeOf<Native.BitmapInfo>(), Width = width, Height = -height, Planes = 1, BitCount = 32 };
        _bitmap = Native.CreateDIBSection(IntPtr.Zero, ref info, 0, out _bits, IntPtr.Zero, 0);
        if (_dc == IntPtr.Zero || _bitmap == IntPtr.Zero) throw new InvalidOperationException("Could not allocate the glass backdrop.");
        _previous = Native.SelectObject(_dc, _bitmap);
        _width = width; _height = height;
    }

    private void Release()
    {
        if (_bitmap == IntPtr.Zero) return;
        Native.SelectObject(_dc, _previous); Native.DeleteObject(_bitmap);
        _bitmap = _bits = IntPtr.Zero;
    }

    public void Dispose()
    {
        Release();
        if (_dc != IntPtr.Zero) { Native.DeleteDC(_dc); _dc = IntPtr.Zero; }
    }
}

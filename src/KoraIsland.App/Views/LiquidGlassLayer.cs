using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Media.Media3D;
using System.Windows.Threading;
using KoraIsland.App.Platform;
using KoraIsland.App.Services;
using KoraIsland.Core;

namespace KoraIsland.App.Views;

/// <summary>
/// Real Liquid Glass: the screen behind the island (captured with the island excluded), lightly blurred and bent by
/// <see cref="GlassEffect"/>. Captures only while shown, off the UI thread: 30 times a second while the backdrop
/// changes, twice a second once it has been still, and at full rate again as soon as <see cref="Nudge"/> says
/// something moved. Unchanged frames are dropped, so a still desktop causes no redraws.
/// The backdrop is pinned to the screen, not to the island: it covers the whole window plus <see cref="Margin"/>, and the
/// island (the layer) moves and resizes over it, so growing or shrinking reveals the desktop instead of stretching it.
/// The glass fades in once its first frame is ready and fades out when it stops, over the solid surface underneath.
/// </summary>
internal sealed class LiquidGlassLayer : IDisposable
{
    /// <summary>Backdrop kept around the island (DIPs), more than the rim's furthest pull (refraction × (1 + dispersion)).</summary>
    public const double Margin = 40;
    /// <summary>How much of the glass shows, 0–1. It scales the shader's own alpha, so the effect never sits inside an opacity group the way it would with the layer's Opacity.</summary>
    private static readonly DependencyProperty PresenceProperty = DependencyProperty.RegisterAttached("Presence", typeof(double), typeof(LiquidGlassLayer),
        new PropertyMetadata(1.0, (d, e) =>
        {
            if (((UIElement)d).Effect is GlassEffect glass) { var f = glass.Finish; glass.Finish = new Point4D(f.X, f.Y, (double)e.NewValue, f.W); }
        }));
    private const int StillFrames = 20;
    private const int FadeInMs = 220, FadeOutMs = 160;
    private static readonly TimeSpan Fast = TimeSpan.FromMilliseconds(33), Idle = TimeSpan.FromMilliseconds(500);
    private readonly Window _window;
    private readonly Border _surface;
    private readonly FrameworkElement _layer;
    private readonly ImageBrush _picture = new() { Stretch = Stretch.Fill, ViewboxUnits = BrushMappingMode.Absolute };
    private readonly GlassEffect? _effect;
    private readonly DispatcherTimer _timer;
    private readonly ScreenCapture _capture = new();
    private WriteableBitmap? _bitmap;
    private byte[] _shown = Array.Empty<byte>(), _next = Array.Empty<byte>();
    private PixelRect _shownArea;
    private Task<bool>? _grab;
    private bool _running, _failed, _faded;
    private int _still;

    public LiquidGlassLayer(Window window, Border surface, FrameworkElement layer, Shape backdrop)
    {
        _window = window; _surface = surface; _layer = layer; backdrop.Fill = _picture;
        _layer.Margin = new Thickness(-Margin); // overhangs the island; the surface clips it
        if (GlassEffect.Shader is not null) { _effect = new GlassEffect(); _layer.Effect = _effect; }
        _layer.SizeChanged += (_, _) => { Shape(); Anchor(); };
        _timer = new DispatcherTimer(DispatcherPriority.Background, window.Dispatcher) { Interval = Fast };
        _timer.Tick += (_, _) => Capture();
    }

    public Color TintColor
    {
        set { if (_effect is { } e) e.Tint = value; }
    }

    /// <summary>How much the middle is tinted for readability, 0–1. Follows the island as it grows, so it can change every frame.</summary>
    public double Tint
    {
        set { if (_effect is { } e) { var o = e.Optics; e.Optics = new Point4D(o.X, o.Y, o.Z, value); } }
    }

    /// <summary>
    /// Runs the glass, or stops it and returns to the solid surface. With <paramref name="animate"/> the change is a
    /// fade, not a pop. Does nothing if the shader or capture is unavailable on this PC.
    /// </summary>
    public void Show(bool on, bool animate = true)
    {
        on &= _effect is not null && !_failed;
        Shape();
        if (on == _running) { Nudge(); return; }
        var hwnd = new WindowInteropHelper(_window).Handle;
        // Without the exclusion the capture would see the island itself and feed back into the glass.
        if (on && !Native.SetWindowDisplayAffinity(hwnd, Native.WdaExcludeFromCapture))
        { AppLog.Write("Glass.Affinity", new System.ComponentModel.Win32Exception()); _failed = true; return; }
        if (!on) Native.SetWindowDisplayAffinity(hwnd, Native.WdaNone);
        _running = on;
        if (on)
        {
            _layer.Visibility = Visibility.Visible;
            // A glass still fading out has a recent frame to come back to; otherwise wait for the first capture.
            if (_bitmap is null) { _faded = false; Fade(0, 0); } else { _faded = true; Fade(1, FadeInMs); }
            _still = 0; _timer.Interval = Fast; _timer.Start();
            Refresh();
            return;
        }
        _timer.Stop();
        if (animate && _layer.Visibility == Visibility.Visible && _bitmap is not null) Fade(0, FadeOutMs, Release);
        else Release();
    }

    /// <summary>Hides the layer and frees its frame. The solid surface underneath is what shows again.</summary>
    private void Release()
    {
        if (_running) return; // switched back on while it was fading out
        _layer.Visibility = Visibility.Collapsed;
        Fade(1, 0);
        _picture.ImageSource = _bitmap = null; _shown = Array.Empty<byte>(); _faded = false;
    }

    /// <summary>Fades the glass to <paramref name="to"/>; <paramref name="done"/> runs when it arrives (unless another fade took over).</summary>
    private void Fade(double to, int ms, Action? done = null) => Tween.To(_layer, PresenceProperty, to, ms, done: done);

    private async void Capture()
    {
        if (_grab is not null || !_running || Area() is not { } area || Screen() is not { } screen) return;
        int length = area.Width * area.Height * 4;
        if (_next.Length != length) _next = new byte[length];
        var next = _next;
        bool captured;
        try { captured = await (_grab = Task.Run(() => _capture.Grab(area, screen, next))); }
        catch (Exception error) { AppLog.Write("Glass.Capture", error); _failed = true; Show(false, animate: false); return; }
        finally { _grab = null; }
        if (!_running || !captured) return;
        if (area == _shownArea && _bitmap is not null && next.AsSpan().SequenceEqual(_shown))
        {
            if (++_still == StillFrames) _timer.Interval = Idle;
            return;
        }
        Nudge();
        (_shown, _next) = (next, _shown); _shownArea = area;
        if (_bitmap is null || _bitmap.PixelWidth != area.Width || _bitmap.PixelHeight != area.Height)
            _picture.ImageSource = _bitmap = new WriteableBitmap(area.Width, area.Height, 96, 96, PixelFormats.Bgr32, null);
        _bitmap.WritePixels(new Int32Rect(0, 0, area.Width, area.Height), _shown, area.Width * 4, 0);
        Anchor();
        if (!_faded) { _faded = true; Fade(1, FadeInMs); }
    }

    /// <summary>Something behind or around the island probably moved (a window switch, a resize): back to full rate.</summary>
    public void Nudge()
    {
        _still = 0;
        if (_running && _timer.Interval != Fast) _timer.Interval = Fast; // setting it restarts the timer: next capture in 33 ms
    }

    /// <summary>Captures now instead of at the next tick: the window just changed size, so the backdrop needs a new area.</summary>
    public void Refresh() { if (_running && _grab is null) _window.Dispatcher.InvokeAsync(Capture, DispatcherPriority.Render); }

    /// <summary>Lines the picture up with the screen again. The layer moves whenever the island resizes or the window is placed.</summary>
    public void Anchor()
    {
        if (_bitmap is null || PresentationSource.FromVisual(_layer) is null) return;
        var origin = _layer.PointToScreen(new Point(0, 0));
        var dpi = VisualTreeHelper.GetDpi(_layer);
        // The picture is at 96 dpi, so its units are screen pixels: show the part of it that is under the layer.
        _picture.Viewbox = new Rect(Math.Round(origin.X) - _shownArea.Left, Math.Round(origin.Y) - _shownArea.Top,
            _layer.ActualWidth * dpi.DpiScaleX, _layer.ActualHeight * dpi.DpiScaleY);
    }

    /// <summary>
    /// The screen area to capture in physical pixels: the whole window plus <see cref="Margin"/> all round. The window
    /// holds the island at every size it passes through, so this stays put while the island grows and shrinks.
    /// </summary>
    private PixelRect? Area()
    {
        var hwnd = new WindowInteropHelper(_window).Handle;
        if (hwnd == IntPtr.Zero || !Native.GetWindowRect(hwnd, out var rect)) return null;
        int margin = (int)Math.Ceiling(Margin * Math.Max(96, Native.GetDpiForWindow(hwnd)) / 96.0);
        var area = new PixelRect(rect.Left - margin, rect.Top - margin, rect.Right + margin, rect.Bottom + margin);
        return area.Width > 2 * margin && area.Height > 2 * margin ? area : null;
    }

    private PixelRect? Screen()
    {
        var monitor = Native.MonitorFromWindow(new WindowInteropHelper(_window).Handle, Native.MonitorDefaultToNearest);
        var info = new Native.MonitorInfo { Size = Marshal.SizeOf<Native.MonitorInfo>(), Device = "" };
        return Native.GetMonitorInfo(monitor, ref info) ? new PixelRect(info.Monitor.Left, info.Monitor.Top, info.Monitor.Right, info.Monitor.Bottom) : null;
    }

    /// <summary>Tells the shader where the island's outline sits inside the layer: its outer edge, past the 1px border.</summary>
    private void Shape()
    {
        if (_effect is null) return;
        double width = _layer.ActualWidth, height = _layer.ActualHeight;
        _effect.Geometry = new Point4D(width, height, Margin - _surface.BorderThickness.Left, _surface.CornerRadius.TopLeft);
        _effect.Inverse = new Point4D(width > 0 ? 1 / width : 0, height > 0 ? 1 / height : 0, 0, 0);
    }

    public void Dispose()
    {
        _timer.Stop(); _running = false;
        // A capture may still be running on the thread pool; free the DIB only after it finishes.
        if (_grab is { } pending) pending.ContinueWith(_ => _capture.Dispose(), TaskScheduler.Default); else _capture.Dispose();
    }
}

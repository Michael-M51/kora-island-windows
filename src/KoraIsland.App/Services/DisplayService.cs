using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Threading;
using KoraIsland.App.Platform;
using KoraIsland.Core;

namespace KoraIsland.App.Services;

internal sealed record DisplayInfo(string Id, PixelRect Bounds, PixelRect WorkArea, double Scale, bool Primary)
{
    public string Label => $"{Id.Replace(@"\\.\", "")} · {Bounds.Width} × {Bounds.Height} · {Scale:P0}" + (Primary ? " · Primary" : "");
}
internal sealed class DisplayService : IDisposable
{
    private readonly Dispatcher _dispatcher;
    private readonly Native.WinEventCallback _callback;
    private IntPtr _foregroundHook, _locationHook;
    private readonly DispatcherTimer _debounce;
    public event Action? ForegroundChanged;
    public DisplayService(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
        _debounce = new DispatcherTimer(TimeSpan.FromMilliseconds(160), DispatcherPriority.Background,
            (timer, _) => { ((DispatcherTimer)timer!).Stop(); ForegroundChanged?.Invoke(); }, dispatcher);
        _debounce.Stop();
        _callback = OnWinEvent;
        _foregroundHook = Native.SetWinEventHook(3, 3, IntPtr.Zero, _callback, 0, 0, 0);
        _locationHook = Native.SetWinEventHook(0x800B, 0x800B, IntPtr.Zero, _callback, 0, 0, 0);
    }
    public IReadOnlyList<DisplayInfo> GetDisplays()
    {
        var result = new List<DisplayInfo>();
        Native.MonitorCallback callback = (IntPtr monitor, IntPtr dc, ref Native.Rect rect, IntPtr data) =>
        {
            var info = new Native.MonitorInfo { Size = Marshal.SizeOf<Native.MonitorInfo>(), Device = "" };
            if (Native.GetMonitorInfo(monitor, ref info))
            {
                double scale = 1;
                try { if (Native.GetDpiForMonitor(monitor, 0, out var x, out _) == 0) scale = x / 96.0; }
                catch (DllNotFoundException) { }
                result.Add(new(info.Device, Convert(info.Monitor), Convert(info.Work), scale, (info.Flags & 1) != 0));
            }
            return true;
        };
        Native.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, callback, IntPtr.Zero);
        return result;
    }
    public DisplayInfo? Select(string id) => GetDisplays().OrderByDescending(x => x.Primary)
        .OrderByDescending(x => string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase)).FirstOrDefault();
    public bool IsForegroundFullscreen(DisplayInfo display)
    {
        var hwnd = Native.GetForegroundWindow();
        if (hwnd == IntPtr.Zero || Native.IsIconic(hwnd)) return false;
        Native.GetWindowThreadProcessId(hwnd, out var process);
        if (process == Environment.ProcessId) return false;
        var name = new StringBuilder(256);
        Native.GetClassName(hwnd, name, name.Capacity);
        if (name.ToString() is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") return false;
        if (Native.DwmGetWindowAttribute(hwnd, 9, out var rect, Marshal.SizeOf<Native.Rect>()) != 0
            && !Native.GetWindowRect(hwnd, out rect)) return false;
        return Placement.CoversMonitor(Convert(rect), display.Bounds);
    }
    private void OnWinEvent(IntPtr hook, uint evt, IntPtr hwnd, int obj, int child, uint thread, uint time)
    {
        if (hwnd == IntPtr.Zero || (evt == 0x800B && (obj != 0 || hwnd != Native.GetForegroundWindow()))) return;
        if (_dispatcher.HasShutdownStarted) return;
        _dispatcher.InvokeAsync(() => { _debounce.Stop(); _debounce.Start(); }, DispatcherPriority.Background);
    }
    private static PixelRect Convert(Native.Rect r) => new(r.Left, r.Top, r.Right, r.Bottom);
    public void Dispose()
    {
        _debounce.Stop();
        if (_foregroundHook != IntPtr.Zero) Native.UnhookWinEvent(_foregroundHook);
        if (_locationHook != IntPtr.Zero) Native.UnhookWinEvent(_locationHook);
        _foregroundHook = _locationHook = IntPtr.Zero;
    }
}

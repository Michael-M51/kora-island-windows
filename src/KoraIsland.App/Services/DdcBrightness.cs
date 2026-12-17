using System;
using System.Threading;
using KoraIsland.App.Platform;

namespace KoraIsland.App.Services;

internal static class DdcBrightness
{
    public static T? With<T>(IntPtr hmonitor, Func<IntPtr, T?> use)
    {
        if (!MonitorInterop.GetNumberOfPhysicalMonitorsFromHMONITOR(hmonitor, out uint count) || count == 0) return default;
        var monitors = new MonitorInterop.PhysicalMonitor[count];
        if (!MonitorInterop.GetPhysicalMonitorsFromHMONITOR(hmonitor, count, monitors)) return default;
        try { return use(monitors[0].Handle); }
        finally { MonitorInterop.DestroyPhysicalMonitors(count, monitors); }
    }
    public static (uint Current, uint Max)? Read(IntPtr hmonitor) => With<(uint Current, uint Max)?>(hmonitor, handle =>
    {
        for (int i = 0; i < 2; i++)
        {
            if (MonitorInterop.GetVCPFeatureAndVCPFeatureReply(handle, MonitorInterop.VcpLuminance, out _, out uint current, out uint maximum)) return (current, maximum);
            Thread.Sleep(40);
        }
        return null;
    });
    public static bool Write(IntPtr hmonitor, uint value) => With(hmonitor, handle => MonitorInterop.SetVCPFeature(handle, MonitorInterop.VcpLuminance, value));
}

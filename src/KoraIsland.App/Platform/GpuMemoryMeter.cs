using System;
using System.Runtime.InteropServices;

namespace KoraIsland.App.Platform;

/// <summary>Samples dedicated memory on the NVIDIA GPU without starting a process.</summary>
internal sealed class GpuMemoryMeter : IDisposable
{
    private bool _initialized, _unavailable;
    private IntPtr _device;

    public double? ReadFraction()
    {
        if (_unavailable) return null;
        try
        {
            if (!_initialized) _initialized = nvmlInit_v2() == 0;
            if (!_initialized) return null;
            if (_device == IntPtr.Zero && nvmlDeviceGetHandleByIndex_v2(0, out _device) != 0) return null;
            if (nvmlDeviceGetMemoryInfo(_device, out var memory) == 0 && memory.Total != 0)
                return (double)memory.Used / memory.Total;
            _device = IntPtr.Zero;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            _unavailable = true;
        }
        return null;
    }

    internal static bool UnderPressure(bool previous, double fraction) =>
        previous ? fraction > 0.80 : fraction >= 0.85;

    public void Dispose()
    {
        if (_initialized) { nvmlShutdown(); _initialized = false; }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Memory { public ulong Total, Free, Used; }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("nvml.dll", ExactSpelling = true)] private static extern int nvmlInit_v2();
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("nvml.dll", ExactSpelling = true)] private static extern int nvmlDeviceGetHandleByIndex_v2(uint index, out IntPtr device);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("nvml.dll", ExactSpelling = true)] private static extern int nvmlDeviceGetMemoryInfo(IntPtr device, out Memory memory);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("nvml.dll", ExactSpelling = true)] private static extern int nvmlShutdown();
}

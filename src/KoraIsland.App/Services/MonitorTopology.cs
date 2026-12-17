using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using KoraIsland.App.Platform;
using KoraIsland.Core;

namespace KoraIsland.App.Services;

internal sealed record MonitorTarget(string Id, string Name, string GdiName, PixelRect Bounds, IntPtr Handle, bool Internal);

internal static class MonitorTopology
{
    public static IReadOnlyList<MonitorTarget> Read()
    {
        var bounds = new Dictionary<string, (PixelRect Bounds, IntPtr Handle)>(StringComparer.OrdinalIgnoreCase);
        Native.MonitorCallback callback = (IntPtr handle, IntPtr dc, ref Native.Rect rect, IntPtr data) =>
        {
            var info = new Native.MonitorInfo { Size = Marshal.SizeOf<Native.MonitorInfo>(), Device = "" };
            if (Native.GetMonitorInfo(handle, ref info))
                bounds[info.Device] = (new(info.Monitor.Left, info.Monitor.Top, info.Monitor.Right, info.Monitor.Bottom), handle);
            return true;
        };
        Native.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, callback, IntPtr.Zero);

        for (int attempt = 0; attempt < 3; attempt++)
        {
            if (MonitorInterop.GetDisplayConfigBufferSizes(MonitorInterop.QdcOnlyActivePaths, out uint pathCount, out uint modeCount) != 0) return Array.Empty<MonitorTarget>();
            var paths = new MonitorInterop.PathInfo[pathCount]; var modes = new MonitorInterop.ModeInfo[modeCount];
            int status = MonitorInterop.QueryDisplayConfig(MonitorInterop.QdcOnlyActivePaths, ref pathCount, paths, ref modeCount, modes, IntPtr.Zero);
            if (status == 122) continue;
            if (status != 0) return Array.Empty<MonitorTarget>();
            var result = new List<MonitorTarget>();
            foreach (var path in paths.Take((int)pathCount))
            {
                var targetName = new MonitorInterop.TargetName { Header = new() { Size = Marshal.SizeOf<MonitorInterop.TargetName>(), Type = MonitorInterop.DeviceInfoGetTargetName, AdapterId = path.Target.AdapterId, Id = path.Target.Id } };
                var sourceName = new MonitorInterop.SourceName { Header = new() { Size = Marshal.SizeOf<MonitorInterop.SourceName>(), Type = MonitorInterop.DeviceInfoGetSourceName, AdapterId = path.Source.AdapterId, Id = path.Source.Id } };
                if (MonitorInterop.GetTargetName(ref targetName) != 0 || MonitorInterop.GetSourceName(ref sourceName) != 0 ||
                    !bounds.TryGetValue(sourceName.GdiName, out var screen) || string.IsNullOrWhiteSpace(targetName.DevicePath)) continue;
                uint tech = targetName.OutputTechnology;
                bool internalPanel = tech is 6 or 0x80000000 or 0x80000007 or 0x8000000A;
                result.Add(new(targetName.DevicePath, string.IsNullOrWhiteSpace(targetName.FriendlyName) ? sourceName.GdiName : targetName.FriendlyName,
                    sourceName.GdiName, screen.Bounds, screen.Handle, internalPanel));
            }
            return LabelDuplicates(result);
        }
        return Array.Empty<MonitorTarget>();
    }

    private static IReadOnlyList<MonitorTarget> LabelDuplicates(List<MonitorTarget> displays)
    {
        foreach (var group in displays.GroupBy(d => d.Name, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
        {
            var ordered = group.OrderBy(d => d.Bounds.Left).ToArray();
            for (int i = 0; i < ordered.Length; i++)
            {
                var item = ordered[i]; int index = displays.IndexOf(item);
                displays[index] = item with { Name = item.Name + (ordered.Length == 2 ? (i == 0 ? " (left)" : " (right)") : $" ({i + 1})") };
            }
        }
        return displays;
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Management;

namespace KoraIsland.App.Services;

internal static class WmiBrightness
{
    public static IReadOnlyList<(string Instance, byte Current, byte[] Levels)> Read()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(@"root\WMI", "SELECT InstanceName, CurrentBrightness, Level FROM WmiMonitorBrightness WHERE Active=TRUE");
            searcher.Options.Timeout = TimeSpan.FromSeconds(2);
            using var results = searcher.Get();
            return results.Cast<ManagementObject>().Select(m =>
            {
                using (m) return ((string)m["InstanceName"], (byte)m["CurrentBrightness"], (byte[])m["Level"]);
            }).ToList();
        }
        catch (ManagementException) { return Array.Empty<(string, byte, byte[])>(); }
        catch (System.Runtime.InteropServices.COMException) { return Array.Empty<(string, byte, byte[])>(); }
    }
    public static bool Write(string instance, byte level)
    {
        string safe = instance.Replace(@"\", @"\\").Replace("'", "");
        try
        {
            using var searcher = new ManagementObjectSearcher(@"root\WMI", $"SELECT * FROM WmiMonitorBrightnessMethods WHERE InstanceName='{safe}'");
            searcher.Options.Timeout = TimeSpan.FromSeconds(2);
            using var results = searcher.Get();
            foreach (ManagementObject monitor in results)
            using (monitor) { monitor.InvokeMethod("WmiSetBrightness", new object[] { 1u, level }); return true; }
        }
        catch (ManagementException) { }
        catch (System.Runtime.InteropServices.COMException) { }
        return false;
    }
}

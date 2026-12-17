using System;
using System.Runtime.InteropServices;

namespace KoraIsland.App.Platform;

// Windows exposes no documented API for changing the default audio endpoint. If this compatibility
// interface stops working, output listing and volume controls continue to work.
[ComImport, Guid("870AF99C-171D-4F9E-AF0D-E63DF40C2BC9")]
internal class PolicyConfigClient { }

[ComImport, Guid("F8679F50-850A-41CF-9C72-430F290290C8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IPolicyConfig
{
    void Reserved1(); void Reserved2(); void Reserved3(); void Reserved4();
    void Reserved5(); void Reserved6(); void Reserved7(); void Reserved8();
    [PreserveSig] int GetPropertyValue([MarshalAs(UnmanagedType.LPWStr)] string deviceId, IntPtr key, IntPtr value);
    [PreserveSig] int SetPropertyValue([MarshalAs(UnmanagedType.LPWStr)] string deviceId, IntPtr key, IntPtr value);
    [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string deviceId, int role);
    [PreserveSig] int SetEndpointVisibility([MarshalAs(UnmanagedType.LPWStr)] string deviceId, short visible);
}

internal static class PolicyConfig
{
    public static bool SetDefault(string deviceId, bool includeCalls)
    {
        IPolicyConfig? config = null;
        try
        {
            config = (IPolicyConfig)new PolicyConfigClient();
            foreach (int role in includeCalls ? new[] { 0, 1, 2 } : new[] { 0, 1 })
                if (config.SetDefaultEndpoint(deviceId, role) != 0) return false;
            return true;
        }
        catch (Exception e) when (e is COMException or InvalidCastException)
        {
            Services.AppLog.Write("Audio.PolicyConfig", e);
            return false;
        }
        finally { if (config is not null) Marshal.ReleaseComObject(config); }
    }
}

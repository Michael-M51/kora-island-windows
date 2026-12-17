using System;
using System.Runtime.InteropServices;
using KoraIsland.App.Platform;

namespace KoraIsland.App.Services;

/// <summary>
/// Microphone mute for every app. Stateless: every call asks Core Audio afresh, so there are no
/// callbacks to leak and nothing goes stale when devices come and go.
/// </summary>
internal static class SoundControlService
{
    private const int Capture = 1;
    private static Guid _context = new("B6F4C4E3-6E47-4C2C-9D38-7F5B21B1A5F0");

    /// <summary>Only offer to unmute when every default capture device is known to be muted.</summary>
    public static bool? MicMuted()
    {
        bool allMuted = true;
        bool read = WithMic(volume =>
        {
            if (volume.GetMute(out var muted) < 0) return false;
            allMuted &= muted;
            return true;
        });
        return read ? allMuted : null;
    }

    public static bool SetMicMuted(bool mute) => WithMic(volume => volume.SetMute(mute, ref _context) >= 0);

    private static bool WithMic(Func<IAudioEndpointVolume, bool> action)
    {
        IMMDeviceEnumerator? enumerator = null;
        try
        {
            enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
            bool found = false, success = true;
            // eConsole and eCommunications can be different microphones. Try both even if one fails.
            foreach (var role in new[] { 0, 2 })
            {
                int result = enumerator.GetDefaultAudioEndpoint(Capture, role, out var device);
                if (result == unchecked((int)0x80070490)) continue; // No endpoint assigned to this role.
                if (result < 0) { success = false; continue; }
                try
                {
                    var iid = typeof(IAudioEndpointVolume).GUID;
                    if (device.Activate(ref iid, 23, IntPtr.Zero, out var instance) < 0) { success = false; continue; }
                    found = true;
                    try { success &= action((IAudioEndpointVolume)instance); } finally { Release(instance); }
                }
                finally { Release(device); }
            }
            return found && success;
        }
        catch (Exception e) { AppLog.Write("Sound.Control", e); return false; }
        finally { Release(enumerator); }
    }

    private static void Release(object? obj)
    {
        if (obj is not null && Marshal.IsComObject(obj)) Marshal.ReleaseComObject(obj);
    }
}

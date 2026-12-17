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

    /// <summary>Null when there is no microphone.</summary>
    public static bool? MicMuted()
    {
        bool? muted = null;
        WithMic(volume => { if (volume.GetMute(out var m) == 0) muted = m; });
        return muted;
    }

    public static void SetMicMuted(bool mute) => WithMic(volume => volume.SetMute(mute, ref _context));

    private static void WithMic(Action<IAudioEndpointVolume> action) => Use(enumerator =>
    {
        // eConsole and eCommunications can be different microphones; mute both so calls are covered.
        foreach (var role in new[] { 0, 2 })
        {
            if (enumerator.GetDefaultAudioEndpoint(Capture, role, out var device) != 0) continue;
            try
            {
                var iid = typeof(IAudioEndpointVolume).GUID;
                if (device.Activate(ref iid, 23, IntPtr.Zero, out var instance) != 0) continue;
                try { action((IAudioEndpointVolume)instance); } finally { Release(instance); }
            }
            finally { Release(device); }
        }
    });

    private static void Use(Action<IMMDeviceEnumerator> action)
    {
        IMMDeviceEnumerator? enumerator = null;
        try { enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject(); action(enumerator); }
        catch (Exception e) { AppLog.Write("Sound.Control", e); }
        finally { Release(enumerator); }
    }

    private static void Release(object? obj)
    {
        if (obj is not null && Marshal.IsComObject(obj)) Marshal.ReleaseComObject(obj);
    }
}

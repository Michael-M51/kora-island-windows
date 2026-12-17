using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using KoraIsland.App.Platform;
using KoraIsland.Core;

namespace KoraIsland.App.Services;

/// <summary>Reads per-app sessions only while the Sound section is visible.</summary>
internal sealed class AudioMixerService(Dispatcher dispatcher) : IDisposable
{
    private static Guid Context = new("8E3F4D0B-2F35-4C52-9C2C-5B6C7C0E8A11");
    private readonly Dispatcher _dispatcher = dispatcher;
    private readonly Dictionary<string, (IAudioSessionControl2 Control, string DeviceId)> _live = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<uint, (string Path, string Name)> _names = new();
    private readonly object _pendingLock = new();
    private readonly Dictionary<string, (float? Volume, bool? Mute)> _pending = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _watchLock = new();
    private CancellationTokenSource? _watch;
    private Task? _loopTask;
    private string _defaultOutputId = "";
    private bool _disposed;
    private IReadOnlyList<AudioApp> _workerApps = Array.Empty<AudioApp>();
    public IReadOnlyList<AudioApp> Apps { get; private set; } = Array.Empty<AudioApp>();
    public event Action? Changed;

    public void Watch(bool visible, string? defaultOutputId = null)
    {
        _defaultOutputId = defaultOutputId ?? "";
        lock (_watchLock)
        {
            if (_disposed) return;
            if (!visible)
            {
                var old = _watch; _watch = null; old?.Cancel();
                return;
            }
            if (_watch is not null && _loopTask is { IsCompleted: false }) return;
            var cts = _watch = new CancellationTokenSource();
            var previous = _loopTask;
            _loopTask = Task.Run(() =>
            {
                previous?.GetAwaiter().GetResult();
                try { Loop(cts.Token); }
                finally
                {
                    lock (_watchLock)
                    {
                        if (ReferenceEquals(_watch, cts)) _watch = null;
                        cts.Dispose();
                    }
                }
            });
        }
    }

    public void SetVolume(AudioApp app, float level) => Queue(app, Math.Clamp(level, 0, 1), null);
    public void SetMute(AudioApp app, bool mute) => Queue(app, null, mute);
    private void Queue(AudioApp app, float? volume, bool? mute)
    {
        lock (_pendingLock)
        {
            _pending.TryGetValue(app.Key, out var prior);
            _pending[app.Key] = (volume ?? prior.Volume, mute ?? prior.Mute);
        }
    }

    private void Loop(CancellationToken token)
    {
        int tick = 0;
        try
        {
            while (!token.IsCancellationRequested)
            {
                if (tick++ % 8 == 0) Enumerate();
                _workerApps = AudioMixer.Group(Read(), _defaultOutputId);
                ApplyPending();
                Publish(_workerApps);
                token.WaitHandle.WaitOne(125);
            }
        }
        catch (Exception e) { AppLog.Write("Audio.Mixer", e); }
        finally { ReleaseAll(); }
    }

    private void Enumerate()
    {
        IMMDeviceEnumerator? enumerator = null;
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
            Marshal.ThrowExceptionForHR(enumerator.EnumAudioEndpoints(0, 1, out var devices));
            try
            {
                Marshal.ThrowExceptionForHR(devices.GetCount(out var count));
                for (uint i = 0; i < count; i++)
                {
                    IMMDevice? device = null; object? managerObject = null; IAudioSessionEnumerator? sessions = null;
                    try
                    {
                        Marshal.ThrowExceptionForHR(devices.Item(i, out device));
                        Marshal.ThrowExceptionForHR(device.GetId(out var deviceId));
                        var iid = typeof(IAudioSessionManager2).GUID;
                        Marshal.ThrowExceptionForHR(device.Activate(ref iid, 23, IntPtr.Zero, out managerObject));
                        var manager = (IAudioSessionManager2)managerObject;
                        Marshal.ThrowExceptionForHR(manager.GetSessionEnumerator(out sessions));
                        Marshal.ThrowExceptionForHR(sessions.GetCount(out var sessionCount));
                        for (int n = 0; n < sessionCount; n++)
                        {
                            IAudioSessionControl2? session = null;
                            try
                            {
                                Marshal.ThrowExceptionForHR(sessions.GetSession(n, out session));
                                if (session.GetState(out int state) != 0 || state == 2 || session.GetSessionInstanceIdentifier(out var id) != 0) continue;
                                found.Add(id);
                                if (_live.ContainsKey(id)) Release(session);
                                else _live[id] = (session, deviceId);
                                session = null;
                            }
                            catch (COMException) { }
                            finally { Release(session); }
                        }
                    }
                    catch (COMException) { }
                    finally { Release(sessions); Release(managerObject); Release(device); }
                }
            }
            finally { Release(devices); }
        }
        catch (Exception e) { AppLog.Write("Audio.Mixer.Enumerate", e); }
        finally { Release(enumerator); }
        foreach (string key in _live.Keys.Where(k => !found.Contains(k)).ToArray()) { Release(_live[key].Control); _live.Remove(key); }
    }

    private IReadOnlyList<AudioSessionReading> Read()
    {
        var readings = new List<AudioSessionReading>();
        foreach (var (sessionId, entry) in _live.ToArray())
        {
            var control = entry.Control;
            ISimpleAudioVolume? volume = null; IAudioMeterInformation? meter = null;
            try
            {
                if (control.GetState(out int state) != 0 || state == 2 || control.GetProcessId(out uint pid) != 0) continue;
                volume = (ISimpleAudioVolume)control;
                if (volume.GetMasterVolume(out float level) != 0 || volume.GetMute(out bool muted) != 0) continue;
                meter = (IAudioMeterInformation)control;
                float peak = meter.GetPeakValue(out var value) == 0 ? value : 0;
                bool system = control.IsSystemSoundsSession() == 0;
                var (path, name) = system ? ("", "System sounds") : Name(pid);
                readings.Add(new AudioSessionReading(sessionId, path, name, level, muted, peak, system, entry.DeviceId, state == 1));
            }
            catch (Exception e) when (e is COMException or InvalidCastException) { }
            // These interface views share the session RCW. Releasing either view here
            // also invalidates the IAudioSessionControl2 cached in _live.
        }
        return readings;
    }

    private (string Path, string Name) Name(uint pid)
    {
        if (_names.TryGetValue(pid, out var cached)) return cached;
        string path = "", name = "Application";
        IntPtr process = OpenProcess(0x1000, false, pid);
        try
        {
            if (process != IntPtr.Zero)
            {
                var buffer = new StringBuilder(32768); uint size = (uint)buffer.Capacity;
                if (QueryFullProcessImageName(process, 0, buffer, ref size)) path = buffer.ToString();
            }
        }
        finally { if (process != IntPtr.Zero) CloseHandle(process); }
        if (path.Length > 0)
        {
            try { name = FileVersionInfo.GetVersionInfo(path).FileDescription ?? ""; } catch { }
            if (string.IsNullOrWhiteSpace(name)) name = Path.GetFileNameWithoutExtension(path);
        }
        return _names[pid] = (path, name);
    }

    private void ApplyPending()
    {
        Dictionary<string, (float? Volume, bool? Mute)> pending;
        lock (_pendingLock) { pending = new(_pending, StringComparer.OrdinalIgnoreCase); _pending.Clear(); }
        foreach (var pair in pending)
        {
            var app = _workerApps.FirstOrDefault(a => string.Equals(a.Key, pair.Key, StringComparison.OrdinalIgnoreCase));
            if (app is null) continue;
            foreach (var session in app.Sessions)
            {
                if (!_live.TryGetValue(session.InstanceId, out var entry)) continue;
                var control = entry.Control;
                ISimpleAudioVolume? volume = null;
                try
                {
                    volume = (ISimpleAudioVolume)control;
                    if (pair.Value.Volume is { } level) volume.SetMasterVolume(level, ref Context);
                    if (pair.Value.Mute is { } mute) volume.SetMute(mute, ref Context);
                }
                catch (COMException) { }
                // The volume interface is borrowed from the cached session RCW.
            }
        }
    }

    private void Publish(IReadOnlyList<AudioApp> apps)
    {
        _ = _dispatcher.InvokeAsync(() => { if (!_disposed) { Apps = apps; Changed?.Invoke(); } }, DispatcherPriority.Background);
    }
    private void ReleaseAll()
    {
        foreach (var item in _live.Values) Release(item.Control);
        _live.Clear();
    }
    private static void Release(object? value) { if (value is not null && Marshal.IsComObject(value)) Marshal.ReleaseComObject(value); }
    public void Dispose()
    {
        lock (_watchLock)
        {
            if (_disposed) return;
            _disposed = true;
            var watch = _watch; _watch = null; watch?.Cancel();
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint processId);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageName(IntPtr process, uint flags, StringBuilder name, ref uint size);
    [DllImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool CloseHandle(IntPtr handle);
}

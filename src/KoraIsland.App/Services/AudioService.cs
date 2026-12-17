using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Threading;
using KoraIsland.App.Platform;
using KoraIsland.Core;

namespace KoraIsland.App.Services;

internal sealed record AudioSnapshot(bool Available, double Volume, bool Muted, string Device, string Status)
{
    public static AudioSnapshot Empty(string status) => new(false, 0, false, "No output device", status);
    public IReadOnlyList<AudioEndpoint> Outputs { get; init; } = Array.Empty<AudioEndpoint>();
    public IReadOnlyList<AudioEndpoint> Inputs { get; init; } = Array.Empty<AudioEndpoint>();
    public string? OutputId { get; init; }
    public string? CallOutputId { get; init; }
    public string? InputId { get; init; }
    public double InputVolume { get; init; }
    public AudioSnapshot WithOutputLevel(float level, bool muted) => this with { Volume = level * 100, Muted = muted };
}

internal sealed class AudioService : IDisposable
{
    private readonly Dispatcher _dispatcher;
    private readonly DeviceSink _deviceSink;
    private VolumeSink? _volumeSink;
    private IMMDeviceEnumerator? _enumerator;
    private IMMDevice? _device;
    private IAudioEndpointVolume? _volume;
    private IAudioMeterInformation? _meter;
    private Guid _context = new("6D78A1AA-1352-4379-9300-7B2F5540AAB8");
    private bool _enabled, _disposed;
    private int _pending;
    private int _generation;
    private string _deviceName = "Windows audio output";
    public AudioSnapshot Current { get; private set; } = AudioSnapshot.Empty("Starting audio service");
    public event Action<AudioSnapshot, bool>? Changed;
    public event Action<string>? Failed;
    public AudioService(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
        _deviceSink = new DeviceSink(QueueRefresh);
    }
    public void SetEnabled(bool enabled)
    {
        if (_disposed || (_enabled == enabled && (!enabled || _enumerator is not null))) return;
        _enabled = enabled;
        if (!enabled) { Stop(); Publish(AudioSnapshot.Empty("Audio module disabled"), false); return; }
        try
        {
            _enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
            Marshal.ThrowExceptionForHR(_enumerator.RegisterEndpointNotificationCallback(_deviceSink));
            Rebind();
        }
        catch (Exception e) { AppLog.Write("Audio.Initialize", e); Stop(); Publish(AudioSnapshot.Empty("Windows audio is unavailable"), false); }
    }
    public void Refresh() { if (_enabled && !_disposed) Rebind(); }
    private void QueueRefresh()
    {
        if (_disposed || !_enabled || Interlocked.Exchange(ref _pending, 1) != 0) return;
        _dispatcher.InvokeAsync(() =>
        {
            Interlocked.Exchange(ref _pending, 0);
            if (_enabled && !_disposed) Rebind();
        }, DispatcherPriority.Background);
    }
    private void Rebind()
    {
        Unbind();
        if (_enumerator is null) return;
        try
        {
            // eRender / eConsole: follows the normal Windows default output and volume keys.
            Marshal.ThrowExceptionForHR(_enumerator.GetDefaultAudioEndpoint(0, 0, out var device));
            _device = device;
            var iid = typeof(IAudioEndpointVolume).GUID;
            Marshal.ThrowExceptionForHR(device.Activate(ref iid, 23, IntPtr.Zero, out var instance));
            _volume = (IAudioEndpointVolume)instance;
            _deviceName = ReadName(device);
            var meterIid = typeof(IAudioMeterInformation).GUID;
            if (device.Activate(ref meterIid, 23, IntPtr.Zero, out var meter) == 0) _meter = (IAudioMeterInformation)meter;
            var generation = _generation;
            _volumeSink = new VolumeSink((level, mute) => _dispatcher.InvokeAsync(() =>
            {
                if (!_disposed && _enabled && _volume is not null && generation == _generation)
                    Publish(Current.WithOutputLevel(level, mute), true);
            }, DispatcherPriority.Background));
            Marshal.ThrowExceptionForHR(_volume.RegisterControlChangeNotify(_volumeSink));
            Marshal.ThrowExceptionForHR(_volume.GetMasterVolumeLevelScalar(out var level));
            Marshal.ThrowExceptionForHR(_volume.GetMute(out var mute));
            Publish(ReadDevices(level, mute), false);
        }
        catch (Exception e) { AppLog.Write("Audio.Bind", e); Unbind(); Publish(AudioSnapshot.Empty("No usable default output device"), false); }
    }
    /// <summary>Current output peak, 0–1, read from the Windows endpoint meter. Zero when unavailable.</summary>
    public double Peak
    {
        get
        {
            try { return _meter is not null && _meter.GetPeakValue(out var peak) == 0 && !Current.Muted ? peak : 0; }
            catch (COMException) { return 0; }
        }
    }
    /// <summary>Steps from the live endpoint level, so rapid wheel notches accumulate instead of racing callbacks.</summary>
    public void Nudge(double deltaPercent)
    {
        if (_volume is null) return;
        try
        {
            Marshal.ThrowExceptionForHR(_volume.GetMasterVolumeLevelScalar(out var level));
            // Like the Windows volume keys, turning the volume up also unmutes.
            if (deltaPercent > 0) Marshal.ThrowExceptionForHR(_volume.SetMute(false, ref _context));
            float value = (float)Math.Clamp(Math.Round(level * 100 + deltaPercent) / 100, 0, 1);
            Marshal.ThrowExceptionForHR(_volume.SetMasterVolumeLevelScalar(value, ref _context));
        }
        catch (Exception e) { AppLog.Write("Audio.Nudge", e); Failed?.Invoke("Volume could not be changed. Check the selected output device."); QueueRefresh(); }
    }
    public bool SetDefault(string deviceId, bool includeCalls)
    {
        if (!_enabled || _disposed) return false;
        bool ok = PolicyConfig.SetDefault(deviceId, includeCalls);
        if (!ok) Failed?.Invoke("Windows didn't switch the device. It may have been unplugged.");
        return ok;
    }
    public bool SetDefaultInput(string deviceId)
    {
        if (!_enabled || _disposed) return false;
        bool ok = PolicyConfig.SetDefault(deviceId, includeCalls: true);
        if (!ok) Failed?.Invoke("Windows didn't switch the microphone. It may have been unplugged.");
        return ok;
    }
    public void SetVolume(double percent) => MutateOutput("SetVolume", volume =>
    {
        if (percent > 0) Marshal.ThrowExceptionForHR(volume.SetMute(false, ref _context));
        Marshal.ThrowExceptionForHR(volume.SetMasterVolumeLevelScalar((float)Math.Clamp(percent / 100, 0, 1), ref _context));
    });
    public void ToggleMute() => MutateOutput("ToggleMute", volume =>
    {
        Marshal.ThrowExceptionForHR(volume.GetMute(out var muted));
        Marshal.ThrowExceptionForHR(volume.SetMute(!muted, ref _context));
    });
    public void SetInputVolume(double percent)
    {
        WithDefaultVolume(1, 0, volume => Marshal.ThrowExceptionForHR(
            volume.SetMasterVolumeLevelScalar((float)Math.Clamp(percent / 100, 0, 1), ref _context)), "SetInputVolume");
        QueueRefresh();
    }

    private void MutateOutput(string operation, Action<IAudioEndpointVolume> action)
    {
        if (_volume is null) return;
        try { action(_volume); }
        catch (Exception e) { AppLog.Write("Audio." + operation, e); Failed?.Invoke("The audio level could not be changed."); QueueRefresh(); }
    }

    private AudioSnapshot ReadDevices(float outputLevel, bool outputMuted)
    {
        var outputs = ListEndpoints(0);
        var inputs = ListEndpoints(1);
        string? outputId = DefaultId(0, 0), callsId = DefaultId(0, 2), inputId = DefaultId(1, 0);
        double inputLevel = ReadVolume(1, 0) * 100;
        return new(true, outputLevel * 100, outputMuted, _deviceName, "Connected to Windows Core Audio")
        {
            Outputs = outputs, Inputs = inputs, OutputId = outputId, CallOutputId = callsId, InputId = inputId, InputVolume = inputLevel
        };
    }
    private IReadOnlyList<AudioEndpoint> ListEndpoints(int flow)
    {
        IMMDeviceCollection? devices = null;
        var result = new List<AudioEndpoint>();
        try
        {
            if (_enumerator is null || _enumerator.EnumAudioEndpoints(flow, 1, out devices) != 0 || devices is null) return result;
            Marshal.ThrowExceptionForHR(devices.GetCount(out var count));
            for (uint i = 0; i < count; i++)
            {
                IMMDevice? device = null;
                try
                {
                    Marshal.ThrowExceptionForHR(devices.Item(i, out device));
                    Marshal.ThrowExceptionForHR(device.GetId(out var id));
                    result.Add(new AudioEndpoint(id, ReadName(device)));
                }
                finally { Release(device); }
            }
        }
        catch (Exception e) { AppLog.Write("Audio.Endpoints", e); }
        finally { Release(devices); }
        return result;
    }
    private string? DefaultId(int flow, int role)
    {
        IMMDevice? device = null;
        try
        {
            if (_enumerator is null || _enumerator.GetDefaultAudioEndpoint(flow, role, out device) != 0 || device is null) return null;
            return device.GetId(out var id) == 0 ? id : null;
        }
        catch (COMException) { return null; }
        finally { Release(device); }
    }
    private double ReadVolume(int flow, int role)
    {
        double result = 0;
        WithDefaultVolume(flow, role, volume => { if (volume.GetMasterVolumeLevelScalar(out var value) == 0) result = value; }, "ReadInput");
        return result;
    }
    private void WithDefaultVolume(int flow, int role, Action<IAudioEndpointVolume> action, string operation)
    {
        IMMDevice? device = null; object? instance = null;
        try
        {
            if (_enumerator is null || _enumerator.GetDefaultAudioEndpoint(flow, role, out device) != 0 || device is null) return;
            var iid = typeof(IAudioEndpointVolume).GUID;
            Marshal.ThrowExceptionForHR(device.Activate(ref iid, 23, IntPtr.Zero, out instance));
            action((IAudioEndpointVolume)instance);
        }
        catch (Exception e)
        {
            AppLog.Write("Audio." + operation, e);
            if (operation != "ReadInput") Failed?.Invoke("The microphone level could not be changed.");
        }
        finally { Release(instance); Release(device); }
    }
    private void Publish(AudioSnapshot snapshot, bool alert)
    {
        bool changed = Current.Available && snapshot.Available &&
            (Math.Abs(Current.Volume - snapshot.Volume) >= 0.05 || Current.Muted != snapshot.Muted);
        Current = snapshot;
        Changed?.Invoke(snapshot, alert && changed);
    }
    private static string ReadName(IMMDevice device)
    {
        IPropertyStore? store = null;
        try
        {
            Marshal.ThrowExceptionForHR(device.OpenPropertyStore(0, out store));
            var key = new PropertyKey { Format = new("A45C254E-DF1C-4EFD-8020-67D146A850E0"), Id = 14 };
            Marshal.ThrowExceptionForHR(store.GetValue(ref key, out var value));
            try { return value.Type == 31 ? Marshal.PtrToStringUni(value.Pointer) ?? "Windows audio output" : "Windows audio output"; }
            finally { value.Clear(); }
        }
        catch (Exception e) { AppLog.Write("Audio.DeviceName", e); return "Windows audio output"; }
        finally { Release(store); }
    }
    private void Unbind()
    {
        _generation++;
        if (_volume is not null && _volumeSink is not null)
        {
            try { _volume.UnregisterControlChangeNotify(_volumeSink); }
            catch (Exception e) { AppLog.Write("Audio.Unsubscribe", e); }
        }
        Release(_volume); _volume = null; _volumeSink = null;
        Release(_meter); _meter = null;
        Release(_device); _device = null;
    }
    private void Stop()
    {
        Unbind();
        if (_enumerator is not null)
        {
            try { _enumerator.UnregisterEndpointNotificationCallback(_deviceSink); }
            catch (Exception e) { AppLog.Write("Audio.Stop", e); }
            Release(_enumerator); _enumerator = null;
        }
    }
    private static void Release(object? obj)
    {
        if (obj is not null && Marshal.IsComObject(obj)) Marshal.ReleaseComObject(obj);
    }
    public void Dispose() { if (_disposed) return; _disposed = true; _enabled = false; Stop(); }

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    private sealed class VolumeSink(Action<float, bool> onChange) : IAudioEndpointVolumeCallback
    {
        public int OnNotify(IntPtr data)
        {
            try
            {
                if (data != IntPtr.Zero)
                {
                    var value = Marshal.PtrToStructure<AudioNotificationHeader>(data);
                    onChange(value.MasterVolume, value.Muted);
                }
            }
            catch { /* Never block a COM callback with logging or propagate an exception. */ }
            return 0;
        }
    }
    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    private sealed class DeviceSink(Action onChange) : IMMNotificationClient
    {
        private int Notify() { try { onChange(); } catch { /* Never throw across a COM callback. */ } return 0; }
        public int OnDeviceStateChanged(string id, uint state) => Notify();
        public int OnDeviceAdded(string id) => Notify();
        public int OnDeviceRemoved(string id) => Notify();
        public int OnDefaultDeviceChanged(int flow, int role, string? id) => Notify();
        public int OnPropertyValueChanged(string id, PropertyKey key) => Notify();
    }
}

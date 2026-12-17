using System;
using System.Runtime.InteropServices;
using System.Threading;
using KoraIsland.App.Platform;
using KoraIsland.Core;

namespace KoraIsland.App.Services;

/// <summary>
/// Listens to whatever the PC is playing (a WASAPI loopback of the default output, never the microphone) and keeps
/// <see cref="Bands"/> up to date for the equalizer. Runs on its own thread, only while the equalizer shows.
/// </summary>
internal sealed class OutputSpectrumService : IDisposable
{
    private const int SharedMode = 0, Loopback = 0x0002_0000, ClsctxAll = 23, BufferSilent = 0x2;
    private const long BufferDuration = 2_000_000; // 200 ms, in 100 ns units
    private static readonly TimeSpan Frame = TimeSpan.FromMilliseconds(33), DeviceCheck = TimeSpan.FromSeconds(2), Retry = TimeSpan.FromSeconds(2);
    private static readonly Guid FloatFormat = new("00000003-0000-0010-8000-00AA00389B71"), PcmFormat = new("00000001-0000-0010-8000-00AA00389B71");
    private readonly object _gate = new();
    private Thread? _thread;
    private CancellationTokenSource? _stop;
    private double[] _bands = new double[SpectrumAnalyzer.DefaultBands];
    private string _lastError = "";

    /// <summary>The latest bars, 0–1, low to high. A fresh array each frame; safe to read from any thread.</summary>
    public double[] Bands => Volatile.Read(ref _bands);

    public void SetRunning(bool run)
    {
        lock (_gate)
        {
            if (run == (_thread is not null)) return;
            if (run)
            {
                var stop = _stop = new CancellationTokenSource();
                // A new thread is MTA, as Core Audio objects used off the UI thread want.
                _thread = new Thread(() => Run(stop.Token)) { IsBackground = true, Name = "Kora equalizer", Priority = ThreadPriority.BelowNormal };
                _thread.Start();
            }
            else
            {
                _stop?.Cancel(); _stop = null; _thread = null;
                Volatile.Write(ref _bands, new double[SpectrumAnalyzer.DefaultBands]);
            }
        }
    }

    private void Run(CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            try { Capture(stop); }
            catch (Exception e) when (e is COMException or InvalidCastException or NotSupportedException or ArgumentException)
            {
                // A device that is unplugged or busy fails the same way every retry; log it once.
                if (e.Message != _lastError) { _lastError = e.Message; AppLog.Write("Equalizer.Capture", e); }
            }
            Volatile.Write(ref _bands, new double[SpectrumAnalyzer.DefaultBands]);
            stop.WaitHandle.WaitOne(Retry);
        }
    }

    /// <summary>Captures from the current default output until it changes, fails, or the equalizer is hidden.</summary>
    private void Capture(CancellationToken stop)
    {
        IMMDeviceEnumerator? enumerator = null; IMMDevice? device = null; object? client = null, service = null;
        IntPtr format = IntPtr.Zero;
        try
        {
            enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
            Marshal.ThrowExceptionForHR(enumerator.GetDefaultAudioEndpoint(0, 0, out device));
            Marshal.ThrowExceptionForHR(device.GetId(out var deviceId));
            var clientIid = typeof(IAudioClient).GUID;
            Marshal.ThrowExceptionForHR(device.Activate(ref clientIid, ClsctxAll, IntPtr.Zero, out client));
            var audio = (IAudioClient)client;
            Marshal.ThrowExceptionForHR(audio.GetMixFormat(out format));
            var mix = MixFormat.Read(format);
            Marshal.ThrowExceptionForHR(audio.Initialize(SharedMode, Loopback, BufferDuration, 0, format, IntPtr.Zero));
            var captureIid = typeof(IAudioCaptureClient).GUID;
            Marshal.ThrowExceptionForHR(audio.GetService(ref captureIid, out service));
            var capture = (IAudioCaptureClient)service;
            Marshal.ThrowExceptionForHR(audio.Start());
            _lastError = "";
            try { Pump(stop, enumerator, deviceId, capture, mix); }
            finally { audio.Stop(); }
        }
        finally
        {
            if (format != IntPtr.Zero) Marshal.FreeCoTaskMem(format);
            Release(service); Release(client); Release(device); Release(enumerator);
        }
    }

    private void Pump(CancellationToken stop, IMMDeviceEnumerator enumerator, string deviceId, IAudioCaptureClient capture, MixFormat mix)
    {
        var analyzer = new SpectrumAnalyzer(mix.SampleRate);
        var ring = new float[SpectrumAnalyzer.WindowSize];
        var window = new float[SpectrumAnalyzer.WindowSize];
        int head = 0;
        var checkedDevice = DateTime.UtcNow;
        while (!stop.WaitHandle.WaitOne(Frame))
        {
            bool heard = false;
            Marshal.ThrowExceptionForHR(capture.GetNextPacketSize(out var packet));
            while (packet > 0)
            {
                Marshal.ThrowExceptionForHR(capture.GetBuffer(out var data, out var frames, out var flags, out _, out _));
                try
                {
                    for (int i = 0; i < frames; i++)
                    {
                        ring[head] = (flags & BufferSilent) != 0 ? 0 : mix.Mono(data, i);
                        head = (head + 1) % ring.Length;
                    }
                }
                finally { capture.ReleaseBuffer(frames); }
                heard |= frames > 0;
                Marshal.ThrowExceptionForHR(capture.GetNextPacketSize(out packet));
            }
            // Windows sends nothing at all while nothing plays; then the bars just fall.
            if (heard)
            {
                Array.Copy(ring, head, window, 0, ring.Length - head);
                Array.Copy(ring, 0, window, ring.Length - head, head);
                analyzer.Update(window);
            }
            else analyzer.Decay();
            Volatile.Write(ref _bands, (double[])analyzer.Bands.Clone());
            if (DateTime.UtcNow - checkedDevice > DeviceCheck)
            {
                checkedDevice = DateTime.UtcNow;
                if (DefaultId(enumerator) != deviceId) return; // follow the new default output
            }
        }
    }

    private static string? DefaultId(IMMDeviceEnumerator enumerator)
    {
        IMMDevice? device = null;
        try { return enumerator.GetDefaultAudioEndpoint(0, 0, out device) == 0 && device.GetId(out var id) == 0 ? id : null; }
        finally { Release(device); }
    }

    private static void Release(object? obj)
    {
        if (obj is not null && Marshal.IsComObject(obj)) Marshal.ReleaseComObject(obj);
    }

    public void Dispose() => SetRunning(false);

    /// <summary>The shared-mode mix format: almost always 32-bit float; 16-bit PCM is handled too.</summary>
    private sealed record MixFormat(int Channels, int SampleRate, int BlockAlign, bool Float)
    {
        public static MixFormat Read(IntPtr format)
        {
            int tag = (ushort)Marshal.ReadInt16(format, 0), channels = (ushort)Marshal.ReadInt16(format, 2);
            int rate = Marshal.ReadInt32(format, 4), blockAlign = (ushort)Marshal.ReadInt16(format, 12), bits = (ushort)Marshal.ReadInt16(format, 14);
            var sub = tag == 0xFFFE ? Marshal.PtrToStructure<Guid>(format + 24) : Guid.Empty;
            bool isFloat = tag == 3 || sub == FloatFormat, isPcm = tag == 1 || sub == PcmFormat;
            if (channels < 1 || rate < 8000) throw new NotSupportedException($"Unusable output format: {channels} channels at {rate} Hz.");
            if (isFloat && bits == 32) return new(channels, rate, blockAlign, true);
            if (isPcm && bits == 16) return new(channels, rate, blockAlign, false);
            throw new NotSupportedException($"Output format {tag:X}/{bits}-bit isn't supported by the equalizer.");
        }

        /// <summary>Frame <paramref name="frame"/> as one sample, the average of its channels.</summary>
        public float Mono(IntPtr data, int frame)
        {
            IntPtr at = data + frame * BlockAlign;
            float sum = 0;
            for (int c = 0; c < Channels; c++)
                sum += Float ? BitConverter.Int32BitsToSingle(Marshal.ReadInt32(at, c * 4)) : Marshal.ReadInt16(at, c * 2) / 32768f;
            return sum / Channels;
        }
    }
}

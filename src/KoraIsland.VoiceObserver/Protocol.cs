using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;

namespace KoraIsland.VoiceObserver;

internal sealed record Request
{
    public string? T { get; init; }
    public uint Seq { get; init; }
    public int V { get; init; }
    public ulong Obs { get; init; }
    public long Hwnd { get; init; }
    public int Pid { get; init; }
    public ulong Pstart { get; init; }
    public string? Text { get; init; }
}

internal sealed class SampleReadBudget
{
    private readonly Queue<long> _reads = new();
    internal bool CanRead(int count, long now)
    {
        while (_reads.TryPeek(out long oldest) && now - oldest >= 1000) _reads.Dequeue();
        return count >= 0 && count <= 4 - _reads.Count;
    }
    internal void Record(long now)
    {
        if (!CanRead(1, now)) throw new InvalidOperationException("sample_read_limit");
        _reads.Enqueue(now);
    }
}

internal sealed class Protocol(Stream input, Stream output)
{
    internal const int FrameMaxBytes = 65536;
    internal const int MaxDeliveryUtf16 = 2048;
    internal const int ContextCharacters = 32;
    internal const int ContextReadCap = 96;
    internal const int ContextMaxUtf16 = 64;
    internal const int EditSlackUtf16 = 64;
    internal const int InsertProofMs = 1000;
    internal const int PollMs = 50;
    internal const int SampleMs = 250;
    internal const int FallbackMs = 2000;
    internal const int ObservationMs = 35000;
    internal const int ShutdownMs = 500;
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };
    private readonly object _writeLock = new();
    private uint _sequence;
    private int _errors;

    internal Request? Read()
    {
        var header = new byte[4];
        int first = input.ReadByte();
        if (first < 0) return null;
        header[0] = (byte)first;
        input.ReadExactly(header.AsSpan(1));
        uint length = BinaryPrimitives.ReadUInt32LittleEndian(header);
        if (length is 0 or > FrameMaxBytes) throw new InvalidDataException();
        var body = new byte[length];
        input.ReadExactly(body);
        return JsonSerializer.Deserialize<Request>(body, Options) ?? throw new JsonException();
    }

    internal void Fault()
    {
        Send("error", code: "protocol");
        if (Interlocked.Increment(ref _errors) >= 3) Environment.Exit(2);
    }

    internal void Send(string t, ulong? obs = null, bool? ok = null, string? reason = null,
        string? edited = null, ulong? stableMs = null, uint? reads = null, int? v = null, string? code = null)
    {
        lock (_writeLock)
        {
            if (_sequence == uint.MaxValue) Environment.Exit(2);
            var body = JsonSerializer.SerializeToUtf8Bytes(new
            {
                t, seq = ++_sequence, obs, ok, reason, edited, stableMs, reads, v, code,
            }, Options);
            if (body.Length > FrameMaxBytes) Environment.Exit(2);
            Span<byte> header = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(header, (uint)body.Length);
            try { output.Write(header); output.Write(body); output.Flush(); }
            catch (IOException) { Environment.Exit(0); }
        }
    }

    internal static bool ValidUtf16(string text)
    {
        for (int i = 0; i < text.Length; i++)
            if (char.IsSurrogate(text[i]) && (!char.IsHighSurrogate(text[i]) || ++i >= text.Length || !char.IsLowSurrogate(text[i]))) return false;
        return true;
    }
}

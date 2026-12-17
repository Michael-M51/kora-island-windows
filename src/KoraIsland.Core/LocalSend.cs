using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;

namespace KoraIsland.Core;

public sealed record LocalSendInfo(string Alias, string Version, string? DeviceModel, string? DeviceType, string Fingerprint,
    int? Port, string? Protocol, bool? Download, bool? Announce);
public sealed record LocalSendFile(string Id, string FileName, long Size, string FileType, string? Sha256, string? Preview);
public sealed record LocalSendPrepareUpload(LocalSendInfo Info, Dictionary<string, LocalSendFile> Files);
public sealed record LocalSendPrepareUploadResponse(string SessionId, Dictionary<string, string> Files);

public static class LocalSendJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };
}

public static class LocalSendRules
{
    public const string ProtocolVersion = "2.1";
    public const int MaxTextLength = ClipboardHistory.MaxLength;
    public static string? Problem(LocalSendPrepareUpload? request)
    {
        if (request?.Info is not { } info || request.Files is not { } files) return "missing";
        if (string.IsNullOrWhiteSpace(info.Alias) || info.Alias.Length > 64 || string.IsNullOrEmpty(info.Fingerprint) || info.Fingerprint.Length > 128) return "info";
        if (info.DeviceType is { } type && type is not ("mobile" or "desktop" or "web" or "headless" or "server")) return "device-type";
        if (info.Protocol is { } protocol && protocol is not ("http" or "https")) return "protocol";
        if (files.Count is 0 or > DropAdmission.MaxFiles) return "count";
        foreach (var (key, file) in files)
        {
            if (file is null || key != file.Id || key.Length is 0 or > 64) return "id";
            if (file.Size < 0 || string.IsNullOrWhiteSpace(file.FileName) || file.FileName.Length > 1024 || string.IsNullOrWhiteSpace(file.FileType) || file.FileType.Length > 128) return "file";
            if (file.Preview is { Length: > MaxTextLength }) return "preview";
            if (file.Sha256 is { } hash && !IsSha256(hash)) return "hash";
        }
        return null;
    }
    public static string? MessageText(LocalSendPrepareUpload request) => request.Files.Count == 1 && request.Files.Values.First() is { Preview: { } text, FileType: var type } && type.StartsWith("text/plain", StringComparison.OrdinalIgnoreCase) ? text : null;
    public static bool SameFingerprint(string? a, string? b) => IsSha256(a) && IsSha256(b) && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    public static string Fingerprint(byte[] certificateDer) => Convert.ToHexString(SHA256.HashData(certificateDer));
    private static bool IsSha256(string? value) => value is { Length: 64 } && value.All(Uri.IsHexDigit);
}

public enum UploadVerdict { Ok, BadRequest, Forbidden, AlreadyReceiving }

/// <summary>One LocalSend receive session, with file tokens bound to the sender's IP address.</summary>
public sealed class LocalSendReceive(TimeProvider? clock = null)
{
    public static readonly TimeSpan IdleTimeout = TimeSpan.FromMinutes(5);
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly object _gate = new();
    private Session? _active;
    private sealed class Session(string id, string sender, string alias, Dictionary<string, LocalSendFile> files, Dictionary<string, string> tokens)
    {
        public string Id => id; public string Sender => sender; public string Alias => alias; public Dictionary<string, LocalSendFile> Files => files; public Dictionary<string, string> Tokens => tokens;
        public CancellationTokenSource Cancellation { get; } = new();
        public HashSet<string> Receiving { get; } = new(); public HashSet<string> Done { get; } = new(); public DateTimeOffset LastActivity { get; set; }
    }
    public bool Busy { get { lock (_gate) { Expire(); return _active is not null; } } }
    public LocalSendPrepareUploadResponse? TryBegin(string senderIp, LocalSendPrepareUpload request, IEnumerable<string> acceptedIds)
    {
        if (LocalSendRules.Problem(request) is not null) return null;
        lock (_gate)
        {
            Expire(); if (_active is not null) return null;
            var tokens = acceptedIds.Where(request.Files.ContainsKey).Distinct().ToDictionary(id => id, _ => DropPairing.Token(18));
            if (tokens.Count == 0) return null;
            _active = new Session(DropPairing.Token(12), senderIp, request.Info.Alias, request.Files.Where(p => tokens.ContainsKey(p.Key)).ToDictionary(p => p.Key, p => p.Value), tokens) { LastActivity = _clock.GetUtcNow() };
            return new(_active.Id, new(tokens));
        }
    }
    public (UploadVerdict Verdict, LocalSendFile? File) Authorize(string? sessionId, string? fileId, string? token, string senderIp)
    {
        if (sessionId is null || fileId is null || token is null) return (UploadVerdict.BadRequest, null);
        lock (_gate)
        {
            Expire();
            if (_active is not { } s || s.Id != sessionId || s.Sender != senderIp) return (UploadVerdict.Forbidden, null);
            if (!s.Tokens.TryGetValue(fileId, out var expected) || !FixedEquals(expected, token)) return (UploadVerdict.Forbidden, null);
            if (s.Done.Contains(fileId) || !s.Receiving.Add(fileId)) return (UploadVerdict.AlreadyReceiving, null);
            s.LastActivity = _clock.GetUtcNow(); return (UploadVerdict.Ok, s.Files[fileId]);
        }
    }
    public CancellationToken UploadToken(string sessionId, string fileId)
    {
        lock (_gate) return _active is { } s && s.Id == sessionId && s.Receiving.Contains(fileId) ? s.Cancellation.Token : new CancellationToken(true);
    }
    public bool TryCommitUpload(string sessionId, string fileId, Func<string> commit, out string? path)
    {
        lock (_gate)
        {
            path = null;
            if (_active is not { } s || s.Id != sessionId || !s.Receiving.Contains(fileId) || s.Cancellation.IsCancellationRequested) return false;
            path = commit();
            s.Receiving.Remove(fileId); s.Done.Add(fileId); s.LastActivity = _clock.GetUtcNow();
            if (s.Done.Count == s.Tokens.Count) { _active = null; s.Cancellation.Dispose(); }
            return true;
        }
    }
    public void Finish(string sessionId, string fileId, bool ok)
    {
        lock (_gate)
        {
            if (_active is not { } s || s.Id != sessionId) return;
            s.Receiving.Remove(fileId); if (ok) s.Done.Add(fileId); s.LastActivity = _clock.GetUtcNow();
            if (s.Done.Count == s.Tokens.Count) { _active = null; s.Cancellation.Dispose(); }
        }
    }
    public bool Cancel(string? sessionId, string senderIp) { lock (_gate) { if (_active is not { } s || s.Id != sessionId || s.Sender != senderIp) return false; _active = null; s.Cancellation.Cancel(); s.Cancellation.Dispose(); return true; } }
    public string? SenderAlias(string sessionId) { lock (_gate) { Expire(); return _active is { } s && s.Id == sessionId ? s.Alias : null; } }
    private static bool FixedEquals(string a, string b)
    {
        var left = Encoding.UTF8.GetBytes(a); var right = Encoding.UTF8.GetBytes(b);
        return left.Length == right.Length && CryptographicOperations.FixedTimeEquals(left, right);
    }
    private void Expire() { if (_active is { } s && s.Receiving.Count == 0 && _clock.GetUtcNow() - s.LastActivity >= IdleTimeout) { _active = null; s.Cancellation.Cancel(); s.Cancellation.Dispose(); } }
}

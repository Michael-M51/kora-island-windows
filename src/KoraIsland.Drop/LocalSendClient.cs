using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using KoraIsland.Core;

namespace KoraIsland.Drop;

public enum SendResult { Sent, Declined, Busy, Unreachable, Failed }

/// <summary>LocalSend protocol HTTP operations. HTTPS peers are accepted only when their announced certificate hash matches.</summary>
public static class LocalSendClient
{
    public static async Task<bool> RegisterAsync(IPAddress address, LocalSendInfo peer, LocalSendInfo self, CancellationToken token)
    {
        using var client = new HttpClient(Pinned(peer.Fingerprint, peer.Protocol == "http")) { Timeout = TimeSpan.FromSeconds(4) };
        try
        {
            using var response = await client.PostAsync($"{Base(address, peer)}/register", JsonContent.Create(self with { Announce = null }, options: LocalSendJson.Options), token);
            return response.IsSuccessStatusCode;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { return false; }
    }

    public static async Task<bool> ProvesFingerprintAsync(IPAddress address, int port, string fingerprint, CancellationToken token)
    {
        using var client = new HttpClient(Pinned(fingerprint, false)) { Timeout = TimeSpan.FromSeconds(4) };
        try
        {
            using var response = await client.GetAsync($"https://{Host(address)}:{port}/api/localsend/v2/info", token);
            if (!response.IsSuccessStatusCode) return false;
            var info = await response.Content.ReadFromJsonAsync<LocalSendInfo>(LocalSendJson.Options, token);
            return info is not null && LocalSendRules.SameFingerprint(info.Fingerprint, fingerprint);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException) { return false; }
    }

    public static Task<SendResult> SendTextAsync(LocalSendPeer peer, LocalSendInfo self, string text, CancellationToken token)
    {
        if (text.Length > LocalSendRules.MaxTextLength) return Task.FromResult(SendResult.Failed);
        var id = Guid.NewGuid().ToString("N");
        var files = new Dictionary<string, LocalSendFile> { [id] = new(id, id + ".txt", Encoding.UTF8.GetByteCount(text), "text/plain", null, text) };
        return SendAsync(peer, self, files, new Dictionary<string, string>(), null, token);
    }

    public static Task<SendResult> SendFilesAsync(LocalSendPeer peer, LocalSendInfo self, IReadOnlyList<string> paths,
        IProgress<long>? progress, CancellationToken token, IProgress<int>? percent = null)
    {
        if (paths.Count is 0 or > DropAdmission.MaxFiles) return Task.FromResult(SendResult.Failed);
        var files = new Dictionary<string, LocalSendFile>();
        var sources = new Dictionary<string, string>();
        try
        {
            foreach (var path in paths)
            {
                var info = new FileInfo(path);
                if (!info.Exists || info.Length < 0) return Task.FromResult(SendResult.Failed);
                var id = Guid.NewGuid().ToString("N");
                files[id] = new(id, info.Name, info.Length, MimeFor(info.Extension), null, null);
                sources[id] = info.FullName;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return Task.FromResult(SendResult.Failed); }
        return SendAsync(peer, self, files, sources, progress, token, percent);
    }

    private static async Task<SendResult> SendAsync(LocalSendPeer peer, LocalSendInfo self, Dictionary<string, LocalSendFile> files,
        Dictionary<string, string> sources, IProgress<long>? progress, CancellationToken token, IProgress<int>? percent = null)
    {
        if (!CanReachPeer(peer)) return SendResult.Failed;
        using var client = new HttpClient(Pinned(peer.Info.Fingerprint, peer.Info.Protocol == "http")) { Timeout = Timeout.InfiniteTimeSpan };
        var root = Base(peer.Address, peer.Info);
        HttpResponseMessage prepared;
        using (var ask = CancellationTokenSource.CreateLinkedTokenSource(token))
        {
            ask.CancelAfter(TimeSpan.FromMinutes(2));
            try { prepared = await client.PostAsync($"{root}/prepare-upload", JsonContent.Create(new LocalSendPrepareUpload(self with { Announce = null }, files), options: LocalSendJson.Options), ask.Token); }
            catch (OperationCanceledException) when (!token.IsCancellationRequested) { return SendResult.Unreachable; }
            catch (HttpRequestException) { return SendResult.Unreachable; }
        }
        using (prepared)
        {
            switch ((int)prepared.StatusCode) { case 204: return SendResult.Sent; case 403: return SendResult.Declined; case 409: return SendResult.Busy; case not 200: return SendResult.Failed; }
            var session = await prepared.Content.ReadFromJsonAsync<LocalSendPrepareUploadResponse>(LocalSendJson.Options, token);
            if (session is null || session.SessionId.Length > 128 || session.Files.Keys.Any(id => !sources.ContainsKey(id))) return SendResult.Failed;
            // Use the accepted files' existing metadata. Post to the UI only when the displayed number changes.
            double total = session.Files.Keys.Sum(id => (double)files[id].Size);
            long sent = 0;
            int lastPercent = -1;
            void OnRead(int count)
            {
                sent += count;
                progress?.Report(sent);
                if (percent is null) return;
                int value = total == 0 ? 100 : (int)Math.Min(100, sent * 100.0 / total);
                if (value == lastPercent) return;
                lastPercent = value;
                percent.Report(value);
            }
            try
            {
                foreach (var (id, fileToken) in session.Files)
                {
                    await using var stream = new FileStream(sources[id], FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.Asynchronous | FileOptions.SequentialScan);
                    using var content = new StreamContent(new ProgressStream(stream, OnRead));
                    var url = $"{root}/upload?sessionId={Uri.EscapeDataString(session.SessionId)}&fileId={Uri.EscapeDataString(id)}&token={Uri.EscapeDataString(fileToken)}";
                    using var response = await client.PostAsync(url, content, token);
                    if (!response.IsSuccessStatusCode) return SendResult.Failed;
                }
                return SendResult.Sent;
            }
            catch (OperationCanceledException)
            {
                using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                try { using var ignored = await client.PostAsync($"{root}/cancel?sessionId={Uri.EscapeDataString(session.SessionId)}", null, cleanup.Token); }
                catch (Exception error) when (error is HttpRequestException or OperationCanceledException) { }
                throw;
            }
            catch (HttpRequestException) { return SendResult.Unreachable; }
        }
    }

    private static bool CanReachPeer(LocalSendPeer peer) => peer.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork
        && peer.Info.Port is >= 1 and <= 65535 && peer.Info.Protocol is "http" or "https";
    private static string Base(IPAddress address, LocalSendInfo peer) => $"{(peer.Protocol == "http" ? "http" : "https")}://{Host(address)}:{peer.Port ?? LocalSendDiscovery.Port}/api/localsend/v2";
    private static string Host(IPAddress address) => address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 ? $"[{address}]" : address.ToString();
    private static HttpClientHandler Pinned(string fingerprint, bool allowHttp)
    {
        var handler = new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false };
        if (!allowHttp) handler.ServerCertificateCustomValidationCallback = (_, certificate, _, errors) => certificate is not null && LocalSendRules.SameFingerprint(LocalSendRules.Fingerprint(certificate.RawData), fingerprint);
        return handler;
    }
    private static string MimeFor(string extension) => extension.ToLowerInvariant() switch
    {
        ".jpg" or ".jpeg" => "image/jpeg", ".png" => "image/png", ".heic" => "image/heic", ".gif" => "image/gif", ".mp4" => "video/mp4", ".mov" => "video/quicktime", ".pdf" => "application/pdf", ".txt" => "text/plain", _ => "application/octet-stream"
    };

    private sealed class ProgressStream(Stream inner, Action<int> progress) : Stream
    {
        public override bool CanRead => inner.CanRead; public override bool CanSeek => inner.CanSeek; public override bool CanWrite => false;
        public override long Length => inner.Length; public override long Position { get => inner.Position; set => inner.Position = value; }
        public override int Read(byte[] buffer, int offset, int count) { var n = inner.Read(buffer, offset, count); progress(n); return n; }
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) { var n = await inner.ReadAsync(buffer, cancellationToken); progress(n); return n; }
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => ReadOldAsync(buffer, offset, count, cancellationToken);
        private async Task<int> ReadOldAsync(byte[] buffer, int offset, int count, CancellationToken token) { var n = await inner.ReadAsync(buffer.AsMemory(offset, count), token); progress(n); return n; }
        public override void Flush() => throw new NotSupportedException(); public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);
        public override void SetLength(long value) => throw new NotSupportedException(); public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing) { if (disposing) inner.Dispose(); base.Dispose(disposing); }
        public override ValueTask DisposeAsync() => inner.DisposeAsync();
    }
}

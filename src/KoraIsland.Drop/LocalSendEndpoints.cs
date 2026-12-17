using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using KoraIsland.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;

namespace KoraIsland.Drop;

internal static class LocalSendEndpoints
{
    private static readonly SemaphoreSlim Asking = new(1, 1);
    public static void Map(WebApplication app, DropContext drop, int port)
    {
        var api = app.MapGroup("/api/localsend/v2").RequireHost($"*:{port}");
        api.MapGet("/info", () => Results.Json(drop.Self with { Port = null, Protocol = null, Announce = null }, LocalSendJson.Options));
        api.MapPost("/register", async (HttpContext http) =>
        {
            var info = await ReadAsync<LocalSendInfo>(http, 16 * 1024);
            if (info is null || string.IsNullOrWhiteSpace(info.Alias) || info.Alias.Length > 64 || string.IsNullOrWhiteSpace(info.Fingerprint) || info.Fingerprint.Length > 128) return Results.BadRequest();
            if (http.Connection.RemoteIpAddress is { } remote) drop.Discovered?.Invoke(info, remote);
            return Results.Json(drop.Self with { Port = null, Protocol = null, Announce = null }, LocalSendJson.Options);
        });
        api.MapPost("/prepare-upload", async (HttpContext http) =>
        {
            var request = await ReadAsync<LocalSendPrepareUpload>(http, 1024 * 1024);
            if (LocalSendRules.Problem(request) is not null) return Results.BadRequest();
            var ip = http.Connection.RemoteIpAddress;
            if (ip is null) return Results.BadRequest();
            if (drop.Receive.Busy || !await Asking.WaitAsync(0)) return Results.StatusCode(409);
            try
            {
                var files = request!.Files.Values.ToList();
                if (!await drop.AcceptAsync(request.Info, files, ip, http.RequestAborted)) return Results.StatusCode(403);
                if (LocalSendRules.MessageText(request) is { } text)
                {
                    await drop.ReceivedAsync(DropItem.ForText(text, request.Info.Alias, DateTimeOffset.UtcNow));
                    return Results.NoContent();
                }
                var folder = drop.ReceiveFolder();
                var root = Path.GetPathRoot(Path.GetFullPath(folder));
                long total = 0;
                foreach (var file in files) { if (file.Size > long.MaxValue - total) return Results.StatusCode(403); total += file.Size; }
                if (root is null || DropAdmission.Check(files.Count, total, new DriveInfo(root).AvailableFreeSpace) != DropRefusal.None) return Results.StatusCode(403);
                var session = drop.Receive.TryBegin(ip.ToString(), request, request.Files.Keys);
                return session is null ? Results.StatusCode(409) : Results.Json(session, LocalSendJson.Options);
            }
            finally { Asking.Release(); }
        });
        api.MapPost("/upload", async (HttpContext http, string? sessionId, string? fileId, string? token) =>
        {
            var ip = http.Connection.RemoteIpAddress?.ToString() ?? "";
            var (verdict, file) = drop.Receive.Authorize(sessionId, fileId, token, ip);
            if (verdict != UploadVerdict.Ok) return Results.StatusCode(verdict switch { UploadVerdict.BadRequest => 400, UploadVerdict.AlreadyReceiving => 409, _ => 403 });
            var sessionToken = drop.Receive.UploadToken(sessionId!, fileId!);
            var senderAlias = drop.Receive.SenderAlias(sessionId!) ?? "LocalSend";
            using var upload = CancellationTokenSource.CreateLinkedTokenSource(http.RequestAborted, sessionToken);
            bool committed = false;
            try
            {
                http.Features.Get<IHttpMaxRequestBodySizeFeature>()!.MaxRequestBodySize = file!.Size;
                var path = await IncomingFiles.ReceiveAsync(http.Request.Body, drop.ReceiveFolder(), file.FileName, file.Size, file.Sha256, upload.Token, (partial, final) =>
                {
                    if (!drop.Receive.TryCommitUpload(sessionId!, fileId!, () => { File.Move(partial, final); return final; }, out var committedPath))
                        throw new OperationCanceledException(upload.Token);
                    committed = true;
                    return committedPath!;
                });
                await drop.ReceivedAsync(DropItem.ForFile(path, Path.GetFileName(path), file.Size, senderAlias, DateTimeOffset.UtcNow));
                return Results.Ok();
            }
            catch (IncomingFileException e) { return Results.StatusCode(e.Message == "Checksum mismatch" ? 422 : e.Message == nameof(DropRefusal.NotEnoughSpace) ? 507 : 400); }
            catch (BadHttpRequestException) { return Results.BadRequest(); }
            catch (OperationCanceledException) when (!http.RequestAborted.IsCancellationRequested) { return Results.StatusCode(409); }
            finally { if (!committed) drop.Receive.Finish(sessionId!, fileId!, false); }
        });
        api.MapPost("/cancel", (HttpContext http, string? sessionId) => drop.Receive.Cancel(sessionId, http.Connection.RemoteIpAddress?.ToString() ?? "") ? Results.Ok() : Results.StatusCode(403));
    }
    private static async Task<T?> ReadAsync<T>(HttpContext http, long limit) where T : class
    {
        http.Features.Get<IHttpMaxRequestBodySizeFeature>()!.MaxRequestBodySize = limit;
        try { return await JsonSerializer.DeserializeAsync<T>(http.Request.Body, LocalSendJson.Options, http.RequestAborted); }
        catch (Exception e) when (e is JsonException or BadHttpRequestException) { return null; }
    }
}

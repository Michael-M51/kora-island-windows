using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using KoraIsland.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;

namespace KoraIsland.Drop;

internal static class BrowserEndpoints
{
    private const string Cookie = "kora";
    private static readonly SemaphoreSlim Uploads = new(4, 4);
    private sealed record TextBody(string? Text);
    private static readonly Lazy<string> Html = new(() => ReadAsset("index.html"));
    private static readonly Lazy<string> Js = new(() => ReadAsset("app.js"));
    private static readonly Lazy<string> Css = new(() => ReadAsset("app.css"));

    public static void Map(WebApplication app, DropContext drop, int port)
    {
        var web = app.MapGroup("").RequireHost($"*:{port}");
        web.MapGet("/", () => Results.Content(Html.Value, "text/html; charset=utf-8"));
        web.MapGet("/app.js", () => Results.Content(Js.Value, "text/javascript; charset=utf-8"));
        web.MapGet("/app.css", () => Results.Content(Css.Value, "text/css; charset=utf-8"));
        web.MapGet("/p/{code}", (string code, HttpContext http) =>
        {
            var paired = drop.Pairing.Redeem(code, DropPairing.NameFor(http.Request.Headers.UserAgent));
            if (paired is null) return Results.Content(Expired, "text/html; charset=utf-8");
            drop.PersistPairing?.Invoke();
            http.Response.Cookies.Append(Cookie, paired.Value.Token, new CookieOptions { HttpOnly = true, SameSite = SameSiteMode.Lax, MaxAge = DropPairing.IdleExpiry, Path = "/", IsEssential = true });
            return See("/");
        });
        web.MapGet("/api/state", (HttpContext http) => Authorized(http, drop, true) is { } device
            ? Results.Json(new { pc = drop.PcName, device = device.Name, offers = drop.Offers.Files(device.Id).Select(o => new { id = o.Id, name = o.Name, size = o.Size }), texts = drop.Offers.Texts(device.Id).Select(t => new { id = t.Id, text = t.Text }) })
            : Denied(http, drop));
        web.MapPost("/api/text", async (HttpContext http) =>
        {
            if (Authorized(http, drop, true) is not { } device) return Denied(http, drop);
            http.Features.Get<IHttpMaxRequestBodySizeFeature>()!.MaxRequestBodySize = 512 * 1024;
            TextBody? body;
            try { body = await http.Request.ReadFromJsonAsync<TextBody>(http.RequestAborted); }
            catch (Exception e) when (e is BadHttpRequestException or System.Text.Json.JsonException) { return Results.BadRequest(); }
            if (string.IsNullOrWhiteSpace(body?.Text) || body.Text.Length > LocalSendRules.MaxTextLength) return Results.BadRequest();
            await drop.ReceivedAsync(DropItem.ForText(body.Text, device.Name, DateTimeOffset.UtcNow));
            return Results.Ok();
        });
        web.MapPost("/api/upload", async (HttpContext http, string? name, long? size) =>
        {
            if (Authorized(http, drop, true) is not { } device) return Denied(http, drop);
            if (name is null || size is not >= 0) return Results.BadRequest();
            if (!await Uploads.WaitAsync(TimeSpan.FromSeconds(30), http.RequestAborted)) return Results.StatusCode(429);
            try
            {
                var folder = drop.ReceiveFolder();
                var root = Path.GetPathRoot(Path.GetFullPath(folder));
                if (root is null || DropAdmission.Check(1, size.Value, new DriveInfo(root).AvailableFreeSpace) != DropRefusal.None) return Results.StatusCode(507);
                http.Features.Get<IHttpMaxRequestBodySizeFeature>()!.MaxRequestBodySize = size.Value;
                var path = await IncomingFiles.ReceiveAsync(http.Request.Body, folder, name, size.Value, null, http.RequestAborted);
                await drop.ReceivedAsync(DropItem.ForFile(path, Path.GetFileName(path), size.Value, device.Name, DateTimeOffset.UtcNow));
                return Results.Ok(new { name = Path.GetFileName(path) });
            }
            catch (IncomingFileException e) { return e.Message == nameof(DropRefusal.NotEnoughSpace) ? Results.StatusCode(507) : Results.BadRequest(); }
            catch (BadHttpRequestException) { return Results.BadRequest(); }
            finally { Uploads.Release(); }
        });
        web.MapGet("/api/download/{id}", (string id, HttpContext http) =>
        {
            if (Authorized(http, drop, true) is not { } device) return Denied(http, drop);
            var offer = drop.Offers.Find(device.Id, id);
            if (offer is null) return Results.NotFound();
            try
            {
                var info = new FileInfo(offer.Path);
                if (!info.Exists || info.Length != offer.Size || info.LastWriteTimeUtc != offer.LastWriteUtc) return Results.NotFound();
                return Results.File(offer.Path, "application/octet-stream", offer.Name, enableRangeProcessing: true);
            }
            catch (IOException) { return Results.NotFound(); }
        });
        web.MapPost("/api/forget", (HttpContext http) =>
        {
            if (Authorized(http, drop, true) is not { } device) return Denied(http, drop);
            drop.Pairing.Forget(device.Id); drop.Offers.RevokeDevice(device.Id); drop.PersistPairing?.Invoke(); http.Response.Cookies.Delete(Cookie); return Results.Ok();
        });
    }

    private static DropDevice? Authorized(HttpContext http, DropContext drop, bool intent) => intent && http.Request.Headers["X-Kora"] != "1" ? null : drop.Pairing.Verify(http.Request.Cookies[Cookie]);
    private static IResult Denied(HttpContext http, DropContext drop) => drop.Pairing.Verify(http.Request.Cookies[Cookie]) is null ? Results.StatusCode(401) : Results.StatusCode(403);
    private static IResult See(string location) => new SeeOther(location);
    private sealed class SeeOther(string location) : IResult
    {
        public Task ExecuteAsync(HttpContext http) { http.Response.StatusCode = 303; http.Response.Headers.Location = location; return Task.CompletedTask; }
    }
    private static string ReadAsset(string name)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("KoraIsland.Drop.Web." + name) ?? throw new InvalidOperationException("Drop page asset missing.");
        using var reader = new StreamReader(stream); return reader.ReadToEnd();
    }
    private const string Expired = "<!doctype html><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width,initial-scale=1\"><title>Kora</title><p style=\"font:16px system-ui;padding:24px\">This code has expired or was already used. In Kora, open Drop and choose Connect a phone again.</p>";
}

using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace KoraIsland.App.Services;

/// <summary>Download progress: which file, and how many of all the package's bytes are in.</summary>
internal sealed record TranslatorProgress(string Stage, long Done, long Total)
{
    public double Fraction => Total <= 0 ? 0 : Math.Clamp((double)Done / Total, 0, 1);
}

/// <summary>A file the translator downloads, pinned to one release and checked against its SHA-256 before use.</summary>
internal sealed record TranslatorFile(string Name, string Url, long Size, string Sha256);

/// <summary>
/// The translator's second download, kept out of the installer: the llama.cpp server (the CPU-only build, so the
/// translator never touches the graphics card) and the translation model. Installed under Kora's data folder; removing it frees the space.
/// </summary>
internal sealed class TranslatorPackage
{
    /// <summary>Bump with any file change so older installs download again.</summary>
    public const string Version = "3";
    public static readonly TranslatorFile Runtime = new("llama.cpp server",
        "https://github.com/ggml-org/llama.cpp/releases/download/b9982/llama-b9982-bin-win-cpu-x64.zip",
        18_247_652, "69337038e8e56feb3c04d99588fa19f9241b294bae6f6c2e665a301605726e2a");
    public static readonly TranslatorFile Model = new("translation model",
        "https://huggingface.co/IndexTeam/Index-Translate-2B-GGUF/resolve/449c9e6457b3632d328c6cbb78ae8e8e0c8059a5/Index-Translate-2B.Q4_K_M.gguf",
        1_312_164_352, "044b313d29342bd3b2c77cbb64023ca0d209bd9b3247763f9d162767ef2d746a");
    public static long DownloadSize => Runtime.Size + Model.Size;
    /// <summary>Room left over after the download, so a full disk doesn't stop Windows or Kora.</summary>
    private const long Headroom = 1L << 30;
    private static readonly TimeSpan StallTimeout = TimeSpan.FromSeconds(60);

    private static readonly HttpClient Http = CreateClient();
    public string Folder { get; }
    public string ServerPath => Path.Combine(Folder, "runtime", "llama-server.exe");
    public string ModelPath => Path.Combine(Folder, "model.gguf");
    private string MarkerPath => Path.Combine(Folder, "installed.txt");

    public TranslatorPackage(string folder) => Folder = folder;

    public bool Installed => File.Exists(ServerPath) && File.Exists(ModelPath) && File.Exists(MarkerPath)
        && SafeRead(MarkerPath) == Version;

    public async Task InstallAsync(IProgress<TranslatorProgress> progress, CancellationToken cancel)
    {
        Directory.CreateDirectory(Folder);
        long missing = DownloadSize - PartialBytes();
        if (new DriveInfo(Path.GetPathRoot(Path.GetFullPath(Folder))!).AvailableFreeSpace < missing + Headroom)
            throw new TranslatorException($"Translation needs about {Gigabytes(missing + Headroom)} GB free on this drive.");
        File.Delete(MarkerPath);
        var zip = Path.Combine(Folder, "runtime.zip");
        long before = 0;
        await DownloadAsync(Runtime, zip, before, progress, cancel).ConfigureAwait(false);
        before += Runtime.Size;
        await DownloadAsync(Model, ModelPath, before, progress, cancel).ConfigureAwait(false);
        progress.Report(new TranslatorProgress("Unpacking", DownloadSize, DownloadSize));
        await Task.Run(() => Unpack(zip), cancel).ConfigureAwait(false);
        File.Delete(zip);
        await File.WriteAllTextAsync(MarkerPath, Version, cancel).ConfigureAwait(false);
    }

    /// <summary>Makes <see cref="Installed"/> false at once, before the files go.</summary>
    public void MarkRemoved()
    {
        try { File.Delete(MarkerPath); }
        catch (IOException) { }
    }

    /// <summary>Deletes everything the download put on disk. The server must be stopped first.</summary>
    public void Remove()
    {
        if (Directory.Exists(Folder)) Directory.Delete(Folder, recursive: true);
    }

    private long PartialBytes() => new[] { (Path.Combine(Folder, "runtime.zip"), Runtime.Size), (ModelPath, Model.Size) }
        .Sum(file =>
        {
            var path = File.Exists(file.Item1) ? file.Item1 : file.Item1 + ".partial";
            long bytes = File.Exists(path) ? new FileInfo(path).Length : 0;
            return bytes <= file.Item2 ? bytes : 0;
        });

    /// <summary>Resumes a partial download, then accepts the file only if its size and SHA-256 match.</summary>
    private static async Task DownloadAsync(TranslatorFile file, string destination, long before, IProgress<TranslatorProgress> progress, CancellationToken cancel)
    {
        if (File.Exists(destination) && await MatchesAsync(file, destination, cancel).ConfigureAwait(false)) { progress.Report(new(file.Name, before + file.Size, DownloadSize)); return; }
        File.Delete(destination);
        var partial = destination + ".partial";
        var identity = partial + ".sha256";
        // A partial from an older model cannot be resumed into this package.
        if (File.Exists(partial) && SafeRead(identity) != file.Sha256) File.Delete(partial);
        await File.WriteAllTextAsync(identity, file.Sha256, cancel).ConfigureAwait(false);
        long have = File.Exists(partial) ? new FileInfo(partial).Length : 0;
        if (have > file.Size) { File.Delete(partial); have = 0; }
        if (have < file.Size)
        {
            try { have = await FetchAsync(file, partial, have, before, progress, cancel).ConfigureAwait(false); }
            catch (HttpRequestException e) { throw new TranslatorException($"Couldn't download the {file.Name}. Check your connection and try again.", e); }
            // A dropped connection mid-file surfaces as an IOException from the response stream, not the disk.
            catch (IOException e) when (e is HttpIOException || e.InnerException is System.Net.Sockets.SocketException)
            { throw new TranslatorException($"The connection dropped during the {file.Name} download. Try again; it picks up where it stopped.", e); }
            catch (OperationCanceledException e) when (!cancel.IsCancellationRequested)
            { throw new TranslatorException($"The {file.Name} download stalled. Try again; it picks up where it stopped.", e); }
        }
        progress.Report(new($"Checking the {file.Name}", before + have, DownloadSize));
        if (!await MatchesAsync(file, partial, cancel).ConfigureAwait(false))
        {
            File.Delete(partial);
            throw new TranslatorException($"The {file.Name} didn't match its checksum, so it was discarded. Try the download again.");
        }
        File.Move(partial, destination, overwrite: true);
        File.Delete(identity);
    }

    private static async Task<long> FetchAsync(TranslatorFile file, string partial, long have, long before, IProgress<TranslatorProgress> progress, CancellationToken cancel)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, file.Url);
        if (have > 0) request.Headers.Range = new RangeHeaderValue(have, null);
        using var stall = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        stall.CancelAfter(StallTimeout);
        using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, stall.Token).ConfigureAwait(false);
        // A server that ignored the range, or answered from a different place, starts the file over.
        if (have > 0 && (response.StatusCode != System.Net.HttpStatusCode.PartialContent || response.Content.Headers.ContentRange?.From != have)) have = 0;
        if (!response.IsSuccessStatusCode) throw new TranslatorException($"The {file.Name} download failed ({(int)response.StatusCode}). Try again later.");
        await using var source = await response.Content.ReadAsStreamAsync(cancel).ConfigureAwait(false);
        await using var target = new FileStream(partial, have > 0 ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true);
        var buffer = new byte[1 << 16];
        long reported = 0;
        int read;
        // A connection that goes quiet is dropped and resumed on the next try instead of hanging forever.
        stall.CancelAfter(StallTimeout);
        while ((read = await source.ReadAsync(buffer, stall.Token).ConfigureAwait(false)) > 0)
        {
            stall.CancelAfter(StallTimeout);
            await target.WriteAsync(buffer.AsMemory(0, read), cancel).ConfigureAwait(false);
            have += read;
            if (have > file.Size) throw new TranslatorException($"The {file.Name} download was larger than expected.");
            if (have - reported >= 4 << 20) { reported = have; progress.Report(new(file.Name, before + have, DownloadSize)); }
        }
        return have;
    }

    private static async Task<bool> MatchesAsync(TranslatorFile file, string path, CancellationToken cancel)
    {
        if (new FileInfo(path).Length != file.Size) return false;
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, useAsync: true);
        var hash = await SHA256.HashDataAsync(stream, cancel).ConfigureAwait(false);
        return Convert.ToHexString(hash).Equals(file.Sha256, StringComparison.OrdinalIgnoreCase);
    }

    private void Unpack(string zip)
    {
        var runtime = Path.Combine(Folder, "runtime");
        var staging = runtime + ".new";
        if (Directory.Exists(staging)) Directory.Delete(staging, true);
        ZipFile.ExtractToDirectory(zip, staging);
        // Releases have shipped both flat and inside one top-level folder.
        var server = Directory.EnumerateFiles(staging, "llama-server.exe", SearchOption.AllDirectories).FirstOrDefault()
            ?? throw new TranslatorException("The llama.cpp download had no server in it.");
        var root = Path.GetDirectoryName(server)!;
        if (Directory.Exists(runtime)) Directory.Delete(runtime, true);
        Directory.Move(root, runtime);
        if (Directory.Exists(staging)) Directory.Delete(staging, true);
    }

    private static string SafeRead(string path)
    {
        try { return File.ReadAllText(path).Trim(); }
        catch (IOException) { return ""; }
    }
    public static string Gigabytes(long bytes) => (bytes / 1e9).ToString("0.0", System.Globalization.CultureInfo.CurrentCulture);

    private static HttpClient CreateClient()
    {
        var client = new HttpClient(new SocketsHttpHandler { AutomaticDecompression = System.Net.DecompressionMethods.None, ConnectTimeout = TimeSpan.FromSeconds(20) })
        { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("KoraIsland-Translator/" + Version);
        return client;
    }
}

/// <summary>A translator failure with a message fit to show as is.</summary>
internal sealed class TranslatorException(string message, Exception? inner = null) : Exception(message, inner);

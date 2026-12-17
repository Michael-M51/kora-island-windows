using System;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using KoraIsland.Core;

namespace KoraIsland.App.Services;

/// <summary>Image helpers: Explorer's own file thumbnails for the shelf, and the album-art tint.</summary>
internal static class VisualService
{
    private sealed class Request(string path)
    {
        public string Path { get; } = path;
        public volatile ImageSource? Image;
    }
    private static readonly ConcurrentDictionary<string, Request> Thumbnails = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Lazy<BlockingCollection<Request>> Queue = new(StartWorker);
    /// <summary>Raised (off the UI thread) after a thumbnail finishes loading.</summary>
    public static event Action? ThumbnailReady;

    private static BlockingCollection<Request> StartWorker()
    {
        var requests = new BlockingCollection<Request>();
        // One STA worker: shell thumbnail extractors expect STA, and a slow video or network file never blocks the UI.
        var worker = new Thread(() =>
        {
            foreach (var request in requests.GetConsumingEnumerable())
            {
                if (!Thumbnails.TryGetValue(request.Path, out var current) || current != request) continue;
                request.Image = Load(request.Path);
                if (request.Image is not null && Thumbnails.TryGetValue(request.Path, out current) && current == request)
                    ThumbnailReady?.Invoke();
            }
        }) { IsBackground = true, Name = "Kora thumbnails" };
        worker.SetApartmentState(ApartmentState.STA);
        worker.Start();
        return requests;
    }

    /// <summary>The cached thumbnail, or null while it loads (a load is queued the first time).</summary>
    public static ImageSource? Thumbnail(string path)
    {
        if (Thumbnails.TryGetValue(path, out var existing)) return existing.Image;
        var request = new Request(path);
        if (Thumbnails.TryAdd(path, request)) Queue.Value.Add(request);
        return null;
    }

    public static void ForgetThumbnail(string path) => Thumbnails.TryRemove(path, out _);
    public static void ClearThumbnails() => Thumbnails.Clear();

    private static ImageSource? Load(string path)
    {
        IShellItemImageFactory? factory = null;
        try
        {
            var iid = typeof(IShellItemImageFactory).GUID;
            if (SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out factory) != 0) return null;
            // 0x0 = SIIGBF_RESIZETOFIT: a real thumbnail when Windows has one, the file-type icon otherwise.
            if (factory.GetImage(new NativeSize { Width = 64, Height = 64 }, 0x0, out var bitmap) != 0) return null;
            try
            {
                var source = Imaging.CreateBitmapSourceFromHBitmap(bitmap, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                source.Freeze();
                return source;
            }
            finally { DeleteObject(bitmap); }
        }
        catch (Exception) { return null; }
        finally { if (factory is not null) Marshal.ReleaseComObject(factory); }
    }

    /// <summary>A readable tint from album art, or null for gray or missing art.</summary>
    public static Rgb? Tint(ImageSource? art) => Small(art) is { } pixels ? ArtColor.Tint(pixels) : null;

    /// <summary>The cover's two main colors, for the equalizer; null for gray or missing art.</summary>
    public static (Rgb First, Rgb Second)? Palette(ImageSource? art) => Small(art) is { } pixels ? ArtColor.Palette(pixels) : null;

    /// <summary>The cover shrunk to 24 × 24 BGRA pixels, which is plenty to judge its colors.</summary>
    private static byte[]? Small(ImageSource? art)
    {
        if (art is not BitmapSource bitmap || bitmap.PixelWidth == 0) return null;
        try
        {
            var small = new FormatConvertedBitmap(new TransformedBitmap(bitmap,
                new ScaleTransform(24.0 / bitmap.PixelWidth, 24.0 / bitmap.PixelHeight)), PixelFormats.Bgra32, null, 0);
            var pixels = new byte[small.PixelWidth * small.PixelHeight * 4];
            small.CopyPixels(pixels, small.PixelWidth * 4, 0);
            return pixels;
        }
        catch (Exception e) { AppLog.Write("Art.Tint", e); return null; }
    }

    [StructLayout(LayoutKind.Sequential)] private struct NativeSize { public int Width, Height; }
    [ComImport, Guid("BCC18B79-BA16-442F-80C4-8A59C30C463B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory { [PreserveSig] int GetImage(NativeSize size, int flags, out IntPtr bitmap); }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
    private static extern int SHCreateItemFromParsingName(string path, IntPtr context, ref Guid iid, out IShellItemImageFactory item);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
}

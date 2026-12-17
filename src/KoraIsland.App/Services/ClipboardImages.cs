using System;
using System.IO;
using System.Security.Cryptography;
using System.Windows.Media.Imaging;
using KoraIsland.Core;

namespace KoraIsland.App.Services;

internal static class ClipboardImages
{
    public const int MaxPixels = 40_000_000;

    /// <summary>Converts clipboard PNG/DIB bytes to a bounded PNG and a content fingerprint.</summary>
    public static (byte[] Png, int Width, int Height, string Fingerprint)? Normalize(byte[]? png, byte[]? dib)
    {
        try
        {
            var frame = png is not null ? DecodeFrame(png) : FromDib(dib ?? throw new InvalidDataException());
            if (frame.PixelWidth <= 0 || frame.PixelHeight <= 0 || (long)frame.PixelWidth * frame.PixelHeight > MaxPixels) return null;
            var bytes = png ?? Encode(frame);
            if (bytes.LongLength > ClipStore.MaxImageBytes) return null;
            return (bytes, frame.PixelWidth, frame.PixelHeight, Convert.ToHexString(SHA256.HashData(bytes)));
        }
        catch (Exception e) when (e is NotSupportedException or FileFormatException or ArgumentException or IOException or OverflowException or IndexOutOfRangeException)
        { return null; }
    }

    public static BitmapImage Thumbnail(byte[] png)
    {
        var image = new BitmapImage();
        image.BeginInit(); image.CacheOption = BitmapCacheOption.OnLoad; image.DecodePixelWidth = 96; image.StreamSource = new MemoryStream(png);
        image.EndInit(); image.Freeze(); return image;
    }

    public static BitmapSource Decode(byte[] png)
    {
        var frame = DecodeFrame(png);
        if ((long)frame.PixelWidth * frame.PixelHeight > MaxPixels) throw new InvalidDataException("The image is too large to paste.");
        if (frame.CanFreeze) frame.Freeze();
        return frame;
    }

    private static BitmapFrame DecodeFrame(byte[] png)
    {
        if (png.Length == 0 || png.LongLength > ClipStore.MaxImageBytes) throw new InvalidDataException();
        return BitmapDecoder.Create(new MemoryStream(png), BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
    }

    /// <summary>CF_DIB omits BITMAPFILEHEADER; add it before handing the payload to WPF's BMP decoder.</summary>
    private static BitmapSource FromDib(byte[] dib)
    {
        if (dib.Length < 40) throw new InvalidDataException();
        int headerSize = BitConverter.ToInt32(dib, 0);
        if (headerSize < 40 || headerSize > dib.Length) throw new InvalidDataException();
        int colors = BitConverter.ToInt32(dib, 32), bits = BitConverter.ToInt16(dib, 14), compression = BitConverter.ToInt32(dib, 16);
        int paletteEntries = colors == 0 && bits <= 8 ? 1 << bits : colors;
        long offset = 14L + headerSize + (long)paletteEntries * 4 + (compression == 3 && headerSize == 40 ? 12 : 0);
        if (offset > 14L + dib.Length) throw new InvalidDataException();
        var file = new byte[14 + dib.Length]; file[0] = (byte)'B'; file[1] = (byte)'M';
        BitConverter.GetBytes(file.Length).CopyTo(file, 2); BitConverter.GetBytes((int)offset).CopyTo(file, 10); dib.CopyTo(file, 14);
        return new BmpBitmapDecoder(new MemoryStream(file), BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
    }

    private static byte[] Encode(BitmapSource frame)
    {
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(frame));
        using var output = new MemoryStream(); encoder.Save(output); return output.ToArray();
    }
}

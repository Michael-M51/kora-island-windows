using System.IO;
using System.Windows.Media.Imaging;
using QRCoder;

namespace KoraIsland.App.Services;

internal static class QrCodeService
{
    public static BitmapImage Render(string text, int pixelsPerModule = 8)
    {
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(text, QRCodeGenerator.ECCLevel.M);
        var png = new PngByteQRCode(data).GetGraphic(pixelsPerModule);
        var image = new BitmapImage();
        image.BeginInit(); image.CacheOption = BitmapCacheOption.OnLoad; image.StreamSource = new MemoryStream(png); image.EndInit(); image.Freeze();
        return image;
    }
}

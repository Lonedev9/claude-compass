using QRCoder;

namespace PantryGo.Web.Services;

/// <summary>
/// Renders QR codes on the server. Replaces the external api.qrserver.com image service used by
/// the Power Pages list scripts, so location URLs are never sent to a third party.
/// </summary>
public static class QrCodeService
{
    public static byte[] Png(string content, int pixelsPerModule = 20)
    {
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(content, QRCodeGenerator.ECCLevel.M);
        return new PngByteQRCode(data).GetGraphic(pixelsPerModule);
    }

    public static string Svg(string content)
    {
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(content, QRCodeGenerator.ECCLevel.M);
        return new SvgQRCode(data).GetGraphic(8);
    }
}

using QRCoder;

namespace GodrejWMS.Web.Services;

/// <summary>The QR code of a location label, used by both the on-screen label and the PDF.</summary>
public static class LocationQr
{
    private const int QuietZone = 4; // blank modules QRCoder adds on each side; the label's own margin takes that role

    private static QRCodeData Create(string code)
    {
        using var generator = new QRCodeGenerator();
        return generator.CreateQrCode(code, QRCodeGenerator.ECCLevel.Q);
    }

    /// <summary>No built-in white border: the label's own margin around it is the quiet zone, so the modules print as large as possible.</summary>
    public static string Svg(string code)
    {
        using var data = Create(code);
        return new SvgQRCode(data).GetGraphic(10, "#000000", "#ffffff", false, SvgQRCode.SizingMode.ViewBoxAttribute);
    }

    /// <summary>The dark modules, row by row, without the border.</summary>
    public static bool[,] Modules(string code)
    {
        using var data = Create(code);
        var size = data.ModuleMatrix.Count - 2 * QuietZone;
        var modules = new bool[size, size];
        for (var row = 0; row < size; row++)
        {
            for (var column = 0; column < size; column++)
            {
                modules[row, column] = data.ModuleMatrix[row + QuietZone][column + QuietZone];
            }
        }

        return modules;
    }
}

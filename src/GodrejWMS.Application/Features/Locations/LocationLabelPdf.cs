using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace GodrejWMS.Application.Features.Locations;

/// <summary>How the label sits on the PDF page.</summary>
public enum LabelPdfOrientation
{
    /// <summary>4 x 3 inch pages, upright: the label as it is.</summary>
    Landscape = 0,

    /// <summary>3 x 4 inch pages with the label turned a quarter turn clockwise: what prints upright on the warehouse's label printer when its
    /// paper is set to 4 inch wide by 3 inch high.</summary>
    TurnedClockwise = 1,

    /// <summary>3 x 4 inch pages with the label turned a quarter turn anticlockwise.</summary>
    TurnedAnticlockwise = 2,

    /// <summary>4 x 3 inch pages with the label turned half way round, for a roll that feeds with the trade mark the other way up.</summary>
    UpsideDown = 3
}

/// <summary>One label: the location code and its QR code as a square grid of dark modules (without the blank border).</summary>
public sealed record LocationLabelPdfItem(string Code, bool[,] QrModules);

/// <summary>Writes the location labels as a PDF with one page of exactly the label size per location: the QR code drawn as vectors and
/// the code in Helvetica Bold (built into every PDF reader, so the server needs no fonts). The layout matches the on-screen label and keeps
/// the top band free for the trade mark pre-printed on the stock.</summary>
public static class LocationLabelPdf
{
    private const double Inch = 72;
    public const double Width = 4 * Inch;
    public const double Height = 3 * Inch;
    private const double QrSize = 1.5 * Inch;
    private const double QrTop = 0.52 * Inch;     // free band above, for the pre-printed trade mark
    private const double CodeBaseline = 0.25 * Inch;

    // Helvetica Bold advance widths (1/1000 of the font size) for the printable ASCII characters, space to tilde.
    private static readonly int[] Widths =
    [
        278, 333, 474, 556, 556, 889, 722, 238, 333, 333, 389, 584, 278, 333, 278, 278, 556, 556, 556, 556, 556, 556, 556, 556, 556, 556,
        333, 333, 584, 584, 584, 611, 975, 722, 722, 722, 722, 667, 611, 778, 722, 278, 556, 722, 611, 833, 722, 778, 667, 778, 722, 667,
        611, 722, 667, 944, 667, 667, 611, 333, 278, 333, 584, 556, 333, 556, 611, 556, 611, 556, 333, 611, 611, 278, 278, 556, 278, 889,
        611, 611, 611, 611, 389, 556, 333, 611, 556, 778, 556, 556, 500, 389, 280, 389, 584
    ];

    /// <summary>The largest print that keeps the code on one line: smaller the longer the code is (the same rule as the screen label).</summary>
    public static double CodeSize(string code) => Math.Min(52d, 370d / Math.Max(1, code.Length));

    public static byte[] Create(IReadOnlyList<LocationLabelPdfItem> labels, LabelPdfOrientation orientation = LabelPdfOrientation.TurnedClockwise)
    {
        if (labels.Count == 0) throw new InvalidOperationException("There are no labels to put in the PDF.");

        var (pageWidth, pageHeight, matrix) = orientation switch
        {
            LabelPdfOrientation.TurnedClockwise => (Height, Width, $"0 -1 1 0 0 {N(Width)} cm"),
            LabelPdfOrientation.TurnedAnticlockwise => (Height, Width, $"0 1 -1 0 {N(Height)} 0 cm"),
            LabelPdfOrientation.UpsideDown => (Width, Height, $"-1 0 0 -1 {N(Width)} {N(Height)} cm"),
            _ => (Width, Height, string.Empty)
        };

        using var output = new MemoryStream();
        var offsets = new List<long>();
        void Text(string value) => output.Write(Encoding.ASCII.GetBytes(value));
        void Object(int number, string body)
        {
            offsets.Add(output.Position);
            Text($"{number} 0 obj\n{body}\nendobj\n");
        }

        Text("%PDF-1.5\n");
        // PrintScaling None: readers then offer "actual size" instead of shrinking or enlarging the label to the paper.
        Object(1, "<< /Type /Catalog /Pages 2 0 R /ViewerPreferences << /PrintScaling /None /PickTrayByPDFSize true >> >>");
        var kids = string.Join(" ", Enumerable.Range(0, labels.Count).Select(i => $"{4 + i * 2} 0 R"));
        Object(2, $"<< /Type /Pages /Count {labels.Count} /Kids [{kids}] >>");
        Object(3, "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Bold /Encoding /WinAnsiEncoding >>");

        for (var i = 0; i < labels.Count; i++)
        {
            var page = 4 + i * 2;
            Object(page, $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {N(pageWidth)} {N(pageHeight)}] /Resources << /Font << /F1 3 0 R >> >> /Contents {page + 1} 0 R >>");
            var data = Compress(Draw(labels[i], matrix));
            offsets.Add(output.Position);
            Text($"{page + 1} 0 obj\n<< /Length {data.Length} /Filter /FlateDecode >>\nstream\n");
            output.Write(data);
            Text("\nendstream\nendobj\n");
        }

        var xref = output.Position;
        Text($"xref\n0 {offsets.Count + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets) Text($"{offset:0000000000} 00000 n \n");
        Text($"trailer\n<< /Size {offsets.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return output.ToArray();
    }

    private static string Draw(LocationLabelPdfItem label, string matrix)
    {
        var s = new StringBuilder("q\n");
        if (matrix.Length > 0) s.Append(matrix).Append('\n');
        s.Append("0 g\n");

        var count = label.QrModules.GetLength(0);
        var module = QrSize / count;
        var left = (Width - QrSize) / 2;
        var top = Height - QrTop;
        for (var row = 0; row < count; row++)
        {
            for (var column = 0; column < count; column++)
            {
                if (!label.QrModules[row, column]) continue;
                var run = 1; // neighbouring dark modules are one rectangle, so no hairline gaps between them
                while (column + run < count && label.QrModules[row, column + run]) run++;
                s.Append(N(left + column * module)).Append(' ').Append(N(top - (row + 1) * module)).Append(' ')
                    .Append(N(run * module)).Append(' ').Append(N(module)).Append(" re\n");
                column += run - 1;
            }
        }

        s.Append("f\n");

        var code = new string(label.Code.Select(c => c is >= ' ' and <= '~' ? c : '?').ToArray());
        var size = CodeSize(code);
        var textWidth = code.Sum(c => Widths[c - ' ']) * size / 1000;
        var escaped = code.Replace("\\", "\\\\").Replace("(", "\\(").Replace(")", "\\)");
        s.Append("BT\n/F1 ").Append(N(size)).Append(" Tf\n")
            .Append(N((Width - textWidth) / 2)).Append(' ').Append(N(CodeBaseline)).Append(" Td\n(").Append(escaped).Append(") Tj\nET\nQ\n");
        return s.ToString();
    }

    private static byte[] Compress(string content)
    {
        using var buffer = new MemoryStream();
        using (var zlib = new ZLibStream(buffer, CompressionLevel.Optimal, leaveOpen: true))
        {
            zlib.Write(Encoding.ASCII.GetBytes(content));
        }

        return buffer.ToArray();
    }

    private static string N(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);
}

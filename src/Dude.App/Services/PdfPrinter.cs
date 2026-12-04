using SkiaSharp;

namespace Dude.App.Services;

/// <summary>Prints text (a script, a result as a table) to a PDF file: A4 pages, a monospaced font, a title and page numbers.</summary>
public static class PdfPrinter
{
    private const float Width = 595;
    private const float Height = 842;
    private const float Margin = 48;

    public static int Write(string file, string title, string text, float fontSize = 9)
    {
        ArgumentNullException.ThrowIfNull(text);
        using var stream = File.Create(file);
        using var document = SKDocument.CreatePdf(stream, new SKDocumentPdfMetadata { Title = title, Creator = "DUDE" });
        var typeface = SKTypeface.FromFamilyName("monospace"); // shared by Skia: not disposed here
        using var font = new SKFont(typeface, fontSize);
        using var bold = new SKFont(typeface, fontSize + 2) { Embolden = true };
        using var paint = new SKPaint { Color = SKColors.Black, IsAntialias = true };
        var lineHeight = fontSize * 1.35f;
        var perPage = (int)((Height - (2 * Margin) - (3 * lineHeight)) / lineHeight);
        var lines = Wrap(text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'), (int)((Width - (2 * Margin)) / font.MeasureText("M"))).ToList();
        var pages = Math.Max(1, (lines.Count + perPage - 1) / perPage);
        for (var page = 0; page < pages; page++)
        {
            var canvas = document.BeginPage(Width, Height);
            canvas.DrawText(title, Margin, Margin, SKTextAlign.Left, bold, paint);
            canvas.DrawText($"{page + 1} / {pages}", Width - Margin, Height - (Margin / 2), SKTextAlign.Right, font, paint);
            var y = Margin + (2 * lineHeight);
            foreach (var line in lines.Skip(page * perPage).Take(perPage))
            {
                canvas.DrawText(line, Margin, y, SKTextAlign.Left, font, paint);
                y += lineHeight;
            }

            document.EndPage();
        }

        document.Close();
        return pages;
    }

    /// <summary>Lines longer than the page is wide continue on the next line.</summary>
    internal static IEnumerable<string> Wrap(IEnumerable<string> lines, int columns)
    {
        foreach (var line in lines)
        {
            var rest = line.Replace("\t", "    ", StringComparison.Ordinal);
            do
            {
                yield return rest.Length > columns ? rest[..columns] : rest;
                rest = rest.Length > columns ? rest[columns..] : string.Empty;
            }
            while (rest.Length > 0);
        }
    }
}

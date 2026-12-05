using Dude.App.Controls;
using Dude.Tools.Modeling;
using SkiaSharp;

namespace Dude.App.Services;

/// <summary>Prints a diagram as DUDE prints scripts: to a PDF of A4 landscape pages, the diagram scaled to fit one page.</summary>
public static class DiagramPrinter
{
    private const float Width = 842;
    private const float Height = 595;
    private const float Margin = 36;

    public static void Print(IReadOnlyList<ScenePrimitive> scene, (double X, double Y, double Width, double Height) bounds, string title, string path)
    {
        // Drawn at twice the size for a sharp print.
        var png = Path.Combine(Path.GetTempPath(), $"dude-print-{Guid.NewGuid():N}.png");
        try
        {
            SceneDrawing.Png([.. scene.Select(p => Scaled(p, 2))], (bounds.X * 2, bounds.Y * 2, bounds.Width * 2, bounds.Height * 2), png);
            using var image = SKImage.FromEncodedData(png);
            using var stream = File.Create(path);
            using var document = SKDocument.CreatePdf(stream, new SKDocumentPdfMetadata { Title = title, Creator = "DUDE" });
            var canvas = document.BeginPage(Width, Height);
            using var font = new SKFont(SKTypeface.Default, 12) { Embolden = true };
            using var paint = new SKPaint { Color = SKColors.Black, IsAntialias = true };
            canvas.DrawText(title, Margin, Margin - 12, SKTextAlign.Left, font, paint);
            var scale = Math.Min((Width - (2 * Margin)) / image.Width, (Height - (2 * Margin)) / image.Height);
            canvas.DrawImage(image, SKRect.Create(Margin, Margin, image.Width * scale, image.Height * scale), new SKSamplingOptions(SKFilterMode.Linear));
            document.EndPage();
            document.Close();
        }
        finally
        {
            File.Delete(png);
        }
    }

    private static ScenePrimitive Scaled(ScenePrimitive primitive, double k) => primitive switch
    {
        SceneRect r => r with { X = r.X * k, Y = r.Y * k, Width = r.Width * k, Height = r.Height * k, Radius = r.Radius * k },
        SceneEllipse e => e with { X = e.X * k, Y = e.Y * k, Width = e.Width * k, Height = e.Height * k },
        SceneLine l => l with { Points = [.. l.Points.Select(p => new ScenePoint(p.X * k, p.Y * k))], Width = l.Width * k },
        SceneText t => t with { X = t.X * k, Y = t.Y * k, Size = t.Size * k },
        _ => Scaled((SceneImage)primitive, k), // the last kind of primitive
    };

    private static SceneImage Scaled(SceneImage i, double k) => i with { X = i.X * k, Y = i.Y * k, Width = i.Width * k, Height = i.Height * k };
}

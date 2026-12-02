using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;

namespace Dude.App.Services;

/// <summary>Renders a window or control to PNG with Avalonia's own renderer (no OS screen capture).</summary>
public static class Screenshots
{
    public static void Save(Control control, string file)
    {
        ArgumentNullException.ThrowIfNull(control);
        var scaling = TopLevel.GetTopLevel(control)?.RenderScaling ?? 1.0;
        var size = new PixelSize(Math.Max(1, (int)(control.Bounds.Width * scaling)), Math.Max(1, (int)(control.Bounds.Height * scaling)));
        using var bitmap = new RenderTargetBitmap(size, new Vector(96 * scaling, 96 * scaling));
        bitmap.Render(control);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
        bitmap.Save(file, new PngBitmapEncoderOptions());
    }
}

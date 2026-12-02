using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Dude.App.Controls;
using Dude.App.Services;
using Dude.Core.Settings;

namespace Dude.App.Tests;

/// <summary>
/// Renders the application icon from the mascot vector at every size the installers need
/// (artifacts/icons/dude-SIZE.png). scripts/make-icons.py turns them into .ico/.icns/.png for packaging.
/// </summary>
public class IconTests
{
    public static readonly int[] Sizes = [16, 24, 32, 48, 64, 128, 256, 512, 1024];

    [AvaloniaFact]
    [Feature("UIUX-0094")]
    public void App_icon_renders_at_every_size_with_a_transparent_background()
    {
        ThemeService.Apply(Application.Current!, new AppearanceSettings());
        var dir = Path.Combine(Harness.RepoRoot, "artifacts", "icons");
        foreach (var size in Sizes)
        {
            var frame = new Border
            {
                Width = size,
                Height = size,
                Background = Brushes.Transparent,
                Padding = new Thickness(size * 0.04),
                Child = new Mascot(),
            };
            var window = new Window { Width = size, Height = size, Content = frame, Background = Brushes.Transparent };
            window.Show();
            Harness.Pump();
            var file = Path.Combine(dir, $"dude-{size}.png");
            Screenshots.Save(frame, file);
            window.Close();

            using var bitmap = new Bitmap(file);
            bitmap.PixelSize.ShouldBe(new PixelSize(size, size));
            var pixels = new byte[size * size * 4];
            unsafe
            {
                fixed (byte* p = pixels)
                {
                    bitmap.CopyPixels(new PixelRect(0, 0, size, size), (nint)p, pixels.Length, size * 4);
                }
            }

            pixels[3].ShouldBe((byte)0, $"corner of the {size}px icon is transparent");
            pixels[((size / 2 * size) + (size / 2)) * 4 + 3].ShouldBe((byte)255, $"centre of the {size}px icon is opaque");
        }
    }

    /// <summary>
    /// Every line icon stays inside its 24×24 box. A stroke outside it means the importer joined SVG paths
    /// wrongly (a relative "m" that starts a path must become absolute once the paths are one string).
    /// </summary>
    [AvaloniaFact]
    public void Line_icons_stay_inside_their_box()
    {
        IconData.Paths.Count.ShouldBeGreaterThan(50);
        foreach (var (name, data) in IconData.Paths)
        {
            var bounds = Geometry.Parse(data).Bounds;
            bounds.X.ShouldBeGreaterThanOrEqualTo(0, name);
            bounds.Y.ShouldBeGreaterThanOrEqualTo(0, name);
            bounds.Right.ShouldBeLessThanOrEqualTo(24, name);
            bounds.Bottom.ShouldBeLessThanOrEqualTo(24, name);
        }
    }
}

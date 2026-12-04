using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia.Media.Imaging;
using Dude.App.ViewModels;

namespace Dude.App.Views;

/// <summary>Shows an image file at its size; a file that is not a readable image shows its error.</summary>
public sealed partial class ImageDocumentView : UserControl
{
    public ImageDocumentView() => AvaloniaXamlLoader.Load(this);

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is not ImageDocumentViewModel image)
        {
            return;
        }

        var size = this.FindControl<TextBlock>("ImageSize")!;
        try
        {
            var bitmap = new Bitmap(image.Path);
            this.FindControl<Image>("Picture")!.Source = bitmap;
            size.Text = $"{bitmap.PixelSize.Width} × {bitmap.PixelSize.Height}";
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or InvalidOperationException or NotSupportedException or UnauthorizedAccessException)
        {
            size.Text = ex.Message;
        }
    }
}

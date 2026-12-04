using System.Globalization;
using Avalonia.Data.Converters;
using Avalonia.Media.Imaging;

namespace Dude.App.Controls;

public static class Converters
{
    /// <summary>File path → bitmap; null when the file is missing or not an image.</summary>
    public static readonly IValueConverter PathToBitmap = new FuncValueConverter<string?, Bitmap?>(path =>
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return null;
        }

        try
        {
            return new Bitmap(path);
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or NotSupportedException or InvalidOperationException)
        {
            return null;
        }
    });

    /// <summary>A keymap gesture ("Ctrl+1") → the gesture a menu item shows; null for none.</summary>
    public static readonly IValueConverter Gesture = new FuncValueConverter<string?, Avalonia.Input.KeyGesture?>(text =>
        string.IsNullOrEmpty(text) ? null : Avalonia.Input.KeyGesture.Parse(Dude.Core.Commands.Keymap.Normalize(text)));

    /// <summary>True when the bound enum value equals the converter parameter.</summary>
    public static readonly IValueConverter EnumEquals = new EnumEqualsConverter();

    private sealed class EnumEqualsConverter : IValueConverter
    {
        public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => Equals(value, parameter);

        public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
            value is true ? parameter : Avalonia.Data.BindingOperations.DoNothing;
    }
}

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

    /// <summary>True when the bound enum value equals the converter parameter.</summary>
    public static readonly IValueConverter EnumEquals = new EnumEqualsConverter();

    private sealed class EnumEqualsConverter : IValueConverter
    {
        public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => Equals(value, parameter);

        public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
            value is true ? parameter : Avalonia.Data.BindingOperations.DoNothing;
    }
}

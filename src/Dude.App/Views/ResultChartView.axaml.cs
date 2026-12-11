using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia.Media.Imaging;
using Dude.App.Controls;
using Dude.App.ViewModels;

namespace Dude.App.Views;

/// <summary>A result as a chart, with its settings above it; pictures of the chart are drawn here.</summary>
public sealed partial class ResultChartView : UserControl
{
    private ResultChartViewModel? _chart;

    public ResultChartView()
    {
        AvaloniaXamlLoader.Load(this);
        DataContextChanged += (_, _) =>
        {
            _chart?.ImageRequested -= OnImageRequested;
            _chart = DataContext as ResultChartViewModel;
            _chart?.ImageRequested += OnImageRequested;
        };
    }

    /// <summary>The chart as a PNG picture of its size on screen (at least 400 × 300).</summary>
    internal byte[] Png()
    {
        var chart = this.FindControl<ResultChart>("Chart")!;
        var size = new Size(Math.Max(400, chart.Bounds.Width), Math.Max(300, chart.Bounds.Height));
        var copy = new ResultChart { Data = chart.Data, Kind = chart.Kind, XAxisLabel = chart.XAxisLabel, YAxisLabel = chart.YAxisLabel, Legend = chart.Legend };
        copy.Measure(size);
        copy.Arrange(new Rect(size));
        using var bitmap = new RenderTargetBitmap(new PixelSize((int)size.Width, (int)size.Height));
        bitmap.Render(copy);
        using var stream = new MemoryStream();
        bitmap.Save(stream, new PngBitmapEncoderOptions());
        return stream.ToArray();
    }

    private async void OnImageRequested(object? sender, (ChartImageAction Action, string? Path) request)
    {
        var png = Png();
        if (request.Action == ChartImageAction.Copy)
        {
            await _chart!.CopiedAsync(png).ConfigureAwait(true);
        }
        else
        {
            await File.WriteAllBytesAsync(request.Path!, png).ConfigureAwait(true);
        }
    }
}

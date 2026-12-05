using System.Globalization;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input.Platform;
using Avalonia.Markup.Xaml;
using Dude.App.ViewModels;

namespace Dude.App.Views;

/// <summary>The import wizard: file, preview, table and column mapping, progress and errors.</summary>
public sealed partial class ImportView : UserControl
{
    private readonly DataGrid _preview;
    private ImportViewModel? _import;

    public ImportView()
    {
        AvaloniaXamlLoader.Load(this);
        _preview = this.FindControl<DataGrid>("Preview")!;
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_import is not null)
        {
            _import.PreviewChanged -= OnPreviewChanged;
        }

        _import = DataContext as ImportViewModel;
        if (_import is not null)
        {
            _import.ReadClipboard ??= ReadClipboardAsync;
            _import.PreviewChanged += OnPreviewChanged;
            OnPreviewChanged(this, EventArgs.Empty);
        }
    }

    private async Task<string?> ReadClipboardAsync() =>
        TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard ? await clipboard.TryGetTextAsync().ConfigureAwait(true) : null;

    /// <summary>One text column per file column; the rows are the file's first rows.</summary>
    private void OnPreviewChanged(object? sender, EventArgs e)
    {
        _preview.Columns.Clear();
        var columns = _import!.PreviewColumns;
        for (var i = 0; i < columns.Count; i++)
        {
            _preview.Columns.Add(new DataGridTextColumn { Header = columns[i], Binding = new Binding($"[{i}]") { Converter = CellText } });
        }

        _preview.ItemsSource = _import.PreviewRows;
    }

    private static readonly Avalonia.Data.Converters.FuncValueConverter<object?, string> CellText = new(v => GridRow.Text(v, CultureInfo.CurrentCulture));
}

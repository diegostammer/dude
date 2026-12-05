using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.Sdk.Sessions;
using Dude.Tools.Grid;

namespace Dude.App.ViewModels;

/// <summary>A column a chart can draw, switched on or off.</summary>
public sealed partial class ChartColumnChoice(string name, int ordinal, Action changed) : ObservableObject
{
    public string Name { get; } = name;

    public int Ordinal { get; } = ordinal;

    [ObservableProperty]
    public partial bool IsChecked { get; set; }

    partial void OnIsCheckedChanged(bool value) => changed();
}

/// <summary>A choice of a column to label the chart with (or none: rows are numbered).</summary>
public sealed record ChartLabelChoice(string Name, int? Ordinal)
{
    public override string ToString() => Name;
}

/// <summary>What the chart's view does with a picture of the chart.</summary>
public enum ChartImageAction
{
    Copy,
    Save,
}

/// <summary>
/// A result drawn as a chart: the type (suggested from the data's shape), which way the values form series, the label
/// column, the value columns, axis labels and legend; the chart copied or saved as a picture, or kept as an insight.
/// </summary>
public sealed partial class ResultChartViewModel : ObservableObject
{
    private readonly IReadOnlyList<ColumnInfo> _columns;
    private readonly IReadOnlyList<object?[]> _rows;
    private readonly string _sql;
    private readonly string _title;
    private bool _loading;

    public ResultChartViewModel(string title, string sql, IReadOnlyList<ColumnInfo> columns, IReadOnlyList<object?[]> rows)
    {
        _title = title;
        _sql = sql;
        _columns = columns;
        _rows = rows;
        LabelChoices = [new ChartLabelChoice(Loc.Instance["Chart.RowNumber"], null), .. columns.Select(c => new ChartLabelChoice(c.Name, c.Ordinal))];
        ValueChoices = [.. columns.Where(Charting.IsNumeric).Select(c => new ChartColumnChoice(c.Name, c.Ordinal, Rebuild))];
        Apply(Charting.Default(columns, rows));
    }

    public static IReadOnlyList<ChartKind> Kinds { get; } = Enum.GetValues<ChartKind>();

    public static IReadOnlyList<ChartDirection> Directions { get; } = Enum.GetValues<ChartDirection>();

    public static IReadOnlyList<ChartLegend> Legends { get; } = Enum.GetValues<ChartLegend>();

    public IReadOnlyList<ChartLabelChoice> LabelChoices { get; }

    /// <summary>The numeric columns, each drawn when checked.</summary>
    public IReadOnlyList<ChartColumnChoice> ValueChoices { get; }

    [ObservableProperty]
    public partial ChartKind Kind { get; set; }

    [ObservableProperty]
    public partial ChartDirection Direction { get; set; }

    [ObservableProperty]
    public partial ChartLabelChoice? Label { get; set; }

    [ObservableProperty]
    public partial string XAxisLabel { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string YAxisLabel { get; set; } = string.Empty;

    [ObservableProperty]
    public partial ChartLegend Legend { get; set; }

    /// <summary>What the chart draws.</summary>
    [ObservableProperty]
    public partial ChartData Data { get; private set; } = ChartData.Empty;

    /// <summary>A line about the chart (nothing to draw, a picture saved, an insight written).</summary>
    [ObservableProperty]
    public partial string? Status { get; private set; }

    /// <summary>Asks for a file to write (title, suggested name); null when cancelled.</summary>
    public Func<string, string, Task<string?>>? SaveFile { get; set; }

    /// <summary>Puts a PNG picture on the clipboard.</summary>
    public Func<byte[], Task>? CopyPng { get; set; }

    /// <summary>The view's picture of the chart for <see cref="ChartImageAction.Copy"/>.</summary>
    public Task CopiedAsync(byte[] png)
    {
        Status = Loc.Instance["Chart.Copied"];
        return CopyPng?.Invoke(png) ?? Task.CompletedTask;
    }

    /// <summary>Asks the view for a picture of the chart, to copy or save.</summary>
    public event EventHandler<(ChartImageAction Action, string? Path)>? ImageRequested;

    /// <summary>The settings as chosen.</summary>
    public ChartSettings Settings => new()
    {
        Kind = Kind,
        Direction = Direction,
        LabelColumn = Label?.Ordinal,
        ValueColumns = [.. ValueChoices.Where(c => c.IsChecked).Select(c => c.Ordinal)],
        XAxisLabel = XAxisLabel,
        YAxisLabel = YAxisLabel,
        Legend = Legend,
    };

    private void Apply(ChartSettings settings)
    {
        _loading = true;
        Kind = settings.Kind;
        Direction = settings.Direction;
        Label = LabelChoices.First(c => c.Ordinal == settings.LabelColumn);
        foreach (var choice in ValueChoices)
        {
            choice.IsChecked = settings.ValueColumns.Contains(choice.Ordinal);
        }

        _loading = false;
        Rebuild();
    }

    private void Rebuild()
    {
        if (_loading)
        {
            return;
        }

        Data = Charting.Build(_columns, _rows, Settings);
        Status = Data.Series.Count == 0 ? Loc.Instance["Chart.NothingToDraw"] : null;
    }

    partial void OnDirectionChanged(ChartDirection value) => Rebuild();

    partial void OnLabelChanged(ChartLabelChoice? value) => Rebuild();

    /// <summary>Picks the chart type again from the data's shape (the columns chosen now).</summary>
    [RelayCommand]
    public void Suggest() => Kind = Charting.Suggest(_columns, _rows, Settings);

    [RelayCommand]
    public void CopyImage() => ImageRequested?.Invoke(this, (ChartImageAction.Copy, null));

    [RelayCommand]
    public async Task SaveImageAsync()
    {
        if (SaveFile is { } ask && await ask(Loc.Instance["Chart.SaveImage"], _title + ".png").ConfigureAwait(true) is { Length: > 0 } path)
        {
            ImageRequested?.Invoke(this, (ChartImageAction.Save, path));
            Status = Loc.Instance.Format("Chart.Saved", path);
        }
    }

    /// <summary>Writes the chart as an insight definition (its query and settings) for a dashboard widget.</summary>
    [RelayCommand]
    public async Task CreateInsightAsync()
    {
        if (SaveFile is { } ask && await ask(Loc.Instance["Chart.CreateInsight"], _title + ".insight.json").ConfigureAwait(true) is { Length: > 0 } path)
        {
            await File.WriteAllTextAsync(path, Charting.Insight(_title, _sql, _columns, Settings)).ConfigureAwait(true);
            Status = Loc.Instance.Format("Chart.InsightSaved", path);
        }
    }
}

using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.Sdk.Sessions;
using Dude.Tools.Export;
using Dude.Tools.Import;

namespace Dude.App.ViewModels;

/// <summary>A row of a CSV file being edited: its fields as text (null for an empty field).</summary>
public sealed class CsvRow(string?[] fields, Action changed) : INotifyPropertyChanged
{
    public string?[] Fields => fields;

    public string? this[int column]
    {
        get => fields[column];
        set
        {
            if (fields[column] != value)
            {
                fields[column] = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]")); // the grid listens
                changed();
            }
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

/// <summary>
/// A CSV or TSV file opened as a table: cells are edited in a grid, rows added and deleted, and the file saved with
/// its own delimiter (detected when it was read) and a header row.
/// </summary>
public sealed partial class CsvTableViewModel : DudeDocument
{
    public const string KindName = "csv";

    public CsvTableViewModel(string path, string? id = null)
        : base(KindName, id ?? $"{KindName}:{Uri.EscapeDataString(Checked(path))}:{Guid.NewGuid():N}", System.IO.Path.GetFileName(Checked(path)))
    {
        Path = path;
        Load();
    }

    private static string Checked(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return path;
    }

    public string Path { get; private set; }

    /// <summary>The file named in a tab id (so a restored tab reopens its file), or null.</summary>
    public static string? PathOf(string id) =>
        id.Split(':') is [KindName, var path, _] && path.Length > 0 ? Uri.UnescapeDataString(path) : null;

    public override string ObjectKey => $"{KindName}:{Path}";

    /// <summary>File extensions opened as a table.</summary>
    public static bool Handles(string path) =>
        path.EndsWith(".csv", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".tsv", StringComparison.OrdinalIgnoreCase);

    public ObservableCollection<string> Columns { get; } = [];

    public ObservableCollection<CsvRow> Rows { get; } = [];

    /// <summary>Rows selected in the grid (set by the view).</summary>
    public IReadOnlyList<CsvRow> SelectedRows { get; set; } = [];

    public char Delimiter { get; private set; } = ',';

    [ObservableProperty]
    public partial bool IsDirty { get; private set; }

    [ObservableProperty]
    public partial string? Status { get; private set; }

    [ObservableProperty]
    public partial bool StatusIsError { get; private set; }

    /// <summary>Raised after the file was read (the view rebuilds its columns).</summary>
    public event EventHandler? ColumnsChanged;

    private void Changed() => IsDirty = true;

    /// <summary>Reads the file again (pending edits are dropped).</summary>
    [RelayCommand]
    public void Load()
    {
        string text;
        try
        {
            text = File.ReadAllText(Path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Status = e.Message;
            StatusIsError = true;
            return;
        }

        Delimiter = Path.EndsWith(".tsv", StringComparison.OrdinalIgnoreCase) ? '\t' : TabularReaders.DetectDelimiter(text);
        var data = TabularReaders.ReadCsv(text, new CsvReadOptions { Delimiter = Delimiter, NullValues = [] });
        Columns.Clear();
        foreach (var column in data.Columns)
        {
            Columns.Add(column);
        }

        Rows.Clear();
        foreach (var row in data.Rows)
        {
            Rows.Add(new CsvRow([.. row.Select(v => v?.ToString())], Changed));
        }

        IsDirty = false;
        StatusIsError = false;
        Status = Loc.Instance.Format("Csv.Read", Rows.Count, Columns.Count);
        ColumnsChanged?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    public void AddRow()
    {
        var index = SelectedRows.Count > 0 ? Rows.IndexOf(SelectedRows[^1]) + 1 : Rows.Count;
        Rows.Insert(index, new CsvRow(new string?[Columns.Count], Changed));
        IsDirty = true;
    }

    [RelayCommand]
    public void DeleteRows()
    {
        foreach (var row in SelectedRows.ToList())
        {
            Rows.Remove(row);
            IsDirty = true;
        }
    }

    /// <summary>Writes the rows back to the file with its delimiter and a header row.</summary>
    [RelayCommand]
    public async Task SaveAsync()
    {
        var columns = Columns.Select((c, i) => new ColumnInfo { Ordinal = i, Name = c, TypeName = "text" }).ToList();
        var options = new ExportOptions { Format = ExportFormat.Dsv, Delimiter = Delimiter.ToString(), Header = true };
        await using (var file = File.Create(Path))
        {
            await RowExporter.WriteAsync(file, columns, Rows.Select(r => (object?[])r.Fields).ToAsyncEnumerable(), options).ConfigureAwait(true);
        }

        IsDirty = false;
        Status = Loc.Instance.Format("Csv.Saved", Rows.Count, Path);
    }

}

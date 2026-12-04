using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.Core.Connections;
using Dude.Sdk.Editing;
using Dude.Sdk.Metadata;
using Dude.Sdk.Sessions;
using Dude.Tools.Grid;
using Dude.Tools.Values;

namespace Dude.App.ViewModels;

/// <summary>A difference as the compare tab lists it.</summary>
public sealed record DifferenceLine(string Kind, string Key, string Columns);

/// <summary>Compares the rows of two tables (or views) of a data source, matched by key columns.</summary>
public sealed partial class CompareDataViewModel : DudeDocument
{
    public const string KindName = "compare";

    /// <summary>Every export, import or comparison is a tab of its own.</summary>
    public override string ObjectKey => Id;

    /// <summary>Rows read from each side at most.</summary>
    public const int RowLimit = 100_000;

    private readonly AppServices _services;

    public CompareDataViewModel(AppServices services, DataSource source, TableRef left, TableRef right)
        : base(KindName, $"{KindName}:{Guid.NewGuid():N}", Loc.Instance.Format("Compare.Title", Checked(left).Name, Checked(right).Name))
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(source);
        _services = services;
        DataSource = source;
        var dialect = services.Drivers.Get(source.DriverId).Dialect;
        Left = dialect.Qualify(left.Schema, left.Name);
        Right = dialect.Qualify(right.Schema, right.Name);
    }

    private static TableRef Checked(TableRef table)
    {
        ArgumentNullException.ThrowIfNull(table);
        return table;
    }

    public DataSource DataSource { get; }

    [ObservableProperty]
    public partial string Left { get; set; }

    [ObservableProperty]
    public partial string Right { get; set; }

    /// <summary>Columns that match rows, comma-separated (empty: the first table's primary key).</summary>
    [ObservableProperty]
    public partial string KeyColumns { get; set; } = string.Empty;

    public ObservableCollection<DifferenceLine> Differences { get; } = [];

    [ObservableProperty]
    public partial string? Summary { get; private set; }

    [ObservableProperty]
    public partial bool SummaryIsError { get; private set; }

    /// <summary>Reads both tables and lists rows only on one side and rows whose values differ.</summary>
    [RelayCommand]
    public async Task CompareAsync()
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        Differences.Clear();
        SummaryIsError = false;
        Summary = Loc.Instance["Compare.Running"];
        try
        {
            await using var connection = await _services.Connections.OpenAsync(DataSource, _services.DataSources).ConfigureAwait(true);
            var (columns, left) = await ReadAsync(connection.Session, Left).ConfigureAwait(true);
            var (rightColumns, right) = await ReadAsync(connection.Session, Right).ConfigureAwait(true);
            var shared = columns.Intersect(rightColumns, StringComparer.Ordinal).ToList();
            var key = KeyColumns.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            if (key.Count == 0)
            {
                key = [.. await PrimaryKeyAsync(connection.Session, Left).ConfigureAwait(true)];
                KeyColumns = string.Join(", ", key);
            }

            if (key.Count == 0 || key.Any(k => !shared.Contains(k)))
            {
                throw new InvalidOperationException(Loc.Instance["Compare.NoKey"]);
            }

            IReadOnlyList<object?> Pick(IReadOnlyList<string> names, object?[] row) => [.. shared.Select(c => row[names.ToList().IndexOf(c)])];
            var (differences, same) = DataCompare.Compare(shared, left.Select(r => Pick(columns, r)), right.Select(r => Pick(rightColumns, r)), key);
            foreach (var difference in differences)
            {
                Differences.Add(new DifferenceLine(
                    Loc.Instance["Compare." + difference.Kind],
                    string.Join(", ", difference.Key.Select(v => v is null ? "NULL" : CellValues.FullText(v))),
                    string.Join(", ", difference.Columns)));
            }

            Summary = Loc.Instance.Format("Compare.Summary", same, differences.Count(d => d.Kind == DifferenceKind.Changed), differences.Count(d => d.Kind == DifferenceKind.Removed), differences.Count(d => d.Kind == DifferenceKind.Added));
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or TimeoutException or System.Data.Common.DbException)
        {
            Summary = e.Message;
            SummaryIsError = true;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private static async Task<(IReadOnlyList<string> Columns, List<object?[]> Rows)> ReadAsync(IDbSession session, string table)
    {
        IReadOnlyList<string> columns = [];
        var rows = new List<object?[]>();
        await foreach (var e in session.ExecuteAsync($"SELECT * FROM {table}", new ExecutionOptions { MaxRows = RowLimit }).ConfigureAwait(true))
        {
            switch (e)
            {
                case ResultSetStarted started:
                    columns = [.. started.Columns.Select(c => c.Name)];
                    break;
                case RowsChunk chunk:
                    rows.AddRange(chunk.Rows);
                    break;
                case RequestCompleted { Error: { } failed }:
                    throw new InvalidOperationException(failed.Text);
            }
        }

        return (columns, rows);
    }

    private static async Task<IReadOnlyList<string>> PrimaryKeyAsync(IDbSession session, string table)
    {
        var parts = table.Split('.', 2);
        if (session is not ISchemaInspector inspector || parts.Length != 2)
        {
            return [];
        }

        var model = await inspector.InspectAsync(new InspectionScope { Schemas = [parts[0]] }).ConfigureAwait(true);
        var found = model.Descendants().FirstOrDefault(o => o.Kind is ObjectKind.Table or ObjectKind.View && o.Name == parts[1]);
        return found?.ChildrenOf(ObjectKind.PrimaryKey).FirstOrDefault()?.Key?.Columns ?? [];
    }
}

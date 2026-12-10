using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.Sdk.Sessions;
using Dude.Tools.Editing;

namespace Dude.App.ViewModels;

/// <summary>
/// The data editor's bulk update: one column set to a value (or an SQL expression) in every row matching a WHERE
/// condition, with the number of rows it will change counted first, run on the server after a confirmation.
/// </summary>
public sealed partial class TableEditorViewModel
{
    public bool IsBulkUpdateOpen
    {
        get => Panel == EditorPanel.BulkUpdate;
        set
        {
            if (value && Panel != EditorPanel.BulkUpdate)
            {
                OnPropertyChanged(nameof(BulkColumns));
                BulkWhere = TableDataSql.And(Where, RulesWhere) ?? string.Empty; // starts from the current filter
                BulkColumn ??= BulkColumns.FirstOrDefault();
                BulkStatus = null;
            }

            TogglePanel(EditorPanel.BulkUpdate, value);
        }
    }

    /// <summary>Columns a bulk update can set (stored, writable columns).</summary>
    public IReadOnlyList<string> BulkColumns => Buffer is { } buffer
        ? [.. buffer.Columns.Where(c => !buffer.IsReadOnly(c.Ordinal) && !IsVirtual(c.Ordinal)).Select(c => c.Name)]
        : [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BulkSql))]
    public partial string? BulkColumn { get; set; }

    /// <summary>The new value: text taken as it is, or SQL when <see cref="BulkIsExpression"/> is set.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BulkSql))]
    public partial string BulkValue { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BulkSql))]
    public partial bool BulkIsExpression { get; set; }

    /// <summary>The rows to change (without WHERE); empty changes every row.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BulkSql))]
    public partial string BulkWhere { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string? BulkStatus { get; private set; }

    [ObservableProperty]
    public partial bool BulkStatusIsError { get; private set; }

    /// <summary>The UPDATE statement the panel runs (empty until a column is chosen).</summary>
    public string BulkSql => BulkColumn is null
        ? string.Empty
        : TableDataSql.BulkUpdate(Table, BulkColumn, BulkIsExpression ? BulkValue.Trim() : Dialect.Literal(BulkValue), BulkWhere, Dialect);

    /// <summary>Counts the rows the condition matches: the rows the update will change.</summary>
    [RelayCommand]
    public async Task<long?> EstimateBulkAsync()
    {
        if (await TryConnectAsync().ConfigureAwait(true) is not { } connection)
        {
            return null;
        }

        long count = 0;
        await foreach (var e in connection.Session.ExecuteAsync(TableDataSql.Count(new TableDataRequest(Table) { Where = BulkWhere }, Dialect)).ConfigureAwait(true))
        {
            switch (e)
            {
                case RowsChunk { Rows: [[var value, ..], ..] }:
                    count = Convert.ToInt64(value, CultureInfo.InvariantCulture);
                    break;
                case RequestCompleted { Error: { } failed }:
                    BulkStatus = failed.Text;
                    BulkStatusIsError = true;
                    return null;
            }
        }

        BulkStatus = Loc.Instance.Format("Table.BulkEstimate", count);
        BulkStatusIsError = false;
        return count;
    }

    /// <summary>Counts the rows, asks whether to change them, runs the UPDATE and reads the table again.</summary>
    [RelayCommand]
    public async Task RunBulkAsync()
    {
        if (!Guard() || BulkColumn is null || await EstimateBulkAsync().ConfigureAwait(true) is not { } count
            || (Confirm is not null && !await Confirm(Loc.Instance["Table.BulkUpdate"], Loc.Instance.Format("Table.BulkConfirm", count, BulkColumn)).ConfigureAwait(true))
            || await TryConnectAsync().ConfigureAwait(true) is not { } connection)
        {
            return;
        }

        long changed = 0;
        await foreach (var e in connection.Session.ExecuteAsync(BulkSql).ConfigureAwait(true))
        {
            switch (e)
            {
                case RowsAffected affected:
                    changed += affected.Count;
                    break;
                case RequestCompleted { Error: { } failed }:
                    BulkStatus = failed.Text;
                    BulkStatusIsError = true;
                    return;
            }
        }

        BulkStatus = Loc.Instance.Format("Table.BulkDone", changed);
        BulkStatusIsError = false;
        await ReloadAsync().ConfigureAwait(true);
    }
}

using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.Tools.Editing;

namespace Dude.App.ViewModels;

/// <summary>A row of the data editor's criteria pane: a column, a condition on it, and its sort.</summary>
public sealed partial class GridCriterionRow(string column, Func<int> nextSortOrder) : ObservableObject
{
    public string Column { get; } = column;

    public string FilterName => Loc.Instance.Format("Table.CriteriaFilterOf", Column);

    public string SortName => Loc.Instance.Format("Table.CriteriaSortOf", Column);

    [ObservableProperty]
    public partial string Filter { get; set; } = string.Empty;

    [ObservableProperty]
    public partial CriterionSort Sort { get; set; }

    /// <summary>Where the column comes in the sort: the order in which sorts were chosen.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSort))]
    public partial int SortOrder { get; private set; }

    public bool HasSort => SortOrder > 0;

    partial void OnSortChanged(CriterionSort value) => SortOrder = value == CriterionSort.None ? 0 : nextSortOrder();

    public GridCriterion Criterion => new(Column, Filter, Sort, SortOrder);
}

/// <summary>
/// The data editor's SQL and criteria panes: the SELECT behind the rows being edited, which can be edited and applied
/// back (its WHERE and ORDER BY become the filter), and a criteria grid with a condition and a sort per column.
/// </summary>
public sealed partial class TableEditorViewModel
{
    public static IReadOnlyList<CriterionSort> CriterionSorts { get; } = Enum.GetValues<CriterionSort>();

    [ObservableProperty]
    public partial bool ShowQueryPanes { get; set; }

    public ObservableCollection<GridCriterionRow> Criteria { get; } = [];

    /// <summary>The SELECT of the rows being edited, as the SQL pane shows (and the user edits) it.</summary>
    [ObservableProperty]
    public partial string QueryText { get; set; } = string.Empty;

    /// <summary>Why the edited SQL could not be applied.</summary>
    [ObservableProperty]
    public partial string? QueryError { get; private set; }

    partial void OnShowQueryPanesChanged(bool value)
    {
        if (value)
        {
            RefreshQueryPanes();
        }
    }

    private void RefreshQueryPanes()
    {
        if (Criteria.Count == 0)
        {
            foreach (var column in Columns.Where(c => !IsVirtual(c.Ordinal)))
            {
                Criteria.Add(new GridCriterionRow(column.Name, () => Criteria.Max(c => c.SortOrder) + 1));
            }
        }

        QueryText = GridQuery.Text(Table, new GridFilter(Where, OrderBy), Dialect);
        QueryError = null;
    }

    /// <summary>Filters and sorts the rows by the criteria.</summary>
    [RelayCommand]
    public Task ApplyCriteriaAsync() => ApplyQueryFilterAsync(GridQuery.FromCriteria(Criteria.Select(c => c.Criterion), Dialect));

    /// <summary>Filters and sorts the rows as the edited SQL says.</summary>
    [RelayCommand]
    public Task ApplyQueryTextAsync()
    {
        if (GridQuery.Parse(QueryText, Table, Dialect) is not { } filter)
        {
            QueryError = Loc.Instance["Table.QueryNotEditable"];
            return Task.CompletedTask;
        }

        return ApplyQueryFilterAsync(filter);
    }

    private async Task ApplyQueryFilterAsync(GridFilter filter)
    {
        Where = filter.Where;
        OrderBy = filter.OrderBy;
        await ApplyFilterAsync().ConfigureAwait(true);
        RefreshQueryPanes();
    }
}

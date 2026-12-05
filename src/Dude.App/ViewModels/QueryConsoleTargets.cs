using CommunityToolkit.Mvvm.ComponentModel;
using Dude.App.Localization;
using Dude.Core.Connections;
using Dude.Sdk.Sessions;

namespace Dude.App.ViewModels;

/// <summary>The results of a script run on several data sources: one grid per data source and result, or merged.</summary>
public sealed partial class QueryConsoleViewModel
{
    /// <summary>Rows that come back are read and dropped: the run shows only how many there were.</summary>
    [ObservableProperty] public partial bool DiscardResults { get; set; }

    /// <summary>Rows of the current result set read while discarding results.</summary>
    private long _discarded;

    /// <summary>Results with the same columns from every data source go into one grid.</summary>
    [ObservableProperty] public partial bool MergeTargetResults { get; set; }

    /// <summary>Each row starts with the data source's name and the login it ran as.</summary>
    [ObservableProperty] public partial bool AddServerColumns { get; set; }

    /// <summary>Collects the rows of a run on several data sources and shows them once it ends.</summary>
    internal sealed class TargetResults(bool merge, bool serverColumns, string sql)
    {
        private readonly List<ResultTabViewModel> _tabs = [];
        private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
        private readonly Dictionary<string, ResultTabViewModel> _merged = new(StringComparer.Ordinal);
        private ResultTabViewModel? _current;
        private object?[] _prefix = [];
        private int _number;
        private DataSource? _target;

        /// <summary>The columns that start every row with the data source and its login.</summary>
        internal static ColumnInfo[] ServerColumns =>
        [
            new() { Ordinal = 0, Name = Loc.Instance["Console.ServerColumn"], TypeName = "nvarchar", ClrType = typeof(string) },
            new() { Ordinal = 1, Name = Loc.Instance["Console.LoginColumn"], TypeName = "nvarchar", ClrType = typeof(string) },
        ];

        /// <summary>Takes what one statement on a data source returned.</summary>
        public void Take(DataSource target, ExecutionEvent e)
        {
            if (target != _target)
            {
                (_target, _number) = (target, 0);
            }

            switch (e)
            {
                case ResultSetStarted set:
                    _number++;
                    _prefix = serverColumns ? [target.Name, target.User] : [];
                    IReadOnlyList<ColumnInfo> columns = serverColumns
                        ? [.. ServerColumns, .. set.Columns.Select(c => c with { Ordinal = c.Ordinal + 2 })]
                        : set.Columns;
                    var shape = string.Join('\u0001', columns.Select(c => c.Name));
                    if (merge && _merged.TryGetValue(shape, out var same))
                    {
                        _current = same;
                        break;
                    }

                    _current = new ResultTabViewModel(merge ? Loc.Instance.Format("Console.MergedResult", _merged.Count + 1) : Loc.Instance.Format("Console.TargetResult", target.Name, _number), columns, sql);
                    _tabs.Add(_current);
                    _merged[shape] = _current;
                    break;
                case RowsChunk chunk: // rows always follow their result set
                    foreach (var row in chunk.Rows)
                    {
                        _current!.Rows.Add(_prefix.Length == 0 ? row : [.. _prefix, .. row]);
                    }

                    break;
            }
        }

        /// <summary>How long the run on every data source took.</summary>
        public double ElapsedMilliseconds => _clock.Elapsed.TotalMilliseconds;

        /// <summary>The grids, in the order their first rows came.</summary>
        public IReadOnlyList<ResultTabViewModel> Tabs => _tabs;
    }

    /// <summary>Shows the collected grids as the console's results (pinned results stay).</summary>
    private void ShowTargetResults(TargetResults collected)
    {
        foreach (var unpinned in Results.Where(r => !r.IsPinned).ToList())
        {
            Results.Remove(unpinned);
        }

        foreach (var tab in collected.Tabs)
        {
            tab.ElapsedMilliseconds = collected.ElapsedMilliseconds;
            tab.Refresh();
            Results.Add(tab);
        }

        SelectedResult = collected.Tabs.FirstOrDefault() ?? SelectedResult;
    }
}

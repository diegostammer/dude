using CommunityToolkit.Mvvm.ComponentModel;
using Dude.App.Localization;
using Dude.Core.Connections;
using Dude.Core.Execution;
using Dude.Sdk.Sessions;
using Dude.Sql.Scripts;

namespace Dude.App.ViewModels;

/// <summary>
/// A console on a group of servers (a folder of data sources): each run goes to every member at the same time, their
/// result sets merged with a first column naming the server, and the status bar counts the members connected.
/// </summary>
public sealed partial class QueryConsoleViewModel
{
    /// <summary>The servers the console runs on together; empty for an ordinary console.</summary>
    public IReadOnlyList<DataSource> Group
    {
        get;
        set
        {
            field = value;
            OnPropertyChanged(nameof(IsGroupConsole));
            OnPropertyChanged(nameof(GroupStatus));
        }
    } = [];

    public bool IsGroupConsole => Group.Count > 0;

    /// <summary>Members the last run reached.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(GroupStatus))]
    public partial int GroupConnected { get; private set; }

    /// <summary>"2 of 3 connected" for a group console.</summary>
    public string GroupStatus => IsGroupConsole ? Loc.Instance.Format("Console.GroupConnected", GroupConnected, Group.Count) : string.Empty;

    /// <summary>Runs the script on every member of the group at once.</summary>
    private async Task RunOnGroupAsync(string script)
    {
        IsRunning = IsBusy = true;
        _running = new CancellationTokenSource();
        foreach (var old in Results.Where(r => !r.IsPinned).ToList())
        {
            Results.Remove(old);
        }

        SelectedResult = null;
        GroupConnected = 0;
        var merged = new List<ResultTabViewModel>();
        var started = DateTimeOffset.Now;
        try
        {
            await Task.WhenAll(Group.Select(member => RunOnMemberAsync(member, script, merged, _running.Token))).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            Output.Add(Loc.Instance["Console.Cancelled"]);
        }
        finally
        {
            Question = null;
            IsRunning = IsBusy = false;
            _running.Dispose();
            _running = null;
        }

        Output.Add(Loc.Instance.Format("Console.GroupDone", GroupConnected, Group.Count, (DateTimeOffset.Now - started).TotalMilliseconds));
        OutputRequested?.Invoke(this, EventArgs.Empty);
    }

    private async Task RunOnMemberAsync(DataSource member, string script, List<ResultTabViewModel> merged, CancellationToken cancellationToken)
    {
        try
        {
            await using var connection = await _services.Connections.OpenAsync(member, _services.DataSources, cancellationToken: cancellationToken).ConfigureAwait(true);
            GroupConnected++;
            var runner = new ScriptRunner(connection.Session, _services.Drivers.DialectOf(member.DriverId), new ScriptVariables(), _services.History, member);
            var options = Options() with
            {
                SafeMode = _services.Unlocks.Effective(member, _services.DataSources.ConnectionTypes),
                BlockStructureChanges = member.Restrictions.NoStructureChanges,
                BlockScripts = member.Restrictions.NoScripts,
                OnError = OnError == ErrorPolicy.Ask ? ErrorPolicy.Stop : OnError, // no question from several servers at once
            };
            var index = 0;
            ResultTabViewModel? current = null;
            await foreach (var e in runner.RunAsync(script, options, this, cancellationToken).ConfigureAwait(true))
            {
                switch (e)
                {
                    case StatementOutput { Event: ResultSetStarted set }:
                        current = index < merged.Count ? merged[index] : AddMerged(merged, set.Columns, script);
                        index++;
                        break;
                    case StatementOutput { Event: RowsChunk chunk }:
                        var rows = current!; // a session sends rows only after their result set began
                        foreach (var row in chunk.Rows)
                        {
                            rows.Rows.Add([member.Name, .. row]);
                        }

                        rows.Refresh();
                        break;
                    case StatementOutput { Event: MessageEvent message }:
                        Output.Add($"{member.Name}: {message.Message.Text}");
                        break;
                    case StatementFinished { Error: { } error }:
                        Output.Add($"{member.Name}: {error.Text}");
                        break;
                    case ScriptFinished done:
                        Output.Add($"{member.Name}: " + Loc.Instance.Format(done.Stopped ? "Console.SummaryStopped" : "Console.Summary", done.Executed, done.Failed, done.Blocked, done.Elapsed.TotalMilliseconds));
                        break;
                }
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Output.Add($"{member.Name}: {e.Message}");
        }
    }

    /// <summary>A result tab for the members' result sets at one position: the server's name, then the set's columns.</summary>
    private ResultTabViewModel AddMerged(List<ResultTabViewModel> merged, IReadOnlyList<ColumnInfo> columns, string script)
    {
        ColumnInfo[] withServer = [new ColumnInfo { Ordinal = 0, Name = Loc.Instance["Console.GroupServer"], TypeName = "nvarchar" }, .. columns.Select(c => c with { Ordinal = c.Ordinal + 1 })];
        var tab = new ResultTabViewModel(ResultTitle(columns), withServer, script);
        merged.Add(tab);
        Results.Add(tab);
        if (merged.Count == 1)
        {
            SelectedResult = tab; // the first result of the run shows
        }

        return tab;
    }
}

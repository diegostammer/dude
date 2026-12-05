using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;

namespace Dude.App.ViewModels;

/// <summary>
/// The console's status bar: the connection's state, server, login, database and session id, the last run's time and
/// rows, the number of problems in the text (a click opens the list), and the data source's colour when the colour
/// areas ask for it.
/// </summary>
public sealed partial class QueryConsoleViewModel
{
    /// <summary>The server's id of the console's session (SQL Server's SPID, PostgreSQL's backend pid); null when not connected.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusSession), nameof(StatusState))]
    public partial string? SessionId { get; private set; }

    /// <summary>How long the last run took; null before the first run.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusElapsed))]
    public partial TimeSpan? LastElapsed { get; private set; }

    /// <summary>The rows the last run returned or changed; null before the first run.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusRows))]
    public partial long? LastRows { get; private set; }

    /// <summary>Whether the last run failed; null before the first run.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusState))]
    public partial bool? LastRunFailed { get; private set; }

    /// <summary>What the console is doing: connecting or running, or how its last run ended, or whether it is connected.</summary>
    public string StatusState => Loc.Instance[IsRunning ? "Console.StatusRunning"
        : LastRunFailed == true ? "Console.StatusFailed"
        : LastRunFailed == false ? "Console.StatusSucceeded"
        : SessionId is not null ? "Console.StatusConnected" : "Console.StatusDisconnected"];

    /// <summary>The server: its host, and its port when it is not the driver's default.</summary>
    public string StatusServer
    {
        get
        {
            var port = _services.Drivers.All.FirstOrDefault(d => d.Info.Id == Source.DriverId)?.Info.DefaultPort;
            return Source.Port is > 0 && Source.Port != port
                ? string.Create(CultureInfo.InvariantCulture, $"{Source.Host}{(IsSqlServerConsole ? "," : ":")}{Source.Port}")
                : Source.Host ?? string.Empty;
        }
    }

    public string StatusLogin => Source.User ?? string.Empty;

    public string StatusDatabase => Source.Database ?? string.Empty;

    public string StatusSession => SessionId is null ? string.Empty : Loc.Instance.Format("Console.StatusSession", SessionId);

    public string StatusElapsed => LastElapsed is { } elapsed ? elapsed.ToString(@"hh\:mm\:ss\.fff", CultureInfo.InvariantCulture) : string.Empty;

    public string StatusRows => LastRows is { } rows ? Loc.Instance.Format("Console.StatusRows", rows) : string.Empty;

    /// <summary>The problems marked in the text (server errors and inspections), for the health marker.</summary>
    public int IssueCount => Problems.Count(p => p.IsMarked);

    public string IssueText => IssueCount == 0 ? Loc.Instance["Console.NoIssues"] : Loc.Instance.Format("Console.Issues", IssueCount);

    /// <summary>The status bar's background: the data source's colour when the colour areas include the status bar.</summary>
    public string StatusBarBrush => Areas.StatusBar ? Color : "#00000000";

    /// <summary>Asks the view to show the problem list.</summary>
    public event EventHandler? ProblemsRequested;

    /// <summary>The health marker's click: the list of problems.</summary>
    [RelayCommand]
    public void ShowProblems() => ProblemsRequested?.Invoke(this, EventArgs.Empty);

    partial void OnProblemsChanged(IReadOnlyList<EditorProblem> value)
    {
        OnPropertyChanged(nameof(IssueCount));
        OnPropertyChanged(nameof(IssueText));
    }

    partial void OnIsRunningChanged(bool value) => OnPropertyChanged(nameof(StatusState));

    /// <summary>The run ended: its time, its rows and whether it failed show in the status bar.</summary>
    private void RecordRun(TimeSpan elapsed, long rows, bool failed)
    {
        LastElapsed = elapsed;
        LastRows = rows;
        LastRunFailed = failed;
    }

    /// <summary>The connection, database or data source changed: the status bar and the tab title follow.</summary>
    private void RefreshStatus()
    {
        SessionId = _connection is { Session.IsOpen: true } connection && connection.Session.SessionId.Length > 0 ? connection.Session.SessionId : null;
        OnPropertyChanged(nameof(StatusServer));
        OnPropertyChanged(nameof(StatusLogin));
        OnPropertyChanged(nameof(StatusDatabase));
        OnPropertyChanged(nameof(StatusBarBrush));
        SetDefaultTitle(TitleOf(Source));
    }
}

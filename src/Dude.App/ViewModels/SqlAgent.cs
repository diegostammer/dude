using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.Core.Connections;
using Dude.Tools.SqlServer;

namespace Dude.App.ViewModels;

/// <summary>A job of the job list (the job activity monitor): its status, last outcome and next run in words.</summary>
public sealed record JobListRow(AgentJobRow Row)
{
    public string Name => Row.Name;

    public string Enabled => Loc.Instance[Row.Enabled ? "Common.Yes" : "Common.No"];

    public string Status => Row.Running
        ? Loc.Instance.Format("Agent.RunningStep", Row.CurrentStep ?? 1)
        : Loc.Instance["Agent.Idle"];

    public string LastRun => SqlAgentViewModel.When(Row.LastRun);

    public string Outcome => Row.LastOutcome is { } outcome ? SqlAgentViewModel.OutcomeText(outcome) : string.Empty;

    public string NextRun => SqlAgentViewModel.When(Row.NextRun);

    public string Category => Row.Category ?? string.Empty;
}

/// <summary>A row of job history in words.</summary>
public sealed record JobHistoryListRow(JobHistoryRow Row)
{
    public string Date => SqlAgentViewModel.When(Row.RunAt);

    public string Job => Row.Job;

    public string Step => Row.Step == 0 ? Loc.Instance["Agent.JobOutcome"] : $"{Row.Step} {Row.StepName}";

    public string Status => SqlAgentViewModel.OutcomeText(Row.Status);

    public string Duration => Row.Duration.ToString("c", CultureInfo.InvariantCulture);

    public string Message => Row.Message;
}

/// <summary>A log the logs tab reads: SQL Server's or the Agent's error log (an archive of it), job history or Database Mail's log.</summary>
public sealed record LogChoice(string Label, int Log, int Archive)
{
    /// <summary>Job history, as a log.</summary>
    public const int JobHistory = 3;

    /// <summary>Database Mail's log.</summary>
    public const int Mail = 4;

    public override string ToString() => Label;
}

/// <summary>
/// SQL Server Agent of a server: jobs with their steps, schedules and notifications (the job list is the job activity
/// monitor: status, last and next run, filtered, started, stopped, enabled), job history, alerts, operators, proxies
/// and credentials, and the logs of SQL Server, the Agent, job history and Database Mail, filtered and exported.
/// </summary>
public sealed partial class SqlAgentViewModel : SqlServerToolDocument
{
    public const string KindName = "sql-agent";

    private List<JobListRow> _jobs = [];
    private List<LogEntry> _log = [];

    public SqlAgentViewModel(AppServices services, DataSource source, string? id = null)
        : base(services, source, KindName, id ?? $"{KindName}:{source.Id:N}", "Agent.Title")
    {
    }

    public static IReadOnlyList<Choice<StepAction>> StepActions { get; } =
        [.. Enum.GetValues<StepAction>().Select(a => new Choice<StepAction>(a, Loc.Instance["Agent.Action." + a]))];

    public static IReadOnlyList<Choice<NotifyLevel>> NotifyLevels { get; } =
        [.. Enum.GetValues<NotifyLevel>().Select(a => new Choice<NotifyLevel>(a, Loc.Instance["Agent.Notify." + a]))];

    public static IReadOnlyList<Choice<ScheduleFrequency>> Frequencies { get; } =
        [.. Enum.GetValues<ScheduleFrequency>().Select(a => new Choice<ScheduleFrequency>(a, Loc.Instance["Agent.Frequency." + a]))];

    public static IReadOnlyList<Choice<SubdayUnit>> SubdayUnits { get; } =
        [.. Enum.GetValues<SubdayUnit>().Select(a => new Choice<SubdayUnit>(a, Loc.Instance["Agent.Subday." + a]))];

    /// <summary>Which occurrence of a day a relative monthly schedule means.</summary>
    public static IReadOnlyList<Choice<int>> Occurrences { get; } =
        [new(1, Loc.Instance["Agent.First"]), new(2, Loc.Instance["Agent.Second"]), new(4, Loc.Instance["Agent.Third"]), new(8, Loc.Instance["Agent.Fourth"]), new(16, Loc.Instance["Agent.Last"])];

    public static IReadOnlyList<Choice<AlertKind>> AlertKinds { get; } =
        [.. Enum.GetValues<AlertKind>().Select(a => new Choice<AlertKind>(a, Loc.Instance["Agent.AlertKind." + a]))];

    public static IReadOnlyList<string> Comparators { get; } = [">", "<", "="];

    /// <summary>Where an Integration Services step's package is stored.</summary>
    public static IReadOnlyList<Choice<SsisPackageSource>> PackageSources { get; } =
        [.. Enum.GetValues<SsisPackageSource>().Select(a => new Choice<SsisPackageSource>(a, Loc.Instance["Agent.Package." + a]))];

    /// <summary>A moment as the lists show it (empty for none).</summary>
    internal static string When(DateTime? moment) => moment is { } m && m > DateTime.MinValue ? m.ToString("g", CultureInfo.CurrentCulture) : string.Empty;

    /// <summary>A run status (sysjobhistory.run_status) in words.</summary>
    internal static string OutcomeText(int status) => Loc.Instance["Agent.Outcome." + Math.Clamp(status, 0, 4).ToString(CultureInfo.InvariantCulture)];

    [ObservableProperty]
    public partial int Tab { get; set; }

    // ---- Lists the editors offer -------------------------------------------------------------------------------

    public ObservableCollection<string> Categories { get; } = [];

    public ObservableCollection<string> Subsystems { get; } = [];

    public ObservableCollection<string> Databases { get; } = [];

    /// <summary>Operators by name, with an empty entry for "nobody".</summary>
    public ObservableCollection<string> OperatorNames { get; } = [];

    /// <summary>Proxies by name, with an empty entry for "the Agent's account".</summary>
    public ObservableCollection<string> ProxyNames { get; } = [];

    /// <summary>Jobs by name, with an empty entry for "no job" (an alert's response).</summary>
    public ObservableCollection<string> JobNames { get; } = [];

    public ObservableCollection<string> CredentialNames { get; } = [];

    /// <summary>Every schedule of the server (a job attaches a shared one).</summary>
    public ObservableCollection<JobSchedule> AllSchedules { get; } = [];

    // ---- Jobs --------------------------------------------------------------------------------------------------

    public ObservableCollection<JobListRow> Jobs { get; } = [];

    [ObservableProperty]
    public partial string JobFilter { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasJob))]
    public partial JobListRow? SelectedJob { get; set; }

    /// <summary>The job in the editor (a selected job, or a new one).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEditing))]
    public partial JobDefinition? Job { get; set; }

    public bool HasJob => SelectedJob is not null;

    public bool IsEditing => Job is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStep))]
    public partial JobStep? SelectedStep { get; set; }

    public bool HasStep => SelectedStep is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSchedule), nameof(ScheduleStart))]
    public partial JobSchedule? SelectedSchedule { get; set; }

    public bool HasSchedule => SelectedSchedule is not null;

    /// <summary>A shared schedule chosen to attach.</summary>
    [ObservableProperty]
    public partial JobSchedule? SharedSchedule { get; set; }

    /// <summary>The selected schedule's first day (yyyy-MM-dd).</summary>
    public string ScheduleStart
    {
        get => SelectedSchedule?.StartDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? string.Empty;
        set
        {
            if (SelectedSchedule is { } schedule && DateTime.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            {
                schedule.StartDate = date;
            }
        }
    }

    partial void OnJobFilterChanged(string value) => ShowJobs();

    partial void OnSelectedJobChanged(JobListRow? value)
    {
        if (value is not null && !_quiet)
        {
            _ = TryAsync(() => OpenJobAsync(value.Row.Id));
        }
    }

    private void ShowJobs()
    {
        var keep = SelectedJob?.Row.Id;
        Jobs.Clear();
        foreach (var job in _jobs.Where(j => JobFilter.Length == 0 || j.Name.Contains(JobFilter, StringComparison.CurrentCultureIgnoreCase)
            || j.Category.Contains(JobFilter, StringComparison.CurrentCultureIgnoreCase) || j.Status.Contains(JobFilter, StringComparison.CurrentCultureIgnoreCase)))
        {
            Jobs.Add(job);
        }

        // The selection points at the refreshed row without opening the job again.
        _quiet = true;
        SelectedJob = Jobs.FirstOrDefault(j => j.Row.Id == keep);
        _quiet = false;
    }

    private bool _quiet;

    private async Task OpenJobAsync(Guid id)
    {
        var job = (await QueryAsync(SqlAgent.JobQuery(id)).ConfigureAwait(true))[0];
        Job = SqlAgent.Job(id, job, await QueryAsync(SqlAgent.StepsQuery(id)).ConfigureAwait(true), await QueryAsync(SqlAgent.SchedulesQuery(id)).ConfigureAwait(true));
        SelectedStep = Job.Steps.FirstOrDefault();
        SelectedSchedule = Job.Schedules.FirstOrDefault();
        await LoadHistoryAsync().ConfigureAwait(true);
    }

    /// <summary>
    /// Makes a list of names the drop-downs offer hold <paramref name="items"/>, keeping the entries that stay: a
    /// drop-down whose entry vanished would clear the value it edits (a step's type, a job's operator) on a refresh.
    /// </summary>
    internal static void Sync<T>(ObservableCollection<T> list, IEnumerable<T> items)
    {
        var wanted = items.ToList();
        for (var i = list.Count - 1; i >= 0; i--)
        {
            if (!wanted.Contains(list[i]))
            {
                list.RemoveAt(i);
            }
        }

        for (var i = 0; i < wanted.Count; i++)
        {
            if (i >= list.Count || !EqualityComparer<T>.Default.Equals(list[i], wanted[i]))
            {
                list.Insert(i, wanted[i]);
            }
        }

        // Entries that came in another order are now behind the wanted ones.
        while (list.Count > wanted.Count)
        {
            list.RemoveAt(list.Count - 1);
        }
    }

    protected override async Task LoadAsync()
    {
        _jobs = [.. (await QueryAsync(SqlAgent.JobsQuery).ConfigureAwait(true)).Select(r => new JobListRow(SqlAgent.JobRow(r)))];
        ShowJobs();
        Sync(Categories, (await QueryAsync(SqlAgent.CategoriesQuery).ConfigureAwait(true)).Select(r => Text(r[0])));
        Sync(Subsystems, (await QueryAsync(SqlAgent.SubsystemsQuery).ConfigureAwait(true)).Select(r => Text(r[0])));
        Sync(Databases, (await QueryAsync("SELECT name FROM sys.databases ORDER BY name").ConfigureAwait(true)).Select(r => Text(r[0])));
        Sync(JobNames, _jobs.Select(j => j.Name).Prepend(string.Empty));
        Sync(CredentialNames, (await QueryAsync(SqlAgent.CredentialsQuery).ConfigureAwait(true)).Select(r => Text(r[0])));
        AllSchedules.Clear();
        foreach (var schedule in (await QueryAsync(SqlAgent.AllSchedulesQuery).ConfigureAwait(true)).Select(SqlAgent.Schedule))
        {
            AllSchedules.Add(schedule);
        }

        var operators = (await QueryAsync(SqlAgent.OperatorsQuery).ConfigureAwait(true)).Select(SqlAgent.Operator).ToList();
        Sync(OperatorNames, operators.Select(o => o.Name).Prepend(string.Empty));
        var keepOperator = SelectedOperator?.Name;
        Operators.Clear();
        foreach (var op in operators)
        {
            Operators.Add(op);
        }

        SelectedOperator = Operators.FirstOrDefault(o => o.Name == keepOperator);

        var notifications = await QueryAsync(SqlAgent.NotificationsQuery).ConfigureAwait(true);
        var keepAlert = SelectedAlert?.Name;
        Alerts.Clear();
        foreach (var row in await QueryAsync(SqlAgent.AlertsQuery).ConfigureAwait(true))
        {
            Alerts.Add(SqlAgent.Alert(row, operators.Select(o => o.Name), notifications));
        }

        SelectedAlert = Alerts.FirstOrDefault(a => a.Name == keepAlert);

        var grants = await QueryAsync(SqlAgent.ProxySubsystemsQuery).ConfigureAwait(true);
        var keepProxy = SelectedProxy?.Name;
        Proxies.Clear();
        foreach (var row in await QueryAsync(SqlAgent.ProxiesQuery).ConfigureAwait(true))
        {
            Proxies.Add(SqlAgent.Proxy(row, Subsystems, grants));
        }

        Sync(ProxyNames, Proxies.Select(p => p.Name).Prepend(string.Empty));
        SelectedProxy = Proxies.FirstOrDefault(p => p.Name == keepProxy);

        // The current logs first, then the archives of SQL Server's and the Agent's logs.
        LogChoices.Clear();
        LogChoices.Add(new LogChoice(Loc.Instance["Agent.Log.Server"], 1, 0));
        LogChoices.Add(new LogChoice(Loc.Instance["Agent.Log.Agent"], 2, 0));
        LogChoices.Add(new LogChoice(Loc.Instance["Agent.Log.History"], LogChoice.JobHistory, 0));
        LogChoices.Add(new LogChoice(Loc.Instance["Agent.Log.Mail"], LogChoice.Mail, 0));
        foreach (var (log, name) in new[] { (1, "Agent.Log.Server"), (2, "Agent.Log.Agent") })
        {
            foreach (var archive in (await QueryAsync(SqlAgent.LogArchivesQuery(log)).ConfigureAwait(true)).Select(r => (int)TSql.Number(r[0])!.Value).Where(a => a > 0).Order())
            {
                LogChoices.Add(new LogChoice(Loc.Instance.Format("Agent.Log.Archive", Loc.Instance[name], archive), log, archive));
            }
        }

        await LoadHistoryAsync().ConfigureAwait(true);
        Status = Loc.Instance.Format("Agent.Loaded", _jobs.Count);
    }

    [RelayCommand]
    public void NewJob()
    {
        SelectedJob = null;
        Job = new JobDefinition { Name = Loc.Instance["Agent.NewJob"] };
        Job.Steps.Add(new JobStep { Name = "1", Database = Source.Database is { Length: > 0 } database ? database : "master" });
        SelectedStep = Job.Steps[0];
        SelectedSchedule = null;
    }

    /// <summary>Puts a job made elsewhere (a script sent to a job) in the editor as a new job, ready to be saved.</summary>
    public void EditNewJob(JobDefinition job)
    {
        ArgumentNullException.ThrowIfNull(job);
        SelectedJob = null;
        Job = job;
        SelectedStep = job.Steps.FirstOrDefault();
        SelectedSchedule = null;
    }

    [RelayCommand]
    public Task SaveJob() => Job is not { } job ? Task.CompletedTask : TryAsync(async () =>
    {
        await QueryAsync(SqlAgent.SaveJob(job)).ConfigureAwait(true);
        await RefreshAsync().ConfigureAwait(true);
        SelectedJob = Jobs.FirstOrDefault(j => j.Name == job.Name);
    }, Loc.Instance.Format("Agent.Saved", job.Name));

    /// <summary>Opens the job's script in a console instead of running it.</summary>
    [RelayCommand]
    public void ScriptJob()
    {
        if (Job is { } job)
        {
            OpenConsole?.Invoke(SqlAgent.SaveJob(job));
        }
    }

    [RelayCommand]
    public async Task DeleteJob()
    {
        if (SelectedJob is not { } job || (Confirm is { } confirm && !await confirm(Loc.Instance["Agent.DeleteJob"], Loc.Instance.Format("Agent.DeleteConfirm", job.Name)).ConfigureAwait(true)))
        {
            return;
        }

        if (await TryAsync(() => QueryAsync(SqlAgent.DeleteJob(job.Row.Id))).ConfigureAwait(true))
        {
            Job = null;
            await RefreshAsync().ConfigureAwait(true);
        }
    }

    /// <summary>Starts the selected job (at the selected step when <paramref name="atStep"/>).</summary>
    [RelayCommand]
    public Task StartJob(bool atStep) => SelectedJob is not { } job ? Task.CompletedTask : TryAsync(async () =>
    {
        await QueryAsync(SqlAgent.StartJob(job.Row.Id, atStep ? SelectedStep?.Name : null)).ConfigureAwait(true);
        await RefreshAsync().ConfigureAwait(true);
    }, Loc.Instance.Format("Agent.Started", job.Name));

    [RelayCommand]
    public Task StopJob() => SelectedJob is not { } job ? Task.CompletedTask : TryAsync(async () =>
    {
        await QueryAsync(SqlAgent.StopJob(job.Row.Id)).ConfigureAwait(true);
        await RefreshAsync().ConfigureAwait(true);
    }, Loc.Instance.Format("Agent.Stopped", job.Name));

    /// <summary>Enables a disabled job or disables an enabled one.</summary>
    [RelayCommand]
    public Task ToggleJob() => SelectedJob is not { } job ? Task.CompletedTask : TryAsync(async () =>
    {
        await QueryAsync(SqlAgent.EnableJob(job.Row.Id, !job.Row.Enabled)).ConfigureAwait(true);
        await RefreshAsync().ConfigureAwait(true);
    });

    [RelayCommand]
    public async Task NewCategory()
    {
        if (AskText is not null && await AskText(Loc.Instance["Agent.NewCategory"], string.Empty).ConfigureAwait(true) is { Length: > 0 } name
            && await TryAsync(() => QueryAsync(SqlAgent.AddCategory(name))).ConfigureAwait(true))
        {
            Categories.Add(name);
            Job?.Category = name;
        }
    }

    [RelayCommand]
    public void AddStep()
    {
        if (Job is { } job)
        {
            var step = new JobStep { Name = (job.Steps.Count + 1).ToString(CultureInfo.InvariantCulture), Database = "master" };
            job.Steps.Add(step);
            SelectedStep = step;
        }
    }

    [RelayCommand]
    public void RemoveStep()
    {
        if (Job is { } job && SelectedStep is { } step)
        {
            job.Steps.Remove(step);
            SelectedStep = job.Steps.FirstOrDefault();
        }
    }

    /// <summary>Moves the selected step one place up (it runs earlier).</summary>
    [RelayCommand]
    public void MoveStepUp()
    {
        if (Job is { } job && SelectedStep is { } step && job.Steps.IndexOf(step) is > 0 and var index)
        {
            job.Steps.Move(index, index - 1);
            SelectedStep = step;
        }
    }

    /// <summary>A token picked to insert at the end of the selected step's command (then cleared).</summary>
    [ObservableProperty]
    public partial string? Token { get; set; }

    partial void OnTokenChanged(string? value)
    {
        if (value is not null && SelectedStep is { } step)
        {
            step.Command += SqlAgent.Token(value);
            Token = null;
        }
    }

    [RelayCommand]
    public void AddSchedule()
    {
        if (Job is { } job)
        {
            var schedule = new JobSchedule { Name = job.Name + " " + (job.Schedules.Count + 1).ToString(CultureInfo.InvariantCulture) };
            job.Schedules.Add(schedule);
            SelectedSchedule = schedule;
        }
    }

    /// <summary>Attaches the chosen shared schedule to the job.</summary>
    [RelayCommand]
    public void AttachSchedule()
    {
        if (Job is { } job && SharedSchedule is { } shared && job.Schedules.All(s => s.Id != shared.Id))
        {
            job.Schedules.Add(shared);
            SelectedSchedule = shared;
        }
    }

    [RelayCommand]
    public void RemoveSchedule()
    {
        if (Job is { } job && SelectedSchedule is { } schedule)
        {
            job.Schedules.Remove(schedule);
            SelectedSchedule = job.Schedules.FirstOrDefault();
        }
    }

    // ---- History -----------------------------------------------------------------------------------------------

    public ObservableCollection<JobHistoryListRow> History { get; } = [];

    /// <summary>Shows every job's history instead of the selected job's.</summary>
    [ObservableProperty]
    public partial bool AllHistory { get; set; }

    partial void OnAllHistoryChanged(bool value) => _ = TryAsync(LoadHistoryAsync);

    private async Task LoadHistoryAsync()
    {
        var job = AllHistory ? null : SelectedJob?.Row.Id;
        History.Clear();
        if (job is null && !AllHistory)
        {
            return;
        }

        foreach (var row in await QueryAsync(SqlAgent.HistoryQuery(job)).ConfigureAwait(true))
        {
            History.Add(new JobHistoryListRow(SqlAgent.HistoryRow(row)));
        }
    }

    [RelayCommand]
    public async Task ClearHistory()
    {
        var job = AllHistory ? null : SelectedJob?.Row.Id;
        if (Confirm is { } confirm && !await confirm(Loc.Instance["Agent.ClearHistory"], Loc.Instance["Agent.ClearConfirm"]).ConfigureAwait(true))
        {
            return;
        }

        await TryAsync(async () =>
        {
            await QueryAsync(SqlAgent.ClearHistory(job)).ConfigureAwait(true);
            await LoadHistoryAsync().ConfigureAwait(true);
        });
    }

    // ---- Alerts, operators, proxies ----------------------------------------------------------------------------

    public ObservableCollection<AgentAlert> Alerts { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAlert))]
    public partial AgentAlert? SelectedAlert { get; set; }

    public bool HasAlert => SelectedAlert is not null;

    [RelayCommand]
    public void NewAlert()
    {
        var alert = new AgentAlert { Name = Loc.Instance["Agent.NewAlert"] };
        foreach (var op in Operators)
        {
            alert.Notifications.Add(new AlertNotification(op.Name));
        }

        Alerts.Add(alert);
        SelectedAlert = alert;
    }

    [RelayCommand]
    public Task SaveAlert() => SelectedAlert is not { } alert ? Task.CompletedTask
        : TryAsync(async () =>
        {
            await QueryAsync(SqlAgent.SaveAlert(alert)).ConfigureAwait(true);
            await RefreshAsync().ConfigureAwait(true);
        }, Loc.Instance.Format("Agent.Saved", alert.Name));

    /// <summary>Opens the statements that save the selected alert in a console.</summary>
    [RelayCommand]
    public void ScriptAlert()
    {
        if (SelectedAlert is { } alert)
        {
            OpenConsole?.Invoke(SqlAgent.SaveAlert(alert));
        }
    }

    [RelayCommand]
    public Task DeleteAlert() => SelectedAlert is not { } alert ? Task.CompletedTask : Remove(alert.LoadedName, SqlAgent.DeleteAlert, () => Alerts.Remove(alert));

    public ObservableCollection<AgentOperator> Operators { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasOperator))]
    public partial AgentOperator? SelectedOperator { get; set; }

    public bool HasOperator => SelectedOperator is not null;

    [RelayCommand]
    public void NewOperator()
    {
        var op = new AgentOperator { Name = Loc.Instance["Agent.NewOperator"] };
        Operators.Add(op);
        SelectedOperator = op;
    }

    [RelayCommand]
    public Task SaveOperator() => SelectedOperator is not { } op ? Task.CompletedTask
        : TryAsync(async () =>
        {
            await QueryAsync(SqlAgent.SaveOperator(op)).ConfigureAwait(true);
            await RefreshAsync().ConfigureAwait(true);
        }, Loc.Instance.Format("Agent.Saved", op.Name));

    [RelayCommand]
    public Task DeleteOperator() => SelectedOperator is not { } op ? Task.CompletedTask : Remove(op.LoadedName, SqlAgent.DeleteOperator, () => Operators.Remove(op));

    public ObservableCollection<AgentProxy> Proxies { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProxy))]
    public partial AgentProxy? SelectedProxy { get; set; }

    public bool HasProxy => SelectedProxy is not null;

    [RelayCommand]
    public void NewProxy()
    {
        var proxy = new AgentProxy { Name = Loc.Instance["Agent.NewProxy"], Credential = CredentialNames.FirstOrDefault() ?? string.Empty };
        foreach (var subsystem in Subsystems.Where(s => s != "TSQL"))
        {
            proxy.Subsystems.Add(new SubsystemGrant(subsystem, false));
        }

        Proxies.Add(proxy);
        SelectedProxy = proxy;
    }

    [RelayCommand]
    public Task SaveProxy() => SelectedProxy is not { } proxy ? Task.CompletedTask
        : TryAsync(async () =>
        {
            await QueryAsync(SqlAgent.SaveProxy(proxy)).ConfigureAwait(true);
            await RefreshAsync().ConfigureAwait(true);
        }, Loc.Instance.Format("Agent.Saved", proxy.Name));

    [RelayCommand]
    public Task DeleteProxy() => SelectedProxy is not { } proxy ? Task.CompletedTask : Remove(proxy.LoadedName, SqlAgent.DeleteProxy, () => Proxies.Remove(proxy));

    /// <summary>Creates a credential (name, identity and secret asked in turn).</summary>
    [RelayCommand]
    public async Task NewCredential()
    {
        if (AskText is null || await AskText(Loc.Instance["Agent.CredentialName"], string.Empty).ConfigureAwait(true) is not { Length: > 0 } name
            || await AskText(Loc.Instance["Agent.CredentialIdentity"], string.Empty).ConfigureAwait(true) is not { Length: > 0 } identity
            || await AskText(Loc.Instance["Agent.CredentialSecret"], string.Empty).ConfigureAwait(true) is not { } secret)
        {
            return;
        }

        if (await TryAsync(() => QueryAsync(SqlAgent.CreateCredential(name, identity, secret))).ConfigureAwait(true))
        {
            await RefreshAsync().ConfigureAwait(true);
            SelectedProxy?.Credential = name;
        }
    }

    [ObservableProperty]
    public partial string? SelectedCredential { get; set; }

    [RelayCommand]
    public Task DropCredential() => SelectedCredential is not { Length: > 0 } name ? Task.CompletedTask
        : Delete(name, SqlAgent.DropCredential); // a credential in the list is on the server

    /// <summary>Deletes what exists on the server (after asking) or forgets what was never saved.</summary>
    private async Task Remove(string? loaded, Func<string, string> script, Action forget)
    {
        if (loaded is null)
        {
            forget();
            return;
        }

        await Delete(loaded, script).ConfigureAwait(true);
    }

    /// <summary>Deletes an object of the server, after asking.</summary>
    private async Task Delete(string loaded, Func<string, string> script)
    {
        if (Confirm is { } confirm && !await confirm(Loc.Instance["Agent.Delete"], Loc.Instance.Format("Agent.DeleteConfirm", loaded)).ConfigureAwait(true))
        {
            return;
        }

        if (await TryAsync(() => QueryAsync(script(loaded))).ConfigureAwait(true))
        {
            await RefreshAsync().ConfigureAwait(true);
        }
    }

    // ---- Logs --------------------------------------------------------------------------------------------------

    public ObservableCollection<LogChoice> LogChoices { get; } = [];

    [ObservableProperty]
    public partial LogChoice? SelectedLog { get; set; }

    [ObservableProperty]
    public partial string LogFilter { get; set; } = string.Empty;

    public ObservableCollection<LogEntry> LogEntries { get; } = [];

    partial void OnSelectedLogChanged(LogChoice? value)
    {
        if (value is not null)
        {
            _ = TryAsync(() => ReadLogAsync(value));
        }
    }

    partial void OnLogFilterChanged(string value) => ShowLog();

    private async Task ReadLogAsync(LogChoice log)
    {
        var source = log.Label;
        _log = log.Log switch
        {
            LogChoice.JobHistory => [.. (await QueryAsync(SqlAgent.HistoryQuery(null, 1000)).ConfigureAwait(true)).Select(SqlAgent.HistoryRow)
                .Select(h => new LogEntry(h.RunAt, source, $"{h.Job}: {h.Message}") { Detail = OutcomeText(h.Status) })],
            LogChoice.Mail => [.. (await QueryAsync(SqlAgent.MailLogQuery).ConfigureAwait(true)).Select(r => SqlAgent.LogLine(r, source))],
            _ => [.. (await QueryAsync(SqlAgent.ReadLogQuery(log.Log, log.Archive)).ConfigureAwait(true)).Select(r => SqlAgent.LogLine(r, source)).Reverse()],
        };
        ShowLog();
    }

    private void ShowLog()
    {
        LogEntries.Clear();
        foreach (var entry in _log.Where(e => LogFilter.Length == 0 || e.Text.Contains(LogFilter, StringComparison.CurrentCultureIgnoreCase)
            || e.Detail.Contains(LogFilter, StringComparison.CurrentCultureIgnoreCase)))
        {
            LogEntries.Add(entry);
        }
    }

    /// <summary>Starts a new log (SQL Server's or the Agent's, whichever is shown).</summary>
    [RelayCommand]
    public Task CycleLog() => SelectedLog is not { Log: 1 or 2 } log ? Task.CompletedTask : TryAsync(async () =>
    {
        await QueryAsync(log.Log == 1 ? SqlAgent.CycleServerLog : SqlAgent.CycleAgentLog).ConfigureAwait(true);
        await RefreshAsync().ConfigureAwait(true);
    }, Loc.Instance["Agent.Cycled"]);

    /// <summary>Saves the shown log lines to a CSV file.</summary>
    [RelayCommand]
    public Task ExportLog() => SaveTextAsync(Loc.Instance["Reports.Export"], "log.csv", () =>
        new TextTable(["time", "source", "detail", "text"], [.. LogEntries.Select(e => new[] { e.Time.ToString("s", CultureInfo.InvariantCulture), e.Source, e.Detail, e.Text })]).ToCsv());
}

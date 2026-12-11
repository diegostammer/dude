using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;

namespace Dude.Tools.SqlServer;

/// <summary>What a job step does next (sp_add_jobstep's on_success_action and on_fail_action).</summary>
public enum StepAction
{
    QuitWithSuccess = 1,
    QuitWithFailure = 2,
    NextStep = 3,
    GoToStep = 4,
}

/// <summary>When a job notifies, writes to the event log or deletes itself.</summary>
public enum NotifyLevel
{
    Never = 0,
    OnSuccess = 1,
    OnFailure = 2,
    OnCompletion = 3,
}

/// <summary>How often a schedule fires (sysschedules.freq_type).</summary>
public enum ScheduleFrequency
{
    Once = 1,
    Daily = 4,
    Weekly = 8,
    Monthly = 16,
    MonthlyRelative = 32,
    AgentStart = 64,
    Idle = 128,
}

/// <summary>How often a schedule repeats within its day (sysschedules.freq_subday_type).</summary>
public enum SubdayUnit
{
    AtTime = 1,
    Seconds = 2,
    Minutes = 4,
    Hours = 8,
}

/// <summary>What an alert fires on.</summary>
public enum AlertKind
{
    /// <summary>An error number or a severity, optionally in a database and with a word of the message.</summary>
    Event,

    /// <summary>A performance counter crossing a threshold.</summary>
    Performance,

    /// <summary>A WMI event: a WQL query on a WMI namespace (SQL Server on Windows).</summary>
    Wmi,
}

/// <summary>Days of the week as SQL Server Agent masks them (Sunday 1, Monday 2, … Saturday 64).</summary>
public abstract class WeekDays : Observable
{
    /// <summary>The mask of the chosen days.</summary>
    protected abstract int Days { get; set; }

    private bool Day(int bit) => (Days & bit) != 0;

    private void Day(int bit, bool on, string name)
    {
        var days = on ? Days | bit : Days & ~bit;
        if (days != Days)
        {
            Days = days;
            Changed(name);
        }
    }

    public bool Sunday { get => Day(1); set => Day(1, value, nameof(Sunday)); }

    public bool Monday { get => Day(2); set => Day(2, value, nameof(Monday)); }

    public bool Tuesday { get => Day(4); set => Day(4, value, nameof(Tuesday)); }

    public bool Wednesday { get => Day(8); set => Day(8, value, nameof(Wednesday)); }

    public bool Thursday { get => Day(16); set => Day(16, value, nameof(Thursday)); }

    public bool Friday { get => Day(32); set => Day(32, value, nameof(Friday)); }

    public bool Saturday { get => Day(64); set => Day(64, value, nameof(Saturday)); }
}

/// <summary>A job as the job list and the job activity monitor show it.</summary>
public sealed record AgentJobRow(Guid Id, string Name, bool Enabled)
{
    public string? Category { get; init; }

    public string? Owner { get; init; }

    public string? Description { get; init; }

    /// <summary>The job is running now (started in the Agent's current session and not stopped).</summary>
    public bool Running { get; init; }

    /// <summary>The step it runs now, or last ran.</summary>
    public int? CurrentStep { get; init; }

    /// <summary>The last run's outcome (sysjobhistory.run_status of the job outcome row).</summary>
    public int? LastOutcome { get; init; }

    public DateTime? LastRun { get; init; }

    public DateTime? NextRun { get; init; }
}

/// <summary>A row of job history: the job outcome (step 0) or a step's run.</summary>
public sealed record JobHistoryRow(long Instance, int Step, string StepName, int Status, DateTime RunAt, TimeSpan Duration, string Message)
{
    public string Job { get; init; } = string.Empty;

    public int Retries { get; init; }
}

/// <summary>A step of a job.</summary>
public sealed class JobStep : Observable
{
    private string _name = string.Empty;
    private string _subsystem = "TSQL";
    private string _command = string.Empty;
    private string? _database;
    private StepAction _onSuccess = StepAction.QuitWithSuccess;
    private int _onSuccessStep;
    private StepAction _onFailure = StepAction.QuitWithFailure;
    private int _onFailureStep;
    private int _retryAttempts;
    private int _retryInterval;
    private string? _outputFile;
    private bool _appendOutput;
    private bool _logToTable;
    private bool _outputToHistory;
    private string? _proxy;

    private string? _server;
    private SsisPackageSource _packageSource;
    private string _packagePath = string.Empty;
    private string _environment = string.Empty;
    private string _parameters = string.Empty;
    private bool _use32Bit;
    private bool _loading;

    public string Name { get => _name; set => Set(ref _name, value); }

    /// <summary>The subsystem: TSQL, CmdExec, PowerShell, SSIS, ANALYSISCOMMAND, ANALYSISQUERY, …</summary>
    public string Subsystem
    {
        get => _subsystem;
        set
        {
            if (Set(ref _subsystem, value))
            {
                Changed(nameof(IsTsql));
                Changed(nameof(IsSsis));
                Changed(nameof(IsAnalysis));
                Package();
            }
        }
    }

    public bool IsTsql => Subsystem == "TSQL";

    /// <summary>An Integration Services package step: its command is built from the package fields.</summary>
    public bool IsSsis => Subsystem == SsisStep.Subsystem;

    /// <summary>An Analysis Services command (XMLA) or query (MDX) step: it names the Analysis Services server and database.</summary>
    public bool IsAnalysis => SsisStep.IsAnalysis(Subsystem);

    public string Command { get => _command; set => Set(ref _command, value); }

    /// <summary>The database a T-SQL step runs in, or the Analysis Services database of an Analysis Services step.</summary>
    public string? Database { get => _database; set => Set(ref _database, value); }

    /// <summary>The server of an Analysis Services step, or of the catalog or msdb an Integration Services package is in.</summary>
    public string? Server { get => _server; set => Package(Set(ref _server, value)); }

    public SsisPackageSource PackageSource
    {
        get => _packageSource;
        set
        {
            if (Set(ref _packageSource, value))
            {
                Changed(nameof(IsCatalogPackage));
                Package();
            }
        }
    }

    /// <summary>The package is in the SSIS catalog: an environment and parameter values apply.</summary>
    public bool IsCatalogPackage => PackageSource == SsisPackageSource.Catalog;

    /// <summary>\SSISDB\folder\project\package.dtsx, the msdb package path, or the .dtsx file.</summary>
    public string PackagePath { get => _packagePath; set => Package(Set(ref _packagePath, value)); }

    /// <summary>The catalog environment reference (its number), empty for none.</summary>
    public string EnvironmentReference { get => _environment; set => Package(Set(ref _environment, value)); }

    /// <summary>Parameter values, one "name=value" a line.</summary>
    public string PackageParameters { get => _parameters; set => Package(Set(ref _parameters, value)); }

    /// <summary>Runs the package in the 32-bit runtime.</summary>
    public bool Use32Bit { get => _use32Bit; set => Package(Set(ref _use32Bit, value)); }

    /// <summary>Writes the command of an Integration Services step from its package fields.</summary>
    private void Package(bool changed = true)
    {
        if (changed && IsSsis && !_loading)
        {
            Command = SsisStep.Command(new SsisPackage
            {
                Source = PackageSource,
                Server = Server ?? string.Empty,
                Path = PackagePath,
                Environment = int.TryParse(EnvironmentReference, NumberStyles.Integer, CultureInfo.InvariantCulture, out var environment) ? environment : null,
                Parameters = SsisStep.ParameterLines(PackageParameters),
                X86 = Use32Bit,
            });
        }
    }

    /// <summary>Sets what a loaded step runs; an Integration Services step's package fields are read from its command.</summary>
    public void Load(string subsystem, string command, string? server)
    {
        _loading = true;
        try
        {
            Subsystem = subsystem;
            Command = command;
            Server = server;
            if (!IsSsis)
            {
                return;
            }

            var package = SsisStep.Parse(command);
            PackageSource = package.Source;
            Server = package.Server;
            PackagePath = package.Path;
            EnvironmentReference = package.Environment?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
            PackageParameters = string.Join("\n", package.Parameters.Select(p => $"{p.Key}={p.Value}"));
            Use32Bit = package.X86;
        }
        finally
        {
            _loading = false;
        }
    }

    public StepAction OnSuccess { get => _onSuccess; set => Set(ref _onSuccess, value); }

    /// <summary>The step to go to on success (with <see cref="StepAction.GoToStep"/>).</summary>
    public int OnSuccessStep { get => _onSuccessStep; set => Set(ref _onSuccessStep, value); }

    public StepAction OnFailure { get => _onFailure; set => Set(ref _onFailure, value); }

    public int OnFailureStep { get => _onFailureStep; set => Set(ref _onFailureStep, value); }

    public int RetryAttempts { get => _retryAttempts; set => Set(ref _retryAttempts, value); }

    /// <summary>Minutes between retries.</summary>
    public int RetryInterval { get => _retryInterval; set => Set(ref _retryInterval, value); }

    /// <summary>A file on the server the step's output goes to.</summary>
    public string? OutputFile { get => _outputFile; set => Set(ref _outputFile, value); }

    /// <summary>Appends to the output file and to the log table instead of overwriting them.</summary>
    public bool AppendOutput { get => _appendOutput; set => Set(ref _appendOutput, value); }

    /// <summary>Writes the step's output to msdb's step log table.</summary>
    public bool LogToTable { get => _logToTable; set => Set(ref _logToTable, value); }

    /// <summary>Includes the step's output in the job history.</summary>
    public bool OutputToHistory { get => _outputToHistory; set => Set(ref _outputToHistory, value); }

    /// <summary>The proxy the step runs as (other subsystems than T-SQL); null runs as the Agent's account.</summary>
    public string? Proxy { get => _proxy; set => Set(ref _proxy, value); }

    /// <summary>The flags of sp_add_jobstep for the output options.</summary>
    public int Flags => (AppendOutput ? 2 : 0) | (OutputToHistory ? 4 : 0) | (LogToTable ? (AppendOutput ? 16 : 8) : 0);

    /// <summary>Sets the output options from sp_add_jobstep flags.</summary>
    public void SetFlags(int flags)
    {
        AppendOutput = (flags & (2 | 16)) != 0;
        OutputToHistory = (flags & 4) != 0;
        LogToTable = (flags & (8 | 16)) != 0;
    }

    public override string ToString() => Name;
}

/// <summary>A schedule of a job (it may be shared with other jobs).</summary>
public sealed class JobSchedule : WeekDays
{
    private string _name = string.Empty;
    private bool _enabled = true;
    private ScheduleFrequency _frequency = ScheduleFrequency.Daily;
    private int _interval = 1;
    private int _relative = 1;
    private int _recurrence = 1;
    private SubdayUnit _subdayUnit = SubdayUnit.AtTime;
    private int _subdayInterval;
    private DateTime _startDate = DateTime.Today;
    private DateTime? _endDate;
    private TimeSpan _startTime;
    private TimeSpan _endTime = new(23, 59, 59);
    private int _weekDays = 2;

    /// <summary>The schedule's id once it exists.</summary>
    public int? Id { get; set; }

    /// <summary>How many jobs use the schedule.</summary>
    public int Jobs { get; set; }

    /// <summary>The schedule as loaded (to tell whether it changed).</summary>
    public string? Loaded { get; set; }

    public string Name { get => _name; set => Set(ref _name, value); }

    public bool Enabled { get => _enabled; set => Set(ref _enabled, value); }

    public ScheduleFrequency Frequency { get => _frequency; set => Set(ref _frequency, value); }

    /// <summary>Every how many days (daily), the day of the month (monthly) or the kind of day (monthly relative: 1 Sunday … 7 Saturday, 8 day, 9 weekday, 10 weekend day).</summary>
    public int Interval { get => _interval; set => Set(ref _interval, value); }

    /// <summary>Which occurrence of the day in a relative monthly schedule (1 first, 2 second, 4 third, 8 fourth, 16 last).</summary>
    public int Relative { get => _relative; set => Set(ref _relative, value); }

    /// <summary>Every how many weeks or months.</summary>
    public int Recurrence { get => _recurrence; set => Set(ref _recurrence, value); }

    public SubdayUnit SubdayUnit { get => _subdayUnit; set => Set(ref _subdayUnit, value); }

    public int SubdayInterval { get => _subdayInterval; set => Set(ref _subdayInterval, value); }

    public DateTime StartDate { get => _startDate; set => Set(ref _startDate, value); }

    public DateTime? EndDate { get => _endDate; set => Set(ref _endDate, value); }

    public TimeSpan StartTime { get => _startTime; set => Set(ref _startTime, value); }

    public TimeSpan EndTime { get => _endTime; set => Set(ref _endTime, value); }

    protected override int Days { get => _weekDays; set => _weekDays = value; }

    /// <summary>The value of freq_interval for the frequency.</summary>
    public int FrequencyInterval => Frequency switch
    {
        ScheduleFrequency.Weekly => _weekDays,
        ScheduleFrequency.Daily or ScheduleFrequency.Monthly or ScheduleFrequency.MonthlyRelative => Interval,
        _ => 0,
    };

    /// <summary>Everything that defines the schedule, to compare with what was loaded.</summary>
    public string Signature => string.Join('|', Name, Enabled, Frequency, FrequencyInterval, Relative, Recurrence, SubdayUnit, SubdayInterval,
        SqlAgent.Date(StartDate), SqlAgent.Date(EndDate), SqlAgent.Time(StartTime), SqlAgent.Time(EndTime));

    /// <summary>The arguments of sp_add_schedule and sp_update_schedule.</summary>
    internal string Arguments(string nameParameter)
    {
        var recurring = Frequency is ScheduleFrequency.Daily or ScheduleFrequency.Weekly or ScheduleFrequency.Monthly or ScheduleFrequency.MonthlyRelative;
        var text = new StringBuilder();
        text.Append(CultureInfo.InvariantCulture, $"{nameParameter}={TSql.Literal(Name)}, @enabled={(Enabled ? 1 : 0)}, @freq_type={(int)Frequency}");
        text.Append(CultureInfo.InvariantCulture, $", @freq_interval={FrequencyInterval}");
        if (recurring)
        {
            text.Append(CultureInfo.InvariantCulture, $", @freq_subday_type={(int)SubdayUnit}, @freq_subday_interval={(SubdayUnit == SubdayUnit.AtTime ? 0 : SubdayInterval)}");
        }

        if (Frequency == ScheduleFrequency.MonthlyRelative)
        {
            text.Append(CultureInfo.InvariantCulture, $", @freq_relative_interval={Relative}");
        }

        if (Frequency is ScheduleFrequency.Weekly or ScheduleFrequency.Monthly or ScheduleFrequency.MonthlyRelative)
        {
            text.Append(CultureInfo.InvariantCulture, $", @freq_recurrence_factor={Recurrence}");
        }

        text.Append(CultureInfo.InvariantCulture, $", @active_start_date={SqlAgent.Date(StartDate)}, @active_end_date={SqlAgent.Date(EndDate)}");
        text.Append(CultureInfo.InvariantCulture, $", @active_start_time={SqlAgent.Time(StartTime)}, @active_end_time={SqlAgent.Time(EndTime)}");
        return text.ToString();
    }

    public override string ToString() => Name;
}

/// <summary>A job: its properties, steps, schedules and notifications.</summary>
public sealed class JobDefinition : Observable
{
    private string _name = string.Empty;
    private string _description = string.Empty;
    private string? _category;
    private string? _owner;
    private bool _enabled = true;
    private int _startStep = 1;
    private string? _emailOperator;
    private NotifyLevel _emailLevel;
    private string? _pageOperator;
    private NotifyLevel _pageLevel;
    private string? _netSendOperator;
    private NotifyLevel _netSendLevel;
    private NotifyLevel _eventLogLevel = NotifyLevel.OnFailure;
    private NotifyLevel _deleteLevel;

    /// <summary>The job's id once it exists.</summary>
    public Guid? Id { get; set; }

    /// <summary>The job's name when it was loaded.</summary>
    public string? LoadedName { get; set; }

    public string Name { get => _name; set => Set(ref _name, value); }

    public string Description { get => _description; set => Set(ref _description, value); }

    public string? Category { get => _category; set => Set(ref _category, value); }

    /// <summary>The login that owns the job (null: whoever creates it).</summary>
    public string? Owner { get => _owner; set => Set(ref _owner, value); }

    public bool Enabled { get => _enabled; set => Set(ref _enabled, value); }

    /// <summary>The step a run starts with.</summary>
    public int StartStep { get => _startStep; set => Set(ref _startStep, value); }

    public string? EmailOperator { get => _emailOperator; set => Set(ref _emailOperator, value); }

    public NotifyLevel EmailLevel { get => _emailLevel; set => Set(ref _emailLevel, value); }

    public string? PageOperator { get => _pageOperator; set => Set(ref _pageOperator, value); }

    public NotifyLevel PageLevel { get => _pageLevel; set => Set(ref _pageLevel, value); }

    public string? NetSendOperator { get => _netSendOperator; set => Set(ref _netSendOperator, value); }

    public NotifyLevel NetSendLevel { get => _netSendLevel; set => Set(ref _netSendLevel, value); }

    /// <summary>When the job writes to the server's event log.</summary>
    public NotifyLevel EventLogLevel { get => _eventLogLevel; set => Set(ref _eventLogLevel, value); }

    /// <summary>When the job deletes itself.</summary>
    public NotifyLevel DeleteLevel { get => _deleteLevel; set => Set(ref _deleteLevel, value); }

    public ObservableCollection<JobStep> Steps { get; } = [];

    public ObservableCollection<JobSchedule> Schedules { get; } = [];

    /// <summary>The ids of the schedules the job had when loaded (those gone are detached on save).</summary>
    public List<int> LoadedSchedules { get; } = [];

    /// <summary>
    /// The target servers a multiserver job runs on (on a master server); empty for a job of this server. A new job is
    /// given its targets once its steps and schedules are there, so what they download is the whole job; a changed one is
    /// posted to them again.
    /// </summary>
    public List<string> TargetServers { get; } = [];
}

/// <summary>An operator notified of an alert, and how.</summary>
public sealed class AlertNotification : Observable
{
    private bool _email;
    private bool _pager;
    private bool _netSend;

    public AlertNotification(string op, int methods = 0)
    {
        Operator = op;
        Loaded = methods;
        _email = (methods & 1) != 0;
        _pager = (methods & 2) != 0;
        _netSend = (methods & 4) != 0;
    }

    public string Operator { get; }

    /// <summary>The methods when loaded (0: not notified).</summary>
    public int Loaded { get; set; }

    public bool Email { get => _email; set => Set(ref _email, value); }

    public bool Pager { get => _pager; set => Set(ref _pager, value); }

    public bool NetSend { get => _netSend; set => Set(ref _netSend, value); }

    /// <summary>The notification_method mask (1 e-mail, 2 pager, 4 net send).</summary>
    public int Methods => (Email ? 1 : 0) | (Pager ? 2 : 0) | (NetSend ? 4 : 0);
}

/// <summary>An alert: what it fires on and how it responds.</summary>
public sealed class AgentAlert : Observable
{
    private string _name = string.Empty;
    private bool _enabled = true;
    private AlertKind _kind;
    private int _messageId;
    private int _severity = 17;
    private string? _database;
    private string? _keyword;
    private string _counterObject = string.Empty;
    private string _counter = string.Empty;
    private string _instance = string.Empty;
    private string _comparator = ">";
    private string _value = "0";
    private string? _job;
    private int _delay;
    private bool _describeByEmail;
    private bool _describeByPager;
    private string _message = string.Empty;
    private string _wmiNamespace = DefaultWmiNamespace;
    private string _wmiQuery = string.Empty;

    /// <summary>The WMI namespace of the default instance's server events.</summary>
    public const string DefaultWmiNamespace = @"\\.\root\Microsoft\SqlServer\ServerEvents\MSSQLSERVER";

    /// <summary>The alert's name when it was loaded (null: a new alert).</summary>
    public string? LoadedName { get; set; }

    public string Name { get => _name; set => Set(ref _name, value); }

    public bool Enabled { get => _enabled; set => Set(ref _enabled, value); }

    public AlertKind Kind
    {
        get => _kind;
        set
        {
            if (Set(ref _kind, value))
            {
                Changed(nameof(IsWmi));
            }
        }
    }

    /// <summary>A WMI alert: its namespace and query are shown, not the event or counter fields.</summary>
    public bool IsWmi => Kind == AlertKind.Wmi;

    /// <summary>The error number it fires on (0: by severity).</summary>
    public int MessageId { get => _messageId; set => Set(ref _messageId, value); }

    public int Severity { get => _severity; set => Set(ref _severity, value); }

    public string? Database { get => _database; set => Set(ref _database, value); }

    /// <summary>A word the message must contain.</summary>
    public string? Keyword { get => _keyword; set => Set(ref _keyword, value); }

    /// <summary>The counter's object (e.g. "SQLServer:General Statistics").</summary>
    public string CounterObject { get => _counterObject; set => Set(ref _counterObject, value); }

    public string Counter { get => _counter; set => Set(ref _counter, value); }

    public string Instance { get => _instance; set => Set(ref _instance, value); }

    /// <summary>&gt;, &lt; or =.</summary>
    public string Comparator { get => _comparator; set => Set(ref _comparator, value); }

    public string Value { get => _value; set => Set(ref _value, value); }

    /// <summary>A job the alert runs.</summary>
    public string? Job { get => _job; set => Set(ref _job, value); }

    /// <summary>Seconds between two responses.</summary>
    public int Delay { get => _delay; set => Set(ref _delay, value); }

    public bool DescribeByEmail { get => _describeByEmail; set => Set(ref _describeByEmail, value); }

    public bool DescribeByPager { get => _describeByPager; set => Set(ref _describeByPager, value); }

    /// <summary>Extra text sent with notifications.</summary>
    public string Message { get => _message; set => Set(ref _message, value); }

    /// <summary>The WMI namespace a WMI alert queries.</summary>
    public string WmiNamespace { get => _wmiNamespace; set => Set(ref _wmiNamespace, value); }

    /// <summary>The WQL query of the events a WMI alert fires on.</summary>
    public string WmiQuery { get => _wmiQuery; set => Set(ref _wmiQuery, value); }

    public ObservableCollection<AlertNotification> Notifications { get; } = [];

    /// <summary>The performance condition as SQL Server writes it: object|counter|instance|comparator|value.</summary>
    public string Condition => string.Join('|', CounterObject, Counter, Instance, Comparator, Value);

    /// <summary>Sets the counter fields from a performance condition.</summary>
    public void SetCondition(string condition)
    {
        ArgumentNullException.ThrowIfNull(condition);
        var parts = condition.Split('|');
        if (parts.Length == 5)
        {
            (CounterObject, Counter, Instance, Comparator, Value) = (parts[0], parts[1], parts[2], parts[3], parts[4]);
        }
    }

    public override string ToString() => Name;
}

/// <summary>An operator: who is notified and when they are on duty for pages.</summary>
public sealed class AgentOperator : WeekDays
{
    private string _name = string.Empty;
    private bool _enabled = true;
    private string _email = string.Empty;
    private string _pager = string.Empty;
    private string _netSend = string.Empty;
    private int _pagerDays = 62;
    private TimeSpan _dutyStart = new(8, 0, 0);
    private TimeSpan _dutyEnd = new(18, 0, 0);

    /// <summary>The operator's name when it was loaded (null: a new operator).</summary>
    public string? LoadedName { get; set; }

    public string Name { get => _name; set => Set(ref _name, value); }

    public bool Enabled { get => _enabled; set => Set(ref _enabled, value); }

    public string Email { get => _email; set => Set(ref _email, value); }

    public string Pager { get => _pager; set => Set(ref _pager, value); }

    public string NetSend { get => _netSend; set => Set(ref _netSend, value); }

    /// <summary>When pages reach the operator (every day of <see cref="WeekDays"/>).</summary>
    public TimeSpan DutyStart { get => _dutyStart; set => Set(ref _dutyStart, value); }

    public TimeSpan DutyEnd { get => _dutyEnd; set => Set(ref _dutyEnd, value); }

    protected override int Days { get => _pagerDays; set => _pagerDays = value; }

    /// <summary>The pager_days mask.</summary>
    public int PagerDays => _pagerDays;

    public override string ToString() => Name;
}

/// <summary>A proxy: a credential the steps of some subsystems run as.</summary>
public sealed class AgentProxy : Observable
{
    private string _name = string.Empty;
    private string _credential = string.Empty;
    private bool _enabled = true;
    private string _description = string.Empty;

    /// <summary>The proxy's name when it was loaded (null: a new proxy).</summary>
    public string? LoadedName { get; set; }

    public string Name { get => _name; set => Set(ref _name, value); }

    public string Credential { get => _credential; set => Set(ref _credential, value); }

    public bool Enabled { get => _enabled; set => Set(ref _enabled, value); }

    public string Description { get => _description; set => Set(ref _description, value); }

    /// <summary>The subsystems the server offers, ticked when the proxy may run them.</summary>
    public ObservableCollection<SubsystemGrant> Subsystems { get; } = [];

    public override string ToString() => Name;
}

/// <summary>A subsystem granted to a proxy, or not.</summary>
public sealed class SubsystemGrant(string subsystem, bool granted) : Observable
{
    private bool _granted = granted;

    public string Subsystem { get; } = subsystem;

    public bool WasGranted { get; set; } = granted;

    public bool Granted { get => _granted; set => Set(ref _granted, value); }
}

/// <summary>A line of a log: SQL Server's or the Agent's error log, job history or Database Mail's log.</summary>
public sealed record LogEntry(DateTime Time, string Source, string Text)
{
    /// <summary>The severity or process the log notes (Agent error level, SQL Server process, mail event type).</summary>
    public string Detail { get; init; } = string.Empty;
}

/// <summary>
/// SQL Server Agent in T-SQL: the queries that read jobs, steps, schedules, history, alerts, operators, proxies and
/// logs from msdb, and the msdb procedures that create, change, run and delete them.
/// </summary>
public static class SqlAgent
{
    /// <summary>The tokens a job step can use (written with the ESCAPE_SQUOTE macro the Agent requires).</summary>
    public static IReadOnlyList<string> Tokens { get; } =
        ["SRVR", "INST", "MACH", "JOBID", "JOBNAME", "STEPID", "STEPCT", "DATE", "TIME", "STRTDT", "STRTTM", "SQLDIR", "WMI(property)"];

    /// <summary>A token as a step writes it.</summary>
    public static string Token(string name) => $"$(ESCAPE_SQUOTE({name}))";

    /// <summary>The Agent's yyyymmdd date (0 for none, 99991231 for no end date).</summary>
    public static int Date(DateTime? date) => date is { } d ? (d.Year * 10000) + (d.Month * 100) + d.Day : 99991231;

    /// <summary>The Agent's hhmmss time.</summary>
    public static int Time(TimeSpan time) => (time.Hours * 10000) + (time.Minutes * 100) + time.Seconds;

    /// <summary>A date and time from the Agent's yyyymmdd and hhmmss numbers (null for 0 or a bad date).</summary>
    public static DateTime? Moment(long? date, long? time)
    {
        if (date is not { } d || d < 19000101)
        {
            return null;
        }

        var t = time ?? 0;
        return DateTime.TryParseExact(
            string.Create(CultureInfo.InvariantCulture, $"{d:00000000}{t:000000}"), "yyyyMMddHHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var moment)
            ? moment : null;
    }

    /// <summary>A time of day from the Agent's hhmmss number.</summary>
    public static TimeSpan TimeOfDay(long? time)
    {
        var t = time ?? 0;
        return new TimeSpan((int)(t / 10000), (int)(t / 100 % 100), (int)(t % 100));
    }

    /// <summary>A duration from the Agent's hhmmss run_duration.</summary>
    public static TimeSpan Duration(long? duration)
    {
        var d = duration ?? 0;
        return new TimeSpan((int)(d / 10000), (int)(d / 100 % 100), (int)(d % 100));
    }

    private static string Id(Guid id) => "'" + id.ToString("D") + "'";

    /// <summary>The @new_name argument of a rename (the procedures refuse the name an object already has).</summary>
    private static string NewName(string loaded, string name) => loaded == name ? string.Empty : ", @new_name=" + TSql.Literal(name);

    // ---- Reading -----------------------------------------------------------------------------------------------

    /// <summary>
    /// Every job with its status, last outcome and next run. The step a running job is at comes from the Agent
    /// (xp_sqlagent_enum_jobs; a login that may not ask sees no step), and so does the next run of a job the Agent has
    /// not yet written to its activity (SQL Server 2017 writes it later).
    /// </summary>
    public const string JobsQuery = """
        DROP TABLE IF EXISTS #dude_jobs;
        CREATE TABLE #dude_jobs (job_id uniqueidentifier, last_run_date int, last_run_time int, next_run_date int, next_run_time int,
          next_run_schedule_id int, requested_to_run int, request_source int, request_source_id sysname NULL, running int,
          current_step int, current_retry_attempt int, job_state int);
        BEGIN TRY
          INSERT #dude_jobs EXEC master.dbo.xp_sqlagent_enum_jobs 1, N'';
        END TRY
        BEGIN CATCH
        END CATCH;
        SELECT j.job_id, j.name, j.enabled, c.name, SUSER_SNAME(j.owner_sid), j.description,
          CASE WHEN x.running = 1 OR (a.start_execution_date IS NOT NULL AND a.stop_execution_date IS NULL) THEN 1 ELSE 0 END,
          CASE WHEN x.running = 1 THEN x.current_step ELSE 0 END, h.run_status, h.run_date, h.run_time,
          COALESCE(a.next_scheduled_run_date, CASE WHEN x.next_run_date > 0 THEN msdb.dbo.agent_datetime(x.next_run_date, x.next_run_time) END)
        FROM msdb.dbo.sysjobs j
        LEFT JOIN #dude_jobs x ON x.job_id = j.job_id
        LEFT JOIN msdb.dbo.syscategories c ON c.category_id = j.category_id
        OUTER APPLY (SELECT TOP (1) ja.start_execution_date, ja.stop_execution_date, ja.last_executed_step_id, ja.next_scheduled_run_date FROM msdb.dbo.sysjobactivity ja
          WHERE ja.job_id = j.job_id AND ja.session_id = (SELECT MAX(session_id) FROM msdb.dbo.syssessions) ORDER BY ja.start_execution_date DESC) a
        OUTER APPLY (SELECT TOP (1) jh.run_status, jh.run_date, jh.run_time FROM msdb.dbo.sysjobhistory jh
          WHERE jh.job_id = j.job_id AND jh.step_id = 0 ORDER BY jh.instance_id DESC) h
        ORDER BY j.name;
        DROP TABLE #dude_jobs;
        """;

    public static AgentJobRow JobRow(object?[] r)
    {
        ArgumentNullException.ThrowIfNull(r);
        return new AgentJobRow((Guid)r[0]!, TSql.Text(r[1])!, TSql.Flag(r[2]))
        {
            Category = TSql.Text(r[3]),
            Owner = TSql.Text(r[4]),
            Description = TSql.Text(r[5]),
            Running = TSql.Flag(r[6]),
            CurrentStep = TSql.Number(r[7]) is > 0 and var step ? (int)step : null,
            LastOutcome = TSql.Number(r[8]) is { } outcome ? (int)outcome : null,
            LastRun = Moment(TSql.Number(r[9]), TSql.Number(r[10])),
            NextRun = TSql.Time(r[11]),
        };
    }

    /// <summary>A job's properties and notifications.</summary>
    public static string JobQuery(Guid id) => $"""
        SELECT j.name, j.description, c.name, SUSER_SNAME(j.owner_sid), j.enabled, j.start_step_id,
          oe.name, j.notify_level_email, op.name, j.notify_level_page, onet.name, j.notify_level_netsend, j.notify_level_eventlog, j.delete_level
        FROM msdb.dbo.sysjobs j
        LEFT JOIN msdb.dbo.syscategories c ON c.category_id = j.category_id
        LEFT JOIN msdb.dbo.sysoperators oe ON oe.id = j.notify_email_operator_id
        LEFT JOIN msdb.dbo.sysoperators op ON op.id = j.notify_page_operator_id
        LEFT JOIN msdb.dbo.sysoperators onet ON onet.id = j.notify_netsend_operator_id
        WHERE j.job_id = {Id(id)}
        """;

    /// <summary>A job's steps in order.</summary>
    public static string StepsQuery(Guid id) => $"""
        SELECT s.step_name, s.subsystem, s.command, s.database_name, s.on_success_action, s.on_success_step_id, s.on_fail_action,
          s.on_fail_step_id, s.retry_attempts, s.retry_interval, s.output_file_name, s.flags, p.name, s.server
        FROM msdb.dbo.sysjobsteps s LEFT JOIN msdb.dbo.sysproxies p ON p.proxy_id = s.proxy_id
        WHERE s.job_id = {Id(id)} ORDER BY s.step_id
        """;

    /// <summary>A job's schedules with how many jobs share each.</summary>
    public static string SchedulesQuery(Guid id) => $"""
        SELECT s.schedule_id, s.name, s.enabled, s.freq_type, s.freq_interval, s.freq_subday_type, s.freq_subday_interval,
          s.freq_relative_interval, s.freq_recurrence_factor, s.active_start_date, s.active_end_date, s.active_start_time, s.active_end_time,
          (SELECT COUNT(*) FROM msdb.dbo.sysjobschedules x WHERE x.schedule_id = s.schedule_id)
        FROM msdb.dbo.sysschedules s JOIN msdb.dbo.sysjobschedules js ON js.schedule_id = s.schedule_id
        WHERE js.job_id = {Id(id)} ORDER BY s.name
        """;

    /// <summary>Every schedule (to attach a shared one).</summary>
    public const string AllSchedulesQuery = """
        SELECT s.schedule_id, s.name, s.enabled, s.freq_type, s.freq_interval, s.freq_subday_type, s.freq_subday_interval,
          s.freq_relative_interval, s.freq_recurrence_factor, s.active_start_date, s.active_end_date, s.active_start_time, s.active_end_time,
          (SELECT COUNT(*) FROM msdb.dbo.sysjobschedules x WHERE x.schedule_id = s.schedule_id)
        FROM msdb.dbo.sysschedules s ORDER BY s.name
        """;

    /// <summary>Fills a job from the rows of <see cref="JobQuery"/>, <see cref="StepsQuery"/> and <see cref="SchedulesQuery"/>.</summary>
    public static JobDefinition Job(Guid id, object?[] job, IEnumerable<object?[]> steps, IEnumerable<object?[]> schedules)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(steps);
        ArgumentNullException.ThrowIfNull(schedules);
        var definition = new JobDefinition
        {
            Id = id,
            Name = TSql.Text(job[0])!,
            Description = TSql.Text(job[1]) ?? string.Empty,
            Category = TSql.Text(job[2]),
            Owner = TSql.Text(job[3]),
            Enabled = TSql.Flag(job[4]),
            StartStep = (int)(TSql.Number(job[5]) ?? 1),
            EmailOperator = TSql.Text(job[6]),
            EmailLevel = (NotifyLevel)(TSql.Number(job[7]) ?? 0),
            PageOperator = TSql.Text(job[8]),
            PageLevel = (NotifyLevel)(TSql.Number(job[9]) ?? 0),
            NetSendOperator = TSql.Text(job[10]),
            NetSendLevel = (NotifyLevel)(TSql.Number(job[11]) ?? 0),
            EventLogLevel = (NotifyLevel)(TSql.Number(job[12]) ?? 0),
            DeleteLevel = (NotifyLevel)(TSql.Number(job[13]) ?? 0),
        };
        definition.LoadedName = definition.Name;
        foreach (var r in steps)
        {
            var step = new JobStep
            {
                Name = TSql.Text(r[0])!,
                Database = TSql.Text(r[3]),
                OnSuccess = (StepAction)TSql.Number(r[4])!.Value,
                OnSuccessStep = (int)(TSql.Number(r[5]) ?? 0),
                OnFailure = (StepAction)TSql.Number(r[6])!.Value,
                OnFailureStep = (int)(TSql.Number(r[7]) ?? 0),
                RetryAttempts = (int)(TSql.Number(r[8]) ?? 0),
                RetryInterval = (int)(TSql.Number(r[9]) ?? 0),
                OutputFile = TSql.Text(r[10]),
                Proxy = TSql.Text(r[12]),
            };
            step.Load(TSql.Text(r[1])!, TSql.Text(r[2]) ?? string.Empty, TSql.Text(r[13]));
            step.SetFlags((int)(TSql.Number(r[11]) ?? 0));
            definition.Steps.Add(step);
        }

        foreach (var r in schedules)
        {
            var schedule = Schedule(r);
            definition.Schedules.Add(schedule);
            definition.LoadedSchedules.Add(schedule.Id!.Value);
        }

        return definition;
    }

    /// <summary>A schedule from a row of <see cref="SchedulesQuery"/> or <see cref="AllSchedulesQuery"/>.</summary>
    public static JobSchedule Schedule(object?[] r)
    {
        ArgumentNullException.ThrowIfNull(r);
        var frequency = (ScheduleFrequency)TSql.Number(r[3])!.Value;
        var interval = (int)(TSql.Number(r[4]) ?? 0);
        var schedule = new JobSchedule
        {
            Id = (int)TSql.Number(r[0])!.Value,
            Name = TSql.Text(r[1])!,
            Enabled = TSql.Flag(r[2]),
            Frequency = frequency,
            SubdayUnit = TSql.Number(r[5]) is > 0 and var unit ? (SubdayUnit)unit : SubdayUnit.AtTime,
            SubdayInterval = (int)(TSql.Number(r[6]) ?? 0),
            Relative = TSql.Number(r[7]) is > 0 and var relative ? (int)relative : 1,
            Recurrence = TSql.Number(r[8]) is > 0 and var recurrence ? (int)recurrence : 1,
            StartDate = Moment(TSql.Number(r[9]), 0) ?? DateTime.Today,
            EndDate = TSql.Number(r[10]) is 99991231 ? null : Moment(TSql.Number(r[10]), 0),
            StartTime = TimeOfDay(TSql.Number(r[11])),
            EndTime = TimeOfDay(TSql.Number(r[12])),
            Jobs = (int)(TSql.Number(r[13]) ?? 0),
        };
        if (frequency == ScheduleFrequency.Weekly)
        {
            schedule.Sunday = (interval & 1) != 0;
            schedule.Monday = (interval & 2) != 0;
            schedule.Tuesday = (interval & 4) != 0;
            schedule.Wednesday = (interval & 8) != 0;
            schedule.Thursday = (interval & 16) != 0;
            schedule.Friday = (interval & 32) != 0;
            schedule.Saturday = (interval & 64) != 0;
        }
        else
        {
            schedule.Interval = Math.Max(1, interval);
        }

        schedule.Loaded = schedule.Signature;
        return schedule;
    }

    /// <summary>A job's history (or every job's), newest first.</summary>
    public static string HistoryQuery(Guid? job, int top = 500) => string.Create(CultureInfo.InvariantCulture, $"""
        SELECT TOP ({top}) h.instance_id, h.step_id, h.step_name, h.run_status, h.run_date, h.run_time, h.run_duration, h.message, h.retries_attempted, j.name
        FROM msdb.dbo.sysjobhistory h JOIN msdb.dbo.sysjobs j ON j.job_id = h.job_id
        {(job is { } id ? "WHERE h.job_id = " + Id(id) : string.Empty)}
        ORDER BY h.instance_id DESC
        """);

    public static JobHistoryRow HistoryRow(object?[] r)
    {
        ArgumentNullException.ThrowIfNull(r);
        return new JobHistoryRow(TSql.Number(r[0])!.Value, (int)TSql.Number(r[1])!.Value, TSql.Text(r[2]) ?? string.Empty, (int)TSql.Number(r[3])!.Value,
            Moment(TSql.Number(r[4]), TSql.Number(r[5])) ?? DateTime.MinValue, Duration(TSql.Number(r[6])), TSql.Text(r[7]) ?? string.Empty)
        {
            Retries = (int)(TSql.Number(r[8]) ?? 0),
            Job = TSql.Text(r[9]) ?? string.Empty,
        };
    }

    /// <summary>The job categories.</summary>
    public const string CategoriesQuery = "SELECT name FROM msdb.dbo.syscategories WHERE category_class = 1 ORDER BY name";

    /// <summary>The subsystems the server's Agent offers.</summary>
    public const string SubsystemsQuery = "SELECT subsystem FROM msdb.dbo.syssubsystems ORDER BY subsystem_id";

    /// <summary>Every operator.</summary>
    public const string OperatorsQuery = """
        SELECT name, enabled, email_address, pager_address, netsend_address, pager_days, weekday_pager_start_time, weekday_pager_end_time
        FROM msdb.dbo.sysoperators ORDER BY name
        """;

    public static AgentOperator Operator(object?[] r)
    {
        ArgumentNullException.ThrowIfNull(r);
        var days = (int)(TSql.Number(r[5]) ?? 0);
        var op = new AgentOperator
        {
            Name = TSql.Text(r[0])!,
            Enabled = TSql.Flag(r[1]),
            Email = TSql.Text(r[2]) ?? string.Empty,
            Pager = TSql.Text(r[3]) ?? string.Empty,
            NetSend = TSql.Text(r[4]) ?? string.Empty,
            Sunday = (days & 1) != 0,
            Monday = (days & 2) != 0,
            Tuesday = (days & 4) != 0,
            Wednesday = (days & 8) != 0,
            Thursday = (days & 16) != 0,
            Friday = (days & 32) != 0,
            Saturday = (days & 64) != 0,
            DutyStart = TimeOfDay(TSql.Number(r[6])),
            DutyEnd = TimeOfDay(TSql.Number(r[7])),
        };
        op.LoadedName = op.Name;
        return op;
    }

    /// <summary>Every alert with the job it runs.</summary>
    public const string AlertsQuery = """
        SELECT a.name, a.enabled, a.message_id, a.severity, CASE WHEN a.event_id = 8 THEN NULL ELSE a.database_name END, a.event_description_keyword,
          CASE WHEN a.event_id = 8 THEN NULL ELSE a.performance_condition END,
          CASE WHEN a.event_id = 8 THEN a.database_name END, CASE WHEN a.event_id = 8 THEN a.performance_condition END, j.name, a.delay_between_responses, a.include_event_description, a.notification_message
        FROM msdb.dbo.sysalerts a LEFT JOIN msdb.dbo.sysjobs j ON j.job_id = a.job_id ORDER BY a.name
        """;

    /// <summary>Who each alert notifies, and how.</summary>
    public const string NotificationsQuery = """
        SELECT a.name, o.name, n.notification_method FROM msdb.dbo.sysnotifications n
        JOIN msdb.dbo.sysalerts a ON a.id = n.alert_id JOIN msdb.dbo.sysoperators o ON o.id = n.operator_id
        """;

    /// <summary>An alert from a row of <see cref="AlertsQuery"/>, with every operator listed and those it notifies ticked.</summary>
    public static AgentAlert Alert(object?[] r, IEnumerable<string> operators, IEnumerable<object?[]> notifications)
    {
        ArgumentNullException.ThrowIfNull(r);
        ArgumentNullException.ThrowIfNull(operators);
        ArgumentNullException.ThrowIfNull(notifications);
        var include = (int)(TSql.Number(r[11]) ?? 0);
        var alert = new AgentAlert
        {
            Name = TSql.Text(r[0])!,
            Enabled = TSql.Flag(r[1]),
            MessageId = (int)(TSql.Number(r[2]) ?? 0),
            Severity = (int)(TSql.Number(r[3]) ?? 0),
            Database = TSql.Text(r[4]),
            Keyword = TSql.Text(r[5]),
            Job = TSql.Text(r[9]),
            Delay = (int)(TSql.Number(r[10]) ?? 0),
            DescribeByEmail = (include & 1) != 0,
            DescribeByPager = (include & 2) != 0,
            Message = TSql.Text(r[12]) ?? string.Empty,
        };
        alert.LoadedName = alert.Name;
        if (TSql.Text(r[6]) is { Length: > 0 } condition)
        {
            alert.Kind = AlertKind.Performance;
            alert.SetCondition(condition);
        }
        else if (TSql.Text(r[8]) is { Length: > 0 } query)
        {
            alert.Kind = AlertKind.Wmi;
            alert.WmiNamespace = TSql.Text(r[7]) ?? string.Empty;
            alert.WmiQuery = query;
        }

        var methods = notifications.Where(n => TSql.Text(n[0]) == alert.Name).ToDictionary(n => TSql.Text(n[1])!, n => (int)(TSql.Number(n[2]) ?? 0), StringComparer.Ordinal);
        foreach (var op in operators)
        {
            alert.Notifications.Add(new AlertNotification(op, methods.GetValueOrDefault(op)));
        }

        return alert;
    }

    /// <summary>Every proxy with its credential.</summary>
    public const string ProxiesQuery = """
        SELECT p.name, c.name, p.enabled, p.description FROM msdb.dbo.sysproxies p LEFT JOIN sys.credentials c ON c.credential_id = p.credential_id ORDER BY p.name
        """;

    /// <summary>The subsystems each proxy may run.</summary>
    public const string ProxySubsystemsQuery = """
        SELECT p.name, s.subsystem FROM msdb.dbo.sysproxysubsystem ps JOIN msdb.dbo.sysproxies p ON p.proxy_id = ps.proxy_id
        JOIN msdb.dbo.syssubsystems s ON s.subsystem_id = ps.subsystem_id
        """;

    /// <summary>A proxy from a row of <see cref="ProxiesQuery"/>, with the subsystems the server offers (except T-SQL) ticked where granted.</summary>
    public static AgentProxy Proxy(object?[] r, IEnumerable<string> subsystems, IEnumerable<object?[]> grants)
    {
        ArgumentNullException.ThrowIfNull(r);
        ArgumentNullException.ThrowIfNull(subsystems);
        ArgumentNullException.ThrowIfNull(grants);
        var proxy = new AgentProxy
        {
            Name = TSql.Text(r[0])!,
            Credential = TSql.Text(r[1]) ?? string.Empty,
            Enabled = TSql.Flag(r[2]),
            Description = TSql.Text(r[3]) ?? string.Empty,
        };
        proxy.LoadedName = proxy.Name;
        var granted = grants.Where(g => TSql.Text(g[0]) == proxy.Name).Select(g => TSql.Text(g[1])!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var subsystem in subsystems.Where(s => s != "TSQL"))
        {
            proxy.Subsystems.Add(new SubsystemGrant(subsystem, granted.Contains(subsystem)));
        }

        return proxy;
    }

    /// <summary>The server's credentials.</summary>
    public const string CredentialsQuery = "SELECT name, credential_identity FROM sys.credentials ORDER BY name";

    /// <summary>The archives of a log (1 SQL Server's error log, 2 the Agent's).</summary>
    public static string LogArchivesQuery(int log) => string.Create(CultureInfo.InvariantCulture, $"EXEC master.dbo.xp_enumerrorlogs {log}");

    /// <summary>An archive of a log (0 the current one).</summary>
    public static string ReadLogQuery(int log, int archive) => string.Create(CultureInfo.InvariantCulture, $"EXEC master.dbo.xp_readerrorlog {archive}, {log}");

    /// <summary>Database Mail's log.</summary>
    public const string MailLogQuery = "SELECT TOP (1000) log_date, event_type, description FROM msdb.dbo.sysmail_event_log ORDER BY log_id DESC";

    /// <summary>A line of SQL Server's or the Agent's error log (date, process or level, text).</summary>
    public static LogEntry LogLine(object?[] r, string source)
    {
        ArgumentNullException.ThrowIfNull(r);
        return new LogEntry(TSql.Time(r[0]) ?? DateTime.MinValue, source, TSql.Text(r[2]) ?? string.Empty) { Detail = TSql.Text(r[1]) ?? string.Empty };
    }

    // ---- Changing ----------------------------------------------------------------------------------------------

    /// <summary>
    /// Creates the job (no id yet) or changes it: its properties and notifications, its steps (written again in order),
    /// its schedules (new ones added, changed ones updated, shared ones attached, removed ones detached and deleted when
    /// no other job uses them), and the start step. One batch, so the job's id stays in a variable.
    /// </summary>
    public static string SaveJob(JobDefinition job)
    {
        ArgumentNullException.ThrowIfNull(job);
        var text = new StringBuilder();
        text.AppendLine("DECLARE @job uniqueidentifier, @schedule int;");
        var owner = job.Owner is { Length: > 0 } login ? ", @owner_login_name=" + TSql.Literal(login) : string.Empty;
        var notify = string.Create(CultureInfo.InvariantCulture,
            $"@enabled={(job.Enabled ? 1 : 0)}, @description={TSql.Literal(job.Description)}, @category_name={TSql.Literal(job.Category ?? (job.TargetServers.Count > 0 ? "[Uncategorized (Multi-Server)]" : "[Uncategorized (Local)]"))}{owner}, @notify_level_eventlog={(int)job.EventLogLevel}, @notify_level_email={(int)job.EmailLevel}, @notify_email_operator_name={TSql.Literal(job.EmailOperator ?? string.Empty)}, @notify_level_page={(int)job.PageLevel}, @notify_page_operator_name={TSql.Literal(job.PageOperator ?? string.Empty)}, @notify_level_netsend={(int)job.NetSendLevel}, @notify_netsend_operator_name={TSql.Literal(job.NetSendOperator ?? string.Empty)}, @delete_level={(int)job.DeleteLevel}");
        if (job.Id is { } id)
        {
            text.AppendLine(CultureInfo.InvariantCulture, $"SET @job = {Id(id)};");
            text.AppendLine(CultureInfo.InvariantCulture, $"EXEC msdb.dbo.sp_update_job @job_id=@job{NewName(job.LoadedName ?? job.Name, job.Name)}, {notify};");
            text.AppendLine("EXEC msdb.dbo.sp_delete_jobstep @job_id=@job, @step_id=0;");
        }
        else
        {
            text.AppendLine(CultureInfo.InvariantCulture, $"EXEC msdb.dbo.sp_add_job @job_name={TSql.Literal(job.Name)}, {notify}, @job_id=@job OUTPUT;");
            if (job.TargetServers.Count == 0)
            {
                text.AppendLine("EXEC msdb.dbo.sp_add_jobserver @job_id=@job, @server_name=N'(local)';");
            }
        }

        for (var i = 0; i < job.Steps.Count; i++)
        {
            text.AppendLine(AddStep(job.Steps[i], i + 1));
        }

        if (job.Steps.Count > 0)
        {
            text.AppendLine(string.Create(CultureInfo.InvariantCulture, $"EXEC msdb.dbo.sp_update_job @job_id=@job, @start_step_id={Math.Clamp(job.StartStep, 1, job.Steps.Count)};"));
        }

        var kept = job.Schedules.Where(s => s.Id is not null).Select(s => s.Id!.Value).ToHashSet();
        foreach (var gone in job.LoadedSchedules.Where(s => !kept.Contains(s)))
        {
            text.AppendLine(string.Create(CultureInfo.InvariantCulture, $"EXEC msdb.dbo.sp_detach_schedule @job_id=@job, @schedule_id={gone}, @delete_unused_schedule=1;"));
        }

        foreach (var schedule in job.Schedules)
        {
            if (schedule.Id is not { } scheduleId)
            {
                text.AppendLine($"EXEC msdb.dbo.sp_add_schedule {schedule.Arguments("@schedule_name")}, @schedule_id=@schedule OUTPUT;");
                text.AppendLine("EXEC msdb.dbo.sp_attach_schedule @job_id=@job, @schedule_id=@schedule;");
                continue;
            }

            if (schedule.Loaded != schedule.Signature)
            {
                text.AppendLine(string.Create(CultureInfo.InvariantCulture, $"EXEC msdb.dbo.sp_update_schedule @schedule_id={scheduleId}, {schedule.Arguments("@new_name")};"));
            }

            if (!job.LoadedSchedules.Contains(scheduleId))
            {
                text.AppendLine(string.Create(CultureInfo.InvariantCulture, $"EXEC msdb.dbo.sp_attach_schedule @job_id=@job, @schedule_id={scheduleId};"));
            }
        }

        if (job.TargetServers.Count > 0 && job.Id is null)
        {
            foreach (var target in job.TargetServers)
            {
                text.AppendLine($"EXEC msdb.dbo.sp_add_jobserver @job_id=@job, @server_name={TSql.Literal(target)};");
            }
        }
        else if (job.TargetServers.Count > 0)
        {
            text.AppendLine("EXEC msdb.dbo.sp_post_msx_operation @operation=N'INSERT', @object_type=N'JOB', @job_id=@job;");
        }

        return text.ToString();
    }

    /// <summary>sp_add_jobstep for a step at a position.</summary>
    internal static string AddStep(JobStep step, int number)
    {
        var text = new StringBuilder(string.Create(CultureInfo.InvariantCulture,
            $"EXEC msdb.dbo.sp_add_jobstep @job_id=@job, @step_id={number}, @step_name={TSql.Literal(step.Name)}, @subsystem={TSql.Literal(step.Subsystem)}, @command={TSql.Literal(step.Command)}"));
        if (step.Database is { Length: > 0 } database && (step.IsTsql || step.IsAnalysis))
        {
            text.Append(CultureInfo.InvariantCulture, $", @database_name={TSql.Literal(database)}");
        }

        if (step.IsAnalysis)
        {
            text.Append(CultureInfo.InvariantCulture, $", @server={TSql.Literal(step.Server ?? string.Empty)}");
        }

        text.Append(CultureInfo.InvariantCulture, $", @on_success_action={(int)step.OnSuccess}, @on_fail_action={(int)step.OnFailure}");
        if (step.OnSuccess == StepAction.GoToStep)
        {
            text.Append(CultureInfo.InvariantCulture, $", @on_success_step_id={step.OnSuccessStep}");
        }

        if (step.OnFailure == StepAction.GoToStep)
        {
            text.Append(CultureInfo.InvariantCulture, $", @on_fail_step_id={step.OnFailureStep}");
        }

        text.Append(CultureInfo.InvariantCulture, $", @retry_attempts={step.RetryAttempts}, @retry_interval={step.RetryInterval}, @flags={step.Flags}");
        if (step.OutputFile is { Length: > 0 } file)
        {
            text.Append(CultureInfo.InvariantCulture, $", @output_file_name={TSql.Literal(file)}");
        }

        if (step.Proxy is { Length: > 0 } proxy && step.Subsystem != "TSQL")
        {
            text.Append(CultureInfo.InvariantCulture, $", @proxy_name={TSql.Literal(proxy)}");
        }

        return text.Append(';').ToString();
    }

    /// <summary>Starts a job, at a step when one is named.</summary>
    public static string StartJob(Guid job, string? step = null) =>
        $"EXEC msdb.dbo.sp_start_job @job_id={Id(job)}" + (step is { Length: > 0 } ? ", @step_name=" + TSql.Literal(step) : string.Empty);

    public static string StopJob(Guid job) => $"EXEC msdb.dbo.sp_stop_job @job_id={Id(job)}";

    public static string EnableJob(Guid job, bool enabled) => $"EXEC msdb.dbo.sp_update_job @job_id={Id(job)}, @enabled={(enabled ? 1 : 0)}";

    public static string DeleteJob(Guid job) => $"EXEC msdb.dbo.sp_delete_job @job_id={Id(job)}, @delete_unused_schedule=1";

    /// <summary>Clears a job's history (every job's when none is given).</summary>
    public static string ClearHistory(Guid? job) => "EXEC msdb.dbo.sp_purge_jobhistory" + (job is { } id ? " @job_id=" + Id(id) : string.Empty);

    public static string AddCategory(string name) => $"EXEC msdb.dbo.sp_add_category @class=N'JOB', @type=N'LOCAL', @name={TSql.Literal(name)}";

    /// <summary>A job of one T-SQL step that runs a script in a database (what "script to a job" makes).</summary>
    public static JobDefinition JobFor(string name, string script, string? database) => new()
    {
        Name = name,
        Steps = { new JobStep { Name = "1", Command = script, Database = database } },
    };

    /// <summary>Creates or changes an operator.</summary>
    public static string SaveOperator(AgentOperator op)
    {
        ArgumentNullException.ThrowIfNull(op);
        var start = Time(op.DutyStart);
        var end = Time(op.DutyEnd);
        var arguments = string.Create(CultureInfo.InvariantCulture,
            $"@enabled={(op.Enabled ? 1 : 0)}, @email_address={TSql.Literal(op.Email)}, @pager_address={TSql.Literal(op.Pager)}, @netsend_address={TSql.Literal(op.NetSend)}, " +
            $"@pager_days={op.PagerDays}, @weekday_pager_start_time={start}, @weekday_pager_end_time={end}, @saturday_pager_start_time={start}, " +
            $"@saturday_pager_end_time={end}, @sunday_pager_start_time={start}, @sunday_pager_end_time={end}");
        return op.LoadedName is { } loaded
            ? $"EXEC msdb.dbo.sp_update_operator @name={TSql.Literal(loaded)}{NewName(loaded, op.Name)}, {arguments}"
            : $"EXEC msdb.dbo.sp_add_operator @name={TSql.Literal(op.Name)}, {arguments}";
    }

    public static string DeleteOperator(string name) => $"EXEC msdb.dbo.sp_delete_operator @name={TSql.Literal(name)}";

    /// <summary>Creates or changes an alert and who it notifies.</summary>
    public static string SaveAlert(AgentAlert alert)
    {
        ArgumentNullException.ThrowIfNull(alert);
        var text = new StringBuilder();
        var arguments = new StringBuilder(string.Create(CultureInfo.InvariantCulture,
            $"@enabled={(alert.Enabled ? 1 : 0)}, @delay_between_responses={alert.Delay}, @include_event_description_in={(alert.DescribeByEmail ? 1 : 0) | (alert.DescribeByPager ? 2 : 0)}, " +
            $"@notification_message={TSql.Literal(alert.Message)}, @job_name={TSql.Literal(alert.Job ?? (alert.LoadedName is null ? null : string.Empty))}"));
        switch (alert.Kind)
        {
            case AlertKind.Event:
                arguments.Append(CultureInfo.InvariantCulture, $", @message_id={alert.MessageId}, @severity={(alert.MessageId > 0 ? 0 : alert.Severity)}");
                arguments.Append(CultureInfo.InvariantCulture, $", @database_name={TSql.Literal(alert.Database ?? string.Empty)}, @event_description_keyword={TSql.Literal(alert.Keyword ?? string.Empty)}");
                break;
            case AlertKind.Performance:
                arguments.Append(CultureInfo.InvariantCulture, $", @performance_condition={TSql.Literal(alert.Condition)}");
                break;
            default:
                arguments.Append(CultureInfo.InvariantCulture, $", @wmi_namespace={TSql.Literal(alert.WmiNamespace)}, @wmi_query={TSql.Literal(alert.WmiQuery)}");
                break;
        }

        text.AppendLine(alert.LoadedName is { } loaded
            ? $"EXEC msdb.dbo.sp_update_alert @name={TSql.Literal(loaded)}{NewName(loaded, alert.Name)}, {arguments};"
            : $"EXEC msdb.dbo.sp_add_alert @name={TSql.Literal(alert.Name)}, {arguments};");
        foreach (var n in alert.Notifications.Where(n => n.Methods != n.Loaded))
        {
            text.AppendLine((n.Loaded, n.Methods) switch
            {
                (0, var methods) => string.Create(CultureInfo.InvariantCulture,
                    $"EXEC msdb.dbo.sp_add_notification @alert_name={TSql.Literal(alert.Name)}, @operator_name={TSql.Literal(n.Operator)}, @notification_method={methods};"),
                (_, 0) => $"EXEC msdb.dbo.sp_delete_notification @alert_name={TSql.Literal(alert.Name)}, @operator_name={TSql.Literal(n.Operator)};",
                (_, var methods) => string.Create(CultureInfo.InvariantCulture,
                    $"EXEC msdb.dbo.sp_update_notification @alert_name={TSql.Literal(alert.Name)}, @operator_name={TSql.Literal(n.Operator)}, @notification_method={methods};"),
            });
        }

        return text.ToString();
    }

    public static string DeleteAlert(string name) => $"EXEC msdb.dbo.sp_delete_alert @name={TSql.Literal(name)}";

    /// <summary>Creates or changes a proxy and the subsystems it may run.</summary>
    public static string SaveProxy(AgentProxy proxy)
    {
        ArgumentNullException.ThrowIfNull(proxy);
        var text = new StringBuilder();
        var arguments = $"@credential_name={TSql.Literal(proxy.Credential)}, @enabled={(proxy.Enabled ? 1 : 0)}, @description={TSql.Literal(proxy.Description)}";
        text.AppendLine(proxy.LoadedName is { } loaded
            ? $"EXEC msdb.dbo.sp_update_proxy @proxy_name={TSql.Literal(loaded)}{NewName(loaded, proxy.Name)}, {arguments};"
            : $"EXEC msdb.dbo.sp_add_proxy @proxy_name={TSql.Literal(proxy.Name)}, {arguments};");
        foreach (var grant in proxy.Subsystems.Where(s => s.Granted != s.WasGranted))
        {
            text.AppendLine(grant.Granted
                ? $"EXEC msdb.dbo.sp_grant_proxy_to_subsystem @proxy_name={TSql.Literal(proxy.Name)}, @subsystem_name={TSql.Literal(grant.Subsystem)};"
                : $"EXEC msdb.dbo.sp_revoke_proxy_from_subsystem @proxy_name={TSql.Literal(proxy.Name)}, @subsystem_name={TSql.Literal(grant.Subsystem)};");
        }

        return text.ToString();
    }

    public static string DeleteProxy(string name) => $"EXEC msdb.dbo.sp_delete_proxy @proxy_name={TSql.Literal(name)}";

    public static string CreateCredential(string name, string identity, string secret) =>
        $"CREATE CREDENTIAL {TSql.Name(name)} WITH IDENTITY = {TSql.Literal(identity)}, SECRET = {TSql.Literal(secret)}";

    public static string DropCredential(string name) => $"DROP CREDENTIAL {TSql.Name(name)}";

    /// <summary>Starts a new error log of the Agent (the current one becomes archive 1).</summary>
    public const string CycleAgentLog = "EXEC msdb.dbo.sp_cycle_agent_errorlog";

    /// <summary>Starts a new error log of SQL Server.</summary>
    public const string CycleServerLog = "EXEC master.dbo.sp_cycle_errorlog";
}

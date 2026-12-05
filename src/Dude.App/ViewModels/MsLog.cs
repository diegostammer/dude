using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.Core.Connections;
using static Dude.App.ViewModels.MsSql;

namespace Dude.App.ViewModels;

/// <summary>Which SQL Server log the log viewer reads.</summary>
public enum MsLogKind
{
    ErrorLog,
    Audit,
    Mail,
}

/// <summary>
/// The SQL Server log viewer: the error log and its archives (searched, recycled, with the number of archives the
/// server keeps), audit files of a server audit or any set of .sqlaudit files merged, and the Database Mail log.
/// </summary>
public sealed partial class MsLogViewModel : AdminDocument
{
    public const string KindName = "mssql-log";

    public MsLogViewModel(AppServices services, DataSource source, MsLogKind kind = MsLogKind.ErrorLog, string? audit = null, string? id = null)
        : base(services, source, KindName, id ?? $"{KindName}:{source.Id:N}", Loc.Instance.Format("MsLog.Title", source.Name))
    {
        LogKinds = [new(MsLogKind.ErrorLog, Loc.Instance["MsLog.ErrorLog"]), new(MsLogKind.Audit, Loc.Instance["MsLog.Audit"]), new(MsLogKind.Mail, Loc.Instance["MsLog.Mail"])];
        LogKind = LogKinds.First(k => k.Value == kind);
        Audit = audit;
    }

    public override string ObjectKey => $"{Kind}:{Source.Id:N}";

    protected override string? TitleFor(DataSource source) => Loc.Instance.Format("MsLog.Title", source.Name);

    public IReadOnlyList<Choice<MsLogKind>> LogKinds { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsErrorLog), nameof(IsAudit))]
    public partial Choice<MsLogKind> LogKind { get; set; }

    public bool IsErrorLog => LogKind.Value == MsLogKind.ErrorLog;

    public bool IsAudit => LogKind.Value == MsLogKind.Audit;

    /// <summary>The error log's archives: 0 is the current log.</summary>
    public ObservableCollection<string> Archives { get; } = [];

    [ObservableProperty]
    public partial string? Archive { get; set; }

    /// <summary>The server audits that write files.</summary>
    public ObservableCollection<string> Audits { get; } = [];

    [ObservableProperty]
    public partial string? Audit { get; set; }

    /// <summary>The audit files read: the chosen audit's, or any pattern ("/var/opt/mssql/data/*.sqlaudit") to merge several.</summary>
    [ObservableProperty]
    public partial string AuditFiles { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Search { get; set; } = string.Empty;

    /// <summary>How many archives the server keeps (empty when the server does not say).</summary>
    [ObservableProperty]
    public partial string Retention { get; set; } = string.Empty;

    [ObservableProperty]
    public partial TextTable Table { get; private set; } = TextTable.Empty;

    public event EventHandler<string>? CopyRequested;

    private Dictionary<string, string> _auditPaths = [];

    /// <summary>Set while the tab fills its own choices, so that filling them does not read the log again.</summary>
    private bool _quiet = true;

    partial void OnLogKindChanged(Choice<MsLogKind> value) => Reload();

    partial void OnArchiveChanged(string? value) => Reload();

    private void Reload()
    {
        if (!_quiet)
        {
            _ = RefreshAsync();
        }
    }

    partial void OnAuditChanged(string? value)
    {
        if (value is not null && _auditPaths.TryGetValue(value, out var pattern))
        {
            AuditFiles = pattern;
        }
    }

    protected override async Task LoadAsync()
    {
        var session = await SessionAsync().ConfigureAwait(true);
        _quiet = true;
        try
        {
            await ReadAsync(session).ConfigureAwait(true);
        }
        finally
        {
            _quiet = false;
        }

        Status = Loc.Instance.Format("Ms.Rows", Table.Rows.Count);
    }

    private async Task ReadAsync(Dude.Sdk.Sessions.IDbSession session)
    {
        switch (LogKind.Value)
        {
            case MsLogKind.ErrorLog:
                if (Archives.Count == 0)
                {
                    var archives = await MySqlQueries.TableAsync(session, "EXEC sp_enumerrorlogs;").ConfigureAwait(true);
                    foreach (var row in archives.Rows.OrderBy(r => Number(r[0], 0)))
                    {
                        Archives.Add(row[0]);
                    }

                    Retention = (await MySqlQueries.TableAsync(session, """
                        DECLARE @n int; EXEC xp_instance_regread N'HKEY_LOCAL_MACHINE', N'Software\Microsoft\MSSQLServer\MSSQLServer', N'NumErrorLogs', @n OUTPUT; SELECT ISNULL(CAST(@n AS varchar(10)), '');
                        """).ConfigureAwait(true)).Rows[0][0];
                    Archive = Archives.FirstOrDefault();
                }

                Table = await MySqlQueries.TableAsync(session, $"EXEC xp_readerrorlog {Number(Archive ?? "0", 0)}, 1, {S(Search)};").ConfigureAwait(true);
                break;
            case MsLogKind.Audit:
                if (Audits.Count == 0)
                {
                    var audits = await MySqlQueries.TableAsync(session, "SELECT a.name, f.log_file_path FROM sys.server_audits a JOIN sys.server_file_audits f ON f.audit_id = a.audit_id ORDER BY a.name").ConfigureAwait(true);
                    _auditPaths = audits.Rows.ToDictionary(r => r[0], r => r[1] + r[0] + "_*.sqlaudit");
                    foreach (var row in audits.Rows)
                    {
                        Audits.Add(row[0]);
                    }

                    OnAuditChanged(Audit ??= Audits.FirstOrDefault());
                }

                var where = Search.Length > 0 ? $" WHERE statement LIKE {S("%" + Search + "%")} OR action_id LIKE {S("%" + Search + "%")}" : string.Empty;
                Table = AuditFiles.Length == 0 ? TextTable.Empty : await MySqlQueries.TableAsync(session, $"""
                    SELECT CONVERT(varchar(23), event_time, 121) AS event_time, action_id, succeeded, server_principal_name, database_name, object_name, statement, file_name
                    FROM sys.fn_get_audit_file({S(AuditFiles)}, DEFAULT, DEFAULT){where} ORDER BY event_time DESC
                    """).ConfigureAwait(true);
                break;
            default:
                var filter = Search.Length > 0 ? $" WHERE i.subject LIKE {S("%" + Search + "%")} OR i.recipients LIKE {S("%" + Search + "%")} OR l.description LIKE {S("%" + Search + "%")}" : string.Empty;
                Table = await MySqlQueries.TableAsync(session, $"""
                    SELECT CONVERT(varchar(19), i.send_request_date, 120) AS requested, i.sent_status AS status, p.name AS profile, i.recipients, i.subject,
                      ISNULL(l.event_type, '') AS event_type, ISNULL(l.description, '') AS description
                    FROM msdb.dbo.sysmail_allitems i LEFT JOIN msdb.dbo.sysmail_profile p ON p.profile_id = i.profile_id
                    LEFT JOIN msdb.dbo.sysmail_event_log l ON l.mailitem_id = i.mailitem_id{filter} ORDER BY i.mailitem_id DESC
                    """).ConfigureAwait(true);
                break;
        }
    }

    /// <summary>Starts a new error log; the current one becomes archive 1.</summary>
    [RelayCommand]
    public async Task Recycle()
    {
        if (await RunAsync(["EXEC sp_cycle_errorlog;"], "MsLog.Recycle").ConfigureAwait(true))
        {
            Archives.Clear();
            await RefreshAsync().ConfigureAwait(true);
        }
    }

    /// <summary>Sets how many archives the server keeps (6 to 99), where the server takes it from T-SQL.</summary>
    [RelayCommand]
    public async Task ApplyRetention()
    {
        var count = Math.Clamp(Number(Retention, 6), 6, 99);
        if (await RunAsync([$"EXEC xp_instance_regwrite N'HKEY_LOCAL_MACHINE', N'Software\\Microsoft\\MSSQLServer\\MSSQLServer', N'NumErrorLogs', REG_DWORD, {count};"], "MsLog.Retention").ConfigureAwait(true))
        {
            var session = await SessionAsync().ConfigureAwait(true);
            var kept = (await MySqlQueries.TableAsync(session, """
                DECLARE @n int; EXEC xp_instance_regread N'HKEY_LOCAL_MACHINE', N'Software\Microsoft\MSSQLServer\MSSQLServer', N'NumErrorLogs', @n OUTPUT; SELECT ISNULL(CAST(@n AS varchar(10)), '');
                """).ConfigureAwait(true)).Rows[0][0];
            Status = kept == count.ToString(System.Globalization.CultureInfo.InvariantCulture) ? Loc.Instance.Format("MsLog.RetentionSet", count) : Loc.Instance["MsLog.RetentionElsewhere"];
            StatusIsError = kept.Length == 0;
            Retention = kept;
        }
        else if (StatusIsError)
        {
            Status = $"{Loc.Instance["MsLog.RetentionElsewhere"]} ({Status})";
        }
    }

    [RelayCommand]
    public void Copy() => CopyRequested?.Invoke(this, Table.ToTsv());
}

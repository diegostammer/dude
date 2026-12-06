using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.Core.Connections;
using Dude.Tools.SqlServer;

namespace Dude.App.ViewModels;

/// <summary>A report to run: a standard one, or a custom report file the user opened.</summary>
public sealed record ReportEntry(string Group, string Label, StandardReport? Standard = null, RdlReport? Custom = null)
{
    public override string ToString() => Label;
}

/// <summary>A parameter of a custom report and the value it runs with.</summary>
public sealed partial class ReportParameterValue(string name, string prompt, string? value) : ObservableObject
{
    public string Name { get; } = name;

    public string Prompt { get; } = prompt;

    [ObservableProperty]
    public partial string Value { get; set; } = value ?? string.Empty;
}

/// <summary>A section of a report that ran: a table, or the error it gave.</summary>
public sealed record ReportSectionView(string Title, TextTable Table, string? Error)
{
    public bool HasError => Error is not null;

    public bool HasTable => Error is null;
}

/// <summary>
/// The reports of a SQL Server data source: the standard server and database reports, the Performance Dashboard, and
/// custom report files (.rdl) whose datasets run with their parameters; a report that ran is exported as HTML or CSV,
/// or opened in the browser to print.
/// </summary>
public sealed partial class ReportsViewModel : SqlServerToolDocument
{
    public const string KindName = "sqlserver-reports";

    private List<ReportTable> _tables = [];
    private string _ran = string.Empty;

    public ReportsViewModel(AppServices services, DataSource source, string? id = null)
        : base(services, source, KindName, id ?? $"{KindName}:{source.Id:N}", "MsReports.Title")
    {
        foreach (var report in SqlServerReports.Standard)
        {
            Reports.Add(new ReportEntry(Loc.Instance[report.Scope == ReportScope.Server ? "MsReports.ServerGroup" : "MsReports.DatabaseGroup"],
                Loc.Instance["MsReports.Report." + report.Key], report));
        }
    }

    /// <summary>Opens a file (the HTML page to print) with the system.</summary>
    public Func<string, bool> Launch { get; set; } = ExternalLauncher.Open;

    public ObservableCollection<ReportEntry> Reports { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UsesDatabase), nameof(HasParameters))]
    public partial ReportEntry? SelectedReport { get; set; }

    /// <summary>The report runs in a database (a database report, or a custom report in its context).</summary>
    public bool UsesDatabase => SelectedReport is { Standard.Scope: ReportScope.Database } or { Custom: not null };

    public ObservableCollection<string> Databases { get; } = [];

    [ObservableProperty]
    public partial string? Database { get; set; }

    /// <summary>The object a custom report runs for (its ObjectName parameter, as from an Object Explorer node).</summary>
    [ObservableProperty]
    public partial string ObjectName { get; set; } = string.Empty;

    public ObservableCollection<ReportParameterValue> Parameters { get; } = [];

    public bool HasParameters => SelectedReport?.Custom is not null;

    public ObservableCollection<ReportSectionView> Sections { get; } = [];

    [ObservableProperty]
    public partial bool HasRun { get; private set; }

    partial void OnSelectedReportChanged(ReportEntry? value)
    {
        Parameters.Clear();
        foreach (var parameter in value?.Custom?.Parameters.Where(p => !RdlReport.ContextParameters.Contains(p.Name)) ?? [])
        {
            Parameters.Add(new ReportParameterValue(parameter.Name, parameter.Prompt, parameter.Default));
        }

        _ = Run();
    }

    partial void OnDatabaseChanged(string? value)
    {
        if (UsesDatabase)
        {
            _ = Run();
        }
    }

    protected override async Task LoadAsync()
    {
        var databases = (await QueryAsync("SELECT name FROM sys.databases WHERE state = 0 ORDER BY name").ConfigureAwait(true)).Select(r => TSql.Text(r[0])!).ToList();
        SqlAgentViewModel.Sync(Databases, databases);
        Database ??= Databases.Where(d => d == Source.Database).Append("master").First();
        Status = Loc.Instance.Format("MsReports.Loaded", Reports.Count);
    }

    /// <summary>Runs the selected report: each section (or dataset) on its own, so one that fails shows its error.</summary>
    [RelayCommand]
    public Task Run()
    {
        if (SelectedReport is not { } report)
        {
            return Task.CompletedTask;
        }

        return TryAsync(async () =>
        {
            var tables = new List<ReportTable>();
            if (report.Standard is { } standard)
            {
                foreach (var section in standard.Sections)
                {
                    tables.Add(await SectionAsync(Loc.Instance["MsReports.Section." + section.Key],
                        standard.Scope == ReportScope.Database ? SqlServerReports.InDatabase(Database!, section.Sql) : section.Sql).ConfigureAwait(true));
                }
            }
            else
            {
                var custom = report.Custom!;
                var values = Parameters.ToDictionary(p => p.Name, p => (string?)p.Value);
                values["ServerName"] = TSql.Text((await QueryAsync("SELECT @@SERVERNAME").ConfigureAwait(true))[0][0]);
                values["DatabaseName"] = Database;
                values["ObjectName"] = ObjectName.Trim().Length > 0 ? ObjectName.Trim() : null;
                values["ObjectTypeName"] = values["ObjectName"] is { } name
                    ? TSql.Text((await QueryAsync(SqlServerReports.InDatabase(Database!, $"SELECT type_desc FROM sys.objects WHERE object_id = OBJECT_ID({TSql.Literal(name)})")).ConfigureAwait(true)).Select(r => r[0]).FirstOrDefault())
                    : null;
                foreach (var dataSet in custom.DataSets)
                {
                    tables.Add(await SectionAsync(dataSet.Name, SqlServerReports.InDatabase(Database!, custom.Sql(dataSet, values))).ConfigureAwait(true));
                }
            }

            _tables = tables;
            Sections.Clear();
            foreach (var table in tables)
            {
                Sections.Add(new ReportSectionView(table.Title, new TextTable(table.Columns, table.Rows), table.Error));
            }

            HasRun = true;
            _ran = Loc.Instance.Format("MsReports.Ran", report.Label, DateTime.Now.ToString("T", CultureInfo.CurrentCulture));
            Status = _ran;
            StatusIsError = false;
        });
    }

    private async Task<ReportTable> SectionAsync(string title, string sql)
    {
        try
        {
            var table = await TableAsync(sql).ConfigureAwait(true);
            return new ReportTable(title, [.. table.Columns.Select(Header)], table.Rows);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return new ReportTable(title, [], [], e.Message);
        }
    }

    /// <summary>A standard report's column (named by a key) in the user's language; another report's as it is.</summary>
    internal static string Header(string column)
    {
        var key = "MsReports.Col." + column;
        var text = Loc.Instance[key];
        return text == key ? column : text;
    }

    /// <summary>A table with its columns' headers in the user's language (see <see cref="Header"/>).</summary>
    internal static TextTable Localized(TextTable table) => table with { Columns = [.. table.Columns.Select(Header)] };

    /// <summary>Adds custom report files to the list, and runs the last one.</summary>
    [RelayCommand]
    public async Task OpenCustom()
    {
        if (PickFiles is { } pick && await pick(Loc.Instance["MsReports.OpenCustom"], true).ConfigureAwait(true) is { Count: > 0 } files)
        {
            ReportEntry? last = null;
            if (await TryAsync(async () =>
            {
                foreach (var file in files)
                {
                    var report = RdlReport.Parse(Path.GetFileNameWithoutExtension(file), await File.ReadAllTextAsync(file).ConfigureAwait(true));
                    last = new ReportEntry(Loc.Instance["MsReports.CustomGroup"], report.Name, Custom: report);
                    Reports.Add(last);
                }
            }).ConfigureAwait(true))
            {
                SelectedReport = last;
            }
        }
    }

    private string Html() => SqlServerReports.Html(SelectedReport!.Label, _ran, _tables);

    [RelayCommand]
    public Task ExportHtml() => HasRun ? SaveTextAsync(Loc.Instance["MsReports.ExportHtml"], SelectedReport!.Label + ".html", Html) : Task.CompletedTask;

    [RelayCommand]
    public Task ExportCsv() => HasRun ? SaveTextAsync(Loc.Instance["MsReports.ExportCsv"], SelectedReport!.Label + ".csv", () => SqlServerReports.Csv(_tables)) : Task.CompletedTask;

    /// <summary>Opens the report as a page in the browser, to print it there.</summary>
    [RelayCommand]
    public Task Print() => !HasRun ? Task.CompletedTask : TryAsync(async () =>
    {
        var file = Path.Combine(Path.GetTempPath(), $"dude-report-{Guid.NewGuid():N}.html");
        await File.WriteAllTextAsync(file, Html()).ConfigureAwait(true);
        if (!Launch(file))
        {
            throw new InvalidOperationException(Loc.Instance.Format("MsReports.PrintFailed", file));
        }
    }, Loc.Instance["MsReports.Printed"]);
}

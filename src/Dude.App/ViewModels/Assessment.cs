using System.Collections.ObjectModel;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.Core.Connections;
using Dude.Tools.SqlServer;

namespace Dude.App.ViewModels;

/// <summary>Which assessment runs: the best-practice checks or the security (vulnerability) checks.</summary>
public sealed record AssessmentKind(bool Security, string Label)
{
    public override string ToString() => Label;
}

/// <summary>A finding as the grid shows it: the health checks' check, object and detail, then SQL Server's own columns.</summary>
public sealed record AssessmentRow(string Check, string Object, string Detail, string Severity, string Status, string Recommendation);

/// <summary>
/// The health checks of a SQL Server data source, shaped like PostgreSQL's (<see cref="HealthViewModel"/>): the best-practice or the security checks run against the instance and
/// one database or all of them; the findings with their severity and recommendation; a baseline of approved findings
/// that later runs tell apart from new ones; and the report saved as text.
/// </summary>
public sealed partial class AssessmentViewModel : SqlServerToolDocument
{
    public const string KindName = "sqlserver-assessment";

    private IReadOnlyList<AssessmentFinding> _findings = [];

    public AssessmentViewModel(AppServices services, DataSource source, string? id = null)
        : base(services, source, KindName, id ?? $"{KindName}:{source.Id:N}", "Assess.Title")
    {
        ArgumentNullException.ThrowIfNull(services);
        Kinds = [new(false, Loc.Instance["Assess.Kind.Practices"]), new(true, Loc.Instance["Assess.Kind.Security"])];
        Mode = Kinds[0];
        BaselineFile = Path.Combine(services.Paths.Config, $"sqlserver-assessment-{source.Id:N}.json");
    }

    /// <summary>Where the approved findings of this data source are kept.</summary>
    public string BaselineFile { get; init; }

    public IReadOnlyList<AssessmentKind> Kinds { get; }

    [ObservableProperty]
    public partial AssessmentKind Mode { get; set; }

    public ObservableCollection<string> Databases { get; } = [];

    [ObservableProperty]
    public partial string? Database { get; set; }

    [ObservableProperty]
    public partial bool AllDatabases { get; set; }

    public ObservableCollection<AssessmentRow> Findings { get; } = [];

    [ObservableProperty]
    public partial string Summary { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial bool HasFindings { get; private set; }

    protected override async Task LoadAsync()
    {
        var databases = (await QueryAsync("SELECT name FROM sys.databases WHERE state = 0 ORDER BY name").ConfigureAwait(true)).Select(r => TSql.Text(r[0])!).ToList();
        SqlAgentViewModel.Sync(Databases, databases);
        Database ??= Databases.Where(d => d == Source.Database).Append("master").First();
        await Check().ConfigureAwait(true); // like the health checks, they run when the tab opens
    }

    private IReadOnlySet<string> Baseline() =>
        File.Exists(BaselineFile) ? SqlAssessment.ParseBaseline(File.ReadAllText(BaselineFile)) : new HashSet<string>(StringComparer.Ordinal);

    /// <summary>Runs the checks again against the server and the databases chosen.</summary>
    [RelayCommand]
    public Task Run() => TryAsync(Check);

    private async Task Check()
    {
        var databases = AllDatabases ? [.. Databases] : new[] { Database ?? "master" };
        var rules = SqlAssessment.Of(Mode.Security);
        var findings = new List<AssessmentFinding>();
        foreach (var rule in rules)
        {
            foreach (var database in rule.PerDatabase ? databases : ["master"])
            {
                var rows = (await TableAsync(SqlAssessment.QueryFor(rule, database)).ConfigureAwait(true)).Rows;
                findings.AddRange(rows.Select(r => new AssessmentFinding(rule.Id, r[0], r[1])));
            }
        }

        _findings = findings;
        Show(rules.Count);
    }

    /// <summary>The findings in the table, each failed or approved in the baseline.</summary>
    private void Show(int rules)
    {
        var baseline = Baseline();
        var severity = SqlAssessment.Rules.ToDictionary(r => r.Id, r => r.Severity);
        Findings.Clear();
        foreach (var f in _findings)
        {
            Findings.Add(new AssessmentRow(Loc.Instance["Assess.Rule." + f.Rule], f.Target, f.Detail, Loc.Instance["Assess.Severity." + severity[f.Rule]],
                Loc.Instance[baseline.Contains(f.Key) ? "Assess.Approved" : "Assess.Failed"], Loc.Instance["Assess.Fix." + f.Rule]));
        }

        var approved = _findings.Count(f => baseline.Contains(f.Key));
        Summary = Loc.Instance.Format("Assess.Summary", rules, _findings.Count - approved, approved);
        HasFindings = _findings.Count > 0;
        Status = Summary;
        StatusIsError = false;
    }

    /// <summary>Approves the findings shown: later runs show them as approved, and only new ones as failed.</summary>
    [RelayCommand]
    public async Task Approve()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(BaselineFile)!);
        await File.WriteAllTextAsync(BaselineFile, SqlAssessment.SerializeBaseline(Baseline().Concat(_findings.Select(f => f.Key)))).ConfigureAwait(true);
        Show(SqlAssessment.Of(Mode.Security).Count);
    }

    /// <summary>Forgets the approved findings.</summary>
    [RelayCommand]
    public void ClearBaseline()
    {
        File.Delete(BaselineFile);
        Show(SqlAssessment.Of(Mode.Security).Count);
    }

    /// <summary>Saves the summary and the findings as tab-separated text.</summary>
    [RelayCommand]
    public Task SaveReport() => SaveTextAsync(Loc.Instance["Assess.SaveReport"], "assessment.txt", () =>
    {
        var text = new StringBuilder().AppendLine($"{Mode.Label} · {Source.Name}").AppendLine(Summary).AppendLine();
        text.AppendLine(string.Join('\t', new[] { "Health.Check", "Health.Object", "Health.Detail", "Agent.Severity", "Agent.Status", "Assess.Recommendation" }.Select(k => Loc.Instance[k])));
        foreach (var f in Findings)
        {
            text.AppendLine(string.Join('\t', f.Check, f.Object, f.Detail, f.Severity, f.Status, f.Recommendation));
        }

        return text.ToString();
    });
}

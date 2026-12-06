using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.Core.Connections;
using Dude.Tools.SqlServer;

namespace Dude.App.ViewModels;

/// <summary>A group of servers whose policies are evaluated together: its title and its SQL Server data sources.</summary>
public sealed record PolicyGroupRequest(string Title, IReadOnlyList<DataSource> Servers);

/// <summary>
/// Policy-Based Management on a group of servers (a folder of data sources or a group of a Central Management Server):
/// the policies are read from one server of the group, and each chosen policy's condition is evaluated on every server,
/// with a line per server (passed, failed, or the error that kept DUDE from it) and the targets of each.
/// </summary>
public sealed partial class PolicyGroupEvaluationViewModel : DudeDocument
{
    public const string KindName = "mssql-policy-group";

    private readonly AppServices _services;

    /// <summary>The conditions of the policies read, by policy name (facet and condition DUDE evaluates).</summary>
    private readonly Dictionary<string, (PolicyFacet Facet, PolicyCondition Condition)> _conditions = new(StringComparer.Ordinal);

    public PolicyGroupEvaluationViewModel(AppServices services, PolicyGroupRequest request)
        : base(KindName, $"{KindName}:{Guid.NewGuid():N}", Loc.Instance.Format("PolicyGroup.Title", request.Title, request.Servers.Count))
    {
        ArgumentNullException.ThrowIfNull(request);
        _services = services;
        Servers = request.Servers;
        PolicyServer = Servers.FirstOrDefault();
    }

    public override string ObjectKey => Id!;

    /// <summary>The servers evaluated.</summary>
    public IReadOnlyList<DataSource> Servers { get; }

    /// <summary>The server whose policies are evaluated on the others.</summary>
    [ObservableProperty]
    public partial DataSource? PolicyServer { get; set; }

    /// <summary>The policies of the policy server DUDE can evaluate, ticked to evaluate.</summary>
    public ObservableCollection<MsItem> Policies { get; } = [];

    [ObservableProperty]
    public partial string? Status { get; set; }

    [ObservableProperty]
    public partial bool StatusIsError { get; set; }

    /// <summary>A line per server: passed and failed targets, or the error.</summary>
    [ObservableProperty]
    public partial TextTable Summary { get; private set; } = TextTable.Empty;

    /// <summary>A line per server, policy and target.</summary>
    [ObservableProperty]
    public partial TextTable Results { get; private set; } = TextTable.Empty;

    partial void OnPolicyServerChanged(DataSource? value) => _ = LoadPoliciesAsync();

    /// <summary>Reads the policies of the policy server (those whose condition DUDE evaluates), all ticked.</summary>
    [RelayCommand]
    public async Task LoadPoliciesAsync()
    {
        Policies.Clear();
        _conditions.Clear();
        var server = PolicyServer!; // one of the group's servers (a group has some)
        IsBusy = true;
        try
        {
            await using var connection = await _services.Connections.OpenAsync(server, _services.DataSources, role: SessionRole.Introspection).ConfigureAwait(true);
            var rows = await ObjectSql.QueryAsync(connection.Session, $"""
                SELECT p.name, c.facet, CAST(c.expression AS nvarchar(max)) FROM msdb.dbo.syspolicy_policies p
                JOIN msdb.dbo.syspolicy_conditions c ON c.condition_id = p.condition_id
                WHERE p.is_system = 0 AND c.facet IN ({string.Join(", ", PolicyManagement.Facets.Select(f => MsSql.S(f.Name)))}) ORDER BY p.name
                """).ConfigureAwait(true);
            foreach (var row in rows)
            {
                if (PolicyManagement.Parse($"{row[2]}") is { } condition)
                {
                    _conditions[$"{row[0]}"] = (PolicyManagement.Facet($"{row[1]}")!, condition);
                    Policies.Add(new MsItem($"{row[0]}", isChecked: true));
                }
            }

            Status = Loc.Instance.Format("PolicyGroup.Policies", Policies.Count, server.Name);
            StatusIsError = false;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Status = e.Message;
            StatusIsError = true;
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Evaluates the ticked policies on every server of the group, one server after the other.</summary>
    [RelayCommand]
    public async Task EvaluateAsync()
    {
        var chosen = Policies.Where(p => p.IsChecked).Select(p => p.Name).ToList();
        if (chosen.Count == 0)
        {
            Status = Loc.Instance["PolicyGroup.NoPolicies"];
            StatusIsError = true;
            return;
        }

        IsBusy = true;
        var summary = new List<string[]>();
        var results = new List<string[]>();
        try
        {
            foreach (var server in Servers)
            {
                var (passed, failed) = (0, 0);
                try
                {
                    await using var connection = await _services.Connections.OpenAsync(server, _services.DataSources, role: SessionRole.Introspection).ConfigureAwait(true);
                    foreach (var policy in chosen)
                    {
                        var (facet, condition) = _conditions[policy];
                        foreach (var row in await ObjectSql.QueryAsync(connection.Session, PolicyManagement.Evaluation(facet, condition)!).ConfigureAwait(true))
                        {
                            var result = $"{row[2]}";
                            (passed, failed) = result == "PASS" ? (passed + 1, failed) : (passed, failed + 1);
                            results.Add([server.Name, policy, $"{row[0]}", result, $"{row[1]}"]);
                        }
                    }

                    summary.Add([server.Name, Loc.Instance[failed == 0 ? "PolicyGroup.Passed" : "PolicyGroup.Failed"], Count(passed), Count(failed), string.Empty]);
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    summary.Add([server.Name, Loc.Instance["PolicyGroup.Error"], Count(passed), Count(failed), e.Message]);
                }
            }
        }
        finally
        {
            IsBusy = false;
        }

        Summary = new TextTable([Loc.Instance["PolicyGroup.Server"], Loc.Instance["PolicyGroup.Outcome"], "PASS", "FAIL", Loc.Instance["PolicyGroup.Message"]], summary);
        Results = new TextTable([Loc.Instance["PolicyGroup.Server"], Loc.Instance["Ms.Cat.policies"], Loc.Instance["Ms.F.Target"], Loc.Instance["PolicyGroup.Outcome"], Loc.Instance["Agent.Detail"]], results);
        var failing = summary.Count(s => s[3] != "0" || s[4].Length > 0);
        Status = Loc.Instance.Format("PolicyGroup.Done", Servers.Count, failing);
        StatusIsError = failing > 0;
    }

    private static string Count(int value) => value.ToString(CultureInfo.InvariantCulture);
}

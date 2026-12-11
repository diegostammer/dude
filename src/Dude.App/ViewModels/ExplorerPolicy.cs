using System.Globalization;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.Core.Connections;
using Dude.Tools.SqlServer;

namespace Dude.App.ViewModels;

/// <summary>What a Policy Management node is: the policies or conditions folder, a policy, a condition, a facet or one of its properties.</summary>
public enum PolicyNodeKind
{
    Policies,
    Conditions,
    Facets,
    Policy,
    Condition,
    Facet,
    Property,
}

/// <summary>
/// "Management" of a SQL Server data source: Policy-Based Management read from msdb when opened, with its policies,
/// conditions and the facets DUDE evaluates.
/// </summary>
public sealed class PolicyManagementNode : ExplorerNode
{
    public PolicyManagementNode(DataSourceNode source)
    {
        Source = source;
        Invalidate();
    }

    public DataSourceNode Source { get; }

    public override string Label => Loc.Instance["Explorer.PolicyManagement"];

    public override string Icon => "ShieldCheck";

    public override bool HasLazyChildren => true;

    protected override TimeSpan? ExpandTimeout => Source.Owner.ExpandTimeout;

    protected override async Task<IReadOnlyList<ExplorerNode>> LoadChildrenAsync()
    {
        var connection = await Source.Owner.MetadataConnectionAsync(Source.Source).ConfigureAwait(true);
        var policies = await ObjectSql.QueryAsync(connection.Session, """
            SELECT p.name, c.name, CASE p.execution_mode WHEN 0 THEN 'ON DEMAND' WHEN 1 THEN 'ON CHANGE: PREVENT' WHEN 2 THEN 'ON CHANGE: LOG ONLY' ELSE 'ON SCHEDULE' END,
              p.is_enabled
            FROM msdb.dbo.syspolicy_policies p JOIN msdb.dbo.syspolicy_conditions c ON c.condition_id = p.condition_id WHERE p.is_system = 0 ORDER BY p.name
            """).ConfigureAwait(true);
        var conditions = await ObjectSql.QueryAsync(connection.Session, "SELECT name, facet FROM msdb.dbo.syspolicy_conditions WHERE is_system = 0 ORDER BY name").ConfigureAwait(true);
        var failing = Source.PolicyHealth.Select(h => h.Policy).ToHashSet(StringComparer.Ordinal);
        return
        [
            new PolicyNode(Source, PolicyNodeKind.Policies, Loc.Instance["Ms.Cat.policies"], null, [.. policies.Select(r =>
            {
                var name = $"{r[0]}";
                var mode = Convert.ToBoolean(r[3], CultureInfo.InvariantCulture) ? $"{r[2]} · {Loc.Instance["Agent.Enabled"]}" : $"{r[2]}";
                return new PolicyNode(Source, PolicyNodeKind.Policy, name, $"{r[1]} · {mode}", [])
                {
                    HealthIssue = failing.Contains(name) ? Source.HealthText(h => h.Policy == name) : null,
                };
            })]),
            new PolicyNode(Source, PolicyNodeKind.Conditions, Loc.Instance["Ms.Cat.policy-conditions"], null,
                [.. conditions.Select(r => new PolicyNode(Source, PolicyNodeKind.Condition, $"{r[0]}", $"{r[1]}", []))]),
            new PolicyNode(Source, PolicyNodeKind.Facets, Loc.Instance["Ms.A.Facets"], null, [.. PolicyManagement.Facets.Select(f =>
                new PolicyNode(Source, PolicyNodeKind.Facet, f.Name, f.Skeleton, [.. f.Properties.Select(p => new PolicyNode(Source, PolicyNodeKind.Property, p.Name, p.Type, []))]))]),
        ];
    }
}

/// <summary>A folder, policy, condition or facet under Policy Management.</summary>
public sealed class PolicyNode : ExplorerNode
{
    private readonly string? _detail;

    public PolicyNode(DataSourceNode source, PolicyNodeKind kind, string name, string? detail, IReadOnlyList<PolicyNode> children)
    {
        Source = source;
        Kind = kind;
        Name = name;
        _detail = detail;
        foreach (var child in children)
        {
            Children.Add(child);
        }
    }

    public DataSourceNode Source { get; }

    public PolicyNodeKind Kind { get; }

    public string Name { get; }

    public override string Label => Name;

    public override string Icon => Kind switch
    {
        PolicyNodeKind.Policies or PolicyNodeKind.Conditions or PolicyNodeKind.Facets => "Folder",
        PolicyNodeKind.Policy => "ScrollText",
        PolicyNodeKind.Condition => "ListChecks",
        PolicyNodeKind.Facet => "Puzzle",
        _ => "SquareFunction",
    };

    /// <summary>The condition and mode of a policy, the facet of a condition, the type of a property, or a folder's count.</summary>
    public override string? Detail => _detail ?? Children.Count.ToString(CultureInfo.InvariantCulture);

    /// <summary>The administration tab's category of a policy or a condition.</summary>
    public string Category => Kind == PolicyNodeKind.Policy ? "policies" : "policy-conditions";
}

/// <summary>A failing target of an enabled policy in the server's health state.</summary>
public sealed record PolicyHealthEntry(string Policy, string Target, string Path)
{
    /// <summary>The object the target names (level and name), or null for the server itself.</summary>
    public (string Level, string Name)? Object => PolicyManagement.HealthTarget(Target, Path);
}

/// <summary>An action on Policy Management asked in the explorer: the tab's category, the row (null for a new one) and the action's label key.</summary>
public sealed record PolicyActionRequest(DataSource Source, string Category, string? Row, string Action);

public sealed partial class DataSourceNode
{
    /// <summary>The server's policy health state (failing targets of enabled policies), read on load with the option on.</summary>
    public IReadOnlyList<PolicyHealthEntry> PolicyHealth { get; private set; } = [];

    /// <summary>Reads the health state; a server whose msdb DUDE may not read has none.</summary>
    internal async Task ReadPolicyHealthAsync(Sdk.Sessions.IDbSession session)
    {
        try
        {
            PolicyHealth = [.. (await ObjectSql.QueryAsync(session, PolicyManagement.HealthQuery).ConfigureAwait(true)).Select(r => new PolicyHealthEntry($"{r[0]}", $"{r[1]}", $"{r[2]}"))];
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            PolicyHealth = [];
        }
    }

    /// <summary>"Failing policies:" and a line per failure the filter keeps (policy: target path).</summary>
    internal string HealthText(Func<PolicyHealthEntry, bool> which) =>
        Loc.Instance["Explorer.PolicyCritical"] + string.Concat(PolicyHealth.Where(which).Select(h => $"\n{h.Policy}: {h.Object?.Name ?? Source.Name}"));

    /// <summary>Marks this node, its databases and the policies with the failures of the health state (or clears the marks).</summary>
    private void ShowPolicyHealth(IEnumerable<ExplorerNode> children)
    {
        HealthIssue = PolicyHealth.Count > 0 ? HealthText(_ => true) : null;
        foreach (var database in children.SelectMany(c => c.SelfAndDescendants()).OfType<DatabaseNode>())
        {
            database.HealthIssue = PolicyHealth.Any(h => h.Object is ("Database", var name) && name == database.Label)
                ? HealthText(h => h.Object is ("Database", var name) && name == database.Label)
                : null;
        }
    }
}

/// <summary>The explorer's Policy Management commands: new, change, evaluate, apply, history and delete open the administration tab at the policy.</summary>
public sealed partial class ExplorerToolViewModel
{
    /// <summary>Raised to open the administration tab at a policy or condition and start an action there.</summary>
    public event EventHandler<PolicyActionRequest> PolicyActionRequested = (_, _) => { }; // the window opens the tab

    /// <summary>Policy Management or its policies or conditions folder: new policies and conditions, reload.</summary>
    public bool IsPolicyFolderSelected => Selected is PolicyManagementNode or PolicyNode { Kind: PolicyNodeKind.Policies or PolicyNodeKind.Conditions };

    public bool IsPolicySelected => Selected is PolicyNode { Kind: PolicyNodeKind.Policy };

    /// <summary>A policy or a condition: change or delete it.</summary>
    public bool IsPolicyItemSelected => Selected is PolicyNode { Kind: PolicyNodeKind.Policy or PolicyNodeKind.Condition };

    /// <summary>
    /// Opens the administration tab for the selected Policy Management node: "new-policy" or "new-condition" starts a
    /// new one; an action's label key (Ms.A.Evaluate, Ms.A.Apply, …) starts that action on the selected row.
    /// </summary>
    [RelayCommand]
    public void PolicyAction(string action)
    {
        var source = SelectedSource!; // the entries show on Policy Management's nodes, under a data source
        PolicyActionRequested(this, action switch
        {
            "new-policy" => new PolicyActionRequest(source.Source, "policies", null, MsAdminViewModel.NewAction),
            "new-condition" => new PolicyActionRequest(source.Source, "policy-conditions", null, MsAdminViewModel.NewAction),
            _ => new PolicyActionRequest(source.Source, ((PolicyNode)Selected!).Category, ((PolicyNode)Selected!).Name, action),
        });
    }

    /// <summary>Raised to evaluate policies on every server of a group.</summary>
    public event EventHandler<PolicyGroupRequest> PolicyGroupRequested = (_, _) => { }; // the window opens the tab

    /// <summary>Evaluates policies on every SQL Server data source of the selected folder and its subfolders.</summary>
    [RelayCommand]
    public void EvaluateFolderPolicies()
    {
        var folder = (FolderNode)Selected!; // the entry shows on folders
        var servers = Services.DataSources.InFolder(folder.Path, recursive: true).Where(s => s.DriverId == SqlServerTools.DriverId).OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        if (servers.Count > 0)
        {
            PolicyGroupRequested(this, new PolicyGroupRequest(folder.Label, servers));
        }
        else
        {
            Notify(Loc.Instance["Ms.A.EvaluatePolicies"], Loc.Instance["PolicyGroup.NoServers"], Core.Notifications.NotificationSeverity.Warning);
        }
    }

    /// <summary>
    /// Evaluates policies on the servers of a group of the selected Central Management Server (the group and its
    /// subgroups), signing in to each as the central server's data source does.
    /// </summary>
    [RelayCommand]
    public async Task EvaluateCentralPolicies()
    {
        var central = SelectedSource!.Source;
        var title = Loc.Instance["Ms.A.EvaluatePolicies"];
        try
        {
            var (groups, found) = await CentralServers.ReadAsync(Services, central).ConfigureAwait(true);
            var pick = await Choose!(title, Loc.Instance["Cms.PickGroup"], [.. groups.Select(g => g.Path.Length == 0 ? Loc.Instance["Cms.TopGroup"] : g.Path), Loc.Instance["Common.Cancel"]]).ConfigureAwait(true);
            if (pick >= groups.Count)
            {
                return;
            }

            var folder = groups[pick].Path.Length == 0 ? central.Name : central.Name + "/" + groups[pick].Path;
            var servers = found.Where(f => f.Origin == folder || f.Origin.StartsWith(folder + "/", StringComparison.Ordinal))
                .Select(f => central with { Name = f.Source.Name, Host = f.Source.Host, Port = f.Source.Port, Database = "master", Folder = string.Empty }).ToList();
            if (servers.Count == 0)
            {
                Notify(title, Loc.Instance["PolicyGroup.NoServers"], Core.Notifications.NotificationSeverity.Warning);
                return;
            }

            PolicyGroupRequested(this, new PolicyGroupRequest(groups[pick].Path.Length == 0 ? central.Name : groups[pick].Path, servers));
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Notify(title, e.Message, Core.Notifications.NotificationSeverity.Error);
        }
    }

    /// <summary>Reads Policy Management again (after policies changed in the administration tab).</summary>
    [RelayCommand]
    public void ReloadPolicies()
    {
        for (var node = Selected; node is not null; node = node.Parent)
        {
            if (node is PolicyManagementNode management)
            {
                management.Invalidate();
                management.IsExpanded = false;
                management.IsExpanded = true; // opening it again loads it
                return;
            }
        }
    }
}

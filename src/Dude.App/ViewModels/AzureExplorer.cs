using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.Core.CloudServices;
using Dude.Core.Connections;

namespace Dude.App.ViewModels;

/// <summary>What a row of the Azure explorer stands for.</summary>
public enum AzureNodeKind
{
    Subscription,
    Resource,
    FabricRoot,
    Workspace,
    Item,
    PowerBiRoot,
    PowerBiWorkspace,
}

/// <summary>A row of the Azure explorer: a subscription, a database resource, a Fabric or Power BI workspace, or one of their SQL items.</summary>
public sealed partial class AzureNode(AzureNodeKind kind, string title, string detail) : ObservableObject
{
    public AzureNodeKind Kind => kind;

    public string Title => title;

    public string Detail => detail;

    public AzureSubscription? Subscription { get; init; }

    public AzureResource? Resource { get; init; }

    public FabricWorkspace? Workspace { get; init; }

    public FabricItem? Item { get; init; }

    public ObservableCollection<AzureNode> Children { get; } = [];

    [ObservableProperty]
    public partial bool IsExpanded { get; set; }

    public bool CanConnect => Resource?.CanConnect ?? Item?.CanConnect ?? false;

    public bool HasFirewall => Resource?.HasFirewall == true;

    public bool IsArc => Resource?.Kind is AzureResourceKind.ArcSqlManagedInstance or AzureResourceKind.ArcPostgreSql;

    public bool IsManagedInstance => Resource?.Kind == AzureResourceKind.ManagedInstance;

    public bool IsFabricWorkspace => Kind == AzureNodeKind.Workspace;

    public bool IsFabricDatabase => Item?.Kind == FabricItemKind.SqlDatabase;

    public override string ToString() => Title;
}

/// <summary>
/// The Azure explorer: for the account and directory chosen, every subscription's SQL servers and databases, managed
/// instances, Synapse workspaces and pools, Azure Database for PostgreSQL and MySQL servers and Arc data services; the
/// Microsoft Fabric workspaces with their SQL databases, warehouses and SQL analytics endpoints; and Power BI
/// datamarts. Search and a kind filter narrow the tree; rows connect with the account's Entra ID token, open in the
/// portals, take firewall rules, and Fabric SQL databases are created and deleted here.
/// </summary>
public sealed partial class AzureExplorerViewModel : DudeDocument
{
    public const string KindName = "azure-explorer";

    private readonly AppServices _services;
    private readonly List<(AzureSubscription Subscription, IReadOnlyList<AzureResource> Resources)> _found = [];
    private readonly List<AzureNode> _cloudItems = [];

    public AzureExplorerViewModel(AppServices services)
        : base(KindName, KindName, Loc.Instance["AzureX.Title"], "AzureX.Title")
    {
        _services = services;
        Scope = new AzureScopeViewModel(services.Azure);
        Filters = [.. new[] { "All", "Sql", "ManagedInstance", "Synapse", "PostgreSql", "MySql", "Arc" }.Select(f => new Option<string>(f, Loc.Instance["AzureX.Filter." + f]))];
        Filter = Filters[0];
    }

    public override string? TabIcon => "Cloud";

    public AzureScopeViewModel Scope { get; }

    public ObservableCollection<AzureNode> Roots { get; } = [];

    public IReadOnlyList<Option<string>> Filters { get; }

    [ObservableProperty]
    public partial Option<string> Filter { get; set; }

    [ObservableProperty]
    public partial string Search { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanConnect), nameof(HasFirewall), nameof(CanOpenPortal), nameof(IsArc), nameof(IsManagedInstance), nameof(CanOpenInFabric),
        nameof(IsFabricWorkspace), nameof(IsFabricDatabase))]
    public partial AzureNode? Selected { get; set; }

    public bool CanConnect => Selected?.CanConnect == true;

    public bool HasFirewall => Selected?.HasFirewall == true;

    public bool CanOpenPortal => Selected?.Resource is not null;

    public bool IsArc => Selected?.IsArc == true;

    public bool IsManagedInstance => Selected?.IsManagedInstance == true;

    public bool CanOpenInFabric => Selected?.Item is not null;

    public bool IsFabricWorkspace => Selected?.IsFabricWorkspace == true;

    public bool IsFabricDatabase => Selected?.IsFabricDatabase == true;

    [ObservableProperty]
    public partial string? Status { get; set; }

    [ObservableProperty]
    public partial bool StatusIsError { get; set; }

    /// <summary>Opens a console on a data source (set by the main window).</summary>
    public Action<DataSource> OpenSource { get; set; } = _ => { };

    /// <summary>Opens the firewall rule dialog for a server (set by the main window).</summary>
    public Action<AzureResource, LinkedAccount, string?> OpenFirewall { get; set; } = (_, _, _) => { };

    /// <summary>Opens the Managed Instance link wizard for an instance (set by the main window).</summary>
    public Action<AzureResource, LinkedAccount, string?> OpenLink { get; set; } = (_, _, _) => { };

    /// <summary>Opens the deployment wizard (set by the main window).</summary>
    public Action OpenDeploy { get; set; } = () => { };

    /// <summary>Opens Accounts (set by the main window).</summary>
    public Action OpenAccounts { get; set; } = () => { };

    public Func<string, string, Task<bool>> Confirm { get; set; } = (_, _) => Task.FromResult(true);

    public Func<string, string, Task<string?>> AskText { get; set; } = (_, _) => Task.FromResult<string?>(null);

    partial void OnFilterChanged(Option<string> value) => Rebuild();

    partial void OnSearchChanged(string value) => Rebuild();

    [RelayCommand]
    public void ManageAccounts() => OpenAccounts();

    [RelayCommand]
    public void Deploy() => OpenDeploy();

    /// <summary>Lists the subscriptions of the directory chosen and their resources, then Fabric and Power BI.</summary>
    [RelayCommand]
    public async Task Load()
    {
        if (Scope.Account is null)
        {
            Say(Loc.Instance["Azure.NoAccount"], true);
            return;
        }

        IsBusy = true;
        Say(Loc.Instance["AzureX.Loading"]);
        _found.Clear();
        _cloudItems.Clear();
        var problems = new List<string>();
        try
        {
            var arm = Scope.Arm();
            foreach (var subscription in await arm.SubscriptionsAsync().ConfigureAwait(true))
            {
                if (Scope.TenantId is { } tenant && subscription.TenantId.Length > 0 && subscription.TenantId != tenant)
                {
                    continue;
                }

                _found.Add((subscription, await arm.ResourcesAsync(subscription.Id, problems).ConfigureAwait(true)));
            }

            await LoadFabricAsync(problems).ConfigureAwait(true);
            await LoadPowerBiAsync(problems).ConfigureAwait(true);
            Rebuild();
            Say(problems.Count == 0
                ? Loc.Instance.Format("AzureX.Loaded", _found.Count, _found.Sum(f => f.Resources.Count))
                : Loc.Instance.Format("AzureX.LoadedWithProblems", _found.Count, string.Join(" · ", problems)), problems.Count > 0);
        }
        catch (CloudServiceException e)
        {
            Rebuild();
            Say(e.Message, true);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task LoadFabricAsync(List<string> problems)
    {
        if (Scope.Fabric() is not { } fabric)
        {
            return;
        }

        try
        {
            var root = new AzureNode(AzureNodeKind.FabricRoot, Loc.Instance["AzureX.Fabric"], string.Empty);
            foreach (var workspace in await fabric.WorkspacesAsync().ConfigureAwait(true))
            {
                var node = new AzureNode(AzureNodeKind.Workspace, workspace.Name, Loc.Instance["AzureX.Workspace"]) { Workspace = workspace };
                foreach (var item in await fabric.ItemsAsync(workspace.Id).ConfigureAwait(true))
                {
                    node.Children.Add(ItemNode(item, workspace));
                }

                root.Children.Add(node);
            }

            _cloudItems.Add(root);
        }
        catch (CloudServiceException e)
        {
            problems.Add(e.Message);
        }
    }

    private async Task LoadPowerBiAsync(List<string> problems)
    {
        if (Scope.PowerBi() is not { } powerBi)
        {
            return;
        }

        try
        {
            var root = new AzureNode(AzureNodeKind.PowerBiRoot, Loc.Instance["AzureX.PowerBi"], string.Empty);
            foreach (var workspace in await powerBi.WorkspacesAsync().ConfigureAwait(true))
            {
                var datamarts = await powerBi.DatamartsAsync(workspace.Id).ConfigureAwait(true);
                if (datamarts.Count == 0)
                {
                    continue;
                }

                var node = new AzureNode(AzureNodeKind.PowerBiWorkspace, workspace.Name, Loc.Instance["AzureX.Workspace"]) { Workspace = workspace };
                foreach (var datamart in datamarts)
                {
                    node.Children.Add(ItemNode(datamart, workspace));
                }

                root.Children.Add(node);
            }

            _cloudItems.Add(root);
        }
        catch (CloudServiceException e)
        {
            problems.Add(e.Message);
        }
    }

    private static AzureNode ItemNode(FabricItem item, FabricWorkspace workspace) =>
        new(AzureNodeKind.Item, item.Name, Loc.Instance["AzureX.Item." + item.Kind] + (item.Host is { } host ? " · " + host : string.Empty)) { Item = item, Workspace = workspace };

    private static string Category(AzureResourceKind kind) => kind switch
    {
        AzureResourceKind.SqlServer or AzureResourceKind.SqlDatabase or AzureResourceKind.DedicatedSqlPool => "Sql",
        AzureResourceKind.ManagedInstance => "ManagedInstance",
        AzureResourceKind.SynapseWorkspace or AzureResourceKind.SynapseSqlPool => "Synapse",
        AzureResourceKind.PostgreSqlServer => "PostgreSql",
        AzureResourceKind.MySqlServer => "MySql",
        _ => "Arc",
    };

    private static AzureNode ResourceNode(AzureResource resource) =>
        new(AzureNodeKind.Resource, resource.Name,
            string.Join(" · ", new[] { Loc.Instance["AzureX.Kind." + resource.Kind], resource.Location, resource.Detail }.Where(t => t is { Length: > 0 })))
        { Resource = resource };

    private bool Matches(string text) => Search.Trim().Length == 0 || text.Contains(Search.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>Shows what was found through the search and the kind filter (a parent stays when a child matches).</summary>
    private void Rebuild()
    {
        Roots.Clear();
        foreach (var (subscription, resources) in _found)
        {
            var node = new AzureNode(AzureNodeKind.Subscription, subscription.Name, subscription.Id) { Subscription = subscription, IsExpanded = true };
            foreach (var resource in resources.Where(r => r.ParentId is null && (Filter.Value == "All" || Category(r.Kind) == Filter.Value)))
            {
                var children = resources.Where(c => c.ParentId == resource.Id).ToList();
                var parentMatches = Matches(resource.Name);
                var shown = parentMatches ? children : [.. children.Where(c => Matches(c.Name))];
                if (!parentMatches && shown.Count == 0)
                {
                    continue;
                }

                var parent = ResourceNode(resource);
                parent.IsExpanded = !parentMatches;
                foreach (var child in shown)
                {
                    parent.Children.Add(ResourceNode(child));
                }

                node.Children.Add(parent);
            }

            Roots.Add(node);
        }

        if (Filter.Value == "All")
        {
            foreach (var root in _cloudItems)
            {
                var copy = new AzureNode(root.Kind, root.Title, root.Detail);
                foreach (var workspace in root.Children)
                {
                    var items = workspace.Children.Where(i => Matches(i.Title) || Matches(workspace.Title)).ToList();
                    if (items.Count == 0 && !Matches(workspace.Title))
                    {
                        continue;
                    }

                    var shown = new AzureNode(workspace.Kind, workspace.Title, workspace.Detail) { Workspace = workspace.Workspace, IsExpanded = Search.Trim().Length > 0 };
                    foreach (var item in items)
                    {
                        shown.Children.Add(item);
                    }

                    copy.Children.Add(shown);
                }

                Roots.Add(copy);
            }
        }
    }

    // ---- Connecting ----------------------------------------------------------------------------------

    /// <summary>The data source of a row: signed in with the account's Entra ID token, in the directory chosen.</summary>
    private DataSource SourceFor(AzureNode node)
    {
        var account = Scope.Account!;
        var (driver, host, port, database, name, folder) = node.Resource is { } resource
            ? (resource.DriverId, resource.Host!, resource.Port, resource.Database, resource.Name, "Azure/" + _found.First(f => f.Resources.Contains(resource)).Subscription.Name)
            : ("sqlserver", node.Item!.Host!, 1433, node.Item.Database, node.Item.Name, (node.Item.Kind == FabricItemKind.Datamart ? "Power BI/" : "Fabric/") + node.Workspace!.Name);
        var existing = _services.DataSources.All.FirstOrDefault(d => d.DriverId == driver && string.Equals(d.Host, host, StringComparison.OrdinalIgnoreCase)
            && d.Database == database && d.Cloud.AzureAccountId == account.Id);
        return existing ?? new DataSource
        {
            Name = _services.DataSources.UniqueName(name),
            DriverId = driver,
            Host = host,
            Port = port,
            Database = database,
            User = driver == "sqlserver" ? null : account.UserName,
            PasswordSource = PasswordSource.AzureEntra,
            Cloud = new CloudSignIn { AzureAccountId = account.Id, AzureTenantId = Scope.TenantId },
            Properties = new Dictionary<string, string>(driver == "sqlserver" ? [new("authentication", "entra-token")] : [], StringComparer.OrdinalIgnoreCase),
            Tls = new Sdk.Connections.TlsSettings { Mode = Sdk.Connections.TlsMode.Require },
            ReadOnly = node.Item?.Kind is FabricItemKind.Datamart or FabricItemKind.SqlEndpoint,
            Folder = folder,
        };
    }

    /// <summary>Adds the row as a data source (signing in with the account) and opens a console on it.</summary>
    [RelayCommand]
    public void Connect()
    {
        var source = _services.DataSources.Save(SourceFor(Selected!));
        Say(Loc.Instance.Format("AzureX.Connecting", source.Name));
        OpenSource(source);
    }

    /// <summary>Adds the row as a data source without connecting.</summary>
    [RelayCommand]
    public void AddDataSource()
    {
        var source = _services.DataSources.Save(SourceFor(Selected!));
        Say(Loc.Instance.Format("AzureX.Added", source.Name));
    }

    // ---- Portals ---------------------------------------------------------------------------------------

    [RelayCommand]
    public void OpenPortal() => Launch(AzureLinks.Portal(Scope.Cloud, Scope.TenantId ?? Scope.Account!.HomeTenantId, Selected!.Resource!.Id));

    [RelayCommand]
    public void OpenInFabric() => Launch(AzureLinks.Fabric(Scope.Cloud, Selected!.Item!));

    [RelayCommand]
    public void OpenDatabaseHub()
    {
        if (Scope.Account is null)
        {
            Say(Loc.Instance["Azure.NoAccount"], true);
            return;
        }

        Launch(AzureLinks.DatabaseHub(Scope.Cloud));
    }

    private void Launch(string? url)
    {
        if (url is null)
        {
            Say(Loc.Instance["AzureX.NoPortal"], true);
        }
        else if (_services.Launch(url))
        {
            Say(Loc.Instance.Format("AzureX.Opened", url));
        }
        else
        {
            Say(Loc.Instance.Format("AzureX.OpenFailed", url), true);
        }
    }

    // ---- Changes -----------------------------------------------------------------------------------------

    [RelayCommand]
    public void AddFirewallRule() => OpenFirewall(Selected!.Resource!, Scope.Account!, Scope.TenantId);

    [RelayCommand]
    public void LinkInstance() => OpenLink(Selected!.Resource!, Scope.Account!, Scope.TenantId);

    /// <summary>Creates a SQL database in the Fabric workspace chosen (asking its name) and waits until it exists.</summary>
    [RelayCommand]
    public async Task CreateFabricDatabase()
    {
        var workspace = Selected!;
        if (await AskText(Loc.Instance["AzureX.NewFabricDatabase"], string.Empty).ConfigureAwait(true) is not { } name || name.Trim().Length == 0)
        {
            return;
        }

        await ChangeAsync(async () =>
        {
            var fabric = Scope.Fabric()!;
            var created = await fabric.CreateSqlDatabaseAsync(workspace.Workspace!.Id, name.Trim(), Loc.Instance["AzureX.CreatedByDude"]).ConfigureAwait(true);
            var items = await fabric.ItemsAsync(workspace.Workspace.Id).ConfigureAwait(true);
            ReplaceItems(workspace.Workspace, items);
            return Loc.Instance.Format("AzureX.FabricCreated", created.Name);
        }).ConfigureAwait(true);
    }

    [RelayCommand]
    public async Task DeleteFabricDatabase()
    {
        var node = Selected!;
        if (!await Confirm(Loc.Instance["AzureX.DeleteFabricDatabase"], Loc.Instance.Format("AzureX.DeleteConfirm", node.Title)).ConfigureAwait(true))
        {
            return;
        }

        await ChangeAsync(async () =>
        {
            await Scope.Fabric()!.DeleteSqlDatabaseAsync(node.Workspace!.Id, node.Item!.Id).ConfigureAwait(true);
            var root = _cloudItems.First(r => r.Kind == AzureNodeKind.FabricRoot);
            root.Children.First(w => w.Workspace!.Id == node.Workspace.Id).Children.Remove(node);
            Rebuild();
            return Loc.Instance.Format("AzureX.Deleted", node.Title);
        }).ConfigureAwait(true);
    }

    /// <summary>Deletes an Arc-enabled instance through Resource Manager.</summary>
    [RelayCommand]
    public async Task DeleteArcInstance()
    {
        var node = Selected!;
        if (!await Confirm(Loc.Instance["AzureX.DeleteArc"], Loc.Instance.Format("AzureX.DeleteConfirm", node.Title)).ConfigureAwait(true))
        {
            return;
        }

        await ChangeAsync(async () =>
        {
            await Scope.Arm().DeleteAsync(node.Resource!).ConfigureAwait(true);
            var index = _found.FindIndex(f => f.Resources.Contains(node.Resource!));
            _found[index] = (_found[index].Subscription, [.. _found[index].Resources.Where(r => r != node.Resource)]);
            Rebuild();
            return Loc.Instance.Format("AzureX.Deleted", node.Title);
        }).ConfigureAwait(true);
    }

    private void ReplaceItems(FabricWorkspace workspace, IReadOnlyList<FabricItem> items)
    {
        var node = _cloudItems.First(r => r.Kind == AzureNodeKind.FabricRoot).Children.First(w => w.Workspace!.Id == workspace.Id);
        node.Children.Clear();
        foreach (var item in items)
        {
            node.Children.Add(ItemNode(item, workspace));
        }

        Rebuild();
    }

    private async Task ChangeAsync(Func<Task<string>> change)
    {
        IsBusy = true;
        Say(Loc.Instance["AzureX.Working"]);
        try
        {
            Say(await change().ConfigureAwait(true));
        }
        catch (CloudServiceException e)
        {
            Say(e.Message, true);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void Say(string text, bool error = false)
    {
        Status = text;
        StatusIsError = error;
    }
}

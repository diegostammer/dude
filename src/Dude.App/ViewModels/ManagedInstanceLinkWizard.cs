using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.Core.CloudServices;
using Dude.Core.Connections;
using Dude.Tools.SqlServer;

namespace Dude.App.ViewModels;

/// <summary>A readiness check as the wizard shows it.</summary>
public sealed record LinkCheckItem(LinkCheck Check)
{
    public string Title => Check.Name.StartsWith("database:", StringComparison.Ordinal)
        ? Loc.Instance.Format("MiLink.Check.Database", Check.Name["database:".Length..])
        : Loc.Instance["MiLink.Check." + Check.Name];

    public string Result => Loc.Instance[Check.Passed ? "MiLink.Passed" : "MiLink.Failed"];

    public bool Failed => !Check.Passed;
}

/// <summary>
/// Links SQL Server databases to an Azure SQL Managed Instance: the readiness checks on the SQL Server, the T-SQL it
/// runs (certificates, the mirroring endpoint, the availability group and the distributed one, shown before it runs),
/// Azure's side through Resource Manager (trusting the server's certificate, the instance's link), and failover.
/// </summary>
public sealed partial class ManagedInstanceLinkViewModel : DudeDocument
{
    public const string KindName = "mi-link";

    private readonly AppServices _services;

    public ManagedInstanceLinkViewModel(AppServices services)
        : base(KindName, KindName, Loc.Instance["MiLink.Title"], "MiLink.Title")
    {
        _services = services;
        Scope = new AzureScopeViewModel(services.Azure);
        Sources = SqlServerTools.Sources(services);
        Source = Sources.FirstOrDefault();
    }

    public override string? TabIcon => "Cloud";

    public AzureScopeViewModel Scope { get; }

    public IReadOnlyList<DataSource> Sources { get; }

    [ObservableProperty] public partial DataSource? Source { get; set; }
    [ObservableProperty] public partial string Databases { get; set; } = string.Empty;
    [ObservableProperty] public partial string LinkName { get; set; } = "dude-link";
    [ObservableProperty] public partial string SourceEndpoint { get; set; } = string.Empty;
    [ObservableProperty] public partial string MasterKeyPassword { get; set; } = string.Empty;
    [ObservableProperty] public partial bool Synchronous { get; set; }
    [ObservableProperty] public partial bool RunSql { get; set; } = true;
    [ObservableProperty] public partial bool Forced { get; set; }
    [ObservableProperty] public partial string Script { get; set; } = string.Empty;
    [ObservableProperty] public partial string? Status { get; set; }
    [ObservableProperty] public partial bool StatusIsError { get; set; }

    public ObservableCollection<AzureResource> Instances { get; } = [];

    [ObservableProperty] public partial AzureResource? Instance { get; set; }

    public ObservableCollection<LinkCheckItem> Checks { get; } = [];

    partial void OnSourceChanged(DataSource? value)
    {
        SourceEndpoint = value is null ? string.Empty : $"TCP://{value.Host}:5022";
        Databases = value?.Database ?? string.Empty;
    }

    /// <summary>Chooses an instance found in the Azure explorer (and its account and directory).</summary>
    public void Choose(AzureResource instance, LinkedAccount account, string? tenant)
    {
        ArgumentNullException.ThrowIfNull(instance);
        Scope.Account = account;
        Scope.Tenant = Scope.Tenants.FirstOrDefault(t => t.Id == tenant) ?? Scope.Tenant;
        Instances.Clear();
        Instances.Add(instance);
        Instance = instance;
    }

    private IReadOnlyList<string> DatabaseList => [.. Databases.Split([',', ';', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];

    private LinkSetup Setup(AzureResource instance, string? instanceCertificate = null) => new()
    {
        Databases = DatabaseList,
        AvailabilityGroup = LinkName.Trim() + "_ag",
        DistributedGroup = LinkName.Trim(),
        InstanceAvailabilityGroup = LinkName.Trim() + "_mi_ag",
        InstanceName = instance.Name,
        InstanceHost = instance.Host ?? instance.Name,
        SourceEndpoint = SourceEndpoint.Trim(),
        InstanceCertificate = instanceCertificate,
        MasterKeyPassword = MasterKeyPassword,
        Synchronous = Synchronous,
    };

    /// <summary>Lists the managed instances of every subscription the account sees in the directory chosen.</summary>
    [RelayCommand]
    public Task LoadInstances() => RunAsync(async () =>
    {
        var arm = Scope.Arm();
        Instances.Clear();
        foreach (var subscription in await arm.SubscriptionsAsync().ConfigureAwait(true))
        {
            foreach (var instance in (await arm.ResourcesAsync(subscription.Id).ConfigureAwait(true)).Where(r => r.Kind == AzureResourceKind.ManagedInstance))
            {
                Instances.Add(instance);
            }
        }

        Instance = Instances.FirstOrDefault();
        return Loc.Instance.Format("MiLink.InstancesListed", Instances.Count);
    });

    [RelayCommand]
    public Task CheckReadiness() => RunAsync(async () =>
    {
        var checks = await WithSourceAsync(connection => ManagedInstanceLink.CheckAsync(connection, DatabaseList)).ConfigureAwait(true);
        Checks.Clear();
        foreach (var check in checks)
        {
            Checks.Add(new LinkCheckItem(check));
        }

        var failed = checks.Count(c => !c.Passed);
        return failed == 0 ? Loc.Instance["MiLink.Ready"] : Loc.Instance.Format("MiLink.NotReady", failed);
    }, failedWhen: _ => Checks.Any(c => c.Failed));

    /// <summary>Shows the T-SQL the link runs on SQL Server.</summary>
    [RelayCommand]
    public Task ShowScript() => RunAsync(async () =>
    {
        var instance = Instance ?? throw new CloudServiceException(Loc.Instance["MiLink.NoInstance"]);
        var certificate = await Scope.Arm().EndpointCertificateAsync(instance).ConfigureAwait(true);
        Script = ManagedInstanceLink.Script(Setup(instance, certificate), Source?.Host ?? "<this server>");
        return Loc.Instance["MiLink.ScriptShown"];
    });

    /// <summary>Creates the link: SQL Server's side (unless run by hand), then Azure's.</summary>
    [RelayCommand]
    public Task CreateLink() => RunAsync(async () =>
    {
        var instance = Instance ?? throw new CloudServiceException(Loc.Instance["MiLink.NoInstance"]);
        if (DatabaseList.Count == 0 || LinkName.Trim().Length == 0 || SourceEndpoint.Trim().Length == 0)
        {
            throw new CloudServiceException(Loc.Instance["MiLink.Incomplete"]);
        }

        var arm = Scope.Arm();
        if (RunSql)
        {
            var setup = Setup(instance);
            var blob = await WithSourceAsync(connection => ManagedInstanceLink.CreateCertificateAsync(connection, setup)).ConfigureAwait(true);
            await arm.TrustCertificateAsync(instance, setup.Certificate, blob).ConfigureAwait(true);
            var certificate = await arm.EndpointCertificateAsync(instance).ConfigureAwait(true);
            await WithSourceAsync(async connection =>
            {
                await ManagedInstanceLink.CreateGroupsAsync(connection, setup with { InstanceCertificate = certificate }).ConfigureAwait(true);
                return 0;
            }).ConfigureAwait(true);
        }

        await arm.CreateLinkAsync(instance, new ManagedInstanceLinkPlan
        {
            LinkName = LinkName.Trim(),
            AvailabilityGroup = LinkName.Trim() + "_ag",
            InstanceAvailabilityGroup = LinkName.Trim() + "_mi_ag",
            SourceEndpoint = SourceEndpoint.Trim(),
            Databases = DatabaseList,
            Synchronous = Synchronous,
        }).ConfigureAwait(true);
        return Loc.Instance.Format("MiLink.Created", LinkName.Trim(), instance.Name);
    });

    /// <summary>Fails the link over to the instance; a planned failover then makes SQL Server's side secondary.</summary>
    [RelayCommand]
    public Task Failover() => RunAsync(async () =>
    {
        var instance = Instance ?? throw new CloudServiceException(Loc.Instance["MiLink.NoInstance"]);
        await Scope.Arm().FailoverLinkAsync(instance, LinkName.Trim(), Forced).ConfigureAwait(true);
        if (!Forced && RunSql)
        {
            await WithSourceAsync(async connection =>
            {
                await ManagedInstanceLink.DemoteAsync(connection, LinkName.Trim()).ConfigureAwait(true);
                return 0;
            }).ConfigureAwait(true);
        }

        return Loc.Instance.Format("MiLink.FailedOver", instance.Name);
    });

    private Task<T> WithSourceAsync<T>(Func<string, Task<T>> work) =>
        SqlServerTools.WithConnectionAsync(_services, Source ?? throw new CloudServiceException(Loc.Instance["MiLink.NoSource"]), null, work);

    private async Task RunAsync(Func<Task<string>> work, Func<string, bool>? failedWhen = null)
    {
        IsBusy = true;
        Say(Loc.Instance["MiLink.Working"]);
        try
        {
            var text = await work().ConfigureAwait(true);
            Say(text, failedWhen?.Invoke(text) == true);
        }
        catch (Exception e) when (SqlServerTools.Recoverable(e))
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

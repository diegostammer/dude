using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.Core.CloudServices;
using Dude.Core.Connections;
using Dude.Core.Containers;

namespace Dude.App.ViewModels;

/// <summary>A container DUDE created, in the deployment wizard's list.</summary>
public sealed record ContainerItem(ContainerInfo Info)
{
    public string Title => Info.Name;

    public string Detail => string.Join(" · ", new[] { Info.Image, Info.State, Info.HostPort is { } port ? "127.0.0.1:" + port.ToString(CultureInfo.InvariantCulture) : null }.OfType<string>());

    public bool Running => Info.Running;
}

/// <summary>
/// Deploys a database server: a SQL Server container (version, port, password, volume), the Azure SQL Database
/// emulator container, SQL Edge (retired by Microsoft: its documented replacement, SQL Server, is deployed), an Azure
/// SQL Database or an Azure SQL virtual machine (ARM templates), or an Arc-enabled SQL Managed Instance or PostgreSQL
/// server in a custom location. Containers DUDE made are listed to start, stop, remove and connect to.
/// </summary>
public sealed partial class DeploymentViewModel : DudeDocument
{
    public const string KindName = "deploy";

    private static readonly string[] Kinds = ["SqlServer", "AzureSqlEmulator", "SqlEdge", "AzureSqlDatabase", "AzureSqlVm", "ArcSql", "ArcPostgreSql"];

    private readonly AppServices _services;

    public DeploymentViewModel(AppServices services)
        : base(KindName, KindName, Loc.Instance["Deploy.Title"], "Deploy.Title")
    {
        _services = services;
        Scope = new AzureScopeViewModel(services.Azure);
        Targets = [.. Kinds.Select(k => new Option<string>(k, Loc.Instance["Deploy.Target." + k]))];
        Target = Targets[0];
        Version = Versions[1];
        Sku = Skus[0];
    }

    public override string? TabIcon => "Database";

    public AzureScopeViewModel Scope { get; }

    public IReadOnlyList<Option<string>> Targets { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsContainer), nameof(IsArm), nameof(HasVersion), nameof(IsSqlDatabase), nameof(IsSqlVm), nameof(IsArc), nameof(IsSqlEdge), nameof(HasClientIp))]
    public partial Option<string> Target { get; set; }

    public bool IsContainer => Target.Value is "SqlServer" or "AzureSqlEmulator" or "SqlEdge";

    public bool IsArm => !IsContainer;

    public bool HasVersion => Target.Value == "SqlServer";

    public bool IsSqlEdge => Target.Value == "SqlEdge";

    public bool IsSqlDatabase => Target.Value == "AzureSqlDatabase";

    public bool IsSqlVm => Target.Value == "AzureSqlVm";

    public bool IsArc => Target.Value is "ArcSql" or "ArcPostgreSql";

    public bool HasClientIp => IsSqlDatabase || IsSqlVm;

    [ObservableProperty] public partial string? Status { get; set; }
    [ObservableProperty] public partial bool StatusIsError { get; set; }

    /// <summary>Opens a console on a data source (set by the main window).</summary>
    public Action<DataSource> OpenSource { get; set; } = _ => { };

    public Func<string, string, Task<bool>> Confirm { get; set; } = (_, _) => Task.FromResult(true);

    // ---- Containers ----------------------------------------------------------------------------------

    public IReadOnlyList<string> Versions => SqlContainers.Versions;

    [ObservableProperty] public partial string Version { get; set; }
    [ObservableProperty] public partial string ContainerName { get; set; } = "dude-sqlserver";
    [ObservableProperty] public partial string HostPort { get; set; } = "14330";
    [ObservableProperty] public partial string Password { get; set; } = string.Empty;
    [ObservableProperty] public partial string Volume { get; set; } = string.Empty;
    [ObservableProperty] public partial string MemoryMb { get; set; } = "2048";

    public ObservableCollection<ContainerItem> Containers { get; } = [];

    [ObservableProperty] public partial ContainerItem? SelectedContainer { get; set; }

    private SqlContainerKind ContainerKind => Target.Value switch
    {
        "AzureSqlEmulator" => SqlContainerKind.AzureSqlDatabase,
        "SqlEdge" => SqlContainerKind.SqlEdge,
        _ => SqlContainerKind.SqlServer,
    };

    private async Task DeployContainerAsync()
    {
        var name = ContainerName.Trim();
        if (!SqlContainers.IsValidName(name))
        {
            Say(Loc.Instance["Deploy.BadName"], true);
            return;
        }

        if (!int.TryParse(HostPort.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var port) || port is < 1 or > 65535)
        {
            Say(Loc.Instance["Deploy.BadPort"], true);
            return;
        }

        if (!int.TryParse(MemoryMb.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var memory))
        {
            Say(Loc.Instance["Deploy.BadMemory"], true);
            return;
        }

        if (!SqlContainers.StrongEnough(Password))
        {
            Say(Loc.Instance["Deploy.WeakPassword"], true);
            return;
        }

        await RunAsync(async () =>
        {
            var docker = _services.Docker();
            var spec = SqlContainers.Spec(ContainerKind, Version, name, port, Password, Volume.Trim() is { Length: > 0 } volume ? volume : null, memory);
            if (!await docker.HasImageAsync(spec.Image).ConfigureAwait(true))
            {
                await docker.PullAsync(spec.Image, line => Avalonia.Threading.Dispatcher.UIThread.Post(() => Status = Loc.Instance.Format("Deploy.Pulling", spec.Image, line))).ConfigureAwait(true);
            }

            await docker.CreateAsync(spec).ConfigureAwait(true);
            await docker.StartAsync(name).ConfigureAwait(true);
            var source = _services.DataSources.Save(new DataSource
            {
                Name = _services.DataSources.UniqueName(name),
                DriverId = "sqlserver",
                Host = "127.0.0.1",
                Port = port,
                User = "sa",
                PasswordSource = PasswordSource.Saved,
                Tls = new Sdk.Connections.TlsSettings { Mode = Sdk.Connections.TlsMode.Prefer },
                Folder = Loc.Instance["Deploy.Folder"],
            });
            _services.Secrets.Set(source.SecretKey, Password);
            await ListContainersAsync(docker).ConfigureAwait(true);
            return Loc.Instance.Format(IsSqlEdge ? "Deploy.EdgeStarted" : "Deploy.Started", name, source.Name);
        }).ConfigureAwait(true);
    }

    [RelayCommand]
    public Task RefreshContainers() => RunAsync(async () =>
    {
        await ListContainersAsync(_services.Docker()).ConfigureAwait(true);
        return Loc.Instance.Format("Deploy.ContainersListed", Containers.Count);
    });

    private async Task ListContainersAsync(DockerEngine docker)
    {
        var keep = SelectedContainer?.Title;
        Containers.Clear();
        foreach (var container in (await docker.ListAsync().ConfigureAwait(true)).Where(c => SqlContainers.KindOf(c) is not null).OrderBy(c => c.Name, StringComparer.Ordinal))
        {
            Containers.Add(new ContainerItem(container));
        }

        SelectedContainer = Containers.FirstOrDefault(c => c.Title == keep) ?? Containers.FirstOrDefault();
    }

    [RelayCommand]
    public Task StartContainer() => Change(async (docker, name) =>
    {
        await docker.StartAsync(name).ConfigureAwait(true);
        return Loc.Instance.Format("Deploy.ContainerStarted", name);
    });

    [RelayCommand]
    public Task StopContainer() => Change(async (docker, name) =>
    {
        await docker.StopAsync(name).ConfigureAwait(true);
        return Loc.Instance.Format("Deploy.ContainerStopped", name);
    });

    /// <summary>Removes the container (its named volume, holding the data, stays).</summary>
    [RelayCommand]
    public async Task RemoveContainer()
    {
        var name = SelectedContainer!.Title;
        if (!await Confirm(Loc.Instance["Deploy.Remove"], Loc.Instance.Format("Deploy.RemoveConfirm", name)).ConfigureAwait(true))
        {
            return;
        }

        await Change(async (docker, _) =>
        {
            await docker.RemoveAsync(name, volumes: true).ConfigureAwait(true);
            return Loc.Instance.Format("Deploy.ContainerRemoved", name);
        }).ConfigureAwait(true);
    }

    /// <summary>Opens a console on the container's server (its data source, made when there is none).</summary>
    [RelayCommand]
    public void ConnectContainer()
    {
        var container = SelectedContainer!.Info;
        var source = _services.DataSources.All.FirstOrDefault(d => d.DriverId == "sqlserver" && d.Host == "127.0.0.1" && d.Port == container.HostPort)
            ?? _services.DataSources.Save(new DataSource
            {
                Name = _services.DataSources.UniqueName(container.Name),
                DriverId = "sqlserver",
                Host = "127.0.0.1",
                Port = container.HostPort,
                User = "sa",
                PasswordSource = PasswordSource.Prompt,
                Tls = new Sdk.Connections.TlsSettings { Mode = Sdk.Connections.TlsMode.Prefer },
                Folder = Loc.Instance["Deploy.Folder"],
            });
        OpenSource(source);
    }

    private Task Change(Func<DockerEngine, string, Task<string>> change) => RunAsync(async () =>
    {
        var docker = _services.Docker();
        var text = await change(docker, SelectedContainer!.Title).ConfigureAwait(true);
        await ListContainersAsync(docker).ConfigureAwait(true);
        return text;
    });

    // ---- Azure -----------------------------------------------------------------------------------------

    public ObservableCollection<AzureSubscription> Subscriptions { get; } = [];

    [ObservableProperty] public partial AzureSubscription? Subscription { get; set; }

    public ObservableCollection<Option<string>> Locations { get; } = [];

    [ObservableProperty] public partial Option<string>? Location { get; set; }

    public ObservableCollection<string> ResourceGroups { get; } = [];

    [ObservableProperty] public partial string ResourceGroup { get; set; } = "dude-databases";
    [ObservableProperty] public partial string ResourceName { get; set; } = string.Empty;
    [ObservableProperty] public partial string AdminLogin { get; set; } = "sqladmin";
    [ObservableProperty] public partial string AdminPassword { get; set; } = string.Empty;
    [ObservableProperty] public partial string DatabaseName { get; set; } = string.Empty;

    public IReadOnlyList<string> Skus { get; } = ["GP_S_Gen5_1", "GP_Gen5_2", "BC_Gen5_2", "HS_Gen5_2", "Basic", "S0", "P1"];

    [ObservableProperty] public partial string Sku { get; set; }
    [ObservableProperty] public partial bool AllowAzureServices { get; set; } = true;
    [ObservableProperty] public partial string ClientIp { get; set; } = string.Empty;
    [ObservableProperty] public partial string VmAdminUser { get; set; } = "azureuser";
    [ObservableProperty] public partial string VmAdminPassword { get; set; } = string.Empty;
    [ObservableProperty] public partial string VmSize { get; set; } = "Standard_D2s_v5";
    [ObservableProperty] public partial string CustomLocation { get; set; } = string.Empty;

    /// <summary>Lists the subscriptions of the account and directory chosen.</summary>
    [RelayCommand]
    public Task LoadSubscriptions() => RunAsync(async () =>
    {
        Subscriptions.Clear();
        foreach (var subscription in await Scope.Arm().SubscriptionsAsync().ConfigureAwait(true))
        {
            Subscriptions.Add(subscription);
        }

        Subscription = Subscriptions.FirstOrDefault();
        return Loc.Instance.Format("Deploy.SubscriptionsListed", Subscriptions.Count);
    });

    partial void OnSubscriptionChanged(AzureSubscription? value)
    {
        if (value is not null)
        {
            _ = RunAsync(async () =>
            {
                var arm = Scope.Arm();
                Locations.Clear();
                foreach (var (name, display) in await arm.LocationsAsync(value.Id).ConfigureAwait(true))
                {
                    Locations.Add(new Option<string>(name, display));
                }

                Location = Locations.FirstOrDefault();
                ResourceGroups.Clear();
                foreach (var group in await arm.ResourceGroupsAsync(value.Id).ConfigureAwait(true))
                {
                    ResourceGroups.Add(group);
                }

                return Loc.Instance.Format("Deploy.LocationsListed", Locations.Count);
            });
        }
    }

    private async Task DeployToAzureAsync()
    {
        var name = ResourceName.Trim();
        var group = ResourceGroup.Trim();
        if (Subscription is not { } subscription || Location is not { } location || name.Length == 0 || group.Length == 0
            || (IsSqlDatabase && DatabaseName.Trim().Length == 0) || (IsArc && CustomLocation.Trim().Length == 0))
        {
            Say(Loc.Instance["Deploy.Incomplete"], true);
            return;
        }

        if (AdminLogin.Trim().Length == 0 || !SqlContainers.StrongEnough(AdminPassword) || (IsSqlVm && !SqlContainers.StrongEnough(VmAdminPassword)))
        {
            Say(Loc.Instance["Deploy.WeakPassword"], true);
            return;
        }

        await RunAsync(async () =>
        {
            var arm = Scope.Arm();
            if (IsArc)
            {
                await arm.CreateArcInstanceAsync(new ArcInstancePlan(subscription.Id, group, name, location.Value, CustomLocation.Trim(), AdminLogin.Trim(), AdminPassword)
                {
                    PostgreSql = Target.Value == "ArcPostgreSql",
                }).ConfigureAwait(true);
                return Loc.Instance.Format("Deploy.ArcCreated", name);
            }

            await arm.EnsureResourceGroupAsync(subscription.Id, group, location.Value).ConfigureAwait(true);
            var clientIp = ClientIp.Trim() is { Length: > 0 } ip ? ip : null;
            var (template, parameters) = IsSqlDatabase
                ? ArmTemplates.AzureSqlDatabase(new AzureSqlDatabasePlan(name, AdminLogin.Trim(), AdminPassword, DatabaseName.Trim(), location.Value)
                {
                    Sku = Sku,
                    AllowAzureServices = AllowAzureServices,
                    ClientIp = clientIp,
                })
                : ArmTemplates.AzureSqlVm(new AzureSqlVmPlan(name, VmAdminUser.Trim(), VmAdminPassword, location.Value)
                {
                    Size = VmSize.Trim(),
                    SqlLogin = AdminLogin.Trim(),
                    SqlPassword = AdminPassword,
                    ClientIp = clientIp ?? "*",
                });
            var deployment = await arm.DeployAsync(subscription.Id, group, "dude-" + name, template, parameters).ConfigureAwait(true);
            var source = _services.DataSources.Save(new DataSource
            {
                Name = _services.DataSources.UniqueName(name),
                DriverId = "sqlserver",
                Host = deployment.Outputs["host"],
                Port = 1433,
                Database = IsSqlDatabase ? DatabaseName.Trim() : null,
                User = AdminLogin.Trim(),
                PasswordSource = PasswordSource.Saved,
                Tls = new Sdk.Connections.TlsSettings { Mode = IsSqlDatabase ? Sdk.Connections.TlsMode.Require : Sdk.Connections.TlsMode.Prefer },
                Folder = "Azure/" + subscription.Name,
            });
            _services.Secrets.Set(source.SecretKey, AdminPassword);
            return Loc.Instance.Format("Deploy.Deployed", name, source.Name);
        }).ConfigureAwait(true);
    }

    // ---- Running ---------------------------------------------------------------------------------------

    [RelayCommand]
    public Task Deploy() => IsContainer ? DeployContainerAsync() : DeployToAzureAsync();

    private async Task RunAsync(Func<Task<string>> work)
    {
        IsBusy = true;
        Say(Loc.Instance["Deploy.Working"]);
        try
        {
            Say(await work().ConfigureAwait(true));
        }
        catch (Exception e) when (e is DockerException or CloudServiceException)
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

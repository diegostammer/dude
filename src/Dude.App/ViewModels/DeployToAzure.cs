using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.Core.CloudServices;
using Dude.Core.Connections;
using Dude.Tools.SqlServer;

namespace Dude.App.ViewModels;

/// <summary>
/// Deploys a SQL Server database to Azure SQL: optionally lets this computer through the target server's firewall
/// (Resource Manager), exports the database to a BACPAC through DacFx, and imports it into the target server as a new
/// database. The target is a data source signing in with a SQL login (DacFx cannot use DUDE's Entra tokens).
/// </summary>
public sealed partial class DeployToAzureViewModel : DudeDocument
{
    public const string KindName = "deploy-to-azure";

    private readonly AppServices _services;

    public DeployToAzureViewModel(AppServices services)
        : base(KindName, KindName, Loc.Instance["ToAzure.Title"], "ToAzure.Title")
    {
        _services = services;
        Scope = new AzureScopeViewModel(services.Azure);
        Sources = SqlServerTools.Sources(services);
        Source = Sources.FirstOrDefault();
        Target = Sources.OrderByDescending(s => AzureFirewall.IsAzureHost(s.Host, services.Azure.Clouds)).FirstOrDefault(); // the first on an Azure server
        BacpacFile = Path.Combine(services.Paths.Cache, "deploy-to-azure", "database.bacpac");
    }

    public override string? TabIcon => "Cloud";

    public AzureScopeViewModel Scope { get; }

    public IReadOnlyList<DataSource> Sources { get; }

    [ObservableProperty]
    public partial DataSource? Source { get; set; }

    [ObservableProperty] public partial string SourceDatabase { get; set; } = string.Empty;
    [ObservableProperty] public partial DataSource? Target { get; set; }
    [ObservableProperty] public partial string TargetDatabase { get; set; } = string.Empty;
    [ObservableProperty] public partial bool AddFirewallRule { get; set; }
    [ObservableProperty] public partial string ClientIp { get; set; } = string.Empty;
    [ObservableProperty] public partial string BacpacFile { get; set; }
    [ObservableProperty] public partial string Output { get; set; } = string.Empty;
    [ObservableProperty] public partial string? Status { get; set; }
    [ObservableProperty] public partial bool StatusIsError { get; set; }

    partial void OnSourceChanged(DataSource? value) => SourceDatabase = value!.Database ?? string.Empty; // the list never chooses "none"

    private void Step(string text) => Output += (Output.Length == 0 ? string.Empty : Environment.NewLine) + text;

    /// <summary>Runs the steps: the firewall rule, the export, the import.</summary>
    [RelayCommand]
    public async Task Deploy()
    {
        var database = SourceDatabase.Trim();
        var targetDatabase = TargetDatabase.Trim() is { Length: > 0 } named ? named : database;
        var file = BacpacFile.Trim();
        if (Source is not { } source || Target is not { } target || database.Length == 0 || file.Length == 0)
        {
            Say(Loc.Instance["ToAzure.Incomplete"], true);
            return;
        }

        IsBusy = true;
        Output = string.Empty;
        Say(Loc.Instance["ToAzure.Working"]);
        try
        {
            if (AddFirewallRule)
            {
                var arm = Scope.Arm();
                var server = await arm.FindServerAsync(target.Host).ConfigureAwait(true) ?? throw new CloudServiceException(Loc.Instance.Format("Firewall.NotFound", target.Host));
                var ip = ClientIp.Trim();
                if (!AzureFirewall.IsRange(ip, ip))
                {
                    throw new CloudServiceException(Loc.Instance["Firewall.BadRange"]);
                }

                await arm.AddFirewallRuleAsync(server, "DUDE-deploy", ip, ip).ConfigureAwait(true);
                Step(Loc.Instance.Format("ToAzure.FirewallDone", server.Name, ip));
            }

            if (!await SqlServerTools.ReadyAsync(_services).ConfigureAwait(true))
            {
                Say(Loc.Instance["SqlTools.Declined"], true);
                return;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
            await SqlServerTools.WithConnectionAsync(_services, source, null, async connection =>
            {
                await DacTasks.ExportBacpacAsync(connection, database, file).ConfigureAwait(true);
                return 0;
            }).ConfigureAwait(true);
            Step(Loc.Instance.Format("ToAzure.Exported", database, file));
            await SqlServerTools.WithConnectionAsync(_services, target, null, async connection =>
            {
                await DacTasks.ImportBacpacAsync(file, connection, targetDatabase).ConfigureAwait(true);
                return 0;
            }).ConfigureAwait(true);
            Step(Loc.Instance.Format("ToAzure.Imported", targetDatabase, target.Name));
            Say(Loc.Instance.Format("ToAzure.Done", database, target.Name));
        }
        catch (Exception e) when (SqlServerTools.Recoverable(e))
        {
            Step(e.Message);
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

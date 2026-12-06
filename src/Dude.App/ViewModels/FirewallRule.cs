using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.Core.CloudServices;

namespace Dude.App.ViewModels;

/// <summary>
/// Adds a firewall rule to an Azure SQL, PostgreSQL or MySQL server through Resource Manager: this computer's address
/// (or a range) and a description that names the rule. Opened when a server turned a connection away (the connection
/// is then tried again), or from the Azure explorer.
/// </summary>
public sealed partial class FirewallRuleViewModel : DudeDocument
{
    public const string KindName = "azure-firewall";

    private readonly AppServices _services;
    private readonly TaskCompletionSource<bool> _result = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private AzureResource? _server;

    /// <summary>For a connection the server refused: its host and the address the server saw.</summary>
    public FirewallRuleViewModel(AppServices services, string host, string? clientIp, bool retries)
        : base(KindName, $"{KindName}:{host}", Loc.Instance.Format("Firewall.Title", host), null)
    {
        _services = services;
        Scope = new AzureScopeViewModel(services.Azure);
        Host = host;
        StartIp = EndIp = clientIp ?? string.Empty;
        Retries = retries;
        Description = Loc.Instance["Firewall.DefaultDescription"];
    }

    /// <summary>For a server chosen in the Azure explorer.</summary>
    public FirewallRuleViewModel(AppServices services, AzureResource server, LinkedAccount account, string? tenant)
        : this(services, server.Host!, null, false)
    {
        _server = server;
        Scope.Account = account;
        Scope.Tenant = Scope.Tenants.FirstOrDefault(t => t.Id == tenant) ?? Scope.Tenant;
    }

    public override string? TabIcon => "Cloud";

    public AzureScopeViewModel Scope { get; }

    public string Host { get; }

    /// <summary>The connection is tried again once the rule exists.</summary>
    public bool Retries { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RuleName))]
    public partial string Description { get; set; }

    [ObservableProperty] public partial string StartIp { get; set; }
    [ObservableProperty] public partial string EndIp { get; set; }
    [ObservableProperty] public partial string? Status { get; set; }
    [ObservableProperty] public partial bool StatusIsError { get; set; }

    /// <summary>The name the rule gets (rules have no description of their own).</summary>
    public string RuleName => AzureFirewall.RuleName(Description);

    /// <summary>True once a rule was added; false when the user gave up.</summary>
    public Task<bool> Result => _result.Task;

    /// <summary>Closes the tab (set by the main window).</summary>
    public Action<FirewallRuleViewModel> Close { get; set; } = _ => { };

    [RelayCommand]
    public async Task AddRule()
    {
        var start = StartIp.Trim();
        var end = EndIp.Trim().Length == 0 ? start : EndIp.Trim();
        if (!AzureFirewall.IsRange(start, end))
        {
            Say(Loc.Instance["Firewall.BadRange"], true);
            return;
        }

        IsBusy = true;
        Say(Loc.Instance["Firewall.Adding"]);
        try
        {
            var arm = Scope.Arm();
            var server = _server ??= await arm.FindServerAsync(Host).ConfigureAwait(true) ?? throw new CloudServiceException(Loc.Instance.Format("Firewall.NotFound", Host));
            await arm.AddFirewallRuleAsync(server, RuleName, start, end).ConfigureAwait(true);
            Say(Loc.Instance.Format("Firewall.Added", RuleName, server.Name));
            _result.TrySetResult(true);
            if (Retries)
            {
                Close(this);
            }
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

    [RelayCommand]
    public void Cancel()
    {
        Abandon();
        Close(this);
    }

    /// <summary>The tab closed: a connection waiting for the rule gives up.</summary>
    public void Abandon() => _result.TrySetResult(false);

    private void Say(string text, bool error = false)
    {
        Status = text;
        StatusIsError = error;
    }
}

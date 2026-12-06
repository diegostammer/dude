using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.Core.Connections;

namespace Dude.App.ViewModels;

/// <summary>A shared profile in the manager's list, with how many data sources use it.</summary>
public sealed record ProfileItem(Guid Id, string Name, int DataSources)
{
    public string Usage => DataSources.ToString(System.Globalization.CultureInfo.CurrentCulture);
}

/// <summary>
/// The shared connection profiles manager: network profiles (SSH, proxy and tunnel command used by several data
/// sources) and credential profiles (a user and where its password comes from).
/// </summary>
public sealed partial class ConnectionProfilesViewModel : DudeDocument
{
    public const string KindName = "connection-profiles";

    private readonly AppServices _services;

    public ConnectionProfilesViewModel(AppServices services)
        : base(KindName, KindName, Loc.Instance["Profiles.Title"], "Profiles.Title")
    {
        _services = services;
        Network = new NetworkSettingsEditor(services, editsSecrets: false);
        // A secret manager needs the secret's name, which only a data source's own credentials can hold.
        PasswordSources = [.. Enum.GetValues<PasswordSource>().Where(p => p != PasswordSource.SecretManager).Select(p => new Option<PasswordSource>(p, Loc.Instance["PasswordSource." + p]))];
        CredentialSource = PasswordSources[0];
        services.DataSources.Changed += (_, _) => Reload();
        Reload();
    }

    public override string? TabIcon => "Network";

    /// <summary>Asks for a file path (title, current value); null when cancelled.</summary>
    public Func<string, string?, Task<string?>>? AskPath
    {
        get => Network.AskPath;
        set => Network.AskPath = value;
    }

    /// <summary>Asks a yes/no question; null answers yes.</summary>
    public Func<string, string, Task<bool>>? Confirm { get; set; }

    public ObservableCollection<ProfileItem> NetworkProfiles { get; } = [];

    public ObservableCollection<ProfileItem> CredentialProfiles { get; } = [];

    /// <summary>The selected network profile's SSH, proxy and tunnel.</summary>
    public NetworkSettingsEditor Network { get; }

    public IReadOnlyList<Option<PasswordSource>> PasswordSources { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNetworkProfile))]
    public partial ProfileItem? SelectedNetwork { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCredentialProfile))]
    public partial ProfileItem? SelectedCredential { get; set; }

    public bool HasNetworkProfile => SelectedNetwork is not null;

    public bool HasCredentialProfile => SelectedCredential is not null;

    [ObservableProperty] public partial string NetworkName { get; set; } = string.Empty;
    [ObservableProperty] public partial string CredentialName { get; set; } = string.Empty;
    [ObservableProperty] public partial string? CredentialUser { get; set; }
    [ObservableProperty] public partial Option<PasswordSource> CredentialSource { get; set; }

    [ObservableProperty] public partial string? Status { get; set; }
    [ObservableProperty] public partial bool StatusIsError { get; set; }

    partial void OnSelectedNetworkChanged(ProfileItem? value)
    {
        if (_services.DataSources.NetworkProfile(value?.Id) is { } profile)
        {
            NetworkName = profile.Name;
            Network.Load(profile.Ssh, profile.Proxy, profile.Tunnel);
        }
    }

    partial void OnSelectedCredentialChanged(ProfileItem? value)
    {
        if (_services.DataSources.CredentialProfile(value?.Id) is { } profile)
        {
            CredentialName = profile.Name;
            CredentialUser = profile.User;
            CredentialSource = PasswordSources.First(p => p.Value == profile.PasswordSource);
        }
    }

    /// <summary>Reads the profiles again, keeping the selections.</summary>
    public void Reload()
    {
        var network = SelectedNetwork?.Id;
        var credential = SelectedCredential?.Id;
        var store = _services.DataSources;
        NetworkProfiles.Clear();
        foreach (var profile in store.NetworkProfiles)
        {
            NetworkProfiles.Add(new ProfileItem(profile.Id, profile.Name, store.All.Count(d => d.NetworkProfileId == profile.Id)));
        }

        CredentialProfiles.Clear();
        foreach (var profile in store.CredentialProfiles)
        {
            CredentialProfiles.Add(new ProfileItem(profile.Id, profile.Name, store.All.Count(d => d.CredentialProfileId == profile.Id)));
        }

        SelectedNetwork = NetworkProfiles.FirstOrDefault(p => p.Id == network) ?? NetworkProfiles.FirstOrDefault();
        SelectedCredential = CredentialProfiles.FirstOrDefault(p => p.Id == credential) ?? CredentialProfiles.FirstOrDefault();
    }

    [RelayCommand]
    public void AddNetwork()
    {
        var profile = _services.DataSources.SaveNetworkProfile(new NetworkProfile { Name = UniqueName(Loc.Instance["Profiles.NewNetwork"], NetworkProfiles) });
        SelectedNetwork = NetworkProfiles.First(p => p.Id == profile.Id);
        Status = null;
    }

    [RelayCommand]
    public void AddCredential()
    {
        var profile = _services.DataSources.SaveCredentialProfile(new CredentialProfile { Name = UniqueName(Loc.Instance["Profiles.NewCredential"], CredentialProfiles) });
        SelectedCredential = CredentialProfiles.First(p => p.Id == profile.Id);
        Status = null;
    }

    [RelayCommand]
    public void SaveNetwork()
    {
        if (SelectedNetwork is not { } item || _services.DataSources.NetworkProfile(item.Id) is not { } profile)
        {
            return;
        }

        if (NetworkName.Trim().Length == 0)
        {
            Fail(Loc.Instance["Profiles.NameRequired"]);
            return;
        }

        if (Network.Build(Fail) is not { } built)
        {
            return;
        }

        _services.DataSources.SaveNetworkProfile(profile with { Name = NetworkName.Trim(), Ssh = built.Ssh, Proxy = built.Proxy, Tunnel = built.Tunnel });
        Saved();
    }

    [RelayCommand]
    public void SaveCredential()
    {
        if (SelectedCredential is not { } item || _services.DataSources.CredentialProfile(item.Id) is not { } profile)
        {
            return;
        }

        if (CredentialName.Trim().Length == 0)
        {
            Fail(Loc.Instance["Profiles.NameRequired"]);
            return;
        }

        _services.DataSources.SaveCredentialProfile(profile with { Name = CredentialName.Trim(), User = NetworkSettingsEditor.Blank(CredentialUser), PasswordSource = CredentialSource.Value });
        Saved();
    }

    [RelayCommand]
    public async Task DeleteNetwork()
    {
        if (SelectedNetwork is { } item && await Ask(item).ConfigureAwait(true))
        {
            _services.DataSources.RemoveNetworkProfile(item.Id);
            Status = null;
        }
    }

    [RelayCommand]
    public async Task DeleteCredential()
    {
        if (SelectedCredential is { } item && await Ask(item).ConfigureAwait(true))
        {
            _services.DataSources.RemoveCredentialProfile(item.Id);
            Status = null;
        }
    }

    private Task<bool> Ask(ProfileItem item) =>
        Confirm is { } confirm ? confirm(Loc.Instance["Profiles.Delete"], Loc.Instance.Format("Profiles.DeleteConfirm", item.Name, item.DataSources)) : Task.FromResult(true);

    private static string UniqueName(string name, IEnumerable<ProfileItem> existing)
    {
        var candidate = name;
        for (var i = 2; existing.Any(p => string.Equals(p.Name, candidate, StringComparison.OrdinalIgnoreCase)); i++)
        {
            candidate = $"{name} ({i})";
        }

        return candidate;
    }

    private void Saved()
    {
        Status = Loc.Instance["Profiles.Saved"];
        StatusIsError = false;
    }

    private void Fail(string message)
    {
        Status = message;
        StatusIsError = true;
    }
}

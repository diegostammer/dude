using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.Core.Connections;
using Dude.Sdk.Connections;

namespace Dude.App.ViewModels;

/// <summary>
/// Connection variants in the editor: the form shows the connection settings (server, user and password, TLS, SSH,
/// proxy, network and credential profiles) of the data source itself or of one of its named variants; the other
/// fields are shared. Each variant keeps its own secrets.
/// </summary>
public sealed partial class DataSourceEditorViewModel
{
    /// <summary>The connection settings and typed secrets of the data source itself (key "") or of a variant.</summary>
    private sealed record VariantDraft(ConnectionVariant Settings, string? Password, string? ClientKeyPassword, IReadOnlyList<string?> HopSecrets, string? ProxyPassword,
        string? HttpTunnelToken, string? HttpTunnelPassword);

    private readonly Dictionary<string, VariantDraft> _drafts = new(StringComparer.Ordinal);

    private bool _switching;

    /// <summary>The variant the form shows ("" for the data source's own settings).</summary>
    private string _edited = string.Empty;

    /// <summary>"Default settings" and the variants, in their order.</summary>
    public ObservableCollection<Option<string?>> VariantChoices { get; } = [];

    /// <summary>What the form shows: the data source's own settings (null value) or a variant's.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEditingVariant), nameof(IsEditingActive))]
    public partial Option<string?>? EditedVariant { get; set; }

    /// <summary>The variant new connections use (null: the data source's own settings).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActiveVariantText), nameof(IsEditingActive))]
    public partial string? ActiveVariant { get; set; }

    public bool IsEditingVariant => _edited.Length > 0;

    /// <summary>The form shows the settings new connections use.</summary>
    public bool IsEditingActive => _edited == (ActiveVariant ?? string.Empty);

    public string ActiveVariantText => Loc.Instance.Format("Variants.Active", ActiveVariant ?? Loc.Instance["Variants.Default"]);

    private void LoadVariants(DataSource source)
    {
        _drafts.Clear();
        VariantChoices.Clear();
        VariantChoices.Add(new(null, Loc.Instance["Variants.Default"]));
        _drafts[string.Empty] = DraftFromStore(string.Empty, source);
        foreach (var variant in source.Variants)
        {
            _drafts[variant.Name] = DraftFromStore(variant.Name, variant.ApplyTo(source));
            VariantChoices.Add(new(variant.Name, variant.Name));
        }

        ActiveVariant = source.ActiveVariant is { Length: > 0 } active && _drafts.ContainsKey(active) ? active : null;
        Select(VariantChoices[0]);
    }

    /// <summary>The saved connection settings and secrets of the data source itself or of one variant.</summary>
    private VariantDraft DraftFromStore(string name, DataSource applied) => new(
        ConnectionVariant.From(name, applied),
        _services.Secrets.Get(applied.SecretKey) ?? _services.SessionSecrets.Get(applied.SecretKey),
        _services.Secrets.Get(ConnectionManager.TlsKeySecretKey(applied)),
        [.. applied.Ssh.Hops.Select((_, i) => _services.Secrets.Get(applied.SshSecretKey(i)))],
        _services.Secrets.Get(ConnectionManager.ProxySecretKey(applied)),
        _services.Secrets.Get(ConnectionManager.HttpTunnelTokenKey(applied)),
        _services.Secrets.Get(ConnectionManager.HttpTunnelPasswordKey(applied)));

    /// <summary>The form's connection settings and secrets under <paramref name="name"/>; null when the form does not build.</summary>
    private VariantDraft? Capture(string name) => Build() is { } built ? Capture(name, built) : null;

    private VariantDraft Capture(string name, DataSource built) => new(ConnectionVariant.From(name, built), Password, ClientKeyPassword,
        [.. Network.Hops.Where(h => h.Host.Trim().Length > 0).Select(h => h.Secret)], Network.ProxyPassword, Network.HttpTunnelToken, Network.HttpTunnelPassword);

    /// <summary>Shows <paramref name="choice"/> in the selector without taking the form's values anywhere.</summary>
    private void Select(Option<string?> choice)
    {
        _edited = choice.Value ?? string.Empty;
        _switching = true;
        EditedVariant = choice;
        _switching = false;
    }

    partial void OnEditedVariantChanged(Option<string?>? oldValue, Option<string?>? newValue)
    {
        if (_switching)
        {
            return;
        }

        if (newValue is null || Capture(_edited) is not { } current)
        {
            // Nothing chosen, or the form does not build (its problem is in the status): it keeps showing what it showed.
            Select(oldValue!);
            return;
        }

        _drafts[_edited] = current;
        _edited = newValue.Value ?? string.Empty;
        Show(_drafts[_edited]);
    }

    /// <summary>Puts a draft's connection settings and secrets into the form.</summary>
    private void Show(VariantDraft draft)
    {
        var v = draft.Settings;
        Host = v.Transport == Transport.Socket ? v.SocketPath ?? v.Host : v.Host;
        Port = v.Port?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
        User = v.User;
        Password = draft.Password;
        PasswordSourceChoice = PasswordSources.First(p => p.Value == v.PasswordSource);
        PasswordCommand = v.PasswordCommand;
        CredentialProfile = CredentialProfiles.FirstOrDefault(p => p.Value == v.CredentialProfileId) ?? CredentialProfiles[0];
        NetworkProfile = NetworkProfiles.FirstOrDefault(p => p.Value == v.NetworkProfileId) ?? NetworkProfiles[0];
        Tls = v.Tls.Mode;
        RootCertificate = v.Tls.RootCertificate;
        ClientCertificate = v.Tls.ClientCertificate;
        ClientKey = v.Tls.ClientKey;
        ClientKeyPassword = draft.ClientKeyPassword;
        UseSystemTrustStore = v.Tls.UseSystemTrustStore;
        TlsVersion = TlsVersions.FirstOrDefault(t => t.Value == v.Tls.MinimumProtocol) ?? TlsVersions[0];
        Network.Load(v.Ssh, v.Proxy, v.Tunnel, i => draft.HopSecrets[i], draft.ProxyPassword); // one secret per hop, as both drafts take them
        Network.LoadHttpTunnel(v.HttpTunnel, draft.HttpTunnelToken, draft.HttpTunnelPassword);
    }

    /// <summary>Adds a variant that starts as a copy of the settings shown, and shows it.</summary>
    [RelayCommand]
    public async Task AddVariant()
    {
        if (AskText is null || await AskText(Loc.Instance["Variants.Add"], string.Empty).ConfigureAwait(true) is not { } typed
            || VariantName(typed) is not { } name || Capture(_edited) is not { } current)
        {
            return;
        }

        _drafts[_edited] = current;
        _drafts[name] = current with { Settings = current.Settings with { Name = name } };
        var choice = new Option<string?>(name, name);
        VariantChoices.Add(choice);
        Select(choice);
        Status = Loc.Instance.Format("Variants.Added", name);
        StatusIsError = false;
    }

    /// <summary>Renames the variant shown (the active one follows).</summary>
    [RelayCommand]
    public async Task RenameVariant()
    {
        var old = _edited;
        if (old.Length == 0 || AskText is null
            || await AskText(Loc.Instance["Variants.Rename"], old).ConfigureAwait(true) is not { } typed || typed.Trim() == old
            || VariantName(typed) is not { } name)
        {
            return;
        }

        _drafts[name] = _drafts[old] with { Settings = _drafts[old].Settings with { Name = name } };
        _drafts.Remove(old);
        var choice = new Option<string?>(name, name);
        var index = VariantChoices.IndexOf(VariantChoices.First(c => c.Value == old));
        _switching = true;
        VariantChoices[index] = choice; // the selector lets go of the old item first
        _switching = false;
        Select(choice);
        if (ActiveVariant == old)
        {
            ActiveVariant = name;
        }
    }

    /// <summary>Removes the variant shown, after asking, and shows the data source's own settings.</summary>
    [RelayCommand]
    public async Task DeleteVariant()
    {
        var name = _edited;
        if (name.Length == 0
            || (Confirm is { } confirm && !await confirm(Loc.Instance["Variants.Delete"], Loc.Instance.Format("Variants.DeleteQuestion", name)).ConfigureAwait(true)))
        {
            return;
        }

        _drafts.Remove(name);
        Select(VariantChoices[0]);
        _switching = true;
        VariantChoices.Remove(VariantChoices.First(c => c.Value == name));
        _switching = false;
        Show(_drafts[string.Empty]);
        if (ActiveVariant == name)
        {
            ActiveVariant = null;
        }
    }

    /// <summary>New connections (after saving) use the settings shown.</summary>
    [RelayCommand]
    public void UseVariant() => ActiveVariant = _edited.Length > 0 ? _edited : null;

    /// <summary>A trimmed name no other variant (nor "Default settings") has; null, with the reason in the status, otherwise.</summary>
    private string? VariantName(string typed)
    {
        var name = typed.Trim();
        if (name.Length == 0 || _drafts.ContainsKey(name) || VariantChoices.Any(c => string.Equals(c.Label, name, StringComparison.OrdinalIgnoreCase)))
        {
            Fail(Loc.Instance["Variants.NameTaken"]);
            return null;
        }

        return name;
    }

    /// <summary>The data source to save: the shared fields of the form, the data source's own connection settings, its variants and the active one.</summary>
    private DataSource? BuildWithVariants()
    {
        if (Build() is not { } built)
        {
            return null;
        }

        _drafts[_edited] = Capture(_edited, built);
        return _drafts[string.Empty].Settings.ApplyTo(built) with
        {
            VariantName = null,
            Variants = [.. VariantChoices.Skip(1).Select(c => _drafts[c.Value!].Settings)],
            ActiveVariant = ActiveVariant,
        };
    }

    /// <summary>Stores the secrets of the data source and of each variant, and forgets those of removed variants.</summary>
    private void StoreVariantSecrets(DataSource saved)
    {
        foreach (var removed in _original.Variants.Where(v => saved.Variants.All(s => s.Name != v.Name)))
        {
            DataSourceStore.ForgetSecrets(removed.ApplyTo(_original), _services.Secrets);
            NetworkSettingsEditor.Store(_services.Secrets, ConnectionManager.TlsKeySecretKey(removed.ApplyTo(_original)), null);
            NetworkSettingsEditor.Store(_services.Secrets, ConnectionManager.ProxySecretKey(removed.ApplyTo(_original)), null);
        }

        StoreDraft(saved, _drafts[string.Empty]);
        foreach (var variant in saved.Variants)
        {
            StoreDraft(variant.ApplyTo(saved), _drafts[variant.Name]);
        }

        StoreExtraSecrets(saved);
    }

    /// <summary>Stores a draft's secrets under the keys of <paramref name="keys"/>, as the password storage choice says.</summary>
    private void StoreDraft(DataSource keys, VariantDraft draft)
    {
        _services.Secrets.Delete(keys.SecretKey);
        _services.SessionSecrets.Delete(keys.SecretKey);
        if (Storage != PasswordStorage.Never && draft.Settings.PasswordSource == PasswordSource.Saved && !string.IsNullOrEmpty(draft.Password))
        {
            (Storage == PasswordStorage.UntilRestart ? _services.SessionSecrets : _services.Secrets).Set(keys.SecretKey, draft.Password);
        }

        NetworkSettingsEditor.Store(_services.Secrets, ConnectionManager.TlsKeySecretKey(keys), draft.ClientKeyPassword);
        for (var i = 0; i < draft.HopSecrets.Count; i++)
        {
            NetworkSettingsEditor.Store(_services.Secrets, keys.SshSecretKey(i), draft.HopSecrets[i]);
        }

        NetworkSettingsEditor.Store(_services.Secrets, ConnectionManager.ProxySecretKey(keys), draft.ProxyPassword);
        NetworkSettingsEditor.Store(_services.Secrets, ConnectionManager.HttpTunnelTokenKey(keys), draft.HttpTunnelToken);
        NetworkSettingsEditor.Store(_services.Secrets, ConnectionManager.HttpTunnelPasswordKey(keys), draft.HttpTunnelPassword);
    }
}

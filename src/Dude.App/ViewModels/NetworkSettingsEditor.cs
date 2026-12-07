using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.Core.Connections;

namespace Dude.App.ViewModels;

/// <summary>A choice in a drop-down: a value and the text shown for it.</summary>
public sealed record Option<T>(T Value, string Label)
{
    public override string ToString() => Label;
}

/// <summary>One SSH hop being edited (hops in order form the jump chain).</summary>
public sealed partial class SshHopItem : ObservableObject
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Label))]
    public partial string Host { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Label))]
    public partial string Port { get; set; } = "22";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Label))]
    public partial string? User { get; set; }

    [ObservableProperty] public partial SshAuth Auth { get; set; } = SshAuth.KeyFile;

    [ObservableProperty] public partial string? KeyFile { get; set; }

    /// <summary>Password or key passphrase (kept in the secret store, never in the data source).</summary>
    [ObservableProperty] public partial string? Secret { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFingerprint), nameof(FingerprintText))]
    public partial string? Fingerprint { get; set; }

    public bool HasFingerprint => Fingerprint is not null;

    public string FingerprintText => Fingerprint ?? Loc.Instance["Ssh.NoFingerprint"];

    /// <summary>"user@host:port" as the list shows it.</summary>
    public string Label => (string.IsNullOrWhiteSpace(User) ? string.Empty : User.Trim() + "@")
        + (string.IsNullOrWhiteSpace(Host) ? Loc.Instance["Ssh.NewHop"] : Host.Trim()) + ":" + Port;

    public static SshHopItem From(SshHop hop) => new()
    {
        Host = hop.Host,
        Port = hop.Port.ToString(CultureInfo.InvariantCulture),
        User = hop.User,
        Auth = hop.Auth,
        KeyFile = hop.KeyFile,
        Fingerprint = hop.HostKeyFingerprint,
    };
}

/// <summary>
/// The SSH tunnel, proxy and tunnel command of a data source or a shared network profile, as a form. The data source
/// editor also edits the secrets (SSH passwords, proxy password); a profile has none of its own.
/// </summary>
public sealed partial class NetworkSettingsEditor : ObservableObject
{
    private readonly AppServices _services;
    private TunnelCommand _tunnel = new();

    public NetworkSettingsEditor(AppServices services, bool editsSecrets)
    {
        _services = services;
        EditsSecrets = editsSecrets;
        SshClient = SshClients[0];
        TunnelTemplates =
        [
            new(TunnelCommand.Kubernetes("service/my-database", "default", 5432), Loc.Instance["Tunnel.Kubernetes"]),
            new(TunnelCommand.AwsSsm("i-0123456789abcdef0", "my-db.internal", 5432), Loc.Instance["Tunnel.AwsSsm"]),
            new(TunnelCommand.CloudSqlProxy("project:region:instance"), Loc.Instance["Tunnel.CloudSql"]),
        ];
    }

    /// <summary>Asks for a file path (title, current value); null when cancelled.</summary>
    public Func<string, string?, Task<string?>>? AskPath { get; set; }

    /// <summary>Whether the secret fields are shown (data sources) or not (shared profiles).</summary>
    public bool EditsSecrets { get; }

    public IReadOnlyList<SshAuth> AuthOptions { get; } = Enum.GetValues<SshAuth>();

    public IReadOnlyList<ProxyKind> ProxyKinds { get; } = Enum.GetValues<ProxyKind>();

    /// <summary>Ready-made tunnel commands with placeholders to edit.</summary>
    public IReadOnlyList<Option<TunnelCommand>> TunnelTemplates { get; }

    /// <summary>Host aliases from ~/.ssh/config, offered while typing an SSH host.</summary>
    public IReadOnlyList<string> SshConfigHosts => _services.SshConfig.Hosts;

    public ObservableCollection<SshHopItem> Hops { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasHop), nameof(SshConfigHint), nameof(AgentKeys))]
    public partial SshHopItem? SelectedHop { get; set; }

    public bool HasHop => SelectedHop is not null;

    [ObservableProperty] public partial bool SshEnabled { get; set; }

    /// <summary>DUDE's SSH client, OpenSSH's ssh or PuTTY's plink.</summary>
    [ObservableProperty] public partial Option<SshClientKind> SshClient { get; set; } = null!;

    public IReadOnlyList<Option<SshClientKind>> SshClients { get; } =
        [.. Enum.GetValues<SshClientKind>().Select(k => new Option<SshClientKind>(k, Loc.Instance["Ssh.Client." + k]))];
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SshConfigHint))]
    public partial bool UseSshConfig { get; set; } = true;
    [ObservableProperty] public partial string KeepAlive { get; set; } = "30";
    [ObservableProperty] public partial string Timeout { get; set; } = "15";
    [ObservableProperty] public partial string LocalPort { get; set; } = "0";
    [ObservableProperty] public partial bool ExposeToNetwork { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProxy))]
    public partial ProxyKind ProxyKind { get; set; }

    [ObservableProperty] public partial string ProxyHost { get; set; } = string.Empty;
    [ObservableProperty] public partial string ProxyPort { get; set; } = "1080";
    [ObservableProperty] public partial string? ProxyUser { get; set; }
    [ObservableProperty] public partial string? ProxyPassword { get; set; }

    public bool HasProxy => ProxyKind != ProxyKind.None;

    [ObservableProperty] public partial bool TunnelEnabled { get; set; }
    [ObservableProperty] public partial string TunnelCommandText { get; set; } = string.Empty;
    [ObservableProperty] public partial string? TunnelReadyText { get; set; }
    [ObservableProperty] public partial string TunnelTimeout { get; set; } = "30";

    /// <summary>A tunnel through DUDE's script on a web server (instead of SSH or a tunnel command).</summary>
    [ObservableProperty] public partial bool HttpTunnelEnabled { get; set; }

    [ObservableProperty] public partial string HttpTunnelUrl { get; set; } = string.Empty;

    /// <summary>The token the script was saved with (kept in the secret store).</summary>
    [ObservableProperty] public partial string? HttpTunnelToken { get; set; }

    [ObservableProperty] public partial bool HttpTunnelBase64 { get; set; }

    [ObservableProperty] public partial string? HttpTunnelUser { get; set; }

    /// <summary>The password for HTTP basic authentication (kept in the secret store).</summary>
    [ObservableProperty] public partial string? HttpTunnelPassword { get; set; }

    [ObservableProperty] public partial bool HttpTunnelVerifyCertificate { get; set; } = true;

    /// <summary>The template last picked (it fills the command fields).</summary>
    [ObservableProperty] public partial Option<TunnelCommand>? TunnelTemplate { get; set; }

    // An SSH tunnel, a tunnel command and an HTTP tunnel are alternatives: turning one on turns the others off.
    partial void OnSshEnabledChanged(bool value)
    {
        if (value)
        {
            TunnelEnabled = false;
            HttpTunnelEnabled = false;
        }
    }

    partial void OnTunnelEnabledChanged(bool value)
    {
        if (value)
        {
            SshEnabled = false;
            HttpTunnelEnabled = false;
        }
    }

    partial void OnHttpTunnelEnabledChanged(bool value)
    {
        if (value)
        {
            SshEnabled = false;
            TunnelEnabled = false;
        }
    }

    partial void OnTunnelTemplateChanged(Option<TunnelCommand>? value)
    {
        if (value is null)
        {
            return;
        }

        TunnelEnabled = true;
        TunnelCommandText = value.Value.Command;
        TunnelReadyText = value.Value.ReadyText;
        TunnelTimeout = value.Value.StartTimeoutSeconds.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>What ~/.ssh/config says about the selected hop's host, when it is an alias there.</summary>
    public string? SshConfigHint
    {
        get
        {
            if (!UseSshConfig || SelectedHop is not { Host.Length: > 0 } hop)
            {
                return null;
            }

            var found = _services.SshConfig.Resolve(hop.Host.Trim());
            if (found.HostName is null && found.User is null && found.Port is null && found.IdentityFiles.Count == 0 && found.ProxyJump.Count == 0)
            {
                return null;
            }

            var parts = new List<string> { $"{(found.User is null ? string.Empty : found.User + "@")}{found.HostName ?? hop.Host.Trim()}:{found.Port ?? 22}" };
            parts.AddRange(found.IdentityFiles);
            if (found.ProxyJump.Count > 0)
            {
                parts.Add(Loc.Instance.Format("Ssh.Via", string.Join(", ", found.ProxyJump)));
            }

            return Loc.Instance.Format("Ssh.FromConfig", string.Join(" · ", parts));
        }
    }

    /// <summary>The keys the SSH agent offers (shown for agent authentication).</summary>
    public string AgentKeys
    {
        get
        {
            if (_services.SshAgent is not { } agent)
            {
                return Loc.Instance["Ssh.NoAgent"];
            }

            try
            {
                var keys = agent.ListIdentities();
                return keys.Count == 0
                    ? Loc.Instance["Ssh.AgentEmpty"]
                    : Loc.Instance.Format("Ssh.AgentKeys", string.Join(", ", keys.Select(k => $"{k.Comment} ({k.Algorithm})")));
            }
            catch (Exception e) when (e is IOException or ConnectionException or System.Net.Sockets.SocketException or UnauthorizedAccessException)
            {
                return Loc.Instance["Ssh.NoAgent"];
            }
        }
    }

    [RelayCommand]
    public void AddHop()
    {
        var hop = new SshHopItem();
        hop.PropertyChanged += OnHopChanged;
        Hops.Add(hop);
        SelectedHop = hop;
        SshEnabled = true;
    }

    [RelayCommand]
    public void RemoveHop()
    {
        if (SelectedHop is not { } hop)
        {
            return;
        }

        var index = Hops.IndexOf(hop);
        Hops.Remove(hop);
        SelectedHop = Hops.Count == 0 ? null : Hops[Math.Min(index, Hops.Count - 1)];
    }

    /// <summary>Forgets the trusted host key of the selected hop: the next connection asks again.</summary>
    [RelayCommand]
    public void ForgetHostKey() => SelectedHop?.Fingerprint = null;

    [RelayCommand]
    public async Task BrowseKey()
    {
        if (SelectedHop is { } hop && AskPath is not null && await AskPath(Loc.Instance["DataSource.SshKey"], hop.KeyFile).ConfigureAwait(true) is { } path)
        {
            hop.KeyFile = path;
        }
    }

    private void OnHopChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (sender == SelectedHop && e.PropertyName == nameof(SshHopItem.Host))
        {
            OnPropertyChanged(nameof(SshConfigHint));
        }
    }

    /// <summary>Fills the form; <paramref name="secret"/> gives the saved secret of hop i.</summary>
    public void Load(SshSettings ssh, ProxySettings proxy, TunnelCommand tunnel, Func<int, string?>? secret = null, string? proxyPassword = null)
    {
        ArgumentNullException.ThrowIfNull(ssh);
        ArgumentNullException.ThrowIfNull(proxy);
        ArgumentNullException.ThrowIfNull(tunnel);
        Hops.Clear();
        for (var i = 0; i < ssh.Hops.Count; i++)
        {
            var item = SshHopItem.From(ssh.Hops[i]);
            item.Secret = secret?.Invoke(i);
            item.PropertyChanged += OnHopChanged;
            Hops.Add(item);
        }

        SelectedHop = Hops.FirstOrDefault();
        SshEnabled = ssh.Enabled;
        SshClient = SshClients.First(c => c.Value == ssh.Client);
        UseSshConfig = ssh.UseSshConfig;
        KeepAlive = ssh.KeepAliveSeconds.ToString(CultureInfo.InvariantCulture);
        Timeout = ssh.TimeoutSeconds.ToString(CultureInfo.InvariantCulture);
        LocalPort = ssh.LocalPort.ToString(CultureInfo.InvariantCulture);
        ExposeToNetwork = ssh.ExposeToNetwork;
        ProxyKind = proxy.Kind;
        ProxyHost = proxy.Host;
        ProxyPort = proxy.Port.ToString(CultureInfo.InvariantCulture);
        ProxyUser = proxy.User;
        ProxyPassword = proxyPassword;
        _tunnel = tunnel;
        TunnelTemplate = null;
        TunnelEnabled = tunnel.Enabled;
        TunnelCommandText = tunnel.Command;
        TunnelReadyText = tunnel.ReadyText;
        TunnelTimeout = tunnel.StartTimeoutSeconds.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>Fills the HTTP tunnel's fields (a data source's), with its saved token and password.</summary>
    public void LoadHttpTunnel(HttpTunnelSettings settings, string? token, string? password)
    {
        ArgumentNullException.ThrowIfNull(settings);
        HttpTunnelEnabled = settings.Enabled;
        HttpTunnelUrl = settings.Url;
        HttpTunnelToken = token;
        HttpTunnelBase64 = settings.Base64;
        HttpTunnelUser = settings.User;
        HttpTunnelPassword = password;
        HttpTunnelVerifyCertificate = settings.VerifyCertificate;
    }

    /// <summary>The HTTP tunnel as the form describes it.</summary>
    public HttpTunnelSettings BuildHttpTunnel() => new()
    {
        Enabled = HttpTunnelEnabled,
        Url = HttpTunnelUrl.Trim(),
        Base64 = HttpTunnelBase64,
        User = Blank(HttpTunnelUser),
        VerifyCertificate = HttpTunnelVerifyCertificate,
    };

    /// <summary>The settings as the form describes them; null with a message when a number is not valid.</summary>
    public (SshSettings Ssh, ProxySettings Proxy, TunnelCommand Tunnel)? Build(Action<string> fail)
    {
        ArgumentNullException.ThrowIfNull(fail);
        var hops = new List<SshHop>();
        foreach (var hop in Hops.Where(h => h.Host.Trim().Length > 0))
        {
            if (Number(hop.Port, "DataSource.SshPort", fail, 1) is not { } port)
            {
                return null;
            }

            hops.Add(new SshHop
            {
                Host = hop.Host.Trim(),
                Port = port,
                User = Blank(hop.User),
                Auth = hop.Auth,
                KeyFile = Blank(hop.KeyFile),
                HostKeyFingerprint = hop.Fingerprint,
            });
        }

        if (Number(KeepAlive, "Ssh.KeepAlive", fail) is not { } keepAlive
            || Number(Timeout, "Ssh.Timeout", fail, 1) is not { } timeout
            || Number(LocalPort, "Ssh.LocalPort", fail) is not { } localPort
            || Number(ProxyPort, "Proxy.Port", fail, 1) is not { } proxyPort
            || Number(TunnelTimeout, "Tunnel.Timeout", fail, 1) is not { } tunnelTimeout)
        {
            return null;
        }

        var ssh = new SshSettings
        {
            Enabled = SshEnabled,
            Client = SshClient.Value,
            Hops = hops,
            KeepAliveSeconds = keepAlive,
            TimeoutSeconds = timeout,
            UseSshConfig = UseSshConfig,
            LocalPort = localPort,
            ExposeToNetwork = ExposeToNetwork,
        };
        var proxy = new ProxySettings { Kind = ProxyKind, Host = ProxyHost.Trim(), Port = proxyPort, User = Blank(ProxyUser) };
        var tunnel = _tunnel with
        {
            Enabled = TunnelEnabled,
            Command = TunnelCommandText.Trim(),
            ReadyText = Blank(TunnelReadyText),
            StartTimeoutSeconds = tunnelTimeout,
        };
        return (ssh, proxy, tunnel);
    }

    /// <summary>Stores (or forgets) the typed SSH and proxy secrets under the keys of <paramref name="source"/>.</summary>
    public void StoreSecrets(DataSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        var secrets = _services.Secrets;
        var hops = Hops.Where(h => h.Host.Trim().Length > 0).ToList();
        for (var i = 0; i < hops.Count; i++)
        {
            Store(secrets, source.SshSecretKey(i), hops[i].Secret);
        }

        Store(secrets, ConnectionManager.ProxySecretKey(source), ProxyPassword);
        Store(secrets, ConnectionManager.HttpTunnelTokenKey(source), HttpTunnelToken);
        Store(secrets, ConnectionManager.HttpTunnelPasswordKey(source), HttpTunnelPassword);
    }

    internal static void Store(Core.Secrets.ISecretStore secrets, string key, string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            secrets.Delete(key);
        }
        else
        {
            secrets.Set(key, value);
        }
    }

    /// <summary>A whole number of at least <paramref name="minimum"/>, or null after reporting the field by its label.</summary>
    internal static int? Number(string? text, string labelKey, Action<string> fail, int minimum = 0)
    {
        if (int.TryParse(text?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) && value >= minimum)
        {
            return value;
        }

        fail(Loc.Instance.Format("DataSource.BadNumber", Loc.Instance[labelKey], minimum));
        return null;
    }

    internal static string? Blank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
}

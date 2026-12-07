using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.Core.Connections;
using Dude.Sdk.Connections;
using Dude.Sdk.Drivers;
using Dude.Sdk.Sessions;

namespace Dude.App.ViewModels;

/// <summary>One typed driver property in the editor's property grid (empty = the driver's default).</summary>
public sealed partial class DriverPropertyItem : ObservableObject
{
    public DriverPropertyItem(DriverProperty property, string? value)
    {
        Property = property;
        Value = value ?? string.Empty;
        Choices = [Loc.Instance["DataSource.DefaultChoice"], .. property.Choices];
        Choice = value is not null && property.Choices.Contains(value, StringComparer.OrdinalIgnoreCase)
            ? property.Choices.First(c => c.Equals(value, StringComparison.OrdinalIgnoreCase))
            : Choices[0];
        IsChecked = bool.TryParse(value ?? property.DefaultValue, out var on) && on;
    }

    public DriverProperty Property { get; }

    public string Name => Property.Name;

    public string Description => Property.Description;

    /// <summary>The default as a hint in the empty field.</summary>
    public string Hint => Property.DefaultValue ?? string.Empty;

    public bool IsText => Property.Type is not (DriverPropertyType.Boolean or DriverPropertyType.Choice);

    public bool IsBoolean => Property.Type == DriverPropertyType.Boolean;

    public bool IsChoice => Property.Type == DriverPropertyType.Choice;

    public IReadOnlyList<string> Choices { get; }

    [ObservableProperty] public partial string Value { get; set; }

    [ObservableProperty] public partial string Choice { get; set; }

    [ObservableProperty] public partial bool IsChecked { get; set; }

    /// <summary>Asks the user to confirm a choice that weakens security (title, message); null takes it without asking.</summary>
    public Func<string, string, Task<bool>>? Confirm { get; set; }

    /// <summary>The confirmation of the last risky choice, while it is asked.</summary>
    internal Task? Confirming { get; private set; }

    private bool _reverting;

    /// <summary>A choice of <see cref="DriverProperty.ConfirmChoices"/> is asked for; a refusal puts the previous one back.</summary>
    partial void OnChoiceChanged(string oldValue, string newValue)
    {
        if (_reverting || Confirm is not { } confirm || !Property.ConfirmChoices.Contains(newValue, StringComparer.OrdinalIgnoreCase))
        {
            return;
        }

        Confirming = AskAsync(confirm, oldValue, newValue);
    }

    private async Task AskAsync(Func<string, string, Task<bool>> confirm, string previous, string chosen)
    {
        if (await confirm(Loc.Instance["DataSource.ConfirmChoiceTitle"], Loc.Instance.Format("DataSource.ConfirmChoice", Name, chosen, Description)).ConfigureAwait(true))
        {
            return;
        }

        _reverting = true;
        Choice = previous;
        _reverting = false;
    }

    /// <summary>The value to save, or null for the driver's default.</summary>
    public string? Effective => Property.Type switch
    {
        DriverPropertyType.Boolean => IsChecked == (bool.TryParse(Property.DefaultValue, out var on) && on) ? null : IsChecked ? "true" : "false",
        DriverPropertyType.Choice => Choice == Choices[0] ? null : Choice,
        _ => string.IsNullOrWhiteSpace(Value) ? null : Value.Trim(),
    };
}

/// <summary>A tab that creates or edits a data source: every setting of it, "Test connection" and "Copy connection URL".</summary>
public sealed partial class DataSourceEditorViewModel : DudeDocument
{
    public const string KindName = "datasource";

    private readonly AppServices _services;
    private DataSource _original;

    /// <param name="services">The application's services.</param>
    /// <param name="source">The data source to edit, or null for a new one.</param>
    /// <param name="template">For a new data source: the settings to start from (a product of the catalog).</param>
    public DataSourceEditorViewModel(AppServices services, DataSource? source, DataSource? template = null)
        : base(KindName, KindName + ":" + (source?.Id ?? template?.Id ?? Guid.NewGuid()).ToString("N"), source?.Name ?? Loc.Instance["DataSource.New"])
    {
        _services = services;
        _original = source ?? (template ?? new DataSource { Name = services.DataSources.UniqueName("postgres@localhost") }) with
        {
            ConnectionType = ConnectionTypes.Find(null, services.DataSources.ConnectionTypes).Name,
        };
        IsNew = source is null;
        Network = new NetworkSettingsEditor(services, editsSecrets: true);
        PasswordSources = [.. Enum.GetValues<PasswordSource>().Select(p => new Option<PasswordSource>(p, Loc.Instance["PasswordSource." + p]))];
        StorageOptions = [.. Enum.GetValues<PasswordStorage>().Select(p => new Option<PasswordStorage>(p, Loc.Instance["PasswordStorage." + p]))];
        SecretProviders = [.. Enum.GetValues<SecretProvider>().Select(p => new Option<SecretProvider>(p, Loc.Instance["SecretProvider." + p]))];
        Load(_original);
        WatchProblems();
        services.DataSources.Changed += (_, _) => OnStoreChanged();
        services.HostKeyRemembered += (_, seen) => OnHostKeyRemembered(seen);
    }

    /// <summary>Asks for a colour and icon (title, colour, icon, default icon); null when cancelled.</summary>
    public Func<string, string?, string?, string, Task<Appearance?>>? AskAppearance { get; set; }

    /// <summary>Asks a yes/no question (title, message); null answers yes.</summary>
    public Func<string, string, Task<bool>>? Confirm { get; set; }

    /// <summary>Asks for a file path (title, current value); null when cancelled.</summary>
    public Func<string, string?, Task<string?>>? AskPath
    {
        get => Network.AskPath;
        set => Network.AskPath = value;
    }

    /// <summary>Raised to open the connection types manager.</summary>
    public event EventHandler? ManageTypesRequested;

    /// <summary>Raised to open the shared connection profiles manager.</summary>
    public event EventHandler? ManageProfilesRequested;

    /// <summary>Raised with text to put on the clipboard.</summary>
    public event EventHandler<string>? CopyRequested;

    /// <summary>Raised after saving (the main window refreshes the explorer and the tab title).</summary>
    public event EventHandler<DataSource>? Saved;

    /// <summary>The SSH, proxy and tunnel command of this data source.</summary>
    public NetworkSettingsEditor Network { get; }

    /// <summary>Existing folders, offered when typing the folder (a new path creates the folder).</summary>
    public IReadOnlyList<string> Folders => _services.DataSources.Folders;

    public override string ObjectKey => $"{KindName}:{_original.Id:N}";

    public bool IsNew { get; private set; }

    public Guid DataSourceId => _original.Id;

    private IDriver Driver => _services.Drivers.Get(DriverChoice?.Value ?? _original.DriverId);

    // ---- Choices ----------------------------------------------------------------------------

    /// <summary>The types to choose from (the user's list), plus the current one if it was removed meanwhile.</summary>
    public IReadOnlyList<string> ConnectionTypeNames => [.. _services.DataSources.AllConnectionTypes.Select(t => t.Name)
        .Append(ConnectionType).Distinct(StringComparer.OrdinalIgnoreCase)];

    public IReadOnlyList<TlsMode> TlsModes { get; } = Enum.GetValues<TlsMode>();

    public IReadOnlyList<Option<PasswordSource>> PasswordSources { get; }

    public IReadOnlyList<Option<PasswordStorage>> StorageOptions { get; }

    public IReadOnlyList<Option<string?>> TlsVersions { get; } =
        [new(null, Loc.Instance["DataSource.DefaultChoice"]), new("1.2", "TLS 1.2"), new("1.3", "TLS 1.3")];

    public IReadOnlyList<Option<TransactionMode?>> TransactionModes { get; } =
        [new(null, Loc.Instance["DataSource.TypeDefault"]), .. Enum.GetValues<TransactionMode>().Select(m => new Option<TransactionMode?>(m, m.ToString()))];

    public IReadOnlyList<Option<SafeModeLevel?>> SafeModes { get; } =
        [new(null, Loc.Instance["DataSource.TypeDefault"]), .. Enum.GetValues<SafeModeLevel>().Select(m => new Option<SafeModeLevel?>(m, m.ToString()))];

    public IReadOnlyList<IsolationLevel> IsolationLevels { get; } = Enum.GetValues<IsolationLevel>();

    /// <summary>Shared network profiles (none = this data source's own SSH, proxy and tunnel).</summary>
    public IReadOnlyList<Option<Guid?>> NetworkProfiles =>
        [new(null, Loc.Instance["DataSource.OwnSettings"]), .. _services.DataSources.NetworkProfiles.Select(p => new Option<Guid?>(p.Id, p.Name))];

    /// <summary>Shared credential profiles (none = this data source's own user and password).</summary>
    public IReadOnlyList<Option<Guid?>> CredentialProfiles =>
        [new(null, Loc.Instance["DataSource.OwnSettings"]), .. _services.DataSources.CredentialProfiles.Select(p => new Option<Guid?>(p.Id, p.Name))];

    // ---- Fields -----------------------------------------------------------------------------

    [ObservableProperty] public partial string Name { get; set; } = string.Empty;
    [ObservableProperty] public partial string Folder { get; set; } = string.Empty;
    [ObservableProperty] public partial string ConnectionType { get; set; } = ConnectionTypes.Development;
    [ObservableProperty] public partial string? Color { get; set; }
    [ObservableProperty] public partial string? Icon { get; set; }
    [ObservableProperty] public partial bool Starred { get; set; }
    [ObservableProperty] public partial string Tags { get; set; } = string.Empty;
    [ObservableProperty] public partial string? Comment { get; set; }
    [ObservableProperty] public partial string? Notes { get; set; }

    /// <summary>Connect with a URL instead of the server fields ("URL only").</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UsesFields))]
    public partial bool UsesUrl { get; set; }

    /// <summary>The URL of a "URL only" data source (its password moves to the password field).</summary>
    [ObservableProperty] public partial string DatabaseUrl { get; set; } = string.Empty;

    /// <summary>"Host and port" or "URL only".</summary>
    public IReadOnlyList<Option<bool>> ConnectByOptions { get; } =
        [new(false, Loc.Instance["DataSource.ByFields"]), new(true, Loc.Instance["DataSource.ByUrl"])];

    public Option<bool> ConnectBy
    {
        get => ConnectByOptions[UsesUrl ? 1 : 0];
        set => UsesUrl = value?.Value ?? false;
    }

    partial void OnUsesUrlChanged(bool value) => OnPropertyChanged(nameof(ConnectBy));

    /// <summary>Azure's managed PostgreSQL only accepts encrypted connections: its hosts get TLS at once.</summary>
    partial void OnHostChanged(string value)
    {
        if (value.Trim().EndsWith(".database.azure.com", StringComparison.OrdinalIgnoreCase) && Tls < TlsMode.Require)
        {
            Tls = TlsMode.Require;
        }
    }

    public bool UsesFields => !UsesUrl;

    [ObservableProperty] public partial bool SendApplicationName { get; set; } = true;

    /// <summary>Format lays out SQL of this data source its own way.</summary>
    [ObservableProperty] public partial bool HasCodeStyle { get; set; }

    [ObservableProperty] public partial Dude.Sql.Formatting.WordCase KeywordCase { get; set; } = Dude.Sql.Formatting.WordCase.Upper;
    [ObservableProperty] public partial Dude.Sql.Formatting.WordCase IdentifierCase { get; set; }
    [ObservableProperty] public partial string IndentSize { get; set; } = "4";
    [ObservableProperty] public partial bool LeadingCommas { get; set; }
    [ObservableProperty] public partial bool OneItemPerLine { get; set; } = true;

    public IReadOnlyList<Dude.Sql.Formatting.WordCase> WordCases { get; } = Enum.GetValues<Dude.Sql.Formatting.WordCase>();

    [ObservableProperty] public partial string Host { get; set; } = "localhost";
    [ObservableProperty] public partial string Port { get; set; } = string.Empty;
    [ObservableProperty] public partial string? Database { get; set; }
    [ObservableProperty] public partial string? User { get; set; }
    [ObservableProperty] public partial string? Password { get; set; }
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Storage))]
    public partial Option<PasswordStorage> StorageChoice { get; set; } = null!;

    /// <summary>How long a typed password is kept.</summary>
    public PasswordStorage Storage => StorageChoice.Value;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UsesSavedPassword), nameof(UsesCommand), nameof(UsesEnvironment), nameof(UsesPgPass), nameof(UsesSecretManager))]
    public partial Option<PasswordSource> PasswordSourceChoice { get; set; } = null!;

    /// <summary>The secret managers a password can come from.</summary>
    public IReadOnlyList<Option<SecretProvider>> SecretProviders { get; }

    [ObservableProperty] public partial Option<SecretProvider> SecretProviderChoice { get; set; } = null!;

    /// <summary>The secret's name, ARN or Vault path.</summary>
    [ObservableProperty] public partial string? SecretName { get; set; }

    /// <summary>The JSON field holding the password (empty: "password" or the only field).</summary>
    [ObservableProperty] public partial string? SecretField { get; set; }

    /// <summary>Region, vault name, project or Vault address.</summary>
    [ObservableProperty] public partial string? SecretLocation { get; set; }

    /// <summary>Command for the Command source, or variable name for the Environment source.</summary>
    [ObservableProperty] public partial string? PasswordCommand { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OwnsCredentials))]
    public partial Option<Guid?> CredentialProfile { get; set; } = null!;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OwnsNetwork), nameof(NetworkProfileNote))]
    public partial Option<Guid?> NetworkProfile { get; set; } = null!;

    [ObservableProperty] public partial TlsMode Tls { get; set; }
    [ObservableProperty] public partial string? RootCertificate { get; set; }
    [ObservableProperty] public partial string? ClientCertificate { get; set; }
    [ObservableProperty] public partial string? ClientKey { get; set; }
    [ObservableProperty] public partial string? ClientKeyPassword { get; set; }
    [ObservableProperty] public partial bool UseSystemTrustStore { get; set; } = true;
    [ObservableProperty] public partial Option<string?> TlsVersion { get; set; } = null!;

    [ObservableProperty] public partial bool ReadOnly { get; set; }

    // Restrictions and explain defaults (see ConnectionRestrictions, ExplainDefaults).
    [ObservableProperty] public partial bool NoDataEdits { get; set; }
    [ObservableProperty] public partial bool NoStructureChanges { get; set; }
    [ObservableProperty] public partial bool NoScripts { get; set; }
    [ObservableProperty] public partial bool NoImport { get; set; }
    [ObservableProperty] public partial bool ExplainBuffers { get; set; }
    [ObservableProperty] public partial bool ExplainVerbose { get; set; }
    [ObservableProperty] public partial bool ExplainSettings { get; set; }
    [ObservableProperty] public partial Option<SafeModeLevel?> SafeMode { get; set; } = null!;
    [ObservableProperty] public partial Option<TransactionMode?> TransactionMode { get; set; } = null!;
    [ObservableProperty] public partial IsolationLevel IsolationLevel { get; set; }
    [ObservableProperty] public partial string? DefaultSchema { get; set; }
    [ObservableProperty] public partial string? StartupScript { get; set; }
    [ObservableProperty] public partial string KeepAlive { get; set; } = "300";
    [ObservableProperty] public partial string IdleDisconnect { get; set; } = "0";
    [ObservableProperty] public partial string IdleTransaction { get; set; } = "0";
    [ObservableProperty] public partial string ConnectTimeout { get; set; } = "15";
    [ObservableProperty] public partial string QueryTimeout { get; set; } = "0";
    [ObservableProperty] public partial bool ConfirmScriptConnections { get; set; }
    [ObservableProperty] public partial bool SingleDatabase { get; set; }
    [ObservableProperty] public partial string VisibleSchemas { get; set; } = string.Empty;

    /// <summary>The driver's own properties, with typed editors.</summary>
    public ObservableCollection<DriverPropertyItem> DriverProperties { get; } = [];

    /// <summary>Properties the driver does not describe, as "name=value" lines.</summary>
    [ObservableProperty] public partial string Properties { get; set; } = string.Empty;

    [ObservableProperty] public partial string? BeforeConnect { get; set; }
    [ObservableProperty] public partial string? AfterConnect { get; set; }
    [ObservableProperty] public partial string? BeforeDisconnect { get; set; }
    [ObservableProperty] public partial string? AfterDisconnect { get; set; }

    /// <summary>Text pasted into the URL field; parsed into the fields above.</summary>
    [ObservableProperty] public partial string Url { get; set; } = string.Empty;

    [ObservableProperty] public partial string? Status { get; set; }
    [ObservableProperty] public partial bool StatusIsError { get; set; }
    [ObservableProperty] public partial string? Diagnostics { get; set; }

    public bool UsesSavedPassword => PasswordSourceChoice.Value == PasswordSource.Saved;

    public bool UsesCommand => PasswordSourceChoice.Value == PasswordSource.Command;

    public bool UsesEnvironment => PasswordSourceChoice.Value == PasswordSource.Environment;

    public bool UsesPgPass => PasswordSourceChoice.Value == PasswordSource.PgPass;

    public bool UsesSecretManager => PasswordSourceChoice.Value == PasswordSource.SecretManager;

    public bool OwnsCredentials => CredentialProfile.Value is null;

    public bool OwnsNetwork => NetworkProfile.Value is null;

    /// <summary>Says which shared profile replaces the SSH, proxy and tunnel settings.</summary>
    public string? NetworkProfileNote => OwnsNetwork ? null : Loc.Instance.Format("DataSource.UsesNetworkProfile", NetworkProfile.Label);

    // ---- Appearance -------------------------------------------------------------------------

    /// <summary>The colour the data source shows: its own, else its type's.</summary>
    public string PreviewColor => string.IsNullOrWhiteSpace(Color) || !AppearanceViewModel.IsHex(Color)
        ? ConnectionTypes.Find(ConnectionType, _services.DataSources.ConnectionTypes).Color
        : Color.Trim();

    /// <summary>The icon the data source shows: its own, else its type's, else a database.</summary>
    public string PreviewIcon => Icon ?? ConnectionTypes.Find(ConnectionType, _services.DataSources.ConnectionTypes).Icon ?? "Database";

    partial void OnColorChanged(string? value) => OnPropertyChanged(nameof(PreviewColor));

    partial void OnIconChanged(string? value) => OnPropertyChanged(nameof(PreviewIcon));

    partial void OnConnectionTypeChanged(string value)
    {
        OnPropertyChanged(nameof(PreviewColor));
        OnPropertyChanged(nameof(PreviewIcon));
        OnPropertyChanged(nameof(TypeWatermark));
    }

    /// <summary>Opens the colour and icon picker for this data source.</summary>
    [RelayCommand]
    public async Task ChooseAppearance()
    {
        var type = ConnectionTypes.Find(ConnectionType, _services.DataSources.ConnectionTypes);
        if (AskAppearance is not null && await AskAppearance(Name, Color, Icon, type.Icon ?? "Database").ConfigureAwait(true) is { } chosen)
        {
            Color = chosen.Color;
            Icon = chosen.Icon;
        }
    }

    [RelayCommand]
    public void ManageTypes() => ManageTypesRequested?.Invoke(this, EventArgs.Empty);

    [RelayCommand]
    public void ManageProfiles() => ManageProfilesRequested?.Invoke(this, EventArgs.Empty);

    [RelayCommand]
    public Task BrowseRootCertificate() => Browse("DataSource.RootCertificate", RootCertificate, path => RootCertificate = path);

    [RelayCommand]
    public Task BrowseClientCertificate() => Browse("DataSource.ClientCertificate", ClientCertificate, path => ClientCertificate = path);

    [RelayCommand]
    public Task BrowseClientKey() => Browse("DataSource.ClientKey", ClientKey, path => ClientKey = path);

    private async Task Browse(string titleKey, string? current, Action<string> set)
    {
        if (AskPath is not null && await AskPath(Loc.Instance[titleKey], current).ConfigureAwait(true) is { } path)
        {
            set(path);
        }
    }

    // ---- Loading ----------------------------------------------------------------------------

    partial void OnUrlChanged(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return;
        }

        try
        {
            var text = value.Trim();
            var parsed = (_services.Drivers.ForUrl(text) ?? Driver).ParseUrl(text);
            Host = parsed.Transport == Transport.Socket ? parsed.SocketPath ?? Host : parsed.Host;
            Port = parsed.Port?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
            Database = parsed.Database;
            User = parsed.User;
            Password = parsed.Password ?? Password;
            Tls = parsed.Tls.Mode;
            RootCertificate = parsed.Tls.RootCertificate;
            ClientCertificate = parsed.Tls.ClientCertificate;
            ClientKey = parsed.Tls.ClientKey;
            ConnectTimeout = parsed.ConnectTimeoutSeconds.ToString(CultureInfo.InvariantCulture);
            var properties = parsed.Properties.ToDictionary(StringComparer.OrdinalIgnoreCase);
            if (parsed.ApplicationName is { } application && application != new ConnectionSettings { DriverId = parsed.DriverId }.ApplicationName)
            {
                properties["application_name"] = application; // the URL named its own application; DUDE's default is not a property
            }

            LoadProperties(properties);
            Status = Loc.Instance["DataSource.UrlRead"];
            StatusIsError = false;
        }
        catch (FormatException e)
        {
            Fail(e.Message);
        }
    }

    private void Load(DataSource source)
    {
        Name = source.Name;
        Folder = source.Folder;
        ConnectionType = source.ConnectionType;
        Color = source.Color;
        Icon = source.Icon;
        Starred = source.Starred;
        Tags = string.Join(", ", source.Tags);
        Comment = source.Comment;
        Notes = source.Notes;
        Host = source.Transport == Transport.Socket ? source.SocketPath ?? source.Host : source.Host;
        Port = source.Port?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
        Database = source.Database;
        var style = source.CodeStyle ?? new Dude.Sql.Formatting.FormatOptions();
        HasCodeStyle = source.CodeStyle is not null;
        KeywordCase = style.KeywordCase;
        IdentifierCase = style.IdentifierCase;
        IndentSize = style.IndentSize.ToString(CultureInfo.InvariantCulture);
        LeadingCommas = style.LeadingCommas;
        OneItemPerLine = style.OneItemPerLine;
        UsesUrl = source.Url is not null;
        DatabaseUrl = source.Url ?? string.Empty;
        SendApplicationName = source.SendApplicationName;
        User = source.User;
        Password = _services.Secrets.Get(source.SecretKey) ?? _services.SessionSecrets.Get(source.SecretKey);
        StorageChoice = StorageOptions.First(o => o.Value == source.PasswordStorage);
        PasswordSourceChoice = PasswordSources.First(p => p.Value == source.PasswordSource);
        PasswordCommand = source.PasswordCommand;
        SecretProviderChoice = SecretProviders.First(p => p.Value == source.Secret.Provider);
        SecretName = source.Secret.Name;
        SecretField = source.Secret.Field;
        SecretLocation = source.Secret.Location;
        CredentialProfile = CredentialProfiles.FirstOrDefault(p => p.Value == source.CredentialProfileId) ?? CredentialProfiles[0];
        NetworkProfile = NetworkProfiles.FirstOrDefault(p => p.Value == source.NetworkProfileId) ?? NetworkProfiles[0];
        Tls = source.Tls.Mode;
        RootCertificate = source.Tls.RootCertificate;
        ClientCertificate = source.Tls.ClientCertificate;
        ClientKey = source.Tls.ClientKey;
        ClientKeyPassword = _services.Secrets.Get(ConnectionManager.TlsKeySecretKey(source));
        UseSystemTrustStore = source.Tls.UseSystemTrustStore;
        TlsVersion = TlsVersions.FirstOrDefault(v => v.Value == source.Tls.MinimumProtocol) ?? TlsVersions[0];
        ReadOnly = source.ReadOnly;
        (NoDataEdits, NoStructureChanges, NoScripts, NoImport) = (source.Restrictions.NoDataEdits, source.Restrictions.NoStructureChanges, source.Restrictions.NoScripts, source.Restrictions.NoImport);
        (ExplainBuffers, ExplainVerbose, ExplainSettings) = (source.Explain.Buffers, source.Explain.Verbose, source.Explain.Settings);
        SafeMode = SafeModes.First(m => m.Value == source.SafeMode);
        TransactionMode = TransactionModes.First(m => m.Value == source.TransactionMode);
        IsolationLevel = source.IsolationLevel;
        DefaultSchema = source.DefaultSchema;
        StartupScript = source.StartupScript;
        KeepAlive = source.KeepAliveSeconds.ToString(CultureInfo.InvariantCulture);
        IdleDisconnect = source.IdleDisconnectMinutes.ToString(CultureInfo.InvariantCulture);
        IdleTransaction = source.IdleTransactionMinutes.ToString(CultureInfo.InvariantCulture);
        ConnectTimeout = source.ConnectTimeoutSeconds.ToString(CultureInfo.InvariantCulture);
        QueryTimeout = source.QueryTimeoutSeconds.ToString(CultureInfo.InvariantCulture);
        ConfirmScriptConnections = source.ConfirmScriptConnections;
        SingleDatabase = source.SingleDatabase;
        VisibleSchemas = string.Join(", ", source.VisibleSchemas);
        LoadProperties(source.Properties);
        BeforeConnect = source.Hooks.BeforeConnect;
        AfterConnect = source.Hooks.AfterConnect;
        BeforeDisconnect = source.Hooks.BeforeDisconnect;
        AfterDisconnect = source.Hooks.AfterDisconnect;
        Network.Load(source.Ssh, source.Proxy, source.Tunnel, i => _services.Secrets.Get(source.SshSecretKey(i)), _services.Secrets.Get(ConnectionManager.ProxySecretKey(source)));
        Network.LoadHttpTunnel(source.HttpTunnel, _services.Secrets.Get(ConnectionManager.HttpTunnelTokenKey(source)), _services.Secrets.Get(ConnectionManager.HttpTunnelPasswordKey(source)));
        LoadExtras(source);
        LoadVariants(source);
    }

    /// <summary>
    /// Splits properties into the driver's typed ones (the grid) and the rest (free text). Options that work only on
    /// Windows show only there; elsewhere a value already set stays, as free text.
    /// </summary>
    private void LoadProperties(IReadOnlyDictionary<string, string> properties)
    {
        DriverProperties.Clear();
        var windows = _services.Platform.Os == Core.Platform.OsFamily.Windows;
        var shown = Driver.Info.Properties.Where(p => windows || !p.WindowsOnly).ToList();
        foreach (var property in shown)
        {
            DriverProperties.Add(new DriverPropertyItem(property, properties.TryGetValue(property.Name, out var value) ? value : null) { Confirm = (title, message) => Confirm?.Invoke(title, message) ?? Task.FromResult(true) });
        }

        Properties = string.Join('\n', properties.Where(p => !shown.Any(d => d.Name.Equals(p.Key, StringComparison.OrdinalIgnoreCase))).Select(p => $"{p.Key}={p.Value}"));
    }

    private void OnStoreChanged()
    {
        OnPropertyChanged(nameof(ConnectionTypeNames));
        OnPropertyChanged(nameof(TypeWatermark));
        var network = NetworkProfile.Value;
        var credentials = CredentialProfile.Value;
        OnPropertyChanged(nameof(NetworkProfiles));
        OnPropertyChanged(nameof(CredentialProfiles));
        NetworkProfile = NetworkProfiles.FirstOrDefault(p => p.Value == network) ?? NetworkProfiles[0];
        CredentialProfile = CredentialProfiles.FirstOrDefault(p => p.Value == credentials) ?? CredentialProfiles[0];
    }

    /// <summary>A host key trusted during "Test connection" shows at once on its hop.</summary>
    private void OnHostKeyRemembered(HostKeyRemembered seen)
    {
        if (seen.DataSourceId == _original.Id && OwnsNetwork && Network.Hops.Where(h => h.Host.Trim().Length > 0).ElementAtOrDefault(seen.Hop) is { } hop)
        {
            hop.Fingerprint = seen.Fingerprint;
        }
    }

    // ---- Building ---------------------------------------------------------------------------

    /// <summary>The data source as the form describes it (without secrets); null after reporting an invalid field.</summary>
    public DataSource? Build()
    {
        if (NetworkSettingsEditor.Number(KeepAlive, "DataSource.KeepAlive", Fail) is not { } keepAlive
            || NetworkSettingsEditor.Number(IdleDisconnect, "DataSource.IdleDisconnect", Fail) is not { } idleDisconnect
            || NetworkSettingsEditor.Number(IdleTransaction, "DataSource.IdleTransaction", Fail) is not { } idleTransaction
            || NetworkSettingsEditor.Number(ConnectTimeout, "DataSource.ConnectTimeout", Fail) is not { } connectTimeout
            || NetworkSettingsEditor.Number(QueryTimeout, "DataSource.QueryTimeout", Fail) is not { } queryTimeout
            || (Port.Trim().Length > 0 && NetworkSettingsEditor.Number(Port, "DataSource.Port", Fail, 1) is null)
            || NetworkSettingsEditor.Number(IndentSize, "DataSource.IndentSize", Fail) is not { } indent
            || !TryBuildWatermark(out var watermark)
            || Network.Build(Fail) is not { } network)
        {
            return null;
        }

        var properties = Properties.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(line => line.Split('=', 2))
            .Where(pair => pair.Length == 2 && pair[0].Trim().Length > 0)
            .ToDictionary(pair => pair[0].Trim(), pair => pair[1].Trim(), StringComparer.OrdinalIgnoreCase);
        foreach (var item in DriverProperties)
        {
            if (item.Effective is { } value)
            {
                properties[item.Name] = value;
            }
        }

        var socket = Host.StartsWith('/');
        if (UsesUrl && UrlPassword(DatabaseUrl) is { } fromUrl)
        {
            // A password typed into the URL is kept like any other password, never in the saved URL.
            Password = fromUrl;
            DatabaseUrl = WithoutPassword(DatabaseUrl);
        }

        return WithExtras(_original) with
        {
            Url = UsesUrl ? NetworkSettingsEditor.Blank(DatabaseUrl) : null,
            CodeStyle = HasCodeStyle
                ? (_original.CodeStyle ?? new Dude.Sql.Formatting.FormatOptions()) with
                {
                    KeywordCase = KeywordCase,
                    IdentifierCase = IdentifierCase,
                    IndentSize = indent,
                    LeadingCommas = LeadingCommas,
                    OneItemPerLine = OneItemPerLine,
                }
                : null,
            SendApplicationName = SendApplicationName,
            Name = Name.Trim(),
            Folder = Folder,
            ConnectionType = ConnectionType,
            Color = NetworkSettingsEditor.Blank(Color),
            Icon = Icon,
            Starred = Starred,
            Tags = List(Tags),
            Comment = NetworkSettingsEditor.Blank(Comment),
            Notes = NetworkSettingsEditor.Blank(Notes),
            Transport = socket ? Transport.Socket : Transport.Tcp,
            Host = socket ? "localhost" : Host.Trim(),
            SocketPath = socket ? Host.Trim() : null,
            Port = Port.Trim().Length == 0 ? null : int.Parse(Port.Trim(), CultureInfo.InvariantCulture),
            Database = NetworkSettingsEditor.Blank(Database),
            User = NetworkSettingsEditor.Blank(User),
            PasswordStorage = Storage,
            PasswordSource = PasswordSourceChoice.Value,
            PasswordCommand = NetworkSettingsEditor.Blank(PasswordCommand),
            Secret = new SecretReference
            {
                Provider = SecretProviderChoice.Value,
                Name = SecretName?.Trim() ?? string.Empty,
                Field = NetworkSettingsEditor.Blank(SecretField),
                Location = NetworkSettingsEditor.Blank(SecretLocation),
            },
            CredentialProfileId = CredentialProfile.Value,
            NetworkProfileId = NetworkProfile.Value,
            Tls = _original.Tls with
            {
                Mode = Tls,
                RootCertificate = NetworkSettingsEditor.Blank(RootCertificate),
                ClientCertificate = NetworkSettingsEditor.Blank(ClientCertificate),
                ClientKey = NetworkSettingsEditor.Blank(ClientKey),
                UseSystemTrustStore = UseSystemTrustStore,
                MinimumProtocol = TlsVersion.Value,
            },
            Ssh = network.Ssh,
            Proxy = network.Proxy,
            Tunnel = network.Tunnel,
            HttpTunnel = Network.BuildHttpTunnel(),
            ReadOnly = ReadOnly,
            Restrictions = new ConnectionRestrictions { NoDataEdits = NoDataEdits, NoStructureChanges = NoStructureChanges, NoScripts = NoScripts, NoImport = NoImport },
            Explain = new ExplainDefaults { Buffers = ExplainBuffers, Verbose = ExplainVerbose, Settings = ExplainSettings },
            SafeMode = SafeMode.Value,
            Watermark = watermark,
            TransactionMode = TransactionMode.Value,
            IsolationLevel = IsolationLevel,
            DefaultSchema = NetworkSettingsEditor.Blank(DefaultSchema),
            StartupScript = NetworkSettingsEditor.Blank(StartupScript),
            KeepAliveSeconds = keepAlive,
            IdleDisconnectMinutes = idleDisconnect,
            IdleTransactionMinutes = idleTransaction,
            ConnectTimeoutSeconds = connectTimeout,
            QueryTimeoutSeconds = queryTimeout,
            ConfirmScriptConnections = ConfirmScriptConnections,
            SingleDatabase = SingleDatabase,
            VisibleSchemas = List(VisibleSchemas),
            Properties = properties,
            Hooks = new ConnectionHooks
            {
                BeforeConnect = NetworkSettingsEditor.Blank(BeforeConnect),
                AfterConnect = NetworkSettingsEditor.Blank(AfterConnect),
                BeforeDisconnect = NetworkSettingsEditor.Blank(BeforeDisconnect),
                AfterDisconnect = NetworkSettingsEditor.Blank(AfterDisconnect),
            },
        };
    }

    private static List<string> List(string text) =>
        [.. text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase)];

    /// <summary>Stores the typed secrets where the storage policy says, for the given data source.</summary>
    private void StoreSecrets(DataSource source)
    {
        _services.Secrets.Delete(source.SecretKey);
        _services.SessionSecrets.Delete(source.SecretKey);
        if (Storage != PasswordStorage.Never && PasswordSourceChoice.Value == PasswordSource.Saved && !string.IsNullOrEmpty(Password))
        {
            (Storage == PasswordStorage.UntilRestart ? _services.SessionSecrets : _services.Secrets).Set(source.SecretKey, Password);
        }

        NetworkSettingsEditor.Store(_services.Secrets, ConnectionManager.TlsKeySecretKey(source), ClientKeyPassword);
        Network.StoreSecrets(source);
        StoreExtraSecrets(source);
    }

    /// <summary>The connection URL of the form, never with the password.</summary>
    public string? ConnectionUrl() => Build() is { } source
        ? source.Url ?? Driver.BuildUrl(new ConnectionSettings
        {
            DriverId = source.DriverId,
            Transport = source.Transport,
            Host = source.Host,
            Port = source.Port,
            SocketPath = source.SocketPath,
            Database = source.Database,
            User = source.User,
            Tls = source.Tls,
            ConnectTimeoutSeconds = source.ConnectTimeoutSeconds,
            Properties = source.Properties,
        })
        : null;

    [RelayCommand]
    public void CopyUrl()
    {
        if (ConnectionUrl() is { } url)
        {
            CopyRequested?.Invoke(this, url);
            Status = Loc.Instance["DataSource.UrlCopied"];
            StatusIsError = false;
        }
    }

    [RelayCommand]
    public async Task TestAsync()
    {
        if (Build() is not { } built)
        {
            return;
        }

        // The settings shown are tested: the data source's own, or a variant's (with that variant's secrets).
        var candidate = built with { ActiveVariant = null, VariantName = IsEditingVariant ? _edited : null };
        StoreSecrets(candidate);
        IsBusy = true;
        Status = Loc.Instance["DataSource.Testing"];
        StatusIsError = false;
        try
        {
            var result = await _services.Connections.TestAsync(candidate, _services.DataSources).ConfigureAwait(true);
            Status = result.Summary;
            StatusIsError = !result.Succeeded;
            Diagnostics = result.Diagnostics;
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>
    /// The data source cannot be saved: the administrator supplied it, or the policy forbids editing data sources
    /// (it can still be tested and connected).
    /// </summary>
    public bool IsReadOnly => _services.DataSources.IsReadOnly(_original);

    /// <summary>Why the data source is read-only, shown above the form.</summary>
    public string ReadOnlyReason => Loc.Instance[_original.Managed ? "DataSource.Managed" : "Policy.DataSourceEditing"];

    [RelayCommand]
    public void Save()
    {
        if (IsReadOnly)
        {
            Fail(ReadOnlyReason);
            return;
        }

        if (Name.Trim().Length == 0)
        {
            Fail(Loc.Instance["DataSource.NameRequired"]);
            return;
        }

        if (BuildWithVariants() is not { } source)
        {
            return;
        }

        StoreVariantSecrets(source);
        RelocateFiles(_original, source);
        _original = _services.DataSources.Save(source);
        IsNew = false;
        SetDefaultTitle(_original.Name);
        Status = Loc.Instance["DataSource.Saved"];
        StatusIsError = false;
        Saved?.Invoke(this, _original);
    }

    private void Fail(string message)
    {
        Status = message;
        StatusIsError = true;
    }

    public override Dictionary<string, string> CaptureState() => new() { ["dataSource"] = _original.Id.ToString("N") };
}

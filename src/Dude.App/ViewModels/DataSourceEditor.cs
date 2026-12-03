using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.Core.Connections;
using Dude.Sdk.Connections;

namespace Dude.App.ViewModels;

/// <summary>A tab that creates or edits a data source, with "Test connection".</summary>
public sealed partial class DataSourceEditorViewModel : DudeDocument
{
    public const string KindName = "datasource";

    private readonly AppServices _services;
    private DataSource _original;
    private int _connectTimeout;

    public DataSourceEditorViewModel(AppServices services, DataSource? source)
        : base(KindName, KindName + ":" + (source?.Id ?? Guid.NewGuid()).ToString("N"), source?.Name ?? Loc.Instance["DataSource.New"])
    {
        _services = services;
        _original = source ?? new DataSource
        {
            Name = services.DataSources.UniqueName("postgres@localhost"),
            ConnectionType = ConnectionTypes.Find(null, services.DataSources.ConnectionTypes).Name,
        };
        IsNew = source is null;
        Load(_original);
        services.DataSources.Changed += (_, _) => OnPropertyChanged(nameof(ConnectionTypeNames));
    }

    /// <summary>Asks for a colour and icon (title, colour, icon, default icon); null when cancelled.</summary>
    public Func<string, string?, string?, string, Task<Appearance?>>? AskAppearance { get; set; }

    /// <summary>Raised to open the connection types manager.</summary>
    public event EventHandler? ManageTypesRequested;

    /// <summary>Existing folders, offered when typing the folder (a new path creates the folder).</summary>
    public IReadOnlyList<string> Folders => _services.DataSources.Folders;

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

    public override string ObjectKey => $"{KindName}:{_original.Id:N}";

    public bool IsNew { get; private set; }

    public Guid DataSourceId => _original.Id;

    /// <summary>The types to choose from (the user's list), plus the current one if it was removed meanwhile.</summary>
    public IReadOnlyList<string> ConnectionTypeNames => [.. _services.DataSources.AllConnectionTypes.Select(t => t.Name)
        .Append(ConnectionType).Distinct(StringComparer.OrdinalIgnoreCase)];

    public IReadOnlyList<TlsMode> TlsModes { get; } = Enum.GetValues<TlsMode>();

    public IReadOnlyList<PasswordStorage> StorageOptions { get; } = Enum.GetValues<PasswordStorage>();

    public IReadOnlyList<SshAuth> SshAuthOptions { get; } = Enum.GetValues<SshAuth>();

    [ObservableProperty] public partial string Name { get; set; } = string.Empty;
    [ObservableProperty] public partial string Folder { get; set; } = string.Empty;
    [ObservableProperty] public partial string ConnectionType { get; set; } = ConnectionTypes.Development;
    [ObservableProperty] public partial string? Color { get; set; }
    [ObservableProperty] public partial string? Icon { get; set; }
    [ObservableProperty] public partial string Host { get; set; } = "localhost";
    [ObservableProperty] public partial string Port { get; set; } = string.Empty;
    [ObservableProperty] public partial string? Database { get; set; }
    [ObservableProperty] public partial string? User { get; set; }
    [ObservableProperty] public partial string? Password { get; set; }
    [ObservableProperty] public partial PasswordStorage Storage { get; set; }
    [ObservableProperty] public partial TlsMode Tls { get; set; }
    [ObservableProperty] public partial bool ReadOnly { get; set; }
    [ObservableProperty] public partial string? DefaultSchema { get; set; }
    [ObservableProperty] public partial string? StartupScript { get; set; }
    [ObservableProperty] public partial string? Comment { get; set; }
    [ObservableProperty] public partial string Properties { get; set; } = string.Empty;
    [ObservableProperty] public partial bool SshEnabled { get; set; }
    [ObservableProperty] public partial string SshHost { get; set; } = string.Empty;
    [ObservableProperty] public partial string SshPort { get; set; } = "22";
    [ObservableProperty] public partial string? SshUser { get; set; }
    [ObservableProperty] public partial SshAuth SshAuth { get; set; } = SshAuth.KeyFile;
    [ObservableProperty] public partial string? SshKeyFile { get; set; }
    [ObservableProperty] public partial string? SshSecret { get; set; }

    /// <summary>Text pasted into the URL field; parsed into the fields above.</summary>
    [ObservableProperty] public partial string Url { get; set; } = string.Empty;

    [ObservableProperty] public partial string? Status { get; set; }
    [ObservableProperty] public partial bool StatusIsError { get; set; }
    [ObservableProperty] public partial string? Diagnostics { get; set; }

    /// <summary>Raised after saving (the main window refreshes the explorer and the tab title).</summary>
    public event EventHandler<DataSource>? Saved;

    partial void OnUrlChanged(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return;
        }

        try
        {
            var parsed = _services.Drivers.ForUrl(value.Trim())?.ParseUrl(value.Trim()) ?? _services.Drivers.Get("postgresql").ParseUrl(value.Trim());
            Host = parsed.Transport == Transport.Socket ? parsed.SocketPath ?? Host : parsed.Host;
            Port = parsed.Port?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
            Database = parsed.Database;
            User = parsed.User;
            Password = parsed.Password ?? Password;
            Tls = parsed.Tls.Mode;
            _connectTimeout = parsed.ConnectTimeoutSeconds;
            var properties = parsed.Properties.ToDictionary(StringComparer.OrdinalIgnoreCase);
            if (parsed.ApplicationName is { } application && application != new ConnectionSettings { DriverId = parsed.DriverId }.ApplicationName)
            {
                properties["application_name"] = application; // the URL named its own application; DUDE's default is not a property
            }

            Properties = string.Join('\n', properties.Select(p => $"{p.Key}={p.Value}"));
            Status = Loc.Instance["DataSource.UrlRead"];
            StatusIsError = false;
        }
        catch (FormatException e)
        {
            Status = e.Message;
            StatusIsError = true;
        }
    }

    private void Load(DataSource source)
    {
        Name = source.Name;
        Folder = source.Folder;
        ConnectionType = source.ConnectionType;
        Color = source.Color;
        Icon = source.Icon;
        Host = source.Transport == Transport.Socket ? source.SocketPath ?? source.Host : source.Host;
        Port = source.Port?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
        Database = source.Database;
        User = source.User;
        Password = _services.Secrets.Get(source.SecretKey) ?? _services.SessionSecrets.Get(source.SecretKey);
        Storage = source.PasswordStorage;
        Tls = source.Tls.Mode;
        ReadOnly = source.ReadOnly;
        DefaultSchema = source.DefaultSchema;
        StartupScript = source.StartupScript;
        Comment = source.Comment;
        Properties = string.Join('\n', source.Properties.Select(p => $"{p.Key}={p.Value}"));
        _connectTimeout = source.ConnectTimeoutSeconds;
        var hop = source.Ssh.Hops.FirstOrDefault() ?? new SshHop();
        SshEnabled = source.Ssh.Enabled;
        SshHost = hop.Host;
        SshPort = hop.Port.ToString(CultureInfo.InvariantCulture);
        SshUser = hop.User;
        SshAuth = hop.Auth;
        SshKeyFile = hop.KeyFile;
        SshSecret = _services.Secrets.Get(source.SshSecretKey(0));
    }

    /// <summary>The data source as the form describes it (without secrets).</summary>
    public DataSource Build()
    {
        var socket = Host.StartsWith('/');
        return _original with
        {
            Name = Name.Trim(),
            Folder = Folder,
            ConnectionType = ConnectionType,
            Color = string.IsNullOrWhiteSpace(Color) ? null : Color.Trim(),
            Icon = Icon,
            Transport = socket ? Transport.Socket : Transport.Tcp,
            Host = socket ? "localhost" : Host.Trim(),
            SocketPath = socket ? Host.Trim() : null,
            Port = int.TryParse(Port, NumberStyles.Integer, CultureInfo.InvariantCulture, out var port) ? port : null,
            Database = Blank(Database),
            User = Blank(User),
            PasswordStorage = Storage,
            PasswordSource = PasswordSource.Saved,
            Tls = _original.Tls with { Mode = Tls },
            ReadOnly = ReadOnly,
            ConnectTimeoutSeconds = _connectTimeout,
            DefaultSchema = Blank(DefaultSchema),
            StartupScript = Blank(StartupScript),
            Comment = Blank(Comment),
            Properties = Properties.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(line => line.Split('=', 2))
                .Where(pair => pair.Length == 2 && pair[0].Trim().Length > 0)
                .ToDictionary(pair => pair[0].Trim(), pair => pair[1].Trim(), StringComparer.OrdinalIgnoreCase),
            Ssh = new SshSettings
            {
                Enabled = SshEnabled,
                Hops = SshHost.Trim().Length == 0 ? [] : [new SshHop
                {
                    Host = SshHost.Trim(),
                    Port = int.TryParse(SshPort, NumberStyles.Integer, CultureInfo.InvariantCulture, out var sshPort) ? sshPort : 22,
                    User = Blank(SshUser),
                    Auth = SshAuth,
                    KeyFile = Blank(SshKeyFile),
                }],
            },
        };
    }

    private static string? Blank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    /// <summary>Stores the typed password (and SSH secret) where the storage policy says, for the given data source.</summary>
    private void StoreSecrets(DataSource source)
    {
        var store = Storage == PasswordStorage.UntilRestart ? _services.SessionSecrets : _services.Secrets;
        if (Storage == PasswordStorage.Never || Password is null)
        {
            _services.Secrets.Delete(source.SecretKey);
        }
        else
        {
            store.Set(source.SecretKey, Password);
        }

        if (SshSecret is { Length: > 0 })
        {
            _services.Secrets.Set(source.SshSecretKey(0), SshSecret);
        }
    }

    [RelayCommand]
    public async Task TestAsync()
    {
        var candidate = Build();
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

    [RelayCommand]
    public void Save()
    {
        if (Name.Trim().Length == 0)
        {
            Status = Loc.Instance["DataSource.NameRequired"];
            StatusIsError = true;
            return;
        }

        var source = Build();
        StoreSecrets(source);
        _original = _services.DataSources.Save(source);
        IsNew = false;
        SetDefaultTitle(_original.Name);
        Status = Loc.Instance["DataSource.Saved"];
        StatusIsError = false;
        Saved?.Invoke(this, _original);
    }

    public override Dictionary<string, string> CaptureState() => new() { ["dataSource"] = _original.Id.ToString("N") };
}

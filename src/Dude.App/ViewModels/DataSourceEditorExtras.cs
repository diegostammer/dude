using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.Core.Connections;

namespace Dude.App.ViewModels;

/// <summary>One session template in the data source editor.</summary>
public sealed partial class SessionTemplateItem : ObservableObject
{
    public SessionTemplateItem(SessionTemplate template, IReadOnlyList<Option<PasswordSource?>> sources)
    {
        Sources = sources;
        Name = template.Name;
        User = template.User;
        PasswordSource = sources.First(s => s.Value == template.PasswordSource);
        ReadOnly = template.ReadOnly;
        StartupScript = template.StartupScript;
        DriverId = template.DriverId;
    }

    public IReadOnlyList<Option<PasswordSource?>> Sources { get; }

    [ObservableProperty] public partial string Name { get; set; }
    [ObservableProperty] public partial string? User { get; set; }
    [ObservableProperty] public partial Option<PasswordSource?> PasswordSource { get; set; }
    [ObservableProperty] public partial bool ReadOnly { get; set; }
    [ObservableProperty] public partial string? StartupScript { get; set; }

    /// <summary>The driver the template switches to (kept as loaded; the editor offers the data source's driver list).</summary>
    public string? DriverId { get; set; }

    public SessionTemplate Build() => new()
    {
        Name = Name.Trim(),
        User = NetworkSettingsEditor.Blank(User),
        PasswordSource = PasswordSource.Value,
        ReadOnly = ReadOnly,
        StartupScript = NetworkSettingsEditor.Blank(StartupScript),
        DriverId = DriverId,
    };
}

/// <summary>The editor's driver choice, sessions, files, project, SQL names, cloud sign-in and templates.</summary>
public sealed partial class DataSourceEditorViewModel
{
    /// <summary>Asks for a line of text (title, current value); null when cancelled.</summary>
    public Func<string, string, Task<string?>>? AskText { get; set; }

    // ---- Driver -------------------------------------------------------------------------------

    /// <summary>The installed drivers (a data source can move to another one).</summary>
    public IReadOnlyList<Option<string>> Drivers => [.. _services.Drivers.All.Select(d => new Option<string>(d.Info.Id, d.Info.Name)).OrderBy(o => o.Label, StringComparer.CurrentCulture)];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsMySql))]
    public partial Option<string>? DriverChoice { get; set; }

    partial void OnDriverChoiceChanged(Option<string>? oldValue, Option<string>? newValue)
    {
        if (oldValue is not null && newValue is not null && oldValue.Value != newValue.Value)
        {
            LoadProperties(CurrentProperties());
        }
    }

    // ---- Sessions -----------------------------------------------------------------------------

    public IReadOnlyList<Option<SessionMode>> SessionModes { get; } =
        [.. Enum.GetValues<SessionMode>().Select(m => new Option<SessionMode>(m, Loc.Instance["SessionMode." + m]))];

    [ObservableProperty] public partial Option<SessionMode> SessionModeChoice { get; set; } = null!;

    public ObservableCollection<SessionTemplateItem> SessionTemplates { get; } = [];

    /// <summary>The password sources a session template may use (the first keeps the data source's).</summary>
    public IReadOnlyList<Option<PasswordSource?>> TemplatePasswordSources =>
        _templateSources ??= [new(null, Loc.Instance["DataSource.KeepDataSource"]), .. PasswordSources.Select(p => new Option<PasswordSource?>(p.Value, p.Label))];

    private IReadOnlyList<Option<PasswordSource?>>? _templateSources;

    [RelayCommand]
    public void AddSessionTemplate()
    {
        SessionTemplates.Add(new SessionTemplateItem(new SessionTemplate { Name = Loc.Instance.Format("SessionTemplate.NewName", SessionTemplates.Count + 1) }, TemplatePasswordSources));
    }

    [RelayCommand]
    public void RemoveSessionTemplate(SessionTemplateItem item) => SessionTemplates.Remove(item);

    // ---- Files, project and names ------------------------------------------------------------------

    /// <summary>The folder of this data source's own files; empty uses DUDE's default (shown as the hint).</summary>
    [ObservableProperty] public partial string FilesFolder { get; set; } = string.Empty;

    public string DefaultFilesFolder => _services.FilesFolderOf(_original with { FilesFolder = null });

    [RelayCommand]
    public Task BrowseFilesFolder() => Browse("DataSource.FilesFolder", FilesFolder, path => FilesFolder = path);

    /// <summary>"Every project", the open workspace and recent ones.</summary>
    public IReadOnlyList<Option<string?>> Projects =>
    [
        new(null, Loc.Instance["DataSource.AllProjects"]),
        .. new[] { _services.Workspaces.Current?.Directory, _original.Project }.Concat(_services.Settings.Current.RecentWorkspaces)
            .OfType<string>().Distinct(StringComparer.Ordinal).Select(p => new Option<string?>(p, Path.GetFileName(Path.TrimEndingDirectorySeparator(p)) + " — " + p)),
    ];

    [ObservableProperty] public partial Option<string?> Project { get; set; } = null!;

    [ObservableProperty] public partial bool QuoteAllIdentifiers { get; set; }

    public IReadOnlyList<Option<SchemaQualification>> Qualifications { get; } =
        [.. Enum.GetValues<SchemaQualification>().Select(q => new Option<SchemaQualification>(q, Loc.Instance["Qualification." + q]))];

    [ObservableProperty] public partial Option<SchemaQualification> Qualification { get; set; } = null!;

    /// <summary>How a generated SELECT names a table of this data source, as the settings above make it.</summary>
    public string NamePreview
    {
        get
        {
            var dialect = Driver.Dialect;
            var schema = Qualification.Value == SchemaQualification.Always || (Qualification.Value == SchemaQualification.ExceptDefault && (DefaultSchema ?? "public") != "sales") ? "sales" : null;
            return "SELECT * FROM " + SqlNames.Format(dialect, QuoteAllIdentifiers, schema, "Orders") + ";";
        }
    }

    partial void OnQuoteAllIdentifiersChanged(bool value) => OnPropertyChanged(nameof(NamePreview));

    partial void OnQualificationChanged(Option<SchemaQualification> value) => OnPropertyChanged(nameof(NamePreview));

    // ---- Watermark ----------------------------------------------------------------------------------

    /// <summary>The connection type's watermark, the choice that shows a watermark of its own, and the one that hides it.</summary>
    public IReadOnlyList<Option<bool?>> WatermarkModes { get; } =
        [new(null, Loc.Instance["DataSource.WatermarkInherit"]), new(true, Loc.Instance["DataSource.WatermarkShow"]), new(false, Loc.Instance["DataSource.WatermarkHide"])];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasOwnWatermark))]
    public partial Option<bool?> WatermarkMode { get; set; } = null!;

    /// <summary>The data source shows a watermark of its own: its text, size and colour can be set.</summary>
    public bool HasOwnWatermark => WatermarkMode.Value == true;

    [ObservableProperty] public partial string WatermarkText { get; set; } = string.Empty;
    [ObservableProperty] public partial string WatermarkSize { get; set; } = string.Empty;
    [ObservableProperty] public partial string WatermarkColor { get; set; } = string.Empty;

    /// <summary>The connection type's watermark (what empty fields take), shown as hints.</summary>
    public WatermarkLook TypeWatermark
    {
        get
        {
            var type = ConnectionTypes.Find(ConnectionType, _services.DataSources.ConnectionTypes);
            return new WatermarkLook(type.WatermarkText ?? type.Name, type.WatermarkSize, type.WatermarkColor ?? type.Color);
        }
    }

    private void LoadWatermark(WatermarkOverride? watermark)
    {
        WatermarkMode = WatermarkModes.First(m => m.Value == watermark?.Show);
        WatermarkText = watermark?.Text ?? string.Empty;
        WatermarkSize = watermark?.Size is { } size ? size.ToString("0", System.Globalization.CultureInfo.InvariantCulture) : string.Empty;
        WatermarkColor = watermark?.Color ?? string.Empty;
    }

    /// <summary>The form's watermark (null takes the type's); false after reporting an invalid size or colour.</summary>
    private bool TryBuildWatermark(out WatermarkOverride? watermark)
    {
        watermark = null;
        if (WatermarkMode.Value is not { } show)
        {
            return true;
        }

        int? size = null;
        if (WatermarkSize.Trim().Length > 0)
        {
            if (NetworkSettingsEditor.Number(WatermarkSize, "DataSource.WatermarkSize", Fail, 12) is not { } value)
            {
                return false;
            }

            size = Math.Min(value, 200);
        }

        if (!AppearanceViewModel.IsHex(WatermarkColor))
        {
            Fail(Loc.Instance["DataSource.WatermarkColorBad"]);
            return false;
        }

        watermark = new WatermarkOverride
        {
            Show = show,
            Text = NetworkSettingsEditor.Blank(WatermarkText),
            Size = size,
            Color = NetworkSettingsEditor.Blank(WatermarkColor)?.ToUpperInvariant(),
        };
        return true;
    }

    // ---- Cloud sign-in ----------------------------------------------------------------------------

    public bool UsesAws => PasswordSourceChoice.Value == PasswordSource.AwsIam;

    public bool UsesAzure => PasswordSourceChoice.Value == PasswordSource.AzureEntra;

    public bool UsesGoogle => PasswordSourceChoice.Value == PasswordSource.GoogleCloud;

    partial void OnPasswordSourceChoiceChanged(Option<PasswordSource> value)
    {
        OnPropertyChanged(nameof(UsesAws));
        OnPropertyChanged(nameof(UsesAzure));
        OnPropertyChanged(nameof(UsesGoogle));
    }

    public IReadOnlyList<Option<AwsCredentialSource>> AwsCredentialSources { get; } =
        [.. Enum.GetValues<AwsCredentialSource>().Select(a => new Option<AwsCredentialSource>(a, Loc.Instance["Aws.Credentials." + a]))];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UsesAwsProfile), nameof(UsesAwsKeys))]
    public partial Option<AwsCredentialSource> AwsCredentials { get; set; } = null!;

    public bool UsesAwsProfile => AwsCredentials.Value == AwsCredentialSource.Profile;

    public bool UsesAwsKeys => AwsCredentials.Value == AwsCredentialSource.Keys;

    /// <summary>The profiles of ~/.aws/config and ~/.aws/credentials, offered while typing.</summary>
    public IReadOnlyList<string> AwsProfiles => new Core.Connections.Cloud.AwsProfiles(_services.Platform, new ShellCommandRunner(_services.Platform), new HttpClient(), TimeProvider.System).ProfileNames;

    [ObservableProperty] public partial string? AwsProfile { get; set; }
    [ObservableProperty] public partial string? AwsRegion { get; set; }
    [ObservableProperty] public partial string? AwsRoleArn { get; set; }
    [ObservableProperty] public partial string? AwsAccessKeyId { get; set; }
    [ObservableProperty] public partial string? AwsSecretAccessKey { get; set; }
    /// <summary>The Microsoft accounts linked in DUDE, after "Azure's own sign-in" (the credential chain: az login, environment, managed identity).</summary>
    public IReadOnlyList<Option<Guid?>> AzureAccounts => _azureAccounts ??=
    [
        new(null, Loc.Instance["Azure.ChainSignIn"]),
        .. _services.Azure.All.Where(a => a.Kind == Core.CloudServices.AccountKind.Microsoft).Select(a => new Option<Guid?>(a.Id, a.ToString())),
    ];

    private IReadOnlyList<Option<Guid?>>? _azureAccounts;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UsesAzureChain))]
    public partial Option<Guid?> AzureAccount { get; set; } = null!;

    /// <summary>No linked account: the client id and browser options of Azure's chain apply.</summary>
    public bool UsesAzureChain => AzureAccount.Value is null;

    [ObservableProperty] public partial string? AzureTenantId { get; set; }
    [ObservableProperty] public partial string? AzureClientId { get; set; }
    [ObservableProperty] public partial bool AzureBrowser { get; set; }
    [ObservableProperty] public partial string? GoogleCredentialsFile { get; set; }

    [RelayCommand]
    public Task BrowseGoogleCredentials() => Browse("DataSource.GoogleFile", GoogleCredentialsFile, path => GoogleCredentialsFile = path);

    // ---- Templates ---------------------------------------------------------------------------------

    /// <summary>Saves the form's settings (without credentials) as a template, asking for its name.</summary>
    [RelayCommand]
    public async Task SaveAsTemplate()
    {
        if (AskText is null || Build() is not { } source || await AskText(Loc.Instance["DataSource.SaveAsTemplate"], Name).ConfigureAwait(true) is not { } name
            || name.Trim().Length == 0)
        {
            return;
        }

        _services.Templates.Save(source, name);
        Status = Loc.Instance.Format("DataSource.TemplateSaved", name.Trim());
        StatusIsError = false;
    }

    // ---- Loading and building ----------------------------------------------------------------------

    private void LoadExtras(DataSource source)
    {
        DriverChoice = Drivers.First(d => d.Value == source.DriverId);
        SessionModeChoice = SessionModes.First(m => m.Value == source.SessionMode);
        SessionTemplates.Clear();
        foreach (var template in source.SessionTemplates)
        {
            SessionTemplates.Add(new SessionTemplateItem(template, TemplatePasswordSources));
        }

        FilesFolder = source.FilesFolder ?? string.Empty;
        Project = Projects.First(p => p.Value == source.Project);
        Qualification = Qualifications.First(q => q.Value == source.Qualification);
        QuoteAllIdentifiers = source.QuoteAllIdentifiers;
        AwsCredentials = AwsCredentialSources.First(a => a.Value == source.Cloud.AwsCredentials);
        AwsProfile = source.Cloud.AwsProfile;
        AwsRegion = source.Cloud.AwsRegion;
        AwsRoleArn = source.Cloud.AwsRoleArn;
        AwsAccessKeyId = source.Cloud.AwsAccessKeyId;
        AwsSecretAccessKey = _services.Secrets.Get(source.AwsSecretKey);
        AzureAccount = AzureAccounts.FirstOrDefault(a => a.Value == source.Cloud.AzureAccountId) ?? AzureAccounts[0];
        AzureTenantId = source.Cloud.AzureTenantId;
        AzureClientId = source.Cloud.AzureClientId;
        AzureBrowser = source.Cloud.AzureBrowser;
        GoogleCredentialsFile = source.Cloud.GoogleCredentialsFile;
        LoadWatermark(source.Watermark);
    }

    private DataSource WithExtras(DataSource source) => source with
    {
        DriverId = DriverChoice!.Value,
        SessionMode = SessionModeChoice.Value,
        SessionTemplates = [.. SessionTemplates.Where(t => t.Name.Trim().Length > 0).Select(t => t.Build())],
        FilesFolder = NetworkSettingsEditor.Blank(FilesFolder),
        Project = Project.Value,
        QuoteAllIdentifiers = QuoteAllIdentifiers,
        Qualification = Qualification.Value,
        Cloud = new CloudSignIn
        {
            AwsCredentials = AwsCredentials.Value,
            AwsProfile = NetworkSettingsEditor.Blank(AwsProfile),
            AwsRegion = NetworkSettingsEditor.Blank(AwsRegion),
            AwsRoleArn = NetworkSettingsEditor.Blank(AwsRoleArn),
            AwsAccessKeyId = NetworkSettingsEditor.Blank(AwsAccessKeyId),
            AzureAccountId = AzureAccount.Value,
            AzureTenantId = NetworkSettingsEditor.Blank(AzureTenantId),
            AzureClientId = NetworkSettingsEditor.Blank(AzureClientId),
            AzureBrowser = AzureBrowser,
            GoogleCredentialsFile = NetworkSettingsEditor.Blank(GoogleCredentialsFile),
        },
    };

    private void StoreExtraSecrets(DataSource source) => NetworkSettingsEditor.Store(_services.Secrets, source.AwsSecretKey, UsesAwsKeys ? AwsSecretAccessKey : null);

    /// <summary>Moves the data source's files when its files folder changed (and the new one holds nothing yet).</summary>
    private void RelocateFiles(DataSource before, DataSource after)
    {
        var from = _services.FilesFolderOf(before);
        var to = _services.FilesFolderOf(after);
        if (from == to || !Directory.Exists(from) || (Directory.Exists(to) && Directory.EnumerateFileSystemEntries(to).Any()))
        {
            return;
        }

        Directory.CreateDirectory(to);
        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(to, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Move(file, target);
        }

        Directory.Delete(from, recursive: true);
    }

    /// <summary>Every property the form holds now (typed and free text), to carry over to another driver.</summary>
    private Dictionary<string, string> CurrentProperties()
    {
        var properties = Properties.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(line => line.Split('=', 2))
            .Where(pair => pair.Length == 2 && pair[0].Trim().Length > 0)
            .ToDictionary(pair => pair[0].Trim(), pair => pair[1].Trim(), StringComparer.OrdinalIgnoreCase);
        foreach (var item in DriverProperties.Where(i => i.Effective is not null))
        {
            properties[item.Name] = item.Effective!;
        }

        return properties;
    }
}

using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.Core.Appearance;
using Dude.Core.Commands;
using Dude.Core.Diagnostics;
using Dude.Core.Notifications;
using Dude.Core.Search;
using Dude.Core.Settings;
using Dude.Core.Text;
using Microsoft.Extensions.Logging;

namespace Dude.App.ViewModels;

/// <summary>A page in the settings tree; its title follows the interface language.</summary>
public sealed class SettingsPage : ObservableObject
{
    public SettingsPage(string id, string titleKey)
    {
        Id = id;
        TitleKey = titleKey;
        Loc.Instance.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(Loc.Language))
            {
                OnPropertyChanged(nameof(Title));
            }
        };
    }

    public string Id { get; }

    public string TitleKey { get; }

    public string Title => Loc.Instance[TitleKey];
}

/// <summary>One row of the keymap editor.</summary>
public sealed partial class ShortcutRowViewModel(CommandDefinition command, string gestures, bool conflict) : ObservableObject
{
    public string CommandId => command.Id;

    public string Title => command.Title;

    public string Category => command.Category;

    [ObservableProperty]
    public partial string Gestures { get; set; } = gestures;

    public bool HasConflict => conflict;
}

/// <summary>Unified settings editor (a document tab). Every change is saved immediately.</summary>
public sealed partial class SettingsDocumentViewModel : DudeDocument
{
    public const string KindName = "settings";

    private readonly AppServices _services;
    private readonly MainWindowViewModel _main;

    public SettingsDocumentViewModel(AppServices services, MainWindowViewModel main, string id = KindName)
        : base(KindName, id, Loc.Instance["Settings.Tab"], "Settings.Tab")
    {
        _services = services;
        _main = main;
        Console = new ConsoleSettingsViewModel(services) { Dialogs = () => main.FileDialogs };
        RunConfigurations = new RunConfigurationsViewModel(services)
        {
            Run = name => RunConfigurationRunner.RunAsync(main, services, name),
            Changed = () => RunConfigurationRunner.RegisterCommands(services, () => main.Windows?.Active ?? main),
        };
        DataEditor = new DataEditorSettingsViewModel(services);
        SelectedPage = Pages[0];
        RefreshShortcuts();
        RefreshThemes();
        RefreshQuickLists();
        RefreshWorkspaces();
        RefreshCertificates();
        services.Settings.Changed += (_, _) => RefreshWorkspaces();
    }

    public override Dictionary<string, string> CaptureState() => new() { ["page"] = SelectedPage.Id };

    public override void RestoreState(IReadOnlyDictionary<string, string> state)
    {
        if (state.TryGetValue("page", out var page) && Pages.FirstOrDefault(p => p.Id == page) is { } found)
        {
            SelectedPage = found;
        }
    }

    /// <summary>True when the administrator's policy fixes the setting at <paramref name="path"/>.</summary>
    public bool IsLocked(string path) => _services.Settings.IsLocked(path);

    /// <summary>True when the administrator fixes some settings (the page says so; their controls are disabled).</summary>
    public bool HasLockedSettings => _services.Settings.LockedPaths.Count > 0;

    private AppSettings S => _services.Settings.Current;

    /// <summary>Raised when appearance options change, so the application re-applies theme and fonts.</summary>
    public event EventHandler? AppearanceChanged;

    public IReadOnlyList<SettingsPage> Pages { get; } =
    [
        new("appearance", "Settings.Page.Appearance"),
        new("language", "Settings.Page.Language"),
        new("keymap", "Settings.Page.Keymap"),
        new("tabs", "Settings.Page.Tabs"),
        new("accessibility", "Settings.Page.Accessibility"),
        new("notifications", "Settings.Page.Notifications"),
        new("passwords", "Settings.Page.Passwords"),
        new("network", "Settings.Page.Network"),
        new("connections", "Settings.Page.Connections"),
        new("startup", "Settings.Page.Startup"),
        new("presentation", "Settings.Page.Presentation"),
        new("advanced", "Settings.Page.Advanced"),
        new("privacy", "Settings.Page.Privacy"),
        new("diagnostics", "Settings.Page.Diagnostics"),
        new("editor", "Settings.Page.Editor"),
        new("execution", "Settings.Page.Execution"),
        new("codestyle", "Settings.Page.CodeStyle"),
        new("templates", "Settings.Page.Templates"),
        new("runconfigs", "Settings.Page.RunConfigurations"),
        new("terminal", "Settings.Page.Terminal"),
        new("permissions", "Settings.Page.Permissions"),
        new("modeling", "Settings.Page.Modeling"),
    ];

    /// <summary>The SQL editor, execution and code style pages.</summary>
    public ConsoleSettingsViewModel Console { get; }

    /// <summary>The data editor section (at the end of the execution page).</summary>
    public DataEditorSettingsViewModel DataEditor { get; }

    public RunConfigurationsViewModel RunConfigurations { get; }

    /// <summary>
    /// The page shown. A filter that hides it clears the list's selection, which keeps the page shown rather than
    /// showing none.
    /// </summary>
    public SettingsPage SelectedPage
    {
        get => _selectedPage!;
        set
        {
            if (value is not null && value != _selectedPage)
            {
                _selectedPage = value;
                OnPropertyChanged();
                if (value.Id == "diagnostics")
                {
                    RefreshDiagnostics(); // what the page shows is read when it opens
                }
                else if (value.Id == "passwords")
                {
                    RefreshSavedSecrets();
                    TrustedCommandList = _services.TrustedCommands.Text;
                }
            }
        }
    }

    private SettingsPage? _selectedPage;

    [ObservableProperty]
    public partial string Filter { get; set; } = string.Empty;

    /// <summary>Pages that match the filter (speed search over page titles and their options).</summary>
    public IEnumerable<SettingsPage> VisiblePages =>
        Filter.Length == 0 ? Pages
        : Pages.Where(p => SearchEntries.Any(e => e.Page == p.Title && FuzzyMatcher.Score(Filter, e.Title) is not null)
                           || FuzzyMatcher.Score(Filter, p.Title) is not null);

    partial void OnFilterChanged(string value) => OnPropertyChanged(nameof(VisiblePages));

    /// <summary>Options searchable from Search Everywhere and the settings filter.</summary>
    public IEnumerable<SettingsEntry> SearchEntries =>
    [
        Entry("appearance", "Settings.Theme"), Entry("appearance", "Settings.Accent"), Entry("appearance", "Settings.UiFont"),
        Entry("appearance", "Settings.EditorFont"), Entry("appearance", "Settings.Zoom"), Entry("appearance", "Settings.BackgroundImage"),
        Entry("appearance", "Settings.ClassicLayout"), Entry("appearance", "Settings.CustomTheme"), Entry("appearance", "Settings.GridFont"),
        Entry("appearance", "Settings.FallbackFonts"), Entry("appearance", "Settings.ShellFont"), Entry("appearance", "Settings.SyntaxScheme"),
        Entry("language", "Settings.Language"), Entry("language", "Settings.Encoding"), Entry("language", "Settings.FallbackEncoding"),
        Entry("tabs", "Settings.TabPlacement"), Entry("tabs", "Settings.LabelPattern"), Entry("tabs", "Settings.MiddleClickCloses"),
        Entry("tabs", "Settings.DoubleClick"), Entry("tabs", "Settings.OpenIn"), Entry("tabs", "Settings.Favorites"),
        Entry("startup", "Settings.StartupTabs"), Entry("language", "Settings.Recovery"), Entry("tabs", "Settings.MultipleTabs"), Entry("tabs", "Settings.ClosedTabHistory"), Entry("tabs", "Settings.MaxOpenTabs"), Entry("tabs", "Settings.PreviewTabs"),
        Entry("accessibility", "Settings.AlwaysShowFocus"), Entry("accessibility", "Settings.KeyboardOnly"),
        Entry("advanced", "Settings.Runtime"),
        Entry("privacy", "Settings.Privacy"),
        Entry("keymap", "Settings.KeymapPreset"), Entry("keymap", "Settings.Shortcuts"), Entry("keymap", "Settings.QuickLists"),
        Entry("notifications", "Settings.AutoClose"), Entry("notifications", "Settings.ShowToasts"), Entry("notifications", "Settings.MutedGroups"),
        Entry("language", "Settings.AutoSave"), Entry("language", "Settings.LargeFiles"), Entry("language", "Settings.UseEditorConfig"),
        Entry("language", "Settings.OfflineDialect"), Entry("language", "Settings.FileAssociations"), Entry("terminal", "Settings.TerminalProfiles"), Entry("terminal", "Settings.PowerShellPath"), Entry("terminal", "Settings.MySqlToolsFolder"), Entry("terminal", "Settings.BackupFolder"), Entry("terminal", "Settings.EditorServicesPath"), Entry("permissions", "Settings.Page.Permissions"),
        Entry("modeling", "Settings.ModelUndoSteps"), Entry("modeling", "Settings.ModelAutoSave"), Entry("modeling", "Settings.AlterAlgorithm"), Entry("modeling", "Settings.AlterLock"), Entry("modeling", "Settings.TableTemplates"),
        Entry("passwords", "Settings.PasswordStorage"), Entry("passwords", "Settings.ConfirmShellCommands"), Entry("passwords", "Settings.EncryptDataSources"),
        Entry("network", "Settings.Proxy"), Entry("network", "Settings.Certificates"), Entry("network", "Settings.SystemCertificates"),
        Entry("connections", "Settings.TemplatesFolder"), Entry("connections", "Settings.SharedFolders"), Entry("connections", "Settings.ServerAliases"), Entry("tabs", "Settings.FullDataSourceNames"),
        Entry("startup", "Settings.ShowWelcome"), Entry("startup", "Settings.ShowExplorer"), Entry("startup", "Settings.ConnectionsLayout"), Entry("startup", "Settings.SelectLastConnection"), Entry("startup", "Settings.RestoreLayout"), Entry("startup", "Settings.MultipleInstances"),
        Entry("startup", "Settings.ReopenWorkspace"), Entry("startup", "Settings.TrustedWorkspaces"), Entry("startup", "Settings.ClearRecentWorkspaces"),
        Entry("network", "Settings.ProxyUser"), Entry("advanced", "Settings.RuntimeExtra"),
        Entry("diagnostics", "Cmd.CopySystemInfo"), Entry("diagnostics", "Cmd.OpenLogFile"),
        Entry("presentation", "Settings.PresenterScale"), Entry("presentation", "Settings.ActionOverlay"),
        Entry("advanced", "Settings.Preview"), Entry("advanced", "Settings.LogLevel"), Entry("advanced", "Settings.AdvancedOptions"),
        Entry("advanced", "Settings.Confirmations"),
        Entry("diagnostics", "Settings.SupportBundle"), Entry("diagnostics", "Settings.ClearCaches"), Entry("diagnostics", "Settings.Folders"),
        Entry("diagnostics", "Settings.ExportImport"),
        Entry("editor", "Settings.DangerWarnings"), Entry("editor", "Settings.AutoCloseBrackets"), Entry("editor", "Settings.ShowWhitespace"),
        Entry("codestyle", "Settings.BreakBeforeOn"), Entry("codestyle", "Settings.AliasStyle"), Entry("codestyle", "Settings.AlignAliases"), Entry("codestyle", "Settings.RemoveBrackets"),
        Entry("codestyle", "Settings.ExportCodeStyle"), Entry("editor", "Settings.ShowLineNumbers"), Entry("editor", "Settings.VirtualSpace"), Entry("editor", "Settings.FastScrollMultiplier"), Entry("appearance", "Settings.SyntaxColors"),
        Entry("editor", "Settings.ConsoleTitle"), Entry("execution", "Console.MaxRows"), Entry("execution", "Settings.DataEditor"), Entry("execution", "Console.Timeout"),
        Entry("execution", "Console.OnError"), Entry("execution", "Settings.MapUrl"), Entry("execution", "Console.Delimiter"), Entry("execution", "Console.ParameterMarkers"),
        Entry("codestyle", "Settings.KeywordCase"), Entry("codestyle", "Settings.IndentSize"), Entry("codestyle", "Settings.LeadingCommas"),
    ];

    private SettingsEntry Entry(string pageId, string key)
    {
        var page = Pages.First(p => p.Id == pageId);
        return new SettingsEntry(Loc.Instance[key], page.Title, () => Open(pageId));
    }

    /// <summary>Opens the settings tab on a page.</summary>
    public void Open(string pageId)
    {
        SelectedPage = Pages.First(p => p.Id == pageId);

        _main.OpenSettings();
    }

    private void Save(bool appearance = false)
    {
        _services.Settings.Save();
        _main.RefreshFromSettings();
        if (appearance)
        {
            AppearanceChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    // ---- Appearance -------------------------------------------------------------------------

    public IReadOnlyList<ThemeMode> Themes { get; } = Enum.GetValues<ThemeMode>();

    public ThemeMode Theme
    {
        get => S.Appearance.Theme;
        set { S.Appearance.Theme = value; Save(appearance: true); OnPropertyChanged(); }
    }

    public string AccentColor
    {
        get => S.Appearance.AccentColor;
        set { S.Appearance.AccentColor = value; Save(appearance: true); OnPropertyChanged(); }
    }

    public string UiFontFamily
    {
        get => S.Appearance.UiFontFamily;
        set { S.Appearance.UiFontFamily = value; Save(appearance: true); OnPropertyChanged(); }
    }

    public double UiFontSize
    {
        get => S.Appearance.UiFontSize;
        set { S.Appearance.UiFontSize = Math.Clamp(value, 9, 32); Save(appearance: true); OnPropertyChanged(); }
    }

    public string EditorFontFamily
    {
        get => S.Appearance.EditorFontFamily;
        set { S.Appearance.EditorFontFamily = value; Save(appearance: true); OnPropertyChanged(); }
    }

    public double EditorFontSize
    {
        get => S.Appearance.EditorFontSize;
        set { S.Appearance.EditorFontSize = Math.Clamp(value, 8, 48); Save(appearance: true); OnPropertyChanged(); }
    }

    public double ZoomPercent
    {
        get => S.Appearance.Zoom * 100;
        set { _main.SetZoom(value / 100); OnPropertyChanged(); }
    }

    public string? BackgroundImageFile
    {
        get => S.Appearance.BackgroundImageFile;
        set { S.Appearance.BackgroundImageFile = string.IsNullOrWhiteSpace(value) ? null : value; Save(); OnPropertyChanged(); }
    }

    public double BackgroundImageOpacity
    {
        get => S.Appearance.BackgroundImageOpacity * 100;
        set { S.Appearance.BackgroundImageOpacity = Math.Clamp(value / 100, 0, 1); Save(); OnPropertyChanged(); }
    }

    public string? CustomThemeFile
    {
        get => S.Appearance.CustomThemeFile;
        set
        {
            S.Appearance.CustomThemeFile = string.IsNullOrWhiteSpace(value) ? null : value;
            Save(appearance: true);
            OnPropertyChanged();
            OnPropertyChanged(nameof(SelectedCustomTheme));
            LoadThemeEditor();
        }
    }

    public bool ClassicLayout
    {
        get => S.Appearance.ClassicLayout;
        set { S.Appearance.ClassicLayout = value; Save(); OnPropertyChanged(); }
    }

    public string GridFontFamily
    {
        get => S.Appearance.GridFontFamily;
        set { S.Appearance.GridFontFamily = value; Save(appearance: true); OnPropertyChanged(); }
    }

    public double GridFontSize
    {
        get => S.Appearance.GridFontSize;
        set { S.Appearance.GridFontSize = Math.Clamp(value, 8, 32); Save(appearance: true); OnPropertyChanged(); }
    }

    public string FallbackFontFamilies
    {
        get => S.Appearance.FallbackFontFamilies;
        set { S.Appearance.FallbackFontFamilies = value; Save(appearance: true); OnPropertyChanged(); }
    }

    public IReadOnlyList<BackgroundFill> BackgroundFills { get; } = Enum.GetValues<BackgroundFill>();

    public BackgroundFill BackgroundImageFill
    {
        get => S.Appearance.BackgroundImageFill;
        set { S.Appearance.BackgroundImageFill = value; Save(); OnPropertyChanged(); }
    }

    // ---- Colour themes (JSON files in the themes folder) -------------------------------------

    public ThemeLibrary ThemeLibrary => new(_services.Paths.Themes);

    public string ThemeFolderText => Loc.Instance.Format("Settings.ThemeFolder", _services.Paths.Themes);

    /// <summary>"None" plus every theme in the library.</summary>
    public ObservableCollection<ThemeChoice> CustomThemes { get; } = [];

    public ThemeChoice SelectedCustomTheme
    {
        get => CustomThemes.FirstOrDefault(t => t.File == S.Appearance.CustomThemeFile) ?? CustomThemes[0];
        set
        {
            if (value is not null)
            {
                CustomThemeFile = value.File;
            }
        }
    }

    [ObservableProperty]
    public partial string NewThemeName { get; set; } = string.Empty;

    public void RefreshThemes()
    {
        CustomThemes.Clear();
        CustomThemes.Add(new ThemeChoice(null, Loc.Instance["Settings.NoCustomTheme"]));
        foreach (var (file, theme) in ThemeLibrary.List())
        {
            CustomThemes.Add(new ThemeChoice(file, theme.Name));
        }

        OnPropertyChanged(nameof(SelectedCustomTheme));
        LoadThemeEditor();
    }

    /// <summary>Creates a theme from the current base variant so it can be edited as JSON.</summary>
    [RelayCommand]
    public void CreateTheme()
    {
        var name = string.IsNullOrWhiteSpace(NewThemeName) ? Loc.Instance["Settings.MyTheme"] : NewThemeName.Trim();
        var file = ThemeLibrary.Save(ThemeService.StarterTheme(name, S.Appearance.Theme));
        RefreshThemes();
        CustomThemeFile = file;
        RefreshThemes();
    }

    [RelayCommand]
    public void DuplicateTheme()
    {
        if (S.Appearance.CustomThemeFile is { } file && !string.IsNullOrWhiteSpace(NewThemeName))
        {
            CustomThemeFile = ThemeLibrary.Duplicate(file, NewThemeName.Trim());
            RefreshThemes();
        }
    }

    [RelayCommand]
    public void RenameTheme()
    {
        if (S.Appearance.CustomThemeFile is { } file && !string.IsNullOrWhiteSpace(NewThemeName))
        {
            CustomThemeFile = ThemeLibrary.Rename(file, NewThemeName.Trim());
            RefreshThemes();
        }
    }

    /// <summary>Asks first (a question the user can turn off with "Don't ask again"), then deletes the selected theme.</summary>
    [RelayCommand]
    public async Task ConfirmDeleteThemeAsync()
    {
        if (SelectedCustomTheme.File is not null
            && await _main.Confirm.AskAsync(Loc.Instance["Settings.ThemeDelete"], Loc.Instance.Format("Settings.ThemeDeleteConfirm", SelectedCustomTheme.Name), "settings.deleteTheme").ConfigureAwait(true))
        {
            DeleteTheme();
        }
    }

    [RelayCommand]
    public void DeleteTheme()
    {
        if (S.Appearance.CustomThemeFile is { } file)
        {
            ThemeLibrary.Delete(file);
            CustomThemeFile = null;
            RefreshThemes();
        }
    }

    // ---- Theme colour editor ----------------------------------------------------------------------

    private ColorTheme? _editedTheme;

    /// <summary>True while a custom theme is selected: its base, author and colours can be edited here.</summary>
    public bool IsEditingTheme => _editedTheme is not null;

    public IReadOnlyList<string> ThemeBases { get; } = ["light", "dark"];

    /// <summary>The colours of the selected theme: each with a swatch and a #RRGGBB box; valid edits apply at once.</summary>
    public ObservableCollection<ThemeColorRowViewModel> ThemeColors { get; } = [];

    /// <summary>Why the edited theme cannot be applied (an invalid colour), or null.</summary>
    [ObservableProperty]
    public partial string? ThemeErrors { get; set; }

    public string ThemeBase
    {
        get => _editedTheme?.Base ?? "light";
        set
        {
            if (_editedTheme is not null && value is not null)
            {
                _editedTheme.Base = value;
                SaveEditedTheme();
                OnPropertyChanged();
            }
        }
    }

    public string ThemeAuthor
    {
        get => _editedTheme?.Author ?? string.Empty;
        set
        {
            if (_editedTheme is not null)
            {
                _editedTheme.Author = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
                SaveEditedTheme();
                OnPropertyChanged();
            }
        }
    }

    private void LoadThemeEditor()
    {
        _editedTheme = S.Appearance.CustomThemeFile is { } file && File.Exists(file) && ThemeLibrary.TryLoad(file, out var theme) ? theme : null;
        ThemeColors.Clear();
        ThemeErrors = null;
        if (_editedTheme is { } edited)
        {
            foreach (var key in ThemeService.ThemeKeys.Keys.Union(edited.Colors.Keys, StringComparer.OrdinalIgnoreCase))
            {
                ThemeColors.Add(new ThemeColorRowViewModel(key, edited.Colors.GetValueOrDefault(key, string.Empty), OnThemeColorChanged));
            }
        }

        OnPropertyChanged(nameof(IsEditingTheme));
        OnPropertyChanged(nameof(ThemeBase));
        OnPropertyChanged(nameof(ThemeAuthor));
    }

    private void OnThemeColorChanged(ThemeColorRowViewModel row)
    {
        var colors = _editedTheme!.Colors;
        var existing = colors.Keys.FirstOrDefault(k => string.Equals(k, row.Key, StringComparison.OrdinalIgnoreCase)) ?? row.Key;
        if (row.Hex.Trim().Length == 0)
        {
            colors.Remove(existing);
        }
        else
        {
            colors[existing] = row.Hex.Trim();
        }

        SaveEditedTheme();
    }

    /// <summary>Writes the edited theme back to its file and re-applies it (live preview); invalid themes are only reported.</summary>
    private void SaveEditedTheme()
    {
        var errors = _editedTheme!.Validate();
        ThemeErrors = errors.Count == 0 ? null : string.Join(Environment.NewLine, errors);
        if (errors.Count > 0)
        {
            return;
        }

        var file = S.Appearance.CustomThemeFile!;
        File.WriteAllText(file, System.Text.Json.JsonSerializer.Serialize(_editedTheme, ThemeJson));
        Save(appearance: true);
    }

    private static readonly System.Text.Json.JsonSerializerOptions ThemeJson = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>Copies a shared theme file into the library and selects it.</summary>
    public void ImportTheme(string file)
    {
        try
        {
            CustomThemeFile = ThemeLibrary.Import(file);
            RefreshThemes();
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or IOException or UnauthorizedAccessException)
        {
            _services.Notifications.Post(Loc.Instance["Settings.CustomTheme"], ex.Message, NotificationSeverity.Error, "settings");
        }
    }

    // ---- Language ---------------------------------------------------------------------------

    public IReadOnlyList<LanguageItem> Languages => Loc.Languages;

    public LanguageItem Language
    {
        get => Loc.Languages.FirstOrDefault(l => l.Key == S.Language, Loc.Languages[0]);
        set
        {
            S.Language = value.Key;
            Loc.Instance.SetLanguage(value.Key);
            Save();
            OnPropertyChanged();
            OnPropertyChanged(nameof(Pages));
        }
    }

    // ---- Text encodings -----------------------------------------------------------------------

    public IReadOnlyList<EncodingOption> Encodings => TextEncodings.Available;

    public EncodingOption? DefaultEncoding
    {
        get => Encodings.FirstOrDefault(e => e.Name == S.Text.DefaultEncoding);
        set { if (value is not null) { S.Text.DefaultEncoding = value.Name; Save(); OnPropertyChanged(); } }
    }

    public EncodingOption? FallbackEncoding
    {
        get => Encodings.FirstOrDefault(e => e.Name == S.Text.FallbackEncoding);
        set { if (value is not null) { S.Text.FallbackEncoding = value.Name; Save(); OnPropertyChanged(); } }
    }

    /// <summary>Seconds between copies of unsaved files kept for recovery; 0 turns it off.</summary>
    public int RecoverySeconds
    {
        get => S.Text.RecoverySeconds;
        set { S.Text.RecoverySeconds = Math.Clamp(value, 0, 3600); Save(); OnPropertyChanged(); }
    }

    /// <summary>Seconds after the last edit before a changed file saves itself; 0 turns autosave off.</summary>
    public int AutoSaveSeconds
    {
        get => S.Text.AutoSaveSeconds;
        set { S.Text.AutoSaveSeconds = Math.Clamp(value, 0, 3600); Save(); OnPropertyChanged(); }
    }

    /// <summary>Files bigger than this many MB open only their beginning.</summary>
    public int LargeFileMegabytes
    {
        get => S.Text.LargeFileMegabytes;
        set { S.Text.LargeFileMegabytes = Math.Clamp(value, 1, 2048); Save(); OnPropertyChanged(); }
    }

    public bool UseEditorConfig
    {
        get => S.Text.UseEditorConfig;
        set { S.Text.UseEditorConfig = value; Save(); OnPropertyChanged(); }
    }

    /// <summary>The extensions opened in a chosen editor, as "ext = kind" lines.</summary>
    public string FileAssociations
    {
        get => Dude.Core.Settings.FileAssociations.Format(S.Text.FileAssociations);
        set
        {
            S.Text.FileAssociations = Dude.Core.Settings.FileAssociations.Parse(value ?? string.Empty);
            Save();
        }
    }

    public bool FormatSqlOnSave
    {
        get => S.Text.FormatSqlOnSave;
        set { S.Text.FormatSqlOnSave = value; Save(); OnPropertyChanged(); }
    }

    /// <summary>The dialects a file without a data source can use.</summary>
    public IReadOnlyList<FilterChoice<string>> OfflineDialects { get; } =
    [
        new("PostgreSQL", "postgresql"),
        new("MySQL / MariaDB", "mysql"),
        new(Loc.Instance["Settings.StandardSql"], StandardSql.Name),
    ];

    public FilterChoice<string>? OfflineDialect
    {
        get => OfflineDialects.FirstOrDefault(d => d.Value == S.Text.OfflineDialect) ?? OfflineDialects[0];
        set
        {
            if (value is not null)
            {
                S.Text.OfflineDialect = value.Value!;
                Save();
                OnPropertyChanged();
            }
        }
    }

    // ---- Terminal ------------------------------------------------------------------------------

    /// <summary>The shells the terminal can start (found ones and the user's own).</summary>
    public IReadOnlyList<string> TerminalProfiles => [.. _main.Factory.Terminal.Profiles.Select(p => p.Name)];

    public string? TerminalDefault
    {
        get => TerminalProfiles.FirstOrDefault(p => p == S.Terminal.DefaultProfile);
        set
        {
            S.Terminal.DefaultProfile = value ?? string.Empty;
            Save();
            OnPropertyChanged();
        }
    }

    /// <summary>The user's own shells, one per line: "name = command arguments".</summary>
    public string TerminalCustomProfiles
    {
        get => string.Join(Environment.NewLine, S.Terminal.Profiles.Select(p => $"{p.Name} = {(p.Command + " " + p.Arguments).Trim()}"));
        set
        {
            S.Terminal.Profiles = [.. value.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(ParseProfile).OfType<TerminalProfile>()];
            Save();
            _main.Factory.Terminal.LoadProfiles();
            OnPropertyChanged();
            OnPropertyChanged(nameof(TerminalProfiles));
            OnPropertyChanged(nameof(TerminalDefault));
        }
    }

    /// <summary>"name = command arguments" as a shell profile, or null when the line is not one.</summary>
    internal static TerminalProfile? ParseProfile(string line)
    {
        var parts = line.Split('=', 2, StringSplitOptions.TrimEntries);
        if (parts.Length < 2 || parts[0].Length == 0 || parts[1].Length == 0)
        {
            return null;
        }

        var command = parts[1].Split(' ', 2, StringSplitOptions.TrimEntries);
        return new TerminalProfile { Name = parts[0], Command = command[0], Arguments = command.Length > 1 ? command[1] : string.Empty };
    }

    // ---- Database tools ------------------------------------------------------------------------

    /// <summary>The folder of mysqldump, mysql and mysqlsh; empty: the PATH.</summary>
    public string MySqlToolsFolder
    {
        get => S.DatabaseTools.MySqlFolder;
        set => SetTool(() => S.DatabaseTools.MySqlFolder = value.Trim());
    }

    /// <summary>The mysql client the "Open mysql client" entry runs; empty: mysql in the folder above.</summary>
    public string MySqlClientPath
    {
        get => S.DatabaseTools.MySqlClient;
        set => SetTool(() => S.DatabaseTools.MySqlClient = value.Trim());
    }

    /// <summary>MySQL Shell; empty: mysqlsh in the folder above.</summary>
    public string MySqlShellPath
    {
        get => S.DatabaseTools.MySqlShell;
        set => SetTool(() => S.DatabaseTools.MySqlShell = value.Trim());
    }

    /// <summary>Where new backups go; empty: the home folder.</summary>
    public string BackupFolder
    {
        get => S.DatabaseTools.BackupFolder;
        set => SetTool(() => S.DatabaseTools.BackupFolder = value.Trim());
    }

    private void SetTool(Action set, [System.Runtime.CompilerServices.CallerMemberName] string? name = null)
    {
        set();
        Save();
        OnPropertyChanged(name);
    }

    // ---- PowerShell ----------------------------------------------------------------------------

    /// <summary>The pwsh executable the PowerShell editor uses; empty: the one on the PATH.</summary>
    public string PowerShellExecutable
    {
        get => S.PowerShell.Executable;
        set
        {
            S.PowerShell.Executable = value.Trim();
            Save();
            OnPropertyChanged();
            OnPropertyChanged(nameof(PowerShellStatus));
        }
    }

    /// <summary>The folder of the unzipped PowerShell Editor Services release.</summary>
    public string PowerShellEditorServices
    {
        get => S.PowerShell.EditorServices;
        set
        {
            S.PowerShell.EditorServices = value.Trim();
            Save();
            OnPropertyChanged();
            OnPropertyChanged(nameof(PowerShellStatus));
        }
    }

    /// <summary>What the PowerShell editor found, or what is missing and where to get it.</summary>
    public string PowerShellStatus => _services.PowerShell.Setup is var setup && PowerShellLanguage.Problem(setup) is { } problem
        ? problem
        : Loc.Instance.Format("Settings.PowerShellFound", setup.Executable!, setup.EditorServices!);

    // ---- Permissions ---------------------------------------------------------------------------

    /// <summary>The connection types whose permission mode can be set.</summary>
    public IReadOnlyList<string> PermissionTypes => [.. _services.DataSources.AllConnectionTypes.Select(t => t.Name)];

    /// <summary>Run, ask first or refuse, in the user's language.</summary>
    public IReadOnlyList<FilterChoice<Core.Execution.PermissionAction>> PermissionActions { get; } =
        [.. Enum.GetValues<Core.Execution.PermissionAction>().Select(a => new FilterChoice<Core.Execution.PermissionAction>(Loc.Instance["Permission." + a], a))];

    private FilterChoice<Core.Execution.PermissionAction> Choice(Core.Execution.PermissionAction? action) => PermissionActions[(int)(action ?? default)];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(QueryPermission), nameof(DataChangePermission), nameof(StructurePermission), nameof(OtherPermission))]
    public partial string? PermissionType { get; set; }

    private Core.Execution.PermissionRule? Rule => S.Permissions.Rules.FirstOrDefault(r => r.ConnectionType == PermissionType);

    /// <summary>Changes the rule of the chosen connection type (creating it on the first change).</summary>
    private void SetPermission(Action<Core.Execution.PermissionRule> change, [System.Runtime.CompilerServices.CallerMemberName] string? property = null)
    {
        if (PermissionType is null)
        {
            return;
        }

        if (Rule is not { } rule)
        {
            rule = new Core.Execution.PermissionRule { ConnectionType = PermissionType };
            S.Permissions.Rules.Add(rule);
        }

        change(rule);
        Save();
        OnPropertyChanged(property);
    }

    public FilterChoice<Core.Execution.PermissionAction> QueryPermission
    {
        get => Choice(Rule?.Query);
        set => SetPermission(r => r.Query = value?.Value ?? r.Query);
    }

    public FilterChoice<Core.Execution.PermissionAction> DataChangePermission
    {
        get => Choice(Rule?.DataChange);
        set => SetPermission(r => r.DataChange = value?.Value ?? r.DataChange);
    }

    public FilterChoice<Core.Execution.PermissionAction> StructurePermission
    {
        get => Choice(Rule?.Structure);
        set => SetPermission(r => r.Structure = value?.Value ?? r.Structure);
    }

    public FilterChoice<Core.Execution.PermissionAction> OtherPermission
    {
        get => Choice(Rule?.Other);
        set => SetPermission(r => r.Other = value?.Value ?? r.Other);
    }

    /// <summary>Ask before saving, compiling or running functions, procedures and triggers.</summary>
    public bool ConfirmCodeObjects
    {
        get => S.Permissions.ConfirmCodeObjects;
        set { S.Permissions.ConfirmCodeObjects = value; Save(); OnPropertyChanged(); }
    }

    public bool WriteBom
    {
        get => S.Text.WriteBom;
        set { S.Text.WriteBom = value; Save(); OnPropertyChanged(); }
    }

    // ---- Tabs -------------------------------------------------------------------------------

    public IReadOnlyList<TabPlacement> TabPlacements { get; } = Enum.GetValues<TabPlacement>();

    public TabPlacement TabPlacement
    {
        get => S.Tabs.Placement;
        set { S.Tabs.Placement = value; Save(); _main.Factory.SetTabPlacement(value); OnPropertyChanged(); }
    }

    public bool AllowMultipleTabsPerObject
    {
        get => S.Tabs.AllowMultipleTabsPerObject;
        set { S.Tabs.AllowMultipleTabsPerObject = value; Save(); OnPropertyChanged(); }
    }

    public int ClosedTabHistory
    {
        get => S.Tabs.ClosedTabHistory;
        set { S.Tabs.ClosedTabHistory = Math.Clamp(value, 0, 200); Save(); OnPropertyChanged(); }
    }

    public bool PreviewTabs
    {
        get => S.Tabs.PreviewTabs;
        set { S.Tabs.PreviewTabs = value; Save(); OnPropertyChanged(); }
    }

    public int MaxOpenTabs
    {
        get => S.Tabs.MaxOpenTabs;
        set { S.Tabs.MaxOpenTabs = Math.Clamp(value, 0, 500); Save(); OnPropertyChanged(); }
    }

    /// <summary>Label of console and table tabs; empty means "{title}".</summary>
    public string TabLabelPattern
    {
        get => S.Tabs.LabelPattern;
        set { S.Tabs.LabelPattern = string.IsNullOrWhiteSpace(value) ? "{title}" : value; Save(); OnPropertyChanged(); }
    }

    public bool MiddleClickCloses
    {
        get => S.Tabs.MiddleClickCloses;
        set { S.Tabs.MiddleClickCloses = value; Save(); OnPropertyChanged(); }
    }

    public IReadOnlyList<TabDoubleClick> TabDoubleClicks { get; } = Enum.GetValues<TabDoubleClick>();

    public TabDoubleClick TabDoubleClick
    {
        get => S.Tabs.DoubleClick;
        set { S.Tabs.DoubleClick = value; Save(); OnPropertyChanged(); }
    }

    public IReadOnlyList<TabTarget> TabTargets { get; } = Enum.GetValues<TabTarget>();

    public TabTarget OpenIn
    {
        get => S.Tabs.OpenIn;
        set { S.Tabs.OpenIn = value; Save(); OnPropertyChanged(); }
    }

    /// <summary>The favourites, each with a "Remove" button.</summary>
    public ObservableCollection<FavoriteItem> Favorites { get; } = [];

    public bool HasFavorites => Favorites.Count > 0;

    private void RefreshFavorites()
    {
        var saved = S.Favorites;
        if (saved.Select(f => f.Target).SequenceEqual(Favorites.Select(f => f.Target)))
        {
            return;
        }

        Favorites.Clear();
        for (var i = 0; i < saved.Count; i++)
        {
            var target = saved[i].Target;
            Favorites.Add(new FavoriteItem(i + 1, saved[i].Name, target, _ => { })
            {
                Remove = new RelayCommand(() =>
                {
                    S.Favorites.RemoveAll(f => f.Target == target);
                    Save();
                }),
            });
        }

        OnPropertyChanged(nameof(HasFavorites));
    }

    // ---- Accessibility ----------------------------------------------------------------------

    public bool AlwaysShowFocus
    {
        get => S.Accessibility.AlwaysShowFocus;
        set { S.Accessibility.AlwaysShowFocus = value; Save(appearance: true); OnPropertyChanged(); }
    }

    /// <summary>Switches to the keyboard-only keymap preset.</summary>
    [RelayCommand]
    public void UseKeyboardOnlyKeymap() => KeymapPreset = Dude.Core.Commands.KeymapPresets.KeyboardOnly.Name;

    // ---- Keymap -----------------------------------------------------------------------------

    public IReadOnlyList<string> KeymapPresets { get; } = [.. Dude.Core.Commands.KeymapPresets.All.Select(p => p.Name)];

    public string KeymapPreset
    {
        get => S.Keymap;
        set { S.Keymap = value; Save(); RefreshShortcuts(); OnPropertyChanged(); }
    }

    public ObservableCollection<ShortcutRowViewModel> Shortcuts { get; } = [];

    [ObservableProperty]
    public partial ShortcutRowViewModel? SelectedShortcut { get; set; }

    /// <summary>Replaces the shortcuts of the selected command ("Ctrl+K, Alt+F2"; empty removes them).</summary>
    [RelayCommand]
    public void ApplyShortcut()
    {
        if (SelectedShortcut is not { } row)
        {
            return;
        }

        S.Shortcuts[row.CommandId] = [.. row.Gestures.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(Keymap.Normalize)];
        Save();
        RefreshShortcuts();
    }

    [RelayCommand]
    public void ResetShortcuts()
    {
        S.Shortcuts.Clear();
        Save();
        RefreshShortcuts();
    }

    // ---- Quick lists ------------------------------------------------------------------------

    public ObservableCollection<QuickListRowViewModel> QuickLists { get; } = [];

    [ObservableProperty]
    public partial QuickListRowViewModel? SelectedQuickList { get; set; }

    public void RefreshQuickLists()
    {
        QuickLists.Clear();
        foreach (var list in S.QuickLists)
        {
            QuickLists.Add(new QuickListRowViewModel(list.Name, string.Join(", ", list.CommandIds), list.Shortcut ?? string.Empty, QuickListConflict));
        }
    }

    [RelayCommand]
    public void AddQuickList()
    {
        var name = Loc.Instance.Format("Settings.QuickListName", S.QuickLists.Count + 1);
        QuickLists.Add(new QuickListRowViewModel(name, string.Empty, string.Empty, QuickListConflict));
        SelectedQuickList = QuickLists[^1];
        SaveQuickLists();
    }

    [RelayCommand]
    public void RemoveQuickList()
    {
        if (SelectedQuickList is { } row)
        {
            QuickLists.Remove(row);
            SaveQuickLists();
        }
    }

    /// <summary>
    /// What a quick list's shortcut collides with: commands bound to the same keys in the keymap, or another quick
    /// list (a default binding would otherwise shadow it silently).
    /// </summary>
    private string? QuickListConflict(QuickListRowViewModel row)
    {
        if (string.IsNullOrWhiteSpace(row.Shortcut))
        {
            return null;
        }

        var shortcut = Keymap.Normalize(row.Shortcut);
        var titles = _services.Keymap.CommandsFor(shortcut)
            .Where(id => !id.StartsWith(CommandIds.QuickListNamed(string.Empty), StringComparison.Ordinal)) // quick lists are listed below, by name
            .Select(id => _services.Commands.Find(id)?.Title ?? id)
            .Concat(QuickLists.Where(q => q != row && !string.IsNullOrWhiteSpace(q.Shortcut) && Keymap.Normalize(q.Shortcut) == shortcut).Select(q => q.Name))
            .ToList();
        return titles.Count == 0 ? null : Loc.Instance.Format("Settings.QuickListConflict", string.Join(", ", titles));
    }

    /// <summary>Stores the edited quick lists and registers a command (with its shortcut) for each.</summary>
    [RelayCommand]
    public void SaveQuickLists()
    {
        S.QuickLists = [.. QuickLists.Where(q => q.Name.Trim().Length > 0).Select(q => new QuickList
        {
            Name = q.Name.Trim(),
            CommandIds = [.. q.Commands.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)],
            Shortcut = string.IsNullOrWhiteSpace(q.Shortcut) ? null : Keymap.Normalize(q.Shortcut),
        })];
        Save();
        QuickListsChanged?.Invoke(this, EventArgs.Empty);
        RefreshShortcuts();
        foreach (var row in QuickLists)
        {
            row.Recheck();
        }
    }

    /// <summary>Raised after the quick lists change so their commands are registered again.</summary>
    public event EventHandler? QuickListsChanged;

    public void RefreshShortcuts()
    {
        var keymap = _services.Keymap;
        var conflicts = keymap.Conflicts();
        Shortcuts.Clear();
        foreach (var command in _services.Commands.All.OrderBy(c => c.Category, StringComparer.CurrentCulture).ThenBy(c => c.Title, StringComparer.CurrentCulture))
        {
            var gestures = keymap.GesturesFor(command.Id);
            Shortcuts.Add(new ShortcutRowViewModel(command, string.Join(", ", gestures), gestures.Any(g => conflicts.ContainsKey(Keymap.Normalize(g)))));
        }
    }

    // ---- Notifications ----------------------------------------------------------------------

    public int AutoCloseSeconds
    {
        get => S.Notifications.AutoCloseSeconds;
        set { S.Notifications.AutoCloseSeconds = Math.Clamp(value, 0, 120); Save(); OnPropertyChanged(); }
    }

    public bool ShowToasts
    {
        get => S.Notifications.ShowToasts;
        set { S.Notifications.ShowToasts = value; Save(); OnPropertyChanged(); }
    }

    public string MutedGroups
    {
        get => string.Join(", ", S.Notifications.MutedGroups);
        set { S.Notifications.MutedGroups = [.. value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)]; Save(); OnPropertyChanged(); }
    }

    // ---- Passwords --------------------------------------------------------------------------

    public IReadOnlyList<PasswordStorage> PasswordStorages { get; } = Enum.GetValues<PasswordStorage>();

    public PasswordStorage PasswordStorage
    {
        get => S.Security.PasswordStorage;
        set { S.Security.PasswordStorage = value; Save(); OnPropertyChanged(); }
    }

    /// <summary>Ask for the PIN before the first connection of a session.</summary>
    public bool RequirePin
    {
        get => S.Security.RequirePin;
        set { S.Security.RequirePin = value; Save(); OnPropertyChanged(); }
    }

    public int PinMinLength
    {
        get => S.Security.PinMinLength;
        set { S.Security.PinMinLength = Math.Clamp(value, 1, 64); Save(); OnPropertyChanged(); }
    }

    /// <summary>Asks for a new PIN and keeps its hash; a PIN shorter than allowed is refused.</summary>
    [RelayCommand]
    public async Task SetPinAsync()
    {
        if (await _main.Prompt.AskSecretAsync(Loc.Instance["Pin.New"], canSave: false).ConfigureAwait(true) is not { } answer)
        {
            return;
        }

        if (answer.Text.Length < S.Security.PinMinLength)
        {
            _services.Notifications.Post(Loc.Instance["Settings.SetPin"], Loc.Instance.Format("Pin.TooShort", S.Security.PinMinLength), NotificationSeverity.Warning, "settings");
            return;
        }

        S.Security.PinHash = Dude.Core.Secrets.PinLock.Hash(answer.Text);
        Save();
        _services.Notifications.Post(Loc.Instance["Settings.SetPin"], Loc.Instance["Pin.Set"], NotificationSeverity.Success, "settings");
    }

    /// <summary>Ask before a shell command that is not trusted yet runs.</summary>
    public bool ConfirmShellCommands
    {
        get => S.Security.ConfirmShellCommands;
        set { S.Security.ConfirmShellCommands = value; Save(); OnPropertyChanged(); }
    }

    /// <summary>The trusted shell commands, one per line, as the editable file holds them.</summary>
    [ObservableProperty] public partial string TrustedCommandList { get; set; } = string.Empty;

    /// <summary>Writes the edited list of trusted commands to its file.</summary>
    [RelayCommand]
    public void SaveTrustedCommands()
    {
        _services.TrustedCommands.Text = TrustedCommandList.ReplaceLineEndings(Environment.NewLine);
        _services.Notifications.Post(Loc.Instance["Settings.TrustedCommands"], Loc.Instance["Settings.TrustedCommandsSaved"], NotificationSeverity.Success, "settings");
    }

    /// <summary>The data sources file is saved encrypted with a password (asked when DUDE starts).</summary>
    public bool DataSourcesEncrypted => _services.DataSources.IsEncrypted;

    /// <summary>Asks for a password and saves the data sources encrypted with it; an empty answer saves them as plain JSON again.</summary>
    [RelayCommand]
    public async Task EncryptDataSourcesAsync()
    {
        if (await _main.Prompt.AskSecretAsync(Loc.Instance["Settings.EncryptDataSourcesAsk"], canSave: false).ConfigureAwait(true) is not { } answer)
        {
            return;
        }

        _services.DataSources.Protect(answer.Text);
        OnPropertyChanged(nameof(DataSourcesEncrypted));
        _services.Notifications.Post(Loc.Instance["Settings.EncryptDataSources"],
            Loc.Instance[answer.Text.Length == 0 ? "Settings.DataSourcesPlain" : "Settings.DataSourcesEncrypted"], NotificationSeverity.Success, "settings");
    }

    /// <summary>What the administrator's policy forbids, for the user to see (empty when nothing is).</summary>
    public string Restrictions => string.Join(", ", _services.Settings.Policy.Blocked.Order().Select(r => Loc.Instance["Policy.Restriction." + r]));

    public bool HasRestrictions => _services.Settings.Policy.Blocked.Count > 0;

    /// <summary>The saved passwords (data source passwords, SSH and TLS key passphrases, proxy passwords), each with "Forget".</summary>
    public ObservableCollection<SavedSecretRowViewModel> SavedSecrets { get; } = [];

    public bool HasSavedSecrets => SavedSecrets.Count > 0;

    /// <summary>Reads the secret store's entries again.</summary>
    public void RefreshSavedSecrets()
    {
        SavedSecrets.Clear();
        foreach (var key in _services.Secrets.Keys.Order(StringComparer.Ordinal))
        {
            var label = SecretLabel(key);
            SavedSecrets.Add(new SavedSecretRowViewModel(label, Loc.Instance.Format("Settings.ForgetSecret", label), () =>
            {
                _services.Secrets.Delete(key);
                RefreshSavedSecrets();
            }));
        }

        OnPropertyChanged(nameof(HasSavedSecrets));
    }

    /// <summary>What a secret is for, in words: "Shop: password", "Shop: SSH hop 1", "Proxy password"…</summary>
    private string SecretLabel(string key)
    {
        if (key == Dude.Core.Connections.GlobalProxy.SecretKey)
        {
            return Loc.Instance["Settings.ProxyPassword"];
        }

        if (key.Split(':') is ["datasource", var id, var kind, ..] parts && Guid.TryParseExact(id, "N", out var guid) && _services.DataSources.Find(guid) is { } source)
        {
            return kind switch
            {
                "password" => Loc.Instance.Format("Settings.SecretPassword", source.Name),
                "ssh" => Loc.Instance.Format("Settings.SecretSsh", source.Name, parts.Length > 3 ? int.Parse(parts[3], System.Globalization.CultureInfo.InvariantCulture) + 1 : 1),
                "proxy" => Loc.Instance.Format("Settings.SecretProxy", source.Name),
                _ => Loc.Instance.Format("Settings.SecretOther", source.Name, kind),
            };
        }

        return key;
    }

    // ---- Network ----------------------------------------------------------------------------

    public IReadOnlyList<ProxyMode> ProxyModes { get; } = Enum.GetValues<ProxyMode>();

    public ProxyMode ProxyMode
    {
        get => S.Proxy.Mode;
        set { S.Proxy.Mode = value; Save(); OnPropertyChanged(); OnPropertyChanged(nameof(IsManualProxy)); }
    }

    public bool IsManualProxy => S.Proxy.Mode == ProxyMode.Manual;

    public string? ProxyHost
    {
        get => S.Proxy.Host;
        set { S.Proxy.Host = value; Save(); OnPropertyChanged(); }
    }

    public int ProxyPort
    {
        get => S.Proxy.Port;
        set { S.Proxy.Port = Math.Clamp(value, 1, 65535); Save(); OnPropertyChanged(); }
    }

    public string ProxyUser
    {
        get => S.Proxy.User ?? string.Empty;
        set { S.Proxy.User = string.IsNullOrWhiteSpace(value) ? null : value.Trim(); Save(); OnPropertyChanged(); }
    }

    /// <summary>The manual proxy's password: kept in the secret store, never in settings.json. Empty removes it.</summary>
    public string ProxyPassword
    {
        get => _services.Secrets.Get(Dude.Core.Connections.GlobalProxy.SecretKey) ?? string.Empty;
        set
        {
            if (string.IsNullOrEmpty(value))
            {
                _services.Secrets.Delete(Dude.Core.Connections.GlobalProxy.SecretKey);
            }
            else
            {
                _services.Secrets.Set(Dude.Core.Connections.GlobalProxy.SecretKey, value);
            }

            OnPropertyChanged();
        }
    }

    public string ProxyBypass
    {
        get => string.Join(", ", S.Proxy.Bypass);
        set { S.Proxy.Bypass = [.. value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)]; Save(); OnPropertyChanged(); }
    }

    public string TrustedCertificates
    {
        get => string.Join(Environment.NewLine, S.Security.TrustedCertificateFiles);
        set { S.Security.TrustedCertificateFiles = [.. value.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)]; Save(); RefreshCertificates(); }
    }

    // ---- Startup ----------------------------------------------------------------------------

    public bool ShowWelcomeOnStartup
    {
        get => S.Startup.ShowWelcomeOnStartup;
        set { S.Startup.ShowWelcomeOnStartup = value; Save(); OnPropertyChanged(); }
    }

    public bool ShowExplorerOnStartup
    {
        get => S.Startup.ShowExplorerOnStartup;
        set { S.Startup.ShowExplorerOnStartup = value; Save(); OnPropertyChanged(); }
    }

    public IReadOnlyList<ConnectionsLayout> ConnectionsLayouts { get; } = Enum.GetValues<ConnectionsLayout>();

    /// <summary>Whether the welcome page shows the connections as tiles (classic) or in sections with the recent and pinned ones (modern).</summary>
    public ConnectionsLayout ConnectionsLayout
    {
        get => S.Startup.ConnectionsLayout;
        set { S.Startup.ConnectionsLayout = value; Save(); OnPropertyChanged(); }
    }

    public bool SelectLastConnection
    {
        get => S.Startup.SelectLastConnection;
        set { S.Startup.SelectLastConnection = value; Save(); OnPropertyChanged(); }
    }

    public bool RestoreLayout
    {
        get => S.Startup.RestoreLayout;
        set { S.Startup.RestoreLayout = value; Save(); OnPropertyChanged(); }
    }

    public bool AllowMultipleInstances
    {
        get => S.Startup.AllowMultipleInstances;
        set { S.Startup.AllowMultipleInstances = value; Save(); OnPropertyChanged(); }
    }

    public IReadOnlyList<StartupTabs> StartupTabChoices { get; } = Enum.GetValues<StartupTabs>();

    /// <summary>Whether the next start shows the last session or the saved set of tabs.</summary>
    public StartupTabs StartupTabs
    {
        get => S.Startup.Tabs;
        set { S.Startup.Tabs = value; Save(); OnPropertyChanged(); }
    }

    /// <summary>Remembers the open windows and tabs as the set every start shows.</summary>
    [RelayCommand]
    public void SaveStartupTabs()
    {
        _main.Windows?.SaveStartupSet();
        OnPropertyChanged(nameof(StartupTabs));
    }

    public bool ReopenLastWorkspace
    {
        get => S.Startup.ReopenLastWorkspace;
        set { S.Startup.ReopenLastWorkspace = value; Save(); OnPropertyChanged(); }
    }

    /// <summary>How many workspaces the welcome page lists as recent.</summary>
    public string RecentWorkspacesText => Loc.Instance.Format("Settings.RecentWorkspacesCount", S.RecentWorkspaces.Count);

    [RelayCommand]
    public void ClearRecentWorkspaces()
    {
        S.RecentWorkspaces.Clear();
        Save();
    }

    /// <summary>Workspaces the user trusted, each with a button that revokes the trust.</summary>
    public ObservableCollection<TrustedWorkspaceRowViewModel> TrustedWorkspaces { get; } = [];

    public bool HasTrustedWorkspaces => TrustedWorkspaces.Count > 0;

    private void RefreshWorkspaces()
    {
        var trusted = S.Security.TrustedWorkspaces;
        if (!trusted.SequenceEqual(TrustedWorkspaces.Select(t => t.Path)))
        {
            TrustedWorkspaces.Clear();
            foreach (var path in trusted)
            {
                TrustedWorkspaces.Add(new TrustedWorkspaceRowViewModel(path, Loc.Instance.Format("Settings.RevokeTrust", path), () => _services.Workspaces.Distrust(path)));
            }
        }

        OnPropertyChanged(nameof(HasTrustedWorkspaces));
        RefreshFavorites();
        OnPropertyChanged(nameof(RecentWorkspacesText));
        OnPropertyChanged(nameof(SuppressedConfirmationCount));
    }

    // ---- Presentation -----------------------------------------------------------------------

    public double PresenterScalePercent
    {
        get => S.Presentation.PresenterScale * 100;
        set { S.Presentation.PresenterScale = Math.Clamp(value / 100, 1, 3); Save(); OnPropertyChanged(); }
    }

    public bool ShowActionOverlay
    {
        get => S.Presentation.ShowActionOverlay;
        set { S.Presentation.ShowActionOverlay = value; Save(); OnPropertyChanged(); }
    }

    // ---- Advanced ---------------------------------------------------------------------------

    public bool PreviewFeatures
    {
        get => S.PreviewFeatures;
        set { S.PreviewFeatures = value; Save(); OnPropertyChanged(); }
    }

    public IReadOnlyList<LogLevel> LogLevels { get; } = [LogLevel.Trace, LogLevel.Debug, LogLevel.Information, LogLevel.Warning, LogLevel.Error, LogLevel.Critical];

    public LogLevel LogLevel
    {
        get => S.LogLevel;
        set { S.LogLevel = value; Save(); OnPropertyChanged(); }
    }

    /// <summary>Advanced options as "key = value" lines.</summary>
    public string AdvancedOptions
    {
        get => string.Join(Environment.NewLine, S.Advanced.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => $"{kv.Key} = {kv.Value}"));
        set
        {
            S.Advanced = value.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(line => line.Split('=', 2, StringSplitOptions.TrimEntries))
                .Where(parts => parts.Length == 2 && parts[0].Length > 0)
                .GroupBy(parts => parts[0], StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.Last()[1], StringComparer.Ordinal);
            Save();
            OnPropertyChanged();
        }
    }

    public decimal? HeapHardLimitMb
    {
        get => S.Runtime.HeapHardLimitMb;
        set { S.Runtime.HeapHardLimitMb = value is > 0 ? (int)value : null; Save(); OnPropertyChanged(); OnPropertyChanged(nameof(RuntimeSummary)); }
    }

    public bool ServerGc
    {
        get => S.Runtime.ServerGc;
        set { S.Runtime.ServerGc = value; Save(); OnPropertyChanged(); OnPropertyChanged(nameof(RuntimeSummary)); }
    }

    public bool ConcurrentGc
    {
        get => S.Runtime.ConcurrentGc;
        set { S.Runtime.ConcurrentGc = value; Save(); OnPropertyChanged(); OnPropertyChanged(nameof(RuntimeSummary)); }
    }

    public bool TieredPgo
    {
        get => S.Runtime.TieredPgo;
        set { S.Runtime.TieredPgo = value; Save(); OnPropertyChanged(); OnPropertyChanged(nameof(RuntimeSummary)); }
    }

    /// <summary>Extra DOTNET_* variables, one "NAME=value" per line (lines without a name and "=" are dropped).</summary>
    public string RuntimeExtra
    {
        get => string.Join(Environment.NewLine, S.Runtime.Extra.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => $"{kv.Key}={kv.Value}"));
        set
        {
            S.Runtime.Extra = value.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(line => line.Split('=', 2, StringSplitOptions.TrimEntries))
                .Where(parts => parts.Length == 2 && parts[0].Length > 0)
                .GroupBy(parts => parts[0], StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.Last()[1], StringComparer.Ordinal);
            Save();
            OnPropertyChanged();
            OnPropertyChanged(nameof(RuntimeSummary));
        }
    }

    /// <summary>The DOTNET_* variables DUDE will start with (applied at the next start).</summary>
    public string RuntimeSummary
    {
        get
        {
            var env = Dude.Core.Platform.RuntimeOptions.ToEnvironment(S.Runtime);
            return env.Count == 0 ? Loc.Instance["Settings.RuntimeDefaults"] : string.Join(Environment.NewLine, env.Select(e => $"{e.Key}={e.Value}"));
        }
    }

    public string RuntimeCurrent => Loc.Instance.Format("Settings.RuntimeCurrent",
        GcName(System.Runtime.GCSettings.IsServerGC),
        GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / (1024 * 1024));

    /// <summary>The garbage collector's name as the runtime summary shows it.</summary>
    public static string GcName(bool server) => server ? "Server" : "Workstation";

    public int SuppressedConfirmationCount => S.SuppressedConfirmations.Count;

    [RelayCommand]
    public void ResetConfirmations()
    {
        S.SuppressedConfirmations.Clear();
        Save();
        OnPropertyChanged(nameof(SuppressedConfirmationCount));
    }

    // ---- Diagnostics ------------------------------------------------------------------------

    public string ConfigFolder => _services.Paths.Config;

    public string DataFolder => _services.Paths.Data;

    public string CacheFolder => _services.Paths.Cache;

    public string LogsFolder => _services.Paths.Logs;

    public bool IsPortable => _services.Paths.Portable;

    [RelayCommand]
    public void CreateSupportBundle()
    {
        var file = Path.Combine(_services.Paths.Logs, $"dude-support-{DateTime.Now:yyyyMMdd-HHmmss}.zip");
        _services.Tasks.Run(Loc.Instance["Settings.SupportBundle"], (_, _) =>
        {
            DiagnosticsTools.CreateSupportBundle(_services.Paths, _services.Version, file);
            _services.Notifications.Post(Loc.Instance["Settings.SupportBundle"], Loc.Instance.Format("Diagnostics.BundleCreated", file), NotificationSeverity.Success, "diagnostics");
            return Task.CompletedTask;
        });
    }

    [RelayCommand]
    public void ClearCaches()
    {
        var freed = DiagnosticsTools.ClearCaches(_services.Paths);
        _services.Notifications.Post(Loc.Instance["Settings.ClearCaches"], Loc.Instance.Format("Diagnostics.CachesCleared", freed / 1024), NotificationSeverity.Success, "diagnostics");
    }

    /// <summary>Asks where to save the settings (native picker) and exports them there.</summary>
    [RelayCommand]
    public async Task ExportSettingsAsync()
    {
        if (_main.FileDialogs is { } dialogs && await dialogs.SaveFileAsync(Loc.Instance["Cmd.ExportSettings"], "dude-settings.json").ConfigureAwait(true) is { } file)
        {
            ExportSettings(file);
        }
    }

    /// <summary>Asks for a settings export (native picker) and imports it.</summary>
    [RelayCommand]
    public async Task ImportSettingsAsync()
    {
        if (_main.FileDialogs is { } dialogs && (await dialogs.OpenFilesAsync(Loc.Instance["Cmd.ImportSettings"], multiple: false).ConfigureAwait(true)) is [var file, ..])
        {
            try
            {
                ImportSettings(file);
                _services.Notifications.Post(Loc.Instance["Settings.ExportImport"], Loc.Instance.Format("Diagnostics.Imported", file), NotificationSeverity.Success, "settings");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
            {
                _services.Notifications.Post(Loc.Instance["Settings.ExportImport"], ex.Message, NotificationSeverity.Error, "settings");
            }
        }
    }

    [RelayCommand]
    public void CopySystemInfo() => _main.CopySystemInfo();

    // ---- Performance and drivers (Diagnostics) ---------------------------------------------------------

    /// <summary>Memory, CPU, threads, uptime, startup time and freezes, as of the last refresh.</summary>
    [ObservableProperty]
    public partial string PerformanceSummary { get; set; } = string.Empty;

    /// <summary>The installed database drivers with their open connections.</summary>
    public ObservableCollection<DriverRowViewModel> Drivers { get; } = [];

    /// <summary>Reads performance and driver state again.</summary>
    [RelayCommand]
    public void RefreshDiagnostics()
    {
        PerformanceSummary = _services.Performance.Summary();
        Drivers.Clear();
        var open = _services.Connections.Open;
        foreach (var driver in _services.Drivers.All.OrderBy(d => d.Info.Name, StringComparer.CurrentCulture))
        {
            var connections = open.Where(c => string.Equals(c.Source.DriverId, driver.Info.Id, StringComparison.OrdinalIgnoreCase)).ToList();
            var id = driver.Info.Id;
            Drivers.Add(new DriverRowViewModel(
                Loc.Instance.Format("Diagnostics.DriverRow", driver.Info.Name, id, connections.Count, connections.Select(c => c.Source.Name).Distinct().Count(),
                    connections.Count == 0 ? "-" : (DateTimeOffset.UtcNow - connections.Min(c => c.OpenedAt)).ToString(@"hh\:mm\:ss", System.Globalization.CultureInfo.InvariantCulture)),
                Loc.Instance.Format("Diagnostics.CloseConnections", driver.Info.Name),
                connections.Count > 0,
                async () =>
                {
                    foreach (var connection in _services.Connections.Open.Where(c => string.Equals(c.Source.DriverId, id, StringComparison.OrdinalIgnoreCase)).ToList())
                    {
                        await connection.DisposeAsync().ConfigureAwait(true);
                    }

                    RefreshDiagnostics();
                }));
        }
    }

    /// <summary>Writes the performance report (a memory and CPU snapshot) to the logs folder and opens it.</summary>
    [RelayCommand]
    public void SavePerformanceReport()
    {
        var file = Path.Combine(_services.Paths.Logs, $"dude-performance-{DateTime.Now:yyyyMMdd-HHmmss}.txt");
        File.WriteAllText(file, _services.Performance.Report(_services.Version));
        _services.Notifications.Post(Loc.Instance["Diagnostics.Performance"], Loc.Instance.Format("Diagnostics.ReportSaved", file), NotificationSeverity.Success, "diagnostics");
        _main.OpenFiles([file]);
        RefreshDiagnostics();
    }

    [RelayCommand]
    public void OpenLogFile() => _main.OpenLogFile();

    public void ExportSettings(string file)
    {
        _services.Settings.Export(file);
        _services.Notifications.Post(Loc.Instance["Settings.ExportImport"], Loc.Instance.Format("Diagnostics.Exported", file), NotificationSeverity.Success, "settings");
    }

    public void ImportSettings(string file)
    {
        _services.Settings.Import(file);
        Loc.Instance.SetLanguage(S.Language);
        Save(appearance: true);
        RefreshShortcuts();
        RefreshQuickLists();
        OnPropertyChanged(string.Empty);
    }

    /// <summary>Asks first, then resets every setting.</summary>
    [RelayCommand]
    public async Task ConfirmResetSettingsAsync()
    {
        if (await _main.Confirm.AskAsync(Loc.Instance["Settings.Reset"], Loc.Instance["Settings.ResetConfirm"]).ConfigureAwait(true))
        {
            ResetSettings();
        }
    }

    [RelayCommand]
    public void ResetSettings()
    {
        _services.Settings.Reset();
        Loc.Instance.SetLanguage(S.Language);
        Save(appearance: true);
        RefreshShortcuts();
        RefreshQuickLists();
        OnPropertyChanged(string.Empty);
    }
}

/// <summary>A saved password on the Passwords page, with its "Forget" button.</summary>
public sealed class SavedSecretRowViewModel(string label, string forgetName, Action forget)
{
    public string Label => label;

    public string ForgetName => forgetName;

    public System.Windows.Input.ICommand Forget { get; } = new RelayCommand(forget);
}

/// <summary>A database driver on the Diagnostics page: its state and a button that closes its connections.</summary>
public sealed class DriverRowViewModel(string text, string closeName, bool hasConnections, Func<Task> close)
{
    public string Text => text;

    /// <summary>The close button's accessible name ("Close connections: PostgreSQL").</summary>
    public string CloseName => closeName;

    public bool HasConnections => hasConnections;

    public System.Windows.Input.ICommand Close { get; } = new AsyncRelayCommand(close);
}

/// <summary>A trusted workspace in Settings → Startup, with its "Revoke" button.</summary>
public sealed class TrustedWorkspaceRowViewModel(string path, string revokeName, Action revoke)
{
    public string Path => path;

    /// <summary>The revoke button's accessible name, unique per workspace.</summary>
    public string RevokeName => revokeName;

    public System.Windows.Input.ICommand Revoke { get; } = new RelayCommand(revoke);
}

/// <summary>One colour of the theme editor: a resource key, its #RRGGBB value and a swatch.</summary>
public sealed partial class ThemeColorRowViewModel(string key, string hex, Action<ThemeColorRowViewModel> changed) : ObservableObject
{
    public string Key => key;

    /// <summary>The box's accessible name ("Colour: surface").</summary>
    public string AccessibleName => Loc.Instance.Format("Settings.ThemeColorFor", key);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Swatch), nameof(IsValid))]
    public partial string Hex { get; set; } = hex;

    public bool IsValid => Hex.Trim().Length == 0 || ColorTheme.IsColor(Hex.Trim());

    /// <summary>The colour for the swatch, or transparent when unset or invalid.</summary>
    public string Swatch => IsValid && Hex.Trim().Length > 0 ? Hex.Trim() : "Transparent";

    partial void OnHexChanged(string value) => changed(this);
}

/// <summary>A choice in the custom theme picker; <see cref="File"/> is null for "no custom theme".</summary>
public sealed record ThemeChoice(string? File, string Name);

/// <summary>An editable quick list: a name, command ids and an optional shortcut.</summary>
public sealed partial class QuickListRowViewModel(string name, string commands, string shortcut, Func<QuickListRowViewModel, string?>? conflictOf = null) : ObservableObject
{
    [ObservableProperty]
    public partial string Name { get; set; } = name;

    [ObservableProperty]
    public partial string Commands { get; set; } = commands;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Conflict), nameof(HasConflict))]
    public partial string Shortcut { get; set; } = shortcut;

    /// <summary>What else the shortcut runs (a command's binding or another quick list), as the keymap editor flags it; null when nothing.</summary>
    public string? Conflict => conflictOf?.Invoke(this);

    public bool HasConflict => Conflict is not null;

    /// <summary>Shows the conflict again (after another row changed).</summary>
    public void Recheck() => OnPropertyChanged(nameof(Conflict));
}

/// <summary>Shows a settings page when its id equals the converter parameter.</summary>
public static class PageConverter
{
    public static readonly Avalonia.Data.Converters.IValueConverter Is =
        new Avalonia.Data.Converters.FuncValueConverter<string?, string?, bool>((id, page) => id == page);
}

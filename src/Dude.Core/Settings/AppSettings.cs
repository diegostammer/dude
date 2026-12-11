using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;

namespace Dude.Core.Settings;

[JsonConverter(typeof(JsonStringEnumConverter<ThemeMode>))]
public enum ThemeMode
{
    System,
    Light,
    Dark,
    HighContrastLight,
    HighContrastDark,
}

[JsonConverter(typeof(JsonStringEnumConverter<PasswordStorage>))]
public enum PasswordStorage
{
    /// <summary>The vault key is kept in the OS keychain (Credential Manager / DPAPI, Keychain, Secret Service).</summary>
    OsKeychain,

    /// <summary>The vault key is derived from a master password asked once per session.</summary>
    MasterPassword,

    /// <summary>Passwords are never stored; DUDE asks every time.</summary>
    DoNotSave,
}

[JsonConverter(typeof(JsonStringEnumConverter<ProxyMode>))]
public enum ProxyMode
{
    None,
    System,
    Manual,
}

[JsonConverter(typeof(JsonStringEnumConverter<BackgroundFill>))]
public enum BackgroundFill
{
    Fill,
    Fit,
    Stretch,
    Center,
    Tile,
}

/// <summary>What a double click on a tab does.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<TabDoubleClick>))]
public enum TabDoubleClick
{
    Nothing,
    Pin,
    Duplicate,
    Detach,
}

/// <summary>Which window a new console, table or file tab opens in.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<TabTarget>))]
public enum TabTarget
{
    /// <summary>The window the user works in.</summary>
    CurrentWindow,

    /// <summary>Always the first (main) window.</summary>
    MainWindow,

    /// <summary>Each in a new window.</summary>
    NewWindow,

    /// <summary>One window per data source: tabs of a data source go to the window that already shows it.</summary>
    DataSourceWindow,
}

/// <summary>How the welcome page lists the connections.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ConnectionsLayout>))]
public enum ConnectionsLayout
{
    /// <summary>Tiles of every data source, by folder.</summary>
    Classic,

    /// <summary>Folding sections: pinned and recent connections, every data source, servers found on the network.</summary>
    Modern,
}

/// <summary>The order of the recent connections.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<RecentSort>))]
public enum RecentSort
{
    /// <summary>The latest first.</summary>
    Date,

    /// <summary>By name.</summary>
    Name,
}

/// <summary>What the next start shows.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<StartupTabs>))]
public enum StartupTabs
{
    /// <summary>The windows and tabs open when DUDE was last closed.</summary>
    LastSession,

    /// <summary>A set of tabs the user saved for every start.</summary>
    SavedSet,
}

[JsonConverter(typeof(JsonStringEnumConverter<TabPlacement>))]
public enum TabPlacement
{
    Top,
    Left,
    Right,
}

/// <summary>The colours SQL is shown in: keywords, strings, numbers, comments and names/variables.</summary>
public enum SyntaxScheme
{
    /// <summary>DUDE's own colours.</summary>
    Default,

    /// <summary>Stronger, more saturated colours.</summary>
    Vivid,

    /// <summary>Softer, pastel colours.</summary>
    Soft,

    /// <summary>Shades of grey only.</summary>
    Monochrome,
}

public sealed class AppearanceSettings
{
    public ThemeMode Theme { get; set; } = ThemeMode.System;

    /// <summary>Accent colour as #RRGGBB.</summary>
    public string AccentColor { get; set; } = "#E8743B";

    /// <summary>Path to a custom JSON colour theme, or null.</summary>
    public string? CustomThemeFile { get; set; }

    public string UiFontFamily { get; set; } = "Inter";

    public double UiFontSize { get; set; } = 13;

    public string EditorFontFamily { get; set; } = "Cascadia Mono, JetBrains Mono, Consolas, Menlo, monospace";

    public double EditorFontSize { get; set; } = 13;

    public string GridFontFamily { get; set; } = "Inter";

    public double GridFontSize { get; set; } = 12;

    /// <summary>Font of the terminal (the shell tool window).</summary>
    public string ShellFontFamily { get; set; } = "Cascadia Mono, JetBrains Mono, Consolas, Menlo, monospace";

    public double ShellFontSize { get; set; } = 13;

    /// <summary>The colours of SQL in editors (a custom theme can still set each one).</summary>
    public SyntaxScheme SyntaxScheme { get; set; } = SyntaxScheme.Default;

    /// <summary>Colours of the SQL elements chosen by the user (keyword, string, number, comment, special); "" keeps the scheme's.</summary>
    public List<string> SyntaxColorOverrides { get; set; } = [];

    /// <summary>Fonts tried, in order, for characters the main fonts lack (CJK, Arabic, emoji...).</summary>
    public string FallbackFontFamilies { get; set; } = "Noto Sans CJK SC, Microsoft YaHei, PingFang SC, Noto Sans, Segoe UI Emoji, Noto Color Emoji";

    /// <summary>Whole-application zoom factor (0.5 – 3.0).</summary>
    public double Zoom { get; set; } = 1.0;

    public string? BackgroundImageFile { get; set; }

    public double BackgroundImageOpacity { get; set; } = 0.15;

    public BackgroundFill BackgroundImageFill { get; set; } = BackgroundFill.Fill;

    /// <summary>Classic layout shows the menu bar and the full toolbar; the default layout is compact.</summary>
    public bool ClassicLayout { get; set; }
}

public sealed class TabSettings
{
    /// <summary>Where the document tab strip sits.</summary>
    public TabPlacement Placement { get; set; } = TabPlacement.Top;

    /// <summary>Opening an object that already has a tab adds a second tab instead of focusing the first.</summary>
    public bool AllowMultipleTabsPerObject { get; set; }

    /// <summary>How many closed tabs "Reopen closed tab" remembers.</summary>
    public int ClosedTabHistory { get; set; } = 20;

    /// <summary>
    /// A single click on a table or view in the explorer opens it in a preview tab, which the next single click
    /// reuses; opening it for good (a double click) or changing what it shows keeps the tab.
    /// </summary>
    public bool PreviewTabs { get; set; }

    /// <summary>Most tabs open at once (0 for no limit): opening one more closes the least recently used tab that is neither pinned nor holding unsaved work.</summary>
    public int MaxOpenTabs { get; set; }

    /// <summary>Show data source names in full in tab titles (otherwise long names are shortened).</summary>
    public bool FullDataSourceNames { get; set; }

    /// <summary>Label of console and table tabs: {title}, {connection} and {database} are replaced.</summary>
    public string LabelPattern { get; set; } = "{title}";

    /// <summary>A middle click on a tab closes it.</summary>
    public bool MiddleClickCloses { get; set; } = true;

    public TabDoubleClick DoubleClick { get; set; } = TabDoubleClick.Nothing;

    public TabTarget OpenIn { get; set; } = TabTarget.CurrentWindow;
}

public sealed class AccessibilitySettings
{
    /// <summary>Draws a strong focus rectangle on the focused control, also after mouse clicks.</summary>
    public bool AlwaysShowFocus { get; set; }
}

public sealed class TextSettings
{
    /// <summary>Encoding for files DUDE writes (scripts, exports); "utf-8" by default.</summary>
    public string DefaultEncoding { get; set; } = "utf-8";

    /// <summary>Write a byte-order mark for UTF encodings.</summary>
    public bool WriteBom { get; set; }

    /// <summary>Encoding assumed for files without a byte-order mark that are not valid UTF-8.</summary>
    public string FallbackEncoding { get; set; } = "windows-1252";

    /// <summary>Seconds between copies of unsaved texts kept for recovery after a crash; 0 turns recovery off.</summary>
    public int RecoverySeconds { get; set; } = 30;

    /// <summary>Save changed files this many seconds after the last edit; 0 turns autosave off.</summary>
    public int AutoSaveSeconds { get; set; }

    /// <summary>Files bigger than this (MB) open only their beginning, read-only; running them still uses the whole file.</summary>
    public int LargeFileMegabytes { get; set; } = 20;

    /// <summary>Follow .editorconfig files (indent, line ends, trailing spaces, final new line) when saving.</summary>
    public bool UseEditorConfig { get; set; } = true;

    /// <summary>Format SQL files when saving them.</summary>
    public bool FormatSqlOnSave { get; set; }

    /// <summary>The SQL dialect of files not attached to a data source ("postgresql", "mysql" or "sql").</summary>
    public string OfflineDialect { get; set; } = "postgresql";

    /// <summary>Extensions (lower case, no dot) the user opens in a chosen editor; see <see cref="FileAssociations"/>.</summary>
    public Dictionary<string, FileEditorKind> FileAssociations { get; set; } = [];
}

/// <summary>A shell the terminal can start.</summary>
public sealed class TerminalProfile
{
    public string Name { get; set; } = string.Empty;

    public string Command { get; set; } = string.Empty;

    /// <summary>Arguments, separated by spaces.</summary>
    public string Arguments { get; set; } = string.Empty;
}

/// <summary>The terminal tool window: which shell it starts and the user's own shells.</summary>
public sealed class TerminalSettings
{
    /// <summary>Name of the profile the terminal starts with (empty: the system's shell).</summary>
    public string DefaultProfile { get; set; } = string.Empty;

    public List<TerminalProfile> Profiles { get; set; } = [];
}

/// <summary>The database engines' own programs DUDE starts (MySQL's clients and dump tools) and where dumps go.</summary>
public sealed class DatabaseToolSettings
{
    /// <summary>The folder of mysqldump, mysql and mysqlsh (mariadb-dump, mariadb); empty: the PATH.</summary>
    public string MySqlFolder { get; set; } = string.Empty;

    /// <summary>The mysql client (a name or a full path); empty: "mysql" in <see cref="MySqlFolder"/>.</summary>
    public string MySqlClient { get; set; } = string.Empty;

    /// <summary>MySQL Shell (a name or a full path); empty: "mysqlsh" in <see cref="MySqlFolder"/>.</summary>
    public string MySqlShell { get; set; } = string.Empty;

    /// <summary>Where new backups are written; empty: the home folder.</summary>
    public string BackupFolder { get; set; } = string.Empty;

    /// <summary>A program in the MySQL folder (or on the PATH when no folder is set).</summary>
    public string MySqlProgram(string name) => MySqlFolder.Trim() is { Length: > 0 } folder ? System.IO.Path.Combine(folder, name) : name;
}

/// <summary>The PowerShell editor: where PowerShell 7 and PowerShell Editor Services are.</summary>
public sealed class PowerShellSettings
{
    /// <summary>The pwsh executable; empty: the one on the PATH.</summary>
    public string Executable { get; set; } = string.Empty;

    /// <summary>The unzipped PowerShell Editor Services release (it holds PowerShellEditorServices/Start-EditorServices.ps1).</summary>
    public string EditorServices { get; set; } = string.Empty;
}

/// <summary>Data modelling and the table designer.</summary>
public sealed class ModelingSettings
{
    /// <summary>How many model changes undo keeps.</summary>
    public int UndoSteps { get; set; } = 100;

    /// <summary>Seconds between automatic saves of a changed model; 0 turns auto-save off.</summary>
    public int AutoSaveSeconds { get; set; } = 60;

    /// <summary>The ALGORITHM clause the table designer's ALTER TABLE uses by default (DEFAULT leaves it out).</summary>
    public string AlterAlgorithm { get; set; } = "DEFAULT";

    /// <summary>The LOCK clause the table designer's ALTER TABLE uses by default (DEFAULT leaves it out).</summary>
    public string AlterLock { get; set; } = "DEFAULT";

    /// <summary>
    /// The table designer may make a change the engine cannot make in place by rebuilding the table (its rows copied aside
    /// and back); off, such changes are refused.
    /// </summary>
    public bool AllowRebuild { get; set; } = true;

    /// <summary>Table templates: new tables can start from one (one column per line: name TYPE [PK NN UQ AI UN ZF B DEFAULT x]).</summary>
    public List<TableTemplate> TableTemplates { get; set; } = [new() { Name = "audit", Columns = "id BIGINT PK AI UN\ncreated_at TIMESTAMP NN DEFAULT CURRENT_TIMESTAMP\nupdated_at TIMESTAMP" }];
}

/// <summary>A model file opened lately: when, and the data source it was last engineered or synchronised with.</summary>
public sealed class RecentModel
{
    /// <summary>How many models the list keeps.</summary>
    public const int Limit = 15;

    public string Path { get; set; } = string.Empty;

    public DateTimeOffset Opened { get; set; }

    /// <summary>The name of the data source, or null when none was used yet.</summary>
    public string? DataSource { get; set; }

    /// <summary>
    /// Puts <paramref name="path"/> first in <paramref name="list"/> (opened at <paramref name="now"/>), keeping the data
    /// source it had unless <paramref name="dataSource"/> names another, and drops the oldest beyond <see cref="Limit"/>.
    /// </summary>
    public static RecentModel Remember(List<RecentModel> list, string path, DateTimeOffset now, string? dataSource = null)
    {
        ArgumentNullException.ThrowIfNull(list);
        var full = System.IO.Path.GetFullPath(path);
        var entry = list.Find(m => string.Equals(m.Path, full, StringComparison.Ordinal)) ?? new RecentModel { Path = full };
        list.Remove(entry);
        entry.Opened = now;
        entry.DataSource = dataSource ?? entry.DataSource;
        list.Insert(0, entry);
        if (list.Count > Limit)
        {
            list.RemoveRange(Limit, list.Count - Limit);
        }

        return entry;
    }
}

/// <summary>A reusable set of columns for new tables.</summary>
public sealed class TableTemplate
{
    public string Name { get; set; } = string.Empty;

    public string Columns { get; set; } = string.Empty;
}

/// <summary>.NET runtime options applied at launch (DUDE's counterpart of JVM options).</summary>
public sealed class RuntimeSettings
{
    /// <summary>Hard limit of the managed heap in MiB, or null for no limit.</summary>
    public int? HeapHardLimitMb { get; set; }

    /// <summary>Server garbage collection (more throughput, more memory).</summary>
    public bool ServerGc { get; set; }

    /// <summary>Background (concurrent) garbage collection.</summary>
    public bool ConcurrentGc { get; set; } = true;

    /// <summary>Profile-guided JIT optimisation.</summary>
    public bool TieredPgo { get; set; } = true;

    /// <summary>Extra DOTNET_* variables (name → value) for advanced tuning.</summary>
    public Dictionary<string, string> Extra { get; set; } = [];
}

public sealed class StartupSettings
{
    public bool ShowWelcomeOnStartup { get; set; } = true;

    /// <summary>Whether the explorer is shown when DUDE starts.</summary>
    public bool ShowExplorerOnStartup { get; set; } = true;

    /// <summary>How the welcome page lists the connections.</summary>
    public ConnectionsLayout ConnectionsLayout { get; set; }

    /// <summary>The welcome page opens with the connection used last selected (Enter connects).</summary>
    public bool SelectLastConnection { get; set; }

    public RecentSort RecentSort { get; set; }

    public bool RestoreLayout { get; set; } = true;

    public bool AllowMultipleInstances { get; set; }

    public bool ReopenLastWorkspace { get; set; } = true;

    public StartupTabs Tabs { get; set; } = StartupTabs.LastSession;
}

public sealed class NotificationSettings
{
    /// <summary>Seconds before an informational toast closes; 0 keeps it until dismissed.</summary>
    public int AutoCloseSeconds { get; set; } = 6;

    public bool ShowToasts { get; set; } = true;

    /// <summary>Groups whose notifications are only logged, never shown as toasts.</summary>
    public List<string> MutedGroups { get; set; } = [];
}

public sealed class ProxySettings
{
    public ProxyMode Mode { get; set; } = ProxyMode.System;

    public string? Host { get; set; }

    public int Port { get; set; } = 8080;

    public string? User { get; set; }

    /// <summary>Hosts that bypass the proxy (wildcards allowed).</summary>
    public List<string> Bypass { get; set; } = ["localhost", "127.0.0.1", "::1"];
}

/// <summary>Where data source templates and shared (team) data source folders live.</summary>
public sealed class ConnectivitySettings
{
    /// <summary>Folder of the data source templates (a folder a cloud drive syncs carries them to other machines); null uses DUDE's settings folder.</summary>
    public string? TemplatesFolder { get; set; }

    /// <summary>Shared folders (network drive, Git repository) whose data sources DUDE lists too.</summary>
    public List<string> SharedFolders { get; set; } = [];

    /// <summary>Names that stand for servers (SQL Server's client aliases, for any engine): a data source's host can be one.</summary>
    public List<Dude.Core.Connections.ServerAlias> ServerAliases { get; set; } = [];

    /// <summary>Cloud accounts the cloud explorer lists databases of.</summary>
    public List<Connections.Cloud.CloudAccount> CloudAccounts { get; set; } = [];

    /// <summary>Linked Microsoft and GitHub accounts, and the registered Azure clouds.</summary>
    public CloudServices.AccountSettings Accounts { get; set; } = new();

    /// <summary>Ask before connecting to what a command line or a dude:// link names (it may come from a web page or a script).</summary>
    public bool ConfirmCommandLineConnections { get; set; }
}

public sealed class SecuritySettings
{
    public PasswordStorage PasswordStorage { get; set; } = PasswordStorage.OsKeychain;

    /// <summary>Workspaces the user trusted (full paths).</summary>
    public List<string> TrustedWorkspaces { get; set; } = [];

    /// <summary>Extra trusted certificate authority files (PEM).</summary>
    public List<string> TrustedCertificateFiles { get; set; } = [];

    /// <summary>Also trust the operating system's certificate store (otherwise only the certificates DUDE trusts).</summary>
    public bool UseSystemCertificates { get; set; } = true;

    /// <summary>Ask for the PIN before the first connection of a session (an administrator can require it).</summary>
    public bool RequirePin { get; set; }

    /// <summary>The PIN's salted hash (<see cref="Secrets.PinLock"/>); null when no PIN is set.</summary>
    public string? PinHash { get; set; }

    /// <summary>The shortest PIN accepted (an administrator can raise it).</summary>
    public int PinMinLength { get; set; } = 4;

    /// <summary>Ask before running a shell command (password command, hook, tunnel) that is not in the trusted list yet.</summary>
    public bool ConfirmShellCommands { get; set; } = true;
}

public sealed class PresentationSettings
{
    /// <summary>Font scale used by presenter mode.</summary>
    public double PresenterScale { get; set; } = 1.5;

    /// <summary>Show the name and shortcut of every invoked action in an overlay.</summary>
    public bool ShowActionOverlay { get; set; }
}

/// <summary>A favourite: its label and what it opens (a dude:// link, a file path or "tool:&lt;id&gt;").</summary>
public sealed class Favorite
{
    public string Name { get; set; } = string.Empty;

    public string Target { get; set; } = string.Empty;
}

public sealed class QuickList
{
    public string Name { get; set; } = string.Empty;

    public List<string> CommandIds { get; set; } = [];

    /// <summary>Optional shortcut that opens this list.</summary>
    public string? Shortcut { get; set; }
}

/// <summary>Every user preference. Serialised to <c>settings.json</c>; never contains secrets.</summary>
public sealed class AppSettings
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    /// <summary>"system" or a culture name such as "en" or "pt-BR".</summary>
    public string Language { get; set; } = "system";

    public AppearanceSettings Appearance { get; set; } = new();

    public StartupSettings Startup { get; set; } = new();

    public NotificationSettings Notifications { get; set; } = new();

    public ProxySettings Proxy { get; set; } = new();

    public SecuritySettings Security { get; set; } = new();

    public ConnectivitySettings Connectivity { get; set; } = new();

    public PresentationSettings Presentation { get; set; } = new();

    public TabSettings Tabs { get; set; } = new();

    public AccessibilitySettings Accessibility { get; set; } = new();

    public TextSettings Text { get; set; } = new();

    public TerminalSettings Terminal { get; set; } = new();

    public PowerShellSettings PowerShell { get; set; } = new();

    public DatabaseToolSettings DatabaseTools { get; set; } = new();

    /// <summary>Data modelling and the table designer.</summary>
    public ModelingSettings Modeling { get; set; } = new();

    public RuntimeSettings Runtime { get; set; } = new();

    public EditorSettings Editor { get; set; } = new();

    public ExecutionSettings Execution { get; set; } = new();

    /// <summary>Execution permission modes per connection type, and confirmation for code objects.</summary>
    public Execution.PermissionSettings Permissions { get; set; } = new();

    public DataEditorSettings DataEditor { get; set; } = new();

    public CodeStyleSettings CodeStyle { get; set; } = new();

    public ColorAreaSettings ColorAreas { get; set; } = new();

    /// <summary>The user's live templates (they replace built-in ones of the same name).</summary>
    public List<Dude.Sql.Editing.SqlTemplate> Templates { get; set; } = [];

    /// <summary>The user's own script templates of the template explorer (in folders of their own or the built-in ones).</summary>
    public List<Dude.Sql.Editing.ScriptTemplate> ScriptTemplates { get; set; } = [];

    /// <summary>Template explorer folders the user made (they show even while empty).</summary>
    public List<string> ScriptTemplateFolders { get; set; } = [];

    /// <summary>Saved run configurations (Settings, Run configurations).</summary>
    public List<Dude.Core.Execution.RunConfiguration> RunConfigurations { get; set; } = [];

    public ExplorerSettings Explorer { get; set; } = new();

    public FilesSettings Files { get; set; } = new();

    /// <summary>Name of the active keymap preset.</summary>
    public string Keymap { get; set; } = "Default";

    /// <summary>User shortcut overrides: command id → gestures (empty list removes all shortcuts).</summary>
    public Dictionary<string, List<string>> Shortcuts { get; set; } = [];

    /// <summary>Confirmation dialogs the user switched off, by id.</summary>
    public HashSet<string> SuppressedConfirmations { get; set; } = [];

    public List<QuickList> QuickLists { get; set; } = [];

    public List<string> RecentWorkspaces { get; set; } = [];

    /// <summary>The data sources connected to lately, the latest first (at most <see cref="Dude.Core.Connections.RecentConnections.Limit"/>).</summary>
    public List<Dude.Core.Connections.RecentConnection> RecentConnections { get; set; } = [];

    /// <summary>Script files opened or saved lately, the last one first.</summary>
    public List<string> RecentScripts { get; set; } = [];

    /// <summary>Model files opened lately, newest first, with when and the data source last used with each.</summary>
    public List<RecentModel> RecentModels { get; set; } = [];

    /// <summary>Favourite objects, files and tool windows (links), opened from the Favorites menu or with Ctrl+1…9.</summary>
    public List<Favorite> Favorites { get; set; } = [];

    [JsonConverter(typeof(JsonStringEnumConverter<LogLevel>))]
    public LogLevel LogLevel { get; set; } = LogLevel.Information;

    /// <summary>Turns on features that are still in preview.</summary>
    public bool PreviewFeatures { get; set; }

    /// <summary>Free-form advanced options (key → value), shown on the Advanced settings page.</summary>
    public Dictionary<string, string> Advanced { get; set; } = [];
}

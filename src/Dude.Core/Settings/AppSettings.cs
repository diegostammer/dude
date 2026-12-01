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

    /// <summary>Whole-application zoom factor (0.5 – 3.0).</summary>
    public double Zoom { get; set; } = 1.0;

    public string? BackgroundImageFile { get; set; }

    public double BackgroundImageOpacity { get; set; } = 0.15;

    /// <summary>Classic layout shows the menu bar and the full toolbar; the default layout is compact.</summary>
    public bool ClassicLayout { get; set; }
}

public sealed class StartupSettings
{
    public bool ShowWelcomeOnStartup { get; set; } = true;

    public bool RestoreLayout { get; set; } = true;

    public bool AllowMultipleInstances { get; set; }

    public bool ReopenLastWorkspace { get; set; } = true;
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

public sealed class SecuritySettings
{
    public PasswordStorage PasswordStorage { get; set; } = PasswordStorage.OsKeychain;

    /// <summary>Workspaces the user trusted (full paths).</summary>
    public List<string> TrustedWorkspaces { get; set; } = [];

    /// <summary>Extra trusted certificate authority files (PEM).</summary>
    public List<string> TrustedCertificateFiles { get; set; } = [];
}

public sealed class PresentationSettings
{
    /// <summary>Font scale used by presenter mode.</summary>
    public double PresenterScale { get; set; } = 1.5;

    /// <summary>Show the name and shortcut of every invoked action in an overlay.</summary>
    public bool ShowActionOverlay { get; set; }
}

public sealed class QuickList
{
    public string Name { get; set; } = string.Empty;

    public List<string> CommandIds { get; set; } = [];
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

    public PresentationSettings Presentation { get; set; } = new();

    /// <summary>Name of the active keymap preset.</summary>
    public string Keymap { get; set; } = "Default";

    /// <summary>User shortcut overrides: command id → gestures (empty list removes all shortcuts).</summary>
    public Dictionary<string, List<string>> Shortcuts { get; set; } = [];

    /// <summary>Confirmation dialogs the user switched off, by id.</summary>
    public HashSet<string> SuppressedConfirmations { get; set; } = [];

    public List<QuickList> QuickLists { get; set; } = [];

    public List<string> RecentWorkspaces { get; set; } = [];

    [JsonConverter(typeof(JsonStringEnumConverter<LogLevel>))]
    public LogLevel LogLevel { get; set; } = LogLevel.Information;

    /// <summary>Turns on features that are still in preview.</summary>
    public bool PreviewFeatures { get; set; }

    /// <summary>Free-form advanced options (key → value), shown on the Advanced settings page.</summary>
    public Dictionary<string, string> Advanced { get; set; } = [];
}

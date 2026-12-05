namespace Dude.Core.Platform;

/// <summary>Where DUDE keeps settings, data, caches, logs and plugins.</summary>
/// <param name="Config">Settings, keymaps, the secret vault.</param>
/// <param name="Data">Workspaces index, history databases, plugins.</param>
/// <param name="Cache">Disposable caches (introspection, thumbnails). Safe to delete.</param>
/// <param name="Logs">Log files.</param>
/// <param name="Portable">True when everything lives next to the executable.</param>
/// <param name="SystemConfig">Machine-wide folder for the administrator's <c>defaults.json</c> and <c>policy.json</c>.</param>
public sealed record AppPaths(string Config, string Data, string Cache, string Logs, bool Portable, string SystemConfig = "")
{
    public const string PortableMarkerFile = "dude.portable";
    public const string HomeVariable = "DUDE_HOME";

    /// <summary>The release channel of a normal build; other channels (such as "preview") live side by side with it.</summary>
    public const string StableChannel = "stable";

    public string Plugins => Path.Combine(Data, "plugins");

    public string SettingsFile => Path.Combine(Config, "settings.json");

    public string VaultFile => Path.Combine(Config, "secrets.vault");

    /// <summary>Open windows, tabs and tool windows of the last session.</summary>
    public string SessionFile => Path.Combine(Config, "session.json");

    /// <summary>User colour themes (one JSON file each).</summary>
    public string Themes => Path.Combine(Config, "themes");

    /// <summary>The administrator's defaults, or null when no machine-wide folder is known.</summary>
    public string? AdminDefaultsFile => SystemConfig.Length == 0 ? null : Path.Combine(SystemConfig, "defaults.json");

    /// <summary>The administrator's enforced settings, or null when no machine-wide folder is known.</summary>
    public string? AdminPolicyFile => SystemConfig.Length == 0 ? null : Path.Combine(SystemConfig, "policy.json");

    /// <summary>The administrator's data sources (<c>*.json</c> files), or null when no machine-wide folder is known.</summary>
    public string? ProvisionedDataSources => SystemConfig.Length == 0 ? null : Path.Combine(SystemConfig, "data-sources");

    /// <summary>
    /// Folder name for a channel: "DUDE" (Windows/macOS) or "dude" (Linux) for stable builds, and
    /// "DUDE Preview" / "dude-preview" for a "preview" channel, so different channels never share settings.
    /// </summary>
    public static string ProductFolder(OsFamily os, string channel)
    {
        var stable = string.IsNullOrWhiteSpace(channel) || string.Equals(channel, StableChannel, StringComparison.OrdinalIgnoreCase);
        if (os == OsFamily.Linux)
        {
            return stable ? "dude" : "dude-" + channel.ToLowerInvariant();
        }

        return stable ? "DUDE" : "DUDE " + char.ToUpperInvariant(channel[0]) + channel[1..].ToLowerInvariant();
    }

    /// <summary>
    /// Resolves the directories. Precedence: explicit <paramref name="configDirOverride"/> (command line),
    /// then the <c>DUDE_HOME</c> variable, then portable mode (flag or marker file next to the executable),
    /// then the operating system's conventional locations.
    /// </summary>
    public static AppPaths Resolve(IPlatform platform, string? configDirOverride = null, bool portableFlag = false, string channel = StableChannel)
    {
        ArgumentNullException.ThrowIfNull(platform);
        var product = ProductFolder(platform.Os, channel);
        var system = SystemFolder(platform, product);
        var root = configDirOverride ?? platform.GetEnvironmentVariable(HomeVariable);
        if (!string.IsNullOrWhiteSpace(root))
        {
            return FromRoot(Path.GetFullPath(root), portable: false, system);
        }

        if (portableFlag || platform.FileExists(Path.Combine(platform.AppDirectory, PortableMarkerFile)))
        {
            return FromRoot(Path.Combine(platform.AppDirectory, "dude-data"), portable: true, system);
        }

        var home = platform.HomeDirectory;
        return platform.Os switch
        {
            OsFamily.Windows => Windows(platform, home, product, system),
            OsFamily.MacOS => new AppPaths(
                Config: Path.Combine(home, "Library", "Application Support", product),
                Data: Path.Combine(home, "Library", "Application Support", product),
                Cache: Path.Combine(home, "Library", "Caches", product),
                Logs: Path.Combine(home, "Library", "Logs", product),
                Portable: false,
                SystemConfig: system),
            _ => Linux(platform, home, product, system),
        };
    }

    private static string SystemFolder(IPlatform platform, string product) => platform.Os switch
    {
        OsFamily.Windows => Path.Combine(platform.GetEnvironmentVariable("ProgramData") ?? @"C:\ProgramData", product),
        OsFamily.MacOS => Path.Combine("/Library", "Application Support", product),
        _ => Path.Combine("/etc", product),
    };

    /// <summary>Creates every directory that does not exist yet.</summary>
    public void EnsureCreated()
    {
        foreach (var dir in new[] { Config, Data, Cache, Logs, Plugins, Themes })
        {
            Directory.CreateDirectory(dir);
        }
    }

    private static AppPaths FromRoot(string root, bool portable, string system) => new(
        Config: Path.Combine(root, "config"),
        Data: Path.Combine(root, "data"),
        Cache: Path.Combine(root, "cache"),
        Logs: Path.Combine(root, "logs"),
        Portable: portable,
        SystemConfig: system);

    private static AppPaths Windows(IPlatform platform, string home, string product, string system)
    {
        var roaming = platform.GetEnvironmentVariable("APPDATA") ?? Path.Combine(home, "AppData", "Roaming");
        var local = platform.GetEnvironmentVariable("LOCALAPPDATA") ?? Path.Combine(home, "AppData", "Local");
        return new AppPaths(
            Config: Path.Combine(roaming, product),
            Data: Path.Combine(roaming, product),
            Cache: Path.Combine(local, product, "Cache"),
            Logs: Path.Combine(local, product, "Logs"),
            Portable: false,
            SystemConfig: system);
    }

    private static AppPaths Linux(IPlatform platform, string home, string product, string system)
    {
        string Xdg(string variable, params string[] fallback) =>
            platform.GetEnvironmentVariable(variable) is { Length: > 0 } value
                ? value
                : Path.Combine([home, .. fallback]);

        return new AppPaths(
            Config: Path.Combine(Xdg("XDG_CONFIG_HOME", ".config"), product),
            Data: Path.Combine(Xdg("XDG_DATA_HOME", ".local", "share"), product),
            Cache: Path.Combine(Xdg("XDG_CACHE_HOME", ".cache"), product),
            Logs: Path.Combine(Xdg("XDG_STATE_HOME", ".local", "state"), product, "logs"),
            Portable: false,
            SystemConfig: system);
    }
}

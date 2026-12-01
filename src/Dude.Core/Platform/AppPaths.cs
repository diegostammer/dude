namespace Dude.Core.Platform;

/// <summary>Where DUDE keeps settings, data, caches, logs and plugins.</summary>
/// <param name="Config">Settings, keymaps, the secret vault.</param>
/// <param name="Data">Workspaces index, history databases, plugins.</param>
/// <param name="Cache">Disposable caches (introspection, thumbnails). Safe to delete.</param>
/// <param name="Logs">Log files.</param>
/// <param name="Portable">True when everything lives next to the executable.</param>
public sealed record AppPaths(string Config, string Data, string Cache, string Logs, bool Portable)
{
    public const string PortableMarkerFile = "dude.portable";
    public const string HomeVariable = "DUDE_HOME";

    public string Plugins => Path.Combine(Data, "plugins");

    public string SettingsFile => Path.Combine(Config, "settings.json");

    public string VaultFile => Path.Combine(Config, "secrets.vault");

    /// <summary>
    /// Resolves the directories. Precedence: explicit <paramref name="configDirOverride"/> (command line),
    /// then the <c>DUDE_HOME</c> variable, then portable mode (flag or marker file next to the executable),
    /// then the operating system's conventional locations.
    /// </summary>
    public static AppPaths Resolve(IPlatform platform, string? configDirOverride = null, bool portableFlag = false)
    {
        ArgumentNullException.ThrowIfNull(platform);
        var root = configDirOverride ?? platform.GetEnvironmentVariable(HomeVariable);
        if (!string.IsNullOrWhiteSpace(root))
        {
            return FromRoot(Path.GetFullPath(root), portable: false);
        }

        if (portableFlag || platform.FileExists(Path.Combine(platform.AppDirectory, PortableMarkerFile)))
        {
            return FromRoot(Path.Combine(platform.AppDirectory, "dude-data"), portable: true);
        }

        var home = platform.HomeDirectory;
        return platform.Os switch
        {
            OsFamily.Windows => Windows(platform, home),
            OsFamily.MacOS => new AppPaths(
                Config: Path.Combine(home, "Library", "Application Support", "DUDE"),
                Data: Path.Combine(home, "Library", "Application Support", "DUDE"),
                Cache: Path.Combine(home, "Library", "Caches", "DUDE"),
                Logs: Path.Combine(home, "Library", "Logs", "DUDE"),
                Portable: false),
            _ => Linux(platform, home),
        };
    }

    /// <summary>Creates every directory that does not exist yet.</summary>
    public void EnsureCreated()
    {
        foreach (var dir in new[] { Config, Data, Cache, Logs, Plugins })
        {
            Directory.CreateDirectory(dir);
        }
    }

    private static AppPaths FromRoot(string root, bool portable) => new(
        Config: Path.Combine(root, "config"),
        Data: Path.Combine(root, "data"),
        Cache: Path.Combine(root, "cache"),
        Logs: Path.Combine(root, "logs"),
        Portable: portable);

    private static AppPaths Windows(IPlatform platform, string home)
    {
        var roaming = platform.GetEnvironmentVariable("APPDATA") ?? Path.Combine(home, "AppData", "Roaming");
        var local = platform.GetEnvironmentVariable("LOCALAPPDATA") ?? Path.Combine(home, "AppData", "Local");
        return new AppPaths(
            Config: Path.Combine(roaming, "DUDE"),
            Data: Path.Combine(roaming, "DUDE"),
            Cache: Path.Combine(local, "DUDE", "Cache"),
            Logs: Path.Combine(local, "DUDE", "Logs"),
            Portable: false);
    }

    private static AppPaths Linux(IPlatform platform, string home)
    {
        string Xdg(string variable, params string[] fallback) =>
            platform.GetEnvironmentVariable(variable) is { Length: > 0 } value
                ? value
                : Path.Combine([home, .. fallback]);

        return new AppPaths(
            Config: Path.Combine(Xdg("XDG_CONFIG_HOME", ".config"), "dude"),
            Data: Path.Combine(Xdg("XDG_DATA_HOME", ".local", "share"), "dude"),
            Cache: Path.Combine(Xdg("XDG_CACHE_HOME", ".cache"), "dude"),
            Logs: Path.Combine(Xdg("XDG_STATE_HOME", ".local", "state"), "dude", "logs"),
            Portable: false);
    }
}

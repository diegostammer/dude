using Dude.Core.Commands;
using Dude.Core.Notifications;
using Dude.Core.Platform;
using Dude.Core.Search;
using Dude.Core.Secrets;
using Dude.Core.Settings;
using Dude.Core.Tasks;
using Dude.Core.Workspaces;
using Dude.Core.Logging;
using Microsoft.Extensions.Logging;

namespace Dude.App.Services;

/// <summary>Everything the user interface needs, created once at start-up (tests create their own).</summary>
public sealed class AppServices : IDisposable
{
    public AppServices(AppPaths paths, IPlatform platform, string version)
    {
        ArgumentNullException.ThrowIfNull(paths);
        Paths = paths;
        Platform = platform;
        Version = version;
        paths.EnsureCreated();
        Settings = new SettingsStore(paths.SettingsFile);
        StartupMessage = Settings.Load();
        Logs = new DudeLoggerProvider(paths.Logs, Settings.Current.LogLevel);
        LoggerFactory = Microsoft.Extensions.Logging.LoggerFactory.Create(b => b.SetMinimumLevel(LogLevel.Trace).AddProvider(Logs));
        Notifications = new NotificationCenter(() => Settings.Current.Notifications);
        Workspaces = new WorkspaceManager(Settings);
        Search = new SearchEverywhere([]);
        Search.Add(new CommandSearchProvider(Commands, () => Keymap, () => Settings.Current.PreviewFeatures));
        Settings.Changed += (_, s) => Logs.MinimumLevel = s.LogLevel;
    }

    public AppPaths Paths { get; }

    public IPlatform Platform { get; }

    public string Version { get; }

    /// <summary>Message about a settings file that had to be reset, shown once after start-up.</summary>
    public string? StartupMessage { get; }

    public SettingsStore Settings { get; }

    public DudeLoggerProvider Logs { get; }

    public ILoggerFactory LoggerFactory { get; }

    public CommandRegistry Commands { get; } = new();

    public Keymap Keymap => new(KeymapPresets.ByName(Settings.Current.Keymap), Settings.Current.Shortcuts);

    public SearchEverywhere Search { get; }

    public NotificationCenter Notifications { get; }

    public BackgroundTaskManager Tasks { get; } = new();

    public WorkspaceManager Workspaces { get; }

    /// <summary>Secrets for this session; replaced by the vault once the password-storage choice is known.</summary>
    public ISecretStore Secrets { get; set; } = new SessionSecretStore();

    public void Dispose()
    {
        LoggerFactory.Dispose();
        Logs.Dispose();
    }
}

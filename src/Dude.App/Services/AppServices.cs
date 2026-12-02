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
        Settings = new SettingsStore(paths.SettingsFile, paths.AdminDefaultsFile, paths.AdminPolicyFile);
        Session = new SessionStore(paths.SessionFile);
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

    /// <summary>Windows and tabs of the last session.</summary>
    public SessionStore Session { get; }

    public DudeLoggerProvider Logs { get; }

    public ILoggerFactory LoggerFactory { get; }

    public CommandRegistry Commands { get; } = new();

    /// <summary>The active preset plus the user's shortcuts, including those of quick lists.</summary>
    public Keymap Keymap
    {
        get
        {
            var overrides = new Dictionary<string, List<string>>(Settings.Current.Shortcuts, StringComparer.Ordinal);
            foreach (var list in Settings.Current.QuickLists.Where(q => q.Shortcut is not null))
            {
                overrides.TryAdd(CommandIds.QuickListNamed(list.Name), [list.Shortcut!]);
            }

            return new Keymap(KeymapPresets.ByName(Settings.Current.Keymap), overrides);
        }
    }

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

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.App.ViewModels;
using Dude.App.Views;

namespace Dude.App;

public sealed class App : Application
{
    /// <summary>Set by the host (Dude.Desktop or tests) before the application starts.</summary>
    public static AppServices? Services { get; set; }

    /// <summary>The start-up command line (connections, files, links to open).</summary>
    public static Dude.Core.Cli.CommandLineOptions? StartupOptions { get; set; }

    /// <summary>The single-instance channel through which later launches hand over their command lines.</summary>
    public static Dude.Core.Instance.SingleInstance? Instance { get; set; }

    /// <summary>When set, the main window is saved to this PNG after it renders and the app exits.</summary>
    public static string? ScreenshotFile { get; set; }

    /// <summary>The window manager of the running application (null until it starts).</summary>
    public static WindowManager? Windows { get; private set; }

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    [System.Diagnostics.CodeAnalysis.ExcludeFromCodeCoverage(Justification = "Runs only in the desktop process: the headless test application has no desktop lifetime; Start holds the logic.")]
    public override void OnFrameworkInitializationCompleted()
    {
        if (Services is not null && ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.ShutdownMode = ShutdownMode.OnLastWindowClose;
            Start(Services, window => desktop.MainWindow = window, () => desktop.Shutdown());

            // macOS hands dude:// links to the running app as activations, not as arguments.
            if (TryGetFeature(typeof(IActivatableLifetime)) is IActivatableLifetime activatable)
            {
                activatable.Activated += (_, e) =>
                {
                    if (e is ProtocolActivatedEventArgs link && Windows?.Active is { } main)
                    {
                        _ = main.HandleCommandLineAsync(new Dude.Core.Cli.CommandLineOptions { Urls = [link.Uri.ToString()] });
                    }
                };
            }
        }

        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>
    /// Opens the startup windows, carries out the command line (and those of later launches), and for a screenshot run saves the window and
    /// shuts down two seconds after it opened.
    /// </summary>
    public MainWindow Start(AppServices services, Action<Window> setMainWindow, Action shutdown)
    {
        ArgumentNullException.ThrowIfNull(setMainWindow);
        ArgumentNullException.ThrowIfNull(shutdown);
        var manager = CreateWindowManager(services);
        var window = manager.OpenStartupWindows();
        Windows = manager;
        setMainWindow(window);
        UnlockLater(services, window);

        // What the command line names (workspace, files, links, connections), and later launches' command lines.
        manager.Active.AttachCommandLine(StartupOptions, Instance);
        if (StartupOptions?.LightEdit is { } light)
        {
            manager.Active.OpenLightEdit(Path.GetFullPath(light));
        }

        if (ScreenshotFile is { } file)
        {
            window.Opened += (_, _) => Avalonia.Threading.DispatcherTimer.RunOnce(() =>
            {
                Screenshots.Save(window, file);
                shutdown();
            }, TimeSpan.FromSeconds(2));
        }

        return window;
    }

    /// <summary>Applies language and theme and creates the window manager (which registers the commands).</summary>
    public WindowManager CreateWindowManager(AppServices services)
    {
        ArgumentNullException.ThrowIfNull(services);
        Loc.Instance.SetLanguage(services.Settings.Current.Language);
        var manager = new WindowManager(this, services);
        manager.ApplyTheme();
        if (services.StartupMessage is { } message)
        {
            services.Notifications.Post(Loc.Instance["Settings.Tab"], message, Dude.Core.Notifications.NotificationSeverity.Warning, "settings");
        }

        foreach (var problem in services.ProvisioningProblems)
        {
            services.Notifications.Post(Loc.Instance["Policy.Provisioned"], problem, Dude.Core.Notifications.NotificationSeverity.Warning, "policy");
        }

        return manager;
    }

    /// <summary>Builds one main window (not shown) with a fresh window manager; encrypted data sources ask for their password once it shows.</summary>
    public MainWindow CreateMainWindow(AppServices services)
    {
        var window = CreateWindowManager(services).Open(show: false);
        UnlockLater(services, window);
        return window;
    }

    /// <summary>Encrypted data sources ask for their password once the window is up.</summary>
    private static void UnlockLater(AppServices services, MainWindow window)
    {
        if (services.DataSources.IsLocked)
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(() => _ = ((MainWindowViewModel)window.DataContext!).UnlockDataSourcesAsync());
        }
    }
}

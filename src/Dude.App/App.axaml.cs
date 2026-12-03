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

    /// <summary>When set, the main window is saved to this PNG after it renders and the app exits.</summary>
    public static string? ScreenshotFile { get; set; }

    /// <summary>The command line: the workspace and files it names open once the window is up.</summary>
    public static Dude.Core.Cli.CommandLineOptions? StartupOptions { get; set; }

    /// <summary>The window manager of the running application (null until it starts).</summary>
    public static WindowManager? Windows { get; private set; }

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (Services is not null && ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.ShutdownMode = ShutdownMode.OnLastWindowClose;
            var manager = CreateWindowManager(Services);
            var window = manager.OpenStartupWindows();
            Windows = manager;
            desktop.MainWindow = window;
            if (StartupOptions is { } options)
            {
                LaunchArguments.Open(manager.Active, options);
            }

            if (ScreenshotFile is { } file)
            {
                window.Opened += (_, _) => Avalonia.Threading.DispatcherTimer.RunOnce(() =>
                {
                    Screenshots.Save(window, file);
                    desktop.Shutdown();
                }, TimeSpan.FromSeconds(2));
            }
        }

        base.OnFrameworkInitializationCompleted();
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

        return manager;
    }

    /// <summary>Builds one main window (not shown) with a fresh window manager.</summary>
    public MainWindow CreateMainWindow(AppServices services) => CreateWindowManager(services).Open(show: false);
}

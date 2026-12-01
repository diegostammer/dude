using Avalonia;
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

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (Services is not null && ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var window = CreateMainWindow(Services);
            desktop.MainWindow = window;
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

    /// <summary>Builds the main window and wires settings, commands and theme.</summary>
    public MainWindow CreateMainWindow(AppServices services)
    {
        ArgumentNullException.ThrowIfNull(services);
        Loc.Instance.SetLanguage(services.Settings.Current.Language);
        ThemeService.Apply(this, services.Settings.Current.Appearance);
        var viewModel = new MainWindowViewModel(services);
        AppCommands.Register(services, viewModel);
        viewModel.Settings.RefreshShortcuts();
        viewModel.Settings.AppearanceChanged += (_, _) => ThemeService.Apply(this, services.Settings.Current.Appearance);
        if (services.StartupMessage is { } message)
        {
            services.Notifications.Post(Loc.Instance["Settings.Tab"], message, Dude.Core.Notifications.NotificationSeverity.Warning, "settings");
        }

        return new MainWindow { DataContext = viewModel };
    }
}

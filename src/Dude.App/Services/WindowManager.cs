using Avalonia.Controls;
using Dude.App.ViewModels;
using Dude.App.Views;
using Dude.Core.Settings;

namespace Dude.App.Services;

/// <summary>
/// Owns every main window: opens new ones, knows the active one (global commands run against it),
/// and saves and restores the windows, tabs and tool windows of the session.
/// </summary>
public sealed class WindowManager
{
    private readonly App _app;
    private readonly AppServices _services;
    private readonly List<MainWindow> _windows = [];
    private MainWindowViewModel? _active;

    public WindowManager(App app, AppServices services)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(services);
        _app = app;
        _services = services;
        AppCommands.Register(services, () => Active);
        ConnectionCommands.Register(services, () => Active);
        services.Monitor.Start();
    }

    public IReadOnlyList<MainWindow> Windows => _windows;

    /// <summary>The window the user worked in last.</summary>
    public MainWindowViewModel Active => _active ?? throw new InvalidOperationException("No window is open.");

    /// <summary>Opens a main window, optionally restoring a saved one, and shows it.</summary>
    public MainWindow Open(WindowSession? session = null, bool show = true)
    {
        var viewModel = new MainWindowViewModel(_services, this);
        viewModel.Settings.RefreshShortcuts();
        viewModel.Settings.AppearanceChanged += (_, _) => ApplyTheme();
        var window = new MainWindow { DataContext = viewModel };
        if (_windows.Count == 0 && !_vaultStarted)
        {
            _vaultStarted = true;
            _ = ConnectionCommands.StartAsync(viewModel);
        }

        if (session is not null)
        {
            viewModel.RestoreSession(session);
            if (session.Width is > 0 && session.Height is > 0)
            {
                window.Width = session.Width.Value;
                window.Height = session.Height.Value;
            }

            if (session.X is { } x && session.Y is { } y)
            {
                window.Position = new Avalonia.PixelPoint((int)x, (int)y);
                window.WindowStartupLocation = WindowStartupLocation.Manual;
            }

            if (session.Maximized)
            {
                window.WindowState = WindowState.Maximized;
            }
        }

        window.Activated += (_, _) =>
        {
            // An activation that arrives after the window closed (it was shown and closed at once) is stale.
            if (_windows.Contains(window))
            {
                _active = viewModel;
            }
        };
        window.Closing += (_, _) => OnClosing(window);
        _windows.Add(window);
        _active = viewModel;
        window.Opened += (_, _) =>
        {
            _services.Performance.WindowShown();
            _services.Performance.Start();
        };
        if (show)
        {
            window.Show();
        }

        return window;
    }

    /// <summary>Restores the last session's windows when enabled; otherwise opens one fresh window.</summary>
    public MainWindow OpenStartupWindows()
    {
        ReopenLastWorkspace();
        var startup = _services.Settings.Current.Startup;
        var saved = !startup.RestoreLayout ? []
            : startup.Tabs == StartupTabs.SavedSet ? StartupSet.Load().Windows
            : _services.Session.Load().Windows;
        MainWindow first;
        if (saved.Count == 0)
        {
            first = Open(show: false);
        }
        else
        {
            first = Open(saved[0], show: false);
            foreach (var session in saved.Skip(1))
            {
                Open(session);
            }
        }

        _active = (MainWindowViewModel)first.DataContext!;
        OfferRecovery();
        return first;
    }

    /// <summary>The tabs the user chose to see at every start (Settings → Startup).</summary>
    public SessionStore StartupSet => new(Path.Combine(_services.Paths.Config, "startup-tabs.json"));

    /// <summary>Remembers the open windows and tabs as the set every start shows, and starts with it from now on.</summary>
    public void SaveStartupSet()
    {
        var state = new SessionState();
        state.Windows.AddRange(_windows.Select(w => ((MainWindowViewModel)w.DataContext!).CaptureSession()));
        StartupSet.Save(state);
        _services.Settings.Current.Startup.Tabs = StartupTabs.SavedSet;
        _services.Settings.Save();
    }

    /// <summary>After a crash, offers the unsaved texts kept for recovery.</summary>
    private void OfferRecovery()
    {
        var recovery = Active.Recovery;
        var texts = recovery.Load();
        if (texts.Count == 0)
        {
            return;
        }

        var loc = Localization.Loc.Instance;
        _services.Notifications.Post(loc["Recovery.Title"], loc.Format("Recovery.Body", texts.Count), Dude.Core.Notifications.NotificationSeverity.Warning, "recovery",
        [
            new(loc["Recovery.Restore"], () => Active.RestoreUnsavedTexts(texts)),
            new(loc["Recovery.Discard"], recovery.Clear),
        ]);
    }

    /// <summary>Brings a window to the front and makes it the one commands run in.</summary>
    public void Focus(MainWindowViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        _active = viewModel;
        _windows.FirstOrDefault(w => w.DataContext == viewModel)?.Activate();
    }

    /// <summary>Opens the workspace used last, when the user wants that (Settings → Startup) and it still exists.</summary>
    private void ReopenLastWorkspace()
    {
        var settings = _services.Settings.Current;
        if (!settings.Startup.ReopenLastWorkspace || settings.RecentWorkspaces.FirstOrDefault() is not { } last
            || !File.Exists(Path.Combine(last, Dude.Core.Workspaces.Workspace.FileName)))
        {
            return;
        }

        try
        {
            _services.Workspaces.Open(last);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            _services.Notifications.Post(Localization.Loc.Instance["Workspace.OpenFailed"], ex.Message, Dude.Core.Notifications.NotificationSeverity.Error, "workspace");
        }
    }

    /// <summary>Saves every open window (position, size, tabs, tool windows) to the session file.</summary>
    public void SaveSession(IEnumerable<MainWindow>? windows = null)
    {
        var state = new SessionState();
        foreach (var window in windows ?? _windows)
        {
            var session = ((MainWindowViewModel)window.DataContext!).CaptureSession();
            session.Maximized = window.WindowState == WindowState.Maximized;
            if (window.WindowState == WindowState.Normal)
            {
                session.X = window.Position.X;
                session.Y = window.Position.Y;
                session.Width = window.Width;
                session.Height = window.Height;
            }

            state.Windows.Add(session);
        }

        _services.Session.Save(state);
    }

    /// <summary>Saves the session of all windows and closes them.</summary>
    public void ExitAll()
    {
        SaveSession();
        Active.Recovery.Clear(); // a clean exit: nothing to recover next time
        _exiting = true;
        foreach (var window in _windows.ToList())
        {
            window.Close();
        }
    }

    private bool _exiting;

    private bool _vaultStarted;

    private void OnClosing(MainWindow window)
    {
        if (!_exiting && _windows.Count == 1)
        {
            SaveSession(); // the last window: remember it for the next start
            ((MainWindowViewModel)window.DataContext!).Recovery.Clear();
        }

        var closing = (MainWindowViewModel)window.DataContext!;
        closing.Factory.Terminal.Stop(); // its shell ends with the window
        closing.Factory.EndAutoRefresh(); // no tab of a closed window reads its server again
        closing.StopFileTimer();
        closing.Factory.Files.StopWatching();
        _windows.Remove(window);
        if (_active == window.DataContext && _windows.Count > 0)
        {
            // The keyboard goes back to the window the user returns to.
            _active = (MainWindowViewModel)_windows[^1].DataContext!;
            _windows[^1].Activate();
        }
    }

    public void ApplyTheme()
    {
        var error = ThemeService.Apply(_app, _services.Settings.Current.Appearance, _services.Settings.Current.Accessibility);
        if (error is not null)
        {
            _services.Notifications.Post(Localization.Loc.Instance["Settings.CustomTheme"], error, Dude.Core.Notifications.NotificationSeverity.Error, "settings");
        }
    }
}

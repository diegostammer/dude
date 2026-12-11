using Avalonia;
using Avalonia.Headless;
using Dude.App.Services;
using Dude.App.ViewModels;
using Dude.App.Views;
using Dude.Core.Platform;

[assembly: AvaloniaTestApplication(typeof(Dude.App.Tests.TestAppBuilder))]

namespace Dude.App.Tests;

public static class TestAppBuilder
{
    /// <summary>Real Skia rendering in a headless window, so screenshots show what users see.</summary>
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            .WithDudeFonts();
}

/// <summary>A main window over throw-away settings; disposed at the end of the test.</summary>
public sealed class Harness : IDisposable
{
    /// <summary>The repository root (the folder that holds Dude.slnx).</summary>
    public static readonly string RepoRoot = FindRepoRoot();

    private static readonly string ScreenshotDir = Path.Combine(RepoRoot, "artifacts", "screenshots");

    /// <param name="configure">Changes the services before the window opens.</param>
    /// <param name="paths">Changes the folders before the services start (an administrator's folder, for example).</param>
    /// <param name="root">The folder of settings and data; given, it is kept on dispose (a later harness "restarts" on it).</param>
    public Harness(Action<AppServices>? configure = null, Func<AppPaths, AppPaths>? paths = null, string? root = null, IPlatform? platform = null)
    {
        _keepRoot = root is not null;
        Root = root ?? Path.Combine(Path.GetTempPath(), "dude-ui-tests", Guid.NewGuid().ToString("N"));
        var resolved = AppPaths.Resolve(new HostPlatform(), Root);
        Services = new AppServices(paths?.Invoke(resolved) ?? resolved, platform ?? new HostPlatform(), "0.1.0-test");
        Services.Vault.Protectors = TestKeychain.Protectors(Services.Paths); // never the real OS keychain

        // Tests that are not about trusted commands run their shell commands unasked (the user turns the question on).
        Services.Settings.Current.Security.ConfirmShellCommands = false;
        configure?.Invoke(Services);
        Localization.Loc.Instance.SetLanguage("en");
        Window = ((App)Application.Current!).CreateMainWindow(Services);
        Window.Width = 1280;
        Window.Height = 800;
        Window.Show();
        Pump();
    }

    private readonly bool _keepRoot;

    public string Root { get; }

    public AppServices Services { get; }

    public MainWindow Window { get; }

    public MainWindowViewModel ViewModel => (MainWindowViewModel)Window.DataContext!;

    /// <summary>Runs pending layout/render work.</summary>
    public static void Pump()
    {
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
    }

    /// <summary>Saves a PNG of the window to artifacts/screenshots/&lt;name&gt;.png and returns its path.</summary>
    public string Screenshot(string name)
    {
        Pump();
        var file = Path.Combine(ScreenshotDir, name + ".png");
        Screenshots.Save(Window, file);
        return file;
    }

    public void Dispose()
    {
        Window.Close();
        Services.Dispose();
        Localization.Loc.Instance.SetLanguage("en");
        if (!_keepRoot && Directory.Exists(Root))
        {
            Directory.Delete(Root, recursive: true);
        }
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Dude.slnx")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? Path.GetTempPath();
    }
}

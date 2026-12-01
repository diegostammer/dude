using System.Reflection;
using Avalonia;
using Dude.App.Services;
using Dude.Core.Cli;
using Dude.Core.Diagnostics;
using Dude.Core.Instance;
using Dude.Core.Platform;

namespace Dude.Desktop;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        var parsed = CommandLineParser.Parse(args);
        var version = typeof(Program).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "0.0.0";
        if (!parsed.Success)
        {
            Console.Error.WriteLine(string.Join(Environment.NewLine, parsed.Errors));
            Console.Error.WriteLine(CommandLineOptions.HelpText);
            return 2;
        }

        var options = parsed.Options;
        if (options.ShowHelp)
        {
            Console.WriteLine(CommandLineOptions.HelpText);
            return 0;
        }

        if (options.ShowVersion)
        {
            Console.WriteLine($"DUDE {version}");
            return 0;
        }

        var platform = new HostPlatform();
        var paths = AppPaths.Resolve(platform, options.ConfigDirectory, options.Portable);
        paths.EnsureCreated();
        if (options.ClearCaches)
        {
            DiagnosticsTools.ClearCaches(paths);
        }

        using var services = new AppServices(paths, platform, version);
        if (options.Language is { } language)
        {
            services.Settings.Current.Language = language;
        }

        if (options.LogLevel is { } level)
        {
            services.Logs.MinimumLevel = level;
        }

        // One instance per user unless allowed otherwise; later launches hand their arguments over.
        using var instance = options.NewInstance || services.Settings.Current.Startup.AllowMultipleInstances
            ? null
            : SingleInstance.Acquire(paths.Data, args);
        if (instance is { IsPrimary: false })
        {
            return 0;
        }

        Dude.App.App.Services = services;
        Dude.App.App.ScreenshotFile = options.Screenshot;
        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<Dude.App.App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}

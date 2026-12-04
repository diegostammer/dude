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
        // Handles the Windows installer's install/update/uninstall hooks (and exits for them); a no-op otherwise.
        Velopack.VelopackApp.Build().Run();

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

        var channel = typeof(Program).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == "DudeChannel")?.Value ?? AppPaths.StableChannel;
        var platform = new HostPlatform();
        var paths = AppPaths.Resolve(platform, options.ConfigDirectory, options.Portable, channel);
        paths.EnsureCreated();
        if (options.DataSourcesCommand is { } command)
        {
            var store = new Dude.Core.Connections.DataSourceStore(Path.Combine(paths.Config, "data-sources.json"));
            if (store.IsLocked && !store.Unlock(Environment.GetEnvironmentVariable(RunRequest.PasswordVariable) ?? "-"))
            {
                Console.Error.WriteLine($"The data sources are encrypted: set {RunRequest.PasswordVariable} to their password.");
                return 2;
            }

            return DataSourceCommands.Run(command, store, Console.In, Console.Out);
        }

        if (options.FormatFiles is { } formatFiles)
        {
            using var formatter = new AppServices(paths, platform, version);
            return FormatCommand.Run(formatFiles, options.FormatWrite, formatter.Settings.Current.CodeStyle.ToFormatOptions(),
                Dude.Drivers.PostgreSql.PostgresDialect.Instance, Console.Out, Console.Error);
        }

        if (options.Run is { } run)
        {
            using var cli = new AppServices(paths, platform, version);
            return ScriptCommand.RunAsync(cli, run, Console.In, Console.Out, Console.Error).GetAwaiter().GetResult();
        }

        if (options.ClearCaches)
        {
            DiagnosticsTools.ClearCaches(paths);
        }

        if (options.ResetLayout)
        {
            new Dude.Core.Settings.SessionStore(paths.SessionFile).Delete();
        }

        using var services = new AppServices(paths, platform, version);

        // .NET runtime options (heap limit, GC mode) only take effect at process start: restart once with them.
        if (options.Screenshot is null
            && RuntimeOptions.RelaunchEnvironment(services.Settings.Current.Runtime, Environment.GetEnvironmentVariable) is { } relaunch
            && Relaunch(args, relaunch) is { } exitCode)
        {
            return exitCode;
        }
        if (options.Language is { } language)
        {
            services.Settings.Current.Language = language;
        }

        if (options.LogLevel is { } level)
        {
            services.Logs.MinimumLevel = level;
        }

        Microsoft.Extensions.Logging.LoggerExtensions.LogInformation(
            services.LoggerFactory.CreateLogger("Startup"),
            "DUDE {Version} ({Channel}) on {Os} {Arch}, .NET {Runtime}, server GC {ServerGc}, portable {Portable}",
            version, channel, System.Runtime.InteropServices.RuntimeInformation.OSDescription,
            System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture, Environment.Version,
            System.Runtime.GCSettings.IsServerGC, paths.Portable);

        // One instance per user unless allowed otherwise; later launches hand their arguments over.
        using var instance = options.NewInstance || services.Settings.Current.Startup.AllowMultipleInstances
            ? null
            : SingleInstance.Acquire(paths.Data, LaunchArguments.Absolute(args, Environment.CurrentDirectory));
        if (instance is { IsPrimary: false })
        {
            return 0; // the running instance opens what this launch named and comes to the front
        }

        Dude.App.App.Services = services;
        Dude.App.App.StartupOptions = options;
        Dude.App.App.Instance = instance;
        if (OperatingSystem.IsWindows())
        {
            RegisterUrlScheme();
        }

        Dude.App.App.ScreenshotFile = options.Screenshot;
        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    /// <summary>Makes Windows open dude:// links with this executable (per user; Linux and macOS declare it in their packages).</summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static void RegisterUrlScheme()
    {
        if (Environment.ProcessPath is not { } exe)
        {
            return;
        }

        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"Software\Classes\dude");
            key.SetValue(string.Empty, "URL:DUDE");
            key.SetValue("URL Protocol", string.Empty);
            using var command = key.CreateSubKey(@"shell\open\command");
            command.SetValue(string.Empty, $"\"{exe}\" \"%1\"");
        }
        catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            // Not being able to register the link handler must not stop DUDE.
        }
    }

    /// <summary>Starts DUDE again with extra environment variables and waits for it; null if that failed.</summary>
    private static int? Relaunch(string[] args, IReadOnlyDictionary<string, string> environment)
    {
        if (Environment.ProcessPath is not { } exe)
        {
            return null;
        }

        var start = new System.Diagnostics.ProcessStartInfo(exe) { UseShellExecute = false };
        foreach (var arg in args)
        {
            start.ArgumentList.Add(arg);
        }

        foreach (var (name, value) in environment)
        {
            start.Environment[name] = value;
        }

        try
        {
            using var child = System.Diagnostics.Process.Start(start);
            if (child is null)
            {
                return null;
            }

            child.WaitForExit();
            return child.ExitCode;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return null; // run with the current settings instead
        }
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<Dude.App.App>()
            .UsePlatformDetect()
            .WithDudeFonts()
            .LogToTrace();
}

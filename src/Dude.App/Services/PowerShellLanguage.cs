using Dude.App.Localization;
using Dude.Core.Platform;
using Dude.Core.Scripting;

namespace Dude.App.Services;

/// <summary>
/// PowerShell for the editor: where PowerShell 7 and PowerShell Editor Services (PSES) are, one PSES language server
/// shared by every open script (started with the first one, started again when the settings change), and PSES debug
/// adapters for debugging sessions.
/// </summary>
public sealed class PowerShellLanguage : IDisposable
{
    private readonly AppServices _services;
    private Task<LanguageClient?>? _server;
    private (string, string) _configured;
    private readonly HashSet<DebugAdapterClient> _debuggers = [];

    public PowerShellLanguage(AppServices services)
    {
        _services = services;
        _configured = Configured();
        services.Settings.Changed += (_, _) =>
        {
            if (Configured() != _configured)
            {
                _configured = Configured();
                Restart();
            }
        };
        StartServer = setup => PowerShellTools.StartLanguageServer(setup, LogFolder);
        StartDebugger = (setup, folder) => PowerShellTools.StartDebugAdapter(setup, LogFolder, folder);
    }

    private (string, string) Configured() => (_services.Settings.Current.PowerShell.Executable, _services.Settings.Current.PowerShell.EditorServices);

    /// <summary>Where PSES writes its logs.</summary>
    public string LogFolder => Path.Combine(_services.Paths.Logs, "powershell");

    /// <summary>Starts a language server (tests put a fake in its place).</summary>
    public Func<PowerShellSetup, LanguageClient> StartServer { get; set; }

    /// <summary>Starts a debug adapter in a folder (tests put a fake in its place).</summary>
    public Func<PowerShellSetup, string, DebugAdapterClient> StartDebugger { get; set; }

    /// <summary>
    /// Starts a debug adapter for a session; the ones still running when the application ends are ended with it.
    /// </summary>
    public DebugAdapterClient StartDebugging(PowerShellSetup setup, string folder)
    {
        var client = StartDebugger(setup, folder);
        lock (_debuggers)
        {
            _debuggers.Add(client);
        }

        client.Closed += (_, _) =>
        {
            lock (_debuggers)
            {
                _debuggers.Remove(client);
            }
        };
        return client;
    }

    /// <summary>The language server published problems of a script (raised on a background thread).</summary>
    public event EventHandler<PublishedDiagnostics>? Diagnostics;

    /// <summary>The language server was replaced: scripts open themselves in the new one.</summary>
    public event EventHandler? Restarted;

    /// <summary>PowerShell 7 and PSES as the settings (and the PATH) say.</summary>
    public PowerShellSetup Setup
    {
        get
        {
            var settings = _services.Settings.Current.PowerShell;
            return new PowerShellSetup(
                PowerShellTools.FindExecutable(settings.Executable, _services.Platform.GetEnvironmentVariable("PATH"), _services.Platform.Os == OsFamily.Windows),
                PowerShellTools.FindEditorServices(settings.EditorServices));
        }
    }

    /// <summary>What is missing, with where to get it; null when PowerShell 7 and PSES are both there.</summary>
    public static string? Problem(PowerShellSetup setup)
    {
        ArgumentNullException.ThrowIfNull(setup);
        var problems = new List<string>();
        if (setup.Executable is null)
        {
            problems.Add(Loc.Instance.Format("PowerShell.NoPwsh", PowerShellTools.InstallUrl));
        }

        if (setup.EditorServices is null)
        {
            problems.Add(Loc.Instance.Format("PowerShell.NoEditorServices", PowerShellTools.EditorServicesUrl));
        }

        return problems.Count == 0 ? null : string.Join(" ", problems);
    }

    /// <summary>The language server, started on first use; null when PowerShell 7 or PSES is missing or it failed to start.</summary>
    public Task<LanguageClient?> ServerAsync() => _server ??= StartAsync();

    private async Task<LanguageClient?> StartAsync()
    {
        var setup = Setup;
        if (!setup.IsComplete)
        {
            return null;
        }

        LanguageClient client;
        try
        {
            client = StartServer(setup);
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return null; // the configured pwsh cannot be started
        }

        client.DiagnosticsPublished += (_, published) => Diagnostics?.Invoke(this, published);
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            await client.InitializeAsync(null, timeout.Token).ConfigureAwait(false);
            return client;
        }
        catch (Exception e) when (e is ScriptServiceException or OperationCanceledException)
        {
            await client.DisposeAsync().ConfigureAwait(false);
            return null;
        }
    }

    /// <summary>Ends the language server; the next script that needs it starts a new one.</summary>
    public void Restart()
    {
        _ = Stop();
        Restarted?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Ends the language server (in the background); the returned task completes when it has ended.</summary>
    private Task Stop()
    {
        var server = _server;
        _server = null;
        return server is null ? Task.CompletedTask : StopAsync(server);

        static async Task StopAsync(Task<LanguageClient?> server)
        {
            if (await server.ConfigureAwait(false) is { } client)
            {
                await client.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    /// <summary>Ends the language server and the debug adapters before the application ends.</summary>
    public void Dispose()
    {
        DebugAdapterClient[] running;
        lock (_debuggers)
        {
            running = [.. _debuggers];
        }

        Task.WhenAll(running.Select(d => d.DisposeAsync().AsTask()).Append(Stop())).Wait(TimeSpan.FromSeconds(10));
    }
}

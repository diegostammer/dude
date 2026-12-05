using System.Diagnostics;

namespace Dude.Core.Scripting;

/// <summary>Where PowerShell 7 and PowerShell Editor Services are on this computer (null when not found).</summary>
public sealed record PowerShellSetup(string? Executable, string? EditorServices)
{
    public bool IsComplete => Executable is not null && EditorServices is not null;
}

/// <summary>
/// Finds PowerShell 7 (pwsh) and PowerShell Editor Services (PSES, MIT, from Microsoft), and starts PSES as a language
/// server or a debug adapter over standard input and output. DUDE does not ship either: the user installs PowerShell 7
/// and unzips the PSES release, then names its folder in Settings.
/// </summary>
public static class PowerShellTools
{
    /// <summary>How to install PowerShell 7.</summary>
    public const string InstallUrl = "https://learn.microsoft.com/powershell/scripting/install/installing-powershell";

    /// <summary>Where PowerShell Editor Services is released (PowerShellEditorServices.zip).</summary>
    public const string EditorServicesUrl = "https://github.com/PowerShell/PowerShellEditorServices/releases";

    /// <summary>
    /// The pwsh to use: <paramref name="configured"/> when set (null when that file does not exist), else the first
    /// one on <paramref name="pathVariable"/>.
    /// </summary>
    public static string? FindExecutable(string? configured, string? pathVariable, bool windows)
    {
        if (!string.IsNullOrWhiteSpace(configured))
        {
            return File.Exists(configured) ? Path.GetFullPath(configured) : null;
        }

        var name = windows ? "pwsh.exe" : "pwsh";
        return (pathVariable ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(folder => Path.Combine(folder, name))
            .FirstOrDefault(File.Exists);
    }

    /// <summary>
    /// The PSES folder (the unzipped release, which holds PowerShellEditorServices/Start-EditorServices.ps1); the
    /// PowerShellEditorServices folder inside it is accepted too. Null when <paramref name="configured"/> is neither.
    /// </summary>
    public static string? FindEditorServices(string? configured)
    {
        if (string.IsNullOrWhiteSpace(configured))
        {
            return null;
        }

        var folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(configured));
        return File.Exists(StartScript(folder)) ? folder
            : File.Exists(Path.Combine(folder, "Start-EditorServices.ps1")) ? Path.GetDirectoryName(folder)
            : null;
    }

    /// <summary>The script that starts PSES, in its folder.</summary>
    public static string StartScript(string editorServices) => Path.Combine(editorServices, "PowerShellEditorServices", "Start-EditorServices.ps1");

    /// <summary>A PowerShell single-quoted string of <paramref name="value"/>.</summary>
    public static string Quote(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return "'" + value.Replace("'", "''", StringComparison.Ordinal) + "'";
    }

    /// <summary>
    /// How to start PSES with <paramref name="setup"/>: a language server, or with <paramref name="debugOnly"/> a debug
    /// adapter, talking over standard input and output; its logs go to <paramref name="logFolder"/>.
    /// </summary>
    public static ProcessStartInfo StartInfo(PowerShellSetup setup, string logFolder, bool debugOnly, string? workingDirectory = null)
    {
        ArgumentNullException.ThrowIfNull(setup);
        if (!setup.IsComplete)
        {
            throw new InvalidOperationException("PowerShell 7 and PowerShell Editor Services are both needed.");
        }

        var name = debugOnly ? "debug" : "language";
        var command = "& " + Quote(StartScript(setup.EditorServices!))
            + " -HostName DUDE -HostProfileId DUDE -HostVersion 1.0.0"
            + " -BundledModulesPath " + Quote(setup.EditorServices!)
            + " -LogPath " + Quote(Path.Combine(logFolder, $"pses-{name}.log")) + " -LogLevel Warning"
            + " -SessionDetailsPath " + Quote(Path.Combine(logFolder, $"pses-{name}-{Environment.ProcessId}-{Guid.NewGuid():N}.json"))
            + " -FeatureFlags @() -Stdio" + (debugOnly ? " -DebugServiceOnly" : string.Empty);
        var info = new ProcessStartInfo(setup.Executable!)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = workingDirectory ?? string.Empty,
        };
        foreach (var argument in new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-Command", command })
        {
            info.ArgumentList.Add(argument);
        }

        return info;
    }

    /// <summary>Starts PSES as a language server.</summary>
    public static LanguageClient StartLanguageServer(PowerShellSetup setup, string logFolder, string? workingDirectory = null)
    {
        var process = Start(StartInfo(setup, logFolder, debugOnly: false, workingDirectory), logFolder);
        return new LanguageClient(process.StandardOutput.BaseStream, process.StandardInput.BaseStream, new ProcessOwner(process));
    }

    /// <summary>Starts PSES as a debug adapter.</summary>
    public static DebugAdapterClient StartDebugAdapter(PowerShellSetup setup, string logFolder, string? workingDirectory = null)
    {
        var process = Start(StartInfo(setup, logFolder, debugOnly: true, workingDirectory), logFolder);
        return new DebugAdapterClient(process.StandardOutput.BaseStream, process.StandardInput.BaseStream, new ProcessOwner(process));
    }

    private static Process Start(ProcessStartInfo info, string logFolder)
    {
        Directory.CreateDirectory(logFolder);
        var process = Process.Start(info)!;

        // What PSES writes to its standard error is in its log; it is read only so that the pipe never fills.
        process.ErrorDataReceived += (_, _) => { };
        process.BeginErrorReadLine();
        return process;
    }

    /// <summary>Ends the PSES process (and what it started) when the client is disposed.</summary>
    private sealed class ProcessOwner(Process process) : IDisposable
    {
        public void Dispose()
        {
            process.Kill(entireProcessTree: true); // nothing happens when it has ended already
            process.Dispose();
        }
    }
}

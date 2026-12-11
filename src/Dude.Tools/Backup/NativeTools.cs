using System.Diagnostics;
using System.Text.RegularExpressions;
using Dude.Sdk;
using Dude.Sdk.Backup;

namespace Dude.Tools.Backup;

/// <summary>Where the native clients run.</summary>
public enum ToolHost
{
    /// <summary>On this computer: from a folder, or found on PATH.</summary>
    Local,

    /// <summary>Inside a running Docker container (docker exec); file paths are paths in the container.</summary>
    Docker,

    /// <summary>In a Windows Subsystem for Linux distribution (wsl.exe); Windows paths are translated to /mnt/….</summary>
    Wsl,
}

/// <summary>Where to find and how to start the native clients.</summary>
public sealed record ToolLocation
{
    public ToolHost Host { get; init; } = ToolHost.Local;

    /// <summary>
    /// The folder holding the tools (empty: look them up on PATH). Locally it may be a WSL path such as
    /// \\wsl$\Ubuntu\usr\bin, which runs the tools in that distribution.
    /// </summary>
    public string? Folder { get; init; }

    /// <summary>The Docker container (name or id).</summary>
    public string? Container { get; init; }

    /// <summary>The WSL distribution (empty: the default one).</summary>
    public string? Distribution { get; init; }

    /// <summary>The same location with a WSL folder path (\\wsl$\Distro\path) turned into a WSL location.</summary>
    public ToolLocation Normalized() =>
        Host == ToolHost.Local && NativeTools.TryParseWslPath(Folder, out var distribution, out var folder)
            ? this with { Host = ToolHost.Wsl, Distribution = distribution, Folder = folder }
            : this;
}

/// <summary>A process to start: program, arguments and extra environment variables.</summary>
public sealed record ProcessPlan(string FileName, IReadOnlyList<string> Arguments)
{
    public IReadOnlyDictionary<string, string> Environment { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>Text written to the program's standard input before it is closed (null: closed at once).</summary>
    public string? Input { get; init; }
}

/// <summary>Turns native client commands into processes for a location, and renders them for a terminal.</summary>
public static partial class NativeTools
{
    [GeneratedRegex(@"^(?:\\\\|//)(?:wsl\$|wsl\.localhost)[\\/]([^\\/]+)(.*)$", RegexOptions.IgnoreCase)]
    private static partial Regex WslUnc();

    [GeneratedRegex(@"^([A-Za-z]):[\\/](.*)$")]
    private static partial Regex DrivePath();

    /// <summary>Reads a WSL network path (\\wsl$\Ubuntu\usr\bin or \\wsl.localhost\Ubuntu\usr\bin) into the distribution and its Linux path.</summary>
    public static bool TryParseWslPath(string? path, out string distribution, out string linuxPath)
    {
        var match = path is null ? Match.Empty : WslUnc().Match(path.Trim());
        distribution = match.Success ? match.Groups[1].Value : string.Empty;
        linuxPath = match.Success ? "/" + match.Groups[2].Value.Replace('\\', '/').Trim('/') : string.Empty;
        return match.Success;
    }

    /// <summary>A Windows path as WSL sees it (C:\dumps\a.sql → /mnt/c/dumps/a.sql); other paths are kept.</summary>
    public static string ToWslPath(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (TryParseWslPath(path, out _, out var linux))
        {
            return linux;
        }

        var drive = DrivePath().Match(path);
        return drive.Success ? $"/mnt/{char.ToLowerInvariant(drive.Groups[1].Value[0])}/{drive.Groups[2].Value.Replace('\\', '/')}" : path;
    }

    /// <summary>The tool's program: its path in the folder, or its bare name (looked up on PATH).</summary>
    public static string ToolPath(string tool, string? folder, bool windows)
    {
        ArgumentNullException.ThrowIfNull(tool);
        if (string.IsNullOrWhiteSpace(folder))
        {
            return tool;
        }

        var name = windows && !tool.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? tool + ".exe" : tool;
        return windows ? folder.Trim().TrimEnd('\\', '/') + "\\" + name : folder.Trim().TrimEnd('/') + "/" + name;
    }

    /// <summary>Finds a local tool: in the folder when one is given, else on <paramref name="pathVariable"/>; null when missing.</summary>
    public static string? Locate(string tool, string? folder, string? pathVariable, bool windows)
    {
        ArgumentNullException.ThrowIfNull(tool);
        var folders = string.IsNullOrWhiteSpace(folder)
            ? (pathVariable ?? string.Empty).Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            : [folder.Trim()];
        return folders.Select(f => ToolPath(tool, f, windows)).FirstOrDefault(File.Exists);
    }

    /// <summary>The process that runs <paramref name="command"/> at <paramref name="location"/>, with <paramref name="arguments"/> when the user edited them.</summary>
    public static ProcessPlan Plan(NativeCommand command, ToolLocation location, bool windows, IReadOnlyList<string>? arguments = null)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(location);
        var where = location.Normalized();
        var args = (arguments ?? command.Arguments).ToList();
        switch (where.Host)
        {
            case ToolHost.Docker:
                {
                    var exec = new List<string> { "exec", "-i" };
                    foreach (var (key, value) in command.Environment)
                    {
                        exec.AddRange(["-e", $"{key}={value}"]);
                    }

                    // A bare "-e NAME" passes the variable's value from docker's own environment: the password stays off the command line.
                    foreach (var key in command.Secrets.Keys)
                    {
                        exec.AddRange(["-e", key]);
                    }

                    exec.Add(Required(where.Container, "container"));
                    exec.Add(ToolPath(command.Tool, where.Folder, windows: false));
                    exec.AddRange(args);
                    return new ProcessPlan("docker", exec) { Environment = command.Secrets, Input = command.Input };
                }

            case ToolHost.Wsl:
                {
                    var wsl = new List<string>();
                    if (!string.IsNullOrWhiteSpace(where.Distribution))
                    {
                        wsl.AddRange(["-d", where.Distribution.Trim()]);
                    }

                    wsl.AddRange(["--exec", "env"]);
                    wsl.AddRange(command.Environment.Select(p => $"{p.Key}={ToWslValue(p.Key, p.Value)}"));
                    wsl.Add(ToolPath(command.Tool, where.Folder, windows: false));
                    var paths = arguments is null ? command.PathArguments : [];
                    wsl.AddRange(args.Select((a, i) => paths.Contains(i) ? TranslatePath(a) : a));

                    // WSLENV forwards the secret variables from Windows into the distribution.
                    var environment = new Dictionary<string, string>(command.Secrets, StringComparer.Ordinal);
                    if (command.Secrets.Count > 0)
                    {
                        environment["WSLENV"] = string.Join(':', command.Secrets.Keys.Select(k => k + "/u"));
                    }

                    return new ProcessPlan("wsl.exe", wsl) { Environment = environment, Input = command.Input };
                }

            default:
                {
                    var environment = new Dictionary<string, string>(command.Environment, StringComparer.Ordinal);
                    foreach (var (key, value) in command.Secrets)
                    {
                        environment[key] = value;
                    }

                    return new ProcessPlan(ToolPath(command.Tool, where.Folder, windows), args) { Environment = environment, Input = command.Input };
                }
        }
    }

    /// <summary>
    /// The command as text to paste into a terminal: the connection in environment variables, without the password
    /// (it comes from PGPASSWORD or a password file there). PowerShell syntax on Windows, POSIX shell elsewhere.
    /// </summary>
    public static string Render(NativeCommand command, ToolLocation location, bool windows, IReadOnlyList<string>? arguments = null)
    {
        ArgumentNullException.ThrowIfNull(command);
        var plan = Plan(command with { Secrets = command.Secrets.ToDictionary(p => p.Key, _ => string.Empty, StringComparer.Ordinal) }, location, windows, arguments);
        if (location.Normalized().Host != ToolHost.Local)
        {
            return CommandLine.Quote(plan.FileName, windows) + " " + CommandLine.Join(plan.Arguments, windows);
        }

        var shown = command.Environment.ToList();
        if (windows)
        {
            var sets = shown.Select(p => $"$env:{p.Key}='{p.Value.Replace("'", "''", StringComparison.Ordinal)}'; ");
            return string.Concat(sets) + "& " + CommandLine.Quote(plan.FileName, true) + " " + CommandLine.Join(plan.Arguments, true);
        }

        return string.Concat(shown.Select(p => $"{p.Key}={CommandLine.Quote(p.Value)} ")) + CommandLine.Quote(plan.FileName) + " " + CommandLine.Join(plan.Arguments);
    }

    /// <summary>A docker cp between this computer and a container ("container:/path" names the container side).</summary>
    public static ProcessPlan DockerCopy(string from, string to) => new("docker", ["cp", from, to]);

    private static string TranslatePath(string argument)
    {
        var (prefix, path) = NativeCommand.SplitPath(argument);

        // A client's "source <file>" command (mysql --execute=…) names the file after the word.
        var source = path.LastIndexOf("source ", StringComparison.Ordinal);
        return source < 0 ? prefix + ToWslPath(path) : prefix + path[..(source + 7)] + ToWslPath(path[(source + 7)..]);
    }

    private static string ToWslValue(string key, string value) => key.StartsWith("PGSSL", StringComparison.Ordinal) && key != "PGSSLMODE" ? ToWslPath(value) : value;

    private static string Required(string? value, string what) =>
        string.IsNullOrWhiteSpace(value) ? throw new InvalidOperationException($"No {what} is set.") : value.Trim();
}

/// <summary>Runs a process, streaming its output lines, and kills it (with its children) when cancelled.</summary>
public static class ProcessRunner
{
    /// <summary>Runs <paramref name="plan"/> to the end and returns its exit code.</summary>
    public static async Task<int> RunAsync(ProcessPlan plan, Action<string> onLine, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(onLine);
        var info = new ProcessStartInfo(plan.FileName)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var argument in plan.Arguments)
        {
            info.ArgumentList.Add(argument);
        }

        foreach (var (key, value) in plan.Environment)
        {
            info.Environment[key] = value;
        }

        using var process = new Process { StartInfo = info };
        var gate = new Lock();
        void Line(string? line)
        {
            if (line is not null)
            {
                lock (gate)
                {
                    onLine(line);
                }
            }
        }

        process.OutputDataReceived += (_, e) => Line(e.Data);
        process.ErrorDataReceived += (_, e) => Line(e.Data);
        try
        {
            process.Start();
        }
        catch (System.ComponentModel.Win32Exception e)
        {
            throw new FileNotFoundException($"{plan.FileName} could not be started: {e.Message}", plan.FileName, e);
        }

        if (plan.Input is { } input)
        {
            await process.StandardInput.WriteLineAsync(input.AsMemory(), cancellationToken).ConfigureAwait(false);
        }

        process.StandardInput.Close();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        try
        {
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException e)
        {
            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            throw e.Rethrow();
        }

        return process.ExitCode;
    }

    /// <summary>Runs the plans one after the other; a non-zero exit code stops with an error naming the program.</summary>
    public static async Task RunAllAsync(IEnumerable<ProcessPlan> plans, Action<string> onLine, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plans);
        foreach (var plan in plans)
        {
            var code = await RunAsync(plan, onLine, cancellationToken).ConfigureAwait(false);
            if (code != 0)
            {
                throw new InvalidOperationException($"{Path.GetFileName(plan.FileName)} exited with code {code}.");
            }
        }
    }
}

/// <summary>Estimates the progress of a native dump or restore from its verbose output: one step per table's data.</summary>
public sealed class NativeProgress(int tables)
{
    private int _seen;

    /// <summary>Progress 0–1 after <paramref name="line"/>, or null when the line does not move it (or the total is unknown).</summary>
    public double? Observe(string line)
    {
        ArgumentNullException.ThrowIfNull(line);
        if (tables <= 0 || !(line.Contains("dumping contents of table", StringComparison.Ordinal) || line.Contains("processing data for table", StringComparison.Ordinal)
            || line.StartsWith("-- Retrieving rows", StringComparison.Ordinal)))
        {
            return null;
        }

        _seen = Math.Min(_seen + 1, tables);
        return (double)_seen / tables;
    }
}

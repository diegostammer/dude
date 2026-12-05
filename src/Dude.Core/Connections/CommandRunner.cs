using System.Diagnostics;
using System.Text;
using Dude.Core.Platform;

namespace Dude.Core.Connections;

/// <summary>Result of a finished shell command.</summary>
public sealed record CommandResult(int ExitCode, string Output, string Error)
{
    public bool Succeeded => ExitCode == 0;
}

/// <summary>Runs shell commands (password commands, connection hooks) and starts long-running ones (tunnels).</summary>
public interface ICommandRunner
{
    Task<CommandResult> RunAsync(string command, TimeSpan timeout, CancellationToken cancellationToken = default);

    /// <summary>Starts a command that keeps running; its output lines are reported as they arrive.</summary>
    IRunningCommand Start(string command, Action<string> onOutput);

    /// <summary>
    /// Makes sure the user trusts <paramref name="command"/> before <see cref="Start"/> runs it (see
    /// <see cref="TrustingCommandRunner"/>); throws <see cref="ConnectionException"/> when they do not.
    /// </summary>
    Task ApproveAsync(string command, CancellationToken cancellationToken = default) => Task.CompletedTask;
}

/// <summary>A command left running, such as a port-forwarding process.</summary>
public interface IRunningCommand : IDisposable
{
    bool HasExited { get; }

    int? ExitCode { get; }
}

/// <summary>Runs commands through the platform shell: /bin/sh -c on Unix, cmd.exe /c on Windows.</summary>
public sealed class ShellCommandRunner(IPlatform platform) : ICommandRunner
{
    public async Task<CommandResult> RunAsync(string command, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        using var process = Create(command);
        var output = new StringBuilder();
        var error = new StringBuilder();
        process.OutputDataReceived += (_, e) => Append(output, e.Data);
        process.ErrorDataReceived += (_, e) => Append(error, e.Data);
        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(timeout);
        try
        {
            await process.WaitForExitAsync(limit.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            if (cancellationToken.IsCancellationRequested)
            {
                throw;
            }

            throw new TimeoutException($"The command did not finish within {timeout.TotalSeconds:0} seconds: {command}");
        }

        // WaitForExitAsync also waits for the redirected output to be read to the end.
        return new CommandResult(process.ExitCode, output.ToString().TrimEnd(), error.ToString().TrimEnd());
    }

    public IRunningCommand Start(string command, Action<string> onOutput)
    {
        ArgumentNullException.ThrowIfNull(onOutput);
        var process = Create(command);
        process.OutputDataReceived += (_, e) => Report(onOutput, e.Data);
        process.ErrorDataReceived += (_, e) => Report(onOutput, e.Data);
        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        return new RunningProcess(process);
    }

    private Process Create(string command)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(command);
        var (shell, flag) = Shell(platform.Os);
        var info = new ProcessStartInfo(shell)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        info.ArgumentList.Add(flag);
        info.ArgumentList.Add(command);
        return new Process { StartInfo = info, EnableRaisingEvents = true };
    }

    /// <summary>The shell and its "run this command" flag for an operating system.</summary>
    internal static (string Shell, string Flag) Shell(OsFamily os) => os == OsFamily.Windows ? ("cmd.exe", "/c") : ("/bin/sh", "-c");

    internal static void Append(StringBuilder buffer, string? line)
    {
        if (line is null)
        {
            return;
        }

        lock (buffer)
        {
            buffer.AppendLine(line);
        }
    }

    internal static void Report(Action<string> onOutput, string? line)
    {
        if (line is not null)
        {
            onOutput(line);
        }
    }

    private sealed class RunningProcess(Process process) : IRunningCommand
    {
        public bool HasExited => process.HasExited;

        public int? ExitCode => process.HasExited ? process.ExitCode : null;

        public void Dispose()
        {
            if (!process.HasExited)
            {
                // Bounded wait: an output callback that is still running must not be able to block shutdown.
                process.Kill(entireProcessTree: true);
                process.WaitForExit(5000);
            }

            process.Dispose();
        }
    }
}

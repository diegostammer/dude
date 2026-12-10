using System.Globalization;
using Dude.Tools.Backup;

namespace Dude.Tools.Admin;

/// <summary>Where the server's control commands run: on this computer, or on the server's host through ssh.</summary>
public enum ControlHost
{
    Local,
    Ssh,
}

/// <summary>
/// How to start, stop and check a database server and where its options file is: shell command lines run locally or
/// on the server's host over ssh (key or agent authentication; ssh never prompts).
/// </summary>
public sealed record ServerControlSettings
{
    public ControlHost Host { get; init; }

    public string SshHost { get; init; } = string.Empty;

    public int SshPort { get; init; } = 22;

    public string SshUser { get; init; } = string.Empty;

    /// <summary>Private key file, or empty for the ssh agent and default keys.</summary>
    public string SshKey { get; init; } = string.Empty;

    /// <summary>The known-hosts file ssh checks (and records new keys in); empty leaves ssh's own setting.</summary>
    public string SshKnownHosts { get; init; } = DefaultKnownHosts;

    /// <summary>Accept a host key ssh has not seen and record it in <see cref="SshKnownHosts"/> (a changed key is still refused).</summary>
    public bool SshAcceptNewHostKeys { get; init; }

    public const string DefaultKnownHosts = "~/.ssh/known_hosts";

    public string Start { get; init; } = string.Empty;

    public string Stop { get; init; } = string.Empty;

    /// <summary>Exits with 0 while the server runs.</summary>
    public string Status { get; init; } = string.Empty;

    /// <summary>The options file (my.cnf, my.ini) on the host the commands run on.</summary>
    public string OptionsFile { get; init; } = string.Empty;

    /// <summary>Commands that suit the operating system the server runs on.</summary>
    public static ServerControlSettings DefaultsFor(bool windows) => windows
        ? new()
        {
            Start = "net start MySQL",
            Stop = "net stop MySQL",
            Status = "sc query MySQL | find \"RUNNING\"",
            OptionsFile = @"C:\ProgramData\MySQL\MySQL Server 8.4\my.ini",
        }
        : new()
        {
            Start = "sudo systemctl start mysql",
            Stop = "sudo systemctl stop mysql",
            Status = "systemctl is-active --quiet mysql",
            OptionsFile = "/etc/mysql/my.cnf",
        };

    public IReadOnlyDictionary<string, string> ToDictionary() => new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["host"] = Host.ToString(),
        ["sshHost"] = SshHost,
        ["sshPort"] = SshPort.ToString(CultureInfo.InvariantCulture),
        ["sshUser"] = SshUser,
        ["sshKey"] = SshKey,
        ["sshKnownHosts"] = SshKnownHosts,
        ["sshAcceptNew"] = SshAcceptNewHostKeys ? "true" : "false",
        ["start"] = Start,
        ["stop"] = Stop,
        ["status"] = Status,
        ["optionsFile"] = OptionsFile,
    };

    /// <summary>Settings saved by <see cref="ToDictionary"/>; missing values come from <paramref name="defaults"/>.</summary>
    public static ServerControlSettings FromDictionary(IReadOnlyDictionary<string, string> values, ServerControlSettings defaults)
    {
        ArgumentNullException.ThrowIfNull(values);
        ArgumentNullException.ThrowIfNull(defaults);
        string Text(string key, string fallback) => values.TryGetValue(key, out var value) ? value : fallback;
        return new()
        {
            Host = Enum.TryParse<ControlHost>(Text("host", string.Empty), out var host) ? host : defaults.Host,
            SshHost = Text("sshHost", defaults.SshHost),
            SshPort = int.TryParse(Text("sshPort", string.Empty), NumberStyles.None, CultureInfo.InvariantCulture, out var port) ? port : defaults.SshPort,
            SshUser = Text("sshUser", defaults.SshUser),
            SshKey = Text("sshKey", defaults.SshKey),
            SshKnownHosts = Text("sshKnownHosts", defaults.SshKnownHosts),
            SshAcceptNewHostKeys = bool.TryParse(Text("sshAcceptNew", string.Empty), out var accept) ? accept : defaults.SshAcceptNewHostKeys,
            Start = Text("start", defaults.Start),
            Stop = Text("stop", defaults.Stop),
            Status = Text("status", defaults.Status),
            OptionsFile = Text("optionsFile", defaults.OptionsFile),
        };
    }
}

/// <summary>Turns server control commands and options file reads and writes into processes.</summary>
public static class ServerControl
{
    /// <summary>A command line run by the local shell, or by the remote one over ssh.</summary>
    public static ProcessPlan Command(ServerControlSettings settings, string commandLine, bool windows)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(commandLine);
        return settings.Host == ControlHost.Ssh
            ? Ssh(settings, commandLine)
            : windows ? new ProcessPlan("cmd.exe", ["/c", commandLine]) : new ProcessPlan("/bin/sh", ["-c", commandLine]);
    }

    /// <summary>Reads the options file on the ssh host.</summary>
    public static ProcessPlan ReadRemote(ServerControlSettings settings, string path) => Ssh(settings, "cat -- " + ShellQuote(path));

    /// <summary>Writes the options file on the ssh host from standard input.</summary>
    public static ProcessPlan WriteRemote(ServerControlSettings settings, string path, string text) =>
        Ssh(settings, "cat > " + ShellQuote(path)) with { Input = text.TrimEnd('\n') };

    /// <summary>A POSIX shell word: single quotes, with embedded ones closed, escaped and reopened.</summary>
    public static string ShellQuote(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return "'" + text.Replace("'", "'\\''", StringComparison.Ordinal) + "'";
    }

    private static ProcessPlan Ssh(ServerControlSettings settings, string remote)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (settings.SshHost.Trim().Length == 0)
        {
            throw new InvalidOperationException("The ssh host is empty.");
        }

        var arguments = new List<string> { "-o", "BatchMode=yes", "-p", settings.SshPort.ToString(CultureInfo.InvariantCulture) };
        if (settings.SshKey.Trim().Length > 0)
        {
            arguments.AddRange(["-i", settings.SshKey.Trim()]);
        }

        var knownHosts = settings.SshKnownHosts.Trim();
        if (knownHosts.Length > 0)
        {
            // ssh splits the option's value at spaces (it takes several files): a path with spaces is quoted.
            arguments.AddRange(["-o", "UserKnownHostsFile=" + (knownHosts.Contains(' ', StringComparison.Ordinal) ? $"\"{knownHosts}\"" : knownHosts)]);
        }

        if (settings.SshAcceptNewHostKeys)
        {
            arguments.AddRange(["-o", "StrictHostKeyChecking=accept-new"]);
        }

        arguments.Add(settings.SshUser.Trim().Length > 0 ? $"{settings.SshUser.Trim()}@{settings.SshHost.Trim()}" : settings.SshHost.Trim());
        arguments.Add(remote);
        return new ProcessPlan("ssh", arguments);
    }
}

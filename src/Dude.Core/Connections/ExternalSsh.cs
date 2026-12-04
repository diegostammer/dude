using System.Globalization;
using System.Text;

namespace Dude.Core.Connections;

/// <summary>
/// Builds the command line of an external SSH program that forwards a local port to the database: OpenSSH's
/// <c>ssh -N -L</c> (jump hosts with <c>-J</c>; keys and the agent sign in) or PuTTY's <c>plink -N -L</c> (one hop;
/// password, key or agent). The local port is <c>${localPort}</c>, filled in when the tunnel starts.
/// </summary>
public static class ExternalSsh
{
    /// <param name="ssh">The SSH settings (their <see cref="SshSettings.Client"/> picks the program).</param>
    /// <param name="targetHost">The database host as the last hop sees it.</param>
    /// <param name="targetPort">The database port.</param>
    /// <param name="secret">Password (plink) of hop <c>index</c>, or null.</param>
    /// <param name="home">The user's home folder (for "~" in key paths and ~/.ssh files).</param>
    /// <param name="knownHosts">DUDE's own known-hosts file for new keys, or null to use ssh's default.</param>
    public static TunnelCommand Command(SshSettings ssh, string targetHost, int targetPort, Func<int, string?> secret, string home, string? knownHosts = null)
    {
        ArgumentNullException.ThrowIfNull(ssh);
        ArgumentNullException.ThrowIfNull(secret);
        var hops = ssh.Hops.Where(h => h.Host.Trim().Length > 0).ToList();
        if (hops.Count == 0)
        {
            throw new ConnectionException("The SSH tunnel has no host.");
        }

        var bind = ssh.ExposeToNetwork ? "0.0.0.0" : "127.0.0.1";
        var forward = $"{bind}:${{localPort}}:{targetHost}:{targetPort.ToString(CultureInfo.InvariantCulture)}";
        var last = hops[^1];
        var command = new StringBuilder();
        if (ssh.Client == SshClientKind.Plink)
        {
            if (hops.Count > 1)
            {
                throw new ConnectionException("plink tunnels go through one SSH host; use OpenSSH or DUDE's client for jump hosts.");
            }

            command.Append("plink -batch -ssh -N -L ").Append(Quote(forward)).Append(" -P ").Append(last.Port.ToString(CultureInfo.InvariantCulture));
            if (last.User is { Length: > 0 } user)
            {
                command.Append(" -l ").Append(Quote(user));
            }

            if (last.Auth == SshAuth.Password && secret(0) is { } password)
            {
                command.Append(" -pw ").Append(Quote(password));
            }

            if (last.Auth == SshAuth.KeyFile && last.KeyFile is { Length: > 0 } key)
            {
                command.Append(" -i ").Append(Quote(Home(key, home)));
            }

            if (last.HostKeyFingerprint is { Length: > 0 } fingerprint)
            {
                command.Append(" -hostkey ").Append(Quote(fingerprint));
            }

            return Done(command.Append(' ').Append(Quote(last.Host)), ssh);
        }

        command.Append("ssh -N -T -o ExitOnForwardFailure=yes -o BatchMode=yes -o StrictHostKeyChecking=accept-new")
            .Append(" -o ConnectTimeout=").Append(ssh.TimeoutSeconds.ToString(CultureInfo.InvariantCulture));
        if (ssh.KeepAliveSeconds > 0)
        {
            command.Append(" -o ServerAliveInterval=").Append(ssh.KeepAliveSeconds.ToString(CultureInfo.InvariantCulture));
        }

        if (!ssh.UseSshConfig)
        {
            command.Append(" -F none");
        }

        if (knownHosts is not null)
        {
            command.Append(" -o ").Append(Quote($"UserKnownHostsFile={knownHosts} {Path.Combine(home, ".ssh", "known_hosts")}"));
        }

        command.Append(" -L ").Append(Quote(forward)).Append(" -p ").Append(last.Port.ToString(CultureInfo.InvariantCulture));
        if (last.Auth == SshAuth.KeyFile && last.KeyFile is { Length: > 0 } file)
        {
            command.Append(" -o IdentitiesOnly=yes -i ").Append(Quote(Home(file, home)));
        }

        if (hops.Count > 1)
        {
            command.Append(" -J ").Append(Quote(string.Join(',', hops.Take(hops.Count - 1).Select(Target))));
        }

        return Done(command.Append(' ').Append(Quote((last.User is { Length: > 0 } login ? login + "@" : string.Empty) + last.Host)), ssh);
    }

    private static TunnelCommand Done(StringBuilder command, SshSettings ssh) => new()
    {
        Enabled = true,
        Command = command.ToString(),
        StartTimeoutSeconds = Math.Max(ssh.TimeoutSeconds, 5) * 2,
    };

    private static string Target(SshHop hop) =>
        (hop.User is { Length: > 0 } user ? user + "@" : string.Empty) + hop.Host + (hop.Port == 22 ? string.Empty : ":" + hop.Port.ToString(CultureInfo.InvariantCulture));

    private static string Home(string path, string home) => path.StartsWith('~') ? home + path[1..] : path;

    /// <summary>Quotes an argument for the shell when it holds spaces or shell characters.</summary>
    public static string Quote(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return value.Length > 0 && value.All(c => char.IsAsciiLetterOrDigit(c) || "-_.,:/@=+%~${}".Contains(c))
            ? value
            : "\"" + value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";
    }
}

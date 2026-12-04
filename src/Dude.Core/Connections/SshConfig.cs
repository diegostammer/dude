using System.Globalization;
using System.Text.RegularExpressions;

namespace Dude.Core.Connections;

/// <summary>What ~/.ssh/config says about one host alias.</summary>
public sealed record SshHostConfig
{
    public string? HostName { get; init; }

    public int? Port { get; init; }

    public string? User { get; init; }

    public IReadOnlyList<string> IdentityFiles { get; init; } = [];

    /// <summary>ProxyJump hops, in order ("[user@]host[:port]" each).</summary>
    public IReadOnlyList<string> ProxyJump { get; init; } = [];

    public int? ServerAliveInterval { get; init; }
}

/// <summary>
/// A reader for OpenSSH client configuration: Host blocks with wildcards (*, ?) and negations (!), the first value
/// of each option wins, Include is followed. Supports the options a database tunnel needs.
/// </summary>
public sealed partial class SshConfig
{
    private readonly List<(string[] Patterns, Dictionary<string, List<string>> Options)> _blocks = [];

    public SshConfig(string text, Func<string, string?>? readInclude = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        Parse(text, readInclude, depth: 0);
    }

    /// <summary>Reads ~/.ssh/config, or returns an empty configuration when it does not exist.</summary>
    public static SshConfig Load(string homeDirectory)
    {
        var sshDirectory = Path.Combine(homeDirectory, ".ssh");
        var file = Path.Combine(sshDirectory, "config");
        string? Read(string path)
        {
            var full = path.StartsWith('~') ? homeDirectory + path[1..] : Path.IsPathRooted(path) ? path : Path.Combine(sshDirectory, path);
            return File.Exists(full) ? File.ReadAllText(full) : null;
        }

        return new SshConfig(File.Exists(file) ? File.ReadAllText(file) : string.Empty, Read);
    }

    /// <summary>Host aliases named in the file (patterns without wildcards), to suggest while typing an SSH host.</summary>
    public IReadOnlyList<string> Hosts => [.. _blocks.SelectMany(b => b.Patterns)
        .Where(p => p.IndexOfAny(['*', '?', '!', '\u0000']) < 0)
        .Distinct(StringComparer.OrdinalIgnoreCase)];

    /// <summary>The effective settings for <paramref name="alias"/>.</summary>
    public SshHostConfig Resolve(string alias)
    {
        ArgumentNullException.ThrowIfNull(alias);
        var options = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (patterns, blockOptions) in _blocks)
        {
            if (!Matches(patterns, alias))
            {
                continue;
            }

            foreach (var (key, values) in blockOptions)
            {
                // IdentityFile accumulates; everything else keeps the first value seen.
                if (key.Equals("IdentityFile", StringComparison.OrdinalIgnoreCase))
                {
                    if (!options.TryGetValue(key, out var files))
                    {
                        options[key] = files = [];
                    }

                    files.AddRange(values);
                }
                else
                {
                    options.TryAdd(key, values);
                }
            }
        }

        string? First(string key) => options.TryGetValue(key, out var v) ? v[0] : null;
        var jump = First("ProxyJump");
        return new SshHostConfig
        {
            HostName = First("HostName")?.Replace("%h", alias, StringComparison.Ordinal),
            Port = First("Port") is { } port ? int.Parse(port, CultureInfo.InvariantCulture) : null,
            User = First("User"),
            IdentityFiles = options.TryGetValue("IdentityFile", out var identities) ? identities : [],
            ProxyJump = jump is null || jump.Equals("none", StringComparison.OrdinalIgnoreCase) ? [] : jump.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
            ServerAliveInterval = First("ServerAliveInterval") is { } alive ? int.Parse(alive, CultureInfo.InvariantCulture) : null,
        };
    }

    /// <summary>Parses "[user@]host[:port]" as used by ProxyJump.</summary>
    public static SshHop ParseJump(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var at = text.IndexOf('@', StringComparison.Ordinal);
        var user = at < 0 ? null : text[..at];
        var rest = at < 0 ? text : text[(at + 1)..];
        var colon = rest.LastIndexOf(':');
        return colon < 0
            ? new SshHop { Host = rest, User = user }
            : new SshHop { Host = rest[..colon], Port = int.Parse(rest[(colon + 1)..], CultureInfo.InvariantCulture), User = user };
    }

    private void Parse(string text, Func<string, string?>? readInclude, int depth)
    {
        var current = (Patterns: new[] { "*" }, Options: new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase));
        _blocks.Add(current);
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#'))
            {
                continue;
            }

            var match = OptionLine().Match(line);
            if (!match.Success)
            {
                continue;
            }

            var key = match.Groups[1].Value;
            var value = match.Groups[2].Value.Trim().Trim('"');
            if (key.Equals("Host", StringComparison.OrdinalIgnoreCase))
            {
                current = (value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries), new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase));
                _blocks.Add(current);
            }
            else if (key.Equals("Match", StringComparison.OrdinalIgnoreCase))
            {
                // Match blocks need runtime conditions DUDE does not evaluate; skip their options.
                current = (["\u0000never"], new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase));
                _blocks.Add(current);
            }
            else if (key.Equals("Include", StringComparison.OrdinalIgnoreCase))
            {
                if (depth < 8 && readInclude?.Invoke(value) is { } included)
                {
                    Parse(included, readInclude, depth + 1);
                    current = (current.Patterns, new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase));
                    _blocks.Add(current);
                }
            }
            else
            {
                if (!current.Options.TryGetValue(key, out var values))
                {
                    current.Options[key] = values = [];
                }

                values.Add(value);
            }
        }
    }

    private static bool Matches(string[] patterns, string alias)
    {
        var matched = false;
        foreach (var pattern in patterns)
        {
            var negated = pattern.StartsWith('!');
            var regex = "^" + Regex.Escape(negated ? pattern[1..] : pattern).Replace("\\*", ".*", StringComparison.Ordinal).Replace("\\?", ".", StringComparison.Ordinal) + "$";
            if (Regex.IsMatch(alias, regex, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            {
                if (negated)
                {
                    return false;
                }

                matched = true;
            }
        }

        return matched;
    }

    [GeneratedRegex(@"^(\S+?)\s*(?:=|\s)\s*(.*)$")]
    private static partial Regex OptionLine();
}

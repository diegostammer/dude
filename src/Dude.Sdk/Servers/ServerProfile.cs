using System.Globalization;
using System.Text.RegularExpressions;

namespace Dude.Sdk.Servers;

/// <summary>
/// What a session found out about its server: product, flavour (e.g. "Aurora", "TimescaleDB"), version and the
/// features it probed. Drivers choose queries and the UI hides commands from this, instead of failing on old servers.
/// </summary>
public sealed partial record ServerProfile
{
    /// <summary>Engine product, e.g. "PostgreSQL".</summary>
    public required string Product { get; init; }

    /// <summary>Numeric version; unknown parts are zero.</summary>
    public required Version Version { get; init; }

    /// <summary>Version text exactly as the server reports it.</summary>
    public string VersionText { get; init; } = string.Empty;

    /// <summary>Compatible product or managed service running the protocol, when detected (e.g. "CockroachDB", "Amazon Aurora").</summary>
    public string? Flavor { get; init; }

    public string? Edition { get; init; }

    /// <summary>Features the driver probed and found, by name (e.g. "procedures", "generated-columns").</summary>
    public IReadOnlySet<string> Features { get; init; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>Server settings worth showing (encoding, time zone, …).</summary>
    public IReadOnlyDictionary<string, string> Settings { get; init; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    public bool Supports(string feature) => Features.Contains(feature);

    /// <summary>True when the server version is at least <paramref name="major"/>.<paramref name="minor"/>.</summary>
    public bool AtLeast(int major, int minor = 0) => Version >= new Version(major, minor);

    /// <summary>"PostgreSQL 17.2 (TimescaleDB)" style label.</summary>
    public string DisplayName => $"{Product} {VersionText}{(Flavor is null ? "" : $" ({Flavor})")}".Trim();

    /// <summary>
    /// Reads the first dotted number in <paramref name="text"/> ("PostgreSQL 9.6.24 on x86_64", "17beta2", "8.0.2").
    /// Missing parts become zero; no number gives 0.0.
    /// </summary>
    public static Version ParseVersion(string? text)
    {
        var match = text is null ? Match.Empty : VersionPattern().Match(text);
        if (!match.Success)
        {
            return new Version(0, 0);
        }

        var parts = match.Value.Split('.').Take(4).Select(p => int.Parse(p, CultureInfo.InvariantCulture)).ToArray();
        return parts.Length switch
        {
            1 => new Version(parts[0], 0),
            2 => new Version(parts[0], parts[1]),
            3 => new Version(parts[0], parts[1], parts[2]),
            _ => new Version(parts[0], parts[1], parts[2], parts[3]),
        };
    }

    [GeneratedRegex(@"\d{1,9}(\.\d{1,9}){0,3}")]
    private static partial Regex VersionPattern();
}

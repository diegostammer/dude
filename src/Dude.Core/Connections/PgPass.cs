using System.Text;
using Dude.Core.Platform;

namespace Dude.Core.Connections;

/// <summary>
/// PostgreSQL's password file: lines of <c>hostname:port:database:username:password</c>, where <c>*</c> matches
/// anything, <c>\:</c> and <c>\\</c> escape, and the first matching line wins (as libpq reads it).
/// </summary>
public sealed class PgPass
{
    private readonly List<string[]> _entries = [];

    public PgPass(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.Length == 0 || line.StartsWith('#'))
            {
                continue;
            }

            var fields = Split(line);
            if (fields.Count == 5)
            {
                _entries.Add([.. fields]);
            }
        }
    }

    public int Count => _entries.Count;

    /// <summary>The password for a connection, or null when no line matches.</summary>
    public string? Find(string host, int port, string database, string user) =>
        _entries.FirstOrDefault(e =>
            Matches(e[0], host) && Matches(e[1], port.ToString(System.Globalization.CultureInfo.InvariantCulture)) && Matches(e[2], database) && Matches(e[3], user))?[4];

    /// <summary>The password file libpq would read: PGPASSFILE, else ~/.pgpass, else %APPDATA%\postgresql\pgpass.conf on Windows.</summary>
    public static string DefaultPath(IPlatform platform)
    {
        ArgumentNullException.ThrowIfNull(platform);
        if (platform.GetEnvironmentVariable("PGPASSFILE") is { Length: > 0 } explicitPath)
        {
            return explicitPath;
        }

        return platform.Os == OsFamily.Windows
            ? Path.Combine(platform.GetEnvironmentVariable("APPDATA") ?? platform.HomeDirectory, "postgresql", "pgpass.conf")
            : Path.Combine(platform.HomeDirectory, ".pgpass");
    }

    public static PgPass? Load(string path) => File.Exists(path) ? new PgPass(File.ReadAllText(path)) : null;

    // "localhost" in the file also matches a Unix socket connection, as in libpq.
    private static bool Matches(string pattern, string value) => pattern == "*" || pattern == value || (pattern == "localhost" && value.StartsWith('/'));

    private static List<string> Split(string line)
    {
        var fields = new List<string>();
        var current = new StringBuilder();
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (c == '\\' && i + 1 < line.Length)
            {
                current.Append(line[++i]);
            }
            else if (c == ':' && fields.Count < 4)
            {
                fields.Add(current.ToString());
                current.Clear();
            }
            else
            {
                current.Append(c);
            }
        }

        fields.Add(current.ToString());
        return fields;
    }
}

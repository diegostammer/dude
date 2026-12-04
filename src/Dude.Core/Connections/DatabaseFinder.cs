using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dude.Sdk.Connections;

namespace Dude.Core.Connections;

/// <summary>A database found in a project's files or in another tool's connection list, ready to become a data source.</summary>
/// <param name="Source">The data source to create (its name, folder and server fields filled in).</param>
/// <param name="Origin">Where it was found: a file name, with the service or entry inside it.</param>
/// <param name="Password">A password written next to it, saved in the secret store when the data source is added.</param>
public sealed record FoundDatabase(DataSource Source, string Origin, string? Password = null);

/// <summary>
/// Finds PostgreSQL databases: in a project folder (.env files, Docker Compose services, appsettings.json connection
/// strings, Spring application.properties) and in the connection lists of other tools (pgAdmin's servers.json,
/// DBeaver's data-sources.json).
/// </summary>
public static class DatabaseFinder
{
    private static readonly HashSet<string> SkippedFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", ".hg", ".svn", "node_modules", "bin", "obj", ".venv", "venv", "target", "dist", "build", ".idea", ".vs",
    };

    /// <summary>Scans <paramref name="folder"/> and its sub-folders (four levels deep) for database settings.</summary>
    public static IReadOnlyList<FoundDatabase> Scan(string folder, DriverRegistry drivers)
    {
        ArgumentNullException.ThrowIfNull(folder);
        ArgumentNullException.ThrowIfNull(drivers);
        var found = new List<FoundDatabase>();
        Walk(folder, folder, 0, drivers, found);
        return found;
    }

    private static void Walk(string root, string folder, int depth, DriverRegistry drivers, List<FoundDatabase> found)
    {
        foreach (var file in Directory.EnumerateFiles(folder).Order(StringComparer.Ordinal))
        {
            found.AddRange(Read(file, drivers, Path.GetRelativePath(root, file)));
        }

        if (depth < 4)
        {
            foreach (var sub in Directory.EnumerateDirectories(folder).Where(d => !SkippedFolders.Contains(Path.GetFileName(d))).Order(StringComparer.Ordinal))
            {
                Walk(root, sub, depth + 1, drivers, found);
            }
        }
    }

    /// <summary>The databases one file describes (any supported kind of file; others give nothing).</summary>
    public static IReadOnlyList<FoundDatabase> Read(string file, DriverRegistry drivers, string? origin = null)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(drivers);
        origin ??= Path.GetFileName(file);
        var name = Path.GetFileName(file).ToLowerInvariant();
        try
        {
            return name switch
            {
                _ when name == ".env" || name.StartsWith(".env.", StringComparison.Ordinal) => FromEnv(File.ReadAllLines(file), origin, drivers),
                _ when IsCompose(name) => FromCompose(File.ReadAllLines(file), origin),
                _ when name.StartsWith("appsettings", StringComparison.Ordinal) && name.EndsWith(".json", StringComparison.Ordinal) => FromAppSettings(File.ReadAllText(file), origin, drivers),
                _ when name.StartsWith("application", StringComparison.Ordinal) && name.EndsWith(".properties", StringComparison.Ordinal) => FromSpring(File.ReadAllLines(file), origin, drivers),
                "servers.json" => FromPgAdmin(File.ReadAllText(file), origin),
                "data-sources.json" => FromDbeaver(File.ReadAllText(file), origin, drivers),
                _ => [],
            };
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return []; // a file that cannot be read is skipped, like one that names no database
        }
    }

    private static bool IsCompose(string name) =>
        (name.StartsWith("docker-compose", StringComparison.Ordinal) || name.StartsWith("compose", StringComparison.Ordinal))
        && (name.EndsWith(".yml", StringComparison.Ordinal) || name.EndsWith(".yaml", StringComparison.Ordinal));

    /// <summary>A JSON property as text (numbers too), or null.</summary>
    private static string? Text(JsonObject node, string key) => node[key]?.ToString();

    private static Dictionary<string, string> KeyValues(IEnumerable<string> lines, char separator) =>
        lines.Select(l => l.Trim())
            .Where(l => l.Length > 0 && !l.StartsWith('#'))
            .Select(l => (l.StartsWith("export ", StringComparison.Ordinal) ? l[7..] : l).Split(separator, 2))
            .Where(p => p.Length == 2)
            .GroupBy(p => p[0].Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => Unquote(g.Last()[1].Trim()), StringComparer.OrdinalIgnoreCase);

    private static string Unquote(string value) => value.Length >= 2 && (value[0] == '"' || value[0] == '\'') && value[^1] == value[0] ? value[1..^1] : value;

    /// <summary>A URL (postgresql://, jdbc:postgresql:) as a found database, or null when no driver reads it.</summary>
    private static FoundDatabase? FromUrl(string url, string name, string origin, DriverRegistry drivers, string? user = null, string? password = null)
    {
        if (drivers.ForUrl(url) is not { } driver)
        {
            return null;
        }

        try
        {
            var settings = driver.ParseUrl(url);
            return new FoundDatabase(Make(name, settings.DriverId, settings.Host, settings.Port, settings.Database, user ?? settings.User, settings.Tls.Mode), origin, password ?? settings.Password);
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private static DataSource Make(string name, string driver, string? host, int? port, string? database, string? user, TlsMode tls = TlsMode.Prefer, string folder = "") => new()
    {
        Name = name,
        DriverId = driver,
        Folder = folder,
        Host = string.IsNullOrWhiteSpace(host) ? "localhost" : host,
        Port = port,
        Database = database,
        User = user,
        Tls = new TlsSettings { Mode = tls },
    };

    private static int? Port(string? text) => int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var port) ? port : null;

    private static IReadOnlyList<FoundDatabase> FromEnv(IEnumerable<string> lines, string origin, DriverRegistry drivers)
    {
        var values = KeyValues(lines, '=');
        var found = values.Where(v => v.Key.EndsWith("DATABASE_URL", StringComparison.OrdinalIgnoreCase))
            .Select(v => FromUrl(v.Value, v.Key, origin, drivers))
            .OfType<FoundDatabase>()
            .ToList();
        if (values.TryGetValue("PGHOST", out var host) || values.ContainsKey("PGDATABASE"))
        {
            found.Add(new FoundDatabase(
                Make("PGHOST", "postgresql", host, Port(values.GetValueOrDefault("PGPORT")), values.GetValueOrDefault("PGDATABASE"), values.GetValueOrDefault("PGUSER")),
                origin, values.GetValueOrDefault("PGPASSWORD")));
        }

        return found;
    }

    private static IReadOnlyList<FoundDatabase> FromSpring(IEnumerable<string> lines, string origin, DriverRegistry drivers)
    {
        var values = KeyValues(lines, '=');
        return values.TryGetValue("spring.datasource.url", out var url)
            && FromUrl(url, "spring.datasource", origin, drivers, values.GetValueOrDefault("spring.datasource.username"), values.GetValueOrDefault("spring.datasource.password")) is { } found
            ? [found]
            : [];
    }

    private static IReadOnlyList<FoundDatabase> FromAppSettings(string json, string origin, DriverRegistry drivers)
    {
        var found = new List<FoundDatabase>();
        var strings = JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true })?["ConnectionStrings"] as JsonObject;
        foreach (var (name, value) in strings ?? [])
        {
            var text = value?.GetValue<string>() ?? string.Empty;
            if (drivers.ForUrl(text) is not null)
            {
                found.AddRange(new[] { FromUrl(text, name, origin, drivers) }.OfType<FoundDatabase>());
                continue;
            }

            // Npgsql style: Host=…;Port=…;Database=…;Username=…;Password=…
            var pairs = KeyValues(text.Split(';'), '=');
            if (pairs.TryGetValue("Host", out var host) || pairs.TryGetValue("Server", out host))
            {
                var database = pairs.GetValueOrDefault("Database") ?? pairs.GetValueOrDefault("Initial Catalog");
                var user = pairs.GetValueOrDefault("Username") ?? pairs.GetValueOrDefault("User ID") ?? pairs.GetValueOrDefault("User");
                found.Add(new FoundDatabase(Make(name, "postgresql", host, Port(pairs.GetValueOrDefault("Port")), database, user), origin, pairs.GetValueOrDefault("Password")));
            }
        }

        return found;
    }

    /// <summary>
    /// PostgreSQL services of a Docker Compose file: the image names postgres (or a product built on it), the published
    /// port leads to 5432, and POSTGRES_USER, POSTGRES_PASSWORD and POSTGRES_DB give the login.
    /// </summary>
    private static IReadOnlyList<FoundDatabase> FromCompose(IReadOnlyList<string> lines, string origin)
    {
        var found = new List<FoundDatabase>();
        var inServices = false;
        string? service = null;
        string? section = null;
        var sectionIndent = 0;
        var image = string.Empty;
        int? port = null;
        var environment = new Dictionary<string, string>(StringComparer.Ordinal);

        void Flush()
        {
            if (service is not null && (image.Contains("postgres", StringComparison.OrdinalIgnoreCase) || image.Contains("timescale", StringComparison.OrdinalIgnoreCase)))
            {
                var user = environment.GetValueOrDefault("POSTGRES_USER") ?? "postgres";
                found.Add(new FoundDatabase(
                    Make(service, "postgresql", "localhost", port ?? 5432, environment.GetValueOrDefault("POSTGRES_DB") ?? user, user),
                    $"{origin} ({service})", environment.GetValueOrDefault("POSTGRES_PASSWORD")));
            }

            (image, port, section) = (string.Empty, null, null);
            environment.Clear();
        }

        foreach (var raw in lines)
        {
            if (raw.Trim().Length == 0 || raw.TrimStart().StartsWith('#'))
            {
                continue;
            }

            var indent = raw.Length - raw.TrimStart().Length;
            var line = raw.Trim();
            if (indent == 0)
            {
                Flush();
                service = null;
                inServices = line == "services:";
                continue;
            }

            if (!inServices)
            {
                continue;
            }

            if (indent <= 2 && line.EndsWith(':'))
            {
                Flush();
                service = line[..^1].Trim('"', '\'');
                continue;
            }

            if (section is not null && indent <= sectionIndent)
            {
                section = null; // the next property of the service ends the list
            }

            if (line.StartsWith("image:", StringComparison.Ordinal))
            {
                image = Unquote(line[6..].Trim());
            }
            else if (line is "ports:" or "environment:")
            {
                section = line[..^1];
                sectionIndent = indent;
            }
            else if (section == "ports" && line.StartsWith('-'))
            {
                // "5433:5432", "127.0.0.1:5433:5432" or "5433:5432/tcp": the host port before the container's 5432.
                var mapping = Unquote(line[1..].Trim()).Split('/')[0].Split(':');
                if (mapping.Length >= 2 && mapping[^1] == "5432")
                {
                    port = Port(mapping[^2]);
                }
            }
            else if (section == "environment")
            {
                var entry = Unquote(line.StartsWith('-') ? line[1..].Trim() : line);
                var split = entry.IndexOfAny(['=', ':']);
                if (split > 0)
                {
                    environment[entry[..split].Trim()] = Unquote(entry[(split + 1)..].Trim());
                }
            }
        }

        Flush();
        return found;
    }

    /// <summary>pgAdmin's export: {"Servers": {"1": {"Name", "Group", "Host", "Port", "MaintenanceDB", "Username", "SSLMode"}}}.</summary>
    private static IReadOnlyList<FoundDatabase> FromPgAdmin(string json, string origin)
    {
        var found = new List<FoundDatabase>();
        foreach (var server in (JsonNode.Parse(json)?["Servers"] as JsonObject ?? []).Select(p => p.Value).OfType<JsonObject>())
        {
            var name = Text(server, "Name") ?? "pgAdmin";
            var tls = Enum.TryParse<TlsMode>(Text(server, "SSLMode")?.Replace("-", string.Empty, StringComparison.Ordinal), ignoreCase: true, out var mode) ? mode : TlsMode.Prefer;
            found.Add(new FoundDatabase(
                Make(name, "postgresql", Text(server, "Host"), Port(Text(server, "Port")), Text(server, "MaintenanceDB"), Text(server, "Username"), tls, Text(server, "Group") ?? string.Empty),
                $"{origin} ({name})"));
        }

        return found;
    }

    /// <summary>DBeaver's data-sources.json: PostgreSQL-family connections with their folder, host, port, database and user.</summary>
    private static IReadOnlyList<FoundDatabase> FromDbeaver(string json, string origin, DriverRegistry drivers)
    {
        var found = new List<FoundDatabase>();
        foreach (var connection in (JsonNode.Parse(json)?["connections"] as JsonObject ?? []).Select(p => p.Value).OfType<JsonObject>())
        {
            var configuration = connection["configuration"] as JsonObject ?? [];
            var url = Text(configuration, "url") ?? string.Empty;
            if (!(Text(connection, "provider") ?? string.Empty).Contains("postgre", StringComparison.OrdinalIgnoreCase) && drivers.ForUrl(url) is null)
            {
                continue; // another engine
            }

            var name = Text(connection, "name") ?? "DBeaver";
            var source = Make(name, "postgresql", Text(configuration, "host"), Port(Text(configuration, "port")), Text(configuration, "database"), Text(configuration, "user"),
                folder: Text(connection, "folder") ?? string.Empty);
            found.Add(new FoundDatabase(source, $"{origin} ({name})"));
        }

        return found;
    }
}

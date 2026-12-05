using System.Text.Json;
using Dude.App.ViewModels;
using Dude.Core.Connections;

namespace Dude.App.Services;

/// <summary>An entry of the server's help: a category or a topic.</summary>
public sealed record HelpEntry(string Name, bool IsCategory);

/// <summary>
/// What the server's help says for a search: one topic (its description and example), or a list of matching topics and
/// categories, or nothing.
/// </summary>
public sealed record HelpPage(string Search, string? Topic, string Description, string Example, IReadOnlyList<HelpEntry> Entries)
{
    public bool IsTopic => Topic is not null;

    public bool HasEntries => Entries.Count > 0;

    public bool IsEmpty => !IsTopic && !HasEntries;

    /// <summary>A page read from the result of <c>HELP 'search'</c>, whatever its shape.</summary>
    public static HelpPage From(string search, TextTable table)
    {
        ArgumentNullException.ThrowIfNull(table);
        var columns = table.Columns.Select(c => c.ToLowerInvariant()).ToList();
        if (columns.Contains("description"))
        {
            var row = table.Rows.Count > 0 ? table.Rows[0] : ["", "", ""];
            return new HelpPage(search, row[0], row[columns.IndexOf("description")].TrimEnd(), row[columns.IndexOf("example")].TrimEnd(), []);
        }

        // (name, is_it_category) or (source_category_name, name, is_it_category).
        var name = columns.IndexOf("name");
        var category = columns.IndexOf("is_it_category");
        var entries = name < 0 || category < 0
            ? []
            : table.Rows.Select(r => new HelpEntry(r[name], string.Equals(r[category], "Y", StringComparison.OrdinalIgnoreCase))).ToList();
        return new HelpPage(search, null, string.Empty, string.Empty, entries);
    }
}

/// <summary>
/// The reference help of MySQL and MariaDB servers (their HELP statement, read from the mysql.help_* tables). Each answer is
/// kept on disk per product and version, so the help of a server matches its version and also works offline.
/// </summary>
public sealed class ServerHelp(AppServices services)
{
    /// <summary>Whether the data source's server has a HELP statement.</summary>
    public static bool Supports(DataSource source) => source?.DriverId == "mysql";

    /// <summary>The folder of the help kept for a server product and version.</summary>
    public string CacheFolder(string product, Version version) =>
        Path.Combine(services.Paths.Data, "help", $"{product}-{version}".ToLowerInvariant());

    /// <summary>
    /// The help for <paramref name="search"/> on the server of <paramref name="source"/> (its product and version when
    /// known): from the copy kept for that version, else from the server (and kept).
    /// </summary>
    public async Task<HelpPage> LookUpAsync(DataSource source, string? product, Version? version, string search, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(search);
        var key = search.Trim().ToLowerInvariant();
        if (product is not null && version is not null && Load(product, version, key) is { } kept)
        {
            return HelpPage.From(search, kept);
        }

        await using var connection = await services.Connections.OpenAsync(source, services.DataSources, cancellationToken: cancellationToken, role: SessionRole.Introspection)
            .ConfigureAwait(true);
        var table = await MySqlQueries.TableAsync(connection.Session, "HELP " + Dude.Drivers.MySql.MySqlDialect.Instance.StringLiteral(search.Trim()), cancellationToken).ConfigureAwait(true);
        Save(connection.Session.Server.Product, connection.Session.Server.Version, key, table);

        return HelpPage.From(search, table);
    }

    private string FileOf(string product, Version version, string key) =>
        Path.Combine(CacheFolder(product, version), Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.UTF8.GetBytes(key))) + ".json");

    private TextTable? Load(string product, Version version, string key)
    {
        var file = FileOf(product, version, key);
        if (!File.Exists(file))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<TextTable>(File.ReadAllText(file));
        }
        catch (JsonException)
        {
            return null; // a damaged copy: ask the server again
        }
    }

    private void Save(string product, Version version, string key, TextTable table)
    {
        var file = FileOf(product, version, key);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, JsonSerializer.Serialize(table));
    }
}

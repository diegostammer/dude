using Dude.App.ViewModels;
using Dude.Core.Connections;
using Dude.Drivers.MySql;
using Dude.Sql.Editing;

namespace Dude.App.Services;

/// <summary>A snippet kept on a server for everyone who uses it: its row id and the template.</summary>
public sealed record SharedSnippet(long Id, SqlTemplate Template);

/// <summary>
/// Snippets shared through a MySQL or MariaDB server: kept in a table of a schema whose name starts with a dot, which the
/// Database Explorer treats as a system schema and hides. Everyone who connects to the server sees and edits the same list.
/// </summary>
public sealed class ServerSnippets(AppServices services)
{
    /// <summary>The hidden schema that holds the shared snippets.</summary>
    public const string Schema = ".dude";

    public const string Table = "snippets";

    private static readonly string Qualified = $"{MySqlDialect.Instance.Quote(Schema)}.{MySqlDialect.Instance.Quote(Table)}";

    /// <summary>Whether the data source's server can keep shared snippets.</summary>
    public static bool Supports(DataSource source) => source?.DriverId == "mysql";

    /// <summary>The snippets shared on the server of <paramref name="source"/>; none when nobody has shared one yet.</summary>
    public async Task<IReadOnlyList<SharedSnippet>> ListAsync(DataSource source, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(source, cancellationToken).ConfigureAwait(true);
        var exists = await MySqlQueries.TableAsync(connection.Session,
            $"SELECT count(*) FROM information_schema.TABLES WHERE TABLE_SCHEMA = {Literal(Schema)} AND TABLE_NAME = {Literal(Table)}", cancellationToken).ConfigureAwait(true);
        if (exists.Rows[0][0] == "0")
        {
            return [];
        }

        var table = await MySqlQueries.TableAsync(connection.Session, $"SELECT id, name, description, body, dialect FROM {Qualified} ORDER BY name, id", cancellationToken)
            .ConfigureAwait(true);
        return [.. table.Rows.Select(r => new SharedSnippet(long.Parse(r[0], System.Globalization.CultureInfo.InvariantCulture), new SqlTemplate(r[1], r[2], r[3])
        {
            Dialect = r[4].Length == 0 ? null : r[4],
        }))];
    }

    /// <summary>Shares a snippet on the server (creating the hidden schema and table the first time).</summary>
    public async Task AddAsync(DataSource source, SqlTemplate template, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(template);
        await using var connection = await OpenAsync(source, cancellationToken).ConfigureAwait(true);
        await MySqlQueries.TableAsync(connection.Session, $"CREATE DATABASE IF NOT EXISTS {MySqlDialect.Instance.Quote(Schema)}", cancellationToken).ConfigureAwait(true);
        await MySqlQueries.TableAsync(connection.Session, $"""
            CREATE TABLE IF NOT EXISTS {Qualified} (
                id BIGINT AUTO_INCREMENT PRIMARY KEY,
                name VARCHAR(128) NOT NULL,
                description VARCHAR(512) NOT NULL DEFAULT '',
                body TEXT NOT NULL,
                dialect VARCHAR(32) NULL,
                changed_by VARCHAR(288) NOT NULL DEFAULT '',
                changed_at TIMESTAMP NOT NULL DEFAULT CURRENT_TIMESTAMP
            ) DEFAULT CHARSET = utf8mb4
            """, cancellationToken).ConfigureAwait(true);
        await MySqlQueries.TableAsync(connection.Session,
            $"INSERT INTO {Qualified} (name, description, body, dialect, changed_by) VALUES ({Literal(template.Name)}, {Literal(template.Description)}, {Literal(template.Body)}, {Literal(template.Dialect)}, CURRENT_USER())",
            cancellationToken).ConfigureAwait(true);
    }

    /// <summary>Changes a shared snippet: its name, description and body.</summary>
    public async Task UpdateAsync(DataSource source, long id, SqlTemplate template, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(template);
        await using var connection = await OpenAsync(source, cancellationToken).ConfigureAwait(true);
        await MySqlQueries.TableAsync(connection.Session,
            $"UPDATE {Qualified} SET name = {Literal(template.Name)}, description = {Literal(template.Description)}, body = {Literal(template.Body)}, changed_by = CURRENT_USER(), changed_at = CURRENT_TIMESTAMP WHERE id = {id}",
            cancellationToken).ConfigureAwait(true);
    }

    /// <summary>Removes a shared snippet for everyone.</summary>
    public async Task DeleteAsync(DataSource source, long id, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(source, cancellationToken).ConfigureAwait(true);
        await MySqlQueries.TableAsync(connection.Session, $"DELETE FROM {Qualified} WHERE id = {id}", cancellationToken).ConfigureAwait(true);
    }

    private Task<Connection> OpenAsync(DataSource source, CancellationToken cancellationToken) =>
        services.Connections.OpenAsync(source, services.DataSources, cancellationToken: cancellationToken, role: SessionRole.Introspection);

    private static string Literal(string? value) => value is null ? "NULL" : MySqlDialect.Instance.StringLiteral(value);
}

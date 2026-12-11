using System.Text.Json.Nodes;

namespace Dude.Core.CloudServices;

/// <summary>What a Fabric or Power BI item in the Azure explorer is.</summary>
public enum FabricItemKind
{
    SqlDatabase,
    Warehouse,
    SqlEndpoint,
    Datamart,
}

/// <summary>A Fabric workspace (or a Power BI workspace, for datamarts).</summary>
public sealed record FabricWorkspace(string Id, string Name)
{
    public override string ToString() => Name;
}

/// <summary>A SQL item of a workspace and its TDS endpoint (host and database).</summary>
public sealed record FabricItem(FabricItemKind Kind, string WorkspaceId, string Id, string Name)
{
    public string? Host { get; init; }

    public string? Database { get; init; }

    public bool CanConnect => Host is { Length: > 0 };
}

/// <summary>
/// The Microsoft Fabric REST API: workspaces, their SQL databases, warehouses and SQL analytics endpoints, and creating
/// and deleting SQL databases (a long-running operation polled until the database exists).
/// </summary>
public sealed class FabricClient(CloudRest rest)
{
    public async Task<IReadOnlyList<FabricWorkspace>> WorkspacesAsync(CancellationToken cancellationToken = default) =>
        [.. (await rest.ListAsync("v1/workspaces", cancellationToken).ConfigureAwait(false)).Select(w => new FabricWorkspace((string)w["id"]!, (string)w["displayName"]!))];

    /// <summary>The SQL databases, warehouses and SQL analytics endpoints of a workspace, with their endpoints.</summary>
    public async Task<IReadOnlyList<FabricItem>> ItemsAsync(string workspace, CancellationToken cancellationToken = default)
    {
        var items = new List<FabricItem>();
        foreach (var database in await rest.ListAsync($"v1/workspaces/{workspace}/sqlDatabases", cancellationToken).ConfigureAwait(false))
        {
            // A database still being provisioned has no properties yet.
            var (host, _) = ArmClient.Endpoint((string?)CloudRest.At(database, "properties", "serverFqdn"), 1433);
            items.Add(Item(FabricItemKind.SqlDatabase, workspace, database) with { Host = host, Database = (string?)CloudRest.At(database, "properties", "databaseName") });
        }

        foreach (var warehouse in await rest.ListAsync($"v1/workspaces/{workspace}/warehouses", cancellationToken).ConfigureAwait(false))
        {
            items.Add(Item(FabricItemKind.Warehouse, workspace, warehouse) with { Host = (string?)CloudRest.At(warehouse, "properties", "connectionString"), Database = (string)warehouse["displayName"]! });
        }

        foreach (var endpoint in await rest.ListAsync($"v1/workspaces/{workspace}/sqlEndpoints", cancellationToken).ConfigureAwait(false))
        {
            var item = Item(FabricItemKind.SqlEndpoint, workspace, endpoint);
            var connection = await rest.GetAsync($"v1/workspaces/{workspace}/sqlEndpoints/{item.Id}/connectionString", cancellationToken).ConfigureAwait(false);
            items.Add(item with { Host = (string?)connection["connectionString"], Database = item.Name });
        }

        return items;
    }

    /// <summary>Creates a SQL database in a workspace and waits until it exists.</summary>
    public async Task<FabricItem> CreateSqlDatabaseAsync(string workspace, string name, string? description, CancellationToken cancellationToken = default)
    {
        var body = new JsonObject { ["displayName"] = name };
        if (description is { Length: > 0 })
        {
            body["description"] = description;
        }

        var created = await rest.SendAndWaitAsync(HttpMethod.Post, $"v1/workspaces/{workspace}/sqlDatabases", body, cancellationToken).ConfigureAwait(false)
            ?? throw new CloudServiceException($"Fabric did not return the new database {name}.");
        return Item(FabricItemKind.SqlDatabase, workspace, created);
    }

    public Task DeleteSqlDatabaseAsync(string workspace, string id, CancellationToken cancellationToken = default) =>
        rest.SendAndWaitAsync(HttpMethod.Delete, $"v1/workspaces/{workspace}/sqlDatabases/{id}", null, cancellationToken);

    private static FabricItem Item(FabricItemKind kind, string workspace, JsonNode node) => new(kind, workspace, (string)node["id"]!, (string)node["displayName"]!);
}

/// <summary>
/// The Power BI REST API, for the datamarts of Power BI workspaces: each has a SQL endpoint (TDS) reached with an
/// Entra token, read-only.
/// </summary>
public sealed class PowerBiClient(CloudRest rest)
{
    public async Task<IReadOnlyList<FabricWorkspace>> WorkspacesAsync(CancellationToken cancellationToken = default) =>
        [.. (await rest.ListAsync("v1.0/myorg/groups", cancellationToken).ConfigureAwait(false)).Select(w => new FabricWorkspace((string)w["id"]!, (string)w["name"]!))];

    /// <summary>The datamarts of a workspace, with their SQL endpoint.</summary>
    public async Task<IReadOnlyList<FabricItem>> DatamartsAsync(string workspace, CancellationToken cancellationToken = default) =>
        [.. (await rest.ListAsync($"v1.0/myorg/groups/{workspace}/datamarts", cancellationToken).ConfigureAwait(false)).Select(d =>
        {
            var name = (string)d["name"]!;
            var (host, database) = Datamart.Parse((string?)d["sqlConnectionString"] ?? (string?)d["server"] ?? string.Empty);
            return new FabricItem(FabricItemKind.Datamart, workspace, (string)d["id"]!, name) { Host = host, Database = database ?? name };
        })];
}

/// <summary>A Power BI datamart's SQL connection string.</summary>
public static class Datamart
{
    /// <summary>The host suffix of datamart SQL endpoints.</summary>
    public const string Suffix = ".datamart.pbidedicated.windows.net";

    /// <summary>
    /// The server and database of what Power BI shows as a datamart's connection string: a bare server name, or a
    /// "Data Source=…;Initial Catalog=…" string (the database is null when the string names none).
    /// </summary>
    public static (string? Host, string? Database) Parse(string text)
    {
        var trimmed = (text ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            return (null, null);
        }

        if (!trimmed.Contains('=', StringComparison.Ordinal))
        {
            return (ArmClient.Endpoint(trimmed, 1433).Host, null);
        }

        string? host = null, database = null;
        foreach (var part in trimmed.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var cut = part.IndexOf('=', StringComparison.Ordinal);
            var key = part[..Math.Max(cut, 0)].Trim().ToLowerInvariant();
            var value = part[(cut + 1)..].Trim();
            if (key is "data source" or "server" or "address")
            {
                host = ArmClient.Endpoint(value.StartsWith("tcp:", StringComparison.OrdinalIgnoreCase) ? value[4..] : value, 1433).Host;
            }
            else if (key is "initial catalog" or "database")
            {
                database = value;
            }
        }

        return (host, database);
    }
}

using System.Globalization;
using Dude.Sdk.Metadata;
using Dude.Sdk.Servers;
using Npgsql;

namespace Dude.Drivers.PostgreSql;

/// <summary>Object DDL: the server's own where PostgreSQL provides it, generated from the metadata tree otherwise.</summary>
public sealed partial class PostgresSession
{
    public async Task<string?> GetDefinitionAsync(DbObject target, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        var dialect = PostgresDialect.Instance;
        switch (target.Kind)
        {
            case ObjectKind.Table or ObjectKind.ForeignTable or ObjectKind.View or ObjectKind.MaterializedView:
                // Names-only trees have no columns or sources: load the object fully first.
                var full = target.Children.Count == 0 || (target.Kind is ObjectKind.View or ObjectKind.MaterializedView && target.Source is null)
                    ? await InspectObjectAsync(target, cancellationToken).ConfigureAwait(false) ?? target
                    : target;
                if (full != target && target.Ancestor(ObjectKind.Schema) is { } schema && full.Parent is null)
                {
                    new DbObject(ObjectKind.Schema, schema.Name).Add(full);
                }

                return target.Kind is ObjectKind.View or ObjectKind.MaterializedView ? PostgresDdl.View(full) : PostgresDdl.Table(full);
            case ObjectKind.Function or ObjectKind.Procedure when target.Id is not null:
                return await LockedAsync(async () =>
                {
                    var rows = await QueryAsync("SELECT pg_get_functiondef($1::oid)", cancellationToken, uint.Parse(target.Id, CultureInfo.InvariantCulture)).ConfigureAwait(false);
                    return ((string)rows[0][0]!).TrimEnd() + ";\n";
                }).ConfigureAwait(false);
            case ObjectKind.Trigger or ObjectKind.Index or ObjectKind.Rule:
                return target.Source is null ? null : target.Source.TrimEnd().TrimEnd(';') + ";\n";
            case ObjectKind.PrimaryKey or ObjectKind.UniqueKey or ObjectKind.ForeignKey or ObjectKind.CheckConstraint or ObjectKind.ExclusionConstraint:
                return target.Parent is null || target.Source is null
                    ? null
                    : $"ALTER TABLE {PostgresDdl.Name(target.Parent)} ADD CONSTRAINT {dialect.QuoteIfNeeded(target.Name)} {target.Source};\n";
            case ObjectKind.Sequence:
                var (query, parameters) = SequenceQuery(Server, target);
                IReadOnlyList<object?[]> sequence;
                try
                {
                    sequence = await LockedAsync(() => QueryAsync(query, cancellationToken, parameters)).ConfigureAwait(false);
                }
                catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UndefinedTable)
                {
                    return null; // before 10 the sequence itself is read, and a dropped one is no relation
                }

                if (sequence.Count == 0)
                {
                    return null;
                }

                var s = sequence[0];
                return SequenceDdl(PostgresDdl.Name(target), s[0] as string, s[1], s[2], s[3], s[4], s[5], (bool)s[6]!);
            case ObjectKind.Schema:
                return PostgresDdl.Schema(target);
            case ObjectKind.Type or ObjectKind.Domain:
                return PostgresDdl.Type(target);
            case ObjectKind.Role:
                return PostgresDdl.Role(target);
            case ObjectKind.Extension:
                return $"CREATE EXTENSION IF NOT EXISTS {dialect.QuoteIfNeeded(target.Name)}"
                    + (target.Properties.TryGetValue("schema", out var extSchema) ? $" SCHEMA {dialect.QuoteIfNeeded(extSchema)}" : string.Empty)
                    + (target.Properties.TryGetValue("version", out var version) ? $" VERSION {dialect.StringLiteral(version)}" : string.Empty) + ";\n";
            case ObjectKind.Database:
                return $"CREATE DATABASE {dialect.QuoteIfNeeded(target.Name)}"
                    + (target.Owner is null ? string.Empty : $" OWNER {dialect.QuoteIfNeeded(target.Owner)}")
                    + (target.Properties.TryGetValue("encoding", out var encoding) ? $" ENCODING {dialect.StringLiteral(encoding)}" : string.Empty)
                    + (target.Properties.TryGetValue("collation", out var collation) ? $" LC_COLLATE {dialect.StringLiteral(collation)}" : string.Empty) + ";\n";
            default:
                return null;
        }
    }

    /// <summary>
    /// The query that reads a sequence's settings: pg_sequences from PostgreSQL 10; before it, the sequence relation
    /// itself holds them (and every sequence is a bigint, which CREATE SEQUENCE cannot state yet).
    /// </summary>
    internal static (string Query, object[] Parameters) SequenceQuery(ServerProfile server, DbObject target) => server.AtLeast(10)
        ? ("SELECT data_type::text, start_value, increment_by, min_value, max_value, cache_size, cycle FROM pg_sequences WHERE schemaname = $1 AND sequencename = $2",
            [target.Ancestor(ObjectKind.Schema)?.Name ?? "public", target.Name])
        : ($"SELECT NULL::text, start_value, increment_by, min_value, max_value, cache_value, is_cycled FROM {PostgresDdl.Name(target)}", []);

    /// <summary>CREATE SEQUENCE with every setting; the type only when the server reports one (PostgreSQL 10 and later).</summary>
    internal static string SequenceDdl(string name, string? type, object? start, object? increment, object? min, object? max, object? cache, bool cycle) =>
        string.Create(CultureInfo.InvariantCulture,
            $"CREATE SEQUENCE {name}{(type is null ? string.Empty : $" AS {type}")} INCREMENT BY {increment} MINVALUE {min} MAXVALUE {max} START WITH {start} CACHE {cache}{(cycle ? " CYCLE" : string.Empty)};\n");
}

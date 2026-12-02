using System.Globalization;
using Dude.Sdk.Metadata;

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
            case ObjectKind.Sequence when Server.AtLeast(10):
                var sequence = await LockedAsync(() => QueryAsync(
                    "SELECT data_type::text, start_value, increment_by, min_value, max_value, cache_size, cycle FROM pg_sequences WHERE schemaname = $1 AND sequencename = $2",
                    cancellationToken, target.Ancestor(ObjectKind.Schema)?.Name ?? "public", target.Name)).ConfigureAwait(false);
                if (sequence.Count == 0)
                {
                    return null;
                }

                var s = sequence[0];
                return string.Create(CultureInfo.InvariantCulture,
                    $"CREATE SEQUENCE {PostgresDdl.Name(target)} AS {s[0]} INCREMENT BY {s[2]} MINVALUE {s[3]} MAXVALUE {s[4]} START WITH {s[1]} CACHE {s[5]}{((bool)s[6]! ? " CYCLE" : string.Empty)};\n");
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
}

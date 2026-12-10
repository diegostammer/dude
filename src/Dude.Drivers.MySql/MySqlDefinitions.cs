using Dude.Sdk.Metadata;

namespace Dude.Drivers.MySql;

/// <summary>Object DDL: the server's own (SHOW CREATE …) where MySQL provides it, built from the metadata tree otherwise.</summary>
public sealed partial class MySqlSession
{
    public async Task<string?> GetDefinitionAsync(DbObject target, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        var name = QualifiedName(target);
        switch (target.Kind)
        {
            case ObjectKind.Table:
                var table = await ShowCreateAsync($"SHOW CREATE TABLE {name}", 1, cancellationToken).ConfigureAwait(false);
                if (table is null)
                {
                    return null;
                }

                // The table's triggers follow it, as the server wrote them (with their DEFINER, without the database).
                var ddl = new System.Text.StringBuilder(table).Append(";\n");
                foreach (var trigger in target.ChildrenOf(ObjectKind.Trigger))
                {
                    var text = await ShowCreateAsync($"SHOW CREATE TRIGGER {D.Qualify(target.Ancestor(ObjectKind.Schema)?.Name, trigger.Name)}", 2, cancellationToken).ConfigureAwait(false) ?? trigger.Source;
                    if (text is not null)
                    {
                        ddl.Append('\n').Append(text).Append(";\n");
                    }
                }

                return ddl.ToString();
            case ObjectKind.View:
                return Statement(await ShowCreateAsync($"SHOW CREATE VIEW {name}", 1, cancellationToken).ConfigureAwait(false));
            case ObjectKind.Sequence:
                return Statement(await ShowCreateAsync($"SHOW CREATE SEQUENCE {name}", 1, cancellationToken).ConfigureAwait(false));
            case ObjectKind.Function or ObjectKind.Procedure:
                var keyword = target.Kind == ObjectKind.Function ? "FUNCTION" : "PROCEDURE";
                return Statement(await ShowCreateAsync($"SHOW CREATE {keyword} {name}", 2, cancellationToken).ConfigureAwait(false));
            case ObjectKind.Trigger:
                return Statement(await ShowCreateAsync($"SHOW CREATE TRIGGER {D.Qualify(target.Ancestor(ObjectKind.Schema)?.Name, target.Name)}", 2, cancellationToken).ConfigureAwait(false));
            case ObjectKind.Job:
                return Statement(await ShowCreateAsync($"SHOW CREATE EVENT {name}", 3, cancellationToken).ConfigureAwait(false));
            case ObjectKind.Schema:
                return Statement(await ShowCreateAsync($"SHOW CREATE DATABASE {D.QuoteIfNeeded(target.Name)}", 1, cancellationToken).ConfigureAwait(false));
            case ObjectKind.Role:
                return await AccountDefinitionAsync(target, cancellationToken).ConfigureAwait(false);
            case ObjectKind.Index:
                return Statement(target.Source);
            case ObjectKind.PrimaryKey or ObjectKind.UniqueKey or ObjectKind.ForeignKey or ObjectKind.CheckConstraint:
                return ConstraintDdl(target);
            default:
                return null;
        }
    }

    /// <summary>ALTER TABLE … ADD the constraint (a primary key has no name of its own in MySQL).</summary>
    internal static string? ConstraintDdl(DbObject constraint) => constraint.Parent is null || constraint.Source is null
        ? null
        : constraint.Kind == ObjectKind.PrimaryKey
            ? $"ALTER TABLE {QualifiedName(constraint.Parent)} ADD {constraint.Source};\n"
            : $"ALTER TABLE {QualifiedName(constraint.Parent)} ADD CONSTRAINT {D.QuoteIfNeeded(constraint.Name)} {constraint.Source};\n";

    /// <summary>CREATE USER (MySQL 5.7.6+, MariaDB 10.2+) followed by the account's grants.</summary>
    private async Task<string?> AccountDefinitionAsync(DbObject account, CancellationToken cancellationToken)
    {
        var who = $"{D.StringLiteral(account.Properties.GetValueOrDefault("user") ?? account.Name)}@{D.StringLiteral(account.Properties.GetValueOrDefault("host") ?? "%")}";
        return await LockedAsync(async () =>
        {
            var lines = new List<string>();
            if (Has("show-create-user"))
            {
                lines.AddRange((await QueryAsync($"SHOW CREATE USER {who}", cancellationToken, true).ConfigureAwait(false)).Select(r => Str(r[0])!));
            }

            lines.AddRange((await QueryAsync($"SHOW GRANTS FOR {who}", cancellationToken, true).ConfigureAwait(false)).Select(r => Str(r[0])!));
            return lines.Count == 0 ? null : string.Concat(lines.Select(l => l + ";\n"));
        }).ConfigureAwait(false);
    }

    /// <summary>One column of a SHOW CREATE statement's single row, or null when the object is gone or hidden from this user.</summary>
    private Task<string?> ShowCreateAsync(string sql, int column, CancellationToken cancellationToken) => LockedAsync(async () =>
    {
        var rows = await QueryAsync(sql, cancellationToken, true).ConfigureAwait(false);
        return rows.Count == 0 ? null : Str(rows[0][column]);
    });

    private static string? Statement(string? sql) => sql is null ? null : sql.TrimEnd().TrimEnd(';') + ";\n";
}

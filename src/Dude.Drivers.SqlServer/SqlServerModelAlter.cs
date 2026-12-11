using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Dude.Sdk.Modeling;

namespace Dude.Drivers.SqlServer;

/// <summary>
/// ALTER scripts between two versions of a table. What SQL Server changes in place (columns added, dropped, renamed,
/// retyped; defaults, keys, indexes, checks, foreign keys, triggers, comments, compression, system versioning) becomes
/// ALTER statements; what it cannot (column order, identity, computed and period columns, memory optimization, graph,
/// filegroup or partitioning) rebuilds the table: the rows are kept aside, the table is made anew and they are copied back.
/// </summary>
public sealed partial class SqlServerModelSql
{
    /// <summary>The name of the copy that holds a table's rows while it is rebuilt.</summary>
    internal const string RebuildPrefix = "DUDE_rebuild_";

    public string AlterScript(string schema, ModelTable? before, ModelTable after, AlterOptions options)
    {
        ArgumentNullException.ThrowIfNull(after);
        ArgumentNullException.ThrowIfNull(options);
        if (before is null)
        {
            return Batches([CreateTable(null, schema, after, 17, true, string.Empty).TrimEnd() + "\n" + ForeignKeys(schema, after) + TableComments(schema, after)],
                after.Triggers.Select(t => CreateTrigger(schema, after.Name, t)));
        }

        if (RebuildReason(before, after) is not null)
        {
            return options.AllowRebuild ? Rebuild(schema, before, after) : string.Empty;
        }

        return InPlace(schema, before, after);
    }

    public IReadOnlyList<ChangeRisk> Risks(ModelTable? before, ModelTable after, AlterOptions options)
    {
        ArgumentNullException.ThrowIfNull(after);
        ArgumentNullException.ThrowIfNull(options);
        if (before is null)
        {
            return [];
        }

        var risks = new List<ChangeRisk>();
        if (RebuildReason(before, after) is { } reason)
        {
            risks.Add(new ChangeRisk(options.AllowRebuild ? "Rebuild" : "RebuildBlocked", reason));
        }

        var kept = Kept(after);
        risks.AddRange(before.Columns.Where(c => !kept.Contains(c.Name)).Select(c => new ChangeRisk("DropColumn", c.Name)));
        foreach (var column in after.Columns)
        {
            var old = column.OldName is { } name ? before.Column(name) : null;
            if (old is not null && !string.Equals(old.Type, column.Type, StringComparison.OrdinalIgnoreCase))
            {
                risks.Add(new ChangeRisk("ChangeType", column.Name));
            }

            if (column.NotNull && column.Generated is null && column.GeneratedAlways is null && !column.AutoIncrement && column.Default is null && old?.NotNull != true)
            {
                risks.Add(new ChangeRisk("NotNull", column.Name));
            }

            if (old is not null && old.AutoIncrement != column.AutoIncrement)
            {
                risks.Add(new ChangeRisk("Identity", column.Name));
            }
        }

        return risks;
    }

    [GeneratedRegex(@"\s+|\[|\]")]
    private static partial Regex Noise();

    /// <summary>A name, number or string in parentheses of its own, as the server writes defaults and checks: "(0)", "([qty])".</summary>
    [GeneratedRegex(@"\(([\w.$#@]+|N?'(?:[^']|'')*')\)")]
    private static partial Regex Wrapped();

    /// <summary>
    /// SQL as compared: without spacing, name brackets, case, and the parentheses the server puts around single names and
    /// literals, so "qty >= 0" equals the server's "([qty]>=(0))".
    /// </summary>
    internal static string Normal(string? text)
    {
        var normal = Noise().Replace(text ?? string.Empty, string.Empty).ToLowerInvariant();
        for (var previous = string.Empty; previous != normal;)
        {
            previous = normal;
            normal = Wrapped().Replace(normal, "$1");
        }

        return normal.Length > 1 && normal[0] == '(' && normal[^1] == ')' && Balanced(normal[1..^1]) ? normal[1..^1] : normal;
    }

    /// <summary>The names, as the old table has them, of the columns the new table keeps.</summary>
    private static HashSet<string> Kept(ModelTable after) =>
        after.Columns.Select(c => c.OldName).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>Why SQL Server cannot make the change in place (the setting or column that needs a rebuild), or null.</summary>
    internal static string? RebuildReason(ModelTable before, ModelTable after)
    {
        if (before.MemoryOptimized != after.MemoryOptimized || (after.MemoryOptimized && before.Durability != after.Durability))
        {
            return "MEMORY_OPTIMIZED";
        }

        if (before.Graph != after.Graph)
        {
            return "GRAPH";
        }

        if (!string.Equals(before.Filegroup, after.Filegroup, StringComparison.OrdinalIgnoreCase) || PartitionText(before) != PartitionText(after))
        {
            return "ON";
        }

        foreach (var column in after.Columns)
        {
            if (column.OldName is { } name && before.Column(name) is { } old
                && (old.AutoIncrement != column.AutoIncrement || (column.AutoIncrement && (old.IdentitySeed ?? "1") != (column.IdentitySeed ?? "1"))
                    || (column.AutoIncrement && (old.IdentityIncrement ?? "1") != (column.IdentityIncrement ?? "1"))
                    || (old.Generated is null) != (column.Generated is null) || Normal(old.Generated) != Normal(column.Generated) || (old.Generated is not null && old.Stored != column.Stored)
                    || !string.Equals(old.GeneratedAlways, column.GeneratedAlways, StringComparison.OrdinalIgnoreCase)))
            {
                return column.Name;
            }
        }

        // ALTER TABLE ADD puts new columns last, and nothing moves a column: any other order is a rebuild.
        var kept = Kept(after);
        var expected = before.Columns.Where(c => kept.Contains(c.Name)).Select(c => c.Name).ToList();
        var actual = after.Columns.Where(c => c.OldName is not null).Select(c => c.OldName!).ToList();
        var firstNew = after.Columns.FindIndex(c => c.OldName is null);
        var lastKept = after.Columns.FindLastIndex(c => c.OldName is not null);
        return !expected.SequenceEqual(actual, StringComparer.OrdinalIgnoreCase) || (firstNew >= 0 && firstNew < lastKept) ? after.Columns[Math.Max(firstNew, 0)].Name : null;
    }

    private static string PartitionText(ModelTable table) => table.Partitioning is { } p
        ? $"{p.Method}|{p.Scheme}|{p.Expression}|{string.Join(",", Boundaries(p))}"
        : string.Empty;

    /// <summary>Statements, then each trigger in a batch of its own.</summary>
    private static string Batches(IEnumerable<string> statements, IEnumerable<string> triggers)
    {
        var text = new StringBuilder(string.Join("\n", statements.Where(s => s.Length > 0)).Trim());
        foreach (var trigger in triggers)
        {
            text.Append(text.Length > 0 ? "\nGO\n" : string.Empty).Append(trigger);
        }

        return text.Length > 0 && triggers.Any() ? text.Append("\nGO").ToString() : text.ToString();
    }

    /// <summary>The variable <see cref="DropDefault"/> builds its statement in, declared once at the start of a script.</summary>
    private const string DeclareDropDefault = "DECLARE @dude_sql nvarchar(max);";

    /// <summary>Drops the default of a column, whatever name the server gave it.</summary>
    internal static string DropDefault(string table, string column) =>
        "SET @dude_sql = (SELECT N'ALTER TABLE " + table.Replace("'", "''", StringComparison.Ordinal) + " DROP CONSTRAINT ' + QUOTENAME(d.name) FROM sys.default_constraints d WHERE d.parent_object_id = OBJECT_ID("
        + Literal(table) + ") AND d.parent_column_id = COLUMNPROPERTY(OBJECT_ID(" + Literal(table) + "), " + Literal(column) + ", 'ColumnId'));\n"
        + "IF @dude_sql IS NOT NULL EXEC (@dude_sql);";

    /// <summary>Sets (or removes, for an empty comment) the MS_Description of a table or a column.</summary>
    internal static string SetComment(string schema, string table, string? column, string? comment)
    {
        var name = Name(schema, table);
        var minor = column is null ? "0" : $"COLUMNPROPERTY(OBJECT_ID({Literal(name)}), {Literal(column)}, 'ColumnId')";
        var level2 = column is null ? string.Empty : ", @level2type = N'COLUMN', @level2name = " + Literal(column);
        var drop = $"IF EXISTS (SELECT 1 FROM sys.extended_properties WHERE class = 1 AND major_id = OBJECT_ID({Literal(name)}) AND minor_id = {minor} AND name = N'MS_Description') "
            + $"EXEC sys.sp_dropextendedproperty @name = N'MS_Description', @level0type = N'SCHEMA', @level0name = {Literal(schema)}, @level1type = N'TABLE', @level1name = {Literal(table)}{level2};";
        return comment is { Length: > 0 } text ? drop + "\n" + Describe(text, schema, "TABLE", table, column) : drop;
    }

    /// <summary>The text an index or key is compared by (a change drops and creates it again).</summary>
    /// <summary>
    /// An index as the server makes it, to compare: one that does not say whether it is clustered is as the server makes it
    /// (a primary key clustered unless another index is, a disk table's other indexes nonclustered).
    /// </summary>
    private static string IndexText(string schema, string table, ModelTable owner, ModelIndex index, bool memory)
    {
        var clustered = index.Clustered ?? (memory ? null : index.Kind switch
        {
            IndexKind.Primary => !owner.Indexes.Any(i => i != index && i.Clustered == true),
            IndexKind.Unique or IndexKind.Index => false,
            _ => (bool?)null,
        });
        if (clustered != index.Clustered)
        {
            index = index.Clone();
            index.Clustered = clustered;
        }

        return Normal(IsConstraint(index) ? ConstraintSql(index, table, memory) : memory && !IsSeparate(index, memory) ? InlineIndexSql(index) : CreateIndex(schema, table, index));
    }

    private static bool Mentions(string text, string column) =>
        Regex.IsMatch(text, @"(?<![\w$#@])\[?" + Regex.Escape(column) + @"\]?(?![\w$#@])", RegexOptions.IgnoreCase);

    private static string DropIndex(string table, ModelIndex index, bool memory) => IsConstraint(index)
        ? $"ALTER TABLE {table} DROP CONSTRAINT {Q(KeyName(index, Unqualified(table)))};"
        : index.Kind == IndexKind.FullText ? $"DROP FULLTEXT INDEX ON {table};"
        : memory && !IsSeparate(index, memory) ? $"ALTER TABLE {table} DROP INDEX {Q(index.Name)};" : $"DROP INDEX {Q(index.Name)} ON {table};";

    private static string AddIndex(string schema, string table, ModelIndex index, bool memory) => IsConstraint(index)
        ? $"ALTER TABLE {Name(schema, table)} ADD {ConstraintSql(index, table, memory)};"
        : memory && !IsSeparate(index, memory) ? $"ALTER TABLE {Name(schema, table)} ADD {InlineIndexSql(index)};" : CreateIndex(schema, table, index);

    /// <summary>"[s].[t]" → "t".</summary>
    private static string Unqualified(string table) => table[(table.LastIndexOf("].[", StringComparison.Ordinal) + 3)..^1].Replace("]]", "]", StringComparison.Ordinal);

    /// <summary>A column as ALTER COLUMN writes it: type, collation, sparse, nullability.</summary>
    private static string AlterColumnSql(ModelColumn column) =>
        $"{Q(column.Name)} {column.Type}{(column.Collation is { Length: > 0 } c ? " COLLATE " + c : string.Empty)}{(column.Sparse ? " SPARSE" : string.Empty)}{(column.NotNull ? " NOT NULL" : " NULL")}";

    private static string InPlace(string schema, ModelTable before, ModelTable after)
    {
        var statements = new List<string>();
        var memory = after.MemoryOptimized;
        var table = Name(schema, before.Name);
        if (!string.Equals(before.Name, after.Name, StringComparison.Ordinal))
        {
            statements.Add($"EXEC sp_rename {Literal(table)}, {Literal(after.Name)};");
            table = Name(schema, after.Name);
        }

        var kept = Kept(after);
        var dropped = before.Columns.Where(c => !kept.Contains(c.Name)).ToList();

        // Columns whose type, collation, nullability or sparseness change: what depends on them goes first and comes back after.
        var retyped = after.Columns.Where(c => c.OldName is { } o && before.Column(o) is { } old && c.Generated is null
                && Normal(AlterColumnSql(old)[Q(old.Name).Length..]) != Normal(AlterColumnSql(c)[Q(c.Name).Length..]))
            .ToList();
        var touched = dropped.Select(c => c.Name).Concat(retyped.Select(c => c.OldName!)).ToList();
        bool Touches(string text) => touched.Any(c => Mentions(text, c));

        // Triggers that go or change.
        var oldTriggers = before.Triggers.ToDictionary(t => t, t => Normal(CreateTrigger(schema, after.Name, t)));
        var newTriggers = after.Triggers.Select(t => Normal(CreateTrigger(schema, after.Name, t))).ToList();
        statements.AddRange(before.Triggers.Where(t => !newTriggers.Contains(oldTriggers[t])).Select(t => $"DROP TRIGGER IF EXISTS {Name(schema, t.Name)};"));

        // Foreign keys, checks and indexes that go, change or depend on a changing column.
        var keyText = before.ForeignKeys.ToDictionary(k => k, k => Normal(ForeignKeySql(schema, k)));
        var newKeys = after.ForeignKeys.Select(k => Normal(ForeignKeySql(schema, k))).ToList();
        var droppedKeys = before.ForeignKeys.Where(k => !newKeys.Contains(keyText[k]) || k.Columns.Any(touched.Contains)).ToList();
        statements.AddRange(droppedKeys.Select(k => $"ALTER TABLE {table} DROP CONSTRAINT {Q(k.Name)};"));
        var checkText = before.Checks.ToDictionary(c => c, c => Normal(CheckSql(c)));
        var newChecks = after.Checks.Select(c => Normal(CheckSql(c))).ToList();
        var droppedChecks = before.Checks.Where(c => !newChecks.Contains(checkText[c]) || Touches(c.Expression)).ToList();
        statements.AddRange(droppedChecks.Select(c => $"ALTER TABLE {table} DROP CONSTRAINT {Q(c.Name)};"));
        var indexText = before.Indexes.ToDictionary(i => i, i => IndexText(schema, before.Name, before, i, memory));
        var newIndexes = after.Indexes.Select(i => IndexText(schema, before.Name, after, i, memory)).ToList();
        var droppedIndexes = before.Indexes.Where(i => !newIndexes.Contains(indexText[i])
            || i.Columns.Any(c => touched.Contains(c.Column, StringComparer.OrdinalIgnoreCase)) || i.Included.Any(c => touched.Contains(c, StringComparer.OrdinalIgnoreCase))
            || (i.Filter is { } filter && Touches(filter))).ToList();
        statements.AddRange(droppedIndexes.OrderBy(i => i.Kind == IndexKind.Primary).Select(i => DropIndex(table, i, memory)));

        // System versioning off (its period columns may go next).
        if (before.SystemVersioned && (!after.SystemVersioned || History(schema, before) != History(schema, after)))
        {
            statements.Add($"ALTER TABLE {table} SET (SYSTEM_VERSIONING = OFF);");
        }

        var oldPeriod = before.Columns.Any(c => c.GeneratedAlways is not null);
        var newPeriod = after.Columns.Any(c => c.GeneratedAlways is not null);
        if (oldPeriod && !newPeriod)
        {
            statements.Add($"ALTER TABLE {table} DROP PERIOD FOR SYSTEM_TIME;");
        }

        foreach (var column in dropped)
        {
            statements.Add(DropDefault(table, column.Name));
            statements.Add($"ALTER TABLE {table} DROP COLUMN {Q(column.Name)};");
        }

        foreach (var column in after.Columns.Where(c => c.OldName is { } old && !string.Equals(old, c.Name, StringComparison.Ordinal)))
        {
            statements.Add($"EXEC sp_rename {Literal($"{table}.{Q(column.OldName!)}")}, {Literal(column.Name)}, N'COLUMN';");
        }

        foreach (var column in after.Columns.Where(c => c.OldName is not null && c.Generated is null))
        {
            var old = before.Column(column.OldName!)!;
            var defaultChanged = (old.Default is null) != (column.Default is null) || Normal(old.Default) != Normal(column.Default);
            if (retyped.Contains(column) || defaultChanged)
            {
                statements.Add(DropDefault(table, column.Name));
            }

            if (retyped.Contains(column))
            {
                statements.Add($"ALTER TABLE {table} ALTER COLUMN {AlterColumnSql(column)};");
            }

            if (old.Hidden != column.Hidden)
            {
                statements.Add($"ALTER TABLE {table} ALTER COLUMN {Q(column.Name)} {(column.Hidden ? "ADD" : "DROP")} HIDDEN;");
            }

            if ((retyped.Contains(column) || defaultChanged) && column.Default is { Length: > 0 } value)
            {
                statements.Add($"ALTER TABLE {table} ADD DEFAULT {Parenthesized(value)} FOR {Q(column.Name)};");
            }
        }

        var added = after.Columns.Where(c => c.OldName is null).ToList();
        var start = added.FirstOrDefault(c => c.GeneratedAlways?.Equals("ROW START", StringComparison.OrdinalIgnoreCase) == true);
        var end = added.FirstOrDefault(c => c.GeneratedAlways?.Equals("ROW END", StringComparison.OrdinalIgnoreCase) == true);
        if (added.Count > 0)
        {
            var parts = added.Select(c => ColumnSql(null, c)).ToList();
            if (start is not null && end is not null)
            {
                parts.Add($"PERIOD FOR SYSTEM_TIME ({Q(start.Name)}, {Q(end.Name)})");
            }

            statements.Add($"ALTER TABLE {table} ADD {string.Join(",\n    ", parts)};");
        }

        if (after.SystemVersioned && (!before.SystemVersioned || History(schema, before) != History(schema, after)))
        {
            statements.Add($"ALTER TABLE {table} SET (SYSTEM_VERSIONING = ON (HISTORY_TABLE = {History(schema, after)}));");
        }

        foreach (var index in after.Indexes.Where(i => !indexText.ContainsValue(IndexText(schema, before.Name, after, i, memory)) || droppedIndexes.Any(d => indexText[d] == IndexText(schema, before.Name, after, i, memory)))
            .OrderBy(i => i.Kind != IndexKind.Primary))
        {
            statements.Add(AddIndex(schema, after.Name, index, memory));
        }

        foreach (var check in after.Checks.Where(c => !checkText.ContainsValue(Normal(CheckSql(c))) || droppedChecks.Any(d => checkText[d] == Normal(CheckSql(c)))))
        {
            statements.Add($"ALTER TABLE {table} ADD {CheckSql(check)};");
            if (!check.Enforced && check.Name.Length > 0)
            {
                statements.Add($"ALTER TABLE {table} NOCHECK CONSTRAINT {Q(check.Name)};");
            }
        }

        foreach (var check in after.Checks.Where(c => c.Name.Length > 0 && before.Checks.FirstOrDefault(b => checkText[b] == Normal(CheckSql(c))) is { } old && !droppedChecks.Contains(old) && old.Enforced != c.Enforced))
        {
            statements.Add($"ALTER TABLE {table} {(check.Enforced ? "WITH CHECK CHECK" : "NOCHECK")} CONSTRAINT {Q(check.Name)};");
        }

        foreach (var key in after.ForeignKeys.Where(k => !keyText.ContainsValue(Normal(ForeignKeySql(schema, k))) || droppedKeys.Any(d => keyText[d] == Normal(ForeignKeySql(schema, k)))))
        {
            statements.Add($"ALTER TABLE {table} ADD {ForeignKeySql(schema, key)};");
        }

        if (!string.Equals(before.Compression, after.Compression, StringComparison.OrdinalIgnoreCase))
        {
            statements.Add($"ALTER TABLE {table} REBUILD WITH (DATA_COMPRESSION = {after.Compression ?? "NONE"});");
        }

        if (!string.Equals(before.Comment, after.Comment, StringComparison.Ordinal))
        {
            statements.Add(SetComment(schema, after.Name, null, after.Comment));
        }

        foreach (var column in after.Columns.Where(c => !string.Equals(c.OldName is { } o ? before.Column(o)?.Comment : null, c.Comment, StringComparison.Ordinal)))
        {
            statements.Add(SetComment(schema, after.Name, column.Name, column.Comment));
        }

        if (statements.Any(t => t.StartsWith("SET @dude_sql", StringComparison.Ordinal)))
        {
            statements.Insert(0, DeclareDropDefault);
        }

        return Batches(statements, after.Triggers.Where(t => !oldTriggers.ContainsValue(Normal(CreateTrigger(schema, after.Name, t)))).Select(t => CreateTrigger(schema, after.Name, t)));
    }

    /// <summary>
    /// The table made anew: its rows are copied aside, it is dropped and created again with the new definition, the rows
    /// come back (identity values kept), then its foreign keys, comments and triggers. Other tables' foreign keys to it
    /// stop the script before anything changes. Memory-optimized tables cannot take part in the transaction.
    /// </summary>
    internal static string Rebuild(string schema, ModelTable before, ModelTable after)
    {
        var old = Name(schema, before.Name);
        var copy = Name(schema, RebuildPrefix + before.Name);
        var table = Name(schema, after.Name);
        var transaction = !before.MemoryOptimized && !after.MemoryOptimized;
        var pairs = after.Columns.Where(c => c.OldName is not null && c.Generated is null && c.GeneratedAlways is null && before.Column(c.OldName) is { Generated: null, GeneratedAlways: null })
            .Select(c => (Old: before.Column(c.OldName!)!.Name, New: c.Name, Identity: c.AutoIncrement)).ToList();
        var sql = new StringBuilder();
        sql.Append(CultureInfo.InvariantCulture, $"-- {after.Name} is rebuilt: its rows are copied to {copy}, the table is created again, and the rows come back.\n");
        if (transaction)
        {
            sql.Append("SET XACT_ABORT ON;\nBEGIN TRANSACTION;\n");
        }

        sql.Append(CultureInfo.InvariantCulture, $"IF EXISTS (SELECT 1 FROM sys.foreign_keys WHERE referenced_object_id = OBJECT_ID({Literal(old)}) AND parent_object_id <> referenced_object_id)\n");
        sql.Append(CultureInfo.InvariantCulture, $"    THROW 50000, {Literal($"Other tables have foreign keys to {old}: drop them before the table is rebuilt.")}, 1;\n");
        if (before.SystemVersioned)
        {
            sql.Append(CultureInfo.InvariantCulture, $"ALTER TABLE {old} SET (SYSTEM_VERSIONING = OFF);\n");
            sql.Append(CultureInfo.InvariantCulture, $"EXEC sp_rename {Literal(History(schema, before))}, {Literal(Unqualified(History(schema, before)) + "_old")};\n");
        }

        var columns = string.Join(", ", pairs.Select(p => Q(p.Old)));
        sql.Append(CultureInfo.InvariantCulture, $"SELECT {(columns.Length > 0 ? columns : "1 AS dude_row")} INTO {copy} FROM {old};\n");
        sql.Append("DROP TABLE ").Append(old).Append(";\n");
        if (OwnScheme(before) is { } scheme)
        {
            sql.Append(CultureInfo.InvariantCulture, $"DROP PARTITION SCHEME {Q(scheme)};\nDROP PARTITION FUNCTION {Q("pf_" + before.Name)};\n");
        }

        sql.Append(CreateTable(null, schema, after, 17, true, string.Empty));
        if (pairs.Count > 0)
        {
            var identity = pairs.Any(p => p.Identity);
            sql.Append(identity ? $"SET IDENTITY_INSERT {table} ON;\n" : string.Empty);
            sql.Append(CultureInfo.InvariantCulture, $"INSERT INTO {table} ({string.Join(", ", pairs.Select(p => Q(p.New)))}) SELECT {columns} FROM {copy};\n");
            sql.Append(identity ? $"SET IDENTITY_INSERT {table} OFF;\n" : string.Empty);
        }

        sql.Append("DROP TABLE ").Append(copy).Append(";\n").Append(ForeignKeys(schema, after)).Append(TableComments(schema, after));
        if (transaction)
        {
            sql.Append("COMMIT;\n");
        }

        return Batches([sql.ToString().TrimEnd()], after.Triggers.Select(t => CreateTrigger(schema, after.Name, t)));
    }
}

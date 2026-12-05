using System.Text.RegularExpressions;
using Dude.Sdk.Modeling;

namespace Dude.Tools.Modeling;

/// <summary>Kinds of problems model validation finds.</summary>
public enum IssueCategory
{
    Consistency,
    Duplicates,
    EmptyContent,
    Integrity,
    Logic,
    Syntax,
    Efficiency,
}

/// <summary>
/// A problem in a model: its <see cref="Code"/> names the message (the user interface words it, filling in
/// <see cref="Arguments"/>), <see cref="ObjectId"/> the object to show.
/// </summary>
public sealed record ModelIssue(IssueCategory Category, bool IsError, string Code, IReadOnlyList<string> Arguments, string? ObjectId);

/// <summary>Checks a model for consistency, duplicates, empty content, integrity, logic, syntax and efficiency problems.</summary>
public static partial class ModelValidation
{
    [GeneratedRegex(@"^\s*([A-Za-z][A-Za-z0-9_. ]*?)\s*(\(.*\))?\s*$")]
    private static partial Regex TypeShape();

    /// <summary>
    /// Runs every check; <paramref name="types"/> are the engine's data types (their names before any "("), and names may
    /// be up to <paramref name="maxNameLength"/> characters long (64 on MySQL, 128 on SQL Server).
    /// </summary>
    public static IReadOnlyList<ModelIssue> Validate(DataModel model, IEnumerable<string> types, int maxNameLength = 64)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(types);
        var known = types.Select(t => t.Split('(')[0].Trim()).Concat(model.DataTypes.Select(t => t.Name))
            .Concat(["INTEGER", "DEC", "NUMERIC", "REAL", "BOOL", "CHARACTER", "NCHAR", "NVARCHAR", "SERIAL", "DOUBLE PRECISION", "FIXED", "MULTIPOINT", "MULTILINESTRING",
                "MULTIPOLYGON", "GEOMETRYCOLLECTION"])
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var issues = new List<ModelIssue>();
        void Add(IssueCategory category, bool error, string code, string? id, params string[] arguments) => issues.Add(new(category, error, code, arguments, id));

        foreach (var group in model.Schemas.GroupBy(s => s.Name, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
        {
            Add(IssueCategory.Duplicates, true, "DuplicateSchema", group.Last().Id, group.Key);
        }

        foreach (var schema in model.Schemas)
        {
            if (schema.Tables.Count + schema.Views.Count + schema.Routines.Count + schema.Sequences.Count + schema.Synonyms.Count == 0)
            {
                Add(IssueCategory.EmptyContent, false, "EmptySchema", schema.Id, schema.Name);
            }

            foreach (var group in schema.Tables.Select(t => (t.Name, t.Id)).Concat(schema.Views.Select(v => (v.Name, v.Id)))
                .GroupBy(t => t.Name, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
            {
                Add(IssueCategory.Duplicates, true, "DuplicateTable", group.Last().Id, schema.Name, group.Key);
            }

            foreach (var group in schema.Routines.GroupBy(r => r.Name, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
            {
                Add(IssueCategory.Duplicates, true, "DuplicateRoutine", group.Last().Id, schema.Name, group.Key);
            }

            foreach (var table in schema.Tables)
            {
                CheckTable(model, schema, table, known, maxNameLength, Add);
            }

            foreach (var view in schema.Views)
            {
                if (view.Definition.Trim().Length == 0)
                {
                    Add(IssueCategory.EmptyContent, true, "EmptyView", view.Id, view.Name);
                }
                else if (!Regex.IsMatch(view.Definition, @"^\s*(\(|SELECT\b|WITH\b|VALUES\b|TABLE\b)", RegexOptions.IgnoreCase))
                {
                    Add(IssueCategory.Syntax, true, "ViewNotQuery", view.Id, view.Name);
                }

                Name(view.Name, view.Id, maxNameLength, Add);
            }

            foreach (var routine in schema.Routines.Where(r => !Regex.IsMatch(r.Definition, @"^\s*CREATE\b", RegexOptions.IgnoreCase)))
            {
                Add(IssueCategory.Syntax, true, "RoutineNotCreate", routine.Id, routine.Name);
            }

            foreach (var group in schema.RoutineGroups)
            {
                if (group.Routines.Count == 0)
                {
                    Add(IssueCategory.EmptyContent, false, "EmptyRoutineGroup", group.Id, group.Name);
                }

                foreach (var missing in group.Routines.Where(r => !schema.Routines.Any(x => x.Name.Equals(r, StringComparison.OrdinalIgnoreCase))))
                {
                    Add(IssueCategory.Consistency, true, "MissingRoutine", group.Id, group.Name, missing);
                }
            }
        }

        foreach (var group in model.Users.GroupBy(u => (u.Name, u.Host)).Where(g => g.Count() > 1))
        {
            Add(IssueCategory.Duplicates, true, "DuplicateUser", null, $"{group.Key.Name}@{group.Key.Host}");
        }

        foreach (var user in model.Users)
        {
            foreach (var role in user.Roles.Where(r => !model.Users.Any(u => u.IsRole && u.Name.Equals(r, StringComparison.OrdinalIgnoreCase))))
            {
                Add(IssueCategory.Consistency, true, "MissingRole", null, user.Name, role);
            }
        }

        return issues;
    }

    private static void Name(string name, string id, int max, Action<IssueCategory, bool, string, string?, string[]> add)
    {
        if (name.Trim().Length == 0 || name.Length > max || name != name.Trim())
        {
            add(IssueCategory.Syntax, true, "InvalidName", id, [name]);
        }
    }

    private static void CheckTable(DataModel model, ModelSchema schema, ModelTable table, HashSet<string> known, int max, Action<IssueCategory, bool, string, string?, string[]> add)
    {
        Name(table.Name, table.Id, max, add);
        if (table.Columns.Count == 0)
        {
            add(IssueCategory.EmptyContent, true, "EmptyTable", table.Id, [table.Name]);
            return;
        }

        if (table.PrimaryKey is null)
        {
            add(IssueCategory.Integrity, false, "NoPrimaryKey", table.Id, [table.Name]);
        }

        foreach (var group in table.Columns.GroupBy(c => c.Name, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
        {
            add(IssueCategory.Duplicates, true, "DuplicateColumn", table.Id, [table.Name, group.Key]);
        }

        foreach (var group in table.Indexes.GroupBy(i => i.Name, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
        {
            add(IssueCategory.Duplicates, true, "DuplicateIndex", table.Id, [table.Name, group.Key]);
        }

        foreach (var column in table.Columns)
        {
            if (TypeShape().Match(column.Type) is not { Success: true } shape || !known.Contains(shape.Groups[1].Value.Trim()))
            {
                add(IssueCategory.Syntax, true, "UnknownType", table.Id, [table.Name, column.Name, column.Type]);
            }

            if (column.AutoIncrement && !table.Indexes.Any(i => i.Columns.Count > 0 && i.Columns[0].Column.Equals(column.Name, StringComparison.OrdinalIgnoreCase)))
            {
                add(IssueCategory.Logic, true, "AutoIncrementNotKey", table.Id, [table.Name, column.Name]);
            }

            if (column.AutoIncrement && column.Default is { Length: > 0 })
            {
                add(IssueCategory.Logic, true, "AutoIncrementDefault", table.Id, [table.Name, column.Name]);
            }

            if (column.NotNull && column.Default?.Equals("NULL", StringComparison.OrdinalIgnoreCase) == true)
            {
                add(IssueCategory.Logic, true, "NotNullDefaultNull", table.Id, [table.Name, column.Name]);
            }
        }

        foreach (var index in table.Indexes)
        {
            if (index.Columns.Count == 0)
            {
                add(IssueCategory.EmptyContent, true, "EmptyIndex", table.Id, [table.Name, index.Name]);
            }

            foreach (var part in index.Columns.Where(p => !p.Column.StartsWith('(') && table.Column(p.Column) is null))
            {
                add(IssueCategory.Consistency, true, "IndexColumnMissing", table.Id, [table.Name, index.Name, part.Column]);
            }

            // An index whose columns lead another index is redundant (the primary key and unique indexes enforce something, so they stay).
            if (index.Kind == IndexKind.Index && index.Columns.Count > 0 && table.Indexes.Any(other => other != index && other.Kind is not (IndexKind.FullText or IndexKind.Spatial)
                && other.Columns.Count >= index.Columns.Count
                && index.Columns.Select(c => c.Column).SequenceEqual(other.Columns.Take(index.Columns.Count).Select(c => c.Column), StringComparer.OrdinalIgnoreCase)
                && (other.Columns.Count > index.Columns.Count || other.Kind != IndexKind.Index || table.Indexes.IndexOf(other) < table.Indexes.IndexOf(index))))
            {
                add(IssueCategory.Efficiency, false, "RedundantIndex", table.Id, [table.Name, index.Name]);
            }
        }

        foreach (var key in table.ForeignKeys)
        {
            foreach (var column in key.Columns.Where(c => table.Column(c) is null))
            {
                add(IssueCategory.Consistency, true, "ForeignKeyColumnMissing", table.Id, [table.Name, key.Name, column]);
            }

            if (ModelEditing.Referenced(model, schema, key) is not { } referenced)
            {
                add(IssueCategory.Integrity, true, "MissingReference", table.Id, [table.Name, key.Name, key.ReferencedTable]);
                continue;
            }

            if (key.Columns.Count != key.ReferencedColumns.Count)
            {
                add(IssueCategory.Consistency, true, "ForeignKeyColumnCount", table.Id, [table.Name, key.Name]);
                continue;
            }

            for (var i = 0; i < key.Columns.Count; i++)
            {
                var local = table.Column(key.Columns[i]);
                var remote = referenced.Table.Column(key.ReferencedColumns[i]);
                if (remote is null)
                {
                    add(IssueCategory.Integrity, true, "MissingReference", table.Id, [table.Name, key.Name, $"{key.ReferencedTable}.{key.ReferencedColumns[i]}"]);
                }
                else if (local is not null && (!BaseType(local.Type).Equals(BaseType(remote.Type), StringComparison.OrdinalIgnoreCase) || local.Unsigned != remote.Unsigned))
                {
                    add(IssueCategory.Consistency, true, "ForeignKeyTypeMismatch", table.Id, [table.Name, key.Name, local.Name, remote.Name]);
                }
            }

            if (!table.Indexes.Any(i => i.Columns.Count >= key.Columns.Count
                && key.Columns.SequenceEqual(i.Columns.Take(key.Columns.Count).Select(c => c.Column), StringComparer.OrdinalIgnoreCase)))
            {
                add(IssueCategory.Efficiency, false, "ForeignKeyNotIndexed", table.Id, [table.Name, key.Name]);
            }

            if (key.OnDelete?.Equals("SET NULL", StringComparison.OrdinalIgnoreCase) == true && key.Columns.Any(c => table.Column(c)?.NotNull == true))
            {
                add(IssueCategory.Logic, true, "SetNullOnNotNull", table.Id, [table.Name, key.Name]);
            }
        }
    }

    /// <summary>A type without display width: INT(11) and INT match; VARCHAR(45) keeps its length.</summary>
    private static string BaseType(string type)
    {
        var open = type.IndexOf('(', StringComparison.Ordinal);
        var name = (open < 0 ? type : type[..open]).Trim();
        return name.ToUpperInvariant() is "TINYINT" or "SMALLINT" or "MEDIUMINT" or "INT" or "INTEGER" or "BIGINT" ? name.Replace("INTEGER", "INT", StringComparison.OrdinalIgnoreCase) : type.Replace(" ", string.Empty, StringComparison.Ordinal);
    }
}

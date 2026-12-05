using System.Globalization;
using Dude.Sdk.Metadata;
using Dude.Sdk.Modeling;

namespace Dude.Tools.Modeling;

/// <summary>What reverse engineering does with an object the model already has.</summary>
public enum ConflictRule
{
    /// <summary>Keeps the model's object.</summary>
    Skip,

    /// <summary>Replaces it (its diagram figures stay).</summary>
    Overwrite,

    /// <summary>Adds the object under a new name (name_2, …).</summary>
    Duplicate,
}

/// <summary>How many objects reverse engineering added, replaced and skipped.</summary>
public sealed record ImportSummary(int Added, int Replaced, int Skipped);

/// <summary>
/// Reverse engineering from a live database: tables (columns, keys, indexes, foreign keys, checks, triggers, options),
/// views and routines of the explorer's metadata into a model, by any driver.
/// </summary>
public static class CatalogImport
{
    /// <summary>The objects reverse engineering can import below <paramref name="root"/>: tables, views, functions and procedures.</summary>
    public static IEnumerable<DbObject> Importable(DbObject root)
    {
        ArgumentNullException.ThrowIfNull(root);
        return root.Descendants().Where(o => o.Kind is ObjectKind.Table or ObjectKind.View or ObjectKind.Function or ObjectKind.Procedure && !o.IsSystem
            && o.Ancestor(ObjectKind.Schema) is { IsSystem: false });
    }

    /// <summary>Imports the chosen objects; their schemas are created when the model lacks them.</summary>
    public static ImportSummary Import(DataModel model, IEnumerable<DbObject> objects, ConflictRule rule)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(objects);
        int added = 0, replaced = 0, skipped = 0;
        foreach (var item in objects)
        {
            var schemaName = item.Ancestor(ObjectKind.Schema)?.Name ?? item.Ancestor(ObjectKind.Database)?.Name ?? "schema";
            var schema = model.Schemas.FirstOrDefault(s => s.Name.Equals(schemaName, StringComparison.OrdinalIgnoreCase));
            if (schema is null)
            {
                schema = new ModelSchema { Name = schemaName, Collation = item.Ancestor(ObjectKind.Schema)?.Properties.GetValueOrDefault("collation") };
                model.Schemas.Add(schema);
            }

            var outcome = item.Kind switch
            {
                ObjectKind.Table => Place(schema.Tables, Table(item), rule, t => t.Name, (t, n) => t.Name = n, (o, n) => n.Id = o.Id),
                ObjectKind.View => Place(schema.Views, View(item), rule, v => v.Name, (v, n) => v.Name = n, (o, n) => n.Id = o.Id),
                _ => Place(schema.Routines, Routine(item), rule, r => r.Name, (r, n) => r.Name = n, (o, n) => n.Id = o.Id),
            };
            added += outcome == 'a' ? 1 : 0;
            replaced += outcome == 'r' ? 1 : 0;
            skipped += outcome == 's' ? 1 : 0;
        }

        return new ImportSummary(added, replaced, skipped);
    }

    /// <summary>
    /// Merges a model read from a script into <paramref name="model"/>: schemas, tables, views, routines, sequences,
    /// synonyms, users and data types, by the rule for objects it already has.
    /// </summary>
    public static ImportSummary Merge(DataModel model, DataModel imported, ConflictRule rule)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(imported);
        var outcomes = new List<char>();
        foreach (var source in imported.Schemas)
        {
            var schema = model.Schemas.FirstOrDefault(s => s.Name.Equals(source.Name, StringComparison.OrdinalIgnoreCase));
            if (schema is null)
            {
                schema = new ModelSchema { Name = source.Name, Charset = source.Charset, Collation = source.Collation, Comment = source.Comment };
                model.Schemas.Add(schema);
            }

            outcomes.AddRange(source.Tables.Select(t => Place(schema.Tables, t, rule, x => x.Name, (x, n) => x.Name = n, (o, n) => n.Id = o.Id)));
            outcomes.AddRange(source.Views.Select(v => Place(schema.Views, v, rule, x => x.Name, (x, n) => x.Name = n, (o, n) => n.Id = o.Id)));
            outcomes.AddRange(source.Routines.Select(r => Place(schema.Routines, r, rule, x => x.Name, (x, n) => x.Name = n, (o, n) => n.Id = o.Id)));
            outcomes.AddRange(source.Sequences.Select(q => Place(schema.Sequences, q, rule, x => x.Name, (x, n) => x.Name = n, (o, n) => n.Id = o.Id)));
            outcomes.AddRange(source.Synonyms.Select(y => Place(schema.Synonyms, y, rule, x => x.Name, (x, n) => x.Name = n, (o, n) => n.Id = o.Id)));
        }

        outcomes.AddRange(imported.DataTypes.Select(t => Place(model.DataTypes, t, rule, x => x.Name, (x, n) => x.Name = n, (o, n) => n.Id = o.Id)));

        foreach (var user in imported.Users)
        {
            // An account is its name and host: a second one under another name is no copy, so duplicating skips it.
            var existing = model.Users.FindIndex(u => u.Name.Equals(user.Name, StringComparison.OrdinalIgnoreCase) && u.Host.Equals(user.Host, StringComparison.OrdinalIgnoreCase));
            if (existing < 0)
            {
                model.Users.Add(user);
            }
            else if (rule == ConflictRule.Overwrite)
            {
                model.Users[existing] = user;
            }

            outcomes.Add(existing < 0 ? 'a' : rule == ConflictRule.Overwrite ? 'r' : 's');
        }

        return new ImportSummary(outcomes.Count(o => o == 'a'), outcomes.Count(o => o == 'r'), outcomes.Count(o => o == 's'));
    }

    /// <summary>Adds, replaces or skips by the rule: 'a', 'r' or 's'.</summary>
    private static char Place<T>(List<T> list, T item, ConflictRule rule, Func<T, string> name, Action<T, string> rename, Action<T, T> keepId)
    {
        var existing = list.FindIndex(x => name(x).Equals(name(item), StringComparison.OrdinalIgnoreCase));
        if (existing < 0)
        {
            list.Add(item);
            return 'a';
        }

        switch (rule)
        {
            case ConflictRule.Skip:
                return 's';
            case ConflictRule.Overwrite:
                keepId(list[existing], item);
                list[existing] = item;
                return 'r';
            default:
                var n = 2;
                var baseName = name(item);
                while (list.Any(x => name(x).Equals($"{baseName}_{n}", StringComparison.OrdinalIgnoreCase)))
                {
                    n++;
                }

                rename(item, $"{baseName}_{n.ToString(CultureInfo.InvariantCulture)}");
                list.Add(item);
                return 'a';
        }
    }

    /// <summary>"`name`(10) DESC" → name, 10, descending; an expression "(lower(x))" stays as it is.</summary>
    public static ModelIndexColumn Part(string part)
    {
        var text = part.Trim();
        var descending = text.EndsWith(" DESC", StringComparison.OrdinalIgnoreCase);
        text = descending ? text[..^5].Trim() : text.EndsWith(" ASC", StringComparison.OrdinalIgnoreCase) ? text[..^4].Trim() : text;
        if (text.StartsWith('('))
        {
            return new ModelIndexColumn { Column = text, Descending = descending };
        }

        int? length = null;
        if (text.EndsWith(')') && text.LastIndexOf('(') is var open and > 0)
        {
            length = int.TryParse(text[(open + 1)..^1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : null;
            text = text[..open];
        }

        return new ModelIndexColumn { Column = text.Trim('`', '"', '[', ']'), Length = length, Descending = descending };
    }

    internal static ModelTable Table(DbObject node)
    {
        var p = node.Properties;
        var collation = p.GetValueOrDefault("collation");
        var table = new ModelTable
        {
            Name = node.Name,
            Comment = node.Comment,
            Engine = p.GetValueOrDefault("engine"),
            RowFormat = p.GetValueOrDefault("row_format") is { Length: > 0 } format ? format.ToUpperInvariant() : null,
            Collation = collation,
            Charset = collation is { } c && c.IndexOf('_', StringComparison.Ordinal) is var at and > 0 ? c[..at] : null,
        };
        foreach (var child in node.Children)
        {
            switch (child.Kind)
            {
                case ObjectKind.Column when child.Column is { } column:
                    var type = column.DataType;
                    var unsigned = child.Properties.GetValueOrDefault("unsigned") == "true" || type.Contains(" unsigned", StringComparison.OrdinalIgnoreCase);
                    var zerofill = child.Properties.GetValueOrDefault("zerofill") == "true" || type.Contains(" zerofill", StringComparison.OrdinalIgnoreCase);
                    type = type.Replace(" unsigned", string.Empty, StringComparison.OrdinalIgnoreCase).Replace(" zerofill", string.Empty, StringComparison.OrdinalIgnoreCase);
                    var open = type.IndexOf('(', StringComparison.Ordinal);
                    table.Columns.Add(new ModelColumn
                    {
                        Name = child.Name,
                        Type = open < 0 ? type.ToUpperInvariant() : type[..open].ToUpperInvariant() + type[open..],
                        NotNull = !column.Nullable,
                        Unsigned = unsigned,
                        ZeroFill = zerofill,
                        AutoIncrement = column.IsIdentity,
                        Default = column.IsGenerated ? null : column.Default,
                        Generated = column.GeneratedExpression,
                        Stored = child.Properties.GetValueOrDefault("generated") == "stored",
                        OnUpdate = child.Properties.GetValueOrDefault("on_update") is { Length: > 0 } update ? update.ToUpperInvariant() : null,
                        Collation = column.Collation is { } own && own != collation ? own : null,
                        Comment = child.Comment,
                    });
                    break;
                case ObjectKind.PrimaryKey when child.Key is { } key:
                    table.Indexes.Insert(0, new ModelIndex { Name = "PRIMARY", Kind = IndexKind.Primary, Columns = [.. key.Columns.Select(c => new ModelIndexColumn { Column = c })] });
                    break;
                case ObjectKind.UniqueKey when child.Key is { } key:
                    if (!table.Indexes.Any(i => i.Name == child.Name))
                    {
                        table.Indexes.Add(new ModelIndex { Name = child.Name, Kind = IndexKind.Unique, Columns = [.. key.Columns.Select(c => new ModelIndexColumn { Column = c })] });
                    }

                    break;
                case ObjectKind.Index when child.Index is { } index:
                    table.Indexes.RemoveAll(i => i.Name == child.Name && i.Kind != IndexKind.Primary);
                    if (!index.IsPrimary)
                    {
                        table.Indexes.Add(new ModelIndex
                        {
                            Name = child.Name,
                            Kind = index.Method?.ToUpperInvariant() switch { "FULLTEXT" => IndexKind.FullText, "SPATIAL" => IndexKind.Spatial, _ => index.Unique ? IndexKind.Unique : IndexKind.Index },
                            Columns = [.. index.Columns.Select(Part)],
                            Using = index.Method?.ToUpperInvariant() is "HASH" ? "HASH" : null,
                            Comment = child.Comment,
                            Visible = child.Properties.GetValueOrDefault("visible") != "false",
                        });
                    }

                    break;
                case ObjectKind.ForeignKey when child.Key is { } key:
                    var schemaName = node.Ancestor(ObjectKind.Schema)?.Name;
                    table.ForeignKeys.Add(new ModelForeignKey
                    {
                        Name = child.Name,
                        Columns = [.. key.Columns],
                        ReferencedSchema = key.ReferencedSchema is { } rs && !rs.Equals(schemaName, StringComparison.OrdinalIgnoreCase) ? rs : null,
                        ReferencedTable = key.ReferencedTable ?? string.Empty,
                        ReferencedColumns = [.. key.ReferencedColumns],
                        OnDelete = key.OnDelete,
                        OnUpdate = key.OnUpdate,
                    });
                    break;
                case ObjectKind.CheckConstraint when child.Key?.Expression is { } expression:
                    table.Checks.Add(new ModelCheck { Name = child.Name, Expression = expression, Enforced = child.Properties.GetValueOrDefault("enforced") != "false" });
                    break;
                case ObjectKind.Trigger:
                    var source = child.Source ?? string.Empty;
                    var body = source.IndexOf("FOR EACH ROW", StringComparison.OrdinalIgnoreCase) is var at2 and >= 0 ? source[(at2 + 12)..].Trim() : source;
                    table.Triggers.Add(new ModelTrigger
                    {
                        Name = child.Name,
                        Timing = child.Properties.GetValueOrDefault("timing") ?? "BEFORE",
                        Event = child.Properties.GetValueOrDefault("event") ?? "INSERT",
                        Body = body,
                    });
                    break;
            }
        }

        // Foreign keys are mandatory when their columns are NOT NULL; identifying when they are in the primary key.
        foreach (var key in table.ForeignKeys)
        {
            key.Mandatory = key.Columns.All(c => table.Column(c)?.NotNull == true);
            key.Identifying = key.Columns.All(table.IsPrimary);
            key.OneToOne = table.Indexes.Any(i => i.Kind is IndexKind.Unique or IndexKind.Primary
                && i.Columns.Select(c => c.Column).Order(StringComparer.OrdinalIgnoreCase).SequenceEqual(key.Columns.Order(StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase));
        }

        return table;
    }

    internal static ModelView View(DbObject node) => new()
    {
        Name = node.Name,
        Definition = node.Source ?? string.Empty,
        CheckOption = node.Properties.GetValueOrDefault("check_option"),
        Security = node.Properties.GetValueOrDefault("security"),
        Comment = node.Comment,
    };

    internal static ModelRoutine Routine(DbObject node)
    {
        var function = node.Kind == ObjectKind.Function;
        var body = node.Source ?? string.Empty;
        var definition = body.TrimStart().StartsWith("CREATE", StringComparison.OrdinalIgnoreCase)
            ? body
            : $"CREATE {(function ? "FUNCTION" : "PROCEDURE")} {node.Name}({node.Routine?.Arguments ?? node.Properties.GetValueOrDefault("arguments")})"
                + (function && node.Routine?.ReturnType is { } returns ? $"\nRETURNS {returns}" : string.Empty)
                + (node.Routine?.Volatility == "deterministic" ? "\nDETERMINISTIC" : string.Empty)
                + "\n" + body;
        return new ModelRoutine { Name = node.Name, Kind = function ? "function" : "procedure", Definition = definition, Comment = node.Comment };
    }
}

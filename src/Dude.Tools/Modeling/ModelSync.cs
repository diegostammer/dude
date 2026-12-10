using System.Text.RegularExpressions;
using Dude.Sdk.Modeling;

namespace Dude.Tools.Modeling;

/// <summary>Where an object of a model differs from the live database.</summary>
public enum SyncChange
{
    /// <summary>The model has it; the database does not.</summary>
    OnlyInModel,

    /// <summary>The database has it; the model does not.</summary>
    OnlyInDatabase,

    /// <summary>Both have it, and they differ.</summary>
    Different,
}

/// <summary>What synchronising does with a difference.</summary>
public enum SyncDirection
{
    /// <summary>The model takes the database's object (or loses its own).</summary>
    UpdateModel,

    /// <summary>The database takes the model's object (or loses its own).</summary>
    UpdateSource,

    /// <summary>Nothing changes.</summary>
    Ignore,
}

/// <summary>An object of a schema that differs between the model and the database, with the DDL of each side.</summary>
public sealed class SyncDifference
{
    public required string Schema { get; init; }

    /// <summary>"table", "view", "procedure" or "function".</summary>
    public required string Kind { get; init; }

    public required string Name { get; init; }

    public required SyncChange Change { get; init; }

    /// <summary>The model's CREATE statement (empty when only the database has the object).</summary>
    public string ModelDdl { get; init; } = string.Empty;

    /// <summary>The database's CREATE statement (empty when only the model has the object).</summary>
    public string DatabaseDdl { get; init; } = string.Empty;

    /// <summary>What applying does with it: by default the side that lacks a new object gets it, and a changed one updates the model.</summary>
    public SyncDirection Direction { get; set; }

    /// <summary>"schema.name".</summary>
    public string Key => Schema + "." + Name;
}

/// <summary>
/// Synchronising a model with a live database, by any engine with model SQL: the differences between the model's schemas
/// and the database's (read into a model by reverse engineering), the changes that make the model like the database, and
/// the script that makes the database like the model.
/// </summary>
public static partial class ModelSync
{
    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    [GeneratedRegex(@"DEFINER\s*=\s*\S+\s+", RegexOptions.IgnoreCase)]
    private static partial Regex Definer();

    /// <summary>An integer type with a display width, such as INT(11): servers before MySQL 8.0.19 report one.</summary>
    [GeneratedRegex(@"^\s*(TINYINT|SMALLINT|MEDIUMINT|INT|INTEGER|BIGINT)\s*\(\s*\d+\s*\)", RegexOptions.IgnoreCase)]
    private static partial Regex DisplayWidth();

    /// <summary>
    /// The objects of <paramref name="schemas"/> that differ between <paramref name="model"/> and
    /// <paramref name="database"/>, grouped by schema and kind and named in order.
    /// </summary>
    public static List<SyncDifference> Compare(DataModel model, DataModel database, IModelSql sql, IEnumerable<string> schemas)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(database);
        ArgumentNullException.ThrowIfNull(sql);
        ArgumentNullException.ThrowIfNull(schemas);
        var differences = new List<SyncDifference>();
        foreach (var name in schemas.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var mine = Schema(model, name);
            var theirs = Schema(database, name);
            var schema = mine?.Name ?? theirs?.Name ?? name;
            Pair(differences, schema, "table", mine?.Tables, theirs?.Tables, t => t.Name,
                t => sql.AlterScript(schema, null, t, new AlterOptions()), (m, d) => Alter(sql, schema, d, m).Length > 0);
            Pair(differences, schema, "view", mine?.Views, theirs?.Views, v => v.Name,
                v => sql.ViewScript(schema, v), (m, d) => Normal(sql.ViewScript(schema, m)) != Normal(sql.ViewScript(schema, d)));
            Pair(differences, schema, "routine", mine?.Routines, theirs?.Routines, r => r.Name,
                r => r.Definition.Trim(), (m, d) => m.Kind != d.Kind || Normal(m.Definition) != Normal(d.Definition));
        }

        return differences;
    }

    private static ModelSchema? Schema(DataModel model, string name) => model.Schemas.FirstOrDefault(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    /// <summary>Text compared without regard to spacing, case, name quotes, the definer or a closing semicolon.</summary>
    private static string Normal(string text) =>
        Spaces().Replace(Definer().Replace(text, string.Empty).Replace("`", string.Empty, StringComparison.Ordinal).Trim().TrimEnd(';').Trim(), " ").ToUpperInvariant();

    private static void Pair<T>(List<SyncDifference> differences, string schema, string kind, List<T>? model, List<T>? database, Func<T, string> name,
        Func<T, string> ddl, Func<T, T, bool> differ)
        where T : class
    {
        model ??= [];
        database ??= [];
        string KindOf(T item) => item is ModelRoutine routine ? routine.Kind : kind;
        foreach (var item in model.OrderBy(name, StringComparer.OrdinalIgnoreCase))
        {
            var other = database.FirstOrDefault(d => name(d).Equals(name(item), StringComparison.OrdinalIgnoreCase));
            if (other is null)
            {
                differences.Add(new SyncDifference { Schema = schema, Kind = KindOf(item), Name = name(item), Change = SyncChange.OnlyInModel, ModelDdl = ddl(item), Direction = SyncDirection.UpdateSource });
            }
            else if (differ(item, other))
            {
                differences.Add(new SyncDifference
                {
                    Schema = schema,
                    Kind = KindOf(item),
                    Name = name(item),
                    Change = SyncChange.Different,
                    ModelDdl = ddl(item),
                    DatabaseDdl = ddl(other),
                    Direction = SyncDirection.UpdateModel,
                });
            }
        }

        foreach (var item in database.Where(d => !model.Any(m => name(m).Equals(name(d), StringComparison.OrdinalIgnoreCase))).OrderBy(name, StringComparer.OrdinalIgnoreCase))
        {
            differences.Add(new SyncDifference { Schema = schema, Kind = KindOf(item), Name = name(item), Change = SyncChange.OnlyInDatabase, DatabaseDdl = ddl(item), Direction = SyncDirection.UpdateModel });
        }
    }

    /// <summary>
    /// The ALTER statements that make the database's table like the model's: columns matched by name, the auto-increment
    /// counter left as the database has it, and so are the indexes the server made for the model's foreign keys; an integer
    /// column the model gives no display width keeps the one the server reports (INT is INT(11) there).
    /// </summary>
    private static string Alter(IModelSql sql, string schema, ModelTable database, ModelTable model)
    {
        var target = ModelFile.Copy(model);
        target.AutoIncrement = database.AutoIncrement;
        foreach (var column in target.Columns)
        {
            var old = database.Column(column.Name);
            column.OldName = old?.Name;
            if (old is not null && string.Equals(DisplayWidth().Replace(old.Type, "$1"), column.Type, StringComparison.OrdinalIgnoreCase))
            {
                column.Type = old.Type;
            }
        }

        foreach (var index in database.Indexes.Where(i => i.Kind == IndexKind.Index && !target.Indexes.Any(t => t.Name.Equals(i.Name, StringComparison.OrdinalIgnoreCase))))
        {
            if (target.ForeignKeys.Any(k => k.Columns.SequenceEqual(index.Columns.Select(c => c.Column), StringComparer.OrdinalIgnoreCase)))
            {
                target.Indexes.Add(ModelFile.Copy(index));
            }
        }

        return sql.AlterScript(schema, database, target, new AlterOptions());
    }

    /// <summary>
    /// Makes the model like the database for the differences set to <see cref="SyncDirection.UpdateModel"/>: objects only
    /// the database has are added (with their schema), changed ones replaced (keeping their ids, so diagrams still show
    /// them), and ones only the model has deleted. Returns how many objects changed.
    /// </summary>
    public static int ApplyToModel(DataModel model, DataModel database, IEnumerable<SyncDifference> differences)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(database);
        ArgumentNullException.ThrowIfNull(differences);
        var count = 0;
        foreach (var difference in differences.Where(d => d.Direction == SyncDirection.UpdateModel))
        {
            var source = Schema(database, difference.Schema);
            var schema = Schema(model, difference.Schema);
            if (difference.Change == SyncChange.OnlyInModel)
            {
                if (schema is not null && Find(schema, difference) is { } id)
                {
                    ModelEditing.Delete(model, id);
                    count++;
                }

                continue;
            }

            if (source is null)
            {
                continue; // the database changed since the comparison
            }

            if (schema is null)
            {
                schema = new ModelSchema { Name = source.Name, Charset = source.Charset, Collation = source.Collation, Comment = source.Comment };
                model.Schemas.Add(schema);
            }

            count += Take(schema.Tables, source.Tables, difference.Kind == "table" ? difference.Name : null, t => t.Name, (o, n) => n.Id = o.Id);
            count += Take(schema.Views, source.Views, difference.Kind == "view" ? difference.Name : null, v => v.Name, (o, n) => n.Id = o.Id);
            count += Take(schema.Routines, source.Routines, difference.Kind is "procedure" or "function" ? difference.Name : null, r => r.Name, (o, n) => n.Id = o.Id);
        }

        return count;
    }

    private static string? Find(ModelSchema schema, SyncDifference difference) => difference.Kind switch
    {
        "table" => schema.Table(difference.Name)?.Id,
        "view" => schema.Views.FirstOrDefault(v => v.Name.Equals(difference.Name, StringComparison.OrdinalIgnoreCase))?.Id,
        _ => schema.Routines.FirstOrDefault(r => r.Name.Equals(difference.Name, StringComparison.OrdinalIgnoreCase))?.Id,
    };

    /// <summary>Copies the database's object named <paramref name="wanted"/> into the model's list (replacing one of that name).</summary>
    private static int Take<T>(List<T> model, List<T> database, string? wanted, Func<T, string> name, Action<T, T> keepId)
    {
        if (wanted is null || database.FirstOrDefault(d => name(d).Equals(wanted, StringComparison.OrdinalIgnoreCase)) is not { } found)
        {
            return 0;
        }

        var copy = ModelFile.Copy(found);
        var existing = model.FindIndex(m => name(m).Equals(wanted, StringComparison.OrdinalIgnoreCase));
        if (existing < 0)
        {
            model.Add(copy);
        }
        else
        {
            keepId(model[existing], copy);
            model[existing] = copy;
        }

        return 1;
    }

    /// <summary>
    /// The script that makes the database like the model for the differences set to
    /// <see cref="SyncDirection.UpdateSource"/>: missing schemas and objects created (referenced tables first), changed
    /// tables altered, changed views and routines replaced, and objects only the database has dropped (views and routines
    /// before tables). Empty when nothing goes to the database.
    /// </summary>
    public static string SourceScript(DataModel model, DataModel database, IModelSql sql, IEnumerable<SyncDifference> differences)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(database);
        ArgumentNullException.ThrowIfNull(sql);
        ArgumentNullException.ThrowIfNull(differences);
        var chosen = differences.Where(d => d.Direction == SyncDirection.UpdateSource).ToList();
        var statements = new List<string>();
        foreach (var name in chosen.Where(d => d.Change == SyncChange.OnlyInModel).Select(d => d.Schema).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (Schema(database, name) is null)
            {
                statements.Add(sql.SchemaScript(Schema(model, name)!));
            }
        }

        // Objects only the database has go first: views and routines, then tables.
        statements.AddRange(chosen.Where(d => d.Change == SyncChange.OnlyInDatabase).OrderBy(d => d.Kind == "table")
            .Select(d => sql.DropScript(d.Schema, d.Kind, d.Name)));

        var tables = chosen.Where(d => d.Kind == "table" && d.Change != SyncChange.OnlyInDatabase).ToList();
        foreach (var difference in Ordered(model, tables))
        {
            var table = Schema(model, difference.Schema)!.Table(difference.Name)!;
            statements.Add(difference.Change == SyncChange.OnlyInModel
                ? sql.AlterScript(difference.Schema, null, table, new AlterOptions())
                : Alter(sql, difference.Schema, Schema(database, difference.Schema)!.Table(difference.Name)!, table));
        }

        foreach (var difference in chosen.Where(d => d.Kind != "table" && d.Change != SyncChange.OnlyInDatabase))
        {
            var schema = Schema(model, difference.Schema)!;
            statements.Add(difference.Kind == "view"
                ? sql.ViewScript(difference.Schema, schema.Views.First(v => v.Name.Equals(difference.Name, StringComparison.OrdinalIgnoreCase)))
                : sql.RoutineScript(difference.Schema, schema.Routines.First(r => r.Name.Equals(difference.Name, StringComparison.OrdinalIgnoreCase))));
        }

        return string.Join("\n\n", statements.Where(s => s.Length > 0));
    }

    /// <summary>Tables in an order where the tables a table refers to come before it (cycles keep their order).</summary>
    private static List<SyncDifference> Ordered(DataModel model, List<SyncDifference> tables)
    {
        var ordered = new List<SyncDifference>();
        var visiting = new HashSet<SyncDifference>();
        void Visit(SyncDifference difference)
        {
            if (!visiting.Add(difference))
            {
                return;
            }

            var table = Schema(model, difference.Schema)!.Table(difference.Name)!;
            foreach (var key in table.ForeignKeys)
            {
                var schema = key.ReferencedSchema ?? difference.Schema;
                if (tables.FirstOrDefault(t => t != difference && t.Schema.Equals(schema, StringComparison.OrdinalIgnoreCase)
                    && t.Name.Equals(key.ReferencedTable, StringComparison.OrdinalIgnoreCase)) is { } parent)
                {
                    Visit(parent);
                }
            }

            ordered.Add(difference);
        }

        foreach (var table in tables)
        {
            Visit(table);
        }

        return ordered;
    }
}

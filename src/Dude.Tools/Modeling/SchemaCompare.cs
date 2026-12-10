using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Dude.Sdk.Dialects;
using Dude.Sdk.Modeling;

namespace Dude.Tools.Modeling;

/// <summary>How an object of the source schema differs from the target schema.</summary>
public enum SchemaChange
{
    /// <summary>Only in the source: the target lacks it.</summary>
    Missing,

    /// <summary>Only in the target.</summary>
    Extra,

    /// <summary>In both, different.</summary>
    Changed,
}

/// <summary>A difference between two schemas: the object's kind ("table", "view", "procedure", "function"), name, change and what differs.</summary>
public sealed record SchemaDifference(string Kind, string Name, SchemaChange Change, IReadOnlyList<string> Details);

/// <summary>How a synchronization script brings the target to the source.</summary>
public enum SyncMode
{
    /// <summary>ALTER TABLE for changed tables, CREATE for missing objects.</summary>
    Alter,

    /// <summary>Every differing object dropped and created again (an export with DROP and CREATE).</summary>
    Recreate,
}

/// <summary>
/// What a synchronization script does: its way, whether objects only the target has are dropped, and whether the rows
/// of the source's tables (their <see cref="ModelTable.Inserts"/>) go into the tables it creates.
/// </summary>
public sealed record SyncOptions(SyncMode Mode = SyncMode.Alter, bool DropExtra = false, bool CopyData = false);

/// <summary>
/// Compares two schemas of models (read from a live database, a script or a model file): tables with their columns,
/// indexes and foreign keys, views and routines; writes a report of the differences and the script that makes the
/// target like the source.
/// </summary>
public static partial class SchemaCompare
{
    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    /// <summary>Text compared without case and with runs of white space as one space.</summary>
    private static string Normal(string text) => Spaces().Replace(text, " ").Trim().ToUpperInvariant();

    private static bool Same(string a, string b) => Normal(a) == Normal(b);

    /// <summary>
    /// A definition without its own schema's name before object names (`shop`.`t`, "shop"."t", shop.t become t), so
    /// views of two schemas compare equal and a view moves to another schema.
    /// </summary>
    public static string Unqualified(string definition, string schema)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(schema);
        var name = Regex.Escape(schema);
        return Regex.Replace(definition, $@"(`{name}`|""{name}""|\b{name}\b)\s*\.\s*(?=[`""\w])", string.Empty, RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));
    }

    /// <summary>The differences, in kind and name order: what the target lacks, what only it has, and what differs.</summary>
    public static IReadOnlyList<SchemaDifference> Compare(ModelSchema source, ModelSchema target)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(target);
        var differences = new List<SchemaDifference>();
        Objects(differences, "table", source.Tables, target.Tables, t => t.Name, (a, b) => TableDetails(a, b, source.Name, target.Name));
        Objects(differences, "view", source.Views, target.Views, v => v.Name,
            (a, b) => Same(Unqualified(a.Definition, source.Name), Unqualified(b.Definition, target.Name)) ? [] : ["definition"]);
        foreach (var kind in source.Routines.Concat(target.Routines).Select(r => r.Kind).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal))
        {
            bool OfKind(ModelRoutine r) => string.Equals(r.Kind, kind, StringComparison.OrdinalIgnoreCase);
            Objects(differences, kind.ToLowerInvariant(), source.Routines.Where(OfKind), target.Routines.Where(OfKind), r => r.Name,
                (a, b) => Same(Unqualified(a.Definition, source.Name), Unqualified(b.Definition, target.Name)) ? [] : ["definition"]);
        }

        return differences;
    }

    private static void Objects<T>(List<SchemaDifference> differences, string kind, IEnumerable<T> source, IEnumerable<T> target, Func<T, string> name, Func<T, T, IReadOnlyList<string>> details)
    {
        var theirs = target.ToDictionary(name, StringComparer.OrdinalIgnoreCase);
        var ours = source.ToDictionary(name, StringComparer.OrdinalIgnoreCase);
        foreach (var key in ours.Keys.Union(theirs.Keys, StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase))
        {
            if (!theirs.TryGetValue(key, out var other))
            {
                differences.Add(new SchemaDifference(kind, key, SchemaChange.Missing, []));
            }
            else if (!ours.TryGetValue(key, out var mine))
            {
                differences.Add(new SchemaDifference(kind, key, SchemaChange.Extra, []));
            }
            else
            {
                var found = details(mine, other);
                if (found.Count > 0)
                {
                    differences.Add(new SchemaDifference(kind, key, SchemaChange.Changed, found));
                }
            }
        }
    }

    private static string ColumnText(ModelColumn c) =>
        string.Join(' ', new[]
        {
            c.Type.ToUpperInvariant(), c.Unsigned ? "UNSIGNED" : null, c.NotNull ? "NOT NULL" : "NULL", c.AutoIncrement ? "AUTO_INCREMENT" : null,
            c.Default is { } d ? "DEFAULT " + d : null, c.Generated is { } g ? $"AS ({g})" : null,
        }.Where(p => p is not null));

    private static string IndexText(ModelIndex i) =>
        $"{i.Kind} ({string.Join(", ", i.Columns.Select(c => c.Column + (c.Length is { } l ? $"({l})" : string.Empty) + (c.Descending ? " DESC" : string.Empty)))})";

    private static string KeyText(ModelForeignKey k) =>
        $"({string.Join(", ", k.Columns)}) → {(k.ReferencedSchema is { } schema ? schema + "." : string.Empty)}{k.ReferencedTable} ({string.Join(", ", k.ReferencedColumns)})" +
        (k.OnDelete is { } d ? " ON DELETE " + d : string.Empty) + (k.OnUpdate is { } u ? " ON UPDATE " + u : string.Empty);

    /// <summary>What differs between two tables of the same name: columns, indexes (the primary key by its kind) and foreign keys.</summary>
    private static IReadOnlyList<string> TableDetails(ModelTable source, ModelTable target, string sourceSchema, string targetSchema)
    {
        var details = new List<string>();
        void Parts<T>(string what, IEnumerable<T> mine, IEnumerable<T> theirs, Func<T, string> name, Func<T, string> text)
        {
            var other = theirs.GroupBy(name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var own = mine.GroupBy(name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            foreach (var key in own.Keys.Union(other.Keys, StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase))
            {
                if (!other.TryGetValue(key, out var b))
                {
                    details.Add($"+ {what} {key}: {text(own[key])}");
                }
                else if (!own.TryGetValue(key, out var a))
                {
                    details.Add($"- {what} {key}: {text(b)}");
                }
                else if (!Same(text(a), text(b)))
                {
                    details.Add($"~ {what} {key}: {text(b)} → {text(a)}");
                }
            }
        }

        Parts("column", source.Columns, target.Columns, c => c.Name, ColumnText);
        Parts("index", source.Indexes, target.Indexes, i => i.Kind == IndexKind.Primary ? "PRIMARY" : i.Name, IndexText);
        Parts("foreign key", Local(source.ForeignKeys, sourceSchema), Local(target.ForeignKeys, targetSchema), KeyName, KeyText);
        return details;
    }

    /// <summary>Foreign keys with a reference into their own schema written without it, so the keys of two schemas compare equal.</summary>
    private static List<ModelForeignKey> Local(IEnumerable<ModelForeignKey> keys, string schema) =>
        [.. keys.Select(k => string.Equals(k.ReferencedSchema, schema, StringComparison.OrdinalIgnoreCase) ? Retargeted(k) : k)];

    private static ModelForeignKey Retargeted(ModelForeignKey key)
    {
        var copy = Copy(key);
        copy.ReferencedSchema = null;
        return copy;
    }

    /// <summary>A foreign key by its name, or by its columns when it has none (models read from scripts may not name them).</summary>
    private static string KeyName(ModelForeignKey key) => key.Name.Length > 0 ? key.Name : string.Join(",", key.Columns);

    /// <summary>A plain-text report: the two sides, then each difference with its details.</summary>
    public static string Report(IReadOnlyList<SchemaDifference> differences, string sourceName, string targetName)
    {
        ArgumentNullException.ThrowIfNull(differences);
        var text = new StringBuilder();
        text.Append(CultureInfo.InvariantCulture, $"Schema comparison\nSource: {sourceName}\nTarget: {targetName}\n");
        text.Append(CultureInfo.InvariantCulture, $"Missing in target: {differences.Count(d => d.Change == SchemaChange.Missing)}, only in target: {differences.Count(d => d.Change == SchemaChange.Extra)}, different: {differences.Count(d => d.Change == SchemaChange.Changed)}\n");
        foreach (var difference in differences)
        {
            text.Append(CultureInfo.InvariantCulture, $"\n{difference.Change} {difference.Kind} {difference.Name}\n");
            foreach (var detail in difference.Details)
            {
                text.Append("  ").Append(detail).Append('\n');
            }
        }

        return text.ToString();
    }

    private static T Copy<T>(T value) => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value, ModelFile.Json), ModelFile.Json)!;

    /// <summary>
    /// The script that makes the target schema like the source: missing objects created, changed tables altered (or,
    /// in <see cref="SyncMode.Recreate"/>, every differing object dropped and created), views and routines replaced, and
    /// objects only the target has dropped when asked. Empty when nothing differs.
    /// </summary>
    public static string SyncScript(ModelSchema source, ModelSchema target, IModelSql sql, SqlDialect dialect, SyncOptions options)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(sql);
        ArgumentNullException.ThrowIfNull(dialect);
        ArgumentNullException.ThrowIfNull(options);
        var differences = Compare(source, target);
        var script = new List<string>();
        string Qualified(string name) => $"{dialect.Quote(target.Name)}.{dialect.Quote(name)}";
        if (options.DropExtra)
        {
            foreach (var extra in differences.Where(d => d.Change == SchemaChange.Extra))
            {
                script.Add($"DROP {extra.Kind.ToUpperInvariant()} IF EXISTS {Qualified(extra.Name)};");
            }
        }

        var recreate = options.Mode == SyncMode.Recreate;
        ModelTable Table(string name)
        {
            var table = Copy(source.Table(name)!);
            table.ForeignKeys = Local(table.ForeignKeys, source.Name);
            if (!options.CopyData)
            {
                table.Inserts.Clear();
            }

            return table;
        }

        var copy = new ModelSchema { Name = target.Name };
        foreach (var difference in differences.Where(d => d.Change != SchemaChange.Extra))
        {
            switch (difference.Kind)
            {
                case "table" when recreate || difference.Change == SchemaChange.Missing:
                    copy.Tables.Add(Table(difference.Name));
                    break;
                case "table":
                    var after = Table(difference.Name);
                    var before = Copy(target.Table(difference.Name)!);
                    before.ForeignKeys = Local(before.ForeignKeys, target.Name);
                    after.Name = before.Name;
                    foreach (var column in after.Columns)
                    {
                        column.OldName = before.Column(column.Name)?.Name;
                    }

                    script.Add(sql.AlterScript(target.Name, before, after, new AlterOptions()));
                    break;
                case "view":
                    var view = Copy(source.Views.First(v => string.Equals(v.Name, difference.Name, StringComparison.OrdinalIgnoreCase)));
                    view.Definition = Unqualified(view.Definition, source.Name);
                    copy.Views.Add(view);
                    break;
                default:
                    var routine = Copy(source.Routines.First(r => string.Equals(r.Name, difference.Name, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(r.Kind, difference.Kind, StringComparison.OrdinalIgnoreCase)));
                    routine.Definition = Unqualified(routine.Definition, source.Name);
                    copy.Routines.Add(routine);
                    break;
            }
        }

        if (copy.Tables.Count + copy.Views.Count + copy.Routines.Count > 0)
        {
            var model = new DataModel { Name = target.Name, Schemas = [copy] };
            script.Add(sql.CreateScript(model, new ForwardOptions { DropObjects = true, IncludeInserts = options.CopyData }).TrimEnd());
        }

        return string.Join("\n\n", script.Where(s => s.Length > 0));
    }
}

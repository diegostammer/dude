using System.Globalization;
using System.Text.RegularExpressions;
using Dude.Sdk.Modeling;

namespace Dude.Tools.Modeling;

/// <summary>The relationships the diagram's tools draw.</summary>
public enum RelationshipKind
{
    OneToOne,
    OneToMany,
    OneToOneIdentifying,
    OneToManyIdentifying,
    ManyToMany,
}

/// <summary>
/// Changes to a model the diagram and the catalog make: new objects named from the model's naming templates,
/// relationships that add the foreign key columns they need, and deletes that take the object off every diagram.
/// </summary>
public static partial class ModelEditing
{
    [GeneratedRegex(@"\{(\w+)\}")]
    private static partial Regex Placeholder();

    /// <summary>Fills a naming template: {table}, {column}, {stable}, {scolumn}, {dtable}, {dcolumn}, {n}; unknown ones stay.</summary>
    public static string Expand(string template, IReadOnlyDictionary<string, string> values)
    {
        ArgumentNullException.ThrowIfNull(template);
        ArgumentNullException.ThrowIfNull(values);
        return Placeholder().Replace(template, m => values.TryGetValue(m.Groups[1].Value, out var value) ? value : m.Value);
    }

    /// <summary>The name from the template with {n} empty, else with {n} = 2, 3 … (or "_2", "_3" added), that <paramref name="taken"/> does not hold.</summary>
    public static string Unique(string template, IReadOnlyDictionary<string, string> values, Func<string, bool> taken)
    {
        ArgumentNullException.ThrowIfNull(template);
        ArgumentNullException.ThrowIfNull(taken);
        var with = new Dictionary<string, string>(values, StringComparer.Ordinal) { ["n"] = string.Empty };
        var first = Expand(template, with);
        for (var n = 2; taken(first); n++)
        {
            with["n"] = n.ToString(CultureInfo.InvariantCulture);
            first = template.Contains("{n}", StringComparison.Ordinal) ? Expand(template, with) : Expand(template, values) + "_" + with["n"];
        }

        return first;
    }

    /// <summary>prefix1, prefix2 … : the first that <paramref name="taken"/> does not hold.</summary>
    private static string Numbered(string prefix, Func<string, bool> taken)
    {
        var n = 1;
        while (taken(prefix + n.ToString(CultureInfo.InvariantCulture)))
        {
            n++;
        }

        return prefix + n.ToString(CultureInfo.InvariantCulture);
    }

    private static bool Taken(ModelSchema schema, string name) =>
        schema.Tables.Any(t => t.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) || schema.Views.Any(v => v.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    /// <summary>A new table "table1", "table2" … with a primary key column named and typed by the model's templates.</summary>
    public static ModelTable AddTable(DataModel model, ModelSchema schema, string? name = null)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(schema);
        var options = model.Options;
        name ??= Numbered("table", n => Taken(schema, n));
        var table = new ModelTable { Name = name };
        var key = Expand(options.PrimaryKeyColumn, new Dictionary<string, string> { ["table"] = name });
        table.Columns.Add(new ModelColumn { Name = key, Type = options.PrimaryKeyType, NotNull = true, AutoIncrement = true });
        table.Indexes.Add(new ModelIndex { Name = "PRIMARY", Kind = IndexKind.Primary, Columns = [new() { Column = key }] });
        schema.Tables.Add(table);
        return table;
    }

    /// <summary>A new column named by the model's template, of its default type.</summary>
    public static ModelColumn AddColumn(DataModel model, ModelTable table)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(table);
        var name = Unique(model.Options.ColumnName, new Dictionary<string, string> { ["table"] = table.Name }, n => table.Column(n) is not null);
        var column = new ModelColumn { Name = name, Type = model.Options.ColumnType };
        table.Columns.Add(column);
        return column;
    }

    public static ModelView AddView(ModelSchema schema)
    {
        ArgumentNullException.ThrowIfNull(schema);
        var view = new ModelView { Name = Numbered("view", n => Taken(schema, n)) };
        schema.Views.Add(view);
        return view;
    }

    public static ModelRoutineGroup AddRoutineGroup(ModelSchema schema)
    {
        ArgumentNullException.ThrowIfNull(schema);
        var group = new ModelRoutineGroup
        {
            Name = Numbered("routines", n => schema.RoutineGroups.Any(g => g.Name.Equals(n, StringComparison.OrdinalIgnoreCase))),
        };
        schema.RoutineGroups.Add(group);
        return group;
    }

    /// <summary>
    /// A relationship from <paramref name="child"/> (the referencing table) to <paramref name="parent"/>: foreign key columns
    /// copied from the parent's primary key (NOT NULL), an index on them (unique for 1:1), and, when identifying, the columns
    /// join the child's primary key. Many-to-many makes an associative table with identifying keys to both and returns it.
    /// </summary>
    public static ModelTable Relate(DataModel model, RelationshipKind kind, ModelSchema childSchema, ModelTable child, ModelSchema parentSchema, ModelTable parent)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(childSchema);
        ArgumentNullException.ThrowIfNull(child);
        ArgumentNullException.ThrowIfNull(parentSchema);
        ArgumentNullException.ThrowIfNull(parent);
        if (kind == RelationshipKind.ManyToMany)
        {
            var name = Unique(model.Options.AssociativeTable, new Dictionary<string, string> { ["stable"] = child.Name, ["dtable"] = parent.Name }, n => Taken(childSchema, n));
            var link = new ModelTable { Name = name };
            childSchema.Tables.Add(link);
            link.Indexes.Add(new ModelIndex { Name = "PRIMARY", Kind = IndexKind.Primary });
            AddKey(model, childSchema, link, childSchema, child, oneToOne: false, identifying: true);
            AddKey(model, childSchema, link, parentSchema, parent, oneToOne: false, identifying: true);
            return link;
        }

        AddKey(model, childSchema, child, parentSchema, parent, kind is RelationshipKind.OneToOne or RelationshipKind.OneToOneIdentifying,
            kind is RelationshipKind.OneToOneIdentifying or RelationshipKind.OneToManyIdentifying);
        return child;
    }

    private static void AddKey(DataModel model, ModelSchema childSchema, ModelTable child, ModelSchema parentSchema, ModelTable parent, bool oneToOne, bool identifying)
    {
        var options = model.Options;
        var parentKey = parent.PrimaryKey?.Columns.Select(c => parent.Column(c.Column)).OfType<ModelColumn>().ToList() ?? [];
        if (parentKey.Count == 0)
        {
            // A parent without a primary key gets one first.
            var id = Expand(options.PrimaryKeyColumn, new Dictionary<string, string> { ["table"] = parent.Name });
            var column = parent.Column(id) ?? new ModelColumn { Name = id, Type = options.PrimaryKeyType, NotNull = true };
            if (!parent.Columns.Contains(column))
            {
                parent.Columns.Insert(0, column);
            }

            parent.Indexes.RemoveAll(i => i.Kind == IndexKind.Primary);
            parent.Indexes.Insert(0, new ModelIndex { Name = "PRIMARY", Kind = IndexKind.Primary, Columns = [new() { Column = id }] });
            parentKey = [column];
        }

        var key = new ModelForeignKey
        {
            Name = Unique(options.ForeignKeyName, new Dictionary<string, string> { ["stable"] = child.Name, ["dtable"] = parent.Name },
                n => childSchema.Tables.Any(t => t.ForeignKeys.Any(k => k.Name.Equals(n, StringComparison.OrdinalIgnoreCase)))),
            ReferencedSchema = parentSchema == childSchema ? null : parentSchema.Name,
            ReferencedTable = parent.Name,
            OnDelete = options.ForeignKeyOnDelete,
            OnUpdate = options.ForeignKeyOnUpdate,
            OneToOne = oneToOne,
            Identifying = identifying,
        };
        foreach (var referenced in parentKey)
        {
            var name = Unique(options.ForeignKeyColumn, new Dictionary<string, string>
            {
                ["stable"] = child.Name,
                ["dtable"] = parent.Name,
                ["dcolumn"] = referenced.Name,
                ["column"] = referenced.Name,
                ["table"] = parent.Name,
            }, n => child.Column(n) is not null);
            child.Columns.Add(new ModelColumn { Name = name, Type = referenced.Type, Unsigned = referenced.Unsigned, NotNull = true });
            key.Columns.Add(name);
            key.ReferencedColumns.Add(referenced.Name);
        }

        if (identifying)
        {
            var primary = child.PrimaryKey;
            if (primary is null)
            {
                primary = new ModelIndex { Name = "PRIMARY", Kind = IndexKind.Primary };
                child.Indexes.Insert(0, primary);
            }

            primary.Columns.AddRange(key.Columns.Select(c => new ModelIndexColumn { Column = c }));
        }

        if (!identifying || oneToOne)
        {
            child.Indexes.Add(new ModelIndex
            {
                Name = Unique(options.IndexName, new Dictionary<string, string> { ["table"] = child.Name, ["column"] = key.Name }, n => child.Indexes.Any(i => i.Name.Equals(n, StringComparison.OrdinalIgnoreCase))),
                Kind = oneToOne ? IndexKind.Unique : IndexKind.Index,
                Columns = [.. key.Columns.Select(c => new ModelIndexColumn { Column = c })],
            });
        }

        child.ForeignKeys.Add(key);
    }

    /// <summary>A relationship over columns the child already has: they reference the parent's primary key, in order.</summary>
    public static ModelForeignKey? RelateExisting(DataModel model, ModelSchema childSchema, ModelTable child, IReadOnlyList<string> columns, ModelSchema parentSchema, ModelTable parent)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(childSchema);
        ArgumentNullException.ThrowIfNull(child);
        ArgumentNullException.ThrowIfNull(columns);
        ArgumentNullException.ThrowIfNull(parentSchema);
        ArgumentNullException.ThrowIfNull(parent);
        var referenced = parent.PrimaryKey?.Columns.Select(c => c.Column).ToList() ?? [];
        if (referenced.Count == 0 || referenced.Count != columns.Count || columns.Any(c => child.Column(c) is null))
        {
            return null;
        }

        var key = new ModelForeignKey
        {
            Name = Unique(model.Options.ForeignKeyName, new Dictionary<string, string> { ["stable"] = child.Name, ["dtable"] = parent.Name },
                n => childSchema.Tables.Any(t => t.ForeignKeys.Any(k => k.Name.Equals(n, StringComparison.OrdinalIgnoreCase)))),
            Columns = [.. columns],
            ReferencedSchema = parentSchema == childSchema ? null : parentSchema.Name,
            ReferencedTable = parent.Name,
            ReferencedColumns = referenced,
            OnDelete = model.Options.ForeignKeyOnDelete,
            OnUpdate = model.Options.ForeignKeyOnUpdate,
            Mandatory = columns.All(c => child.Column(c)!.NotNull),
            Identifying = columns.All(child.IsPrimary),
        };
        child.ForeignKeys.Add(key);
        return key;
    }

    /// <summary>The table a foreign key references, with its schema, or null.</summary>
    public static (ModelSchema Schema, ModelTable Table)? Referenced(DataModel model, ModelSchema schema, ModelForeignKey key)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(key);
        var owner = key.ReferencedSchema is null ? schema : model.Schemas.FirstOrDefault(s => s.Name.Equals(key.ReferencedSchema, StringComparison.OrdinalIgnoreCase));
        return owner?.Table(key.ReferencedTable) is { } table ? (owner, table) : null;
    }

    /// <summary>Renames a table and the foreign keys that reference it.</summary>
    public static void RenameTable(DataModel model, ModelSchema schema, ModelTable table, string name)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(table);
        foreach (var (owner, other) in model.AllTables())
        {
            foreach (var key in other.ForeignKeys.Where(k => Referenced(model, owner, k) is { } r && r.Table == table))
            {
                key.ReferencedTable = name;
            }
        }

        table.Name = name;
    }

    /// <summary>
    /// Deletes a schema, table, view, routine, routine group or data type (by id): foreign keys that reference a deleted
    /// table go too, and so do the object's figures on every diagram.
    /// </summary>
    public static bool Delete(DataModel model, string id)
    {
        ArgumentNullException.ThrowIfNull(model);
        var removed = new List<string> { id };
        var found = false;
        foreach (var schema in model.Schemas.ToList())
        {
            if (schema.Id == id)
            {
                removed.AddRange(schema.Tables.Select(t => t.Id).Concat(schema.Views.Select(v => v.Id)).Concat(schema.RoutineGroups.Select(g => g.Id)));
                foreach (var table in schema.Tables.ToList())
                {
                    DropReferences(model, table);
                }

                model.Schemas.Remove(schema);
                found = true;
                continue;
            }

            if (schema.Tables.FirstOrDefault(t => t.Id == id) is { } dropped)
            {
                DropReferences(model, dropped);
                schema.Tables.Remove(dropped);
                found = true;
            }

            found |= schema.Views.RemoveAll(v => v.Id == id) > 0;
            found |= schema.RoutineGroups.RemoveAll(g => g.Id == id) > 0;
            found |= schema.Sequences.RemoveAll(q => q.Id == id) > 0;
            found |= schema.Synonyms.RemoveAll(y => y.Id == id) > 0;
            if (schema.Routines.FirstOrDefault(r => r.Id == id) is { } routine)
            {
                schema.Routines.Remove(routine);
                foreach (var group in schema.RoutineGroups)
                {
                    group.Routines.Remove(routine.Name);
                }

                found = true;
            }
        }

        found |= model.DataTypes.RemoveAll(t => t.Id == id) > 0;
        foreach (var diagram in model.Diagrams)
        {
            diagram.Figures.RemoveAll(f => f.ObjectId is { } objectId && f.ModelFile is null && removed.Contains(objectId));
        }

        return found;
    }

    private static void DropReferences(DataModel model, ModelTable table)
    {
        foreach (var (owner, other) in model.AllTables())
        {
            other.ForeignKeys.RemoveAll(k => other != table && Referenced(model, owner, k) is { } r && r.Table == table);
        }
    }

    /// <summary>Removes one figure (a drawing, or a model object's box: the object stays in the model).</summary>
    public static void RemoveFigure(ModelDiagram diagram, DiagramFigure figure)
    {
        ArgumentNullException.ThrowIfNull(diagram);
        ArgumentNullException.ThrowIfNull(figure);
        diagram.Figures.Remove(figure);
        foreach (var other in diagram.Figures.Where(f => f.Layer == figure.Id))
        {
            other.Layer = null;
        }
    }

    /// <summary>Parses a table template's columns: one per line, "name TYPE [PK] [NN] [UQ] [AI] [UN] [ZF] [B] [DEFAULT value]".</summary>
    public static ModelTable FromTemplate(string name, string columns)
    {
        ArgumentNullException.ThrowIfNull(columns);
        var table = new ModelTable { Name = name };
        foreach (var line in columns.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var words = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var column = new ModelColumn { Name = words[0], Type = words.Length > 1 ? words[1].ToUpperInvariant() : "INT" };
            for (var i = 2; i < words.Length; i++)
            {
                switch (words[i].ToUpperInvariant())
                {
                    case "PK":
                        column.NotNull = true;
                        (table.PrimaryKey ?? Add(table.Indexes, new ModelIndex { Name = "PRIMARY", Kind = IndexKind.Primary })).Columns.Add(new() { Column = column.Name });
                        break;
                    case "NN":
                        column.NotNull = true;
                        break;
                    case "UQ":
                        table.Indexes.Add(new ModelIndex { Name = column.Name + "_UNIQUE", Kind = IndexKind.Unique, Columns = [new() { Column = column.Name }] });
                        break;
                    case "AI":
                        column.AutoIncrement = true;
                        break;
                    case "UN":
                        column.Unsigned = true;
                        break;
                    case "ZF":
                        column.ZeroFill = true;
                        break;
                    case "B":
                        column.Binary = true;
                        break;
                    case "DEFAULT":
                        column.Default = string.Join(' ', words.Skip(i + 1));
                        i = words.Length;
                        break;
                }
            }

            table.Columns.Add(column);
        }

        return table;
    }

    private static T Add<T>(List<T> list, T item)
    {
        list.Insert(0, item);
        return item;
    }
}

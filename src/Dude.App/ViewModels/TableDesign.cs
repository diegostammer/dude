using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.Sdk.Modeling;
using Dude.Sdk.Sessions;
using Dude.Tools.Modeling;

namespace Dude.App.ViewModels;

/// <summary>Base of the table designer's rows: every change is announced (undo) and reported (redraw, ALTER preview).</summary>
public abstract class DesignRow(TableDesignViewModel owner) : ObservableObject
{
    protected TableDesignViewModel Owner { get; } = owner;

    /// <summary>The designer the row belongs to (what its engine offers).</summary>
    public TableDesignViewModel Designer => Owner;

    protected void Set<T>(T current, T value, Action<T> apply, string label)
    {
        if (!EqualityComparer<T>.Default.Equals(current, value))
        {
            Owner.Edit(label, () => apply(value));
            OnPropertyChanged(string.Empty);
        }
    }

    protected static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    /// <summary>Shows the row again (the designer's settings it depends on changed).</summary>
    public void Refresh() => OnPropertyChanged(string.Empty);
}

/// <summary>A column: name, type and its flags (PK, NN, UQ, B, UN, ZF, AI, G), default, comment and more.</summary>
public sealed class ColumnRow(TableDesignViewModel owner, ModelColumn column) : DesignRow(owner)
{
    public ModelColumn Column => column;

    public IReadOnlyList<string> DataTypes => Owner.DataTypes;

    private ModelTable Table => Owner.Table;

    public string Name
    {
        get => column.Name;
        set => Set(column.Name, value.Trim(), v =>
        {
            // Keys and indexes follow the column's new name.
            foreach (var part in Table.Indexes.SelectMany(i => i.Columns).Where(p => p.Column == column.Name))
            {
                part.Column = v;
            }

            foreach (var key in Table.ForeignKeys)
            {
                key.Columns = [.. key.Columns.Select(c => c == column.Name ? v : c)];
            }

            column.Name = v;
        }, Loc.Instance["Explorer.Rename"]);
    }

    public string Type { get => column.Type; set => Set(column.Type, value.Trim().ToUpperInvariant(), v => column.Type = v, Loc.Instance["Properties.DataType"]); }

    public bool PrimaryKey
    {
        get => Table.IsPrimary(column.Name);
        set => Set(PrimaryKey, value, v =>
        {
            var primary = Table.PrimaryKey;
            if (v)
            {
                column.NotNull = true;
                if (primary is null)
                {
                    Table.Indexes.Insert(0, new ModelIndex { Name = "PRIMARY", Kind = IndexKind.Primary, Columns = [new() { Column = column.Name }] });
                }
                else
                {
                    primary.Columns.Add(new ModelIndexColumn { Column = column.Name });
                }
            }
            else
            {
                primary!.Columns.RemoveAll(c => c.Column == column.Name);
                if (primary.Columns.Count == 0)
                {
                    Table.Indexes.Remove(primary);
                }
            }
        }, Loc.Instance["Model.Flag.PK"]);
    }

    public bool NotNull { get => column.NotNull; set => Set(column.NotNull, value, v => column.NotNull = v, Loc.Instance["Model.Flag.NN"]); }

    public bool Unique
    {
        get => Table.IsUnique(column.Name);
        set => Set(Unique, value, v =>
        {
            if (v)
            {
                // SQL Server names keys per schema: the table's name keeps them apart.
                var name = Owner.HasClustered ? $"UQ_{Table.Name}_{column.Name}" : column.Name + "_UNIQUE";
                Table.Indexes.Add(new ModelIndex { Name = name, Kind = IndexKind.Unique, Columns = [new() { Column = column.Name }] });
            }
            else
            {
                Table.Indexes.RemoveAll(i => i.Kind == IndexKind.Unique && i.Columns.Count == 1 && i.Columns[0].Column == column.Name);
            }
        }, Loc.Instance["Model.Flag.UQ"]);
    }

    public bool Binary { get => column.Binary; set => Set(column.Binary, value, v => column.Binary = v, Loc.Instance["Model.Flag.B"]); }

    public bool Unsigned { get => column.Unsigned; set => Set(column.Unsigned, value, v => column.Unsigned = v, Loc.Instance["Model.Flag.UN"]); }

    public bool ZeroFill { get => column.ZeroFill; set => Set(column.ZeroFill, value, v => column.ZeroFill = v, Loc.Instance["Model.Flag.ZF"]); }

    public bool AutoIncrement { get => column.AutoIncrement; set => Set(column.AutoIncrement, value, v => column.AutoIncrement = v, Loc.Instance["Model.Flag.AI"]); }

    public bool Generated
    {
        get => column.Generated is not null;
        set => Set(Generated, value, v => column.Generated = v ? column.Generated ?? "NULL" : null, Loc.Instance["Model.Flag.G"]);
    }

    public string Expression { get => column.Generated ?? string.Empty; set => Set(column.Generated, Blank(value), v => column.Generated = v, Loc.Instance["Properties.Generated"]); }

    public bool Stored { get => column.Stored; set => Set(column.Stored, value, v => column.Stored = v, Loc.Instance["Properties.Generated"]); }

    public string Default { get => column.Default ?? string.Empty; set => Set(column.Default, Blank(value), v => column.Default = v, Loc.Instance["Properties.Default"]); }

    public string OnUpdate { get => column.OnUpdate ?? string.Empty; set => Set(column.OnUpdate, Blank(value), v => column.OnUpdate = v, Loc.Instance["Properties.OnUpdate"]); }

    public string Charset { get => column.Charset ?? string.Empty; set => Set(column.Charset, Blank(value), v => column.Charset = v, Loc.Instance["Design.Field.charset"]); }

    public string Collation { get => column.Collation ?? string.Empty; set => Set(column.Collation, Blank(value), v => column.Collation = v, Loc.Instance["Design.Field.collation"]); }

    public string Comment { get => column.Comment ?? string.Empty; set => Set(column.Comment, Blank(value), v => column.Comment = v, Loc.Instance["Design.Field.comment"]); }

    /// <summary>Whether the identity's start and step show: the engine has them and the column is an identity.</summary>
    public bool ShowsIdentity => Owner.HasIdentityOptions && column.AutoIncrement;

    public string IdentitySeed { get => column.IdentitySeed ?? string.Empty; set => Set(column.IdentitySeed, Blank(value), v => column.IdentitySeed = v, Loc.Instance["Properties.Identity"]); }

    public string IdentityIncrement { get => column.IdentityIncrement ?? string.Empty; set => Set(column.IdentityIncrement, Blank(value), v => column.IdentityIncrement = v, Loc.Instance["Properties.Identity"]); }

    public bool Sparse { get => column.Sparse; set => Set(column.Sparse, value, v => column.Sparse = v, Loc.Instance["Model.Sparse"]); }

    /// <summary>"", "ROW START" or "ROW END": the column is a system-time period column.</summary>
    public static IReadOnlyList<string> Periods { get; } = ["", "ROW START", "ROW END"];

    public string Period { get => column.GeneratedAlways ?? string.Empty; set => Set(column.GeneratedAlways, Blank(value), v => column.GeneratedAlways = v, Loc.Instance["Model.Period"]); }

    public bool Hidden { get => column.Hidden; set => Set(column.Hidden, value, v => column.Hidden = v, Loc.Instance["Model.Hidden"]); }

    /// <summary>The column's name holds the text of the column search (case ignored).</summary>
    public bool Matches => Owner.ColumnFilter.Length == 0 || column.Name.Contains(Owner.ColumnFilter, StringComparison.OrdinalIgnoreCase);

    // Accessible names of the row's check boxes: the flag and the column.
    public string PrimaryKeyName => $"{Loc.Instance["Model.Flag.PK"]} {column.Name}";

    public string NotNullName => $"{Loc.Instance["Model.Flag.NN"]} {column.Name}";

    public string UniqueName => $"{Loc.Instance["Model.Flag.UQ"]} {column.Name}";

    public string BinaryName => $"{Loc.Instance["Model.Flag.B"]} {column.Name}";

    public string UnsignedName => $"{Loc.Instance["Model.Flag.UN"]} {column.Name}";

    public string ZeroFillName => $"{Loc.Instance["Model.Flag.ZF"]} {column.Name}";

    public string AutoIncrementName => $"{Loc.Instance["Model.Flag.AI"]} {column.Name}";

    public string GeneratedName => $"{Loc.Instance["Model.Flag.G"]} {column.Name}";
}

/// <summary>An index: kind, columns (with prefix lengths and DESC), method, key block size, parser, visibility and comment.</summary>
public sealed class IndexRow(TableDesignViewModel owner, ModelIndex index) : DesignRow(owner)
{
    public ModelIndex Index => index;

    /// <summary>The kinds of index the engine offers.</summary>
    public IReadOnlyList<string> Kinds => Owner.IndexKinds;

    /// <summary>"", CLUSTERED or NONCLUSTERED (SQL Server).</summary>
    public static IReadOnlyList<string> Clusterings { get; } = ["", "CLUSTERED", "NONCLUSTERED"];

    public string Clustering
    {
        get => index.Clustered switch { true => "CLUSTERED", false => "NONCLUSTERED", _ => string.Empty };
        set => Set(index.Clustered, value switch { "CLUSTERED" => true, "NONCLUSTERED" => false, _ => (bool?)null }, v => index.Clustered = v, Loc.Instance["Model.Clustered"]);
    }

    /// <summary>INCLUDE columns, separated by commas.</summary>
    public string Included
    {
        get => string.Join(", ", index.Included);
        set => Set(Included, value, v => index.Included = [.. v.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)], Loc.Instance["Design.Field.include"]);
    }

    public string Filter { get => index.Filter ?? string.Empty; set => Set(index.Filter, Blank(value), v => index.Filter = v, Loc.Instance["Model.IndexFilter"]); }

    public string BucketCount
    {
        get => index.BucketCount?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
        set => Set(index.BucketCount, int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) && n > 0 ? n : (int?)null, v => index.BucketCount = v, Loc.Instance["Model.BucketCount"]);
    }

    public string Options { get => index.Options ?? string.Empty; set => Set(index.Options, Blank(value), v => index.Options = v, Loc.Instance["Model.IndexOptions"]); }

    public static IReadOnlyList<string> Methods { get; } = ["", "BTREE", "HASH"];

    public string Name { get => index.Name; set => Set(index.Name, value.Trim(), v => index.Name = v, Loc.Instance["Explorer.Rename"]); }

    public string Kind { get => index.Kind.ToString(); set => Set(index.Kind, Enum.Parse<IndexKind>(value), v => index.Kind = v, Loc.Instance["Properties.Kind"]); }

    /// <summary>The columns as "name(10) DESC, other".</summary>
    public string Columns
    {
        get => string.Join(", ", index.Columns.Select(c => c.Column + (c.Length is { } n ? $"({n.ToString(CultureInfo.InvariantCulture)})" : string.Empty) + (c.Descending ? " DESC" : string.Empty)));
        set => Set(Columns, value, v => index.Columns = [.. v.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(CatalogImport.Part)], Loc.Instance["Explorer.Columns"]);
    }

    public string Using { get => index.Using ?? string.Empty; set => Set(index.Using, Blank(value), v => index.Using = v, Loc.Instance["Design.Field.using"]); }

    public string KeyBlockSize { get => index.KeyBlockSize ?? string.Empty; set => Set(index.KeyBlockSize, Blank(value), v => index.KeyBlockSize = v, Loc.Instance["Design.Field.keyBlockSize"]); }

    public string Parser { get => index.Parser ?? string.Empty; set => Set(index.Parser, Blank(value), v => index.Parser = v, Loc.Instance["Design.Field.parser"]); }

    public bool Visible { get => index.Visible; set => Set(index.Visible, value, v => index.Visible = v, Loc.Instance["Design.Field.visible"]); }

    public string Comment { get => index.Comment ?? string.Empty; set => Set(index.Comment, Blank(value), v => index.Comment = v, Loc.Instance["Design.Field.comment"]); }

    public string Summary => $"{index.Name} ({Columns})";
}

/// <summary>A foreign key: its columns, the referenced table and columns, and the ON DELETE / ON UPDATE rules.</summary>
public sealed class ForeignKeyRow(TableDesignViewModel owner, ModelForeignKey key) : DesignRow(owner)
{
    public ModelForeignKey Key => key;

    public IReadOnlyList<string> TableNames => Owner.TableNames;

    /// <summary>ON DELETE and ON UPDATE rules of the engine ("" for its default).</summary>
    public IReadOnlyList<string> Rules => Owner.ReferentialActions;

    public string Name { get => key.Name; set => Set(key.Name, value.Trim(), v => key.Name = v, Loc.Instance["Explorer.Rename"]); }

    public string Columns
    {
        get => string.Join(", ", key.Columns);
        set => Set(Columns, value, v => key.Columns = [.. v.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)], Loc.Instance["Explorer.Columns"]);
    }

    /// <summary>The referenced table as "schema.table" (or just "table" in the same schema).</summary>
    public string ReferencedTable
    {
        get => key.ReferencedSchema is { } schema ? $"{schema}.{key.ReferencedTable}" : key.ReferencedTable;
        set => Set(ReferencedTable, value.Trim(), v =>
        {
            var parts = v.Split('.', 2);
            (key.ReferencedSchema, key.ReferencedTable) = parts.Length == 2 && parts[0] != Owner.SchemaName ? (parts[0], parts[1]) : (null, parts[^1]);
            if (key.ReferencedColumns.Count == 0 && Owner.Resolve(v) is { } parent && parent.Table.PrimaryKey is { } primary)
            {
                key.ReferencedColumns = [.. primary.Columns.Select(c => c.Column)];
            }
        }, Loc.Instance["Properties.References"]);
    }

    public string ReferencedColumns
    {
        get => string.Join(", ", key.ReferencedColumns);
        set => Set(ReferencedColumns, value, v => key.ReferencedColumns = [.. v.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)], Loc.Instance["Properties.References"]);
    }

    public string OnDelete { get => key.OnDelete ?? string.Empty; set => Set(key.OnDelete, Blank(value), v => key.OnDelete = v, Loc.Instance["Properties.OnDelete"]); }

    public string OnUpdate { get => key.OnUpdate ?? string.Empty; set => Set(key.OnUpdate, Blank(value), v => key.OnUpdate = v, Loc.Instance["Properties.OnUpdate"]); }

    public string Summary => $"{key.Name}: ({Columns}) → {ReferencedTable} ({ReferencedColumns})";
}

/// <summary>A check constraint.</summary>
public sealed class CheckRow(TableDesignViewModel owner, ModelCheck check) : DesignRow(owner)
{
    public ModelCheck Check => check;

    public string Name { get => check.Name; set => Set(check.Name, value.Trim(), v => check.Name = v, Loc.Instance["Explorer.Rename"]); }

    public string Expression { get => check.Expression; set => Set(check.Expression, value.Trim(), v => check.Expression = v, Loc.Instance["Properties.Expression"]); }

    public bool Enforced { get => check.Enforced; set => Set(check.Enforced, value, v => check.Enforced = v, Loc.Instance["Model.Enforced"]); }

    public string Summary => $"{check.Name}: {check.Expression}";
}

/// <summary>A trigger of the table, per timing and event.</summary>
public sealed class TriggerRow(TableDesignViewModel owner, ModelTrigger trigger) : DesignRow(owner)
{
    public ModelTrigger Trigger => trigger;

    public IReadOnlyList<string> Timings => Owner.TriggerTimings;

    public IReadOnlyList<string> Events => Owner.TriggerEvents;

    public string Name { get => trigger.Name; set => Set(trigger.Name, value.Trim(), v => trigger.Name = v, Loc.Instance["Explorer.Rename"]); }

    public string Timing { get => trigger.Timing; set => Set(trigger.Timing, value, v => trigger.Timing = v, Loc.Instance["Design.Field.timing"]); }

    public string Event { get => trigger.Event; set => Set(trigger.Event, value, v => trigger.Event = v, Loc.Instance["Design.Field.event"]); }

    /// <summary>FOLLOWS other or PRECEDES other, or empty.</summary>
    public string Order { get => trigger.Order ?? string.Empty; set => Set(trigger.Order, Blank(value), v => trigger.Order = v, Loc.Instance["Design.Field.order"]); }

    public string Body { get => trigger.Body; set => Set(trigger.Body, value, v => trigger.Body = v, Loc.Instance["Design.Field.body"]); }

    public string Summary => $"{trigger.Name} ({trigger.Timing} {trigger.Event})";
}

/// <summary>A partition: name, VALUES clause and comment.</summary>
public sealed class PartitionRow(TableDesignViewModel owner, ModelPartition partition) : DesignRow(owner)
{
    public ModelPartition Partition => partition;

    public string Name { get => partition.Name; set => Set(partition.Name, value.Trim(), v => partition.Name = v, Loc.Instance["Explorer.Rename"]); }

    /// <summary>LESS THAN (100), IN (1, 2)…</summary>
    public string Values { get => partition.Values; set => Set(partition.Values, value.Trim(), v => partition.Values = v, Loc.Instance["Design.Field.values"]); }

    public string Comment { get => partition.Comment ?? string.Empty; set => Set(partition.Comment, Blank(value), v => partition.Comment = v, Loc.Instance["Design.Field.comment"]); }

    public string Summary => $"{partition.Name} {partition.Values}";
}

/// <summary>A node of the structure tree: a group (columns, indexes…) or one of its items.</summary>
public sealed record StructureNode(string Name, int Tab, object? Item, IReadOnlyList<StructureNode> Children)
{
    /// <summary>Whether two trees show the same names and items.</summary>
    public static bool Same(IReadOnlyList<StructureNode> a, IReadOnlyList<StructureNode> b) =>
        a.Count == b.Count && a.Zip(b).All(p => p.First.Name == p.Second.Name && ReferenceEquals(p.First.Item, p.Second.Item) && Same(p.First.Children, p.Second.Children));
}

/// <summary>
/// The table designer, for model tables and live ones: columns as a grid with their flags, indexes, foreign keys,
/// checks, triggers, partitioning, options and rows to insert; a structure tree; a column menu (defaults, move, copy,
/// paste). Every change is announced before (undo) and reported after (redraw, ALTER preview).
/// </summary>
public sealed partial class TableDesignViewModel : ObservableObject
{
    private static ModelColumn? _copied;
    private readonly Action<string> _changing;
    private readonly Action _changed;
    private readonly Func<IReadOnlyList<string>> _tables;

    public TableDesignViewModel(ModelTable table, IModelSql sql, Func<IReadOnlyList<string>> tables, Action<string> changing, Action changed, string? version = null)
    {
        ArgumentNullException.ThrowIfNull(sql);
        Table = table;
        Sql = sql;
        DataTypes = sql.DataTypesFor(version);
        Engines = sql.StorageEngines;
        IndexKinds = [.. Enum.GetValues<IndexKind>().Where(k => k switch
        {
            IndexKind.FullText or IndexKind.Spatial => Has(ModelFeatures.FullTextSpatial),
            IndexKind.Columnstore => Has(ModelFeatures.Columnstore),
            IndexKind.Json or IndexKind.Vector => Has(ModelFeatures.JsonVectorIndexes),
            _ => true,
        }).Select(k => k.ToString())];
        // The lists are read once: a list made anew on each read would make the drop-downs lose their choice.
        ReferentialActions = ["", .. sql.ReferentialActions];
        TriggerTimings = sql.TriggerTimings;
        PartitionMethods = sql.PartitionMethods;
        DefaultValues = sql.DefaultValues;
        TriggerEvents = Has(ModelFeatures.TriggerOrder) ? ["INSERT", "UPDATE", "DELETE"] : ["INSERT", "UPDATE", "DELETE", "INSERT, UPDATE", "INSERT, DELETE", "UPDATE, DELETE", "INSERT, UPDATE, DELETE"];
        _tables = tables;
        _changing = changing;
        _changed = changed;
        Refresh();
    }

    public ModelTable Table { get; private set; }

    /// <summary>The schema the table is in (foreign keys to other schemas name theirs).</summary>
    public string? SchemaName { get; set; }

    /// <summary>Name templates of new columns and keys (the model's, or the defaults).</summary>
    public ModelOptions Naming { get; set; } = new();

    /// <summary>Finds a table by "schema.table" or "table" (for referenced primary keys).</summary>
    public Func<string, (string Schema, ModelTable Table)?> Resolve { get; set; } = _ => null;

    public IReadOnlyList<string> DataTypes { get; }

    public IReadOnlyList<string> Engines { get; }

    /// <summary>The engine's model SQL: what it offers decides what the designer shows.</summary>
    public IModelSql Sql { get; }

    private bool Has(ModelFeatures feature) => Sql.Features.HasFlag(feature);

    public IReadOnlyList<string> IndexKinds { get; }

    public IReadOnlyList<string> ReferentialActions { get; }

    public IReadOnlyList<string> TriggerTimings { get; }

    public IReadOnlyList<string> TriggerEvents { get; }

    public IReadOnlyList<string> PartitionMethods { get; }

    public IReadOnlyList<string> DefaultValues { get; }

    /// <summary>The default menu offers CURRENT_TIMESTAMP (MySQL, MariaDB).</summary>
    public bool OffersCurrentTimestamp => DefaultValues.Contains("CURRENT_TIMESTAMP");

    /// <summary>The default menu offers GETDATE(), SYSUTCDATETIME() and NEWID() (SQL Server).</summary>
    public bool OffersServerFunctions => DefaultValues.Contains("NEWID()");

    // What the engine offers (the view shows only these).
    public bool HasNumericFlags => Has(ModelFeatures.NumericFlags);

    public bool HasCharsets => Has(ModelFeatures.Charsets);

    public bool HasOnUpdate => Has(ModelFeatures.OnUpdate);

    public bool HasIdentityOptions => Has(ModelFeatures.IdentityOptions);

    public bool HasSparse => Has(ModelFeatures.Sparse);

    public bool HasIndexOptions => Has(ModelFeatures.IndexOptions);

    public bool HasIndexMethods => Has(ModelFeatures.IndexMethods) || Table.MemoryOptimized;

    public bool HasClustered => Has(ModelFeatures.Clustered);

    public bool HasIncludedColumns => Has(ModelFeatures.IncludedColumns);

    public bool HasFilteredIndexes => Has(ModelFeatures.FilteredIndexes);

    /// <summary>Whether indexes take further options as SQL (a JSON index's paths, a vector index's metric).</summary>
    public bool HasIndexExtras => Has(ModelFeatures.JsonVectorIndexes);

    public bool HasStorageEngines => Has(ModelFeatures.StorageEngines);

    public bool HasMemoryOptimized => Has(ModelFeatures.MemoryOptimized);

    public bool HasTemporal => Has(ModelFeatures.Temporal);

    public bool HasGraph => Has(ModelFeatures.Graph);

    public bool HasFilegroups => Has(ModelFeatures.Filegroups);

    public bool HasSubpartitions => Has(ModelFeatures.Partitioning);

    public bool HasPartitionSchemes => Has(ModelFeatures.PartitionSchemes);

    public bool HasUnenforcedChecks => Has(ModelFeatures.UnenforcedChecks);

    public bool HasTriggerOrder => Has(ModelFeatures.TriggerOrder);

    /// <summary>Columns shown: those whose name holds this text.</summary>
    [ObservableProperty]
    public partial string ColumnFilter { get; set; } = string.Empty;

    partial void OnColumnFilterChanged(string value)
    {
        foreach (var row in Columns)
        {
            row.Refresh();
        }
    }

    /// <summary>Tables a foreign key can reference.</summary>
    public IReadOnlyList<string> TableNames => _tables();

    /// <summary>Runs a change: announced, done, reported.</summary>
    public void Edit(string label, Action change)
    {
        ArgumentNullException.ThrowIfNull(change);
        _changing(label);
        change();
        _changed();
        RefreshStructure();
    }

    /// <summary>Shows another table (the live designer after a reload).</summary>
    public void Show(ModelTable table)
    {
        Table = table;
        Refresh();
    }

    /// <summary>Rebuilds the rows from the table.</summary>
    public void Refresh()
    {
        // The rows are made again; the selection stays on the same column, index, key, check, trigger or partition.
        var column = SelectedColumn?.Column.Name;
        var index = SelectedIndex?.Index;
        var key = SelectedForeignKey?.Key;
        var check = SelectedCheck?.Check;
        var trigger = SelectedTrigger?.Trigger;
        var partition = SelectedPartition?.Partition;
        Sync(Columns, Table.Columns, r => r.Column, c => new ColumnRow(this, c));
        Sync(Indexes, Table.Indexes, r => r.Index, i => new IndexRow(this, i));
        Sync(ForeignKeys, Table.ForeignKeys, r => r.Key, k => new ForeignKeyRow(this, k));
        Sync(Checks, Table.Checks, r => r.Check, c => new CheckRow(this, c));
        Sync(Triggers, Table.Triggers, r => r.Trigger, t => new TriggerRow(this, t));
        Sync(Partitions, Table.Partitioning?.Partitions ?? [], r => r.Partition, p => new PartitionRow(this, p));
        SelectedColumn = Columns.FirstOrDefault(c => c.Column.Name == column);
        SelectedIndex = Indexes.FirstOrDefault(i => i.Index == index);
        SelectedForeignKey = ForeignKeys.FirstOrDefault(k => k.Key == key);
        SelectedCheck = Checks.FirstOrDefault(c => c.Check == check);
        SelectedTrigger = Triggers.FirstOrDefault(t => t.Trigger == trigger);
        SelectedPartition = Partitions.FirstOrDefault(p => p.Partition == partition);
        RefreshStructure();
        OnPropertyChanged(string.Empty);
    }

    /// <summary>
    /// Makes the rows follow the table's objects. A row whose object is still there is kept and shown again: a click
    /// that commits a field (which refreshes the rows) as it presses another row still selects that row.
    /// </summary>
    private static void Sync<TRow, TItem>(ObservableCollection<TRow> list, IReadOnlyList<TItem> items, Func<TRow, TItem> itemOf, Func<TItem, TRow> make)
        where TRow : DesignRow
        where TItem : class
    {
        for (var i = 0; i < items.Count; i++)
        {
            var at = -1;
            for (var j = i; j < list.Count && at < 0; j++)
            {
                at = ReferenceEquals(itemOf(list[j]), items[i]) ? j : -1;
            }

            if (at < 0)
            {
                list.Insert(i, make(items[i]));
                continue;
            }

            if (at != i)
            {
                list.Move(at, i);
            }

            list[i].Refresh();
        }

        while (list.Count > items.Count)
        {
            list.RemoveAt(list.Count - 1);
        }
    }

    // ---- The structure tree ------------------------------------------------------------------------

    public ObservableCollection<StructureNode> Structure { get; } = [];

    [ObservableProperty]
    public partial StructureNode? SelectedNode { get; set; }

    /// <summary>The tab shown: 0 columns, 1 indexes, 2 foreign keys, 3 checks, 4 triggers, 5 partitioning, 6 options, 7 rows.</summary>
    [ObservableProperty]
    public partial int Tab { get; set; }

    partial void OnSelectedNodeChanged(StructureNode? value)
    {
        if (value is null)
        {
            return;
        }

        Tab = value.Tab;
        switch (value.Item)
        {
            case ColumnRow c:
                SelectedColumn = c;
                break;
            case IndexRow i:
                SelectedIndex = i;
                break;
            case ForeignKeyRow k:
                SelectedForeignKey = k;
                break;
            case CheckRow c:
                SelectedCheck = c;
                break;
            case TriggerRow t:
                SelectedTrigger = t;
                break;
        }
    }

    private void RefreshStructure()
    {
        StructureNode[] structure =
        [
            new(Loc.Instance["Explorer.Columns"], 0, null, [.. Columns.Select(c => new StructureNode(c.Name, 0, c, []))]),
            new(Loc.Instance["Explorer.Indexes"], 1, null, [.. Indexes.Select(i => new StructureNode(i.Name, 1, i, []))]),
            new(Loc.Instance["Explorer.ForeignKeys"], 2, null, [.. ForeignKeys.Select(k => new StructureNode(k.Name, 2, k, []))]),
            new(Loc.Instance["Explorer.Checks"], 3, null, [.. Checks.Select(c => new StructureNode(c.Name, 3, c, []))]),
            new(Loc.Instance["Explorer.Triggers"], 4, null, [.. Triggers.Select(t => new StructureNode(t.Name, 4, t, []))]),
        ];

        // The tree is made again only when it changed: its open branches stay open while the table is edited.
        if (!StructureNode.Same(Structure, structure))
        {
            Structure.Clear();
            foreach (var node in structure)
            {
                Structure.Add(node);
            }
        }
    }

    // ---- Columns -------------------------------------------------------------------------------------

    public ObservableCollection<ColumnRow> Columns { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasColumn))]
    public partial ColumnRow? SelectedColumn { get; set; }

    public bool HasColumn => SelectedColumn is not null;

    [RelayCommand]
    public void AddColumn()
    {
        var model = new DataModel { Options = Naming };
        ModelColumn? column = null;
        Edit(Loc.Instance["Model.AddColumn"], () => column = ModelEditing.AddColumn(model, Table));
        Refresh();
        SelectedColumn = Columns.First(c => c.Column == column);
    }

    [RelayCommand]
    public void RemoveColumn()
    {
        if (SelectedColumn is not { } row)
        {
            return;
        }

        Edit(Loc.Instance["Model.RemoveColumn"], () =>
        {
            Table.Columns.Remove(row.Column);
            foreach (var index in Table.Indexes)
            {
                index.Columns.RemoveAll(c => c.Column == row.Column.Name);
            }

            Table.Indexes.RemoveAll(i => i.Columns.Count == 0);
            Table.ForeignKeys.RemoveAll(k => k.Columns.Contains(row.Column.Name));
        });
        Refresh();
    }

    [RelayCommand]
    public void MoveColumnUp() => MoveColumn(-1);

    [RelayCommand]
    public void MoveColumnDown() => MoveColumn(1);

    private void MoveColumn(int by)
    {
        if (SelectedColumn is not { } row || Table.Columns.IndexOf(row.Column) + by is var to && (to < 0 || to >= Table.Columns.Count))
        {
            return;
        }

        Edit(Loc.Instance["Model.MoveColumn"], () =>
        {
            Table.Columns.Remove(row.Column);
            Table.Columns.Insert(to, row.Column);
        });
        Refresh();
        SelectedColumn = Columns[to];
    }

    /// <summary>Sets the selected column's default: one the engine offers (NULL, 0, '', the current time…), or none (an empty value).</summary>
    [RelayCommand]
    public void SetDefault(string? value)
    {
        if (SelectedColumn is { } row)
        {
            row.Default = value ?? string.Empty;
        }
    }

    [RelayCommand]
    public void CopyColumn()
    {
        if (SelectedColumn is { } row)
        {
            _copied = row.Column.Clone();
            OnPropertyChanged(nameof(CanPaste));
        }
    }

    public bool CanPaste => _copied is not null;

    /// <summary>Pastes the copied column after the selected one (renamed when the name is taken).</summary>
    [RelayCommand]
    public void PasteColumn()
    {
        if (_copied is not { } copied)
        {
            return;
        }

        var column = copied.Clone();
        column.OldName = null;
        column.Name = ModelNames.Unique(copied.Name + "{n}", Table.Columns.Select(c => c.Name));
        var at = SelectedColumn is { } row ? Table.Columns.IndexOf(row.Column) + 1 : Table.Columns.Count;
        Edit(Loc.Instance["Model.PasteColumn"], () => Table.Columns.Insert(at, column));
        Refresh();
        SelectedColumn = Columns[at];
    }

    // ---- Indexes, foreign keys, checks, triggers, partitions ----------------------------------------

    public ObservableCollection<IndexRow> Indexes { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasIndex))]
    public partial IndexRow? SelectedIndex { get; set; }

    public bool HasIndex => SelectedIndex is not null;

    [RelayCommand]
    public void AddIndex()
    {
        var column = (SelectedColumn?.Column ?? Table.Columns.FirstOrDefault())?.Name ?? "id";
        var index = new ModelIndex
        {
            Name = ModelNames.Unique(ModelEditing.Expand(Naming.IndexName, new Dictionary<string, string> { ["column"] = column, ["table"] = Table.Name }) + "{n}", Table.Indexes.Select(i => i.Name)),
            Columns = [new() { Column = column }],
        };
        Edit(Loc.Instance["Model.AddIndex"], () => Table.Indexes.Add(index));
        Refresh();
        SelectedIndex = Indexes.First(i => i.Index == index);
    }

    [RelayCommand]
    public void RemoveIndex()
    {
        if (SelectedIndex is { } row)
        {
            Edit(Loc.Instance["Model.RemoveIndex"], () => Table.Indexes.Remove(row.Index));
            Refresh();
        }
    }

    public ObservableCollection<ForeignKeyRow> ForeignKeys { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasForeignKey))]
    public partial ForeignKeyRow? SelectedForeignKey { get; set; }

    public bool HasForeignKey => SelectedForeignKey is not null;

    [RelayCommand]
    public void AddForeignKey()
    {
        var key = new ModelForeignKey
        {
            Name = ModelNames.Unique("fk_" + Table.Name + "{n}", Table.ForeignKeys.Select(k => k.Name)),
            OnDelete = Naming.ForeignKeyOnDelete,
            OnUpdate = Naming.ForeignKeyOnUpdate,
        };
        Edit(Loc.Instance["Model.AddForeignKey"], () => Table.ForeignKeys.Add(key));
        Refresh();
        SelectedForeignKey = ForeignKeys.First(k => k.Key == key);
    }

    [RelayCommand]
    public void RemoveForeignKey()
    {
        if (SelectedForeignKey is { } row)
        {
            Edit(Loc.Instance["Model.RemoveForeignKey"], () => Table.ForeignKeys.Remove(row.Key));
            Refresh();
        }
    }

    /// <summary>Adds columns for the referenced key to this table (named by the template) and makes the key use them.</summary>
    [RelayCommand]
    public void AddKeyColumns()
    {
        if (SelectedForeignKey is not { } row || Resolve(row.ReferencedTable) is not { } parent)
        {
            return;
        }

        var key = row.Key;
        Edit(Loc.Instance["Model.AddKeyColumns"], () =>
        {
            key.Columns.Clear();
            foreach (var referenced in key.ReferencedColumns.Select(parent.Table.Column).OfType<ModelColumn>())
            {
                var name = ModelNames.Unique(ModelEditing.Expand(Naming.ForeignKeyColumn, new Dictionary<string, string> { ["dtable"] = parent.Table.Name, ["dcolumn"] = referenced.Name, ["stable"] = Table.Name }) + "{n}",
                    Table.Columns.Select(c => c.Name));
                Table.Columns.Add(new ModelColumn { Name = name, Type = referenced.Type, Unsigned = referenced.Unsigned, NotNull = true });
                key.Columns.Add(name);
            }
        });
        Refresh();
        SelectedForeignKey = ForeignKeys.First(k => k.Key == key);
    }

    public ObservableCollection<CheckRow> Checks { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCheck))]
    public partial CheckRow? SelectedCheck { get; set; }

    public bool HasCheck => SelectedCheck is not null;

    [RelayCommand]
    public void AddCheck()
    {
        var check = new ModelCheck { Name = ModelNames.Unique(Table.Name + "_chk{n}", Table.Checks.Select(c => c.Name)), Expression = "1 = 1" };
        Edit(Loc.Instance["Model.AddCheck"], () => Table.Checks.Add(check));
        Refresh();
        SelectedCheck = Checks.First(c => c.Check == check);
    }

    [RelayCommand]
    public void RemoveCheck()
    {
        if (SelectedCheck is { } row)
        {
            Edit(Loc.Instance["Model.RemoveCheck"], () => Table.Checks.Remove(row.Check));
            Refresh();
        }
    }

    public ObservableCollection<TriggerRow> Triggers { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTrigger))]
    public partial TriggerRow? SelectedTrigger { get; set; }

    public bool HasTrigger => SelectedTrigger is not null;

    [RelayCommand]
    public void AddTrigger()
    {
        var timing = TriggerTimings[0]; // BEFORE on MySQL, AFTER on SQL Server
        var trigger = new ModelTrigger
        {
            Name = ModelNames.Unique($"{Table.Name}_{timing.Replace(' ', '_')}_INSERT{{n}}", Table.Triggers.Select(t => t.Name)),
            Timing = timing,
            Body = Sql.NewTriggerBody,
        };
        Edit(Loc.Instance["Model.AddTrigger"], () => Table.Triggers.Add(trigger));
        Refresh();
        SelectedTrigger = Triggers.First(t => t.Trigger == trigger);
    }

    [RelayCommand]
    public void RemoveTrigger()
    {
        if (SelectedTrigger is { } row)
        {
            Edit(Loc.Instance["Model.RemoveTrigger"], () => Table.Triggers.Remove(row.Trigger));
            Refresh();
        }
    }

    // ---- Partitioning ------------------------------------------------------------------------------


    public static IReadOnlyList<string> SubMethods { get; } = ["", "HASH", "LINEAR HASH", "KEY", "LINEAR KEY"];

    private ModelPartitioning Partitioning => Table.Partitioning ??= new ModelPartitioning();

    /// <summary>How rows are partitioned; empty: not partitioned.</summary>
    public string PartitionMethod
    {
        get => Table.Partitioning?.Method ?? string.Empty;
        set
        {
            if (value != PartitionMethod)
            {
                Edit(Loc.Instance["Model.Partitioning"], () =>
                {
                    if (value.Length == 0)
                    {
                        Table.Partitioning = null;
                    }
                    else
                    {
                        Partitioning.Method = value;
                    }
                });
                Refresh();
            }
        }
    }

    public bool IsPartitioned => Table.Partitioning is not null;

    public string PartitionExpression { get => Table.Partitioning?.Expression ?? string.Empty; set => SetPartitioning(PartitionExpression, value.Trim(), (p, v) => p.Expression = v); }

    public string PartitionCount
    {
        get => Table.Partitioning?.Count?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
        set => SetPartitioning(Table.Partitioning?.Count, int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) && n > 0 ? n : (int?)null, (p, v) => p.Count = v);
    }

    public string SubMethod { get => Table.Partitioning?.SubMethod ?? string.Empty; set => SetPartitioning(Table.Partitioning?.SubMethod, value.Length == 0 ? null : value, (p, v) => p.SubMethod = v); }

    public string SubExpression { get => Table.Partitioning?.SubExpression ?? string.Empty; set => SetPartitioning(Table.Partitioning?.SubExpression, value.Trim().Length == 0 ? null : value.Trim(), (p, v) => p.SubExpression = v); }

    public string SubCount
    {
        get => Table.Partitioning?.SubCount?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
        set => SetPartitioning(Table.Partitioning?.SubCount, int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) && n > 0 ? n : (int?)null, (p, v) => p.SubCount = v);
    }

    private void SetPartitioning<T>(T current, T value, Action<ModelPartitioning, T> apply)
    {
        if (Table.Partitioning is { } partitioning && !EqualityComparer<T>.Default.Equals(current, value))
        {
            Edit(Loc.Instance["Model.Partitioning"], () => apply(partitioning, value));
            OnPropertyChanged(string.Empty);
        }
    }

    public ObservableCollection<PartitionRow> Partitions { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPartition))]
    public partial PartitionRow? SelectedPartition { get; set; }

    public bool HasPartition => SelectedPartition is not null;

    [RelayCommand]
    public void AddPartition()
    {
        if (Table.Partitioning is not { } partitioning)
        {
            return;
        }

        var partition = new ModelPartition
        {
            Name = ModelNames.Unique("p{n}", partitioning.Partitions.Select(p => p.Name)),
            Values = partitioning.Method switch
            {
                "RANGE LEFT" or "RANGE RIGHT" => "0", // a boundary of a partition function
                var method when method.StartsWith("LIST", StringComparison.Ordinal) => "IN (0)",
                _ => "LESS THAN (MAXVALUE)",
            },
        };
        Edit(Loc.Instance["Model.Partitioning"], () => partitioning.Partitions.Add(partition));
        Refresh();
        SelectedPartition = Partitions.First(p => p.Partition == partition);
    }

    [RelayCommand]
    public void RemovePartition()
    {
        if (SelectedPartition is { } row)
        {
            Edit(Loc.Instance["Model.Partitioning"], () => Table.Partitioning!.Partitions.Remove(row.Partition));
            Refresh();
        }
    }

    // ---- Options and rows ------------------------------------------------------------------------------

    private void SetOption<T>(T current, T value, Action<T> apply, string label)
    {
        if (!EqualityComparer<T>.Default.Equals(current, value))
        {
            Edit(label, () => apply(value));
            OnPropertyChanged(string.Empty);
        }
    }

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    public string Name { get => Table.Name; set => SetOption(Table.Name, value.Trim(), v => Table.Name = v, Loc.Instance["Explorer.Rename"]); }

    public string Engine { get => Table.Engine ?? string.Empty; set => SetOption(Table.Engine, Blank(value), v => Table.Engine = v, Loc.Instance["Design.Field.engine"]); }

    public string Charset { get => Table.Charset ?? string.Empty; set => SetOption(Table.Charset, Blank(value), v => Table.Charset = v, Loc.Instance["Design.Field.charset"]); }

    public string Collation { get => Table.Collation ?? string.Empty; set => SetOption(Table.Collation, Blank(value), v => Table.Collation = v, Loc.Instance["Design.Field.collation"]); }

    public static IReadOnlyList<string> RowFormats { get; } = ["", "DEFAULT", "DYNAMIC", "FIXED", "COMPRESSED", "REDUNDANT", "COMPACT"];

    public string RowFormat { get => Table.RowFormat ?? string.Empty; set => SetOption(Table.RowFormat, Blank(value), v => Table.RowFormat = v, Loc.Instance["Model.RowFormat"]); }

    public string AutoIncrement { get => Table.AutoIncrement ?? string.Empty; set => SetOption(Table.AutoIncrement, Blank(value), v => Table.AutoIncrement = v, Loc.Instance["Model.Flag.AI"]); }

    public string KeyBlockSize { get => Table.KeyBlockSize ?? string.Empty; set => SetOption(Table.KeyBlockSize, Blank(value), v => Table.KeyBlockSize = v, Loc.Instance["Design.Field.keyBlockSize"]); }

    public static IReadOnlyList<string> StatsChoices { get; } = ["", "0", "1", "DEFAULT"];

    public string StatsPersistent { get => Table.StatsPersistent ?? string.Empty; set => SetOption(Table.StatsPersistent, Blank(value), v => Table.StatsPersistent = v, Loc.Instance["Model.StatsPersistent"]); }

    public string Comment { get => Table.Comment ?? string.Empty; set => SetOption(Table.Comment, Blank(value), v => Table.Comment = v, Loc.Instance["Design.Field.comment"]); }

    public bool MemoryOptimized { get => Table.MemoryOptimized; set => SetOption(Table.MemoryOptimized, value, v => Table.MemoryOptimized = v, Loc.Instance["Model.MemoryOptimized"]); }

    public static IReadOnlyList<string> Durabilities { get; } = ["", "SCHEMA_AND_DATA", "SCHEMA_ONLY"];

    public string Durability { get => Table.Durability ?? string.Empty; set => SetOption(Table.Durability, Blank(value), v => Table.Durability = v, Loc.Instance["Model.Durability"]); }

    /// <summary>System versioning: turned on, the table gets its two period columns (hidden, filled by the server) when it has none.</summary>
    public bool SystemVersioned
    {
        get => Table.SystemVersioned;
        set
        {
            SetOption(Table.SystemVersioned, value, v =>
        {
            Table.SystemVersioned = v;
            if (v && !Table.Columns.Any(c => c.GeneratedAlways is not null))
            {
                Table.Columns.Add(new ModelColumn { Name = ModelNames.Unique("valid_from{n}", Table.Columns.Select(c => c.Name)), Type = "DATETIME2", NotNull = true, GeneratedAlways = "ROW START", Hidden = true, Default = "SYSUTCDATETIME()" });
                Table.Columns.Add(new ModelColumn
                {
                    Name = ModelNames.Unique("valid_to{n}", Table.Columns.Select(c => c.Name)),
                    Type = "DATETIME2",
                    NotNull = true,
                    GeneratedAlways = "ROW END",
                    Hidden = true,
                    Default = "CONVERT(DATETIME2, '9999-12-31 23:59:59.9999999')",
                });
            }
        }, Loc.Instance["Model.SystemVersioned"]);
            Refresh();
        }
    }

    public string HistoryTable { get => Table.HistoryTable ?? string.Empty; set => SetOption(Table.HistoryTable, Blank(value), v => Table.HistoryTable = v, Loc.Instance["Model.HistoryTable"]); }

    public static IReadOnlyList<string> GraphKinds { get; } = ["", "node", "edge"];

    public string Graph { get => Table.Graph ?? string.Empty; set => SetOption(Table.Graph, Blank(value), v => Table.Graph = v, Loc.Instance["Model.GraphTable"]); }

    public string Filegroup { get => Table.Filegroup ?? string.Empty; set => SetOption(Table.Filegroup, Blank(value), v => Table.Filegroup = v, Loc.Instance["Model.Filegroup"]); }

    public static IReadOnlyList<string> Compressions { get; } = ["", "NONE", "ROW", "PAGE"];

    public string Compression { get => Table.Compression ?? string.Empty; set => SetOption(Table.Compression, Blank(value), v => Table.Compression = v, Loc.Instance["Model.Compression"]); }

    public string PartitionScheme { get => Table.Partitioning?.Scheme ?? string.Empty; set => SetPartitioning(Table.Partitioning?.Scheme, value.Trim().Length == 0 ? null : value.Trim(), (p, v) => p.Scheme = v); }

    /// <summary>Rows to insert when the model is forward engineered: one per line, values separated by commas (NULL for none).</summary>
    public string Inserts
    {
        get => string.Join('\n', Table.Inserts.Select(r => string.Join(", ", r.Select(v => v ?? "NULL"))));
        set => SetOption(Inserts, value, v => Table.Inserts =
        [
            .. v.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(line => line.Split(',', StringSplitOptions.TrimEntries).Select(x => x.Equals("NULL", StringComparison.OrdinalIgnoreCase) ? null : x).ToList()),
        ], Loc.Instance["Model.Inserts"]);
    }
}

/// <summary>
/// The table designer on a live table (or a new one) of an engine with model SQL (MySQL, MariaDB, SQL Server): the table
/// as the server describes it, edited in the table designer; the script that makes the change (ALTER TABLE with MySQL's
/// ALGORITHM and LOCK, or a rebuild where SQL Server cannot change the table in place) with its risks, for review; Apply,
/// open the script in a console, or save it as a change script.
/// </summary>
public sealed partial class TableDesignDocumentViewModel : SourceDocument
{
    public const string KindName = "table-design";

    private ModelTable? _before;

    public TableDesignDocumentViewModel(AppServices services, Core.Connections.DataSource source, string schema, string? table, string? id = null)
        : base(services, source, KindName, id ?? IdFor(source, schema, table), table ?? Loc.Instance["Model.NewTable"])
    {
        Schema = schema;
        TableName = table;
        Sql = services.Drivers.Get(source.DriverId).ModelSql!;
        var settings = services.Settings.Current.Modeling;
        Algorithm = settings.AlterAlgorithm;
        Lock = settings.AlterLock;
        AllowRebuild = settings.AllowRebuild;
        Templates = [.. settings.TableTemplates.Select(t => t.Name)];
        var start = ModelEditing.FromTemplate("new_table", "id INT PK AI NN");
        var naming = new ModelOptions();
        Sql.ApplyDefaults(naming);
        Designer = new TableDesignViewModel(start, Sql, () => [], _ => { }, Changed) { SchemaName = schema, Naming = naming };
        Update();
    }

    public static string IdFor(Core.Connections.DataSource source, string schema, string? table) =>
        $"{KindName}:{source.Id:N}:{Uri.EscapeDataString(schema)}:{Uri.EscapeDataString(table ?? string.Empty)}:{Guid.NewGuid():N}";

    /// <summary>The schema and table of a tab id (session restore).</summary>
    public static (string Schema, string? Table)? TableOf(string id) =>
        id.Split(':') is [KindName, _, var schema, var table, _] ? (Uri.UnescapeDataString(schema), table.Length == 0 ? null : Uri.UnescapeDataString(table)) : null;

    public override string ObjectKey => $"{KindName}:{Source.Id:N}:{Schema}.{TableName}";

    public string Schema { get; }

    /// <summary>The table's name on the server; null until a new table is created.</summary>
    public string? TableName { get; private set; }

    public bool IsNew => _before is null;

    public IModelSql Sql { get; }

    public TableDesignViewModel Designer { get; }

    public static IReadOnlyList<string> Algorithms { get; } = ["DEFAULT", "INSTANT", "INPLACE", "COPY"];

    public static IReadOnlyList<string> Locks { get; } = ["DEFAULT", "NONE", "SHARED", "EXCLUSIVE"];

    [ObservableProperty]
    public partial string Algorithm { get; set; }

    [ObservableProperty]
    public partial string Lock { get; set; }

    partial void OnAlgorithmChanged(string value) => Update();

    partial void OnLockChanged(string value) => Update();

    /// <summary>The engine has ALGORITHM and LOCK clauses (MySQL, MariaDB).</summary>
    public bool HasOnlineAlter => Sql.Features.HasFlag(ModelFeatures.OnlineAlter);

    /// <summary>Changes the engine cannot make in place may rebuild the table (Settings › Modeling remembers the choice).</summary>
    [ObservableProperty]
    public partial bool AllowRebuild { get; set; }

    partial void OnAllowRebuildChanged(bool value)
    {
        Services.Settings.Current.Modeling.AllowRebuild = value;
        Services.Settings.Save();
        Update();
    }

    /// <summary>What may go wrong when the script runs, worded for the user.</summary>
    public ObservableCollection<string> Risks { get; } = [];

    public bool HasRisks => Risks.Count > 0;

    /// <summary>Asks for a file path (saving the change script); set by the window.</summary>
    public Func<string, string?, Task<string?>> AskPath { get; set; } = (_, _) => Task.FromResult<string?>(null);

    /// <summary>Table templates of Settings › Modeling a new table can start from.</summary>
    public IReadOnlyList<string> Templates { get; }

    public bool HasTemplates => IsNew && Templates.Count > 0;

    [ObservableProperty]
    public partial string? Template { get; set; }

    /// <summary>A new table takes the template's columns (DSGN-0074).</summary>
    partial void OnTemplateChanged(string? value)
    {
        if (value is not null && Services.Settings.Current.Modeling.TableTemplates.FirstOrDefault(t => t.Name == value) is { } template)
        {
            var table = ModelEditing.FromTemplate(Designer.Name, template.Columns);
            Designer.Show(table);
            Update();
        }
    }

    /// <summary>The statement that makes the server's table what the designer shows.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanApply))]
    public partial string Script { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanApply))]
    public partial bool IsWorking { get; set; }

    public bool CanApply => Script.Length > 0 && !IsWorking;

    [ObservableProperty]
    public partial string Status { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool StatusIsError { get; set; }

    /// <summary>Raised after the script ran (the explorer refreshes).</summary>
    public event EventHandler? Applied;

    private void Changed()
    {
        IsModified = true;
        Update();
    }

    private void Update()
    {
        if (Designer is null)
        {
            return;
        }

        var options = HasOnlineAlter ? new AlterOptions(Algorithm, Lock, AllowRebuild) : new AlterOptions(AllowRebuild: AllowRebuild);
        Script = Sql.AlterScript(Schema, _before, Designer.Table, options);
        Risks.Clear();
        foreach (var risk in Sql.Risks(_before, Designer.Table, options))
        {
            Risks.Add(Loc.Instance.Format("Model.Risk." + risk.Code, risk.Subject));
        }

        OnPropertyChanged(nameof(HasRisks));
    }

    /// <summary>Reads the table from the server (nothing for a new table).</summary>
    [RelayCommand]
    public async Task Load()
    {
        if (TableName is not { } table)
        {
            return;
        }

        IsWorking = true;
        try
        {
            await using var connection = await Services.Connections.OpenAsync(Source, Services.DataSources).ConfigureAwait(true);
            _before = await Sql.ReadTableAsync(connection.Session, Schema, table).ConfigureAwait(true)
                ?? throw new InvalidOperationException(Loc.Instance.Format("Model.TableMissing", $"{Schema}.{table}"));
            var after = ModelFile.Copy(_before);
            after.Columns.ForEach(c => c.OldName = c.Name);
            Designer.Show(after);
            IsModified = false;
            OnPropertyChanged(nameof(IsNew));
            OnPropertyChanged(nameof(HasTemplates));
            Update();
            Status = string.Empty;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Status = Loc.Instance.Format("Backup.Failed", e.Message);
            StatusIsError = true;
        }
        finally
        {
            IsWorking = false;
        }
    }

    /// <summary>Runs the reviewed script, then reads the table again.</summary>
    [RelayCommand]
    public async Task Apply()
    {
        if (!CanApply)
        {
            return;
        }

        IsWorking = true;
        try
        {
            await using (var connection = await Services.Connections.OpenAsync(Source, Services.DataSources).ConfigureAwait(true))
            {
                await connection.Session.SetTransactionModeAsync(TransactionMode.Auto).ConfigureAwait(true);
                foreach (var batch in DesignDocumentViewModel.Batches(Script, Services.Drivers.Get(Source.DriverId).Dialect))
                {
                    await foreach (var e in connection.Session.ExecuteAsync(batch, new ExecutionOptions { MaxRows = 1 }).ConfigureAwait(true))
                    {
                        if (e is RequestCompleted { Error: { } error })
                        {
                            throw new InvalidOperationException(error.Text);
                        }
                    }
                }
            }

            TableName = Designer.Table.Name;
            SetDefaultTitle(TableName);
            Status = Loc.Instance["Design.Done"];
            StatusIsError = false;
            Applied?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Status = Loc.Instance.Format("Backup.Failed", e.Message);
            StatusIsError = true;
            return;
        }
        finally
        {
            IsWorking = false;
        }

        await Load().ConfigureAwait(true);
        if (!StatusIsError)
        {
            Status = Loc.Instance["Design.Done"];
        }
    }

    /// <summary>Puts the designer back to the server's table.</summary>
    [RelayCommand]
    public async Task Revert() => await Load().ConfigureAwait(true);

    /// <summary>Opens the script in a query console instead of running it here.</summary>
    [RelayCommand]
    public void OpenInConsole()
    {
        if (Script.Length > 0)
        {
            ConsoleRequested?.Invoke(this, Script);
        }
    }

    public event EventHandler<string>? ConsoleRequested;

    /// <summary>Saves the script as a change script to run later, instead of applying it (DSGN-0114).</summary>
    [RelayCommand]
    public async Task SaveScript()
    {
        if (Script.Length > 0 && await AskPath(Loc.Instance["Model.SaveScript"], (TableName ?? Designer.Table.Name) + ".sql").ConfigureAwait(true) is { } path)
        {
            var full = ModelPaths.Expand(path);
            await File.WriteAllTextAsync(full, Script).ConfigureAwait(true);
            Status = Loc.Instance.Format("Model.Exported", full);
            StatusIsError = false;
        }
    }
}

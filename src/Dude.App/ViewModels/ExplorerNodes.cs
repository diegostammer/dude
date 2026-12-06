using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using Dude.App.Localization;
using Dude.Core.Connections;
using Dude.Core.Settings;
using Dude.Sdk.Metadata;
using Dude.Sdk.Servers;
using Microsoft.Extensions.Logging;

namespace Dude.App.ViewModels;

/// <summary>A data source: connects on expansion and shows its databases or schemas.</summary>
public sealed partial class DataSourceNode : ExplorerNode
{
    private IReadOnlyList<DbObject> _databases = [];

    protected override TimeSpan? ExpandTimeout => Owner.ExpandTimeout;

    public DataSourceNode(ExplorerToolViewModel owner, DataSource source)
    {
        Owner = owner;
        Source = source;
        Invalidate();
        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(IsLoading) && !IsLoading && Model is not null && !_restored)
            {
                _restored = true;
                RestoreExpanded();
            }
        };
    }

    /// <summary>The nodes open in the last session were opened again after the first load since connecting.</summary>
    private bool _restored;

    private bool _restoring;

    /// <summary>Saves which nodes under the data source are open (and shown), for the next session.</summary>
    internal void RememberExpanded()
    {
        if (!_restoring && Model is not null)
        {
            Owner.ExpandedNodes.Save(Source.Id, [.. SelfAndDescendants().Where(n => n != this && IsShownOpen(n)).Select(n => n.PathBelow(this))]);
        }
    }

    /// <summary>Open, and every node above it up to the data source open too.</summary>
    private bool IsShownOpen(ExplorerNode node)
    {
        for (var n = node; n != this; n = n.Parent!)
        {
            if (!n.IsExpanded)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Opens the nodes that were open when the data source was last used (in this session or an earlier one).</summary>
    private void RestoreExpanded()
    {
        _restoring = true;
        Reopen(Owner.ExpandedNodes.Paths(Source.Id).ToHashSet(StringComparer.Ordinal));
        _restoring = false;
    }

    internal ExplorerToolViewModel Owner { get; }

    public DataSource Source { get; private set; }

    /// <summary>The server's databases are its schemas (MySQL, MariaDB): known once connected.</summary>
    public bool SchemasAreDatabases { get; private set; }

    /// <summary>The data source is a SQL Server (its databases hold their own principals, filegroups and keys).</summary>
    public bool IsSqlServer => Source.DriverId == "sqlserver";

    public override string Label => Source.DisplayName;

    /// <summary>The data source's tags, on their colours.</summary>
    public IReadOnlyList<TagChip> TagChips => Owner.Chips(Source.Tags);

    /// <summary>The data source's own icon, else its connection type's, else a database.</summary>
    public override string Icon => Source.Icon ?? Type.Icon ?? CloudHosts.DefaultIcon(Source);

    /// <summary>Where it connects; nothing in privacy mode.</summary>
    public override string? Detail => Owner.Options.HideHosts ? null : Source.WithActiveVariant() is var shown && shown.Database is null ? shown.Host : $"{shown.Database}@{shown.Host}";

    /// <summary>The connection variant new connections use, or null for the data source's own settings.</summary>
    public string? Variant => Source.ActiveVariant;

    public bool HasVariant => Variant is not null;

    /// <summary>The connection type (Development, Production, a custom one…).</summary>
    public ConnectionType Type => ConnectionTypes.Find(Source.ConnectionType, Owner.Services.DataSources.ConnectionTypes);

    /// <summary>Tooltip: where it connects and its connection type.</summary>
    public string ToolTip => (Detail is null ? string.Empty : Detail + "\n") + $"{Loc.Instance["DataSource.Type"]}: {Type.Name}"
        + (Variant is null ? string.Empty : "\n" + Loc.Instance.Format("Variants.Active", Variant));

    /// <summary>Accent colour of the data source (its own or its connection type's).</summary>
    public string Color => ConnectionTypes.ColorOf(Source, Owner.Services.DataSources.ConnectionTypes);

    /// <summary>Starred data sources show a star and come first in their folder.</summary>
    public bool IsStarred => Source.Starred;

    /// <summary>The user hid it; it shows (muted) only while hidden data sources are shown.</summary>
    public bool IsHidden => Owner.Options.HiddenDataSources.Contains(Source.Id);

    [ObservableProperty]
    public partial bool IsConnected { get; set; }

    /// <summary>The loaded metadata (database node with schemas), cached until refreshed.</summary>
    public DbObject? Model { get; private set; }

    /// <summary>Other databases of the server loaded so far, by name.</summary>
    internal Dictionary<string, DbObject> LoadedDatabases { get; } = new(StringComparer.Ordinal);

    /// <summary>What the server told about itself when the explorer connected.</summary>
    public ServerProfile? Server { get; private set; }

    /// <summary>Change tokens of the loaded relations, for refreshing only what changed.</summary>
    internal Dictionary<(string Schema, string Name, ObjectKind Kind), string>? Tokens { get; set; }

    /// <summary>Takes refreshed metadata (the incremental refresh's new snapshot).</summary>
    internal void Adopt(DbObject model) => Model = model;

    /// <summary>How long the last load took (introspection diagnostics).</summary>
    public TimeSpan? LoadTime { get; private set; }

    public override bool HasLazyChildren => true;

    public void Update(DataSource source)
    {
        Source = source;
        OnPropertyChanged(nameof(Label));
        OnPropertyChanged(nameof(TagChips));
        OnPropertyChanged(nameof(Detail));
        OnPropertyChanged(nameof(Variant));
        OnPropertyChanged(nameof(HasVariant));
        OnPropertyChanged(nameof(Color));
        OnPropertyChanged(nameof(Icon));
        OnPropertyChanged(nameof(Type));
        OnPropertyChanged(nameof(ToolTip));
        OnPropertyChanged(nameof(IsStarred));
        OnPropertyChanged(nameof(IsHidden));
    }

    protected override async Task<IReadOnlyList<ExplorerNode>> LoadChildrenAsync()
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var connection = await Owner.MetadataConnectionAsync(Source).ConfigureAwait(true);
        IsConnected = true;
        Server = connection.Session.Server;
        SchemasAreDatabases = Owner.Services.Drivers.Get(Source.DriverId).Info.SchemasAreDatabases;
        var inspector = (ISchemaInspector)connection.Session;
        Model = await Owner.InspectAsync(inspector, Source).ConfigureAwait(true);
        // The change tokens read PostgreSQL's or SQL Server's catalog; MySQL reloads everything on Refresh.
        Tokens = Source.DriverId == "mysql" ? null : await ExplorerToolViewModel.TokensAsync(connection.Session, Model, Source.DriverId).ConfigureAwait(true);
        Owner.ApplyVirtual(this);
        LoadedDatabases.Clear();
        _databases = Source.SingleDatabase ? [] : await inspector.ListDatabasesAsync().ConfigureAwait(true);
        if (IsSqlServer && Owner.Options.ShowPolicyHealth)
        {
            await ReadPolicyHealthAsync(connection.Session).ConfigureAwait(true);
        }
        else
        {
            PolicyHealth = [];
        }

        LoadTime = clock.Elapsed;
        Owner.Services.LoggerFactory.CreateLogger("Explorer").LogInformation("Explorer loaded {DataSource} in {Milliseconds} ms ({Schemas} schemas, {Objects} objects)",
            Source.Name, (long)clock.Elapsed.TotalMilliseconds, Model.ChildrenOf(ObjectKind.Schema).Count(), Model.Descendants().Count());
        Owner.NodeLoaded(this);
        return BuildChildren();
    }

    /// <summary>Pinned objects first; then the schemas (one database) or every database and the server-wide objects.</summary>
    private List<ExplorerNode> BuildChildren()
    {
        var model = Model!;
        var options = Owner.Options;
        var result = new List<ExplorerNode>();
        var pins = Owner.PinnedNodes(this);
        if (pins.Count > 0)
        {
            result.Add(new GroupNode(Loc.Instance["Explorer.Pinned"], "Pin", pins) { IsExpanded = true }.Fill());
            if (options.ShowOnlyFavourites)
            {
                return result;
            }
        }

        if (Owner.QueryFilesOf(this) is { } queries)
        {
            result.Add(queries);
        }

        // One database, or a server whose databases are the schemas (MySQL): the schemas sit right under the data source.
        if (Source.SingleDatabase || SchemasAreDatabases)
        {
            result.AddRange(ObjectNode.Groups(this, null, model, ObjectLevel.All));
            return WithManagement(result);
        }

        var databases = _databases
            .Where(d => d.Name == model.Name || (!options.DefaultSchemaOnly && (options.ShowSystemObjects || !d.IsSystem)))
            .Select(d => d.Name == model.Name
                ? new DatabaseNode(this, d, model, isCurrent: true)
                : new DatabaseNode(this, d, LoadedDatabases.GetValueOrDefault(d.Name), isCurrent: false));
        result.Add(new GroupNode(Loc.Instance["Explorer.Databases"], "Database", Owner.VirtualFolders(this, ExplorerToolViewModel.DatabasesContainer, [.. databases])) { IsExpanded = true }.Fill());
        result.AddRange(ObjectNode.Groups(this, null, model, ObjectLevel.Server));
        return WithManagement(result);
    }

    /// <summary>SQL Server's "Management" (Policy Management) last, and the policy health marks on the nodes.</summary>
    private List<ExplorerNode> WithManagement(List<ExplorerNode> result)
    {
        if (IsSqlServer)
        {
            result.Add(new GroupNode(Loc.Instance["Explorer.Management"], "Wrench", [new PolicyManagementNode(this)]).Fill());
            ShowPolicyHealth(result);
        }

        return result;
    }

    /// <summary>Lays the loaded objects out again after a view option changed, keeping open nodes open.</summary>
    public void Regroup()
    {
        if (Model is null)
        {
            return;
        }

        var expanded = ExpandedPaths();
        Children.Clear();
        foreach (var child in BuildChildren())
        {
            Children.Add(child);
        }

        Reopen(expanded);
    }

    /// <summary>Reloads the metadata (after DDL, or the Refresh button); open nodes stay open.</summary>
    public async Task RefreshAsync()
    {
        var expanded = ExpandedPaths();
        Invalidate();
        IsExpanded = true;
        await LoadAsync().ConfigureAwait(true);
        Reopen(expanded);
    }

    private HashSet<string> ExpandedPaths() =>
        SelfAndDescendants().Where(n => n != this && n.IsExpanded).Select(n => n.PathBelow(this)).ToHashSet(StringComparer.Ordinal);

    private void Reopen(HashSet<string> expanded)
    {
        foreach (var node in SelfAndDescendants().Where(n => n != this && expanded.Contains(n.PathBelow(this))).ToList())
        {
            node.IsExpanded = true;
        }
    }

    public void MarkDisconnected()
    {
        _restored = false;
        IsConnected = false;
        Model = null;
        Server = null;
        Tokens = null;
        LoadedDatabases.Clear();
        IsExpanded = false;
        Invalidate();
    }
}

/// <summary>A database of a server that shows all its databases: loads its schemas on its own connection when expanded.</summary>
public sealed class DatabaseNode : ExplorerNode
{
    public DatabaseNode(DataSourceNode source, DbObject info, DbObject? loaded = null, bool isCurrent = false)
    {
        Source = source;
        Info = info;
        IsCurrent = isCurrent;
        Model = loaded;
        if (loaded is null)
        {
            Invalidate();
            return;
        }

        foreach (var child in ObjectNode.Groups(source, Database, loaded, ObjectLevel.Database))
        {
            Children.Add(child);
        }

        IsExpanded = isCurrent;
    }

    public DataSourceNode Source { get; }

    /// <summary>The database as the server lists it (owner, encoding, collation, comment).</summary>
    public DbObject Info { get; }

    /// <summary>Its schemas and objects, once loaded.</summary>
    public DbObject? Model { get; private set; }

    /// <summary>The database the data source connects to (loaded with it, on the explorer's main connection).</summary>
    public bool IsCurrent { get; }

    /// <summary>The database to connect to for this node's objects: null for the data source's own.</summary>
    public string? Database => IsCurrent ? null : Info.Name;

    public override string Label => Info.Name;

    public override string Icon => "Database";

    public override string? Detail => IsCurrent ? Loc.Instance["Explorer.CurrentDatabase"] : Info.Comment;

    public override bool HasLazyChildren => Model is null;

    protected override TimeSpan? ExpandTimeout => Source.Owner.ExpandTimeout;

    protected override async Task<IReadOnlyList<ExplorerNode>> LoadChildrenAsync()
    {
        var connection = await Source.Owner.MetadataConnectionAsync(Source.Source, Info.Name).ConfigureAwait(true);
        Model = await Source.Owner.InspectAsync((ISchemaInspector)connection.Session, Source.Source with { Database = Info.Name }).ConfigureAwait(true);
        Source.LoadedDatabases[Info.Name] = Model;
        return ObjectNode.Groups(Source, Info.Name, Model, ObjectLevel.Database);
    }

    /// <summary>Loads the database again (its "Refresh object").</summary>
    public Task ReloadAsync()
    {
        Model = null;
        Invalidate();
        IsExpanded = true;
        return LoadAsync();
    }
}

/// <summary>A group of objects of one kind ("Tables", "Views", …) or sharing a name prefix.</summary>
public sealed class GroupNode(string label, string icon, IEnumerable<ExplorerNode> items) : ExplorerNode
{
    public override string Label => label;

    public override string Icon => icon;

    public override string? Detail => Children.Count.ToString(CultureInfo.InvariantCulture);

    public GroupNode Fill()
    {
        foreach (var item in items)
        {
            Children.Add(item);
        }

        return this;
    }
}

/// <summary>A database object (schema, table, column, …).</summary>
public sealed partial class ObjectNode : ExplorerNode
{
    /// <summary>The name is being edited in the row (F2).</summary>
    [ObservableProperty] public partial bool IsRenaming { get; set; }

    /// <summary>The name typed in the row while renaming.</summary>
    [ObservableProperty] public partial string RenameText { get; set; } = string.Empty;

    /// <summary>Objects of the whole server, shown once beside the databases.</summary>
    private static readonly HashSet<ObjectKind> ServerKinds = [ObjectKind.Role, ObjectKind.Tablespace];

    /// <summary>What the simple view shows.</summary>
    private static readonly HashSet<ObjectKind> SimpleKinds = [ObjectKind.Schema, ObjectKind.Table, ObjectKind.View, ObjectKind.MaterializedView, ObjectKind.ForeignTable];

    /// <summary>Kinds listed under their schema too when "keys and indexes under schemas" is on.</summary>
    private static readonly HashSet<ObjectKind> SchemaLevelElements =
        [ObjectKind.PrimaryKey, ObjectKind.UniqueKey, ObjectKind.ExclusionConstraint, ObjectKind.ForeignKey, ObjectKind.CheckConstraint, ObjectKind.Index, ObjectKind.Trigger];

    internal static readonly (ObjectKind Kind, string Key, string Icon)[] GroupOrder =
    [
        (ObjectKind.Table, "Explorer.Tables", "Table"),
        (ObjectKind.View, "Explorer.Views", "Eye"),
        (ObjectKind.MaterializedView, "Explorer.MaterializedViews", "Eye"),
        (ObjectKind.ForeignTable, "Explorer.ForeignTables", "Table"),
        (ObjectKind.Sequence, "Explorer.Sequences", "ListOrdered"),
        (ObjectKind.Function, "Explorer.Functions", "SquareFunction"),
        (ObjectKind.Procedure, "Explorer.Procedures", "SquareFunction"),
        (ObjectKind.Aggregate, "Explorer.Aggregates", "SquareFunction"),
        (ObjectKind.Type, "Explorer.Types", "Shapes"),
        (ObjectKind.Domain, "Explorer.Types", "Shapes"),
        (ObjectKind.Collation, "Explorer.Collations", "ArrowDownAZ"),
        (ObjectKind.Operator, "Explorer.Operators", "Diff"),
        (ObjectKind.TextSearchConfiguration, "Explorer.TextSearch", "TextSearch"),
        (ObjectKind.Statistics, "Explorer.Statistics", "ChartColumn"),
        (ObjectKind.Synonym, "Explorer.Synonyms", "Link"),
        (ObjectKind.Package, "Explorer.Packages", "Package"),
        (ObjectKind.Extension, "Explorer.Extensions", "Puzzle"),
        (ObjectKind.Language, "Explorer.Languages", "Languages"),
        (ObjectKind.Cast, "Explorer.Casts", "ArrowRightLeft"),
        (ObjectKind.ForeignDataWrapper, "Explorer.ForeignDataWrappers", "Plug"),
        (ObjectKind.ForeignServer, "Explorer.ForeignServers", "Server"),
        (ObjectKind.UserMapping, "Explorer.UserMappings", "UserCheck"),
        (ObjectKind.Publication, "Explorer.Publications", "Send"),
        (ObjectKind.Subscription, "Explorer.Subscriptions", "Inbox"),
        (ObjectKind.EventTrigger, "Explorer.EventTriggers", "Zap"),
        (ObjectKind.Job, "Explorer.Jobs", "Clock"),
        (ObjectKind.Role, "Explorer.Roles", "User"),
        (ObjectKind.Tablespace, "Explorer.Tablespaces", "HardDrive"),
        (ObjectKind.Other, "Explorer.Other", "Shapes"),
    ];

    /// <summary>Groups under a table or view (a primary key shows once, under Keys, not again as its index).</summary>
    private static readonly (ObjectKind Kind, string Key, string Icon)[] TableGroupOrder =
    [
        (ObjectKind.Column, "Explorer.Columns", "Columns3"),
        (ObjectKind.PrimaryKey, "Explorer.Keys", "KeyRound"),
        (ObjectKind.UniqueKey, "Explorer.Keys", "KeyRound"),
        (ObjectKind.ExclusionConstraint, "Explorer.Keys", "KeyRound"),
        (ObjectKind.ForeignKey, "Explorer.ForeignKeys", "Link"),
        (ObjectKind.CheckConstraint, "Explorer.Checks", "Check"),
        (ObjectKind.Index, "Explorer.Indexes", "ListOrdered"),
        (ObjectKind.Trigger, "Explorer.Triggers", "Zap"),
        (ObjectKind.Rule, "Explorer.Rules", "Shapes"),
        (ObjectKind.Policy, "Explorer.Policies", "Shield"),
        (ObjectKind.Other, "Explorer.Other", "Shapes"),
    ];

    public ObjectNode(DataSourceNode source, string? database, DbObject model)
    {
        Source = source;
        Database = database;
        Model = model;
        foreach (var child in Groups(source, database, model, ObjectLevel.All))
        {
            Children.Add(child);
        }
    }

    public DataSourceNode Source { get; }

    /// <summary>The database the object lives in when it is not the data source's own (null: the data source's).</summary>
    public string? Database { get; }

    /// <summary>The data source to open the object with: the data source, pointed at the object's database.</summary>
    public DataSource EffectiveSource => Database is null ? Source.Source : Source.Source with { Database = Database };

    public DbObject Model { get; }

    /// <summary>The object is open in a tab (shown in bold).</summary>
    [ObservableProperty]
    public partial bool IsOpen { get; set; }

    /// <summary>The object's name, or the label the user gave it.</summary>
    public override string Label => Source.Owner.LabelOf(Source, Database, Model) ?? Model.Name;

    /// <summary>The object's tags, on their colours.</summary>
    public IReadOnlyList<TagChip> TagChips => Source.Owner.Chips(Source.Owner.TagsOf(Source.Source.Id, Database, Model));

    public override string Icon => IconOf(Model);

    /// <summary>The schema's introspection level pill ("F", "S", "N"; a dot when set on the schema itself), when shown.</summary>
    public string? LevelPill => Source.Owner.LevelPill(this);

    public bool HasLevelPill => LevelPill is not null;

    /// <summary>A virtual object (defined in DUDE, not in the database).</summary>
    public bool IsVirtual => Model.Properties.ContainsKey(VirtualObjects.Marker);

    internal static string IconOf(DbObject model) => model.Kind switch
    {
        ObjectKind.Schema => "FolderTree",
        ObjectKind.Table or ObjectKind.ForeignTable => "Table",
        ObjectKind.View or ObjectKind.MaterializedView => "Eye",
        ObjectKind.Column => model.Properties.ContainsKey("identity") ? "KeyRound" : "Columns3",
        ObjectKind.PrimaryKey or ObjectKind.UniqueKey => "KeyRound",
        ObjectKind.ForeignKey => "Link",
        ObjectKind.Index or ObjectKind.Sequence => "ListOrdered",
        ObjectKind.Function or ObjectKind.Procedure or ObjectKind.Aggregate => "SquareFunction",
        ObjectKind.Trigger or ObjectKind.EventTrigger => "Zap",
        ObjectKind.Job when model.Subtype == "event" => "Timer",
        ObjectKind.Other when model.Subtype is "partition" or "partition-scheme" => "Columns2",
        ObjectKind.Other when model.Subtype == "partition-function" => "SquareFunction",
        ObjectKind.Other when SqlServerFolders.TryGetValue("other:" + model.Subtype, out var folder) => folder.Icon,
        _ => GroupOrder.FirstOrDefault(g => g.Kind == model.Kind).Icon ?? "Shapes",
    };

    /// <summary>Type, rows, arguments or comment; with the view options, the comment only, the size or when a schema was loaded.</summary>
    public override string? Detail
    {
        get
        {
            var options = Source.Owner.Options;
            if (options.ShowComments)
            {
                return Model.Comment;
            }

            var parts = new List<string>();
            if ((Model.Column?.DataType
                ?? (Model.RowEstimate is { } rows and >= 0 ? string.Format(CultureInfo.CurrentCulture, Loc.Instance["Explorer.Rows"], rows) : null)
                ?? Model.Routine?.Arguments
                ?? Model.Comment) is { } text)
            {
                parts.Add(text);
            }

            if (options.ShowSizes && Model.SizeBytes is { } size)
            {
                parts.Add(PropertiesToolViewModel.FormatBytes(size));
            }

            if (options.ShowRefreshTime && Model.Kind == ObjectKind.Schema && Model.RefreshedAt is { } at)
            {
                parts.Add(Loc.Instance.Format("Explorer.LoadedAt", at.ToLocalTime().ToString("T", CultureInfo.CurrentCulture)));
            }

            return parts.Count == 0 ? null : string.Join(" · ", parts);
        }
    }

    /// <summary>Quick documentation: kind, qualified name, comment and details.</summary>
    public string ToolTip => string.Join('\n', new[] { $"{(IsVirtual ? Loc.Instance["Virtual.Prefix"] + " " : string.Empty)}{Model.Kind} {string.Join('.', Model.Path)}", Model.Comment, Model.Column?.DataType ?? Model.Routine?.Arguments,
        Model.Properties.TryGetValue(BundledCatalogs.Marker, out var version) ? Loc.Instance.Format("Explorer.BundledFrom", version) : null }
        .Where(s => !string.IsNullOrEmpty(s)));

    /// <summary>Children of a database, schema, table or other object, laid out by the explorer's view options.</summary>
    internal static IReadOnlyList<ExplorerNode> Groups(DataSourceNode source, string? database, DbObject model, ObjectLevel level)
    {
        var options = source.Owner.Options;
        var filter = source.Owner.ObjectFilterFor(source);
        var tableLike = model.Kind is ObjectKind.Table or ObjectKind.View or ObjectKind.MaterializedView or ObjectKind.ForeignTable;
        if (tableLike && (!options.ShowTableChildren || options.ViewMode == ExplorerViewMode.Simple))
        {
            return [];
        }

        var result = new List<ExplorerNode>();
        if (model.Kind == ObjectKind.Database && level != ObjectLevel.Server)
        {
            var defaultSchema = source.Source.DefaultSchema is { Length: > 0 } named ? named : "public";
            result.AddRange(Sort(model.ChildrenOf(ObjectKind.Schema)
                .Where(s => (!options.DefaultSchemaOnly || s.Name == defaultSchema) && (options.ShowSystemObjects || !s.IsSystem) && source.Owner.SchemaVisible(source.Source, s.Name) && source.Owner.NameOrTagMatches(source, database, s, filter)
                    && source.Owner.ObjectShown(source, database, s) && source.Owner.FiltersPass(source, s)), options)
                .Select(s => new ObjectNode(source, database, s)));
        }

        bool Wanted(DbObject child) => (model.Kind != ObjectKind.Database || level switch
        {
            ObjectLevel.Server => IsServerObject(source, child),
            ObjectLevel.Database => !IsServerObject(source, child),
            _ => true,
        }) && Shown(child.Kind, options) && (options.ShowSystemObjects || !child.IsSystem)
            && !(options.NonEmptyTablesOnly && child.Kind == ObjectKind.Table && child.RowEstimate == 0)
            && (tableLike || source.Owner.NameOrTagMatches(source, database, child, filter))
            && source.Owner.ObjectShown(source, database, child)
            && source.Owner.FiltersPass(source, child);

        // An index that backs a key is shown as the key.
        var keys = model.Children.Where(c => c.Kind is ObjectKind.PrimaryKey or ObjectKind.UniqueKey or ObjectKind.ExclusionConstraint).Select(c => c.Name).ToHashSet(StringComparer.Ordinal);
        var candidates = model.Children.Where(c => c.Kind != ObjectKind.Schema && Wanted(c) && !(c.Kind == ObjectKind.Index && keys.Contains(c.Name))).ToList();
        if (!tableLike && model.Kind == ObjectKind.Schema && options.ConstraintsUnderSchema && options.ViewMode != ExplorerViewMode.Simple)
        {
            // Keys, indexes and triggers of the schema's tables, listed under the schema too.
            var elementKeys = model.Children.SelectMany(t => t.Children.Where(c => c.Kind is ObjectKind.PrimaryKey or ObjectKind.UniqueKey)).Select(c => c.Name).ToHashSet(StringComparer.Ordinal);
            result.AddRange(Folders(source, database, model, [.. model.Children.SelectMany(t => t.Children)
                .Where(c => SchemaLevelElements.Contains(c.Kind) && !(c.Kind == ObjectKind.Index && elementKeys.Contains(c.Name)))], TableGroupOrder, options));
        }

        if (!tableLike && !options.GroupByKind && model.Kind is ObjectKind.Schema or ObjectKind.Database)
        {
            // Without kind folders, objects sit directly under their schema, sorted.
            result.AddRange(PrefixFolders(source.Owner.VirtualFolders(source, string.Join('.', model.Path), [.. Sort(candidates, options).Select(c => (ExplorerNode)new ObjectNode(source, database, c))]), options));
            return result;
        }

        var sections = new List<ExplorerNode>();
        if (source.IsSqlServer && model.Kind == ObjectKind.Database)
        {
            // SQL Server's rarely used objects sit in sections of their own: security, storage, programmability, server objects.
            foreach (var section in candidates.Where(c => SqlServerSection(c) is not null).GroupBy(c => SqlServerSection(c)!).OrderBy(g => Array.IndexOf(SqlServerSections, g.Key)))
            {
                var icon = section.Key switch
                {
                    "Explorer.Security" => "ShieldUser",
                    "Explorer.Storage" => "HardDrive",
                    "Explorer.ServerObjects" => "Server",
                    _ => "Code",
                };
                sections.Add(new GroupNode(Loc.Instance[section.Key], icon, [.. Folders(source, database, model, [.. section], GroupOrder, options)]).Fill());
            }

            candidates.RemoveAll(c => SqlServerSection(c) is not null);
        }

        result.InsertRange(model.Kind == ObjectKind.Database ? result.Count : 0, Folders(source, database, model, candidates, tableLike ? TableGroupOrder : GroupOrder, options));
        result.AddRange(sections);
        return result;
    }

    /// <summary>The sections of a SQL Server database, in their order.</summary>
    private static readonly string[] SqlServerSections = ["Explorer.Programmability", "Explorer.Storage", "Explorer.Security", "Explorer.ServerObjects"];

    /// <summary>What a SQL Server object is for its section and folder: "other:" and its subtype, a server or database trigger, a user or role, or its kind.</summary>
    private static string SqlServerShape(DbObject item) => item.Kind switch
    {
        ObjectKind.Other => "other:" + item.Subtype,
        ObjectKind.EventTrigger => item.Subtype == "server" ? "server-trigger" : "database-trigger",
        ObjectKind.Role => item.Subtype is "role" or "application-role" ? "role" : "user",
        _ => item.Kind.ToString(),
    };

    /// <summary>The section of each SQL Server shape shown in one.</summary>
    private static readonly Dictionary<string, string> SqlServerSectionOf = new(StringComparer.Ordinal)
    {
        ["server-trigger"] = "Explorer.ServerObjects",
        ["other:linked-server"] = "Explorer.ServerObjects",
        ["database-trigger"] = "Explorer.Programmability",
        ["other:assembly"] = "Explorer.Programmability",
        [nameof(ObjectKind.Tablespace)] = "Explorer.Storage",
        ["other:partition-function"] = "Explorer.Storage",
        ["other:partition-scheme"] = "Explorer.Storage",
        ["other:fulltext-catalog"] = "Explorer.Storage",
        ["role"] = "Explorer.Security",
        ["user"] = "Explorer.Security",
        ["other:certificate"] = "Explorer.Security",
        ["other:symmetric-key"] = "Explorer.Security",
        ["other:asymmetric-key"] = "Explorer.Security",
    };

    /// <summary>The folders SQL Server names its own way: users apart from roles, filegroups, keys, catalogs, database and server triggers.</summary>
    private static readonly Dictionary<string, (string Key, string Icon)> SqlServerFolders = new(StringComparer.Ordinal)
    {
        ["user"] = ("Explorer.Users", "Users"),
        [nameof(ObjectKind.Tablespace)] = ("Explorer.Filegroups", "HardDrive"),
        ["server-trigger"] = ("Explorer.ServerTriggers", "Zap"),
        ["other:linked-server"] = ("Explorer.LinkedServers", "Link"),
        ["database-trigger"] = ("Explorer.DatabaseTriggers", "Zap"),
        ["other:assembly"] = ("Explorer.Assemblies", "Package"),
        ["other:partition-function"] = ("Explorer.PartitionFunctions", "SquareFunction"),
        ["other:partition-scheme"] = ("Explorer.PartitionSchemes", "Columns2"),
        ["other:fulltext-catalog"] = ("Explorer.FullTextCatalogs", "TextSearch"),
        ["other:certificate"] = ("Explorer.Certificates", "ShieldCheck"),
        ["other:symmetric-key"] = ("Explorer.EncryptionKeys", "Key"),
        ["other:asymmetric-key"] = ("Explorer.EncryptionKeys", "Key"),
    };

    /// <summary>The section a database-level SQL Server object goes in, or null for one shown as usual.</summary>
    internal static string? SqlServerSection(DbObject item) => SqlServerSectionOf.GetValueOrDefault(SqlServerShape(item));

    /// <summary>
    /// Whether an object of the data source's database is the server's (shown beside the databases): roles and tablespaces on
    /// PostgreSQL and MySQL; on SQL Server, whose principals and filegroups belong to each database, only the server triggers.
    /// </summary>
    private static bool IsServerObject(DataSourceNode source, DbObject child) =>
        source.IsSqlServer ? child is { Kind: ObjectKind.EventTrigger, Subtype: "server" } or { Kind: ObjectKind.Other, Subtype: "linked-server" } : ServerKinds.Contains(child.Kind);

    private static bool Shown(ObjectKind kind, ExplorerSettings options) => options.ViewMode switch
    {
        ExplorerViewMode.Simple => SimpleKinds.Contains(kind),
        ExplorerViewMode.Custom => !options.HiddenKinds.Contains(kind.ToString()),
        _ => true,
    };

    /// <summary>One folder per group of kinds that has objects; a single-object folder shows the object when folders are compact.</summary>
    private static IEnumerable<ExplorerNode> Folders(DataSourceNode source, string? database, DbObject container, List<DbObject> items, (ObjectKind Kind, string Key, string Icon)[] order, ExplorerSettings options)
    {
        foreach (var group in order.GroupBy(g => g.Key))
        {
            var kinds = group.Select(g => g.Kind).ToHashSet();
            var kindItems = items.Where(c => kinds.Contains(c.Kind));
            foreach (var folder in (order == GroupOrder ? Sort(kindItems, options) : kindItems).GroupBy(c => FolderOf(source, c, group.Key, group.First().Icon)))
            {
                var members = folder.Select(c => (ExplorerNode)new ObjectNode(source, database, c)).ToList();
                yield return members.Count == 1 && options.CompactFolders
                    ? members[0]
                    : new GroupNode(Loc.Instance[folder.Key.Key], folder.Key.Icon, PrefixFolders(source.Owner.VirtualFolders(source, string.Join('.', container.Path), members), options)).Fill();
            }
        }
    }

    /// <summary>The folder of an object: its kind's, or one named the engine's way (MySQL's events, partitions and users).</summary>
    internal static (string Key, string Icon) FolderOf(DataSourceNode source, DbObject item, string key, string icon) => item switch
    {
        { Kind: ObjectKind.Job, Subtype: "event" } => ("Explorer.Events", "Timer"),
        { Kind: ObjectKind.Other, Subtype: "partition" } => ("Explorer.Partitions", "Columns2"),
        { Kind: ObjectKind.Role } when source.SchemasAreDatabases => ("Explorer.Users", "Users"),
        _ when source.IsSqlServer => SqlServerFolderOf(item, key, icon),
        _ => (key, icon),
    };

    private static (string Key, string Icon) SqlServerFolderOf(DbObject item, string key, string icon) =>
        SqlServerFolders.TryGetValue(SqlServerShape(item), out var folder) ? folder : (key, icon);

    /// <summary>With "group by prefix", objects whose names share the part before "_" (two or more) go in a folder of their own.</summary>
    internal static IReadOnlyList<ExplorerNode> PrefixFolders(IReadOnlyList<ExplorerNode> nodes, ExplorerSettings options)
    {
        if (!options.GroupByPrefix)
        {
            return nodes;
        }

        static string? PrefixOf(string name) => name.IndexOfAny(['_', '$', '-'], 1) is var i and > 0 ? name[..i] : null;
        var counts = nodes.GroupBy(n => PrefixOf(n.Label) ?? string.Empty).Where(g => g.Key.Length > 0 && g.Count() > 1).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
        var result = new List<ExplorerNode>();
        var done = new HashSet<string>(StringComparer.Ordinal);
        foreach (var node in nodes)
        {
            if (PrefixOf(node.Label) is { } prefix && counts.TryGetValue(prefix, out var members))
            {
                if (done.Add(prefix))
                {
                    result.Add(new GroupNode(prefix + "_…", "Folder", members).Fill());
                }
            }
            else
            {
                result.Add(node);
            }
        }

        return result;
    }

    /// <summary>Alphabetical (case-insensitive, numbers in numeric order) or as the server listed them.</summary>
    internal static IEnumerable<DbObject> Sort(IEnumerable<DbObject> items, ExplorerSettings options) =>
        options.SortOrder == ExplorerSortOrder.Natural ? items : items.OrderBy(i => i.Name, NaturalComparer.Instance);
}

/// <summary>Compares names ignoring case, with runs of digits compared as numbers ("t2" before "t10").</summary>
public sealed class NaturalComparer : IComparer<string>
{
    public static NaturalComparer Instance { get; } = new();

    public int Compare(string? x, string? y)
    {
        x ??= string.Empty;
        y ??= string.Empty;
        int i = 0, j = 0;
        while (i < x.Length && j < y.Length)
        {
            if (char.IsAsciiDigit(x[i]) && char.IsAsciiDigit(y[j]))
            {
                var startX = i;
                var startY = j;
                while (i < x.Length && char.IsAsciiDigit(x[i]))
                {
                    i++;
                }

                while (j < y.Length && char.IsAsciiDigit(y[j]))
                {
                    j++;
                }

                var a = x[startX..i].TrimStart('0');
                var b = y[startY..j].TrimStart('0');
                var byNumber = a.Length != b.Length ? a.Length.CompareTo(b.Length) : string.CompareOrdinal(a, b);
                if (byNumber != 0)
                {
                    return byNumber;
                }

                continue;
            }

            var byChar = char.ToUpperInvariant(x[i]).CompareTo(char.ToUpperInvariant(y[j]));
            if (byChar != 0)
            {
                return byChar;
            }

            i++;
            j++;
        }

        var byLength = (x.Length - i).CompareTo(y.Length - j);
        return byLength != 0 ? byLength : string.CompareOrdinal(x, y);
    }
}

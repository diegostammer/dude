using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dock.Model.Mvvm.Controls;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.Core.Connections;
using Dude.Sdk.Metadata;
using Dude.Sdk.Servers;

namespace Dude.App.ViewModels;

/// <summary>A node of the database explorer tree.</summary>
public abstract partial class ExplorerNode : ObservableObject
{
    protected ExplorerNode() => Children.CollectionChanged += (_, e) =>
    {
        foreach (var child in e.NewItems?.OfType<ExplorerNode>() ?? [])
        {
            child.Parent = this;
        }
    };

    public ObservableCollection<ExplorerNode> Children { get; } = [];

    /// <summary>The node this one is shown under (null for a root).</summary>
    public ExplorerNode? Parent { get; private set; }

    /// <summary>Text shown in the tree.</summary>
    public abstract string Label { get; }

    /// <summary>Icon name (see <see cref="Controls.IconData"/>).</summary>
    public abstract string Icon { get; }

    /// <summary>Muted text after the label (type, row count, host).</summary>
    public virtual string? Detail => null;

    [ObservableProperty]
    public partial bool IsExpanded { get; set; }

    [ObservableProperty]
    public partial bool IsLoading { get; set; }

    /// <summary>Error from the last load, shown as a child node.</summary>
    [ObservableProperty]
    public partial string? Error { get; set; }

    /// <summary>Children are loaded on first expansion.</summary>
    public virtual bool HasLazyChildren => false;

    private bool _loaded;

    partial void OnIsExpandedChanged(bool value)
    {
        if (value && HasLazyChildren && !_loaded)
        {
            _loaded = true;
            _ = LoadAsync();
        }
    }

    /// <summary>Loads (or reloads) the children.</summary>
    public async Task LoadAsync()
    {
        IsLoading = true;
        Error = null;
        try
        {
            var children = await LoadChildrenAsync().ConfigureAwait(true);
            Children.Clear();
            foreach (var child in children)
            {
                Children.Add(child);
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _loaded = false; // opening the node again tries again
            Children.Clear();
            Error = e.Message;
            Children.Add(new MessageNode(e.Message, "CircleX"));
        }
        finally
        {
            IsLoading = false;
        }
    }

    /// <summary>Forgets loaded children so the next expansion loads them again.</summary>
    public void Invalidate()
    {
        _loaded = false;
        Children.Clear();
        if (HasLazyChildren)
        {
            Children.Add(new MessageNode(Loc.Instance["Explorer.Loading"], "Loader"));
        }
    }

    protected virtual Task<IReadOnlyList<ExplorerNode>> LoadChildrenAsync() => Task.FromResult<IReadOnlyList<ExplorerNode>>([]);

    /// <summary>This node and every node below it, depth first.</summary>
    public IEnumerable<ExplorerNode> SelfAndDescendants() => Children.SelectMany(c => c.SelfAndDescendants()).Prepend(this);

    /// <summary>Labels from just below <paramref name="top"/> down to this node, e.g. "Tables/orders".</summary>
    internal string PathBelow(ExplorerNode top)
    {
        var labels = new List<string>();
        for (var node = this; node is not null && node != top; node = node.Parent)
        {
            labels.Add(node.Label);
        }

        labels.Reverse();
        return string.Join('/', labels);
    }
}

/// <summary>A message in the tree: "Loading…", an error, "No objects".</summary>
public sealed class MessageNode(string text, string icon) : ExplorerNode
{
    public override string Label => text;

    public override string Icon => icon;
}

/// <summary>A folder of data sources, with its own colour (inherited by subfolders) and icon.</summary>
public sealed class FolderNode(string path, string? color = null, string? icon = null) : ExplorerNode
{
    public string Path => path;

    public override string Label => path.Contains('/', StringComparison.Ordinal) ? path[(path.LastIndexOf('/') + 1)..] : path;

    public override string Icon => icon ?? "Folder";

    /// <summary>The folder's colour (its own or a parent's), or null for the default.</summary>
    public string? Color => color;

    public bool HasColor => color is not null;
}

/// <summary>Which object groups a database's children show (one database per data source, or server and database levels apart).</summary>
public enum ObjectLevel
{
    /// <summary>Schemas, database objects and server objects together (single-database data sources).</summary>
    All,

    /// <summary>Only server-wide objects: roles and tablespaces (next to the "Databases" group).</summary>
    Server,

    /// <summary>Schemas and database objects, without the server-wide ones.</summary>
    Database,
}

/// <summary>A data source: connects on expansion and shows its databases or schemas.</summary>
public sealed partial class DataSourceNode : ExplorerNode
{
    public DataSourceNode(ExplorerToolViewModel owner, DataSource source)
    {
        Owner = owner;
        Source = source;
        Invalidate();
    }

    internal ExplorerToolViewModel Owner { get; }

    public DataSource Source { get; private set; }

    public override string Label => Source.Name;

    /// <summary>The data source's own icon, else its connection type's, else a database.</summary>
    public override string Icon => Source.Icon ?? Type.Icon ?? "Database";

    public override string? Detail => Source.Database is null ? Source.Host : $"{Source.Database}@{Source.Host}";

    /// <summary>The connection type (Development, Production, a custom one…).</summary>
    public ConnectionType Type => ConnectionTypes.Find(Source.ConnectionType, Owner.Services.DataSources.ConnectionTypes);

    /// <summary>Tooltip: where it connects and its connection type.</summary>
    public string ToolTip => $"{Detail}\n{Loc.Instance["DataSource.Type"]}: {Type.Name}";

    /// <summary>Accent colour of the data source (its own or its connection type's).</summary>
    public string Color => ConnectionTypes.ColorOf(Source, Owner.Services.DataSources.ConnectionTypes);

    /// <summary>Starred data sources show a star and come first in their folder.</summary>
    public bool IsStarred => Source.Starred;

    [ObservableProperty]
    public partial bool IsConnected { get; set; }

    /// <summary>The loaded metadata (database node with schemas), cached until refreshed.</summary>
    public DbObject? Model { get; private set; }

    /// <summary>What the server told about itself when the explorer connected.</summary>
    public ServerProfile? Server { get; private set; }

    public override bool HasLazyChildren => true;

    public void Update(DataSource source)
    {
        Source = source;
        OnPropertyChanged(nameof(Label));
        OnPropertyChanged(nameof(Detail));
        OnPropertyChanged(nameof(Color));
        OnPropertyChanged(nameof(Icon));
        OnPropertyChanged(nameof(Type));
        OnPropertyChanged(nameof(ToolTip));
        OnPropertyChanged(nameof(IsStarred));
    }

    protected override async Task<IReadOnlyList<ExplorerNode>> LoadChildrenAsync()
    {
        var connection = await Owner.MetadataConnectionAsync(Source).ConfigureAwait(true);
        IsConnected = true;
        Server = connection.Session.Server;
        var inspector = (ISchemaInspector)connection.Session;
        Model = await inspector.InspectAsync(Owner.ScopeFor(Source)).ConfigureAwait(true);
        Owner.NodeLoaded(this);
        if (Source.SingleDatabase)
        {
            return ObjectNode.Groups(this, null, Model, ObjectLevel.All);
        }

        // Every database of the server, the connected one already loaded and open; server-wide objects beside them.
        var current = Model;
        var databases = (await inspector.ListDatabasesAsync().ConfigureAwait(true))
            .Where(d => Owner.ShowSystemObjects || !d.IsSystem || d.Name == current.Name)
            .Select(d => new DatabaseNode(this, d, d.Name == current.Name ? current : null));
        var group = new GroupNode(Loc.Instance["Explorer.Databases"], "Database", databases) { IsExpanded = true }.Fill();
        return [group, .. ObjectNode.Groups(this, null, Model, ObjectLevel.Server)];
    }

    /// <summary>Reloads the metadata (after DDL, or the Refresh button).</summary>
    public Task RefreshAsync()
    {
        Invalidate();
        IsExpanded = true;
        return LoadAsync();
    }

    public void MarkDisconnected()
    {
        IsConnected = false;
        Model = null;
        Server = null;
        IsExpanded = false;
        Invalidate();
    }
}

/// <summary>A database of a server that shows all its databases: loads its schemas on its own connection when expanded.</summary>
public sealed class DatabaseNode : ExplorerNode
{
    private readonly DbObject? _preloaded;

    public DatabaseNode(DataSourceNode source, DbObject info, DbObject? loaded = null)
    {
        Source = source;
        Info = info;
        _preloaded = loaded;
        Model = loaded;
        if (loaded is null)
        {
            Invalidate();
        }
        else
        {
            foreach (var child in ObjectNode.Groups(source, null, loaded, ObjectLevel.Database))
            {
                Children.Add(child);
            }

            IsExpanded = true;
        }
    }

    public DataSourceNode Source { get; }

    /// <summary>The database as the server lists it (owner, encoding, collation, comment).</summary>
    public DbObject Info { get; }

    /// <summary>Its schemas and objects, once loaded.</summary>
    public DbObject? Model { get; private set; }

    /// <summary>The database the data source connects to (loaded with it, on the explorer's main connection).</summary>
    public bool IsCurrent => _preloaded is not null;

    /// <summary>The database to connect to for this node's objects: null for the data source's own.</summary>
    public string? Database => IsCurrent ? null : Info.Name;

    public override string Label => Info.Name;

    public override string Icon => "Database";

    public override string? Detail => IsCurrent ? Loc.Instance["Explorer.CurrentDatabase"] : Info.Comment;

    public override bool HasLazyChildren => !IsCurrent;

    protected override async Task<IReadOnlyList<ExplorerNode>> LoadChildrenAsync()
    {
        var connection = await Source.Owner.MetadataConnectionAsync(Source.Source, Info.Name).ConfigureAwait(true);
        Model = await ((ISchemaInspector)connection.Session).InspectAsync(Source.Owner.ScopeFor(Source.Source)).ConfigureAwait(true);
        return ObjectNode.Groups(Source, Info.Name, Model, ObjectLevel.Database);
    }
}

/// <summary>A group of objects of one kind ("Tables", "Views", …).</summary>
public sealed class GroupNode(string label, string icon, IEnumerable<ExplorerNode> items) : ExplorerNode
{
    public override string Label => label;

    public override string Icon => icon;

    public override string? Detail => Children.Count.ToString(System.Globalization.CultureInfo.InvariantCulture);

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
public sealed class ObjectNode : ExplorerNode
{
    /// <summary>Objects of the whole server, shown once beside the databases.</summary>
    private static readonly HashSet<ObjectKind> ServerKinds = [ObjectKind.Role, ObjectKind.Tablespace];

    private static readonly (ObjectKind Kind, string Key, string Icon)[] GroupOrder =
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

    public override string Label => Model.Name;

    public override string Icon => Model.Kind switch
    {
        ObjectKind.Schema => "FolderTree",
        ObjectKind.Table or ObjectKind.ForeignTable => "Table",
        ObjectKind.View or ObjectKind.MaterializedView => "Eye",
        ObjectKind.Column => Model.Properties.ContainsKey("identity") ? "KeyRound" : "Columns3",
        ObjectKind.PrimaryKey or ObjectKind.UniqueKey => "KeyRound",
        ObjectKind.ForeignKey => "Link",
        ObjectKind.Index or ObjectKind.Sequence => "ListOrdered",
        ObjectKind.Function or ObjectKind.Procedure or ObjectKind.Aggregate => "SquareFunction",
        ObjectKind.Trigger or ObjectKind.EventTrigger => "Zap",
        _ => GroupOrder.FirstOrDefault(g => g.Kind == Model.Kind).Icon ?? "Shapes",
    };

    public override string? Detail => Model.Column?.DataType
        ?? (Model.RowEstimate is { } rows and >= 0 ? string.Format(System.Globalization.CultureInfo.CurrentCulture, Loc.Instance["Explorer.Rows"], rows) : null)
        ?? Model.Routine?.Arguments
        ?? Model.Comment;

    /// <summary>Children of a database, schema, table or other object, grouped by kind.</summary>
    internal static IReadOnlyList<ExplorerNode> Groups(DataSourceNode source, string? database, DbObject model, ObjectLevel level)
    {
        var tableLike = model.Kind is ObjectKind.Table or ObjectKind.View or ObjectKind.MaterializedView or ObjectKind.ForeignTable;
        var system = source.Owner.ShowSystemObjects;
        var result = new List<ExplorerNode>();
        if (model.Kind == ObjectKind.Database && level != ObjectLevel.Server)
        {
            result.AddRange(model.ChildrenOf(ObjectKind.Schema).Select(s => new ObjectNode(source, database, s)));
        }

        bool Wanted(DbObject child) => model.Kind != ObjectKind.Database || level switch
        {
            ObjectLevel.Server => ServerKinds.Contains(child.Kind),
            ObjectLevel.Database => !ServerKinds.Contains(child.Kind),
            _ => true,
        };

        // An index that backs a key is shown as the key.
        var keys = model.Children.Where(c => c.Kind is ObjectKind.PrimaryKey or ObjectKind.UniqueKey or ObjectKind.ExclusionConstraint).Select(c => c.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var group in (tableLike ? TableGroupOrder : GroupOrder).GroupBy(g => g.Key))
        {
            var kinds = group.Select(g => g.Kind).ToHashSet();
            var items = model.Children.Where(c => kinds.Contains(c.Kind)
                && Wanted(c)
                && (system || !c.IsSystem)
                && !(c.Kind == ObjectKind.Index && keys.Contains(c.Name))).ToList();
            if (items.Count > 0)
            {
                result.Add(new GroupNode(Loc.Instance[group.Key], group.First().Icon, items.Select(i => new ObjectNode(source, database, i))).Fill());
            }
        }

        return result;
    }
}

/// <summary>The database explorer tool window: data sources by folder, their objects, and actions on them.</summary>
public sealed partial class ExplorerToolViewModel : Tool
{
    /// <summary>The explorer's metadata connections, by data source and database ("" for the data source's own).</summary>
    private readonly Dictionary<(Guid Source, string Database), Connection> _metadata = [];

    public ExplorerToolViewModel(AppServices services)
    {
        Services = services;
        Id = "explorer";
        Title = Loc.Instance["Explorer.Title"];
        CanClose = false;
        services.DataSources.Changed += (_, _) => Rebuild();
        Rebuild();
    }

    public AppServices Services { get; }

    public ObservableCollection<ExplorerNode> Roots { get; } = [];

    [ObservableProperty]
    public partial ExplorerNode? Selected { get; set; }

    [ObservableProperty]
    public partial string Filter { get; set; } = string.Empty;

    public bool HasNoDataSources => Roots.Count == 0 && Filter.Length == 0 && !ShowOnlyFavourites;

    /// <summary>Raised to open the data-source editor (null: a new data source).</summary>
    public event EventHandler<DataSource?>? EditRequested;

    /// <summary>Raised to open a query console on a data source.</summary>
    public event EventHandler<DataSource>? ConsoleRequested;

    /// <summary>Asks before deleting a data source; null deletes without asking.</summary>
    public Func<DataSource, Task<bool>>? ConfirmDelete { get; set; }

    /// <summary>Asks a yes/no question (title, message); null answers yes.</summary>
    public Func<string, string, Task<bool>>? Confirm { get; set; }

    /// <summary>Asks for a line of text (title, initial text, suggestions); null or a cancel gives null.</summary>
    public Func<string, string, Func<string, IEnumerable<string>>?, Task<string?>>? AskText { get; set; }

    /// <summary>Asks for a colour and icon (title, colour, icon, default icon); null when cancelled.</summary>
    public Func<string, string?, string?, string, Task<Appearance?>>? AskAppearance { get; set; }

    /// <summary>Raised to open the connection types manager.</summary>
    public event EventHandler? ManageTypesRequested;

    /// <summary>Raised to open an object (a table's data, a view's source).</summary>
    public event EventHandler<ObjectNode>? OpenRequested;

    /// <summary>Raised to query a table or view in a new console.</summary>
    public event EventHandler<ObjectNode>? QueryRequested;

    /// <summary>Show system schemas, system roles, template databases and other built-in objects.</summary>
    [ObservableProperty]
    public partial bool ShowSystemObjects { get; set; }

    /// <summary>Show only starred data sources.</summary>
    [ObservableProperty]
    public partial bool ShowOnlyFavourites { get; set; }

    partial void OnFilterChanged(string value) => Rebuild();

    partial void OnShowOnlyFavouritesChanged(bool value) => Rebuild();

    /// <summary>Loads connected data sources again, with or without the system objects.</summary>
    partial void OnShowSystemObjectsChanged(bool value)
    {
        foreach (var node in Roots.SelectMany(Flatten).OfType<DataSourceNode>().Where(n => n.IsConnected).ToList())
        {
            _ = node.RefreshAsync();
        }
    }

    partial void OnSelectedChanged(ExplorerNode? value) => SelectionChanged();

    /// <summary>A data source finished connecting: the properties panel shows its server when it is selected.</summary>
    internal void NodeLoaded(ExplorerNode node)
    {
        if (Selected == node)
        {
            SelectionChanged();
        }
    }

    private IReadOnlyList<ExplorerNode> _selection = [];

    /// <summary>Takes the tree's selection (several rows with Ctrl or Shift).</summary>
    public void SetSelection(IEnumerable<ExplorerNode> nodes)
    {
        _selection = [.. nodes];
        SelectionChanged();
    }

    private void SelectionChanged()
    {
        foreach (var name in new[]
        {
            nameof(IsFolderSelected), nameof(IsDataSourceNodeSelected), nameof(IsSourceSelected), nameof(IsObjectSelected),
            nameof(CanChangeAppearance), nameof(CanMove), nameof(IsSingleDataSourceSelected), nameof(HasDefinition), nameof(IsStarredSelected),
            nameof(SelectedSourceNodes), nameof(IsDatabaseSelected), nameof(CanCopyName), nameof(CanStar),
        })
        {
            OnPropertyChanged(name);
        }

        SelectedNodeChanged?.Invoke(this, Selected);
    }

    /// <summary>Raised when the selected node changes (the properties panel follows it).</summary>
    public event EventHandler<ExplorerNode?>? SelectedNodeChanged;

    /// <summary>Data sources selected in the tree: every selected data source row, or the single selected one.</summary>
    public IReadOnlyList<DataSourceNode> SelectedSourceNodes =>
        Selected is null ? []
        : _selection.Contains(Selected) ? [.. _selection.OfType<DataSourceNode>()]
        : Selected is DataSourceNode single ? [single] : [];

    public bool IsFolderSelected => Selected is FolderNode;

    /// <summary>The data source node itself is selected (not an object under it).</summary>
    public bool IsDataSourceNodeSelected => Selected is DataSourceNode;

    /// <summary>Exactly one data source is selected (edit, duplicate, colour).</summary>
    public bool IsSingleDataSourceSelected => Selected is DataSourceNode && SelectedSourceNodes.Count <= 1;

    /// <summary>A data source or an object under it is selected.</summary>
    public bool IsSourceSelected => SelectedSource is not null;

    public bool IsObjectSelected => Selected is ObjectNode;

    public bool IsDatabaseSelected => Selected is DatabaseNode;

    /// <summary>An object or a database: it may have DDL.</summary>
    public bool HasDefinition => Selected is ObjectNode or DatabaseNode;

    public bool CanCopyName => Selected is ObjectNode or DatabaseNode or DataSourceNode;

    /// <summary>Every selected data source is starred (the menu offers to unstar them).</summary>
    public bool IsStarredSelected => SelectedSourceNodes is { Count: > 0 } nodes && nodes.All(n => n.IsStarred);

    public bool CanChangeAppearance => Selected is FolderNode || IsSingleDataSourceSelected;

    public bool CanMove => Selected is FolderNode or DataSourceNode;

    /// <summary>The selected data source (the node or the one above the selected object, database or group).</summary>
    public DataSourceNode? SelectedSource
    {
        get
        {
            for (var node = Selected; node is not null; node = node.Parent)
            {
                if (node is DataSourceNode source)
                {
                    return source;
                }
            }

            return null;
        }
    }

    /// <summary>The selected folder: the folder node, or the folder of the selected data source ("" for the top level).</summary>
    public string SelectedFolder => Selected is FolderNode f ? f.Path : SelectedSource?.Source.Folder ?? string.Empty;

    /// <summary>Rebuilds folders and data sources from the store, keeping loaded nodes and collapsed folders.</summary>
    public void Rebuild()
    {
        var flat = Roots.SelectMany(Flatten).ToList();
        var existing = flat.OfType<DataSourceNode>().ToDictionary(d => d.Source.Id);
        var collapsed = flat.OfType<FolderNode>().Where(f => !f.IsExpanded).Select(f => f.Path).ToHashSet(StringComparer.Ordinal);
        Roots.Clear();
        var store = Services.DataSources;
        var sources = (Filter.Length == 0 ? store.All : store.Search(Filter))
            .Where(s => !ShowOnlyFavourites || s.Starred)
            .OrderBy(s => s.Starred ? 0 : 1) // starred first, each part in the user's order
            .ToList();
        var folders = new Dictionary<string, FolderNode>(StringComparer.Ordinal);
        FolderNode FolderFor(string path)
        {
            if (folders.TryGetValue(path, out var folder))
            {
                return folder;
            }

            folder = new FolderNode(path, store.FolderColorOf(path), store.FolderStyleOf(path).Icon) { IsExpanded = !collapsed.Contains(path) };
            folders[path] = folder;
            var parent = path.Contains('/', StringComparison.Ordinal) ? FolderFor(path[..path.LastIndexOf('/')]) : null;
            (parent?.Children ?? Roots).Add(folder);
            return folder;
        }

        if (Filter.Length == 0 && !ShowOnlyFavourites)
        {
            foreach (var folder in store.Folders)
            {
                FolderFor(folder); // empty folders show too
            }
        }

        foreach (var source in sources)
        {
            var node = existing.TryGetValue(source.Id, out var kept) ? kept : new DataSourceNode(this, source);
            node.Update(source);
            (source.Folder.Length == 0 ? Roots : FolderFor(source.Folder).Children).Add(node);
        }

        FoldersFirst(Roots);
        OnPropertyChanged(nameof(HasNoDataSources));
        OnPropertyChanged(nameof(ConnectionTypeChoices));
        SelectionChanged(); // starred and read-only state of the selection may have changed
    }

    /// <summary>Folders above data sources, each kept in its order (folders by name, data sources as the user ordered them).</summary>
    private static void FoldersFirst(ObservableCollection<ExplorerNode> nodes)
    {
        var ordered = nodes.OfType<FolderNode>().OrderBy(f => f.Label, StringComparer.CurrentCultureIgnoreCase).Cast<ExplorerNode>()
            .Concat(nodes.Where(n => n is not FolderNode)).ToList();
        for (var i = 0; i < ordered.Count; i++)
        {
            if (!ReferenceEquals(nodes[i], ordered[i]))
            {
                nodes.Move(nodes.IndexOf(ordered[i]), i);
            }
        }

        foreach (var folder in ordered.OfType<FolderNode>())
        {
            FoldersFirst(folder.Children);
        }
    }

    private static IEnumerable<ExplorerNode> Flatten(ExplorerNode node) => node.Children.SelectMany(Flatten).Prepend(node);

    /// <summary>The explorer's own connection to a data source (separate from consoles), opened on demand.</summary>
    /// <summary>
    /// The explorer's own connection to a data source (separate from consoles), opened on demand; with
    /// <paramref name="database"/>, one to another database of the same server.
    /// </summary>
    internal async Task<Connection> MetadataConnectionAsync(DataSource source, string? database = null)
    {
        var key = (source.Id, database ?? string.Empty);
        if (_metadata.TryGetValue(key, out var open) && !open.IsStale && open.Session.IsOpen)
        {
            return open;
        }

        var target = database is null ? source : source with { Database = database };
        var connection = await Services.Connections.OpenAsync(target, Services.DataSources).ConfigureAwait(true);
        _metadata[key] = connection;
        return connection;
    }

    /// <summary>What the explorer loads of a data source: its visible schemas, with system ones when shown.</summary>
    internal InspectionScope ScopeFor(DataSource source) =>
        new() { Schemas = source.VisibleSchemas, Level = IntrospectionLevel.NoSources, IncludeSystem = ShowSystemObjects };

    [RelayCommand]
    public void NewDataSource() => EditRequested?.Invoke(this, null);

    [RelayCommand]
    public void Edit()
    {
        if (SelectedSource is { } node)
        {
            EditRequested?.Invoke(this, node.Source);
        }
    }

    [RelayCommand]
    public void OpenConsole()
    {
        if (SelectedSource is { } node)
        {
            ConsoleRequested?.Invoke(this, node.Source);
        }
    }

    [RelayCommand]
    public async Task Refresh()
    {
        if (SelectedSource is { } node)
        {
            await node.RefreshAsync().ConfigureAwait(true);
        }
    }

    [RelayCommand]
    public async Task Disconnect()
    {
        if (SelectedSource is { } node)
        {
            await DisconnectAsync(node).ConfigureAwait(true);
        }
    }

    private async Task DisconnectAsync(DataSourceNode node)
    {
        foreach (var key in _metadata.Keys.Where(k => k.Source == node.Source.Id).ToList())
        {
            _metadata.Remove(key, out var connection);
            await connection!.DisposeAsync().ConfigureAwait(true);
        }

        await Services.Connections.DisconnectAsync(node.Source.Id).ConfigureAwait(true);
        node.MarkDisconnected();
    }

    [RelayCommand]
    public void Duplicate()
    {
        if (SelectedSource is { } node)
        {
            Services.DataSources.Duplicate(node.Source.Id, Services.Secrets);
        }
    }

    /// <summary>Deletes the selected data sources after asking once (one name, or how many).</summary>
    [RelayCommand]
    public async Task Delete()
    {
        var nodes = SelectedSourceNodes;
        if (nodes.Count == 0 && SelectedSource is { } single)
        {
            nodes = [single];
        }

        if (nodes.Count == 0)
        {
            return;
        }

        if (nodes.Count > 1)
        {
            if (Confirm is { } ask && !await ask(Loc.Instance["Explorer.Delete"], Loc.Instance.Format("Explorer.DeleteManyConfirm", nodes.Count)).ConfigureAwait(true))
            {
                return;
            }
        }
        else if (ConfirmDelete is { } confirm && !await confirm(nodes[0].Source).ConfigureAwait(true))
        {
            return;
        }

        foreach (var node in nodes)
        {
            await DisconnectAsync(node).ConfigureAwait(true);
            Services.DataSources.Remove(node.Source.Id, Services.Secrets);
        }
    }

    [RelayCommand]
    public void QueryInConsole()
    {
        if (Selected is ObjectNode node)
        {
            QueryRequested?.Invoke(this, node);
        }
    }

    [RelayCommand]
    public void Open()
    {
        if (Selected is ObjectNode node)
        {
            OpenRequested?.Invoke(this, node);
        }
    }

    /// <summary>Creates a folder inside the selected one (a subfolder), or at the top level.</summary>
    [RelayCommand]
    public async Task NewFolder()
    {
        var parent = SelectedFolder;
        if (await Ask(Loc.Instance["Explorer.NewFolder"], string.Empty).ConfigureAwait(true) is not { } name || DataSourceStore.NormalizeFolder(name).Length == 0)
        {
            return;
        }

        var path = DataSourceStore.NormalizeFolder(parent.Length == 0 ? name : parent + "/" + name);
        Services.DataSources.CreateFolder(path);
        SelectFolder(path);
    }

    [RelayCommand]
    public async Task RenameFolder()
    {
        if (Selected is not FolderNode folder
            || await Ask(Loc.Instance["Explorer.RenameFolder"], folder.Label).ConfigureAwait(true) is not { } name
            || DataSourceStore.NormalizeFolder(name).Length == 0)
        {
            return;
        }

        var parent = folder.Path.Contains('/', StringComparison.Ordinal) ? folder.Path[..folder.Path.LastIndexOf('/')] + "/" : string.Empty;
        var path = DataSourceStore.NormalizeFolder(parent + name.Replace('/', ' '));
        Services.DataSources.RenameFolder(folder.Path, path);
        SelectFolder(path);
    }

    /// <summary>Deletes the selected folder after asking; what it holds moves up to its parent.</summary>
    [RelayCommand]
    public async Task DeleteFolder()
    {
        if (Selected is not FolderNode folder)
        {
            return;
        }

        var message = string.Format(System.Globalization.CultureInfo.CurrentCulture, Loc.Instance["Explorer.DeleteFolderConfirm"], folder.Path);
        if (Confirm is null || await Confirm(Loc.Instance["Explorer.DeleteFolder"], message).ConfigureAwait(true))
        {
            Services.DataSources.DeleteFolder(folder.Path);
        }
    }

    /// <summary>Colour and icon of the selected folder or data source.</summary>
    [RelayCommand]
    public async Task ChangeAppearance()
    {
        if (AskAppearance is null)
        {
            return;
        }

        if (Selected is FolderNode folder)
        {
            var style = Services.DataSources.FolderStyleOf(folder.Path);
            if (await AskAppearance(folder.Label, style.Color, style.Icon, "Folder").ConfigureAwait(true) is { } chosen)
            {
                Services.DataSources.SetFolderStyle(folder.Path, chosen.Color, chosen.Icon);
            }
        }
        else if (SelectedSource is { } node)
        {
            var source = node.Source;
            if (await AskAppearance(source.Name, source.Color, source.Icon, node.Type.Icon ?? "Database").ConfigureAwait(true) is { } chosen)
            {
                Services.DataSources.Save(source with { Color = chosen.Color, Icon = chosen.Icon });
            }
        }
    }

    /// <summary>Moves the selected data source or folder into another folder (typed or picked; empty = top level).</summary>
    [RelayCommand]
    public async Task MoveToFolder()
    {
        var store = Services.DataSources;
        IEnumerable<string> Suggest(string text) => store.Folders.Where(f => f.Contains(text.Trim(), StringComparison.OrdinalIgnoreCase));
        switch (Selected)
        {
            case FolderNode folder when await Ask(Loc.Instance["Explorer.MoveTo"], ParentOf(folder.Path), Suggest).ConfigureAwait(true) is { } target:
                MoveFolder(folder.Path, target);
                break;
            case DataSourceNode node when await Ask(Loc.Instance["Explorer.MoveTo"], node.Source.Folder, Suggest).ConfigureAwait(true) is { } target:
                foreach (var each in SelectedSourceNodes.DefaultIfEmpty(node).ToList())
                {
                    MoveDataSource(each.Source.Id, target);
                }

                break;
        }
    }

    /// <summary>Moves a data source into a folder (drag and drop, Move to…); the folder is created when new.</summary>
    public void MoveDataSource(Guid id, string folder) => Services.DataSources.Move(id, null, DataSourceStore.NormalizeFolder(folder));

    /// <summary>Moves a folder into another; moving a folder into itself or its own subfolder is ignored.</summary>
    public void MoveFolder(string folder, string parent)
    {
        var into = DataSourceStore.NormalizeFolder(parent);
        if (into == folder || into.StartsWith(folder + "/", StringComparison.Ordinal) || ParentOf(folder) == into)
        {
            return;
        }

        Services.DataSources.MoveFolder(folder, into);
    }

    private static string ParentOf(string path) => path.Contains('/', StringComparison.Ordinal) ? path[..path.LastIndexOf('/')] : string.Empty;

    [RelayCommand]
    public void ManageConnectionTypes() => ManageTypesRequested?.Invoke(this, EventArgs.Empty);

    private Task<string?> Ask(string title, string text, Func<string, IEnumerable<string>>? suggest = null) =>
        AskText is null ? Task.FromResult<string?>(null) : AskText(title, text, suggest);

    private void SelectFolder(string path)
    {
        if (Roots.SelectMany(Flatten).OfType<FolderNode>().FirstOrDefault(f => f.Path == path) is { } node)
        {
            Selected = node;
        }
    }

    /// <summary>The qualified name of the selected object, for "Copy reference".</summary>
    public string? SelectedReference => Selected switch
    {
        ObjectNode node => Services.Drivers.Get(node.Source.Source.DriverId).Dialect.Qualify([.. node.Model.Path.Skip(1)]),
        DatabaseNode database => Services.Drivers.Get(database.Source.Source.DriverId).Dialect.Qualify([database.Info.Name]),
        _ => null,
    };
}

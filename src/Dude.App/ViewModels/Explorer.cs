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

    /// <summary>The failing policies of the server's health state on this node (shown with the policy health option), or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasHealthIssue))]
    public partial string? HealthIssue { get; set; }

    public bool HasHealthIssue => HealthIssue is not null;

    /// <summary>Error from the last load, shown as a child node.</summary>
    [ObservableProperty]
    public partial string? Error { get; set; }

    /// <summary>Children are loaded on first expansion.</summary>
    public virtual bool HasLazyChildren => false;

    private bool _loaded;

    /// <summary>The children that load on demand have been read.</summary>
    public bool IsLoaded => _loaded;

    partial void OnIsExpandedChanged(bool value)
    {
        if (value && HasLazyChildren && !_loaded)
        {
            _loaded = true;
            _ = LoadAsync();
        }

        for (var node = Parent; node is not null; node = node.Parent)
        {
            if (node is DataSourceNode source)
            {
                source.RememberExpanded(); // the data source keeps its open nodes for the next session
                return;
            }
        }
    }

    /// <summary>Loads (or reloads) the children.</summary>
    public async Task LoadAsync()
    {
        IsLoading = true;
        Error = null;
        try
        {
            var load = LoadChildrenAsync();
            var children = ExpandTimeout is { } limit ? await load.WaitAsync(limit).ConfigureAwait(true) : await load.ConfigureAwait(true);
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
            Error = e is TimeoutException ? Loc.Instance.Format("Explorer.ExpandTimedOut", (int)ExpandTimeout!.Value.TotalSeconds) : e.Message;
            Children.Add(new MessageNode(Error, "CircleX"));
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

    /// <summary>How long loading the children may take before the node gives up (the explorer's setting); null waits.</summary>
    protected virtual TimeSpan? ExpandTimeout => null;

    /// <summary>This node and every node below it, depth first.</summary>
    public IEnumerable<ExplorerNode> SelfAndDescendants() => Children.SelectMany(c => c.SelfAndDescendants()).Prepend(this);

    /// <summary>Labels from just below <paramref name="top"/> down to this node, e.g. "Tables/orders".</summary>
    internal string PathBelow(ExplorerNode? top)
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

/// <summary>A console wanted on a folder's data sources: the folder's name and its members.</summary>
public sealed record GroupConsoleRequest(string Folder, IReadOnlyList<DataSource> Members);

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
        services.Connections.OpenChanged += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(ConnectionsChanged);
        services.History.Added += (_, entry) => Avalonia.Threading.Dispatcher.UIThread.Post(() => StatementRan(entry));
        Rebuild();
        StartRefreshTimer();
    }

    public AppServices Services { get; }

    public ObservableCollection<ExplorerNode> Roots { get; } = [];

    [ObservableProperty]
    public partial ExplorerNode? Selected { get; set; }

    [ObservableProperty]
    public partial string Filter { get; set; } = string.Empty;

    /// <summary>There is nothing at all to show yet: no data source and no folder.</summary>
    public bool HasNoDataSources => Services.DataSources.All.Count == 0 && Services.DataSources.Folders.Count == 0;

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

    /// <summary>A console on every data source of a folder (with its subfolders) is wanted.</summary>
    public event EventHandler<GroupConsoleRequest>? GroupConsoleRequested;

    /// <summary>Opens a console that runs on every data source of the selected folder and its subfolders.</summary>
    [RelayCommand]
    public void QueryGroup()
    {
        if (Selected is not FolderNode folder)
        {
            return;
        }

        var members = Services.DataSources.InFolder(folder.Path, recursive: true).OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        if (members.Count > 0)
        {
            GroupConsoleRequested?.Invoke(this, new GroupConsoleRequest(folder.Label, members));
        }
    }

    /// <summary>The filter narrows data sources by name and, in loaded data sources, objects by name (opening what matches).</summary>
    partial void OnFilterChanged(string value)
    {
        ApplyOptions();
        if (value.Length > 0)
        {
            foreach (var node in AllNodes.Where(n => n is not DataSourceNode { Model: null } && n.Children.Count > 0 && n is not DatabaseNode { Model: null }))
            {
                node.IsExpanded = true;
            }
        }
    }

    /// <summary>The text objects of a data source are filtered by: the filter, unless the data source's own name matches it.</summary>
    internal string ObjectFilterFor(DataSourceNode source) =>
        Filter.Length == 0 || source.Source.Name.Contains(Filter, StringComparison.OrdinalIgnoreCase)
            || (TagFilter is { } tag && source.Source.Tags.Contains(tag, StringComparer.OrdinalIgnoreCase)) ? string.Empty : Filter;

    /// <summary>An object, or one below it, has a name containing <paramref name="filter"/>.</summary>
    internal static bool Matches(DbObject model, string filter) =>
        filter.Length == 0 || model.Descendants().Any(d => d.Name.Contains(filter, StringComparison.OrdinalIgnoreCase));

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
    /// <summary>The objects selected together (several with Ctrl or Shift), or the one selected.</summary>
    public IReadOnlyList<ObjectNode> SelectedObjects =>
        Selected switch
        {
            null => [],
            _ when _selection.Contains(Selected) => [.. _selection.OfType<ObjectNode>()],
            ObjectNode one => [one],
            _ => [],
        };

    public void SetSelection(IEnumerable<ExplorerNode> nodes)
    {
        _selection = [.. nodes];
        SelectionChanged();
    }

    private void SelectionChanged()
    {
        foreach (var name in new[]
        {
            nameof(IsFolderSelected), nameof(IsGroupOrSourceSelected), nameof(IsDataSourceNodeSelected), nameof(ShowsTreeCommands), nameof(IsSourceSelected), nameof(IsMySqlSource), nameof(IsNotMySqlSource), nameof(IsSqlServerSource), nameof(CanViewDependencies), nameof(IsObjectSelected), nameof(CanTag),
            nameof(CanChangeAppearance), nameof(CanMove), nameof(IsSingleDataSourceSelected), nameof(HasDefinition), nameof(IsStarredSelected),
            nameof(SelectedSourceNodes), nameof(CanCopyName), nameof(CanStar),
            nameof(IsPinnedSelected), nameof(CanPinObject), nameof(CanLocate), nameof(IsHiddenSelected), nameof(CanHide),
            nameof(HasObjectFilters), nameof(CanEditPrivileges), nameof(IsColumnSelected), nameof(CanListObjects),
            nameof(IsFileSelected), nameof(HasDatabaseFile), nameof(CanOpenCli), nameof(CanOpenMySqlCli), nameof(CanAddVirtual), nameof(HasVirtualMenu), nameof(CanAddVirtualView), nameof(IsVirtualSelected), nameof(HasVirtualColumns), nameof(CanGoToReferenced),
            nameof(CanFilterHere), nameof(CanInspect), nameof(CanCompareSchemas), nameof(CanImportShapefile), nameof(HasLabel), nameof(CanGroup), nameof(IsVirtualFolderSelected),
            nameof(IsPolicyFolderSelected), nameof(IsPolicySelected), nameof(IsPolicyItemSelected), nameof(CanFindInData), nameof(IsRoutineSelected), nameof(IsTableSelected), nameof(IsTableLikeSelected), nameof(IsSchemaSelected), nameof(CanRenameObject), nameof(CanDropObject), nameof(CanEditComment), nameof(HasChangeMenu),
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

    /// <summary>
    /// The tree's own commands (new connection or folder, import and export, connection types) show on folders, data
    /// sources and empty space, not on what is inside a data source, so object menus stay short enough to fit.
    /// </summary>
    public bool ShowsTreeCommands => Selected is null or FolderNode or DataSourceNode;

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
        var flat = AllNodes.ToList();
        var existing = flat.OfType<DataSourceNode>().ToDictionary(d => d.Source.Id);
        var collapsed = flat.OfType<FolderNode>().Where(f => !f.IsExpanded).Select(f => f.Path).ToHashSet(StringComparer.Ordinal);
        Roots.Clear();
        var store = Services.DataSources;
        var options = Options;
        var loaded = existing.Values.Where(n => n.Model is not null && Filter.Length > 0 && Matches(n.Model, Filter)).Select(n => n.Source.Id).ToHashSet();
        var sources = (Filter.Length == 0 ? store.All
                : TagFilter is { } tag ? store.All.Where(s => HasTag(s, tag))
                : store.Search(Filter).Concat(store.All.Where(s => loaded.Contains(s.Id))).Distinct())
            .Where(s => !ShowOnlyFavourites || s.Starred || options.Bookmarks.Any(b => b.DataSourceId == s.Id))
            .Where(s => options.ShowHidden || !options.HiddenDataSources.Contains(s.Id))
            .Where(s => s.Project is null || s.Project == Services.Workspaces.Current?.Directory)
            .Where(s => !options.ShowConnectedOnly || Services.Connections.IsConnected(s.Id))
            .Where(s => options.EngineFilter is null || s.DriverId == options.EngineFilter)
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

        if (Filter.Length == 0 && !ShowOnlyFavourites && !options.ShowConnectedOnly)
        {
            foreach (var folder in store.Folders.Where(_ => options.EngineFilter is null)) // one engine shown: only its data sources' folders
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
        OnPropertyChanged(nameof(EngineChoices));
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

    /// <summary>Every node of the tree, each root followed by the nodes below it.</summary>
    private IEnumerable<ExplorerNode> AllNodes
    {
        get
        {
            foreach (var root in Roots)
            {
                foreach (var node in root.SelfAndDescendants())
                {
                    yield return node;
                }
            }
        }
    }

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
        var connection = await Services.Connections.OpenAsync(target, Services.DataSources, role: SessionRole.Introspection).ConfigureAwait(true);
        _metadata[key] = connection;
        return connection;
    }

    /// <summary>What the explorer loads of a data source: its visible schemas, with system ones when shown.</summary>
    internal InspectionScope ScopeFor(DataSource source) => new()
    {
        Schemas = SchemaScope.IsPlain(source.VisibleSchemas) ? source.VisibleSchemas : [],
        Level = Options.LoadSources ? IntrospectionLevel.Full : IntrospectionLevel.NoSources,
        IncludeSystem = ShowSystemObjects,
    };

    /// <summary>Whether a schema is in the data source's visible schemas (names, "sales_*" patterns or "/regex/"; none means all).</summary>
    internal bool SchemaVisible(DataSource source, string schema) => SchemaScope.Matches(source.VisibleSchemas, schema);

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
        if (SelectedSource is not { } node)
        {
            return;
        }

        try
        {
            await RefreshDataSourceAsync(node).ConfigureAwait(true);
        }
        catch (ObjectDisposedException)
        {
            // The connection closed while refreshing (the window or the data source is closing): nothing to show.
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Services.Notifications.Post(Loc.Instance["Explorer.Refresh"], e.Message, Core.Notifications.NotificationSeverity.Error, "explorer");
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

    /// <summary>Raised to query a table's or view's first rows in a new console (SELECT TOP on SQL Server).</summary>
    public event EventHandler<ObjectNode>? SelectTopRequested;

    /// <summary>Raised to open a table's first rows in the data editor.</summary>
    public event EventHandler<ObjectNode>? EditTopRequested;

    [RelayCommand]
    public void SelectTopRows()
    {
        if (Selected is ObjectNode node)
        {
            SelectTopRequested?.Invoke(this, node);
        }
    }

    [RelayCommand]
    public void EditTopRows()
    {
        if (Selected is ObjectNode node)
        {
            EditTopRequested?.Invoke(this, node);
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

    /// <summary>Opens the selected object: a table's data; a virtual view runs its query in a console.</summary>
    [RelayCommand]
    public void Open()
    {
        if (Selected is ObjectNode { IsVirtual: true, Model: { Kind: ObjectKind.View, Source: { } sql } } view)
        {
            RunInConsoleRequested?.Invoke(this, (view.EffectiveSource, sql));
        }
        else if (Selected is ObjectNode node)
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
        if (AllNodes.OfType<FolderNode>().FirstOrDefault(f => f.Path == path) is { } node)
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

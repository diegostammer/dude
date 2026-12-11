using System.Text.RegularExpressions;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.Core.History;
using Dude.Core.Settings;
using Dude.Sdk.Metadata;

namespace Dude.App.ViewModels;

/// <summary>A checkable entry of a sub-menu (an object kind shown or hidden).</summary>
public sealed partial class ToggleChoice(string key, System.Windows.Input.ICommand command, string? parameter = null, bool translate = true) : CommunityToolkit.Mvvm.ComponentModel.ObservableObject
{
    public string Title => translate ? Loc.Instance[key] : key;

    public System.Windows.Input.ICommand Command => command;

    public string Parameter => parameter ?? key;

    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty]
    public partial bool IsChecked { get; set; }
}

/// <summary>Which schemas a data source shows: names, glob patterns ("sales_*", "tmp?") or regular expressions ("/^app_/").</summary>
public static class SchemaScope
{
    private static bool IsPattern(string entry) => (entry.Length > 1 && entry[0] == '/' && entry[^1] == '/') || entry.IndexOfAny(['*', '?']) >= 0;

    /// <summary>Only plain names: the server can be asked for exactly those schemas.</summary>
    public static bool IsPlain(IReadOnlyList<string> entries) => !entries.Any(IsPattern);

    /// <summary>True when <paramref name="schema"/> is one of the entries or matches one of the patterns (no entries: every schema).</summary>
    public static bool Matches(IReadOnlyList<string> entries, string schema) =>
        entries.Count == 0 || entries.Any(e => e.Length > 1 && e[0] == '/' && e[^1] == '/'
            ? SafeRegex(e[1..^1], schema)
            : Regex.IsMatch(schema, "^" + Regex.Escape(e).Replace("\\*", ".*", StringComparison.Ordinal).Replace("\\?", ".", StringComparison.Ordinal) + "$", RegexOptions.None, TimeSpan.FromSeconds(1)));

    private static bool SafeRegex(string pattern, string text)
    {
        try
        {
            return Regex.IsMatch(text, pattern, RegexOptions.None, TimeSpan.FromSeconds(1));
        }
        catch (ArgumentException)
        {
            return false; // a broken expression matches nothing
        }
    }
}

/// <summary>The explorer's view options (kept in the settings), pinned objects, hidden data sources and automatic reloads.</summary>
public sealed partial class ExplorerToolViewModel
{
    private DispatcherTimer? _refreshTimer;
    private HashSet<(Guid Source, string? Schema, string Name)> _open = [];

    /// <summary>The view options, as saved in the settings.</summary>
    internal ExplorerSettings Options => Services.Settings.Current.Explorer;

    private bool Option(Func<ExplorerSettings, bool> get) => get(Options);

    /// <summary>Changes an option, saves the settings and lays the tree out again (or reloads it).</summary>
    private void SetOption(Action<ExplorerSettings> set, bool reload = false)
    {
        set(Options);
        Services.Settings.Save();
        ApplyOptions(reload);
    }

    /// <summary>Shows the tree as the options say: rebuilds the data source list and lays out (or reloads) loaded data sources.</summary>
    internal void ApplyOptions(bool reload = false)
    {
        var selected = Selected?.PathBelow(null);
        Rebuild();
        foreach (var node in AllNodes.OfType<DataSourceNode>().Where(n => n.Model is not null).ToList())
        {
            node.Update(node.Source);
            if (reload)
            {
                _ = node.RefreshAsync();
            }
            else
            {
                node.Regroup();
            }
        }

        MarkOpenObjects();
        if (selected is not null && AllNodes.FirstOrDefault(n => n.PathBelow(null) == selected) is { } again)
        {
            Selected = again; // the same row, laid out anew
        }

        foreach (var name in OptionProperties)
        {
            OnPropertyChanged(name);
        }
    }

    private static readonly string[] OptionProperties =
    [
        nameof(ShowSystemObjects), nameof(ShowOnlyFavourites), nameof(ShowConnectedOnly), nameof(ShowHidden), nameof(HideHosts), nameof(ShowComments),
        nameof(ShowSizes), nameof(ShowRefreshTime), nameof(ShowPolicyHealth), nameof(GroupByKind), nameof(GroupByPrefix), nameof(CompactFolders), nameof(ShowTableChildren),
        nameof(ConstraintsUnderSchema), nameof(NonEmptyTablesOnly), nameof(DefaultSchemaOnly), nameof(BoldOpenObjects), nameof(LoadSources), nameof(SyncAfterDdl), nameof(FollowActiveTab),
        nameof(IsSortAlphabetical), nameof(IsSortNatural), nameof(IsModeAdvanced), nameof(IsModeSimple), nameof(IsModeCustom), nameof(IsDoubleClickOpen),
        nameof(IsDoubleClickDefinition), nameof(IsDoubleClickExpand), nameof(IsDoubleClickInsert), nameof(IsDoubleClickDesigner), nameof(IsExpandUnlimited), nameof(IsExpand15), nameof(IsExpand30), nameof(IsExpand60), nameof(IsRefreshOff), nameof(IsRefresh1), nameof(IsRefresh5), nameof(IsRefresh15), nameof(AutoLevels), nameof(ShowLevels), nameof(FullReloads), nameof(FlattenVirtualFolders), nameof(FilterSetChoices), nameof(BundledChoices), nameof(EngineChoices),
        nameof(KindChoices), nameof(HasNoDataSources),
    ];

    /// <summary>Show system schemas, system roles, template databases and other built-in objects.</summary>
    public bool ShowSystemObjects
    {
        get => Option(o => o.ShowSystemObjects);
        set => SetOption(o => o.ShowSystemObjects = value, reload: true);
    }

    /// <summary>Show only starred data sources (and only the pinned objects of data sources that have some).</summary>
    public bool ShowOnlyFavourites
    {
        get => Option(o => o.ShowOnlyFavourites);
        set => SetOption(o => o.ShowOnlyFavourites = value);
    }

    public bool ShowConnectedOnly
    {
        get => Option(o => o.ShowConnectedOnly);
        set => SetOption(o => o.ShowConnectedOnly = value);
    }

    public bool ShowHidden
    {
        get => Option(o => o.ShowHidden);
        set => SetOption(o => o.ShowHidden = value);
    }

    /// <summary>Privacy mode: no host or database names next to data sources.</summary>
    public bool HideHosts
    {
        get => Option(o => o.HideHosts);
        set => SetOption(o => o.HideHosts = value);
    }

    public bool ShowComments
    {
        get => Option(o => o.ShowComments);
        set => SetOption(o => o.ShowComments = value);
    }

    public bool ShowSizes
    {
        get => Option(o => o.ShowSizes);
        set => SetOption(o => o.ShowSizes = value);
    }

    public bool ShowRefreshTime
    {
        get => Option(o => o.ShowRefreshTime);
        set => SetOption(o => o.ShowRefreshTime = value);
    }

    /// <summary>Marks what fails an enabled SQL Server policy; the data sources load again to read the health state.</summary>
    public bool ShowPolicyHealth
    {
        get => Option(o => o.ShowPolicyHealth);
        set => SetOption(o => o.ShowPolicyHealth = value, reload: true);
    }

    public bool GroupByKind
    {
        get => Option(o => o.GroupByKind);
        set => SetOption(o => o.GroupByKind = value);
    }

    public bool GroupByPrefix
    {
        get => Option(o => o.GroupByPrefix);
        set => SetOption(o => o.GroupByPrefix = value);
    }

    public bool CompactFolders
    {
        get => Option(o => o.CompactFolders);
        set => SetOption(o => o.CompactFolders = value);
    }

    public bool ShowTableChildren
    {
        get => Option(o => o.ShowTableChildren);
        set => SetOption(o => o.ShowTableChildren = value);
    }

    public bool ConstraintsUnderSchema
    {
        get => Option(o => o.ConstraintsUnderSchema);
        set => SetOption(o => o.ConstraintsUnderSchema = value);
    }

    public bool NonEmptyTablesOnly
    {
        get => Option(o => o.NonEmptyTablesOnly);
        set => SetOption(o => o.NonEmptyTablesOnly = value);
    }

    public bool DefaultSchemaOnly
    {
        get => Option(o => o.DefaultSchemaOnly);
        set => SetOption(o => o.DefaultSchemaOnly = value);
    }

    public bool BoldOpenObjects
    {
        get => Option(o => o.BoldOpenObjects);
        set => SetOption(o => o.BoldOpenObjects = value);
    }

    /// <summary>Load view and routine sources with the tree.</summary>
    public bool LoadSources
    {
        get => Option(o => o.LoadSources);
        set => SetOption(o => o.LoadSources = value, reload: true);
    }

    /// <summary>Select the object of the active tab in the tree when switching tabs.</summary>
    public bool FollowActiveTab
    {
        get => Option(o => o.FollowActiveTab);
        set => SetOption(o => o.FollowActiveTab = value);
    }

    /// <summary>Raised to select the active tab's object in the tree ("Locate the active tab").</summary>
    public event EventHandler? LocateActiveRequested;

    [RelayCommand]
    public void LocateActive() => LocateActiveRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>Selects a table of a loaded data source in the tree (the object of a tab).</summary>
    public bool LocateTable(Guid source, string? schema, string table)
    {
        var node = AllNodes.OfType<DataSourceNode>().FirstOrDefault(n => n.Source.Id == source && n.Model is not null);
        return node is not null && Locate(node, null, schema is null ? [node.Model!.Name, table] : [node.Model!.Name, schema, table]);
    }

    public bool SyncAfterDdl
    {
        get => Option(o => o.SyncAfterDdl);
        set => SetOption(o => o.SyncAfterDdl = value);
    }

    public bool IsSortAlphabetical => Options.SortOrder == ExplorerSortOrder.Alphabetical;

    public bool IsSortNatural => Options.SortOrder == ExplorerSortOrder.Natural;

    public bool IsModeAdvanced => Options.ViewMode == ExplorerViewMode.Advanced;

    public bool IsModeSimple => Options.ViewMode == ExplorerViewMode.Simple;

    public bool IsModeCustom => Options.ViewMode == ExplorerViewMode.Custom;

    public bool IsDoubleClickOpen => Options.DoubleClick == ExplorerDoubleClick.OpenData;

    public bool IsDoubleClickDefinition => Options.DoubleClick == ExplorerDoubleClick.ShowDefinition;

    public bool IsDoubleClickExpand => Options.DoubleClick == ExplorerDoubleClick.Expand;

    public bool IsDoubleClickInsert => Options.DoubleClick == ExplorerDoubleClick.InsertName;

    public bool IsDoubleClickDesigner => Options.DoubleClick == ExplorerDoubleClick.OpenDesigner;

    /// <summary>The longest a data source or database node may take to load (null: no limit).</summary>
    internal TimeSpan? ExpandTimeout => Options.ExpandTimeoutSeconds > 0 ? TimeSpan.FromSeconds(Options.ExpandTimeoutSeconds) : null;

    public bool IsExpandUnlimited => Options.ExpandTimeoutSeconds <= 0;

    public bool IsExpand15 => Options.ExpandTimeoutSeconds == 15;

    public bool IsExpand30 => Options.ExpandTimeoutSeconds == 30;

    public bool IsExpand60 => Options.ExpandTimeoutSeconds == 60;

    /// <summary>Gives up loading a node's children after so many seconds (0: waits as long as it takes).</summary>
    [RelayCommand]
    public void SetExpandTimeout(string? value) => SetOption(o => o.ExpandTimeoutSeconds = int.Parse(value!, System.Globalization.CultureInfo.InvariantCulture));

    public bool IsRefreshOff => Options.RefreshMinutes <= 0;

    public bool IsRefresh1 => Options.RefreshMinutes == 1;

    public bool IsRefresh5 => Options.RefreshMinutes == 5;

    public bool IsRefresh15 => Options.RefreshMinutes == 15;

    [RelayCommand]
    public void SetSortOrder(string? value) => SetOption(o => o.SortOrder = Enum.Parse<ExplorerSortOrder>(value!));

    [RelayCommand]
    public void SetViewMode(string? value) => SetOption(o => o.ViewMode = Enum.Parse<ExplorerViewMode>(value!));

    [RelayCommand]
    public void SetDoubleClick(string? value) => SetOption(o => o.DoubleClick = Enum.Parse<ExplorerDoubleClick>(value!));

    /// <summary>Reloads connected data sources every so many minutes (0: never).</summary>
    [RelayCommand]
    public void SetRefreshMinutes(string? value)
    {
        SetOption(o => o.RefreshMinutes = int.Parse(value!, System.Globalization.CultureInfo.InvariantCulture));
        StartRefreshTimer();
    }

    private IReadOnlyList<ToggleChoice>? _kindChoices;

    /// <summary>The kinds of the custom view, each checked when shown.</summary>
    public IReadOnlyList<ToggleChoice> KindChoices
    {
        get
        {
            _kindChoices ??= [.. ObjectNode.GroupOrder.Select(g => g.Key).Distinct().Select(key => new ToggleChoice(key, ToggleKindCommand))];
            foreach (var choice in _kindChoices)
            {
                choice.IsChecked = !ObjectNode.GroupOrder.Where(g => g.Key == choice.Parameter).All(g => Options.HiddenKinds.Contains(g.Kind.ToString()));
            }

            return _kindChoices;
        }
    }

    /// <summary>Shows or hides a kind (and those sharing its folder); the view switches to the custom mode.</summary>
    [RelayCommand]
    public void ToggleKind(string? key)
    {
        var kinds = ObjectNode.GroupOrder.Where(g => g.Key == key).Select(g => g.Kind.ToString()).ToList();
        SetOption(o =>
        {
            o.ViewMode = ExplorerViewMode.Custom;
            if (kinds.All(o.HiddenKinds.Contains))
            {
                o.HiddenKinds.RemoveAll(kinds.Contains);
            }
            else
            {
                o.HiddenKinds.AddRange(kinds.Except(o.HiddenKinds));
            }
        });
    }

    /// <summary>Closes every node of the tree.</summary>
    [RelayCommand]
    public void CollapseAll()
    {
        foreach (var node in AllNodes)
        {
            node.IsExpanded = false;
        }
    }

    // ---- Hidden data sources -------------------------------------------------------------------

    /// <summary>Hides the selected data sources from the tree, or shows them again when all are hidden.</summary>
    [RelayCommand]
    public void ToggleHidden()
    {
        var ids = SelectedSourceNodes.Select(n => n.Source.Id).ToList();
        if (ids.Count == 0)
        {
            return;
        }

        var hide = !ids.All(Options.HiddenDataSources.Contains);
        SetOption(o =>
        {
            o.HiddenDataSources.RemoveAll(ids.Contains);
            if (hide)
            {
                o.HiddenDataSources.AddRange(ids);
            }
        });
    }

    /// <summary>Every selected data source is hidden (the menu offers to show them again).</summary>
    public bool IsHiddenSelected => SelectedSourceNodes is { Count: > 0 } nodes && nodes.All(n => n.IsHidden);

    public bool CanHide => SelectedSourceNodes.Count > 0 && !IsHiddenSelected;

    // ---- Pinned objects --------------------------------------------------------------------------

    /// <summary>The selected object or database is pinned.</summary>
    public bool IsPinnedSelected => SelectedBookmark is { } b && Options.Bookmarks.Any(x => Same(x, b));

    /// <summary>The selected row can be pinned (an object or database not pinned yet).</summary>
    public bool CanPinObject => SelectedBookmark is not null && !IsPinnedSelected;

    /// <summary>The selected row is a pinned copy: it can be found in the tree.</summary>
    public bool CanLocate => Selected is ObjectNode && Selected.Parent is GroupNode { Label: var label } && label == Loc.Instance["Explorer.Pinned"];

    private ObjectBookmark? SelectedBookmark => Selected switch
    {
        ObjectNode o => new ObjectBookmark(o.Source.Source.Id, o.Database, [.. o.Model.Path], o.Model.Kind.ToString()),
        _ => null,
    };

    [RelayCommand]
    public void Pin()
    {
        if (Selected is ObjectNode node && !IsPinnedSelected)
        {
            Options.Bookmarks.Add(SelectedBookmark!);
            Services.Settings.Save();
            node.Source.Regroup();
            MarkOpenObjects();
        }
    }

    [RelayCommand]
    public void Unpin()
    {
        if (Selected is ObjectNode node)
        {
            var bookmark = SelectedBookmark!;
            Options.Bookmarks.RemoveAll(b => Same(b, bookmark));
            Services.Settings.Save();
            Selected = null;
            node.Source.Regroup();
            Rebuild();
        }
    }

    /// <summary>Pinned objects of a data source that are loaded, as tree nodes.</summary>
    internal List<ExplorerNode> PinnedNodes(DataSourceNode source)
    {
        var result = new List<ExplorerNode>();
        foreach (var bookmark in Options.Bookmarks.Where(b => b.DataSourceId == source.Source.Id))
        {
            var database = bookmark.Database is null ? source.Model : source.LoadedDatabases.GetValueOrDefault(bookmark.Database);
            if (database is not null && Resolve(database, bookmark) is { } model)
            {
                result.Add(new ObjectNode(source, bookmark.Database, model));
            }
        }

        return result;
    }

    private static DbObject? Resolve(DbObject database, ObjectBookmark bookmark)
    {
        var node = database;
        for (var i = 1; i < bookmark.Path.Count && node is not null; i++)
        {
            var last = i == bookmark.Path.Count - 1;
            node = node.Children.FirstOrDefault(c => c.Name == bookmark.Path[i] && (!last || c.Kind.ToString() == bookmark.Kind));
        }

        return node;
    }

    /// <summary>Selects the object a pinned row stands for in its place in the tree, opening the nodes above it.</summary>
    [RelayCommand]
    public void Locate()
    {
        if (Selected is ObjectNode pinned)
        {
            Locate(pinned.Source, pinned.Database, pinned.Model.Path);
        }
    }

    /// <summary>Selects the object at <paramref name="path"/> of a data source's tree, opening its parents.</summary>
    public bool Locate(DataSourceNode source, string? database, IReadOnlyList<string> path)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(path);
        var target = source.SelfAndDescendants().OfType<ObjectNode>()
            .FirstOrDefault(n => n.Database == database && n.Model.Path.SequenceEqual(path) && !(n.Parent is GroupNode { Label: var label } && label == Loc.Instance["Explorer.Pinned"]));
        if (target is null)
        {
            return false;
        }

        for (var parent = target.Parent; parent is not null; parent = parent.Parent)
        {
            parent.IsExpanded = true;
        }

        Selected = target;
        return true;
    }

    /// <summary>Bookmarks are the same object when they point at the same place.</summary>
    private static bool Same(ObjectBookmark x, ObjectBookmark y) =>
        x.DataSourceId == y.DataSourceId && x.Database == y.Database && x.Kind == y.Kind && x.Path.SequenceEqual(y.Path);

    /// <summary>
    /// Selects the next row shown in the tree (after the selected one, wrapping around) whose name starts with
    /// <paramref name="typed"/>, ignoring case; the selected row stays when it matches.
    /// </summary>
    public bool JumpTo(string typed)
    {
        static IEnumerable<ExplorerNode> Shown(IEnumerable<ExplorerNode> nodes) =>
            nodes.SelectMany(n => n.IsExpanded ? Shown(n.Children).Prepend(n) : [n]);
        var rows = Shown(Roots).ToList();
        var start = Selected is null ? 0 : Math.Max(0, rows.IndexOf(Selected));
        var match = rows.Skip(start).Concat(rows.Take(start)).FirstOrDefault(n => n.Label.StartsWith(typed, StringComparison.CurrentCultureIgnoreCase));
        if (match is null)
        {
            return false;
        }

        Selected = match;
        return true;
    }

    // ---- Hiding objects and narrowing to one ----------------------------------------------------

    /// <summary>Hides the selected object from the tree.</summary>
    [RelayCommand]
    public void HideObject()
    {
        if (SelectedBookmark is { } bookmark)
        {
            SetOption(o => o.HiddenObjects.Add(bookmark));
        }
    }

    /// <summary>Narrows the data source's tree to the selected object (and what is above and below it).</summary>
    [RelayCommand]
    public void ShowOnlyObject()
    {
        if (SelectedBookmark is { } bookmark)
        {
            SetOption(o =>
            {
                o.OnlyObjects.RemoveAll(b => b.DataSourceId == bookmark.DataSourceId);
                o.OnlyObjects.Add(bookmark);
            });
        }
    }

    /// <summary>Shows every object of the selected data source again (hidden ones and those outside "show only").</summary>
    [RelayCommand]
    public void ShowAllObjects()
    {
        if (SelectedSource is { } node)
        {
            var id = node.Source.Id;
            SetOption(o =>
            {
                o.HiddenObjects.RemoveAll(b => b.DataSourceId == id);
                o.OnlyObjects.RemoveAll(b => b.DataSourceId == id);
            });
        }
    }

    /// <summary>The data source has hidden objects or is narrowed to one.</summary>
    public bool HasObjectFilters => SelectedSource is { } node && Options.HiddenObjects.Concat(Options.OnlyObjects).Any(b => b.DataSourceId == node.Source.Id);

    /// <summary>Whether an object stays in the tree: not hidden, and on the way to (or under) the object the tree is narrowed to.</summary>
    internal bool ObjectShown(DataSourceNode source, string? database, DbObject model)
    {
        var id = source.Source.Id;
        var path = model.Path;
        if (Options.HiddenObjects.Any(b => b.DataSourceId == id && b.Database == database && b.Kind == model.Kind.ToString() && b.Path.SequenceEqual(path)))
        {
            return false;
        }

        var only = Options.OnlyObjects.FirstOrDefault(b => b.DataSourceId == id);
        return only is null || only.Database != database
            || path.Take(only.Path.Count).SequenceEqual(only.Path.Take(path.Count));
    }

    // ---- Open objects in bold --------------------------------------------------------------------

    /// <summary>Takes the tables open in tabs (data source, schema, table); their rows are shown in bold.</summary>
    public void SetOpenObjects(IEnumerable<(Guid Source, string? Schema, string Name)> open)
    {
        _open = [.. open];
        MarkOpenObjects();
    }

    private void MarkOpenObjects()
    {
        foreach (var node in AllNodes.OfType<ObjectNode>())
        {
            node.IsOpen = Options.BoldOpenObjects && _open.Contains((node.Source.Source.Id, node.Model.Ancestor(ObjectKind.Schema)?.Name, node.Model.Name));
        }
    }

    // ---- Automatic reloads -----------------------------------------------------------------------

    private void StartRefreshTimer()
    {
        _refreshTimer?.Stop();
        _refreshTimer = null;
        if (Options.RefreshMinutes > 0)
        {
            _refreshTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(Options.RefreshMinutes) };
            _refreshTimer.Tick += (_, _) => RefreshTick();
            _refreshTimer.Start();
        }
    }

    /// <summary>The periodic reload: every connected data source loads its metadata again.</summary>
    internal void RefreshTick()
    {
        foreach (var node in AllNodes.OfType<DataSourceNode>().Where(n => n.IsConnected && !n.IsLoading).ToList())
        {
            _ = RefreshDataSourceAsync(node);
        }
    }

    /// <summary>Is the periodic reload running (for the view options and tests)?</summary>
    internal bool IsRefreshTimerRunning => _refreshTimer is { IsEnabled: true };

    private void ConnectionsChanged()
    {
        if (Options.ShowConnectedOnly)
        {
            Rebuild();
        }
    }

    [GeneratedRegex(@"^\s*(?:--[^\n]*\n\s*|/\*.*?\*/\s*)*(?:CREATE|ALTER|DROP|COMMENT|RENAME|TRUNCATE\s+TABLE\s+\S+\s+CASCADE)\b", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex Ddl();

    /// <summary>A console ran a statement: after a successful structure change, its data source's tree loads again.</summary>
    internal void StatementRan(HistoryEntry entry)
    {
        if (Options.SyncAfterDdl && entry.Status == RunStatus.Succeeded && entry.DataSourceId is { } id && Ddl().IsMatch(entry.Sql)
            && AllNodes.OfType<DataSourceNode>().FirstOrDefault(n => n.Source.Id == id && n.IsConnected && !n.IsLoading) is { } node)
        {
            _ = node.RefreshAsync();
        }
    }
}

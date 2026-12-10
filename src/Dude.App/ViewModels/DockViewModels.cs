using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dock.Model.Controls;
using Dock.Model.Core;
using Dock.Model.Mvvm.Controls;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.Core.Commands;
using Dude.Core.Logging;
using Dude.Core.Notifications;
using Dude.Core.Settings;
using Dude.Core.Tasks;

namespace Dude.App.ViewModels;

/// <summary>Start page: mascot, quick actions, recent workspaces and the data sources as tiles.</summary>
public sealed partial class WelcomeDocumentViewModel : DudeDocument
{
    public const string KindName = "welcome";

    private readonly AppServices _services;

    public WelcomeDocumentViewModel(AppServices services, string id = KindName)
        : base(KindName, id, Loc.Instance["Welcome.Tab"], "Welcome.Tab")
    {
        _services = services;
        ShowOnStartup = services.Settings.Current.Startup.ShowWelcomeOnStartup;
        services.DataSources.Changed += (_, _) => ConnectionsChanged();
        services.RecentConnectionsChanged += (_, _) =>
        {
            SelectedRecent = null; // the connection used last is selected again
            RefreshConnections();
        };
        services.Settings.Changed += (_, _) => RefreshConnections();
        services.RecentModelsChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(RecentModels));
            OnPropertyChanged(nameof(HasRecentModels));
        };
        Loc.Instance.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(Loc.Language))
            {
                OnPropertyChanged(nameof(Actions));
            }
        };
        RefreshConnections();
    }

    public string Version => _services.Version;

    public IReadOnlyList<string> RecentWorkspaces => _services.Settings.Current.RecentWorkspaces;

    public bool HasRecentWorkspaces => RecentWorkspaces.Count > 0;

    /// <summary>The start actions: icon, title, shortcut and the command they run.</summary>
    public IReadOnlyList<WelcomeAction> Actions =>
    [
        Action("FolderOpen", "Cmd.OpenWorkspace", CommandIds.OpenWorkspace),
        Action("FileCode", "Cmd.OpenFile", CommandIds.OpenFile),
        Action("Search", "Cmd.CommandPalette", CommandIds.CommandPalette),
        Action("AppWindow", "Cmd.NewWindow", CommandIds.NewWindow),
        Action("Palette", "Welcome.Personalize", "app.settings.appearance"),
        Action("Keyboard", "Cmd.Keymap", "app.settings.keymap"),
    ];

    private WelcomeAction Action(string icon, string titleKey, string commandId) =>
        new(icon, Loc.Instance[titleKey], commandId, _services.Keymap.GesturesFor(commandId).FirstOrDefault() ?? string.Empty,
            new RelayCommand(() => _services.Commands.TryExecute(commandId)));

    /// <summary>The models opened lately, newest first, with when and their database.</summary>
    public IReadOnlyList<RecentModelItem> RecentModels => [.. _services.Settings.Current.RecentModels.Select(m => new RecentModelItem(m, path => OpenModel?.Invoke(path)))];

    public bool HasRecentModels => _services.Settings.Current.RecentModels.Count > 0;

    /// <summary>Opens a model file (set by the main window).</summary>
    public Action<string>? OpenModel { get; set; }

    [RelayCommand]
    private void RemoveRecentModel(string path) => _services.ForgetModel(path);

    [RelayCommand]
    private void NewModel() => _services.Commands.TryExecute(CommandIds.NewModel);

    [RelayCommand]
    private void OpenModelFile() => _services.Commands.TryExecute(CommandIds.OpenModel);

    [RelayCommand]
    private void ModelFromDatabase() => _services.Commands.TryExecute(CommandIds.ModelFromDatabase);

    /// <summary>Opens a recent workspace (set by the main window).</summary>
    public Action<string>? OpenRecent { get; set; }

    [ObservableProperty]
    public partial bool ShowOnStartup { get; set; }

    partial void OnShowOnStartupChanged(bool value)
    {
        _services.Settings.Current.Startup.ShowWelcomeOnStartup = value;
        _services.Settings.Save();
    }

    [RelayCommand]
    private void OpenRecentWorkspace(string path) => OpenRecent?.Invoke(path);

    /// <summary>Opens a query console on a data source (set by the main window).</summary>
    public Action<Core.Connections.DataSource>? OpenConnection { get; set; }

    /// <summary>Shows only the tiles whose name, group, address or driver contains this text.</summary>
    [ObservableProperty]
    public partial string ConnectionFilter { get; set; } = string.Empty;

    partial void OnConnectionFilterChanged(string value) => ConnectionsChanged();

    /// <summary>The data sources as tiles, by folder or by the "Group/" prefix of their names.</summary>
    public IReadOnlyList<ConnectionTileGroup> ConnectionGroups => ConnectionTiles.Groups(_services.DataSources.All, ConnectionFilter, _services.Drivers);

    public bool HasConnections => _services.DataSources.All.Count > 0;

    [RelayCommand]
    private void OpenTile(ConnectionTile tile) => OpenConnection?.Invoke(tile.Source);

    private void ConnectionsChanged()
    {
        OnPropertyChanged(nameof(ConnectionGroups));
        OnPropertyChanged(nameof(HasConnections));
        RefreshConnections();
    }

    [RelayCommand]
    private void RemoveRecentWorkspace(string path)
    {
        _services.Settings.Current.RecentWorkspaces.Remove(path);
        _services.Settings.Save();
        OnPropertyChanged(nameof(RecentWorkspaces));
        OnPropertyChanged(nameof(HasRecentWorkspaces));
    }
}

/// <summary>A row of the welcome page's start list.</summary>
public sealed record WelcomeAction(string Icon, string Title, string CommandId, string Shortcut, System.Windows.Input.ICommand Run);

/// <summary>Left tool window. Lists connections from milestone M2 on.</summary>

/// <summary>Notification history (bottom tool window).</summary>
public sealed partial class NotificationsToolViewModel : Tool
{
    private readonly NotificationCenter _center;

    public NotificationsToolViewModel(NotificationCenter center)
    {
        _center = center;
        Id = "notifications";
        Title = Loc.Instance["Notifications.Title"];
        CanClose = false;
        center.Posted += (_, p) => Items.Insert(0, new NotificationRowViewModel(p.Notification));
        foreach (var n in center.History)
        {
            Items.Add(new NotificationRowViewModel(n));
        }
    }

    public ObservableCollection<NotificationRowViewModel> Items { get; } = [];

    [RelayCommand]
    private void ClearAll()
    {
        _center.Clear();
        Items.Clear();
    }
}

/// <summary>A row of the notifications window: the notification and its buttons.</summary>
public sealed class NotificationRowViewModel(Notification notification)
{
    public string Title => notification.Title;

    public string Message => notification.Message;

    public NotificationSeverity Severity => notification.Severity;

    public DateTimeOffset Timestamp => notification.Timestamp;

    /// <summary>The notification's actions; their accessible names carry the title, so they differ from the toast's.</summary>
    public IReadOnlyList<NotificationActionViewModel> Actions { get; } =
        [.. notification.Actions.Select(a => new NotificationActionViewModel(a.Key, $"{a.Key} · {notification.Title}", a.Value))];
}

/// <summary>The channels of the log window.</summary>
public enum LogChannel
{
    /// <summary>Every entry.</summary>
    All,

    /// <summary>DUDE's own entries.</summary>
    Application,

    /// <summary>The database client libraries' events: the commands the drivers ran.</summary>
    DatabaseClient,
}

/// <summary>Live application log, by channel; the database client libraries' events are recorded on demand.</summary>
public sealed partial class LogToolViewModel : Tool
{
    private readonly ClientEventChannel _clientEvents;

    public LogToolViewModel(DudeLoggerProvider logs, ClientEventChannel clientEvents)
    {
        _clientEvents = clientEvents;
        Id = "log";
        Title = Loc.Instance["Log.Title"];
        CanClose = false;
        foreach (var entry in logs.Recent)
        {
            Add(entry);
        }

        logs.EntryWritten += (_, e) => Avalonia.Threading.Dispatcher.UIThread.Post(() => Add(e));
    }

    public static IReadOnlyList<LogChannel> Channels { get; } = Enum.GetValues<LogChannel>();

    public ObservableCollection<LogEntry> Entries { get; } = [];

    /// <summary>The entries of the channel chosen.</summary>
    public ObservableCollection<LogEntry> Shown { get; } = [];

    [ObservableProperty]
    public partial LogChannel Channel { get; set; }

    /// <summary>Whether the database client libraries' events are recorded (they are many: off until asked for).</summary>
    [ObservableProperty]
    public partial bool RecordClientEvents { get; set; }

    partial void OnRecordClientEventsChanged(bool value) => _clientEvents.Enabled = value;

    partial void OnChannelChanged(LogChannel value)
    {
        Shown.Clear();
        foreach (var entry in Entries.Where(InChannel))
        {
            Shown.Add(entry);
        }
    }

    private bool InChannel(LogEntry entry) => Channel switch
    {
        LogChannel.Application => entry.Category != ClientEventChannel.Category,
        LogChannel.DatabaseClient => entry.Category == ClientEventChannel.Category,
        _ => true,
    };

    private void Add(LogEntry entry)
    {
        Entries.Add(entry);
        if (InChannel(entry))
        {
            Shown.Add(entry);
        }

        if (Entries.Count > 2000)
        {
            Shown.Remove(Entries[0]);
            Entries.RemoveAt(0);
        }
    }
}

/// <summary>Running and finished background tasks with cancel buttons.</summary>
public sealed partial class TasksToolViewModel : Tool
{
    private readonly BackgroundTaskManager _manager;

    public TasksToolViewModel(BackgroundTaskManager manager)
    {
        _manager = manager;
        Id = "tasks";
        Title = Loc.Instance["Tasks.Title"];
        CanClose = false;
        manager.Changed += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(Refresh);
    }

    public ObservableCollection<TaskRowViewModel> Items { get; } = [];

    [RelayCommand]
    private void ClearFinished()
    {
        _manager.ClearFinished();
        Refresh();
    }

    private void Refresh()
    {
        Items.Clear();
        foreach (var task in _manager.Tasks)
        {
            Items.Add(new TaskRowViewModel(task));
        }
    }
}

public sealed partial class TaskRowViewModel(BackgroundTask task) : ObservableObject
{
    public string Title => task.Title;

    public string State => Loc.Instance[$"Tasks.State.{task.State}"];

    public double Percent => (task.Progress ?? 0) * 100;

    public bool IsIndeterminate => task.Progress is null && task.State == BackgroundTaskState.Running;

    public bool CanCancel => task.State == BackgroundTaskState.Running;

    /// <summary>The cancel button's accessible name, unique per task ("Cancel Export orders").</summary>
    public string CancelName => Loc.Instance.Format("Tasks.CancelTask", task.Title);


    [RelayCommand]
    private void Cancel() => task.Cancel();
}

/// <summary>Builds the window layout and implements tab, split, float and sidebar operations on it.</summary>
public sealed class DockFactory(AppServices services) : Dock.Model.Mvvm.Factory
{
    private readonly List<IDockable> _recent = [];
    private readonly LinkedList<DudeDocument> _closed = new();

    public WelcomeDocumentViewModel Welcome { get; } = new(services);

    public ExplorerToolViewModel Explorer { get; } = new(services);

    public PropertiesToolViewModel Properties { get; } = new();

    public FilesToolViewModel Files { get; } = new(services);

    public SqlProjectsToolViewModel SqlProjects { get; } = new(services);

    public NotificationsToolViewModel NotificationsTool { get; } = new(services.Notifications);

    public TemplateExplorerToolViewModel TemplateExplorer { get; } = new(services);

    public BookmarksToolViewModel Bookmarks { get; } = new();

    public LogToolViewModel LogTool { get; } = new(services.Logs, services.ClientEvents);

    public TasksToolViewModel TasksTool { get; } = new(services.Tasks);

    public HistoryToolViewModel HistoryTool { get; } = new(services);

    public ServicesToolViewModel ServicesTool { get; } = new(services);

    public TodoToolViewModel TodoTool { get; } = new(services);

    public TerminalToolViewModel Terminal { get; } = new(services);
    public DatabaseOutputToolViewModel DatabaseOutputTool { get; } = new();

    public DocumentDock Documents { get; private set; } = null!;

    public ToolDock LeftDock { get; private set; } = null!;

    public ToolDock RightDock { get; private set; } = null!;

    public ToolDock BottomDock { get; private set; } = null!;

    public IRootDock Root { get; private set; } = null!;

    /// <summary>Creates a document of a kind for session restore, reopen and duplicate (set by the window).</summary>
    public Func<string, string, DudeDocument?>? DocumentCreator { get; set; }

    /// <summary>Raised when a tab closes.</summary>
    public event EventHandler<DudeDocument>? DocumentClosed;

    /// <summary>Raised when the active tab or tool window changes.</summary>
    public event EventHandler<IDockable?>? ActiveChanged;

    /// <summary>Open tabs and tool windows, most recently used first (the switcher's order).</summary>
    public IReadOnlyList<IDockable> RecentlyUsed =>
        [.. _recent.Where(IsOpen).Concat(AllDockables().Where(d => !_recent.Contains(d))).Concat(AllToolWindows.Where(t => !IsOpen(t)))];

    /// <summary>Closed tabs that can be reopened, most recent first.</summary>
    public IReadOnlyCollection<DudeDocument> ClosedTabs => _closed;

    /// <summary>Re-reads the tool window titles after a language change.</summary>
    public void RelocalizeTools()
    {
        Explorer.Title = Loc.Instance["Explorer.Title"];
        Files.Title = Loc.Instance["Files.Title"];
        SqlProjects.Title = Loc.Instance["SqlProj.Title"];
        Properties.Title = Loc.Instance["Properties.Title"];
        NotificationsTool.Title = Loc.Instance["Notifications.Title"];
        TemplateExplorer.Title = Loc.Instance["Templates.Title"];
        Bookmarks.Title = Loc.Instance["Bookmarks.Title"];
        LogTool.Title = Loc.Instance["Log.Title"];
        TasksTool.Title = Loc.Instance["Tasks.Title"];
        HistoryTool.Title = Loc.Instance["History.Title"];
        ServicesTool.Title = Loc.Instance["Services.Title"];
        TodoTool.Title = Loc.Instance["Todo.Title"];
        Terminal.Title = Loc.Instance["Terminal.Title"];
        DatabaseOutputTool.Title = Loc.Instance["DbOutput.Title"];
    }

    public override IRootDock CreateLayout()
    {
        Documents = NewDocumentDock("documents", Welcome);
        LeftDock = NewToolDock("left", Alignment.Left, 0.22, Explorer, Files, SqlProjects);
        RightDock = NewToolDock("right", Alignment.Right, 0.24, Properties, NotificationsTool, TemplateExplorer, Bookmarks);
        BottomDock = NewToolDock("bottom", Alignment.Bottom, 0.28, LogTool, TasksTool, HistoryTool, ServicesTool, TodoTool, Terminal, DatabaseOutputTool);
        var center = new ProportionalDock
        {
            Id = "center",
            Orientation = Orientation.Vertical,
            VisibleDockables = CreateList<IDockable>(Documents, new ProportionalDockSplitter(), BottomDock),
        };
        var main = new ProportionalDock
        {
            Id = "main",
            Orientation = Orientation.Horizontal,
            VisibleDockables = CreateList<IDockable>(LeftDock, new ProportionalDockSplitter(), center, new ProportionalDockSplitter(), RightDock),
        };
        Root = CreateRootDock();
        Root.Id = "root";
        Root.VisibleDockables = CreateList<IDockable>(main);
        Root.DefaultDockable = main;
        Root.ActiveDockable = main;
        return Root;
    }

    private DocumentDock NewDocumentDock(string id, params IDockable[] documents) => new()
    {
        Id = id,
        Title = "Documents",
        IsCollapsable = false,
        CanCreateDocument = false,
        TabsLayout = TabLayoutFor(services.Settings.Current.Tabs.Placement),
        VisibleDockables = CreateList(documents),
        ActiveDockable = documents.FirstOrDefault(),
    };

    private ToolDock NewToolDock(string id, Alignment alignment, double proportion, params IDockable[] tools) => new()
    {
        Id = id,
        Title = id,
        Alignment = alignment,
        Proportion = proportion,
        VisibleDockables = CreateList(tools),
        ActiveDockable = tools[0],
    };

    internal static DocumentTabLayout TabLayoutFor(TabPlacement placement) => placement switch
    {
        TabPlacement.Left => DocumentTabLayout.Left,
        TabPlacement.Right => DocumentTabLayout.Right,
        _ => DocumentTabLayout.Top,
    };

    // ---- Lookup -----------------------------------------------------------------------------

    /// <summary>Every dockable reachable from the layout, floating windows included.</summary>
    public IEnumerable<IDockable> Walk() => Walk(Root);

    private static IEnumerable<IDockable> Walk(IDockable dockable)
    {
        yield return dockable;
        if (dockable is IDock { VisibleDockables: { } children })
        {
            foreach (var child in children.ToList())
            {
                foreach (var nested in Walk(child))
                {
                    yield return nested;
                }
            }
        }

        if (dockable is IRootDock { Windows: { } windows })
        {
            foreach (var window in windows.ToList())
            {
                if (window.Layout is { } layout)
                {
                    foreach (var nested in Walk(layout))
                    {
                        yield return nested;
                    }
                }
            }
        }
    }

    /// <summary>Document groups (tab strips) in layout order; the first is the main group.</summary>
    public IReadOnlyList<IDocumentDock> DocumentGroups => [.. Walk().OfType<IDocumentDock>()];

    public IReadOnlyList<DudeDocument> OpenDocuments => [.. Walk().OfType<DudeDocument>()];

    /// <summary>Turns off every automatic refresh of the open tabs (the window is closing).</summary>
    public void EndAutoRefresh()
    {
        foreach (var document in OpenDocuments.OfType<IAutoRefreshing>())
        {
            document.EndAutoRefresh();
        }
    }

    internal IEnumerable<IDockable> AllDockables() =>
        Walk().Where(d => d is not IDock && d is not IProportionalDockSplitter);

    private bool IsOpen(IDockable dockable) => AllDockables().Contains(dockable);

    /// <summary>The tab the user worked in last.</summary>
    public DudeDocument? ActiveDocument =>
        _recent.OfType<DudeDocument>().FirstOrDefault(IsOpen) ?? Documents.ActiveDockable as DudeDocument ?? OpenDocuments.FirstOrDefault();

    // ---- Activation and history --------------------------------------------------------------

    /// <summary>The Bookmarks window follows the bookmarks of every console added (once per console, wherever it moves).</summary>
    public override void OnDockableAdded(IDockable? dockable)
    {
        base.OnDockableAdded(dockable);
        if (dockable is QueryConsoleViewModel console)
        {
            console.BookmarksChanged -= RefreshBookmarks;
            console.BookmarksChanged += RefreshBookmarks;
        }
    }

    private void RefreshBookmarks(object? sender, EventArgs e) => Bookmarks.Refresh();

    public override void OnActiveDockableChanged(IDockable? dockable)
    {
        base.OnActiveDockableChanged(dockable);
        Touch(dockable);
    }

    public override void OnFocusedDockableChanged(IDockable? dockable)
    {
        base.OnFocusedDockableChanged(dockable);
        Touch(dockable);
    }

    private void Touch(IDockable? dockable)
    {
        if (dockable is null or IDock)
        {
            return;
        }

        _recent.Remove(dockable);
        _recent.Insert(0, dockable);
        DatabaseOutputTool.Follow(dockable);
        if (dockable is DudeDocument)
        {
            Properties.Show(dockable);
        }

        ActiveChanged?.Invoke(this, dockable);
    }

    /// <summary>Whether a tab must ask before it closes (an open transaction, unsaved changes); set by the window.</summary>
    public Func<DudeDocument, bool> NeedsConfirmClose { get; set; } = _ => false;

    /// <summary>Asks before a tab closes and settles what it holds; true lets it close. Set by the window.</summary>
    public Func<DudeDocument, Task<bool>> ConfirmClose { get; set; } = _ => Task.FromResult(true);

    private readonly HashSet<IDockable> _confirmedClose = [];

    public override bool OnDockableClosing(IDockable? dockable)
    {
        if (dockable is DudeDocument document && !_confirmedClose.Remove(document) && NeedsConfirmClose(document))
        {
            _ = ConfirmThenCloseAsync(document);
            return false;
        }

        return base.OnDockableClosing(dockable);
    }

    private async Task ConfirmThenCloseAsync(DudeDocument document)
    {
        if (await ConfirmClose(document).ConfigureAwait(true))
        {
            _confirmedClose.Add(document);
            CloseDockable(document);
        }
    }

    public override void OnDockableClosed(IDockable? dockable)
    {
        base.OnDockableClosed(dockable);
        if (dockable is QueryConsoleViewModel console)
        {
            // A closed console gives its server connection back; reopening it connects again on the next run.
            _ = console.CloseConnectionAsync().AsTask();
        }

        if (dockable is TableEditorViewModel table)
        {
            _ = table.CloseConnectionAsync().AsTask();
        }

        if (dockable is MonitorDocument monitor)
        {
            _ = monitor.CloseConnectionAsync().AsTask();
        }

        if (dockable is AdminDocument admin)
        {
            _ = admin.CloseConnectionAsync().AsTask();
        }

        if (dockable is FileDocumentViewModel { PowerShell: { } script })
        {
            script.Close(); // it opens again when the tab comes back
        }

        if (dockable is DudeDocument document)
        {
            DocumentClosed?.Invoke(this, document);
            _closed.Remove(document);
            _closed.AddFirst(document);
            while (_closed.Count > Math.Max(0, services.Settings.Current.Tabs.ClosedTabHistory))
            {
                _closed.RemoveLast();
            }
        }
    }

    /// <summary>Brings a document or tool to the front, re-adding a closed document if needed.</summary>
    public void Show(IDockable dockable)
    {
        ArgumentNullException.ThrowIfNull(dockable);
        if (dockable is Document && !IsOpen(dockable))
        {
            AddDockable(Documents, dockable);
            if (dockable is DudeDocument doc)
            {
                _closed.Remove(doc);
            }
        }

        if (Root.HiddenDockables?.Contains(dockable) == true)
        {
            RestoreDockable(dockable);
            ToolsChanged?.Invoke(this, EventArgs.Empty);
        }

        SetActiveDockable(dockable);
        if (dockable.Owner is IDock owner)
        {
            SetFocusedDockable(owner, dockable);
        }

        Touch(dockable);
    }

    /// <summary>
    /// Opens a document. When a tab already shows the same object it is activated instead, unless the
    /// user allows several tabs per object.
    /// </summary>
    public DudeDocument OpenDocument(DudeDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (OpenDocuments.FirstOrDefault(d => d.IsPreview && d.ObjectKey == document.ObjectKey && d != document) is { } previewed)
        {
            // Opened for good: the preview tab stays.
            previewed.IsPreview = false;
            Show(previewed);
            return previewed;
        }

        if (!services.Settings.Current.Tabs.AllowMultipleTabsPerObject
            && OpenDocuments.FirstOrDefault(d => d.ObjectKey == document.ObjectKey && d != document) is { } existing)
        {
            Show(existing);
            return existing;
        }

        if (document is IDataSourceDocument tab && services.DataSources.Find(tab.Source.Id) is { } source)
        {
            tab.SourceChanged(source); // a reopened tab follows edits made while it was closed
        }

        Show(document);
        LimitTabs(document);
        return document;
    }

    /// <summary>
    /// Opens a document in the preview tab: a tab already showing the object comes forward; otherwise the previous
    /// preview tab closes and this one takes its place.
    /// </summary>
    public DudeDocument OpenPreview(DudeDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (OpenDocuments.FirstOrDefault(d => d.ObjectKey == document.ObjectKey && d != document) is { } existing)
        {
            Show(existing);
            return existing;
        }

        foreach (var old in OpenDocuments.Where(d => d.IsPreview).ToList())
        {
            CloseDockable(old);
        }

        document.IsPreview = true;
        return OpenDocument(document);
    }

    /// <summary>With a tab limit set, closes the least recently used tabs beyond it that are neither pinned nor hold unsaved work (never the one just opened).</summary>
    private void LimitTabs(DudeDocument opened)
    {
        var open = OpenDocuments;
        var limit = services.Settings.Current.Tabs.MaxOpenTabs;
        if (limit <= 0 || open.Count <= limit)
        {
            return;
        }

        // Pinned tabs cannot close; a tab never activated counts as the oldest ((uint)-1 is the largest index).
        var spare = open.Where(d => d != opened && d.CanClose && !NeedsConfirmClose(d)).OrderByDescending(d => (uint)_recent.IndexOf(d));
        foreach (var old in spare.Take(open.Count - limit).ToList())
        {
            CloseDockable(old);
        }
    }

    // ---- Tab operations ----------------------------------------------------------------------

    public void CloseTab(DudeDocument? document = null)
    {
        if ((document ?? ActiveDocument) is { CanClose: true } target)
        {
            CloseDockable(target);
        }
    }

    public void CloseOtherTabs(DudeDocument? document = null) => ForTabsOf(document, (doc, all) => all.Where(d => d != doc));

    public void CloseAllTabs(DudeDocument? document = null) => ForTabsOf(document, (_, all) => all);

    public void CloseTabsToRight(DudeDocument? document = null) => ForTabsOf(document, (doc, all) => all.SkipWhile(d => d != doc).Skip(1));

    /// <summary>Closes the chosen tabs of the active tab's group; pinned tabs stay.</summary>
    private void ForTabsOf(DudeDocument? document, Func<DudeDocument, IList<DudeDocument>, IEnumerable<DudeDocument>> choose)
    {
        if ((document ?? ActiveDocument) is not { Owner: IDock owner } target)
        {
            return;
        }

        var tabs = owner.VisibleDockables!.OfType<DudeDocument>().ToList();
        foreach (var doc in choose(target, tabs).Where(d => d.CanClose).ToList())
        {
            CloseDockable(doc);
        }
    }

    /// <summary>Reopens the most recently closed tab.</summary>
    public DudeDocument? ReopenClosedTab()
    {
        if (_closed.First is not { } node)
        {
            return null;
        }

        _closed.RemoveFirst();
        Show(node.Value);
        return node.Value;
    }

    /// <summary>Pins or unpins a tab: pinned tabs move to the front of their group and cannot be closed.</summary>
    public void TogglePin(DudeDocument? document = null)
    {
        if ((document ?? ActiveDocument) is not { Owner: IDock owner } doc)
        {
            return;
        }

        doc.IsPinned = !doc.IsPinned;
        var tabs = owner.VisibleDockables!;
        var target = Math.Min(doc.IsPinned ? 0 : tabs.OfType<DudeDocument>().Count(d => d.IsPinned && d != doc), tabs.Count - 1);
        if (tabs.IndexOf(doc) != target)
        {
            // Moved through the factory, so the tab strip follows (editing the list directly lost tabs from the strip).
            MoveDockable(owner, doc, tabs[target]);
        }

        SetActiveDockable(doc);
    }

    /// <summary>Opens a second tab on the same object.</summary>
    public DudeDocument? DuplicateTab(DudeDocument? document = null)
    {
        if ((document ?? ActiveDocument) is not { } doc || DocumentCreator?.Invoke(doc.Kind, $"{doc.Kind}-{Guid.NewGuid():N}") is not { } copy)
        {
            return null;
        }

        copy.RestoreState(doc.CaptureState());
        if (doc.Owner is IDock owner)
        {
            AddDockable(owner, copy);
        }

        Show(copy);
        return copy;
    }

    public void RenameTab(string? title, DudeDocument? document = null)
    {
        if ((document ?? ActiveDocument) is { } doc)
        {
            doc.CustomTitle = string.IsNullOrWhiteSpace(title) ? null : title.Trim();
        }
    }

    /// <summary>Activates the next (+1) or previous (-1) tab of the active group, wrapping around.</summary>
    public void CycleTab(int delta)
    {
        if (ActiveDocument is not { Owner: IDock owner } doc)
        {
            return;
        }

        var tabs = owner.VisibleDockables!.OfType<DudeDocument>().ToList();
        Show(tabs[(tabs.IndexOf(doc) + delta + tabs.Count) % tabs.Count]);
    }

    /// <summary>Moves the active tab one place left (-1) or right (+1) in its group.</summary>
    public void MoveTab(int delta)
    {
        if (ActiveDocument is not { Owner: IDock owner } doc)
        {
            return;
        }

        var tabs = owner.VisibleDockables!;
        var index = tabs.IndexOf(doc);
        var target = Math.Clamp(index + delta, 0, tabs.Count - 1);
        if (target != index)
        {
            MoveDockable(owner, doc, tabs[target]);
        }
    }

    /// <summary>Sorts the tabs of the active tab's group by title; pinned tabs stay first, in their order.</summary>
    public void SortTabs()
    {
        if (ActiveDocument is not { Owner: IDock owner } active)
        {
            return;
        }

        var tabs = owner.VisibleDockables!;
        var documents = tabs.OfType<DudeDocument>().ToList();
        var sorted = documents.Where(d => d.IsPinned)
            .Concat(documents.Where(d => !d.IsPinned).OrderBy(d => d.Title, StringComparer.CurrentCultureIgnoreCase)).ToList();
        for (var i = 0; i < sorted.Count; i++)
        {
            if (tabs.IndexOf(sorted[i]) != i)
            {
                MoveDockable(owner, sorted[i], tabs[i]);
            }
        }

        SetActiveDockable(active);
    }

    /// <summary>Moves the active tab into a new group beside the current one (side-by-side editing).</summary>
    public void Split(DockOperation operation, DudeDocument? document = null)
    {
        if ((document ?? ActiveDocument) is { Owner: IDock owner } doc && owner.VisibleDockables!.Count > 1)
        {
            if (operation == DockOperation.Bottom)
            {
                NewVerticalDocumentDock(doc);
            }
            else
            {
                NewHorizontalDocumentDock(doc);
            }

            ((IDock)doc.Owner!).Id = $"documents-{Guid.NewGuid():N}"; // the new group

            Show(doc);
        }
    }

    /// <summary>Detaches the active tab into its own window.</summary>
    public void Float(DudeDocument? document = null)
    {
        if ((document ?? ActiveDocument) is { } doc)
        {
            doc.CanFloat = true;
            FloatDockable(doc);
            doc.CanFloat = false;
        }
    }

    /// <summary>Puts the tab strips of every group on top, left or right.</summary>
    public void SetTabPlacement(TabPlacement placement)
    {
        foreach (var group in DocumentGroups)
        {
            group.TabsLayout = TabLayoutFor(placement);
        }
    }

    // ---- Sidebars and tool windows -------------------------------------------------------------

    public ToolDock SidebarFor(string side) => side switch
    {
        "left" => LeftDock,
        "right" => RightDock,
        _ => BottomDock,
    };

    /// <summary>The tool windows of a side, visible or hidden, in their stripe order.</summary>
    public IReadOnlyList<IDockable> ToolsOf(string side) => side switch
    {
        "left" => [Explorer, Files, SqlProjects],
        "right" => [Properties, NotificationsTool, TemplateExplorer, Bookmarks],
        _ => [LogTool, TasksTool, HistoryTool, ServicesTool, TodoTool, Terminal, DatabaseOutputTool],
    };

    /// <summary>Raised when tool windows are shown or hidden (the stripes update their buttons).</summary>
    public event EventHandler? ToolsChanged;

    public bool IsToolVisible(IDockable tool) => Root.HiddenDockables?.Contains(tool) != true && IsOpen(tool);

    public bool IsSidebarVisible(string side) => ToolsOf(side).Any(IsToolVisible);

    /// <summary>Hides a tool window, or shows and activates it when hidden or not in front.</summary>
    public void ToggleTool(IDockable tool)
    {
        ArgumentNullException.ThrowIfNull(tool);
        if (IsToolVisible(tool) && tool.Owner is IDock { ActiveDockable: var active } && active == tool)
        {
            HideTool(tool);
        }
        else
        {
            Show(tool);
        }

        ToolsChanged?.Invoke(this, EventArgs.Empty);
    }

    public void HideTool(IDockable tool)
    {
        if (IsToolVisible(tool))
        {
            HideDockable(tool);
            ToolsChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Hides every tool window of a side, or shows them all again.</summary>
    public void ToggleSidebar(string side)
    {
        var tools = ToolsOf(side);
        if (IsSidebarVisible(side))
        {
            foreach (var tool in tools.Where(IsToolVisible).ToList())
            {
                HideDockable(tool);
            }
        }
        else
        {
            foreach (var tool in tools.Reverse())
            {
                Show(tool);
            }
        }

        ToolsChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Moves the keyboard focus to the next (+1) or previous (-1) pane: sidebars and tab groups.</summary>
    public IDockable? CyclePane(int delta)
    {
        var panes = new List<IDock> { LeftDock };
        panes.AddRange(DocumentGroups.Where(g => g.VisibleDockables!.Count > 0).Cast<IDock>());
        panes.Add(RightDock);
        panes.Add(BottomDock);
        panes.RemoveAll(p => p.VisibleDockables is not { Count: > 0 });
        var current = panes.FindIndex(p => p.ActiveDockable is { } a && _recent.FirstOrDefault() == a);
        var next = panes[(current + delta + panes.Count) % panes.Count];
        var target = next.ActiveDockable ?? next.VisibleDockables![0];
        Show(target);
        return target;
    }

    // ---- Session -----------------------------------------------------------------------------

    public WindowSession CaptureSession()
    {
        var groups = DocumentGroups;
        var session = new WindowSession
        {
            Groups = Math.Max(1, groups.Count(g => g.VisibleDockables!.Count > 0)),
            ActiveDocument = ActiveDocument?.Id,
        };
        var groupIndex = 0;
        foreach (var group in groups.Where(g => g.VisibleDockables!.Count > 0))
        {
            session.Documents.AddRange(group.VisibleDockables!.OfType<DudeDocument>().Select(d => d.ToSession(groupIndex)));
            groupIndex++;
        }

        foreach (var side in new[] { "left", "right", "bottom" })
        {
            session.SideProportions[side] = SidebarFor(side).Proportion;
            session.Tools.AddRange(ToolsOf(side).Select(t => new ToolSession { Id = t.Id!, Side = side, Visible = IsToolVisible(t) }));
        }

        return session;
    }

    /// <summary>Reopens the tabs of a saved window and restores sidebar sizes and visibility.</summary>
    public void RestoreSession(WindowSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        foreach (var doc in OpenDocuments.ToList())
        {
            doc.IsPinned = false;
            CloseDockable(doc);
        }

        _closed.Clear();
        var groupDocks = new Dictionary<int, IDock> { [0] = Documents };
        foreach (var saved in session.Documents.OrderBy(d => d.Group))
        {
            var doc = saved.Kind == WelcomeDocumentViewModel.KindName ? Welcome : DocumentCreator?.Invoke(saved.Kind, saved.Id);
            if (doc is null)
            {
                continue;
            }

            doc.RestoreState(saved.State);
            doc.CustomTitle = saved.CustomTitle;
            if (groupDocks.TryGetValue(saved.Group, out var dock))
            {
                AddDockable(dock, doc);
            }
            else
            {
                // A new group: split the last group to the right and keep adding to it.
                var last = groupDocks[groupDocks.Keys.Max()];
                AddDockable(last, doc);
                Split(DockOperation.Right, doc);
                groupDocks[saved.Group] = (IDock)doc.Owner!;
            }

            if (saved.Pinned)
            {
                TogglePin(doc);
            }
        }

        foreach (var (side, proportion) in session.SideProportions)
        {
            SidebarFor(side).Proportion = proportion;
        }

        foreach (var saved in session.Tools)
        {
            if (AllToolWindows.FirstOrDefault(t => t.Id == saved.Id) is { } tool)
            {
                if (saved.Visible)
                {
                    Show(tool);
                }
                else
                {
                    HideTool(tool);
                }
            }
        }

        if (OpenDocuments.FirstOrDefault(d => d.Id == session.ActiveDocument) is { } active)
        {
            Show(active);
        }
    }

    /// <summary>Every tool window, whether shown or hidden.</summary>
    public IReadOnlyList<IDockable> AllToolWindows => [Explorer, Files, SqlProjects, Properties, NotificationsTool, TemplateExplorer, Bookmarks, LogTool, TasksTool, HistoryTool, ServicesTool, TodoTool, Terminal, DatabaseOutputTool];
}

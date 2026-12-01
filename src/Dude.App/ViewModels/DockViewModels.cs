using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.Core.Commands;
using Dude.Core.Logging;
using Dude.Core.Notifications;
using Dude.Core.Tasks;
using Dock.Model.Mvvm.Controls;

namespace Dude.App.ViewModels;

/// <summary>Start page: mascot, quick actions, recent workspaces.</summary>
public sealed partial class WelcomeDocumentViewModel : Document
{
    private readonly AppServices _services;

    public WelcomeDocumentViewModel(AppServices services)
    {
        _services = services;
        Id = "welcome";
        Title = Loc.Instance["Welcome.Tab"];
        CanClose = true;
        ShowOnStartup = services.Settings.Current.Startup.ShowWelcomeOnStartup;
    }

    public string Version => _services.Version;

    public IReadOnlyList<string> RecentWorkspaces => _services.Settings.Current.RecentWorkspaces;

    public bool HasRecentWorkspaces => RecentWorkspaces.Count > 0;

    [ObservableProperty]
    public partial bool ShowOnStartup { get; set; }

    partial void OnShowOnStartupChanged(bool value)
    {
        _services.Settings.Current.Startup.ShowWelcomeOnStartup = value;
        _services.Settings.Save();
    }

    /// <summary>Quick-action buttons run registered commands by id.</summary>
    public CommunityToolkit.Mvvm.Input.IRelayCommand<string> RunCommand => _run ??= new RelayCommand<string>(id => _services.Commands.TryExecute(id!));

    private CommunityToolkit.Mvvm.Input.IRelayCommand<string>? _run;
}

/// <summary>Left tool window. Lists connections from milestone M2 on.</summary>
public sealed class ExplorerToolViewModel : Tool
{
    public ExplorerToolViewModel()
    {
        Id = "explorer";
        Title = Loc.Instance["Explorer.Title"];
        CanClose = false;
    }
}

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
        center.Posted += (_, p) => Items.Insert(0, p.Notification);
        foreach (var n in center.History)
        {
            Items.Add(n);
        }
    }

    public ObservableCollection<Notification> Items { get; } = [];

    [RelayCommand]
    private void ClearAll()
    {
        _center.Clear();
        Items.Clear();
    }
}

/// <summary>Live application log with a level filter.</summary>
public sealed partial class LogToolViewModel : Tool
{
    public LogToolViewModel(DudeLoggerProvider logs)
    {
        Id = "log";
        Title = Loc.Instance["Log.Title"];
        CanClose = false;
        foreach (var entry in logs.Recent)
        {
            Entries.Add(entry);
        }

        logs.EntryWritten += (_, e) => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            Entries.Add(e);
            while (Entries.Count > 2000)
            {
                Entries.RemoveAt(0);
            }
        });
    }

    public ObservableCollection<LogEntry> Entries { get; } = [];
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

    public string? Error => task.Error;

    [RelayCommand]
    private void Cancel() => task.Cancel();
}

/// <summary>Builds the default window layout.</summary>
public sealed class DockFactory(AppServices services) : Dock.Model.Mvvm.Factory
{
    public WelcomeDocumentViewModel Welcome { get; } = new(services);

    public ExplorerToolViewModel Explorer { get; } = new();

    public NotificationsToolViewModel NotificationsTool { get; } = new(services.Notifications);

    public LogToolViewModel LogTool { get; } = new(services.Logs);

    public TasksToolViewModel TasksTool { get; } = new(services.Tasks);

    public DocumentDock Documents { get; private set; } = null!;

    public ToolDock LeftDock { get; private set; } = null!;

    public ToolDock BottomDock { get; private set; } = null!;

    public override Dock.Model.Controls.IRootDock CreateLayout()
    {
        Documents = new DocumentDock
        {
            Id = "documents",
            Title = "Documents",
            IsCollapsable = false,
            CanCreateDocument = false,
            VisibleDockables = CreateList<Dock.Model.Core.IDockable>(Welcome),
            ActiveDockable = Welcome,
        };
        LeftDock = new ToolDock
        {
            Id = "left",
            Title = "Left",
            Alignment = Dock.Model.Core.Alignment.Left,
            Proportion = 0.22,
            VisibleDockables = CreateList<Dock.Model.Core.IDockable>(Explorer),
            ActiveDockable = Explorer,
        };
        BottomDock = new ToolDock
        {
            Id = "bottom",
            Title = "Bottom",
            Alignment = Dock.Model.Core.Alignment.Bottom,
            Proportion = 0.25,
            VisibleDockables = CreateList<Dock.Model.Core.IDockable>(NotificationsTool, LogTool, TasksTool),
            ActiveDockable = NotificationsTool,
        };
        var center = new ProportionalDock
        {
            Id = "center",
            Orientation = Dock.Model.Core.Orientation.Vertical,
            VisibleDockables = CreateList<Dock.Model.Core.IDockable>(Documents, new ProportionalDockSplitter(), BottomDock),
        };
        var main = new ProportionalDock
        {
            Id = "main",
            Orientation = Dock.Model.Core.Orientation.Horizontal,
            VisibleDockables = CreateList<Dock.Model.Core.IDockable>(LeftDock, new ProportionalDockSplitter(), center),
        };
        var root = CreateRootDock();
        root.Id = "root";
        root.VisibleDockables = CreateList<Dock.Model.Core.IDockable>(main);
        root.DefaultDockable = main;
        root.ActiveDockable = main;
        return root;
    }

    /// <summary>Brings a document or tool to the front, re-adding a closed document if needed.</summary>
    public void Show(Dock.Model.Core.IDockable dockable)
    {
        ArgumentNullException.ThrowIfNull(dockable);
        if (dockable is Document && !Documents.VisibleDockables!.Contains(dockable))
        {
            AddDockable(Documents, dockable);
        }

        SetActiveDockable(dockable);
        if (dockable.Owner is Dock.Model.Core.IDock owner)
        {
            SetFocusedDockable(owner, dockable);
        }
    }

    /// <summary>Opens a document once; later calls just activate it.</summary>
    public void OpenDocument(Document document) => Show(document);

    internal IEnumerable<Dock.Model.Core.IDockable> AllDockables() =>
        Documents.VisibleDockables!.Concat(LeftDock.VisibleDockables!).Concat(BottomDock.VisibleDockables!);

    internal static string CommandFor(string toolId) => toolId switch
    {
        "notifications" => CommandIds.ShowNotifications,
        "log" => CommandIds.ShowLog,
        _ => CommandIds.ShowTasks,
    };
}

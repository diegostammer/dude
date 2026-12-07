using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dock.Model.Controls;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.Core.Commands;
using Dude.Core.Connections;
using Dude.Core.Notifications;
using Dude.Core.Search;
using Dude.Core.Settings;

namespace Dude.App.ViewModels;

/// <summary>State of the main window: dock layout, header, status bar, overlays and view modes.</summary>
public sealed partial class MainWindowViewModel : ObservableObject
{
    private readonly AppServices _services;

    public MainWindowViewModel(AppServices services, WindowManager? windows = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        _services = services;
        Windows = windows;
        Confirm = new ConfirmViewModel(services.Settings);
        Factory = new DockFactory(services);
        Layout = Factory.CreateLayout();
        Factory.InitLayout(Layout);
        Factory.DocumentCreator = CreateDocument;
        Factory.Welcome.OpenRecent = path => OpenWorkspaceFolder(path);
        Factory.Welcome.OpenConnection = source => OpenConsole(source);
        Factory.Welcome.OpenModel = path => OpenExistingModel(path);
        services.RecentModelsChanged += (_, _) => RefreshRecentModels();
        RefreshRecentModels();
        Factory.Explorer.EditRequested += (_, source) => OpenDataSourceEditor(source);
        Factory.Explorer.ConsoleRequested += (_, source) => OpenConsole(source);
        Factory.Explorer.GroupConsoleRequested += (_, request) =>
        {
            var console = OpenConsole(request.Members[0]);
            console.Group = request.Members;
            console.CustomTitle = Loc.Instance.Format("Console.GroupTitle", request.Folder, request.Members.Count);
        };
        Factory.Explorer.OpenRequested += (_, node) => OpenObject(node);
        Factory.Explorer.QueryRequested += (_, node) => QueryObject(node);
        Factory.Explorer.SelectTopRequested += (_, node) => SelectTop(node);
        Factory.Explorer.EditTopRequested += (_, node) => EditTop(node);
        services.PasswordPrompt ??= AskPasswordAsync;
        services.PinPrompt ??= AskPinAsync;
        services.ConfirmCommand ??= ConfirmCommandAsync;
        services.ConfirmAction ??= Confirm.AskAsync;
        services.TrustHostKey = TrustHostKey;
        Factory.Explorer.ConfirmDelete = source => Confirm.AskAsync(
            Loc.Instance["Explorer.Delete"],
            string.Format(System.Globalization.CultureInfo.CurrentCulture, Loc.Instance["DataSource.DeleteConfirm"], source.Name));
        Factory.Explorer.Confirm = Confirm.AskAsync;
        Factory.Explorer.AskText = Prompt.AskAsync;
        Factory.Explorer.AskAppearance = Appearance.AskAsync;
        Factory.Explorer.ManageTypesRequested += (_, _) => OpenConnectionTypes();
        WireExplorer();
        WireTools();
        WireAzure();
        services.DataSources.Changed += (_, _) => RefreshDataSourceTabs();
        Palette = new CommandPaletteViewModel(services.Search, () => AdvancedNumber("search.maxResults", 50));
        Switcher = new SwitcherViewModel(() => Factory.RecentlyUsed, Factory.Show);
        Settings = new SettingsDocumentViewModel(services, this);
        Settings.QuickListsChanged += (_, _) => AppCommands.RegisterQuickLists(services, ActiveWindow);
        services.Notifications.Posted += (_, p) => Dispatcher.UIThread.Post(() => OnPosted(p.Notification, p.ShowToast));
        services.Commands.Executed += (_, c) => OnCommandExecuted(c);
        services.Settings.Changed += (_, _) => RefreshFromSettings();
        Factory.DocumentClosed += (_, document) =>
        {
            if (document is FileDocumentViewModel)
            {
                Recovery.Delete(document.Id); // a tab closed on purpose is not recovered
            }
        };
        _recoverySeconds = services.Settings.Current.Text.RecoverySeconds;
        ScheduleRecovery();
        RefreshFavorites();
        DudeDocument.LabelPattern = services.Settings.Current.Tabs.LabelPattern;
        if (!services.Settings.Current.Startup.ShowWelcomeOnStartup)
        {
            Factory.CloseDockable(Factory.Welcome);
        }

        if (!services.Settings.Current.Startup.ShowExplorerOnStartup)
        {
            Factory.HideTool(Factory.Explorer);
        }

        foreach (var tool in Factory.ToolsOf("right").Concat(Factory.ToolsOf("bottom")).Append(Factory.Files).Append(Factory.SqlProjects))
        {
            Factory.HideTool(tool);
        }

        LeftStripe = [Stripe(Factory.Explorer, "Database", CommandIds.ToggleLeftSidebar), Stripe(Factory.Files, "FolderTree", CommandIds.ShowFiles),
            Stripe(Factory.SqlProjects, "Package", SqlProjectCommands.Show)];
        WireSqlProjects();
        LeftBottomStripe = [Stripe(Factory.LogTool, "ScrollText", CommandIds.ShowLog), Stripe(Factory.TasksTool, "ListChecks", CommandIds.ShowTasks),
            Stripe(Factory.HistoryTool, "FileClock", ConsoleCommandIds.ShowHistory),
            Stripe(Factory.ServicesTool, "Server", ConsoleCommandIds.ShowServices),
            Stripe(Factory.TodoTool, "ListChecks", ConsoleCommandIds.ShowTodo),
            Stripe(Factory.Terminal, "SquareTerminal", CommandIds.ShowTerminal),
            Stripe(Factory.DatabaseOutputTool, "Terminal", ConsoleCommandIds.ShowDatabaseOutput)];
        Factory.TodoTool.Tabs = () => Factory.OpenDocuments.Select<DudeDocument, (Dock.Model.Core.IDockable, string, string)?>(d => d switch
        {
            QueryConsoleViewModel console => (console, console.Title, console.Text),
            FileDocumentViewModel { Path: var path } file when path is null || path.EndsWith(".sql", StringComparison.OrdinalIgnoreCase) => (file, file.Title, file.Text),
            _ => null,
        }).OfType<(Dock.Model.Core.IDockable, string, string)>();
        Factory.TodoTool.Reveal = (tab, line) =>
        {
            Factory.Show(tab);
            if (tab is QueryConsoleViewModel console)
            {
                console.GoToLine(line);
            }
            else if (tab is FileDocumentViewModel file)
            {
                file.GoTo(line.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }
        };
        Factory.ServicesTool.Clients = () => Factory.OpenDocuments.OfType<IDataSourceDocument>();
        Factory.HistoryTool.OpenConsole = (source, sql, run) => OpenConsole(source, sql, run);
        Factory.HistoryTool.Confirm = Confirm.AskAsync;
        Factory.HistoryTool.ShowAudit = () => OpenAuditLog();
        Factory.HistoryTool.ActiveConsole = () => Factory.ActiveDocument as QueryConsoleViewModel;
        Factory.NeedsConfirmClose = document => document is QueryConsoleViewModel { InTransaction: true }
            || (document is FileDocumentViewModel { IsModified: true } && _services.Settings.Current.Editor.AskToSaveOnClose);
        Factory.ConfirmClose = ConfirmCloseAsync;
        RightStripe = [Stripe(Factory.Properties, "Info", CommandIds.ShowProperties), Stripe(Factory.NotificationsTool, "Bell", CommandIds.ShowNotifications),
            Stripe(Factory.TemplateExplorer, "FileCode", ConsoleCommandIds.ShowTemplates), Stripe(Factory.Bookmarks, "Bookmark", ConsoleCommandIds.ShowBookmarks)];
        Factory.Bookmarks.Consoles = () => Factory.OpenDocuments.OfType<QueryConsoleViewModel>();
        Factory.Bookmarks.AskText = (title, text) => Prompt.AskAsync(title, text);
        Factory.Bookmarks.ShowConsole = console => Factory.Show(console);
        Factory.TemplateExplorer.ActiveConsole = () => Factory.ActiveDocument as QueryConsoleViewModel;
        Factory.TemplateExplorer.AskText = (title, text) => Prompt.AskAsync(title, text);
        Factory.TemplateExplorer.OpenScript = script =>
        {
            if (((Factory.ActiveDocument as IDataSourceDocument)?.Source ?? Factory.Explorer.SelectedSource?.Source ?? _services.DataSources.All.FirstOrDefault()) is { } source)
            {
                OpenConsole(source, script);
            }
        };
        Factory.ToolsChanged += (_, _) => RefreshStripes();
        Loc.Instance.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(Loc.Language))
            {
                Factory.RelocalizeTools();
                OnPropertyChanged(nameof(WorkspaceName));
                OnPropertyChanged(nameof(ActiveTitle));
            }
        };
        Factory.ActiveChanged += (_, _) =>
        {
            RefreshStripes();
            OnPropertyChanged(nameof(ActiveTitle));
            WatchActiveFile();
        };
        RefreshStripes();
    }

    /// <summary>Tool window buttons on the left edge (top group).</summary>
    public IReadOnlyList<ToolStripeItem> LeftStripe { get; }

    /// <summary>Tool window buttons on the left edge (bottom group: the bottom panel's tools).</summary>
    public IReadOnlyList<ToolStripeItem> LeftBottomStripe { get; }

    /// <summary>Tool window buttons on the right edge.</summary>
    public IReadOnlyList<ToolStripeItem> RightStripe { get; }

    /// <summary>The status bar's encoding: the active file tab's, or the default encoding for new files.</summary>
    public string ActiveEncoding => ((Factory.ActiveDocument as FileDocumentViewModel)?.EncodingName ?? _services.Settings.Current.Text.DefaultEncoding).ToUpperInvariant();

    private FileDocumentViewModel? _watchedFile;

    private void WatchActiveFile()
    {
        _watchedFile?.PropertyChanged -= OnWatchedFileChanged;
        _watchedFile = Factory.ActiveDocument as FileDocumentViewModel;
        _watchedFile?.PropertyChanged += OnWatchedFileChanged;
        _watchedFile?.CheckDisk(); // a file changed by another program while its tab was in the background
        OnPropertyChanged(nameof(LightEditFile));
        OnPropertyChanged(nameof(ActiveEncoding));
        OnPropertyChanged(nameof(ActiveFile));
    }

    /// <summary>The file tab in front, or null (the status bar shows its line breaks).</summary>
    public FileDocumentViewModel? ActiveFile => _watchedFile;

    private void OnWatchedFileChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e) => OnPropertyChanged(nameof(ActiveEncoding));

    /// <summary>Title of the tab being worked on, for the status bar breadcrumb.</summary>
    public string? ActiveTitle => Factory.ActiveDocument?.Title;

    private ToolStripeItem Stripe(Dock.Model.Core.IDockable tool, string icon, string commandId) =>
        new(tool, icon, () => _services.Keymap.GesturesFor(commandId).FirstOrDefault(), () =>
        {
            Factory.ToggleTool(tool);
            if (tool == Factory.NotificationsTool && Factory.IsToolVisible(tool))
            {
                _services.Notifications.MarkAllRead();
                UnreadCount = 0;
            }
        });

    private void RefreshStripes()
    {
        foreach (var item in LeftStripe.Concat(LeftBottomStripe).Concat(RightStripe))
        {
            item.IsVisible = Factory.IsToolVisible(item.Tool);
        }
    }

    public AppServices Services => _services;

    /// <summary>All main windows of the application (null in isolated tests).</summary>
    public WindowManager? Windows { get; }

    public SwitcherViewModel Switcher { get; }

    public PromptViewModel Prompt { get; } = new();

    public ConfirmViewModel Confirm { get; }

    /// <summary>A question with several answers (commit, roll back or cancel).</summary>
    public ChoiceViewModel Choice { get; } = new();

    /// <summary>The operating system's file pickers (set by the window; tests answer them themselves).</summary>
    public IFileDialogs? FileDialogs { get; set; }

    /// <summary>A whole number from Settings → Advanced ("key = value"), or <paramref name="fallback"/> when unset or not a positive number.</summary>
    public int AdvancedNumber(string key, int fallback) =>
        _services.Settings.Current.Advanced.TryGetValue(key, out var text)
        && int.TryParse(text, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var value) && value > 0
            ? value
            : fallback;

    public AppearanceViewModel Appearance { get; } = new();

    /// <summary>Open consoles and table tabs take the saved data source again (new colour, icon, name or type).</summary>
    private void RefreshDataSourceTabs()
    {
        foreach (var document in Factory.OpenDocuments.OfType<IDataSourceDocument>())
        {
            if (_services.DataSources.Find(document.Source.Id) is { } source)
            {
                document.SourceChanged(source);
            }
        }
    }

    /// <summary>Opens (or brings forward) the connection types manager.</summary>
    public ConnectionTypesViewModel OpenConnectionTypes() =>
        (ConnectionTypesViewModel)Factory.OpenDocument(ConnectionTypesTab());

    /// <summary>Opens (or brings forward) the shared connection profiles manager.</summary>
    public ConnectionProfilesViewModel OpenConnectionProfiles() =>
        (ConnectionProfilesViewModel)Factory.OpenDocument(new ConnectionProfilesViewModel(_services) { Confirm = Confirm.AskAsync, AskPath = AskPathAsync });

    /// <summary>Asks for a file path with completion (certificates, keys); null when cancelled or empty.</summary>
    public async Task<string?> AskPathAsync(string title, string? current) =>
        await Prompt.AskAsync(title, current ?? "~/", CompletePath).ConfigureAwait(true) is { } path && path.Trim().Length > 0 ? path.Trim() : null;

    private ConnectionTypesViewModel ConnectionTypesTab()
    {
        var tab = new ConnectionTypesViewModel(_services) { Confirm = Confirm.AskAsync, AskAppearance = Appearance.AskAsync };
        return tab;
    }

    /// <summary>The window shows its menu bar and focuses it (F10).</summary>
    public event EventHandler? MenuRequested;

    /// <summary>The window opens the context menu of the focused control (Shift+F10).</summary>
    public event EventHandler? ContextMenuRequested;

    /// <summary>How each kind of tab is created again from its id; kinds not listed are tool tabs (see CreateToolDocument).</summary>
    internal Dictionary<string, Func<string, DudeDocument?>> Creators => _creators ??= new(StringComparer.Ordinal)
    {
        [WelcomeDocumentViewModel.KindName] = id => new WelcomeDocumentViewModel(_services, id) { OpenRecent = path => OpenWorkspaceFolder(path), OpenConnection = source => OpenConsole(source), OpenModel = path => OpenExistingModel(path) },
        [SettingsDocumentViewModel.KindName] = id => id == Settings.Id ? Settings : new SettingsDocumentViewModel(_services, this, id),
        [FileDocumentViewModel.KindName] = id => null, // file tabs are recreated from their saved path
        [DataSourceEditorViewModel.KindName] = id => DataSourceFor(id) is { } source ? Editor(source) : null,
        [QueryConsoleViewModel.KindName] = id => DataSourceFor(id) is { } source ? Console(source, id) : null,
        [QueryLogDocumentViewModel.KindName] = id => new QueryLogDocumentViewModel(_services, id),
        [TableEditorViewModel.KindName] = id => DataSourceFor(id) is { } source && TableEditorViewModel.TableOf(id) is { } table ? TableEditor(source, table, id) : null,
        [ConnectionTypesViewModel.KindName] = id => ConnectionTypesTab(),
        [ConnectionCatalogViewModel.KindName] = id => Catalog(),
        [FoundDatabasesViewModel.KindName] = id => new FoundDatabasesViewModel(_services, string.Empty, [], id),
        [TunnelsViewModel.KindName] = id => new TunnelsViewModel(_services),
        [CloudExplorerViewModel.KindName] = id => CloudExplorer(),
        [DataSourcesManagerViewModel.KindName] = id => Manager(),
        [AuditLogViewModel.KindName] = id => new AuditLogViewModel(_services, id),
        [ConnectionProfilesViewModel.KindName] = id => new ConnectionProfilesViewModel(_services) { Confirm = Confirm.AskAsync, AskPath = AskPathAsync },
        [DefinitionDocumentViewModel.KindName] = id => DataSourceFor(id) is { } source ? Definition(source, string.Empty, string.Empty, id) : null,
        [SessionsDocumentViewModel.KindName] = id => DataSourceFor(id) is { } source ? Sessions(source, id) : null,
        [ServerDashboardViewModel.KindName] = id => DataSourceFor(id) is { } source ? new ServerDashboardViewModel(_services, source, id) : null,
        [ExportViewModel.KindName] = id => null, // a finished task, nothing to reopen
        [ImportViewModel.KindName] = id => null, // a finished task, nothing to reopen
        [CompareDataViewModel.KindName] = id => null, // a finished task, nothing to reopen
        [ShapefileImportViewModel.KindName] = id => null, // an import is a finished task, nothing to reopen
        [SchemaCompareViewModel.KindName] = id => null, // a comparison is read again by its Compare button; it is not reopened
        [GeoMapViewModel.KindName] = id => null, // a map is a snapshot of the rows chosen; it is not reopened
        [XmlEditorViewModel.KindName] = id => XmlEditorViewModel.PathOf(id) is { } xml && File.Exists(xml) ? Wire(new XmlEditorViewModel(xml, id)) : null,
        [CsvTableViewModel.KindName] = id => CsvTableViewModel.PathOf(id) is { } csv && File.Exists(csv) ? new CsvTableViewModel(csv, id) : null,
        [FindObjectsViewModel.KindName] = id => FindObjects(id),
        [ExplorerDetailsViewModel.KindName] = id => Details(id),
        [FindInDataViewModel.KindName] = id => DataSourceFor(id) is { } source ? FindInData(source, id: id) : null,
        [SchemaScopeViewModel.KindName] = id => DataSourceFor(id) is { } source ? new SchemaScopeViewModel(_services, Factory.Explorer, source, id) : null,
        [ServerStatusViewModel.KindName] = id => DataSourceFor(id) is { } source ? new ServerStatusViewModel(_services, source, id) : null,
        [ServerVariablesViewModel.KindName] = id => DataSourceFor(id) is { } source ? Variables(source, id) : null,
        [ServerHelpViewModel.KindName] = id => DataSourceFor(id) is { } source ? ServerHelp(source, id) : null,
        [PerformanceDashboardViewModel.KindName] = id => DataSourceFor(id) is { } source ? new PerformanceDashboardViewModel(_services, source, id) : null,
        [MySqlReportsViewModel.KindName] = id => DataSourceFor(id) is { } source ? Reports(source, id) : null,
        [MySqlInspectorViewModel.KindName] = id => DataSourceFor(id) is { } source && MySqlInspectorViewModel.TargetOf(id) is var (schema, table) ? Inspector(source, schema, table, id) : null,
        [MySqlServerControlViewModel.KindName] = id => DataSourceFor(id) is { } source ? ServerControl(source, id) : null,
        [MySqlPerformanceSetupViewModel.KindName] = id => DataSourceFor(id) is { } source ? Admin(new MySqlPerformanceSetupViewModel(_services, source, id)) : null,
        [MySqlMaintenanceViewModel.KindName] = id => DataSourceFor(id) is { } source ? Admin(new MySqlMaintenanceViewModel(_services, source, null, id) { AskText = (title, text) => Prompt.AskAsync(title, text) }) : null,
        [EnterpriseBackupHistoryViewModel.KindName] = id => DataSourceFor(id) is { } source ? BackupHistory(source, id) : null,
        [MySqlAuditViewModel.KindName] = id => DataSourceFor(id) is { } source ? Audit(source, id) : null,
        [MySqlFirewallViewModel.KindName] = id => DataSourceFor(id) is { } source ? Firewall(source, id) : null,
        [MySqlUsersViewModel.KindName] = id => DataSourceFor(id) is { } source ? Accounts(source, id) : null,
        [MsAdminViewModel.KindName] = id => DataSourceFor(id) is { } source ? MsAdmin(source, null, null, id) : null,
        [MsLogViewModel.KindName] = id => DataSourceFor(id) is { } source ? MsLog(source, id: id) : null,
        [MsDependenciesViewModel.KindName] = id => DataSourceFor(id) is { } source && MsDependenciesViewModel.TargetOf(id) is var (database, schema, name)
            ? Admin(new MsDependenciesViewModel(_services, source with { Database = database }, schema, name, id)) : null,
        [MsBackupViewModel.KindName] = id => DataSourceFor(id) is { } source ? MsBackup(source, null, id) : null,
        [MaintenanceDesignerViewModel.KindName] = id => DataSourceFor(id) is { } source ? MaintenanceDesigner(source, MaintenanceDesignerViewModel.PlanOf(id), id) : null,
        [MsRestoreViewModel.KindName] = id => DataSourceFor(id) is { } source ? MsRestore(source, null, id) : null,
        [MsPermissionsViewModel.KindName] = id => DataSourceFor(id) is { } source ? MsPermissions(source, null, null, null, id) : null,
        [RolesViewModel.KindName] = id => DataSourceFor(id) is { } source ? Roles(source, id) : null,
        [HealthViewModel.KindName] = id => DataSourceFor(id) is { } source ? Admin(new HealthViewModel(_services, source, id)) : null,
        [PrivilegesViewModel.KindName] = id => DataSourceFor(id) is { } source ? Privileges(source, "Table", [], id) : null,
        [ColumnUsagesViewModel.KindName] = id => null, // a usage list is a snapshot; it is not reopened
        [FilterSetsViewModel.KindName] = id => FilterSets(id),
        [FindInFilesViewModel.KindName] = id => new FindInFilesViewModel(Factory.Files, id),
        [GenerateSqlViewModel.KindName] = id => null, // a generated statement is not kept between sessions
        [DdlGeneratorViewModel.KindName] = id => null, // nor generated DDL
        [CliConsoleViewModel.KindName] = id => null, // a client that ended is not started again by itself
        [FileScopesViewModel.KindName] = id => new FileScopesViewModel(Factory.Files, id),
        [ImageDocumentViewModel.KindName] = id => id[(ImageDocumentViewModel.KindName.Length + 1)..] is var image && File.Exists(image) ? new ImageDocumentViewModel(Factory.Files, image) : null,
        [ModelDocumentViewModel.KindName] = id => ModelDocumentViewModel.PathOf(id) is { } model && File.Exists(model) ? Model(model, id) : null,
        [TableDesignDocumentViewModel.KindName] = id => DataSourceFor(id) is { } source && TableDesignDocumentViewModel.TableOf(id) is var (schema, table) ? TableDesign(source, schema, table, id) : null,
        [VirtualRulesViewModel.KindName] = id => DataSourceFor(id) is { } source && DataSourceNodeOf(source) is { } node ? new VirtualRulesViewModel(_services, Factory.Explorer, node) : null,
    };

    private Dictionary<string, Func<string, DudeDocument?>>? _creators;

    /// <summary>Creates a tab of a kind with an id (session restore, duplicate, reopen).</summary>
    public DudeDocument? CreateDocument(string kind, string id) =>
        Creators.TryGetValue(kind, out var create) ? create(id) : CreateToolDocument(kind, id);

    public DockFactory Factory { get; }

    public IRootDock Layout { get; }

    public CommandPaletteViewModel Palette { get; }

    public SettingsDocumentViewModel Settings { get; }

    public ObservableCollection<ToastViewModel> Toasts { get; } = [];

    /// <summary>The window asks the platform clipboard to copy this text.</summary>
    public event EventHandler<string>? ClipboardRequested;

    /// <summary>The window toggles real full screen.</summary>
    public event EventHandler? FullScreenRequested;

    /// <summary>The window closes.</summary>
    public event EventHandler? ExitRequested;

    public string Version => _services.Version;

    public string WorkspaceName => _services.Workspaces.Current?.Name ?? Loc.Instance["Header.NoWorkspace"];

    [ObservableProperty]
    public partial int UnreadCount { get; set; }

    [ObservableProperty]
    public partial bool IsFocusMode { get; set; }

    [ObservableProperty]
    public partial bool IsPresenterMode { get; set; }

    [ObservableProperty]
    public partial string? ActionOverlay { get; set; }

    [ObservableProperty]
    public partial string StatusText { get; set; } = string.Empty;

    public bool IsClassicLayout => _services.Settings.Current.Appearance.ClassicLayout;

    private bool _menuBarRequested;

    /// <summary>The menu bar shows in the classic layout, and in any layout once asked for (F10, the ⋯ button).</summary>
    public bool ShowMenuBar => (IsClassicLayout || _menuBarRequested) && !IsZenMode;

    /// <summary>Effective zoom: the user's zoom, enlarged while presenting.</summary>
    public double EffectiveZoom => _services.Settings.Current.Appearance.Zoom * (IsPresenterMode ? _services.Settings.Current.Presentation.PresenterScale : 1);

    public string ZoomText => $"{EffectiveZoom * 100:0}%";

    public string UiFontFamily => ThemeService.WithFallbacks(_services.Settings.Current.Appearance.UiFontFamily, _services.Settings.Current.Appearance);

    /// <summary>The UI font with its fallbacks, as the window's font family.</summary>
    public Avalonia.Media.FontFamily UiFont => new(UiFontFamily);

    public double UiFontSize => _services.Settings.Current.Appearance.UiFontSize;

    /// <summary>The background image as a brush (fill, fit, stretch, centre or tile), or null.</summary>
    public Avalonia.Media.IBrush? BackgroundBrush
    {
        get
        {
            var appearance = _services.Settings.Current.Appearance;
            if (Controls.Converters.PathToBitmap.Convert(appearance.BackgroundImageFile, typeof(object), null, System.Globalization.CultureInfo.InvariantCulture) is not Avalonia.Media.Imaging.Bitmap bitmap)
            {
                return null;
            }

            var brush = new Avalonia.Media.ImageBrush(bitmap) { Opacity = appearance.BackgroundImageOpacity };
            switch (appearance.BackgroundImageFill)
            {
                case BackgroundFill.Fit:
                    brush.Stretch = Avalonia.Media.Stretch.Uniform;
                    break;
                case BackgroundFill.Stretch:
                    brush.Stretch = Avalonia.Media.Stretch.Fill;
                    break;
                case BackgroundFill.Center:
                    brush.Stretch = Avalonia.Media.Stretch.None;
                    break;
                case BackgroundFill.Tile:
                    brush.Stretch = Avalonia.Media.Stretch.None;
                    brush.TileMode = Avalonia.Media.TileMode.Tile;
                    brush.AlignmentX = Avalonia.Media.AlignmentX.Left;
                    brush.AlignmentY = Avalonia.Media.AlignmentY.Top;
                    brush.DestinationRect = new Avalonia.RelativeRect(0, 0, bitmap.Size.Width, bitmap.Size.Height, Avalonia.RelativeUnit.Absolute);
                    break;
                default:
                    brush.Stretch = Avalonia.Media.Stretch.UniformToFill;
                    break;
            }

            return brush;
        }
    }

    /// <summary>Draw a strong focus rectangle on every focused control.</summary>
    public bool AlwaysShowFocus => _services.Settings.Current.Accessibility.AlwaysShowFocus;

    public string SearchShortcut => _services.Keymap.GesturesFor(CommandIds.SearchEverywhere).FirstOrDefault() ?? string.Empty;

    /// <summary>Re-reads settings-dependent properties after the settings change.</summary>
    public void RefreshFromSettings()
    {
        OnPropertyChanged(nameof(IsClassicLayout));
        OnPropertyChanged(nameof(ShowMenuBar));
        OnPropertyChanged(nameof(EffectiveZoom));
        OnPropertyChanged(nameof(ZoomText));
        OnPropertyChanged(nameof(UiFontFamily));
        OnPropertyChanged(nameof(UiFont));
        OnPropertyChanged(nameof(UiFontSize));
        OnPropertyChanged(nameof(BackgroundBrush));
        OnPropertyChanged(nameof(AlwaysShowFocus));
        OnPropertyChanged(nameof(SearchShortcut));
        OnPropertyChanged(nameof(WorkspaceName));
        OnPropertyChanged(nameof(ActiveEncoding));
        ApplyTabLabels();
        RefreshFavorites();
        if (_services.Settings.Current.Text.RecoverySeconds != _recoverySeconds)
        {
            _recoverySeconds = _services.Settings.Current.Text.RecoverySeconds;
            ScheduleRecovery();
        }
    }

    private int _recoverySeconds;

    public void SetZoom(double zoom)
    {
        _services.Settings.Current.Appearance.Zoom = Math.Round(Math.Clamp(zoom, 0.5, 3.0), 2);
        _services.Settings.Save();
        RefreshFromSettings();
    }

    [RelayCommand]
    public void ZoomIn() => SetZoom(_services.Settings.Current.Appearance.Zoom + 0.1);

    [RelayCommand]
    public void ZoomOut() => SetZoom(_services.Settings.Current.Appearance.Zoom - 0.1);

    [RelayCommand]
    public void ZoomReset() => SetZoom(1.0);

    [RelayCommand]
    public void ToggleFocusMode() => IsFocusMode = !IsFocusMode;

    private readonly List<Dock.Model.Core.IDockable> _hiddenByFocus = [];

    partial void OnIsFocusModeChanged(bool value)
    {
        // Focus mode hides every tool window and leaves only the documents; turning it off restores them.
        if (value)
        {
            _hiddenByFocus.AddRange(Factory.LeftDock.VisibleDockables!.Concat(Factory.RightDock.VisibleDockables!).Concat(Factory.BottomDock.VisibleDockables!));
            foreach (var tool in _hiddenByFocus)
            {
                Factory.HideDockable(tool);
            }
        }
        else
        {
            foreach (var tool in _hiddenByFocus)
            {
                Factory.RestoreDockable(tool);
            }

            _hiddenByFocus.Clear();
        }

        StatusText = value ? Loc.Instance["Status.FocusOn"] : string.Empty;
    }

    [RelayCommand]
    public void TogglePresenterMode() => IsPresenterMode = !IsPresenterMode;

    partial void OnIsPresenterModeChanged(bool value)
    {
        OnPropertyChanged(nameof(EffectiveZoom));
        OnPropertyChanged(nameof(ZoomText));
    }

    [RelayCommand]
    public void OpenSettings() => Factory.Show(Settings);

    /// <summary>The data source named in a document id ("console:{data source}:{tab}", "datasource:{data source}").</summary>
    private DataSource? DataSourceFor(string id) =>
        id.Split(':') is [_, var guid, ..] && Guid.TryParseExact(guid, "N", out var dataSourceId) ? _services.DataSources.Find(dataSourceId) : null;

    private DataSourceEditorViewModel Editor(DataSource? source, DataSource? template = null)
    {
        var editor = new DataSourceEditorViewModel(_services, source, template)
        {
            AskAppearance = Appearance.AskAsync,
            AskPath = AskPathAsync,
            AskText = (title, value) => Prompt.AskAsync(title, value),
            Confirm = Confirm.AskAsync,
            SaveFile = new LateFileDialogs(() => FileDialogs).SaveFileAsync,
        };
        editor.ManageTypesRequested += (_, _) => OpenConnectionTypes();
        editor.ManageProfilesRequested += (_, _) => OpenConnectionProfiles();
        editor.CopyRequested += (_, text) => CopyToClipboard(text);
        editor.Saved += (_, saved) => Factory.Explorer.Rebuild();
        return editor;
    }

    private QueryConsoleViewModel Console(DataSource source, string? id = null)
    {
        QueryConsoleViewModel? console = null;
        console = new(_services, source, () => DataSourceNodes().FirstOrDefault(n => n.Source.Id == source.Id)?.Model,
            id ?? $"{QueryConsoleViewModel.KindName}:{source.Id:N}:{Guid.NewGuid():N}")
        {
            MaxRows = AdvancedNumber("grid.maxRows", (int)Math.Min(int.MaxValue, _services.Settings.Current.Execution.MaxRows)),
            SaveFile = (title, name) => FileDialogs?.SaveFileAsync(title, name) ?? Task.FromResult<string?>(null),
            CopyImage = CopyImageToClipboard,
            RevealObject = RevealObject,
            FindDefinition = DefinitionInExplorerAsync,
            AskText = (title, text) => Prompt.AskAsync(title, text),
            Export = request => OpenExport(request),
            OpenResultTab = result => Factory.OpenDocument(new ResultDocumentViewModel(result, source.Name)),
            OpenNewQuery = sql => OpenConsole(console!.Source, sql),
            OpenGoto = (table, column, value) => _ = column is null
                ? OpenTableAtKey(console!.Source, table, value)
                : OpenTableFiltered(console!.Source, table, $"{console.Dialect.QuoteIfNeeded(column)} = {console.Dialect.Literal(value)}"),
            OpenFile = path => OpenFiles([path]),
            PickFile = async title => FileDialogs is { } dialogs && await dialogs.OpenFilesAsync(title, false).ConfigureAwait(true) is [var file, ..] ? file : null,
            OtherTexts = () => Factory.OpenDocuments.Where(d => !ReferenceEquals(d, console)).Select(d => d switch
            {
                QueryConsoleViewModel other => new CompareChoice(other.Title, () => other.Text),
                FileDocumentViewModel file => new CompareChoice(file.Title, () => file.Text),
                _ => null,
            }).OfType<CompareChoice>(),
        };
        console.HelpBrowserRequested += (_, _) => OpenServerHelp(console.Source);
        console.OpenTuningAdvisor = sql => OpenTuningAdvisor(console.Source, sql, console.CurrentDatabase);
        return console;
    }

    /// <summary>Opens (or brings forward) the audit log.</summary>
    public AuditLogViewModel OpenAuditLog() => (AuditLogViewModel)Factory.OpenDocument(new AuditLogViewModel(_services));

    /// <summary>The data sources' nodes anywhere in the explorer, folders included.</summary>
    private IEnumerable<DataSourceNode> DataSourceNodes() => Factory.Explorer.Roots.SelectMany(Flatten).OfType<DataSourceNode>();

    private static IEnumerable<ExplorerNode> Flatten(ExplorerNode node)
    {
        yield return node;
        foreach (var descendant in node.Children.SelectMany(child => Flatten(child)))
        {
            yield return descendant;
        }
    }

    /// <summary>Opens the editor of a new data source that starts from <paramref name="template"/>.</summary>
    public DataSourceEditorViewModel OpenNewDataSource(DataSource template) => (DataSourceEditorViewModel)Factory.OpenDocument(Editor(null, template));

    /// <summary>Lists databases found in <paramref name="where"/>, to add as data sources.</summary>
    public FoundDatabasesViewModel ShowFound(string where, IReadOnlyList<FoundDatabase> found) =>
        (FoundDatabasesViewModel)Factory.OpenDocument(new FoundDatabasesViewModel(_services, where, found));

    /// <summary>Opens (or brings forward) the cloud explorer.</summary>
    public CloudExplorerViewModel OpenCloudExplorer() => (CloudExplorerViewModel)Factory.OpenDocument(CloudExplorer());

    private CloudExplorerViewModel CloudExplorer() => new(_services)
    {
        AskCode = async (purpose, _) => await Prompt.AskAsync(purpose, string.Empty).ConfigureAwait(true),
    };

    /// <summary>Opens (or brings forward) the tunnel explorer.</summary>
    public TunnelsViewModel OpenTunnels() => (TunnelsViewModel)Factory.OpenDocument(new TunnelsViewModel(_services));

    /// <summary>Opens (or brings forward) "Data sources and drivers".</summary>
    public DataSourcesManagerViewModel OpenDataSourcesManager() => (DataSourcesManagerViewModel)Factory.OpenDocument(Manager());

    private DataSourcesManagerViewModel Manager()
    {
        var manager = new DataSourcesManagerViewModel(_services, source => Editor(source));
        manager.NewFromTemplate += (_, source) => OpenNewDataSource(source);
        return manager;
    }

    /// <summary>Opens (or brings forward) the catalog of products to start a new connection from.</summary>
    public ConnectionCatalogViewModel OpenCatalog() => (ConnectionCatalogViewModel)Factory.OpenDocument(Catalog());

    private ConnectionCatalogViewModel Catalog()
    {
        var catalog = new ConnectionCatalogViewModel(_services);
        catalog.Chosen += (_, template) => OpenNewDataSource(template);
        return catalog;
    }

    /// <summary>Opens the editor of a data source (a new one when null).</summary>
    public DataSourceEditorViewModel OpenDataSourceEditor(DataSource? source) => (DataSourceEditorViewModel)Factory.OpenDocument(Editor(source));

    /// <summary>Opens a new query console on a data source, optionally with text that runs at once.</summary>
    public QueryConsoleViewModel OpenConsole(DataSource source, string? text = null, bool run = false)
    {
        var target = TargetFor(source);
        var console = target.Console(source);
        target.Factory.OpenDocument(console);
        if (text is not null)
        {
            console.Text = text;
            if (run)
            {
                _ = console.RunScriptAsync();
            }
        }

        return console;
    }

    private TableEditorViewModel TableEditor(DataSource source, Sdk.Editing.TableRef table, string? id = null) =>
        Wire(new TableEditorViewModel(_services, source, table, () => DataSourceNodeOf(source)?.Model, id));

    private DataSourceNode? DataSourceNodeOf(DataSource source)
    {
        foreach (var root in Factory.Explorer.Roots)
        {
            foreach (var node in Flatten(root))
            {
                if (node is DataSourceNode found && found.Source.Id == source.Id)
                {
                    return found;
                }
            }
        }

        return null;
    }

    private static bool IsTableLike(ObjectNode node) =>
        node.Model.Kind is Sdk.Metadata.ObjectKind.Table or Sdk.Metadata.ObjectKind.View or Sdk.Metadata.ObjectKind.MaterializedView or Sdk.Metadata.ObjectKind.ForeignTable;

    /// <summary>Opens the data editor of a table or view.</summary>
    public TableEditorViewModel OpenTable(DataSource source, Sdk.Editing.TableRef table)
    {
        var target = TargetFor(source);
        return (TableEditorViewModel)target.Factory.OpenDocument(target.TableEditor(source, table));
    }

    /// <summary>With preview tabs on (Settings › Tabs), a table or view the explorer selects opens in the preview tab.</summary>
    public void PreviewObject(ExplorerNode? node)
    {
        if (_services.Settings.Current.Tabs.PreviewTabs && node is ObjectNode { IsVirtual: false } table && IsTableLike(table))
        {
            var target = TargetFor(table.EffectiveSource);
            target.Factory.OpenPreview(target.TableEditor(table.EffectiveSource, new Sdk.Editing.TableRef(table.Model.Ancestor(Sdk.Metadata.ObjectKind.Schema)?.Name, table.Model.Name)));
        }
    }

    /// <summary>Opens an explorer object: tables and views open in the data editor.</summary>
    public void OpenObject(ObjectNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (IsTableLike(node))
        {
            OpenTable(node.EffectiveSource, new Sdk.Editing.TableRef(node.Model.Ancestor(Sdk.Metadata.ObjectKind.Schema)?.Name, node.Model.Name));
        }
    }

    /// <summary>"Select first rows": a new console with the first rows of the table or view by name (TOP on SQL Server, LIMIT elsewhere), run at once.</summary>
    public void SelectTop(ObjectNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (IsTableLike(node))
        {
            var dialect = _services.Drivers.Get(node.Source.Source.DriverId).Dialect;
            var name = SqlNames.For(node.Source.Source, dialect, node.Model.SchemaName, node.Model.Name);
            var columns = node.Model.ChildrenOf(Sdk.Metadata.ObjectKind.Column).Select(c => dialect.QuoteIfNeeded(c.Name)).ToList();
            OpenConsole(node.EffectiveSource, ObjectSql.FirstRows(name, _services.Settings.Current.DataEditor.SelectTopRows, dialect, columns.Count == 0 ? "*" : string.Join(", ", columns)) + ";", run: true);
        }
    }

    /// <summary>"Edit first rows": the table in the data editor, one page of the configured number of rows.</summary>
    public void EditTop(ObjectNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (IsTableLike(node))
        {
            var editor = OpenTable(node.EffectiveSource, new Sdk.Editing.TableRef(node.Model.SchemaName, node.Model.Name));
            editor.PageSize = _services.Settings.Current.DataEditor.EditTopRows;
        }
    }

    /// <summary>"Query in console": a new console with SELECT * of the table, run at once.</summary>
    public void QueryObject(ObjectNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (IsTableLike(node))
        {
            var dialect = _services.Drivers.Get(node.Source.Source.DriverId).Dialect;
            var name = SqlNames.For(node.Source.Source, dialect, node.Model.Ancestor(Sdk.Metadata.ObjectKind.Schema)?.Name, node.Model.Name);
            OpenConsole(node.EffectiveSource, $"SELECT * FROM {name};", run: true);
        }
    }

    /// <summary>Asks whether to trust an SSH host key seen for the first time. SSH.NET asks from a worker thread, which waits for the answer.</summary>
    private bool TrustHostKey(string host, string fingerprint)
    {
        if (Dispatcher.UIThread.CheckAccess())
        {
            return false; // cannot wait for the user on the UI thread; the connection fails with a clear message
        }

        var message = string.Format(System.Globalization.CultureInfo.CurrentCulture, Loc.Instance["DataSource.TrustHost"], host, fingerprint);
        return Dispatcher.UIThread.InvokeAsync(() => Confirm.AskAsync(Loc.Instance["DataSource.Ssh"], message)).GetAwaiter().GetResult();
    }

    /// <summary>Asks whether a shell command not trusted yet may run; yes also trusts it from now on.</summary>
    private async Task<bool> ConfirmCommandAsync(string command, CancellationToken cancellationToken) =>
        await Dispatcher.UIThread.InvokeAsync(() => Confirm.AskAsync(Loc.Instance["Trust.CommandTitle"], Loc.Instance.Format("Trust.Command", command))).ConfigureAwait(true);

    /// <summary>Encrypted data sources (Settings → Passwords) are opened with their password when the window starts.</summary>
    public async Task UnlockDataSourcesAsync()
    {
        while (_services.DataSources.IsLocked)
        {
            if (await Prompt.AskSecretAsync(Loc.Instance["DataSources.Unlock"], canSave: false).ConfigureAwait(true) is not { } answer)
            {
                _services.Notifications.Post(Loc.Instance["DataSources.LockedTitle"], Loc.Instance["DataSources.Locked"], NotificationSeverity.Warning, "datasources",
                    [new(Loc.Instance["DataSources.UnlockAction"], () => _ = UnlockDataSourcesAsync())]);
                return;
            }

            if (!_services.DataSources.Unlock(answer.Text))
            {
                _services.Notifications.Post(Loc.Instance["DataSources.LockedTitle"], Loc.Instance["DataSources.WrongPassword"], NotificationSeverity.Error, "datasources");
            }
        }
    }

    private async Task<string?> AskPinAsync(string source, CancellationToken cancellationToken)
    {
        var answer = await Dispatcher.UIThread.InvokeAsync(() => Prompt.AskSecretAsync(Loc.Instance.Format("Pin.Ask", source), canSave: false)).ConfigureAwait(true);
        return answer?.Text;
    }

    private async Task<PasswordAnswer?> AskPasswordAsync(PasswordRequest request, CancellationToken cancellationToken)
    {
        var title = string.Format(System.Globalization.CultureInfo.CurrentCulture, Loc.Instance["DataSource.PasswordFor"], request.User ?? string.Empty, request.Source.Name);
        var answer = await Dispatcher.UIThread.InvokeAsync(() => Prompt.AskSecretAsync(title, request.CanSave)).ConfigureAwait(true);
        return answer is { } given ? new PasswordAnswer(given.Text, given.Save) : null;
    }

    [RelayCommand]
    public void ShowWelcome() => Factory.Show(Factory.Welcome);

    [RelayCommand]
    public void ShowTool(string toolId)
    {
        if (IsFocusMode)
        {
            IsFocusMode = false;
        }

        var tool = Factory.AllDockables().Concat(Factory.Root.HiddenDockables!).First(d => d.Id == toolId);
        Factory.Show(tool);
        if (toolId == "notifications")
        {
            _services.Notifications.MarkAllRead();
            UnreadCount = 0;
        }
    }

    [RelayCommand]
    public void OpenPalette(PaletteMode mode) => Palette.Open(mode);

    /// <summary>Runs a registered command by id (menus and toolbar buttons use this).</summary>
    [RelayCommand]
    public void RunCommand(string commandId) => _services.Commands.TryExecute(commandId);

    public void RequestFullScreen() => FullScreenRequested?.Invoke(this, EventArgs.Empty);

    public void RequestExit()
    {
        if (Windows is not null)
        {
            Windows.ExitAll();
        }
        else
        {
            ExitRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Closes only this window (the last one also ends the application).</summary>
    public void RequestClose() => ExitRequested?.Invoke(this, EventArgs.Empty);

    public void RequestMenu()
    {
        _menuBarRequested = true;
        OnPropertyChanged(nameof(ShowMenuBar));
        MenuRequested?.Invoke(this, EventArgs.Empty);
    }

    public void RequestContextMenu() => ContextMenuRequested?.Invoke(this, EventArgs.Empty);

    public void CopyToClipboard(string text) => ClipboardRequested?.Invoke(this, text);

    /// <summary>Raised to put an image (PNG bytes) on the clipboard.</summary>
    public event EventHandler<byte[]>? ImageClipboardRequested;

    /// <summary>Puts an image (PNG bytes) on the clipboard.</summary>
    public Task CopyImageToClipboard(byte[] png)
    {
        ImageClipboardRequested?.Invoke(this, png);
        return Task.CompletedTask;
    }

    /// <summary>Opens another main window on the same settings and workspace.</summary>
    public void NewWindow() => Windows?.Open();

    // ---- Quick lists ------------------------------------------------------------------------

    /// <summary>Opens the only quick list directly, or a chooser of all of them, or settings when there are none.</summary>
    public void OpenQuickLists()
    {
        var lists = _services.Settings.Current.QuickLists;
        if (lists.Count == 1)
        {
            RunQuickList(lists[0].Name);
            return;
        }

        if (lists.Count == 0)
        {
            Settings.Open("keymap");
            _services.Notifications.Post(Loc.Instance["Cmd.QuickList"], Loc.Instance["QuickList.None"], NotificationSeverity.Info, "quickList");
            return;
        }

        Palette.OpenQuickList(Loc.Instance["Cmd.QuickList"], [.. lists.Select((l, i) =>
            new SearchResult(SearchResultKind.Action, l.Name, Loc.Instance.Format("QuickList.Count", l.CommandIds.Count), 0, () => RunQuickList(l.Name)))]);
    }

    /// <summary>Shows the actions of a quick list as a numbered popup.</summary>
    public void RunQuickList(string name)
    {
        if (_services.Settings.Current.QuickLists.FirstOrDefault(q => q.Name == name) is not { } list)
        {
            return;
        }

        var keymap = _services.Keymap;
        var items = list.CommandIds
            .Select(id => _services.Commands.Find(id))
            .OfType<Dude.Core.Commands.CommandDefinition>()
            .Select(c => new SearchResult(SearchResultKind.Action, c.Title, c.Category, 0, () => _services.Commands.TryExecute(c.Id))
            {
                Shortcut = keymap.GesturesFor(c.Id).FirstOrDefault(),
            })
            .ToList();
        Palette.OpenQuickList(name, items);
    }

    // ---- Files and tabs ---------------------------------------------------------------------

    /// <summary>Asks for a file path (with ~ and $VAR expansion and completion), or lets the user browse.</summary>
    public void PromptOpenFile()
    {
        Prompt.BrowseRequested -= OnBrowse;
        Prompt.BrowseRequested += OnBrowse;
        Prompt.Open(Loc.Instance["Cmd.OpenFile"], _services.Workspaces.Current?.Directory is { } dir ? dir + Path.DirectorySeparatorChar : "~/",
            text => OpenFiles([Dude.Core.Platform.PathInput.Expand(text, _services.Platform)]), CompletePath, canBrowse: true);
    }

    private void OnBrowse(object? sender, EventArgs e)
    {
        Prompt.Cancel();
        _ = BrowseFilesAsync();
    }

    /// <summary>Lets the user pick files with the native picker and opens them.</summary>
    public async Task BrowseFilesAsync()
    {
        if (FileDialogs is { } dialogs)
        {
            OpenFiles(await dialogs.OpenFilesAsync(Loc.Instance["Cmd.OpenFile"], multiple: true).ConfigureAwait(true));
        }
    }

    /// <summary>Folder entries that start with what was typed (after ~ and variable expansion).</summary>
    public IEnumerable<string> CompletePath(string text)
    {
        var expanded = Dude.Core.Platform.PathInput.Expand(text, _services.Platform);
        var dir = expanded.EndsWith(Path.DirectorySeparatorChar) || expanded.EndsWith(Path.AltDirectorySeparatorChar)
            ? expanded
            : Path.GetDirectoryName(expanded);
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
        {
            return [];
        }

        var prefix = Path.GetFileName(expanded);
        try
        {
            return Directory.EnumerateFileSystemEntries(dir)
                .Where(e => Path.GetFileName(e).StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                .Order(StringComparer.OrdinalIgnoreCase)
                .Select(e => Directory.Exists(e) ? e + Path.DirectorySeparatorChar : e)
                .Take(50)
                .ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>The editor a file opens in when Settings or its extension chooses one: a table for CSV, the XML editor for XML.</summary>
    private Dude.Core.Settings.FileEditorKind? EditorFor(string path) =>
        Dude.Core.Settings.FileAssociations.For(_services.Settings.Current.Text.FileAssociations, path)
        ?? (CsvTableViewModel.Handles(path) ? Dude.Core.Settings.FileEditorKind.Table : XmlEditorViewModel.Handles(path) ? Dude.Core.Settings.FileEditorKind.Xml : null);

    /// <summary>
    /// Opens dropped or chosen paths: a folder becomes the workspace, a theme file is imported, a settings
    /// export can be imported from Settings, and any other file opens in a text tab.
    /// </summary>
    public void OpenFiles(IEnumerable<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        foreach (var path in paths)
        {
            if (Directory.Exists(path))
            {
                OpenWorkspaceFolder(path);
            }
            else if (path.EndsWith(Dude.Core.Appearance.ThemeLibrary.Extension, StringComparison.OrdinalIgnoreCase))
            {
                Settings.ImportTheme(path);
                Settings.Open("appearance");
            }
            else if (File.Exists(path) && path.EndsWith(Dude.Tools.Modeling.ModelFile.Extension, StringComparison.OrdinalIgnoreCase))
            {
                OpenModel(path);
            }
            else if (File.Exists(path) && OpenSqlServerFile(path))
            {
                // a SQL project, a comparison or a publish profile opened in its tool
            }
            else if (File.Exists(path) && EditorFor(path) == Dude.Core.Settings.FileEditorKind.Table)
            {
                TargetFor(null).Factory.OpenDocument(new CsvTableViewModel(Path.GetFullPath(path)));
            }
            else if (File.Exists(path) && EditorFor(path) == Dude.Core.Settings.FileEditorKind.Xml)
            {
                TargetFor(null).Factory.OpenDocument(Wire(new XmlEditorViewModel(Path.GetFullPath(path))));
            }
            else if (File.Exists(path))
            {
                var file = WithTarget(new FileDocumentViewModel($"file-{Guid.NewGuid():N}", Path.GetFullPath(path), _services.Settings.Current.Text));
                RememberScript(file.Path!);
                if (TargetFor(null).Factory.OpenDocument(file) == file && file.FrontMatter.Run && file.Target.IsAttached)
                {
                    file.Target.Run(); // the file's header asks to run it when it opens
                }
            }
            else
            {
                _services.Notifications.Post(Loc.Instance["Cmd.OpenFile"], Loc.Instance.Format("File.NotFound", path), NotificationSeverity.Warning, "files");
            }
        }
    }

    public void PromptRenameTab()
    {
        if (Factory.ActiveDocument is { } doc)
        {
            Prompt.Open(Loc.Instance["Cmd.RenameTab"], doc.CustomTitle ?? doc.DefaultTitle, title => Factory.RenameTab(title, doc));
        }
    }

    // ---- Session ----------------------------------------------------------------------------

    public WindowSession CaptureSession() => Factory.CaptureSession();

    public void RestoreSession(WindowSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        var creator = Factory.DocumentCreator;
        Factory.DocumentCreator = (kind, id) => kind == FileDocumentViewModel.KindName
            && session.Documents.First(d => d.Id == id).State.GetValueOrDefault("path") is { } path && File.Exists(path)
                ? WithTarget(new FileDocumentViewModel(id, path, _services.Settings.Current.Text))
                : creator?.Invoke(kind, id);
        Factory.RestoreSession(session);
        Factory.DocumentCreator = creator;
    }

    /// <summary>Lets the user pick a folder with the native picker and opens it as the workspace.</summary>
    public async Task RequestOpenWorkspaceAsync()
    {
        if (FileDialogs is { } dialogs && await dialogs.OpenFolderAsync(Loc.Instance["Cmd.OpenWorkspace"]).ConfigureAwait(true) is { } folder)
        {
            OpenWorkspaceFolder(folder);
        }
    }

    /// <summary>Opens (or creates, when <paramref name="create"/> is set) a workspace in <paramref name="folder"/>.</summary>
    public void OpenWorkspaceFolder(string folder, bool create = false)
    {
        try
        {
            var workspace = create || !File.Exists(Path.Combine(folder, Dude.Core.Workspaces.Workspace.FileName))
                ? _services.Workspaces.Create(folder, Path.GetFileName(Path.TrimEndingDirectorySeparator(folder)))
                : _services.Workspaces.Open(folder);
            if (_services.Workspaces.TrustOf(workspace.Directory) == Dude.Core.Workspaces.TrustDecision.Untrusted)
            {
                _services.Notifications.Post(Loc.Instance["Workspace.UntrustedTitle"], Loc.Instance.Format("Workspace.UntrustedBody", workspace.Name), NotificationSeverity.Warning, "workspace",
                    [new(Loc.Instance["Workspace.Trust"], () => _services.Workspaces.Trust(workspace.Directory))]);
            }

            OnPropertyChanged(nameof(WorkspaceName));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _services.Notifications.Post(Loc.Instance["Workspace.OpenFailed"], ex.Message, NotificationSeverity.Error, "workspace");
        }
    }

    // ---- New and saved files -----------------------------------------------------------------

    /// <summary>Opens a new file tab with a text in it (a plan's XML, to read or save).</summary>
    public FileDocumentViewModel OpenText(string text)
    {
        var file = NewFile();
        file.Text = text;
        return file;
    }

    /// <summary>Opens a new, empty file tab (written in the default encoding when saved).</summary>
    public FileDocumentViewModel NewFile() =>
        (FileDocumentViewModel)Factory.OpenDocument(WithTarget(new FileDocumentViewModel($"file-{Guid.NewGuid():N}", null, _services.Settings.Current.Text)));

    /// <summary>Lets a file tab attach to a data source and run there.</summary>
    private FileDocumentViewModel WithTarget(FileDocumentViewModel file)
    {
        file.Target.Attach(() => _services.DataSources.All, (source, text, run, folder) =>
        {
            var (database, schema) = BookmarkLocation(file, source);
            var console = OpenConsole(source);
            if (database is not null)
            {
                console.SourceChanged(source with { Database = database }); // new, not connected yet: it connects to the header's database
            }

            console.StartSchema = schema;
            console.BaseDirectory = folder ?? string.Empty;
            console.Text = text;
            if (run)
            {
                _ = console.RunScriptAsync();
            }
        }, () => (file.FullText, file.Path));
        _services.DataSources.Changed += (_, _) => file.Target.Refresh();
        PrepareFile(file);
        return file;
    }

    /// <summary>Before a tab closes: a console's open transaction is committed or rolled back, a file's changes saved or dropped.</summary>
    private async Task<bool> ConfirmCloseAsync(DudeDocument document)
    {
        Factory.SetActiveDockable(document);
        if (document is QueryConsoleViewModel console)
        {
            var choice = await Choice.AskAsync(Loc.Instance["Explorer.OpenTransaction"], Loc.Instance.Format("Console.OpenTransactionClose", console.Title),
                [Loc.Instance["Console.Commit"], Loc.Instance["Console.Rollback"], Loc.Instance["Common.Cancel"]]).ConfigureAwait(true);
            if (choice is not (0 or 1))
            {
                return false;
            }

            await (choice == 0 ? console.CommitAsync() : console.RollbackAsync()).ConfigureAwait(true);
            return !console.InTransaction;
        }

        var file = (FileDocumentViewModel)document;
        var answer = await Choice.AskAsync(Loc.Instance["File.SaveChanges"], Loc.Instance.Format("File.SaveChangesBody", file.Title),
            [Loc.Instance["File.Save"], Loc.Instance["File.DontSave"], Loc.Instance["Common.Cancel"]]).ConfigureAwait(true);
        if (answer == 0)
        {
            await SaveFileAsync().ConfigureAwait(true);
            return !file.IsModified;
        }

        return answer == 1;
    }

    /// <summary>Saves the active file tab; a new file asks where to save it.</summary>
    public async Task SaveFileAsync()
    {
        if (Factory.ActiveDocument is ModelDocumentViewModel model)
        {
            model.Save(); // a data model saves to its model file
            return;
        }

        if (Factory.ActiveDocument is not FileDocumentViewModel file)
        {
            return;
        }

        if (file.Path is null)
        {
            await SaveFileAsAsync().ConfigureAwait(true);
        }
        else if (file.Save())
        {
            StatusText = Loc.Instance.Format("File.Saved", file.Path);
        }
    }

    /// <summary>Saves the active file tab under a name the user picks.</summary>
    public async Task SaveFileAsAsync()
    {
        if (Factory.ActiveDocument is FileDocumentViewModel file && FileDialogs is { } dialogs
            && await dialogs.SaveFileAsync(Loc.Instance["Cmd.SaveFileAs"], file.Path is null ? file.DefaultTitle + ".sql" : Path.GetFileName(file.Path)).ConfigureAwait(true) is { } path
            && file.SaveAs(path))
        {
            RememberScript(file.Path!);
            StatusText = Loc.Instance.Format("File.Saved", file.Path!);
        }
    }

    // ---- Diagnostics ---------------------------------------------------------------------------

    /// <summary>Copies the system information (version, OS, .NET, folders) for a bug report.</summary>
    public void CopySystemInfo()
    {
        CopyToClipboard(Dude.Core.Diagnostics.DiagnosticsTools.SystemInfo(_services.Paths, _services.Version));
        _services.Notifications.Post(Loc.Instance["Cmd.CopySystemInfo"], Loc.Instance["Diagnostics.Copied"], NotificationSeverity.Success, "diagnostics");
    }

    /// <summary>Opens today's log file in a tab.</summary>
    public void OpenLogFile() => OpenFiles([_services.Logs.CurrentFile]);

    // ---- Search Everywhere: what this window shows ------------------------------------------

    /// <summary>Shows the explorer with the data source selected.</summary>
    public void RevealDataSource(DataSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        Factory.Show(Factory.Explorer);
        Factory.Explorer.Selected = DataSourceNodeOf(source);
    }

    /// <summary>Selects a database object of a data source in the explorer (its schema, when given, must match); false when it is not loaded there.</summary>
    /// <summary>
    /// The DDL of an object the explorer has loaded (found by name as in <see cref="RevealObject"/>), opened in a tab unless
    /// only peeked at; null when it is not there or the server gives no DDL.
    /// </summary>
    internal async Task<string?> DefinitionInExplorerAsync(DataSource source, string? schema, string name, bool peek)
    {
        var node = DataSourceNodeOf(source);
        var found = node?.Model is { } model
            ? Descendants(model).FirstOrDefault(o => !NotSearched.Contains(o.Kind) && string.Equals(o.Name, name, StringComparison.OrdinalIgnoreCase)
                && (schema is null || string.Equals(o.Ancestor(Sdk.Metadata.ObjectKind.Schema)?.Name, schema, StringComparison.OrdinalIgnoreCase)))
            : null;
        var ddl = found is null ? null : await Factory.Explorer.DdlOf(new ObjectNode(node!, null, found)).ConfigureAwait(true);
        if (ddl is not null && !peek)
        {
            Factory.OpenDocument(Definition(source, found!.Name, ddl));
        }

        return ddl;
    }

    public bool RevealObject(DataSource source, string? schema, string name)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (DataSourceNodeOf(source) is not { Model: { } model } node)
        {
            return false;
        }

        var found = Descendants(model).FirstOrDefault(o => !NotSearched.Contains(o.Kind) && string.Equals(o.Name, name, StringComparison.OrdinalIgnoreCase)
            && (schema is null || string.Equals(o.Ancestor(Sdk.Metadata.ObjectKind.Schema)?.Name, schema, StringComparison.OrdinalIgnoreCase)));
        if (found is null)
        {
            return false;
        }

        OpenFound(node, found);
        return true;
    }

    /// <summary>
    /// Files for Search Everywhere: those open in this window, those closed from it, and the scripts of the workspace
    /// that are not open yet (by name), each with its first lines as preview.
    /// </summary>
    public IEnumerable<SearchItem> FileItems()
    {
        var open = Factory.OpenDocuments.OfType<FileDocumentViewModel>().Where(f => f.Path is not null).ToList();
        var closed = Factory.ClosedTabs.OfType<FileDocumentViewModel>().Where(f => f.Path is not null && open.All(o => o.Path != f.Path));
        var listed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in open.Concat(closed).DistinctBy(f => f.Path))
        {
            listed.Add(file.Path!);
            yield return new SearchItem(Path.GetFileName(file.Path!), file.Path!, () =>
            {
                if (Factory.OpenDocuments.Contains(file))
                {
                    Factory.Show(file);
                }
                else
                {
                    OpenFiles([file.Path!]);
                }
            })
            { Preview = () => FirstLines(file.Path!) };
        }

        foreach (var script in WorkspaceScripts().Where(listed.Add))
        {
            yield return new SearchItem(Path.GetFileName(script), Path.GetRelativePath(_services.Workspaces.Current!.Directory, script), () => OpenFiles([script]))
            {
                Preview = () => FirstLines(script),
            };
        }
    }

    /// <summary>The SQL scripts of the current workspace (at most 500).</summary>
    private IEnumerable<string> WorkspaceScripts() =>
        _services.Workspaces.Current is { } workspace
            ? Directory.EnumerateFiles(workspace.Directory, "*.sql", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }).Order(StringComparer.Ordinal).Take(500)
            : [];

    /// <summary>The first lines of a text file, for a preview; null when it cannot be read.</summary>
    private static string? FirstLines(string path)
    {
        try
        {
            return string.Join(Environment.NewLine, File.ReadLines(path).Take(30));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static readonly HashSet<Sdk.Metadata.ObjectKind> NotSearched =
    [
        Sdk.Metadata.ObjectKind.DataSource, Sdk.Metadata.ObjectKind.Database, Sdk.Metadata.ObjectKind.Column, Sdk.Metadata.ObjectKind.Index,
        Sdk.Metadata.ObjectKind.PrimaryKey, Sdk.Metadata.ObjectKind.ForeignKey, Sdk.Metadata.ObjectKind.UniqueKey,
        Sdk.Metadata.ObjectKind.CheckConstraint, Sdk.Metadata.ObjectKind.ExclusionConstraint,
    ];

    /// <summary>Database objects already loaded in the explorer, for Search Everywhere.</summary>
    public IEnumerable<SearchItem> DatabaseObjectItems()
    {
        foreach (var node in DataSourceNodes().Where(n => n.Model is not null).ToList())
        {
            foreach (var model in Descendants(node.Model!).Where(o => !NotSearched.Contains(o.Kind)))
            {
                var schema = model.Ancestor(Sdk.Metadata.ObjectKind.Schema)?.Name;
                var detail = string.Join(" · ", new[] { model.Kind.ToString(), schema, node.Source.Name }.OfType<string>());
                yield return new SearchItem(model.Name, detail, () => OpenFound(node, model))
                {
                    Keywords = schema is null ? [] : [$"{schema}.{model.Name}"],
                    Preview = () => ObjectPreview(model, detail),
                };
            }
        }
    }

    /// <summary>What a database object preview shows: kind and place, comment, size, and its columns with their types.</summary>
    internal static string ObjectPreview(Sdk.Metadata.DbObject model, string detail) =>
        string.Join(Environment.NewLine, new[]
        {
            $"{model.Name} ({detail})", model.Comment, model.RowEstimate is { } rows ? Loc.Instance.Format("Explorer.Rows", rows) : null,
        }.OfType<string>().Concat(model.Children.Where(c => c.Kind == Sdk.Metadata.ObjectKind.Column).Select(c => $"  {c.Name}  {c.Column?.DataType}")));

    private static IEnumerable<Sdk.Metadata.DbObject> Descendants(Sdk.Metadata.DbObject model) => model.Children.SelectMany(c => Descendants(c).Prepend(c));

    /// <summary>A found table or view opens in the data editor; anything else is selected in the explorer.</summary>
    internal void OpenFound(DataSourceNode source, Sdk.Metadata.DbObject model)
    {
        if (model.Kind is Sdk.Metadata.ObjectKind.Table or Sdk.Metadata.ObjectKind.View or Sdk.Metadata.ObjectKind.MaterializedView or Sdk.Metadata.ObjectKind.ForeignTable)
        {
            OpenTable(source.Source, new Sdk.Editing.TableRef(model.Ancestor(Sdk.Metadata.ObjectKind.Schema)?.Name, model.Name));
            return;
        }

        Factory.Show(Factory.Explorer);
        Factory.Explorer.Selected = Flatten(source).OfType<ObjectNode>().FirstOrDefault(n => n.Model == model) ?? (ExplorerNode)source;
    }

    internal void DismissToast(ToastViewModel toast) => Toasts.Remove(toast);

    private void OnPosted(Notification notification, bool showToast)
    {
        UnreadCount = _services.Notifications.UnreadCount;
        if (!showToast)
        {
            return;
        }

        var toast = new ToastViewModel(notification, DismissToast);
        Toasts.Add(toast);
        if (_services.Notifications.AutoCloseAfter(notification) is { } delay)
        {
            DispatcherTimer.RunOnce(() => DismissToast(toast), delay);
        }
    }

    private void OnCommandExecuted(CommandDefinition command)
    {
        if (!IsPresenterMode && !_services.Settings.Current.Presentation.ShowActionOverlay)
        {
            return;
        }

        var gesture = _services.Keymap.GesturesFor(command.Id).FirstOrDefault();
        ActionOverlay = gesture is null ? command.Title : $"{command.Title}  ·  {gesture}";
        DispatcherTimer.RunOnce(() => ActionOverlay = null, TimeSpan.FromSeconds(2.5));
    }

    /// <summary>The window commands act on: the active one of the application's windows, or this one when it stands alone.</summary>
    internal MainWindowViewModel ActiveWindow() => Windows is { } windows ? windows.Active : this;
}

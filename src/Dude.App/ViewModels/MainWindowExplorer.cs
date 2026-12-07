using Dude.App.Localization;
using Dude.Core.Connections;

namespace Dude.App.ViewModels;

/// <summary>The main window's side of the explorer: clipboard, DDL tabs, monitors and the properties panel.</summary>
public sealed partial class MainWindowViewModel
{
    private void WireExplorer()
    {
        var explorer = Factory.Explorer;
        explorer.CopyRequested += (_, text) => CopyToClipboard(text);
        explorer.DefinitionRequested += (_, request) =>
        {
            var document = Definition(request.Source, request.Title, request.Text);
            document.Fetch = request.Fetch;
            Factory.OpenDocument(document);
        };
        explorer.MonitorRequested += (_, request) => OpenMonitor(request.Source, request.Kind);
        explorer.RunInConsoleRequested += (_, request) => OpenConsole(request.Source, request.Sql, run: true);
        explorer.InsertNameRequested += (_, request) =>
        {
            if (!InsertIntoConsole(request.Source, request.Name))
            {
                OpenConsole(request.Source, request.Name);
            }
        };
        explorer.FindObjectsRequested += (_, _) => Factory.OpenDocument(FindObjects());
        explorer.DetailsRequested += (_, _) =>
        {
            var details = (ExplorerDetailsViewModel)Factory.OpenDocument(Details()); // the open details pane (the only tabs with its key) or this one
            _ = details.SyncCommand.ExecuteAsync(null);
        };
        explorer.FindInDataRequested += (_, request) => Factory.OpenDocument(FindInData(request.Source.Source, request.Schema, request.Table));
        explorer.SchemaScopeRequested += (_, source) => Factory.OpenDocument(new SchemaScopeViewModel(_services, explorer, source));
        explorer.AdminRequested += (_, request) => OpenAdmin(request.Kind, request.Node);
        explorer.PolicyActionRequested += (_, request) => OpenPolicy(request);
        explorer.PolicyGroupRequested += (_, request) => Factory.OpenDocument(new PolicyGroupEvaluationViewModel(_services, request));
        explorer.ManageFiltersRequested += (_, _) => Factory.OpenDocument(FilterSets());
        WireFiles();
        explorer.DdlGeneratorRequested += (_, document) =>
        {
            document.OpenConsole = (source, sql) => OpenConsole(source, sql);
            document.InsertIntoConsole = InsertIntoConsole;
            document.Copy = CopyToClipboard;
            document.PickFile = request => FileDialogs is { } dialogs ? dialogs.SaveFileAsync(request.Title, request.SuggestedName) : Task.FromResult<string?>(null);
            document.PickFolder = title => FileDialogs is { } dialogs ? dialogs.OpenFolderAsync(title) : Task.FromResult<string?>(null);
            Factory.OpenDocument(document);
        };
        explorer.MsDiagramRequested += async (_, request) => await OpenDatabaseDiagramAsync(request.Target, request.Tables).ConfigureAwait(true);
        explorer.MsScriptsRequested += (_, document) =>
        {
            document.OpenConsole = (source, sql) => OpenConsole(source, sql);
            document.Copy = CopyToClipboard;
            document.PickFile = request => FileDialogs is { } dialogs ? dialogs.SaveFileAsync(request.Title, request.SuggestedName) : Task.FromResult<string?>(null);
            document.PickFolder = title => FileDialogs is { } dialogs ? dialogs.OpenFolderAsync(title) : Task.FromResult<string?>(null);
            Factory.OpenDocument(Admin(document));
        };
        explorer.GenerateSqlRequested += (_, document) =>
        {
            document.OpenConsole = (source, sql) => OpenConsole(source, sql);
            document.InsertIntoConsole = InsertIntoConsole;
            document.Copy = CopyToClipboard;
            document.PickFile = request => FileDialogs is { } dialogs ? dialogs.SaveFileAsync(request.Title, request.SuggestedName) : Task.FromResult<string?>(null);
            Factory.OpenDocument(document);
        };
        explorer.SchemaCompareRequested += (_, request) => Factory.OpenDocument(new SchemaCompareViewModel(_services, request.Source, request.Schema)
        {
            Copy = CopyToClipboard,
            SaveFile = (title, name) => FileDialogs?.SaveFileAsync(title, name) ?? Task.FromResult<string?>(null),
            OpenConsole = (source, sql) => OpenConsole(source, sql),
            Left = { PickFile = PickModelOrScript },
            Right = { PickFile = PickModelOrScript },
        });
        explorer.CliRequested += (_, request) =>
            ((CliConsoleViewModel)Factory.OpenDocument(new CliConsoleViewModel(_services, request.Source.WithActiveVariant(), program: request.Program) { AskText = (title, text) => Prompt.AskAsync(title, text) })).Start();
        Factory.DocumentClosed += (_, document) => (document as CliConsoleViewModel)?.Dispose();
        explorer.VirtualRulesRequested += (_, node) => Factory.OpenDocument(new VirtualRulesViewModel(_services, explorer, node));
        explorer.Choose = Choice.AskAsync;
        explorer.FoundRequested += (_, found) => ShowFound(found.Where, found.Found);
        explorer.OpenFilesRequested += (_, files) => OpenFiles(files);
        explorer.CatalogRequested += (_, _) => OpenCatalog();
        explorer.NewWindowRequested += (_, source) => OpenInNewWindow(source);
        explorer.AskSecret = async title => (await Prompt.AskSecretAsync(title, canSave: false).ConfigureAwait(true))?.Text;
        explorer.SelectedNodeChanged += (_, node) => Factory.Properties.ShowNode(node, explorer.SelectedReference);
        explorer.SelectedNodeChanged += (_, node) => PreviewObject(node);
        Factory.ActiveChanged += (_, _) =>
        {
            MarkOpenObjects();
            if (explorer.FollowActiveTab)
            {
                LocateActiveTab();
            }
        };
        explorer.LocateActiveRequested += (_, _) => LocateActiveTab();
        Factory.DocumentClosed += (_, _) => MarkOpenObjects();
    }

    /// <summary>The Files tool window: prompts, opening files and tabs, workspaces and windows.</summary>
    private void WireFiles()
    {
        var files = Factory.Files;
        Factory.Explorer.Files = files;
        files.AskText = (title, text) => Prompt.AskAsync(title, text);
        files.Confirm = Confirm.AskAsync;
        files.OpenFileRequested += (_, path) => OpenFiles([path]);
        files.DocumentRequested += (_, document) => Factory.OpenDocument(document);
        files.WorkspaceRequested += (_, request) => OpenWorkspaceFolder(request.Folder, request.Create);
        files.NewWindowRequested += (_, _) => NewWindow();
        files.QueryFilesOptionChanged += (_, _) => Factory.Explorer.ApplyOptions();
        files.PickImport = async folder => FileDialogs is not { } dialogs ? []
            : folder ? (await dialogs.OpenFolderAsync(Localization.Loc.Instance["Files.ImportFolder"]).ConfigureAwait(true) is { } chosen ? [chosen] : [])
            : await dialogs.OpenFilesAsync(Localization.Loc.Instance["Files.ImportFiles"], multiple: true).ConfigureAwait(true);
        files.Import = (source, paths) => ImportSqlFiles(source, paths);
        files.ExportFiles = ExportScriptsAsync;
        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(WorkspaceName))
            {
                files.Rebuild();
            }
        };
    }

    /// <summary>Inserts text at the caret of the data source's most recently used console and shows it; false when none is open.</summary>
    internal bool InsertIntoConsole(DataSource source, string text)
    {
        if (Factory.RecentlyUsed.OfType<QueryConsoleViewModel>().FirstOrDefault(c => c.Source.Id == source.Id) is not { } console)
        {
            return false;
        }

        var caret = Math.Clamp(console.Caret, 0, console.Text.Length);
        console.Text = console.Text.Insert(caret, text);
        console.Caret = caret + text.Length;
        Factory.OpenDocument(console);
        return true;
    }

    /// <summary>Selects the active table tab's table in the explorer.</summary>
    private void LocateActiveTab()
    {
        if (Factory.ActiveDocument is TableEditorViewModel table)
        {
            Factory.Explorer.LocateTable(table.Source.Id, table.Table.Schema, table.Table.Name);
        }
    }

    /// <summary>Tells the explorer which tables are open in tabs (shown in bold).</summary>
    private void MarkOpenObjects() =>
        Factory.Explorer.SetOpenObjects(Factory.OpenDocuments.OfType<TableEditorViewModel>().Select(t => (t.Source.Id, t.Table.Schema, t.Table.Name)));

    /// <summary>Opens a new main window with a console on <paramref name="source"/>.</summary>
    public void OpenInNewWindow(DataSource source)
    {
        if (Windows is { } windows)
        {
            ViewModelOf(windows.Open()).OpenConsole(source); // every main window has its view model
        }
    }

    private DefinitionDocumentViewModel Definition(DataSource source, string name, string text, string? id = null)
    {
        var document = new DefinitionDocumentViewModel(_services, source, name, text, id);
        document.CopyRequested += (_, ddl) => CopyToClipboard(ddl);
        document.ConsoleRequested += (_, ddl) => OpenConsole(document.Source, ddl);
        return document;
    }

    private SessionsDocumentViewModel Sessions(DataSource source, string? id = null) =>
        new(_services, source, id) { Confirm = Confirm.AskAsync };

    /// <summary>Opens (or brings forward) the sessions or the dashboard of a data source's server.</summary>
    public MonitorDocument OpenMonitor(DataSource source, MonitorKind kind)
    {
        ArgumentNullException.ThrowIfNull(source);
        MonitorDocument document = kind == MonitorKind.Sessions ? Sessions(source) : new ServerDashboardViewModel(_services, source);
        return (MonitorDocument)Factory.OpenDocument(document);
    }

    private FindObjectsViewModel FindObjects(string? id = null) => new(Factory.Explorer, id);

    /// <summary>The details pane: one per window.</summary>
    private ExplorerDetailsViewModel Details(string? id = null) => new(Factory.Explorer, id);

    private FilterSetsViewModel FilterSets(string? id = null) => new(Factory.Explorer, id) { AskName = (title, text) => Prompt.AskAsync(title, text) };

    private FindInDataViewModel FindInData(DataSource source, string? schema = null, string? table = null, string? id = null)
    {
        var document = new FindInDataViewModel(_services, source, () => DataSourceNodeOf(source)?.Model, schema, table, id) { Server = () => DataSourceNodeOf(source)?.Server };
        document.OpenRequested += async (_, match) =>
        {
            var editor = OpenTable(document.Source, new Sdk.Editing.TableRef(match.Schema, match.Table));
            editor.Where = match.Where;
            await editor.ApplyFilterAsync().ConfigureAwait(true);
        };
        return document;
    }

    private T Admin<T>(T document)
        where T : AdminDocument
    {
        document.Confirm = Confirm.AskAsync;
        return document;
    }

    private RolesViewModel Roles(DataSource source, string? id = null) =>
        Admin(new RolesViewModel(_services, source, id) { AskName = (title, text) => Prompt.AskAsync(title, text) });

    private PrivilegesViewModel Privileges(DataSource source, string kind, IReadOnlyList<string> path, string? id = null) => Admin(new PrivilegesViewModel(_services, source, kind, path, id));

    private ColumnUsagesViewModel Usages(DataSource source, IReadOnlyList<string> path, string? id = null) =>
        Admin(new ColumnUsagesViewModel(_services, source, path, DataSourceNodeOf(source)?.Model, id));

    private ServerVariablesViewModel Variables(DataSource source, string? id = null)
    {
        var document = new ServerVariablesViewModel(_services, source, id) { AskName = (title, text) => Prompt.AskAsync(title, text), Confirm = Confirm.AskAsync };
        document.CopyRequested += (_, text) => CopyToClipboard(text);
        return document;
    }

    private MySqlServerControlViewModel ServerControl(DataSource source, string? id = null) =>
        new(_services, source, id) { AskName = (title, text) => Prompt.AskAsync(title, text), Confirm = Confirm.AskAsync };

    private MySqlUsersViewModel Accounts(DataSource source, string? id = null)
    {
        var document = Admin(new MySqlUsersViewModel(_services, source, id)
        {
            AskName = (title, text) => Prompt.AskAsync(title, text),
            AskSecret = async title => (await Prompt.AskSecretAsync(title, canSave: false).ConfigureAwait(true))?.Text,
        });
        document.CopyRequested += (_, text) => CopyToClipboard(text);
        return document;
    }

    private MySqlReportsViewModel Reports(DataSource source, string? id = null)
    {
        var document = Admin(new MySqlReportsViewModel(_services, source, id)
        {
            SaveFile = (title, name) => FileDialogs?.SaveFileAsync(title, name) ?? Task.FromResult<string?>(null),
            PickFile = async title => FileDialogs is { } dialogs && await dialogs.OpenFilesAsync(title, false).ConfigureAwait(true) is [var file, ..] ? file : null,
        });
        document.CopyRequested += (_, text) => CopyToClipboard(text);
        return document;
    }

    private MySqlInspectorViewModel Inspector(DataSource source, string schema, string? table, string? id = null)
    {
        var document = Admin(new MySqlInspectorViewModel(_services, source, schema, table, id)
        {
            FindTable = (s, t) => DataSourceNodeOf(source)?.Model?.Descendants().FirstOrDefault(o => o.Kind == Sdk.Metadata.ObjectKind.Table && o.Name == t && o.SchemaName == s),
        });
        document.DesignRequested += (_, request) => Factory.OpenDocument(DesignDocument(request));
        document.TableRequested += (_, table) => Factory.OpenDocument(Inspector(source, schema, table));
        return document;
    }

    private async Task<string?> PickModelOrScript() =>
        FileDialogs is { } dialogs && await dialogs.OpenFilesAsync(Loc.Instance["SchemaCompare.Browse"], false).ConfigureAwait(true) is [var file, ..] ? file : null;

    /// <summary>
    /// The administration tabs by kind, each made from the window, the data source and the node it was asked from. A
    /// table rather than a switch: a string switch this long dispatches on hashes, whose collision branches never run.
    /// </summary>
    private static readonly Dictionary<string, Func<MainWindowViewModel, DataSource, ExplorerNode, DudeDocument>> AdminTabs = new(StringComparer.Ordinal)
    {
        ["roles"] = (vm, source, _) => vm.Roles(source),
        ["health"] = (vm, source, _) => vm.Admin(new HealthViewModel(vm._services, source)),
        ["grants"] = (vm, source, node) => node switch
        {
            ObjectNode o => vm.Privileges(o.EffectiveSource, o.Model.Kind.ToString(), o.Model.Path),
            _ => vm.Privileges(source, "Database", [((DatabaseNode)node).Info.Name]),
        },
        [ServerStatusViewModel.KindName] = (vm, source, _) => new ServerStatusViewModel(vm._services, source),
        [ServerVariablesViewModel.KindName] = (vm, source, _) => vm.Variables(source),
        [PerformanceDashboardViewModel.KindName] = (vm, source, _) => new PerformanceDashboardViewModel(vm._services, source),
        [MySqlUsersViewModel.KindName] = (vm, source, _) => vm.Accounts(source),
        [MySqlReportsViewModel.KindName] = (vm, source, _) => vm.Reports(source),
        [MySqlInspectorViewModel.KindName] = (vm, source, node) => vm.Inspector(source, ((ObjectNode)node).Model.SchemaName!, // a database or a table in one
            ((ObjectNode)node).Model.Kind == Sdk.Metadata.ObjectKind.Schema ? null : ((ObjectNode)node).Model.Name),
        [ShapefileImportViewModel.KindName] = (vm, source, node) => vm.Admin(new ShapefileImportViewModel(vm._services, source, ((ObjectNode)node).Model.SchemaName!,
            ((ObjectNode)node).Model.Kind == Sdk.Metadata.ObjectKind.Schema ? null : ((ObjectNode)node).Model.Name)
        {
            PickFile = async title => vm.FileDialogs is { } dialogs && await dialogs.OpenFilesAsync(title, false).ConfigureAwait(true) is [var file, ..] ? file : null,
        }),
        [MySqlServerControlViewModel.KindName] = (vm, source, _) => vm.ServerControl(source),
        [MySqlPerformanceSetupViewModel.KindName] = (vm, source, _) => vm.Admin(new MySqlPerformanceSetupViewModel(vm._services, source)),
        [MySqlMaintenanceViewModel.KindName] = (vm, source, node) => vm.Admin(new MySqlMaintenanceViewModel(vm._services, source, node switch
        {
            DatabaseNode d => d.Info.Name,
            ObjectNode o => o.Model.Path.FirstOrDefault(),
            _ => null,
        })
        { AskText = (title, text) => vm.Prompt.AskAsync(title, text) }),
        [EnterpriseBackupViewModel.KindName] = (vm, source, _) => vm.EnterpriseBackup(source),
        [EnterpriseRestoreViewModel.KindName] = (vm, source, _) => vm.EnterpriseRestore(source),
        [EnterpriseBackupHistoryViewModel.KindName] = (vm, source, _) => vm.BackupHistory(source),
        [MySqlAuditViewModel.KindName] = (vm, source, _) => vm.Audit(source),
        [MySqlFirewallViewModel.KindName] = (vm, source, _) => vm.Firewall(source),
        ["usages"] = (vm, _, node) => vm.Usages(((ObjectNode)node).EffectiveSource, ((ObjectNode)node).Model.Path),
    };

    /// <summary>Opens the administration tab the explorer asked for (the node's objects for a kind it does not know).</summary>
    public DudeDocument OpenAdmin(string kind, ExplorerNode node)
    {
        ArgumentNullException.ThrowIfNull(kind);
        ArgumentNullException.ThrowIfNull(node);
        var explorer = Factory.Explorer;
        var source = explorer.SelectedSource?.Source ?? node switch
        {
            ObjectNode o => o.Source.Source,
            DatabaseNode d => d.Source.Source,
            _ => ((DataSourceNode)node).Source,
        };
        var document = kind == "health" && source.DriverId == SqlServerTools.DriverId
            ? SqlServerDocument(AssessmentViewModel.KindName, source)! // SQL Server's health checks
            : AdminTabs.TryGetValue(kind, out var open) ? open(this, source, node)
            : kind.StartsWith("mssql", StringComparison.Ordinal) ? SqlServerTool(kind, source, node)
            : SqlServerDocument(kind, source) ?? ObjectListViewModel.For(node);
        return Factory.OpenDocument(document);
    }
}

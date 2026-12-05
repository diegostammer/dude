using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Dude.App.ViewModels;
using Dude.App.Views;

namespace Dude.App;

/// <summary>Maps view models to views without reflection (trim-safe).</summary>
public sealed class ViewLocator : IDataTemplate
{
    private static readonly Dictionary<Type, Func<Control>> Views = new()
    {
        [typeof(WelcomeDocumentViewModel)] = () => new WelcomeView(),
        [typeof(SettingsDocumentViewModel)] = () => new SettingsView(),
        [typeof(ExplorerToolViewModel)] = () => new ExplorerToolView(),
        [typeof(NotificationsToolViewModel)] = () => new NotificationsToolView(),
        [typeof(LogToolViewModel)] = () => new LogToolView(),
        [typeof(TasksToolViewModel)] = () => new TasksToolView(),
        [typeof(PropertiesToolViewModel)] = () => new PropertiesToolView(),
        [typeof(FileDocumentViewModel)] = () => new FileDocumentView(),
        [typeof(DataSourceEditorViewModel)] = () => new DataSourceEditorView(),
        [typeof(QueryConsoleViewModel)] = () => new QueryConsoleView(),
        [typeof(TableEditorViewModel)] = () => new TableEditorView(),
        [typeof(ConnectionTypesViewModel)] = () => new ConnectionTypesView(),
        [typeof(ConnectionProfilesViewModel)] = () => new ConnectionProfilesView(),
        [typeof(ConnectionCatalogViewModel)] = () => new ConnectionCatalogView(),
        [typeof(FoundDatabasesViewModel)] = () => new FoundDatabasesView(),
        [typeof(TunnelsViewModel)] = () => new TunnelsView(),
        [typeof(CloudExplorerViewModel)] = () => new CloudExplorerView(),
        [typeof(DataSourcesManagerViewModel)] = () => new DataSourcesManagerView(),
        [typeof(DefinitionDocumentViewModel)] = () => new DefinitionView(),
        [typeof(SessionsDocumentViewModel)] = () => new SessionsView(),
        [typeof(ServerDashboardViewModel)] = () => new ServerDashboardView(),
        [typeof(QueryLogDocumentViewModel)] = () => new QueryLogView(),
        [typeof(ExportViewModel)] = () => new ExportView(),
        [typeof(CsvTableViewModel)] = () => new CsvTableView(),
        [typeof(GeoMapViewModel)] = () => new GeoMapView(),
        [typeof(ImportViewModel)] = () => new ImportView(),
        [typeof(CompareDataViewModel)] = () => new CompareDataView(),
        [typeof(FindObjectsViewModel)] = () => new FindObjectsView(),
        [typeof(FindInDataViewModel)] = () => new FindInDataView(),
        [typeof(SchemaScopeViewModel)] = () => new SchemaScopeView(),
        [typeof(RolesViewModel)] = () => new RolesView(),
        [typeof(ServerStatusViewModel)] = () => new ServerStatusView(),
        [typeof(ServerVariablesViewModel)] = () => new ServerVariablesView(),
        [typeof(PerformanceDashboardViewModel)] = () => new PerformanceDashboardView(),
        [typeof(MySqlUsersViewModel)] = () => new MySqlUsersView(),
        [typeof(MySqlReportsViewModel)] = () => new MySqlReportsView(),
        [typeof(SqlAgentViewModel)] = () => new SqlAgentView(),
        [typeof(SqlPlanViewModel)] = () => new SqlPlanView(),
        [typeof(ActivityMonitorViewModel)] = () => new ActivityMonitorView(),
        [typeof(MySqlInspectorViewModel)] = () => new MySqlInspectorView(),
        [typeof(SchemaCompareViewModel)] = () => new SchemaCompareView(),
        [typeof(SqlProjectsToolViewModel)] = () => new SqlProjectsToolView(),
        [typeof(SqlProjectPropertiesViewModel)] = () => new SqlProjectPropertiesView(),
        [typeof(SqlPublishViewModel)] = () => new SqlPublishView(),
        [typeof(SqlDacViewModel)] = () => new SqlDacView(),
        [typeof(SqlTableDesignViewModel)] = () => new SqlTableDesignView(),
        [typeof(ShapefileImportViewModel)] = () => new ShapefileImportView(),
        [typeof(MySqlMaintenanceViewModel)] = () => new MySqlMaintenanceView(),
        [typeof(MySqlPerformanceSetupViewModel)] = () => new MySqlPerformanceSetupView(),
        [typeof(MySqlServerControlViewModel)] = () => new MySqlServerControlView(),
        [typeof(PrivilegesViewModel)] = () => new PrivilegesView(),
        [typeof(HealthViewModel)] = () => new HealthView(),
        [typeof(ObjectListViewModel)] = () => new ObjectListView(),
        [typeof(ColumnUsagesViewModel)] = () => new ColumnUsagesView(),
        [typeof(FilterSetsViewModel)] = () => new FilterSetsView(),
        [typeof(VirtualRulesViewModel)] = () => new VirtualRulesView(),
        [typeof(FilesToolViewModel)] = () => new FilesToolView(),
        [typeof(FindInFilesViewModel)] = () => new FindInFilesView(),
        [typeof(ServerHelpViewModel)] = () => new ServerHelpView(),
        [typeof(ImageDocumentViewModel)] = () => new ImageDocumentView(),
        [typeof(FileScopesViewModel)] = () => new FileScopesView(),
        [typeof(CliConsoleViewModel)] = () => new CliConsoleView(),
        [typeof(GenerateSqlViewModel)] = () => new GenerateSqlView(),
        [typeof(DdlGeneratorViewModel)] = () => new DdlGeneratorView(),
        [typeof(HistoryToolViewModel)] = () => new HistoryToolView(),
        [typeof(AuditLogViewModel)] = () => new AuditLogView(),
        [typeof(ServicesToolViewModel)] = () => new ServicesToolView(),
        [typeof(ResultDocumentViewModel)] = () => new ResultDocumentView(),
        [typeof(TodoToolViewModel)] = () => new TodoToolView(),
        [typeof(TerminalToolViewModel)] = () => new TerminalToolView(),
        [typeof(DatabaseOutputToolViewModel)] = () => new DatabaseOutputToolView(),
        [typeof(BackupDocumentViewModel)] = () => new BackupView(),
        [typeof(RestoreDocumentViewModel)] = () => new RestoreView(),
        [typeof(DesignDocumentViewModel)] = () => new DesignView(),
        [typeof(ConnectionDiagnosticsViewModel)] = () => new ConnectionDiagnosticsView(),
        [typeof(DockerDatabaseViewModel)] = () => new DockerDatabaseView(),
        [typeof(TransferDocumentViewModel)] = () => new TransferView(),
        [typeof(DebuggerDocumentViewModel)] = () => new DebuggerView(),
        [typeof(ModelDocumentViewModel)] = () => new ModelView(),
        [typeof(TableDesignDocumentViewModel)] = () => new TableDesignDocumentView(),
    };

    public Control? Build(object? param) =>
        param is not null && Views.TryGetValue(param.GetType(), out var create) ? create() : null;

    public bool Match(object? data) => data is not null && Views.ContainsKey(data.GetType());
}

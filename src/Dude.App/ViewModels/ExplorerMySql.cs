using CommunityToolkit.Mvvm.Input;

namespace Dude.App.ViewModels;

/// <summary>The explorer's MySQL and MariaDB administration entries.</summary>
public sealed partial class ExplorerToolViewModel
{
    /// <summary>The selection is in a MySQL or MariaDB data source.</summary>
    public bool IsMySqlSource => SelectedSource?.Source.DriverId == "mysql";

    /// <summary>The PostgreSQL-shaped administration entries (roles, health checks, VACUUM) apply.</summary>
    public bool IsNotMySqlSource => IsSourceSelected && !IsMySqlSource;

    private void RequestMySqlAdmin(string kind)
    {
        if (IsMySqlSource)
        {
            AdminRequested?.Invoke(this, (kind, Selected!)); // a MySQL source is selected, so a node is
        }
    }

    [RelayCommand]
    public void OpenServerStatus() => RequestMySqlAdmin(ServerStatusViewModel.KindName);

    [RelayCommand]
    public void OpenServerVariables() => RequestMySqlAdmin(ServerVariablesViewModel.KindName);

    [RelayCommand]
    public void OpenAccounts() => RequestMySqlAdmin(MySqlUsersViewModel.KindName);

    [RelayCommand]
    public void OpenPerformance() => RequestMySqlAdmin(PerformanceDashboardViewModel.KindName);

    [RelayCommand]
    public void OpenReports() => RequestMySqlAdmin(MySqlReportsViewModel.KindName);

    [RelayCommand]
    public void OpenTableMaintenance() => RequestMySqlAdmin(MySqlMaintenanceViewModel.KindName);

    [RelayCommand]
    public void OpenPerformanceSetup() => RequestMySqlAdmin(MySqlPerformanceSetupViewModel.KindName);

    [RelayCommand]
    public void OpenServerControl() => RequestMySqlAdmin(MySqlServerControlViewModel.KindName);

    [RelayCommand]
    public void OpenEnterpriseBackup() => RequestMySqlAdmin(EnterpriseBackupViewModel.KindName);

    [RelayCommand]
    public void OpenEnterpriseRestore() => RequestMySqlAdmin(EnterpriseRestoreViewModel.KindName);

    [RelayCommand]
    public void OpenBackupHistory() => RequestMySqlAdmin(EnterpriseBackupHistoryViewModel.KindName);

    [RelayCommand]
    public void OpenAuditInspector() => RequestMySqlAdmin(MySqlAuditViewModel.KindName);

    [RelayCommand]
    public void OpenFirewall() => RequestMySqlAdmin(MySqlFirewallViewModel.KindName);

    /// <summary>A schema of an engine that writes model scripts is selected: it can be compared with another.</summary>
    public bool CanCompareSchemas => Selected is ObjectNode { Model.Kind: Sdk.Metadata.ObjectKind.Schema } node && Services.Drivers.Get(node.Source.Source.DriverId).ModelSql is not null;

    /// <summary>Raised to compare the selected schema with another.</summary>
    public event EventHandler<(Core.Connections.DataSource Source, string Schema)>? SchemaCompareRequested;

    [RelayCommand]
    public void CompareSchemas() => SchemaCompareRequested?.Invoke(this, (((ObjectNode)Selected!).EffectiveSource, ((ObjectNode)Selected!).Model.Name));

    /// <summary>A MySQL database or table is selected: a shapefile can be loaded into it.</summary>
    public bool CanImportShapefile => CanInspect;

    [RelayCommand]
    public void ImportShapefile() => RequestMySqlAdmin(ShapefileImportViewModel.KindName);

    /// <summary>A MySQL database or table is selected: its inspector can open.</summary>
    public bool CanInspect => IsMySqlSource && Selected is ObjectNode { Model.Kind: Sdk.Metadata.ObjectKind.Schema or Sdk.Metadata.ObjectKind.Table };

    /// <summary>Opens the schema inspector of the selected database, or the table inspector of the selected table.</summary>
    [RelayCommand]
    public void OpenInspector() => RequestMySqlAdmin(MySqlInspectorViewModel.KindName);
}

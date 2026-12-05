using CommunityToolkit.Mvvm.Input;

namespace Dude.App.ViewModels;

/// <summary>The explorer's SQL Server administration entries.</summary>
public sealed partial class ExplorerToolViewModel
{
    /// <summary>The selection is in a SQL Server data source.</summary>
    public bool IsSqlServerSource => SelectedSource?.Source.DriverId == SqlServerTools.DriverId;

    private void RequestSqlServerTool(string kind)
    {
        if (IsSqlServerSource)
        {
            AdminRequested?.Invoke(this, (kind, Selected!)); // a SQL Server source is selected, so a node is
        }
    }

    /// <summary>Opens the administration tab: logins for a server, users for a database.</summary>
    [RelayCommand]
    public void OpenSqlServerAdmin() => RequestSqlServerTool(MsAdminViewModel.KindName);

    [RelayCommand]
    public void OpenSqlServerLogs() => RequestSqlServerTool(MsLogViewModel.KindName);

    /// <summary>Opens a native backup of the selected database (or the first user database).</summary>
    [RelayCommand]
    public void OpenSqlServerBackup() => RequestSqlServerTool(MsBackupViewModel.KindName);

    [RelayCommand]
    public void OpenSqlServerRestore() => RequestSqlServerTool(MsRestoreViewModel.KindName);
}

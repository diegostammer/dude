using CommunityToolkit.Mvvm.Input;

namespace Dude.App.ViewModels;

/// <summary>The explorer's SQL Server tools.</summary>
public sealed partial class ExplorerToolViewModel
{
    /// <summary>The selection is in a SQL Server data source.</summary>
    public bool IsSqlServerSource => SelectedSource?.Source.DriverId == SqlServerTools.DriverId;

    /// <summary>Opens a SQL Server tool (its kind) for the selected data source.</summary>
    [RelayCommand]
    public void OpenSqlServerTool(string kind)
    {
        if (IsSqlServerSource)
        {
            AdminRequested?.Invoke(this, (kind, Selected!)); // a SQL Server source is selected, so a node is
        }
    }
}

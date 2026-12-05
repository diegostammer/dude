using CommunityToolkit.Mvvm.Input;
using Dude.Sdk.Metadata;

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

    /// <summary>Raised to open the scripting tab of a SQL Server database.</summary>
    public event EventHandler<MsScriptsViewModel>? MsScriptsRequested;

    /// <summary>
    /// Opens the scripting tab of the selected database's objects: a database offers all of them ticked; a schema or
    /// objects offer the whole database with those ticked.
    /// </summary>
    [RelayCommand]
    public void GenerateSqlServerScripts()
    {
        var (source, database, name, model, chosen) = Selected switch
        {
            DatabaseNode { Model: { } loaded } db when IsSqlServerSource => (db.Source, db.Database, db.Info.Name, loaded, Array.Empty<ObjectNode>()),
            ObjectNode node when IsSqlServerSource => (node.Source, node.Database, node.Database ?? node.Source.Source.Database, Root(node.Model), [.. SelectedObjects.SelectMany(Expanded)]),
            _ => default((DataSourceNode, string?, string?, DbObject, ObjectNode[])),
        };
        if (model is null || name is null)
        {
            return;
        }

        var objects = model.ChildrenOf(ObjectKind.Schema).SelectMany(schema => Expanded(new ObjectNode(source, database, schema))).ToList();
        var target = source.Source with { Database = name };
        MsScriptsRequested?.Invoke(this, new MsScriptsViewModel(Services, target, name, objects, chosen, DdlOf));
    }

    private static DbObject Root(DbObject model) => model.Parent is { } parent ? Root(parent) : model;
}

using CommunityToolkit.Mvvm.Input;
using Dude.Core.Connections;
using Dude.Sdk.Metadata;

namespace Dude.App.ViewModels;

/// <summary>The explorer's SQL Server tools and administration entries.</summary>
public sealed partial class ExplorerToolViewModel
{
    /// <summary>The selection is in a SQL Server data source.</summary>
    public bool IsSqlServerSource => SelectedSource?.Source.DriverId == SqlServerTools.DriverId;

    /// <summary>The selection is a SQL Server object that others can depend on (tables, views, routines, types, synonyms, sequences).</summary>
    public bool CanViewDependencies => Selected is ObjectNode { IsVirtual: false, Source.IsSqlServer: true } node
        && node.Model.Kind is ObjectKind.Table or ObjectKind.View or ObjectKind.Procedure or ObjectKind.Function or ObjectKind.Synonym or ObjectKind.Sequence or ObjectKind.Type;

    /// <summary>Opens the dependency tree of the selected SQL Server object.</summary>
    [RelayCommand]
    public void ViewDependencies() => OpenSqlServerTool(MsDependenciesViewModel.KindName);

    /// <summary>
    /// Before dropping a SQL Server object: the objects that depend on it, for the confirmation ("" when none, not SQL
    /// Server, or when they cannot be read: the note is a courtesy, so a failure to read it does not stop the drop).
    /// </summary>
    private async Task<string> DependentsNoteAsync(ObjectNode node)
    {
        if (!node.Source.IsSqlServer || node.Model.Ancestor(ObjectKind.Schema) is not { } schema)
        {
            return string.Empty;
        }

        IReadOnlyList<MsDependency> found;
        try
        {
            var connection = await MetadataConnectionAsync(node.Source.Source, node.Database).ConfigureAwait(true);
            found = await MsDependencies.ReadAsync(connection.Session, schema.Name, node.Model.Name, dependents: true).ConfigureAwait(true);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return string.Empty;
        }

        return found.Count == 0 ? string.Empty
            : Environment.NewLine + Environment.NewLine + Localization.Loc.Instance.Format("Explorer.DropDependents", string.Join(", ", found.Select(f => $"{f.Label} ({f.Kind})")));
    }

    /// <summary>Opens a SQL Server tool (its kind) for the selected data source.</summary>
    [RelayCommand]
    public void OpenSqlServerTool(string kind)
    {
        if (IsSqlServerSource)
        {
            AdminRequested?.Invoke(this, (kind, Selected!)); // a SQL Server source is selected, so a node is
        }
    }

    /// <summary>Opens the administration tab: logins for a server, users for a database.</summary>
    [RelayCommand]
    public void OpenSqlServerAdmin() => OpenSqlServerTool(MsAdminViewModel.KindName);

    /// <summary>Closes the idle pooled connections of the SQL Server driver (sessions with the pooling property on).</summary>
    [RelayCommand]
    public void ClearConnectionPools()
    {
        if (IsSqlServerSource)
        {
            Services.Drivers.Get(SqlServerTools.DriverId).ClearPools();
            Services.Notifications.Post(Localization.Loc.Instance["Explorer.ClearPools"], Localization.Loc.Instance["Explorer.PoolsCleared"], Core.Notifications.NotificationSeverity.Info, "connections");
        }
    }

    [RelayCommand]
    public void OpenSqlServerLogs() => OpenSqlServerTool(MsLogViewModel.KindName);

    /// <summary>Opens a native backup of the selected database (or the first user database).</summary>
    [RelayCommand]
    public void OpenSqlServerBackup() => OpenSqlServerTool(MsBackupViewModel.KindName);

    [RelayCommand]
    public void OpenSqlServerRestore() => OpenSqlServerTool(MsRestoreViewModel.KindName);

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

    /// <summary>Asks for the database diagram of a SQL Server database with the tables to show.</summary>
    public event EventHandler<(DataSource Target, IReadOnlyList<string> Tables)>? MsDiagramRequested;

    /// <summary>
    /// Opens the database diagram of the selected database (with all its tables) or of the selected tables' database (with
    /// those tables).
    /// </summary>
    [RelayCommand]
    public void OpenSqlServerDiagram()
    {
        var (source, database, tables) = Selected switch
        {
            DatabaseNode { Model: { } model } db when IsSqlServerSource => (db.Source, db.Info.Name,
                (IReadOnlyList<string>)[.. model.Descendants().Where(o => o.Kind == ObjectKind.Table && !o.IsSystem).Select(o => $"{o.Ancestor(ObjectKind.Schema)?.Name}.{o.Name}")]),
            ObjectNode node when IsSqlServerSource => (node.Source, node.Database ?? node.Source.Source.Database,
                [.. SelectedObjects.Where(o => o.Model.Kind == ObjectKind.Table).Select(o => $"{o.Model.Ancestor(ObjectKind.Schema)?.Name}.{o.Model.Name}")]),
            _ => default((DataSourceNode, string?, IReadOnlyList<string>)),
        };
        if (database is not null)
        {
            MsDiagramRequested?.Invoke(this, (source.Source with { Database = database }, tables));
        }
    }
}

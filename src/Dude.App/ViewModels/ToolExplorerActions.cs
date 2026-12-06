using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.Core.Connections;
using Dude.Core.Notifications;
using Dude.Sdk.Design;
using Dude.Sdk.Metadata;
using Dude.Sdk.Sessions;

namespace Dude.App.ViewModels;

/// <summary>A tool the explorer opens on the selected data source, database or object (backup, restore, …).</summary>
public sealed record ToolRequest(string Tool, DataSource Source, string? Database, DbObject? Model);

/// <summary>A design form to open: the data source (with the database to work in) and the form.</summary>
public sealed record DesignRequest(DataSource Source, IObjectDesigner Designer, DesignForm Form);

/// <summary>The explorer's entries for the tools: backup and restore, object designer forms, actions and SQL templates.</summary>
public sealed partial class ExplorerToolViewModel
{
    public const string BackupTool = "backup";
    public const string RestoreTool = "restore";
    public const string DiagnoseTool = "diagnose";
    public const string DockerTool = "docker";
    public const string TransferTool = "transfer";

    /// <summary>Raised to open a tool on the selection.</summary>
    public event EventHandler<ToolRequest>? ToolRequested;

    /// <summary>The selection as a tool target: data source, database (null for the connected one) and object.</summary>
    private (DataSource Source, string? Database, DbObject? Model)? ToolTarget => Selected switch
    {
        DataSourceNode s => (s.Source, null, null),
        DatabaseNode d => (d.Source.Source, d.Database, d.Info),
        ObjectNode o => (o.Source.Source, o.Database, o.Model),
        _ => null,
    };

    /// <summary>A data source, database, schema or table is selected.</summary>
    public bool CanBackUp => Selected is DataSourceNode or DatabaseNode || Selected is ObjectNode { Model.Kind: ObjectKind.Schema or ObjectKind.Table };

    /// <summary>Raised to open the debugger on a routine (whose source is loaded).</summary>
    public event EventHandler<(DataSource Source, Sdk.Debugging.IRoutineDebugger Debugger, DbObject Routine)>? DebugRequested;

    /// <summary>Runs a function or procedure after asking for its arguments in a form; false when the driver cannot build calls.</summary>
    public Func<DataSource, DbObject, Task<bool>>? RunRoutineWithArguments { get; set; }

    /// <summary>A routine the driver can debug is selected.</summary>
    public bool CanDebug => Selected is ObjectNode node && Services.Drivers.Get(node.Source.Source.DriverId).Debugger?.CanDebug(node.Model) == true;

    /// <summary>Opens the debugger on the selected routine, loading its source first when the tree has none.</summary>
    [RelayCommand]
    public async Task DebugRoutine()
    {
        if (Selected is not ObjectNode node || Services.Drivers.Get(node.Source.Source.DriverId).Debugger?.CanDebug(node.Model) != true)
        {
            return;
        }

        var source = node.EffectiveSource; // the selection's data source with its database

        var model = node.Model;
        if (model.Source is null)
        {
            try
            {
                var inspector = (ISchemaInspector)(await MetadataConnectionAsync(node.Source.Source, node.Database).ConfigureAwait(true)).Session;
                model.Source = (await inspector.InspectObjectAsync(model).ConfigureAwait(true))?.Source;
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                Notify(Loc.Instance["Explorer.Debug"], e.Message, NotificationSeverity.Error);
                return;
            }
        }

        DebugRequested?.Invoke(this, (source, Services.Drivers.Get(source.DriverId).Debugger!, model));
    }

    /// <summary>A table is selected (its rows can be copied elsewhere).</summary>
    public bool CanCopyRows => Selected is ObjectNode { Model.Kind: ObjectKind.Table };

    /// <summary>Opens the tab that copies the selected table's rows into another table.</summary>
    [RelayCommand]
    public void CopyRows() => RequestTool(TransferTool);

    /// <summary>A data source or database is selected.</summary>
    public bool CanRestore => Selected is DataSourceNode or DatabaseNode;

    /// <summary>Tells the menu which tool entries apply to the new selection.</summary>
    internal void ToolSelectionChanged()
    {
        foreach (var name in new[]
        {
            nameof(CanBackUp), nameof(CanRestore), nameof(CanCopyRows), nameof(CanDebug), nameof(NewObjectChoices), nameof(CanCreateObject), nameof(CanEditObject), nameof(ObjectActionChoices),
            nameof(HasObjectActions), nameof(TemplateChoices), nameof(HasTemplates),
        })
        {
            OnPropertyChanged(name);
        }
    }

    /// <summary>Raised to open an object designer form.</summary>
    public event EventHandler<DesignRequest>? DesignRequested;

    /// <summary>Raised to open a console holding a SQL template.</summary>
    public event EventHandler<(DataSource Source, string Sql)>? TemplateRequested;

    /// <summary>The selected data source's object designer, or null.</summary>
    private IObjectDesigner? SelectedDesigner => ToolTarget is { } target ? Services.Drivers.Get(target.Source.DriverId).Designer : null;

    /// <summary>Where new objects go: the selected database, schema or table (the connected database for a data source).</summary>
    private DbObject? DesignContext => Selected switch
    {
        DataSourceNode s => s.Model,
        DatabaseNode d => d.Model ?? d.Info,
        ObjectNode o => o.Model,
        _ => null,
    };

    /// <summary>Kinds of objects that can be created in the selection, for the "New" sub-menu.</summary>
    public IReadOnlyList<MenuChoice> NewObjectChoices => SelectedDesigner is { } designer
        ? [.. designer.CreatableIn(DesignContext).Select(k => new MenuChoice(Loc.Instance["Design.Kind." + k], NewObjectCommand, k))]
        : [];

    public bool CanCreateObject => NewObjectChoices.Count > 0;

    /// <summary>The selected object has a form that changes it (functions and triggers load their source first).</summary>
    public bool CanEditObject => Selected is ObjectNode node && SelectedDesigner is { } designer
        && (LoadsSource(node) || designer.EditForm(node.Model) is not null);

    /// <summary>Objects whose form needs their text, read when the tree has not loaded it: functions and triggers (and on SQL Server views and procedures).</summary>
    internal static bool LoadsSource(ObjectNode node) =>
        node.Model.Kind is ObjectKind.Function or ObjectKind.Trigger || (node.Source.IsSqlServer && node.Model.Kind is ObjectKind.View or ObjectKind.Procedure);

    /// <summary>One-step actions on the selected object or database (refresh, detach, drop).</summary>
    public IReadOnlyList<MenuChoice> ObjectActionChoices => SelectedDesigner is { } designer && Selected is ObjectNode or DatabaseNode
        ? [.. designer.Actions(DesignContext!).Select(a => new MenuChoice(Loc.Instance["Design.Action." + a.Id], RunObjectActionCommand, a.Id))]
        : [];

    public bool HasObjectActions => ObjectActionChoices.Count > 0;

    /// <summary>SQL templates for the "SQL template" sub-menu.</summary>
    public IReadOnlyList<MenuChoice> TemplateChoices => SelectedDesigner is { } designer
        ? [.. designer.Templates(DesignContext).Select(t => new MenuChoice(Loc.Instance["Design.Template." + t.Id], InsertTemplateCommand, t.Id))]
        : [];

    public bool HasTemplates => TemplateChoices.Count > 0;

    /// <summary>The data source with the database the selection belongs to.</summary>
    private DataSource? DesignSource => ToolTarget is { } target ? target.Database is null ? target.Source : target.Source with { Database = target.Database } : null;

    /// <summary>Opens the form for a new object of <paramref name="kind"/> in the selection.</summary>
    [RelayCommand]
    public void NewObject(string? kind)
    {
        if (kind is not null && DesignSource is { } source && SelectedDesigner is { } designer)
        {
            DesignRequested?.Invoke(this, new DesignRequest(source, designer, designer.NewForm(kind, DesignContext)));
        }
    }

    /// <summary>Opens the form that changes the selected object, loading its source first when the tree has none.</summary>
    [RelayCommand]
    public async Task EditObject()
    {
        if (Selected is not ObjectNode node || SelectedDesigner is not { } designer)
        {
            return;
        }

        var source = node.EffectiveSource; // the selection's data source with its database
        var model = node.Model;
        if (model.Source is null && LoadsSource(node))
        {
            try
            {
                var inspector = (ISchemaInspector)(await MetadataConnectionAsync(node.Source.Source, node.Database).ConfigureAwait(true)).Session;
                var owner = model.Kind == ObjectKind.Trigger ? model.Parent! : model;
                var fresh = await inspector.InspectObjectAsync(owner).ConfigureAwait(true);
                model.Source = (model.Kind == ObjectKind.Trigger ? fresh?.Find(ObjectKind.Trigger, model.Name) : fresh)?.Source;
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                Notify(Loc.Instance["Explorer.EditObject"], e.Message, NotificationSeverity.Error);
                return;
            }
        }

        if (designer.EditForm(model) is { } form)
        {
            DesignRequested?.Invoke(this, new DesignRequest(source, designer, form));
        }
    }

    /// <summary>Key and index names in templates follow the name templates of Settings › Code style.</summary>
    private string WithGeneratedNames(string sql)
    {
        var style = Services.Settings.Current.CodeStyle;
        var table = DesignContext?.Kind is ObjectKind.Table or ObjectKind.View ? DesignContext.Name : "table_name";
        var schema = DesignContext?.Ancestor(ObjectKind.Schema)?.Name;
        string[] columns = ["column_name"];
        return sql
            .Replace("primary_key_name", Dude.Sql.Formatting.NameTemplates.Expand(style.PrimaryKeyName, table, columns, null, schema), StringComparison.Ordinal)
            .Replace("foreign_key_name", Dude.Sql.Formatting.NameTemplates.Expand(style.ForeignKeyName, table, columns, "referenced_table", schema), StringComparison.Ordinal)
            .Replace("unique_name", Dude.Sql.Formatting.NameTemplates.Expand(style.UniqueName, table, columns, null, schema), StringComparison.Ordinal)
            .Replace("index_name", Dude.Sql.Formatting.NameTemplates.Expand(style.IndexName, table, columns, null, schema), StringComparison.Ordinal);
    }

    /// <summary>Opens a console with a CREATE template for the selection.</summary>
    [RelayCommand]
    public void InsertTemplate(string? id)
    {
        if (SelectedDesigner is { } designer && DesignSource is { } source && designer.Templates(DesignContext).FirstOrDefault(t => t.Id == id) is { } template)
        {
            TemplateRequested?.Invoke(this, (source, WithGeneratedNames(template.Sql)));
        }
    }

    /// <summary>Runs a one-step action on the selected object (asking first when it destroys something), then reloads the data source.</summary>
    [RelayCommand]
    public async Task RunObjectAction(string? id)
    {
        if (DesignContext is not { } model || SelectedDesigner is not { } designer || designer.Actions(model).FirstOrDefault(a => a.Id == id) is not { } action
            || SelectedSource is not { } node)
        {
            return;
        }

        var title = Loc.Instance["Design.Action." + action.Id];
        if (action.Destructive && Confirm is not null && !await Confirm(title, Loc.Instance.Format("Design.Confirm", action.Sql)).ConfigureAwait(true))
        {
            return;
        }

        // A database is dropped from the data source's own database; anything else runs where it lives.
        var source = model.Kind == ObjectKind.Database ? node.Source : DesignSource!;
        try
        {
            await using var connection = await Services.Connections.OpenAsync(source, Services.DataSources).ConfigureAwait(true);
            await connection.Session.SetTransactionModeAsync(TransactionMode.Auto).ConfigureAwait(true);
            await foreach (var e in connection.Session.ExecuteAsync(action.Sql, new ExecutionOptions { MaxRows = 1 }).ConfigureAwait(true))
            {
                if (e is RequestCompleted { Error: { } error })
                {
                    throw new InvalidOperationException(error.Text);
                }
            }

            Notify(title, Loc.Instance.Format("Design.ActionDone", model.Name));
            await node.RefreshAsync().ConfigureAwait(true);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Notify(title, e.Message, NotificationSeverity.Error);
        }
    }

    private void RequestTool(string tool)
    {
        if (ToolTarget is { } target)
        {
            ToolRequested?.Invoke(this, new ToolRequest(tool, target.Source, target.Database, target.Model));
        }
    }

    /// <summary>Opens the backup tab for the selection (a schema or table comes checked).</summary>
    [RelayCommand]
    public void BackUp() => RequestTool(BackupTool);

    /// <summary>Opens the restore tab for the selected data source or database.</summary>
    [RelayCommand]
    public void Restore() => RequestTool(RestoreTool);

    /// <summary>Opens the tab that starts a PostgreSQL server in a Docker container.</summary>
    [RelayCommand]
    public void RunInDocker() => ToolRequested?.Invoke(this, new ToolRequest(DockerTool, new DataSource(), null, null));

    /// <summary>Tests the selected data source's connection and says what to check when it fails.</summary>
    [RelayCommand]
    public void Diagnose() => RequestTool(DiagnoseTool);
}

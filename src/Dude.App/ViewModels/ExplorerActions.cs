using System.IO.Compression;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.Core.Connections;
using Dude.Core.Notifications;
using Dude.Sdk.Metadata;

namespace Dude.App.ViewModels;

/// <summary>DDL shown in a read-only tab: the data source it came from, a title and the text.</summary>
public sealed record DefinitionRequest(DataSource Source, string Title, string Text)
{
    /// <summary>Reads the DDL from the server again (the tab's "Reload").</summary>
    public Func<Task<string?>>? Fetch { get; init; }
}

/// <summary>Which live monitor of a server to open.</summary>
public enum MonitorKind
{
    /// <summary>Sessions with their blocking chains, and locks.</summary>
    Sessions,

    /// <summary>Counters and charts of the server.</summary>
    Dashboard,
}

/// <summary>A file the explorer asks for (export or import of data sources).</summary>
public sealed record FileRequest(string Title, bool Save, string SuggestedName);

/// <summary>A choice in a sub-menu (a connection type for the selected data sources).</summary>
public sealed record MenuChoice(string Title, System.Windows.Input.ICommand Command, string Parameter);

/// <summary>Object actions (DDL, refresh one object, copy names) and data source actions (bulk edit, export, favourites, monitors).</summary>
public sealed partial class ExplorerToolViewModel
{
    /// <summary>A schema name no server has, to load only database- and server-level objects.</summary>
    private const string NoSchema = "\u0001dude-no-schema";

    /// <summary>Kinds that live inside a table or foreign server: refreshing one refreshes its owner.</summary>
    private static readonly HashSet<ObjectKind> SubObjects =
    [
        ObjectKind.Column, ObjectKind.Index, ObjectKind.PrimaryKey, ObjectKind.ForeignKey, ObjectKind.UniqueKey, ObjectKind.CheckConstraint,
        ObjectKind.ExclusionConstraint, ObjectKind.Trigger, ObjectKind.Rule, ObjectKind.Policy, ObjectKind.UserMapping,
    ];

    /// <summary>Raised to put text on the clipboard.</summary>
    public event EventHandler<string>? CopyRequested;

    /// <summary>Raised to show DDL in a read-only tab.</summary>
    public event EventHandler<DefinitionRequest>? DefinitionRequested;

    /// <summary>Raised to open the sessions or dashboard of a data source.</summary>
    public event EventHandler<(DataSource Source, MonitorKind Kind)>? MonitorRequested;

    /// <summary>Reads the clipboard's text (set by the view); null when it cannot.</summary>
    public Func<Task<string?>>? ReadClipboard { get; set; }

    /// <summary>Asks for a file to write or read (set by the view: the platform's file chooser); null when cancelled.</summary>
    public Func<FileRequest, Task<string?>>? PickFile { get; set; }

    /// <summary>Asks for a password (masked); null when cancelled.</summary>
    public Func<string, Task<string?>>? AskSecret { get; set; }

    /// <summary>Some selected data sources are not starred yet (the menu offers to star them).</summary>
    public bool CanStar => SelectedSourceNodes.Count > 0 && !IsStarredSelected;

    /// <summary>Connection types for the "Connection type" sub-menu of the selected data sources.</summary>
    public IReadOnlyList<MenuChoice> ConnectionTypeChoices =>
        [.. Services.DataSources.AllConnectionTypes.Select(t => new MenuChoice(t.Name, SetConnectionTypeCommand, t.Name))];

    private void Notify(string title, string message, NotificationSeverity severity = NotificationSeverity.Info) =>
        Services.Notifications.Post(title, message, severity, "explorer");

    // ---- Objects ------------------------------------------------------------------------------

    /// <summary>The selected object or database with what is needed to ask its server about it.</summary>
    private (DataSourceNode Source, string? Database, DbObject Model)? SelectedObject => Selected switch
    {
        ObjectNode o => (o.Source, o.Database, o.Model),
        DatabaseNode d => (d.Source, d.Database, d.Info),
        _ => null,
    };

    /// <summary>The server's DDL of the selected object, or null (with a notification) when there is none.</summary>
    private Task<string?> DefinitionAsync() => SelectedObject is { } target ? DefinitionAsync(target) : Task.FromResult<string?>(null);

    private async Task<string?> DefinitionAsync((DataSourceNode Source, string? Database, DbObject Model) target)
    {
        var title = Loc.Instance["Explorer.ShowDdl"];
        try
        {
            var connection = await MetadataConnectionAsync(target.Source.Source, target.Database).ConfigureAwait(true);
            var inspector = (ISchemaInspector)connection.Session;
            var model = target.Model;
            if (model.Source is null && SubObjects.Contains(model.Kind) && model.Parent is { Kind: not ObjectKind.ForeignServer } table
                && await inspector.InspectObjectAsync(table).ConfigureAwait(true) is { } full)
            {
                // Trees load without sources: a trigger's or index's definition comes with its table loaded in full.
                model = full.Children.FirstOrDefault(c => c.Kind == model.Kind && c.Name == model.Name) ?? model;
            }

            model = await CheckOutdatedAsync(inspector, model).ConfigureAwait(true);
            if (model.Children.Any(c => c.Properties.ContainsKey(VirtualObjects.Marker))
                && await inspector.InspectObjectAsync(model).ConfigureAwait(true) is { } real)
            {
                // Virtual keys and columns are not the database's: the DDL comes from the object as the server has it.
                new DbObject(ObjectKind.Schema, model.Ancestor(ObjectKind.Schema)!.Name).Add(real);
                model = real;
            }

            if (await inspector.GetDefinitionAsync(model).ConfigureAwait(true) is { } ddl)
            {
                return ddl;
            }

            Notify(title, Loc.Instance.Format("Explorer.NoDdl", target.Model.Name));
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Notify(title, e.Message, NotificationSeverity.Error);
        }

        return null;
    }

    /// <summary>Opens the selected object's DDL in a read-only tab.</summary>
    [RelayCommand]
    public async Task ShowDefinition()
    {
        if (SelectedObject is not { } target)
        {
            return;
        }

        // Where the object is, taken now: showing the DDL may reload it.
        var (kind, path) = (target.Model.Kind, target.Model.Path.ToList());
        if (await DefinitionAsync(target).ConfigureAwait(true) is { } ddl)
        {
            DefinitionRequested?.Invoke(this, new DefinitionRequest(target.Source.Source, target.Model.Name, ddl) { Fetch = () => DefinitionAsync(Current(target, kind, path)) });
        }
    }

    /// <summary>Raised to open the DDL generator (or the schema export) for objects.</summary>
    public event EventHandler<DdlGeneratorViewModel>? DdlGeneratorRequested;

    /// <summary>Kinds a schema's DDL is made of.</summary>
    private static readonly HashSet<ObjectKind> SchemaContent =
    [
        ObjectKind.Table, ObjectKind.ForeignTable, ObjectKind.View, ObjectKind.MaterializedView, ObjectKind.Sequence, ObjectKind.Function, ObjectKind.Procedure,
        ObjectKind.Aggregate, ObjectKind.Type, ObjectKind.Domain,
    ];

    /// <summary>A selected schema stands for everything in it.</summary>
    private static IEnumerable<ObjectNode> Expanded(ObjectNode node) =>
        node.Model.Kind == ObjectKind.Schema
            ? node.Model.Children.Where(c => SchemaContent.Contains(c.Kind) && !c.Properties.ContainsKey(VirtualObjects.Marker)).Select(c => new ObjectNode(node.Source, node.Database, c))
            : [node];

    /// <summary>The DDL of an object, read from the server.</summary>
    internal Task<string?> DdlOf(ObjectNode node) => DefinitionAsync((node.Source, node.Database, node.Model));

    private void OpenDdlGenerator(string titleKey, IReadOnlyList<ObjectNode> objects, bool withData)
    {
        if (objects.Count == 0)
        {
            return;
        }

        var first = objects[0];
        var source = first.Database is null ? first.Source.Source : first.Source.Source with { Database = first.Database };
        var title = Loc.Instance.Format(titleKey, objects.Count == 1 ? objects[0].Model.Name : objects.Count.ToString(System.Globalization.CultureInfo.CurrentCulture));
        DdlGeneratorRequested?.Invoke(this, new DdlGeneratorViewModel(Services, source, title, objects, DdlOf, withData));
    }

    /// <summary>The DDL generator for objects chosen elsewhere (the details pane).</summary>
    internal void ScriptObjects(IReadOnlyList<ObjectNode> objects) => OpenDdlGenerator("DdlGen.TitleFor", [.. objects.SelectMany(Expanded)], withData: false);

    /// <summary>Drops several objects after one confirmation that shows every statement.</summary>
    internal Task DropObjectsAsync(IReadOnlyList<ObjectNode> objects) =>
        ChangeAsync(objects[0], "Explorer.Drop", string.Join(Environment.NewLine, objects.Select(o => ObjectSql.Drop(o.Model, DialectOf(o)))), ask: true);

    /// <summary>Asks for the details pane.</summary>
    public event EventHandler? DetailsRequested;

    /// <summary>Opens the details pane on the selection.</summary>
    [RelayCommand]
    public void ShowDetails() => DetailsRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>The DDL generator for the selected objects (a schema stands for its objects).</summary>
    [RelayCommand]
    public void GenerateDdl() => OpenDdlGenerator("DdlGen.TitleFor", [.. SelectedObjects.SelectMany(Expanded)], withData: false);

    /// <summary>The schema export: every object of the selected schema, DDL and data, into a folder.</summary>
    [RelayCommand]
    public void ExportSchema()
    {
        if (SelectedObjectNode is { Model.Kind: ObjectKind.Schema } schema)
        {
            OpenDdlGenerator("DdlGen.ExportTitle", [.. Expanded(schema)], withData: true);
        }
    }

    /// <summary>Raised to open the SQL generator for an object.</summary>
    public event EventHandler<GenerateSqlViewModel>? GenerateSqlRequested;

    /// <summary>Opens the SQL generator (DDL, SELECT, INSERT, UPDATE, DELETE, CALL) for the selected object.</summary>
    [RelayCommand]
    public void GenerateSql()
    {
        if (SelectedObject is not { } target)
        {
            return;
        }

        var (kind, path) = (target.Model.Kind, target.Model.Path.ToList());
        GenerateSqlRequested?.Invoke(this, new GenerateSqlViewModel(
            target.Database is null ? target.Source.Source : target.Source.Source with { Database = target.Database },
            target.Model, Services.Drivers.Get(target.Source.Source.DriverId).Dialect, () => DefinitionAsync(Current(target, kind, path))));
    }

    /// <summary>Copies the selected object's DDL to the clipboard.</summary>
    [RelayCommand]
    public async Task CopyDefinition()
    {
        if (await DefinitionAsync().ConfigureAwait(true) is { } ddl)
        {
            CopyRequested?.Invoke(this, ddl);
        }
    }

    /// <summary>Copies the qualified name of the selected object (schema.table).</summary>
    [RelayCommand]
    public void CopyReference()
    {
        if (SelectedReference is { } reference)
        {
            CopyRequested?.Invoke(this, reference);
        }
    }

    /// <summary>Copies the plain name of the selected object, database or data source.</summary>
    [RelayCommand]
    public void CopyName()
    {
        if (CanCopyName)
        {
            CopyRequested?.Invoke(this, Selected!.Label);
        }
    }

    /// <summary>
    /// Reloads only the selected object (a table with its columns and keys, a routine, a schema, a role) without
    /// reloading the whole data source; a column or key refreshes its table. A database reloads its schemas.
    /// </summary>
    [RelayCommand]
    public async Task RefreshObject()
    {
        switch (Selected)
        {
            case DatabaseNode { IsCurrent: false } database:
                await database.ReloadAsync().ConfigureAwait(true);
                break;
            case DatabaseNode database:
                await database.Source.RefreshAsync().ConfigureAwait(true);
                break;
            case ObjectNode node:
                try
                {
                    await RefreshObjectAsync(node).ConfigureAwait(true);
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    Notify(Loc.Instance["Explorer.RefreshObject"], e.Message, NotificationSeverity.Error);
                }

                break;
        }
    }

    private async Task RefreshObjectAsync(ObjectNode node)
    {
        // A column, key or index is refreshed with its table (the server reloads tables as a whole).
        var target = node;
        while (SubObjects.Contains(target.Model.Kind) && OwnerOf(target) is { } owner)
        {
            target = owner;
        }

        var model = target.Model;
        var inspector = (ISchemaInspector)(await MetadataConnectionAsync(node.Source.Source, node.Database).ConfigureAwait(true)).Session;
        var scope = ScopeFor(node.Source.Source);
        var fresh = model.Kind == ObjectKind.Schema
            ? (await inspector.InspectAsync(scope with { Schemas = [model.Name] }).ConfigureAwait(true)).Find(ObjectKind.Schema, model.Name)
            : model.Ancestor(ObjectKind.Schema) is not null
                ? await inspector.InspectObjectAsync(model).ConfigureAwait(true)
                : (await inspector.InspectAsync(scope with { Schemas = [NoSchema], Level = IntrospectionLevel.NamesOnly }).ConfigureAwait(true)).Find(model.Kind, model.Name);
        var container = target.Parent!;
        if (fresh is null)
        {
            // Dropped since the last load.
            model.Parent!.Remove(model); // below its database, every object has its parent
            container.Children.Remove(target);
            Notify(Loc.Instance["Explorer.RefreshObject"], Loc.Instance.Format("Explorer.ObjectGone", model.Name));
            return;
        }

        model.Parent!.Replace(fresh); // below its database, every object has its parent
        if (node.Database is null)
        {
            ApplyVirtual(node.Source);
        }

        var expanded = target.SelfAndDescendants().Where(n => n.IsExpanded).Select(n => n.PathBelow(target)).ToHashSet(StringComparer.Ordinal);
        var replacement = new ObjectNode(node.Source, node.Database, fresh);
        foreach (var child in replacement.SelfAndDescendants().Where(n => expanded.Contains(n.PathBelow(replacement))))
        {
            child.IsExpanded = true;
        }

        container.Children[container.Children.IndexOf(target)] = replacement;
        var path = node.PathBelow(target);
        Selected = replacement.SelfAndDescendants().FirstOrDefault(n => n.PathBelow(replacement) == path) ?? replacement;
    }

    /// <summary>The object node a sub-object (column, key) is shown under, skipping its group node.</summary>
    private static ObjectNode? OwnerOf(ObjectNode node) => node.Parent?.Parent as ObjectNode;

    // ---- Changing objects --------------------------------------------------------------------------

    /// <summary>Raised to open a console with SQL on a data source, run at once.</summary>
    public event EventHandler<(DataSource Source, string Sql)>? RunInConsoleRequested;

    private ObjectNode? SelectedObjectNode => Selected as ObjectNode;

    private Sdk.Dialects.SqlDialect DialectOf(ObjectNode node) => Services.Drivers.Get(node.Source.Source.DriverId).Dialect;

    public bool IsRoutineSelected => SelectedObjectNode?.Model.Kind is ObjectKind.Function or ObjectKind.Procedure;

    public bool IsTableSelected => SelectedObjectNode?.Model.Kind == ObjectKind.Table;

    /// <summary>A table, view, materialized view or foreign table is selected (its rows can be read).</summary>
    public bool IsTableLikeSelected => SelectedObjectNode?.Model.Kind is ObjectKind.Table or ObjectKind.View or ObjectKind.MaterializedView or ObjectKind.ForeignTable;

    public bool IsSchemaSelected => SelectedObjectNode?.Model.Kind == ObjectKind.Schema;

    public bool CanRenameObject => SelectedObjectNode is { IsVirtual: false } node && ObjectSql.CanRename(node.Model, DialectOf(node));

    public bool CanDropObject => SelectedObjectNode is { IsVirtual: false } node && ObjectSql.CanDrop(node.Model, DialectOf(node));

    public bool CanEditComment => SelectedObjectNode is { IsVirtual: false } node && ObjectSql.CanComment(node.Model, DialectOf(node));

    /// <summary>The Change menu has something to offer (MySQL cannot comment on every object it can rename or drop).</summary>
    public bool HasChangeMenu => CanEditComment || CanRenameObject || CanDropObject;

    /// <summary>Runs a function or procedure in a new console, asking for its arguments first (in a form when the driver builds calls).</summary>
    [RelayCommand]
    public async Task RunRoutine()
    {
        if (SelectedObjectNode is not { Model.Routine: { } routine } node || !IsRoutineSelected)
        {
            return;
        }

        if (RunRoutineWithArguments is { } run && await run(node.EffectiveSource, node.Model).ConfigureAwait(true))
        {
            return;
        }

        var arguments = routine.Arguments.Length == 0 ? string.Empty
            : await Ask(Loc.Instance.Format("Explorer.RoutineArguments", $"{node.Model.Name}({routine.Arguments})"), string.Empty).ConfigureAwait(true);
        if (arguments is not null)
        {
            RunInConsoleRequested?.Invoke(this, (node.EffectiveSource, ObjectSql.Call(node.Model, arguments, DialectOf(node))));
        }
    }

    [RelayCommand]
    public Task Truncate() => EmptyTableAsync(truncate: true);

    [RelayCommand]
    public Task DeleteAllRows() => EmptyTableAsync(truncate: false);

    private async Task EmptyTableAsync(bool truncate)
    {
        if (SelectedObjectNode is { } node && IsTableSelected)
        {
            var sql = ObjectSql.Empty(node.Model, truncate, DialectOf(node));
            await ChangeAsync(node, truncate ? "Explorer.Truncate" : "Explorer.DeleteAllRows", sql, ask: true).ConfigureAwait(true);
        }
    }

    [RelayCommand]
    public async Task RenameObject()
    {
        if (SelectedObjectNode is { } node && CanRenameObject
            && await Ask(Loc.Instance["Explorer.Rename"], node.Model.Name).ConfigureAwait(true) is { Length: > 0 } name)
        {
            await RenameAsync(node, name).ConfigureAwait(true);
        }
    }

    private async Task RenameAsync(ObjectNode node, string name)
    {
        if (name.Trim() is { Length: > 0 } trimmed && trimmed != node.Model.Name)
        {
            var sql = await ColumnChangeAsync(node, newName: trimmed).ConfigureAwait(true) ?? ObjectSql.Rename(node.Model, trimmed, DialectOf(node));
            await ChangeAsync(node, "Explorer.Rename", sql, ask: false).ConfigureAwait(true);
        }
    }

    /// <summary>F2: the selected object's name becomes editable in its row.</summary>
    [RelayCommand]
    public void BeginRename()
    {
        if (SelectedObjectNode is { } node && CanRenameObject)
        {
            node.RenameText = node.Model.Name;
            node.IsRenaming = true;
        }
    }

    /// <summary>Enter in the row's name box: renames the object to what was typed (nothing changes when it is the same).</summary>
    public Task CommitRenameAsync(ObjectNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        node.IsRenaming = false;
        return RenameAsync(node, node.RenameText);
    }

    [RelayCommand]
    public async Task DropObject()
    {
        if (SelectedObjectNode is { } node && CanDropObject)
        {
            await ChangeAsync(node, "Explorer.Drop", ObjectSql.Drop(node.Model, DialectOf(node)), ask: true, await DependentsNoteAsync(node).ConfigureAwait(true)).ConfigureAwait(true);
        }
    }

    [RelayCommand]
    public async Task EditComment()
    {
        if (SelectedObjectNode is { } node && CanEditComment
            && await Ask(Loc.Instance["Explorer.EditComment"], node.Model.Comment ?? string.Empty).ConfigureAwait(true) is { } text)
        {
            var sql = await ColumnChangeAsync(node, comment: text.Trim()).ConfigureAwait(true) ?? ObjectSql.Comment(node.Model, text.Trim(), DialectOf(node));
            await ChangeAsync(node, "Explorer.EditComment", sql, ask: false).ConfigureAwait(true);
        }
    }

    /// <summary>
    /// A MySQL column renamed or given a comment: the statement repeats the column's definition, read from its table's
    /// DDL. Null for other columns and servers (and when the definition is not found, so the plain statement reports why).
    /// </summary>
    private async Task<string?> ColumnChangeAsync(ObjectNode node, string? newName = null, string? comment = null)
    {
        var dialect = DialectOf(node);
        return node.Model is { Kind: ObjectKind.Column, Parent: { } table } && ObjectSql.IsMySql(dialect)
            && await DefinitionAsync((node.Source, node.Database, table)).ConfigureAwait(true) is { } ddl
            ? ObjectSql.MySqlColumnChange(node.Model, ddl, dialect, newName, comment)
            : null;
    }

    /// <summary>Counts the selected table's rows exactly (the tree shows the server's estimate).</summary>
    [RelayCommand]
    public async Task CountRows()
    {
        if (SelectedObjectNode is not { } node || !IsTableSelected)
        {
            return;
        }

        var title = Loc.Instance["Explorer.CountRows"];
        try
        {
            var connection = await MetadataConnectionAsync(node.Source.Source, node.Database).ConfigureAwait(true);
            var rows = await ObjectSql.QueryAsync(connection.Session, $"SELECT count(*) FROM {ObjectSql.Name(node.Model, DialectOf(node))}").ConfigureAwait(true);
            Notify(title, Loc.Instance.Format("Explorer.RowCount", node.Model.Name, Convert.ToInt64(rows[0][0], System.Globalization.CultureInfo.InvariantCulture)));
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Notify(title, e.Message, NotificationSeverity.Error);
        }
    }

    /// <summary>Copies the selected table's structure (columns, defaults, keys, indexes) to a new table, with or without its rows.</summary>
    [RelayCommand]
    public async Task DuplicateTable()
    {
        if (SelectedObjectNode is not { } node || !IsTableSelected
            || await Ask(Loc.Instance["Explorer.DuplicateTable"], node.Model.Name + "_copy").ConfigureAwait(true) is not { Length: > 0 } name)
        {
            return;
        }

        var dialect = DialectOf(node);
        var copy = dialect.Qualify(node.Model.Ancestor(ObjectKind.Schema)?.Name, name.Trim());
        var withRows = Confirm is null || await Confirm(Loc.Instance["Explorer.DuplicateTable"], Loc.Instance["Explorer.CopyRowsToo"]).ConfigureAwait(true);
        if (ObjectSql.IsSqlServer(dialect))
        {
            await DuplicateSqlServerTable(node, name.Trim(), withRows, dialect).ConfigureAwait(true);
            return;
        }

        var sql = (ObjectSql.IsMySql(dialect) ? $"CREATE TABLE {copy} LIKE {ObjectSql.Name(node.Model, dialect)};" : $"CREATE TABLE {copy} (LIKE {ObjectSql.Name(node.Model, dialect)} INCLUDING ALL);") + (withRows ? $" INSERT INTO {copy} SELECT * FROM {ObjectSql.Name(node.Model, dialect)};" : string.Empty);
        await ChangeAsync(node, "Explorer.DuplicateTable", sql, ask: false).ConfigureAwait(true);
    }

    /// <summary>SQL Server has no CREATE TABLE … LIKE: the copy is scripted from the table's model, read through the driver.</summary>
    private async Task DuplicateSqlServerTable(ObjectNode node, string name, bool withRows, Sdk.Dialects.SqlDialect dialect)
    {
        var schema = node.Model.Ancestor(ObjectKind.Schema)!.Name;
        string sql;
        try
        {
            var modelSql = Services.Drivers.Get(node.Source.Source.DriverId).ModelSql!;
            var connection = await MetadataConnectionAsync(node.Source.Source, node.Database).ConfigureAwait(true);
            var table = await modelSql.ReadTableAsync(connection.Session, schema, node.Model.Name).ConfigureAwait(true)
                ?? throw new InvalidOperationException(Loc.Instance.Format("Explorer.NoDdl", node.Model.Name));
            sql = ObjectSql.SqlServerDuplicate(modelSql, table, schema, name, withRows, dialect);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Notify(Loc.Instance["Explorer.DuplicateTable"], e.Message, NotificationSeverity.Error);
            return;
        }

        await ChangeAsync(node, "Explorer.DuplicateTable", sql, ask: false).ConfigureAwait(true);
    }

    /// <summary>Adds a column to the selected table: "name type" (e.g. "note text").</summary>
    [RelayCommand]
    public async Task AddColumn()
    {
        if (SelectedObjectNode is { } node && IsTableSelected
            && await Ask(Loc.Instance["Explorer.AddColumn"], string.Empty).ConfigureAwait(true) is { Length: > 0 } definition)
        {
            await ChangeAsync(node, "Explorer.AddColumn", $"ALTER TABLE {ObjectSql.Name(node.Model, DialectOf(node))} {(ObjectSql.IsSqlServer(DialectOf(node)) ? "ADD" : "ADD COLUMN")} {definition.Trim()};", ask: false).ConfigureAwait(true);
        }
    }

    /// <summary>Makes the selected schema the data source's default (its consoles start in it, from the next connection on).</summary>
    [RelayCommand]
    public void UseAsDefaultSchema()
    {
        if (SelectedObjectNode is { } node && IsSchemaSelected)
        {
            Services.DataSources.Save(node.Source.Source with { DefaultSchema = node.Model.Name });
            Notify(Loc.Instance["Explorer.DefaultSchema"], Loc.Instance.Format("Explorer.DefaultSchemaSet", node.Model.Name, node.Source.Source.Name));
        }
    }

    /// <summary>Runs a statement that changes an object (after showing it when <paramref name="ask"/>), then reloads the object's database.</summary>
    private async Task ChangeAsync(ObjectNode node, string titleKey, string sql, bool ask, string note = "")
    {
        var title = Loc.Instance[titleKey];
        if (ask && Confirm is { } confirm && !await confirm(title, Loc.Instance.Format("Explorer.RunConfirm", sql) + note).ConfigureAwait(true))
        {
            return;
        }

        try
        {
            var connection = await MetadataConnectionAsync(node.Source.Source, node.Database).ConfigureAwait(true);
            if (connection.Session.TransactionMode != Sdk.Sessions.TransactionMode.Auto)
            {
                await connection.Session.SetTransactionModeAsync(Sdk.Sessions.TransactionMode.Auto).ConfigureAwait(true);
            }

            foreach (var batch in DesignDocumentViewModel.Batches(sql, DialectOf(node)))
            {
                await ObjectSql.QueryAsync(connection.Session, batch).ConfigureAwait(true);
            }

            Notify(title, sql);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Notify(title, e.Message, NotificationSeverity.Error);
            return;
        }

        if (node.Database is { } name && node.Source.SelfAndDescendants().OfType<DatabaseNode>().FirstOrDefault(d => d.Database == name) is { } database)
        {
            await database.ReloadAsync().ConfigureAwait(true);
        }
        else
        {
            await node.Source.RefreshAsync().ConfigureAwait(true);
        }
    }

    // ---- Data sources: favourites, passwords, bulk edit -----------------------------------------

    private IReadOnlyList<DataSource> SelectedSources() => [.. SelectedSourceNodes.Select(n => n.Source)];

    /// <summary>Stars the selected data sources, or unstars them when all are starred.</summary>
    [RelayCommand]
    public void ToggleStar()
    {
        var sources = SelectedSources();
        if (sources.Count > 0)
        {
            var star = !IsStarredSelected;
            Services.DataSources.Update(sources.Select(s => s.Id), s => s with { Starred = star });
        }
    }

    /// <summary>Removes the saved passwords (database and SSH) of the selected data sources.</summary>
    [RelayCommand]
    public void ForgetPassword()
    {
        var sources = SelectedSources();
        foreach (var source in sources)
        {
            DataSourceStore.ForgetSecrets(source, Services.Secrets);
        }

        if (sources.Count > 0)
        {
            Notify(Loc.Instance["Explorer.ForgetPassword"], Loc.Instance.Format("Explorer.PasswordForgotten", string.Join(", ", sources.Select(s => s.Name))));
        }
    }

    /// <summary>Gives the selected data sources another connection type.</summary>
    [RelayCommand]
    public void SetConnectionType(string? type)
    {
        var sources = SelectedSources();
        if (type is not null && sources.Count > 0)
        {
            Services.DataSources.Update(sources.Select(s => s.Id), s => s with { ConnectionType = type });
        }
    }

    /// <summary>Makes the selected data sources read-only ("true") or writable again ("false").</summary>
    [RelayCommand]
    public void SetReadOnly(string? value)
    {
        var sources = SelectedSources();
        if (bool.TryParse(value, out var readOnly) && sources.Count > 0)
        {
            Services.DataSources.Update(sources.Select(s => s.Id), s => s with { ReadOnly = readOnly });
        }
    }

    /// <summary>Moves a dragged data source just before <paramref name="before"/>, in that data source's folder.</summary>
    public void MoveDataSourceBefore(Guid id, DataSource before)
    {
        ArgumentNullException.ThrowIfNull(before);
        if (id != before.Id)
        {
            Services.DataSources.Move(id, before.Id, before.Folder);
        }
    }

    // ---- Data sources: export and import ------------------------------------------------------

    /// <summary>Copies the selected data sources (without passwords) as text, to paste into another DUDE.</summary>
    [RelayCommand]
    public void ExportToClipboard()
    {
        var sources = SelectedSources();
        if (sources.Count > 0)
        {
            CopyRequested?.Invoke(this, Services.DataSources.ExportText(sources.Select(s => s.Id)));
        }
    }

    /// <summary>Adds the data sources found in the clipboard's text.</summary>
    [RelayCommand]
    public async Task ImportFromClipboard()
    {
        var title = Loc.Instance["Explorer.ImportClipboard"];
        if (ReadClipboard is null || await ReadClipboard().ConfigureAwait(true) is not { Length: > 0 } text)
        {
            Notify(title, Loc.Instance["Explorer.ClipboardEmpty"], NotificationSeverity.Warning);
            return;
        }

        try
        {
            Imported(title, Services.DataSources.ImportText(text));
        }
        catch (FormatException e)
        {
            Notify(title, e.Message, NotificationSeverity.Error);
        }
    }

    /// <summary>
    /// Writes the selected data sources (a folder's, or all when none is selected) to a ZIP file; with a password, their saved
    /// passwords go in too, encrypted with it.
    /// </summary>
    [RelayCommand]
    public async Task ExportToFile()
    {
        var title = Loc.Instance["Explorer.ExportFile"];
        var sources = Selected is FolderNode ? [.. GroupSources.Select(n => n.Source)] : SelectedSources(); // a folder: its group of data sources
        if (PickFile is null || await PickFile(new FileRequest(title, true, "data-sources.zip")).ConfigureAwait(true) is not { } path)
        {
            return;
        }

        if (AskSecret is null || await AskSecret(Loc.Instance["Explorer.ExportPassword"]).ConfigureAwait(true) is not { } password)
        {
            return;
        }

        try
        {
            File.Delete(path);
            Services.DataSources.ExportZip(path, sources.Count == 0 ? null : sources.Select(s => s.Id), Services.Secrets, password);
            Notify(title, Loc.Instance.Format("Explorer.Exported", sources.Count == 0 ? Services.DataSources.All.Count : sources.Count, path));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Notify(title, e.Message, NotificationSeverity.Error);
        }
    }

    /// <summary>Adds the data sources of a ZIP export; when it holds saved passwords, asks for the password they were encrypted with.</summary>
    [RelayCommand]
    public async Task ImportFromFile()
    {
        var title = Loc.Instance["Explorer.ImportFile"];
        if (PickFile is null || await PickFile(new FileRequest(title, false, "data-sources.zip")).ConfigureAwait(true) is not { } path)
        {
            return;
        }

        try
        {
            string? password = null;
            if (HasSecrets(path) && AskSecret is not null)
            {
                password = await AskSecret(Loc.Instance["Explorer.ImportPassword"]).ConfigureAwait(true);
            }

            Imported(title, Services.DataSources.ImportZip(path, Services.Secrets, password));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or FormatException
            or System.Text.Json.JsonException or System.Security.Cryptography.CryptographicException)
        {
            Notify(title, e.Message, NotificationSeverity.Error);
        }
    }

    private static bool HasSecrets(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        return zip.GetEntry("secrets.bin") is not null;
    }

    private void Imported(string title, IReadOnlyList<DataSource> added) =>
        Notify(title, Loc.Instance.Format("Explorer.Imported", added.Count, string.Join(", ", added.Select(s => s.Name))));

    // ---- Administration --------------------------------------------------------------------------

    /// <summary>Raised to open an administration tab: "roles", "health", "grants", "usages" or "objects", with the node it is about.</summary>
    public event EventHandler<(string Kind, ExplorerNode Node)>? AdminRequested;

    public bool CanEditPrivileges => Selected is ObjectNode { Model.Kind: ObjectKind.Table or ObjectKind.View or ObjectKind.MaterializedView or ObjectKind.ForeignTable or ObjectKind.Sequence or ObjectKind.Schema or ObjectKind.Function or ObjectKind.Procedure }
        or DatabaseNode;

    public bool IsColumnSelected => SelectedObjectNode?.Model.Kind == ObjectKind.Column;

    public bool CanListObjects => Selected is DataSourceNode { IsConnected: true } || IsSchemaSelected;

    [RelayCommand]
    public void ManageRoles()
    {
        if (SelectedSource is { } node)
        {
            AdminRequested?.Invoke(this, ("roles", node));
        }
    }

    [RelayCommand]
    public void HealthChecks()
    {
        if (SelectedSource is { } node)
        {
            AdminRequested?.Invoke(this, ("health", node));
        }
    }

    [RelayCommand]
    public void EditPrivileges()
    {
        if (CanEditPrivileges)
        {
            AdminRequested?.Invoke(this, ("grants", Selected!));
        }
    }

    [RelayCommand]
    public void FindUsages()
    {
        if (IsColumnSelected)
        {
            AdminRequested?.Invoke(this, ("usages", Selected!));
        }
    }

    [RelayCommand]
    public void ListObjects()
    {
        if (CanListObjects)
        {
            AdminRequested?.Invoke(this, ("objects", Selected!));
        }
    }

    /// <summary>VACUUM, VACUUM FULL, VACUUM ANALYZE, ANALYZE or REINDEX of the selected table, or of the whole database for a data source.</summary>
    [RelayCommand(AllowConcurrentExecutions = true)]
    public async Task Maintain(string? operation)
    {
        if (operation is null)
        {
            return;
        }

        if (SelectedObjectNode is { } node && IsTableSelected)
        {
            var name = ObjectSql.Name(node.Model, DialectOf(node));
            await ChangeAsync(node, "Explorer.Maintenance", operation == "REINDEX" ? $"REINDEX TABLE {name};" : $"{operation} {name};", ask: true).ConfigureAwait(true);
        }
        else if (Selected is DataSourceNode source)
        {
            var sql = operation == "REINDEX" ? $"REINDEX DATABASE {Services.Drivers.Get(source.Source.DriverId).Dialect.QuoteIfNeeded(source.Model?.Name ?? source.Source.Database ?? "postgres")};" : $"{operation};";
            if (Confirm is { } confirm && !await confirm(Loc.Instance["Explorer.Maintenance"], Loc.Instance.Format("Explorer.RunConfirm", sql)).ConfigureAwait(true))
            {
                return;
            }

            try
            {
                var connection = await MetadataConnectionAsync(source.Source).ConfigureAwait(true);
                await ObjectSql.QueryAsync(connection.Session, sql).ConfigureAwait(true);
                Notify(Loc.Instance["Explorer.Maintenance"], sql);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                Notify(Loc.Instance["Explorer.Maintenance"], e.Message, NotificationSeverity.Error);
            }
        }
    }

    /// <summary>Changes the connected user's own password (asked twice) and updates the saved one.</summary>
    [RelayCommand]
    public async Task ChangePassword()
    {
        if (Selected is not DataSourceNode node || AskSecret is null)
        {
            return;
        }

        var title = Loc.Instance["Explorer.ChangePassword"];
        if (await AskSecret(Loc.Instance["Explorer.NewPassword"]).ConfigureAwait(true) is not { Length: > 0 } password
            || await AskSecret(Loc.Instance["Explorer.RepeatPassword"]).ConfigureAwait(true) is not { } again)
        {
            return;
        }

        if (password != again)
        {
            Notify(title, Loc.Instance["Explorer.PasswordsDiffer"], NotificationSeverity.Warning);
            return;
        }

        try
        {
            var connection = await MetadataConnectionAsync(node.Source).ConfigureAwait(true);
            var dialect = Services.Drivers.Get(node.Source.DriverId).Dialect;
            await ObjectSql.QueryAsync(connection.Session, $"ALTER ROLE CURRENT_USER PASSWORD {dialect.StringLiteral(password)}").ConfigureAwait(true);
            if (Services.Secrets.Get(node.Source.SecretKey) is not null)
            {
                Services.Secrets.Set(node.Source.SecretKey, password);
            }

            Notify(title, Loc.Instance.Format("Explorer.PasswordChanged", node.Source.Name));
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Notify(title, e.Message, NotificationSeverity.Error);
        }
    }

    // ---- Search ------------------------------------------------------------------------------------

    /// <summary>Raised to open the object search.</summary>
    public event EventHandler? FindObjectsRequested;

    /// <summary>Raised to search the data of a data source, schema or table (data source node, schema, table).</summary>
    public event EventHandler<(DataSourceNode Source, string? Schema, string? Table)>? FindInDataRequested;

    /// <summary>Raised to choose which schemas a data source shows.</summary>
    public event EventHandler<DataSource>? SchemaScopeRequested;

    [RelayCommand]
    public void FindObjects() => FindObjectsRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>Searches the data under the selected data source, schema or table.</summary>
    [RelayCommand]
    public void FindInData()
    {
        switch (Selected)
        {
            case ObjectNode { Model.Kind: ObjectKind.Table } table:
                FindInDataRequested?.Invoke(this, (table.Source, table.Model.Ancestor(ObjectKind.Schema)?.Name, table.Model.Name));
                break;
            case ObjectNode { Model.Kind: ObjectKind.Schema } schema:
                FindInDataRequested?.Invoke(this, (schema.Source, schema.Model.Name, null));
                break;
            case DataSourceNode source:
                FindInDataRequested?.Invoke(this, (source, null, null));
                break;
        }
    }

    public bool CanFindInData => Selected is DataSourceNode or ObjectNode { Model.Kind: ObjectKind.Table or ObjectKind.Schema, Database: null };

    [RelayCommand]
    public void ChooseSchemas()
    {
        if (Selected is DataSourceNode node)
        {
            SchemaScopeRequested?.Invoke(this, node.Source);
        }
    }

    // ---- Monitoring -----------------------------------------------------------------------------

    /// <summary>Opens the sessions and locks of the selected data source's server.</summary>
    [RelayCommand]
    public void OpenSessions()
    {
        if (SelectedSource is { } node)
        {
            MonitorRequested?.Invoke(this, (node.Source, MonitorKind.Sessions));
        }
    }

    /// <summary>Opens the dashboard of the selected data source's server.</summary>
    [RelayCommand]
    public void OpenDashboard()
    {
        if (SelectedSource is { } node)
        {
            MonitorRequested?.Invoke(this, (node.Source, MonitorKind.Dashboard));
        }
    }
}

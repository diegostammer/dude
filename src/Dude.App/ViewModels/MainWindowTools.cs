using Dude.App.Localization;
using Dude.Core.Connections;
using Dude.Sdk.Backup;
using Dude.Sdk.Metadata;
using Dude.Sdk.Routines;

namespace Dude.App.ViewModels;

/// <summary>The main window's side of the tools: backup and restore tabs.</summary>
public sealed partial class MainWindowViewModel
{
    private void WireTools()
    {
        ForgetCommandLineDataSources();
        var explorer = Factory.Explorer;
        explorer.SelectedNodeChanged += (_, _) => explorer.ToolSelectionChanged();
        explorer.ToolRequested += (_, request) => OpenTool(request);
        explorer.DesignRequested += (_, request) => Factory.OpenDocument(DesignDocument(request));
        explorer.TemplateRequested += (_, request) => OpenConsole(request.Source, request.Sql);
        explorer.DebugRequested += (_, request) => Factory.OpenDocument(Debugger(request.Source, request.Debugger, request.Routine));
        Factory.Files.ImportDumpRequested += (_, request) => _ = ImportDumpAsync(request.File, request.Source);
        explorer.RunRoutineWithArguments = (source, routine) => RunRoutineAsync(source, routine, null, sql => OpenConsole(source, sql, run: true));
        Factory.DocumentClosed += (_, document) =>
        {
            if (document is DebuggerDocumentViewModel debugger)
            {
                _ = debugger.CloseSessionAsync().AsTask();
            }
        };
    }

    private DesignDocumentViewModel Design(DataSource source, Sdk.Design.IObjectDesigner designer, Sdk.Design.DesignForm form, string? id = null)
    {
        var document = new DesignDocumentViewModel(_services, source, designer, form, id);
        document.ConsoleRequested += (_, sql) => OpenConsole(document.Source, sql);
        document.Finished += async (_, _) =>
        {
            if (DataSourceNodeOf(document.Source) is { IsExpanded: true } node)
            {
                await node.RefreshAsync().ConfigureAwait(true);
            }
        };
        return document;
    }

    /// <summary>Opens the tool a request names.</summary>
    public DudeDocument? OpenTool(ToolRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var source = request.Database is null ? request.Source : request.Source with { Database = request.Database };
        DudeDocument? document = request.Tool switch
        {
            ExplorerToolViewModel.BackupTool => Backup(source, request.Database is null ? () => DataSourceNodeOf(request.Source)?.Model : null, Preselect(request.Model)),
            ExplorerToolViewModel.RestoreTool => Restore(source),
            ExplorerToolViewModel.DiagnoseTool => Diagnostics(request.Source),
            ExplorerToolViewModel.DockerTool => Docker(),
            ExplorerToolViewModel.TransferTool when request.Model is { } table => Transfer(source, table),
            _ => null,
        };
        return document is null ? null : Factory.OpenDocument(document);
    }

    private static DumpObject? Preselect(DbObject? model) => model switch
    {
        { Kind: ObjectKind.Schema } schema => new DumpObject(schema.Name),
        { Kind: ObjectKind.Table } table when table.Ancestor(ObjectKind.Schema) is { } schema => new DumpObject(schema.Name, table.Name),
        _ => null,
    };

    private T Wire<T>(T document)
        where T : BackupToolDocument
    {
        document.AskText = (title, text) => Prompt.AskAsync(title, text);
        document.FileDialogs = FileDialogs;
        document.ServerProduct = DataSourceNodeOf(document.Source)?.Server?.Product;
        document.CopyRequested += (_, text) => CopyToClipboard(text);
        document.Finished += async (_, _) =>
        {
            if (DataSourceNodeOf(document.Source) is { IsExpanded: true } node)
            {
                await node.RefreshAsync().ConfigureAwait(true);
            }
        };
        return document;
    }

    private BackupDocumentViewModel Backup(DataSource source, Func<DbObject?>? model = null, DumpObject? preselect = null, string? id = null) =>
        Wire(new BackupDocumentViewModel(_services, source, model, preselect, id));

    private RestoreDocumentViewModel Restore(DataSource source, string? id = null) => Wire(new RestoreDocumentViewModel(_services, source, id));

    /// <summary>
    /// Opens the restore tab on a SQL file (a plain pg_dump or built-in dump, or any script) to run it against a data
    /// source: the one whose query files hold it, else the one selected in the explorer, else the one the user names.
    /// </summary>
    public async Task<RestoreDocumentViewModel?> ImportDumpAsync(string file, DataSource? source)
    {
        ArgumentNullException.ThrowIfNull(file);
        source ??= Factory.Explorer.SelectedSource?.Source;
        if (source is null)
        {
            var names = _services.DataSources.All.Select(s => s.Name).ToList();
            var name = await Prompt.AskAsync(Loc.Instance["Restore.ImportInto"], names.FirstOrDefault() ?? string.Empty,
                text => names.Where(n => n.Contains(text, StringComparison.OrdinalIgnoreCase))).ConfigureAwait(true);
            source = _services.DataSources.All.FirstOrDefault(s => string.Equals(s.Name, name?.Trim(), StringComparison.OrdinalIgnoreCase));
            if (source is null)
            {
                if (name is not null)
                {
                    _services.Notifications.Post(Loc.Instance["Restore.ImportInto"], Loc.Instance.Format("Restore.NoDataSource", name),
                        Core.Notifications.NotificationSeverity.Warning, "restore");
                }

                return null;
            }
        }

        // The data source's restore tab (the open one, when there is one) takes the file.
        var restore = (RestoreDocumentViewModel)Factory.OpenDocument(Restore(source));
        restore.FilePath = file;
        (restore.Status, restore.StatusIsError) = (string.Empty, false); // the last run's outcome was about another file

        return restore;
    }

    private TransferDocumentViewModel Transfer(DataSource source, DbObject table)
    {
        var (columns, keys) = TransferDocumentViewModel.Shape(table);
        return Wire(new TransferDocumentViewModel(_services, source, new Sdk.Editing.TableRef(table.Ancestor(ObjectKind.Schema)?.Name, table.Name), columns, keys));
    }

    private TransferDocumentViewModel Wire(TransferDocumentViewModel document)
    {
        document.Finished += async (_, target) =>
        {
            if (DataSourceNodeOf(target) is { IsExpanded: true } node)
            {
                await node.RefreshAsync().ConfigureAwait(true);
            }
        };
        return document;
    }

    private DebuggerDocumentViewModel Debugger(DataSource source, Sdk.Debugging.IRoutineDebugger debugger, DbObject routine, IReadOnlyList<RoutineArgument>? values = null, string? id = null)
    {
        var document = new DebuggerDocumentViewModel(_services, source, debugger, routine, values, id);
        document.RunRequested += (_, sql) => OpenConsole(document.Source, sql, run: true);
        return document;
    }

    /// <summary>The dialog that asks for a routine's arguments before running it.</summary>
    public RoutineCallDialogViewModel RoutineCall { get; } = new();

    /// <summary>
    /// Runs a function or procedure: asks for its arguments in the dialog (pre-filled with <paramref name="given"/>
    /// values, else with the last ones used), remembers them and hands the statement to <paramref name="run"/>. A routine
    /// without arguments runs at once. False when the driver cannot build calls.
    /// </summary>
    public async Task<bool> RunRoutineAsync(DataSource source, DbObject routine, IReadOnlyList<RoutineArgument>? given, Action<string> run)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(routine);
        ArgumentNullException.ThrowIfNull(run);
        if (_services.Drivers.Get(source.DriverId).RoutineCaller is not { } caller)
        {
            return false;
        }

        var arguments = new RoutineArgumentsViewModel(caller, routine, given ?? RoutineArgumentsViewModel.Remembered(_services.SavedTasks, source, routine));
        if (arguments.HasRows)
        {
            if (await RoutineCall.AskAsync(arguments).ConfigureAwait(true) is null)
            {
                return true;
            }

            arguments.Remember(_services.SavedTasks, source);
        }

        run(arguments.CallSql + ";");
        return true;
    }

    /// <summary>The routine a console statement calls (by name, schema and argument count), from the data source's objects.</summary>
    private async Task<DbObject?> CalledRoutineAsync(QueryConsoleViewModel console, Tools.Debugging.RoutineCall call, Func<DbObject, int> inputs)
    {
        await using var connection = await _services.Connections.OpenAsync(console.Source, _services.DataSources).ConfigureAwait(true);
        var inspector = (ISchemaInspector)connection.Session;
        var scope = call.Schema is null ? InspectionScope.All : InspectionScope.Of(call.Schema);
        var database = await inspector.InspectAsync(scope).ConfigureAwait(true);
        var routines = database.Descendants().Where(r => r.Kind is ObjectKind.Function or ObjectKind.Procedure && r.Name == call.Name).ToList();
        return routines.FirstOrDefault(r => (call.Schema is not null || r.Ancestor(ObjectKind.Schema)?.Name == connection.Session.CurrentSchema) && inputs(r) == call.Arguments.Count)
            ?? routines.FirstOrDefault();
    }

    /// <summary>
    /// Debugs the routine the console's current statement calls (SELECT f(…) or CALL p(…)), with the statement's
    /// argument values; tells the user when the statement calls no routine that can be debugged.
    /// </summary>
    public async Task DebugFromConsoleAsync()
    {
        if (Factory.ActiveDocument is not QueryConsoleViewModel console)
        {
            return;
        }

        var title = Loc.Instance["Cmd.DebugRoutine"];
        var text = console.CurrentStatement?.Text ?? console.Text;
        var debugger = _services.Drivers.Get(console.Source.DriverId).Debugger;
        if (Tools.Debugging.RoutineCall.Parse(text) is not { } call || debugger is null)
        {
            _services.Notifications.Post(title, Loc.Instance["Debugger.NoCall"], Core.Notifications.NotificationSeverity.Warning, "debugger");
            return;
        }

        try
        {
            var routine = await CalledRoutineAsync(console, call, r => debugger.Caller.Parameters(r).Count(p => p.IsInput)).ConfigureAwait(true);
            if (routine is null || !debugger.CanDebug(routine))
            {
                _services.Notifications.Post(title, Loc.Instance.Format("Debugger.CannotDebug", call.Name), Core.Notifications.NotificationSeverity.Warning, "debugger");
                return;
            }

            Factory.OpenDocument(Debugger(console.Source, debugger, routine, [.. call.Arguments.Select(a => new RoutineArgument(a))]));
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _services.Notifications.Post(title, e.Message, Core.Notifications.NotificationSeverity.Error, "debugger");
        }
    }

    /// <summary>
    /// Runs the routine the console's current statement calls after asking for its arguments (pre-filled with the
    /// statement's values): the statement is replaced by the generated call, which runs.
    /// </summary>
    public async Task RunRoutineFromConsoleAsync()
    {
        if (Factory.ActiveDocument is not QueryConsoleViewModel console)
        {
            return;
        }

        var title = Loc.Instance["Cmd.RunRoutine"];
        var caller = _services.Drivers.Get(console.Source.DriverId).RoutineCaller;
        if (console.CurrentStatement is not { } statement || Tools.Debugging.RoutineCall.Parse(statement.Text) is not { } call || caller is null)
        {
            _services.Notifications.Post(title, Loc.Instance["Debugger.NoCall"], Core.Notifications.NotificationSeverity.Warning, "routines");
            return;
        }

        try
        {
            if (await CalledRoutineAsync(console, call, r => caller.Parameters(r).Count(p => p.IsInput)).ConfigureAwait(true) is not { } routine)
            {
                _services.Notifications.Post(title, Loc.Instance.Format("Routine.NotFound", call.Name), Core.Notifications.NotificationSeverity.Warning, "routines");
                return;
            }

            await RunRoutineAsync(console.Source, routine, [.. call.Arguments.Select(a => new RoutineArgument(a))], sql =>
            {
                // The statement's own text is replaced (its semicolon and the text around it stay).
                var text = console.Text;
                var start = text.IndexOf(statement.Text, statement.Start, StringComparison.Ordinal);
                var replaced = sql.TrimEnd(';');
                console.Text = text[..start] + replaced + text[(start + statement.Text.Length)..];
                _ = console.ExecuteAsync(replaced, start);
            }).ConfigureAwait(true);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _services.Notifications.Post(title, e.Message, Core.Notifications.NotificationSeverity.Error, "routines");
        }
    }

    /// <summary>
    /// Checks the active console's script against the data source's objects and reports each problem with its fix
    /// (SELECT of a procedure: the fix uses CALL).
    /// </summary>
    public async Task InspectConsoleAsync()
    {
        if (Factory.ActiveDocument is not QueryConsoleViewModel console)
        {
            return;
        }

        var title = Loc.Instance["Inspect.Title"];
        try
        {
            var database = DataSourceNodeOf(console.Source)?.Model;
            if (database is null)
            {
                await using var connection = await _services.Connections.OpenAsync(console.Source, _services.DataSources).ConfigureAwait(true);
                database = await ((ISchemaInspector)connection.Session).InspectAsync(new InspectionScope { Level = IntrospectionLevel.NamesOnly }).ConfigureAwait(true);
            }

            var script = console.Text;
            var found = Sql.Analysis.SqlInspections.Inspect(script, console.Dialect, database);
            if (found.Count == 0)
            {
                _services.Notifications.Post(title, Loc.Instance["Inspect.None"], Core.Notifications.NotificationSeverity.Info, "inspections");
            }

            foreach (var problem in found)
            {
                var (message, fixLabel) = InspectionText(problem, console.Dialect);
                List<KeyValuePair<string, Action>> actions = problem.Fix is null ? [] : [new(fixLabel, () =>
                {
                    if (console.Text == script)
                    {
                        console.Text = script[..problem.Start] + problem.Fix + script[(problem.Start + problem.Length)..];
                    }
                })];
                _services.Notifications.Post(title, message, Core.Notifications.NotificationSeverity.Warning, "inspections", actions);
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _services.Notifications.Post(title, e.Message, Core.Notifications.NotificationSeverity.Error, "inspections");
        }
    }

    /// <summary>The message of an inspection and the label of its fix.</summary>
    private static (string Message, string FixLabel) InspectionText(Sql.Analysis.SqlInspection problem, Sdk.Dialects.SqlDialect dialect) => problem.Id switch
    {
        Sql.Analysis.SqlInspections.LoadBackslash => (Loc.Instance.Format("Inspect.LoadBackslash", problem.Subject), Loc.Instance["Inspect.UseSlashes"]),
        Sql.Analysis.SqlInspections.LoadRelative => (Loc.Instance.Format("Inspect.LoadRelative", problem.Subject), string.Empty),
        Sql.Analysis.SqlInspections.MySql8Syntax => (Loc.Instance.Format("Inspect.MySql8", problem.Subject, dialect.ServerVersion), string.Empty),
        Sql.Analysis.SqlInspections.FunctionSpace => (Loc.Instance.Format("Inspect.FunctionSpace", problem.Subject), Loc.Instance["Inspect.RemoveSpace"]),
        _ => (Loc.Instance.Format("Inspect.SelectProcedure", problem.Subject), Loc.Instance["Inspect.UseCall"]),
    };

    private DockerDatabaseViewModel Docker(string? id = null)
    {
        var document = new DockerDatabaseViewModel(_services, id);
        document.Started += (_, source) =>
        {
            if (DataSourceNodeOf(source) is { } node)
            {
                Factory.Explorer.Selected = node;
                node.IsExpanded = true;
            }
        };
        return document;
    }

    private ConnectionDiagnosticsViewModel Diagnostics(DataSource source, string? id = null)
    {
        var document = new ConnectionDiagnosticsViewModel(_services, source, id);
        document.CopyRequested += (_, text) => CopyToClipboard(text);
        return document;
    }

    /// <summary>How each tool tab comes back from the session: from its data source (null when it is gone) and its id.</summary>
    private static readonly Dictionary<string, Func<MainWindowViewModel, DataSource?, string, DudeDocument?>> ToolDocuments = new(StringComparer.Ordinal)
    {
        [BackupDocumentViewModel.KindName] = (w, source, id) => source is null ? null : w.Backup(source, id: id),
        [RestoreDocumentViewModel.KindName] = (w, source, id) => source is null ? null : w.Restore(source, id),
        [ConnectionDiagnosticsViewModel.KindName] = (w, source, id) => source is null ? null : w.Diagnostics(source, id),
        [DockerDatabaseViewModel.KindName] = (w, _, id) => w.Docker(id),
        [DebuggerDocumentViewModel.KindName] = (w, source, id) => source is not null && w._services.Drivers.Get(source.DriverId).Debugger is { } debugger
            && w.DataSourceNodeOf(source)?.Model?.Descendants().FirstOrDefault(r => r.Id is not null && r.Id == DebuggerDocumentViewModel.RoutineIdOf(id)
                && r.Kind is ObjectKind.Function or ObjectKind.Procedure) is { } routine ? w.Debugger(source, debugger, routine, id: id) : null,
        [TransferDocumentViewModel.KindName] = (w, source, id) => source is not null && TransferDocumentViewModel.TableOf(id) is { } table
            ? w.Wire(new TransferDocumentViewModel(w._services, source, table, [], [], id)) : null,
        [DesignDocumentViewModel.KindName] = (w, source, id) => source is not null && w._services.Drivers.Get(source.DriverId).Designer is { } designer
            && DesignDocumentViewModel.FormFromId(designer, id) is { } form ? w.Design(source, designer, form, id) : null,
    };

    /// <summary>Recreates a tool tab from the session.</summary>
    private DudeDocument? CreateToolDocument(string kind, string id) => ToolDocuments.TryGetValue(kind, out var create) ? create(this, DataSourceFor(id), id) : null;

}

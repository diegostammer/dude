using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.Core.Connections;
using Dude.Sdk.Metadata;
using Dude.Sdk.Modeling;
using Dude.Sdk.Sessions;
using Dude.Tools.Modeling;

namespace Dude.App.ViewModels;

/// <summary>
/// A database diagram: a model whose diagram shows tables of a live SQL Server database with their relationships. Tables
/// (and the tables related to them by foreign keys) are read from the database onto the diagram, and what the diagram
/// changes (new relationships, columns or tables) is saved back to the database.
/// </summary>
public sealed partial class ModelDocumentViewModel
{
    /// <summary>The database the diagram shows, or null for a model of its own.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLive))]
    public partial DataSource? LiveSource { get; set; }

    public bool IsLive => LiveSource is not null;

    /// <summary>Puts an image (PNG bytes) on the clipboard; set by the window.</summary>
    public Func<byte[], Task> CopyImage { get; set; } = _ => Task.CompletedTask;

    [ObservableProperty]
    public partial bool StatusIsError { get; set; }

    /// <summary>Tables of the live database by "schema.name", ignoring case.</summary>
    private static string Key(string? schema, string name) => $"{schema}.{name}";

    /// <summary>
    /// Reads <paramref name="tables"/> ("schema.name") of the live database into the model and onto the diagram shown;
    /// with <paramref name="related"/>, also the tables that reference them or that they reference. Returns how many
    /// tables came onto the diagram.
    /// </summary>
    public async Task<int> ShowTablesAsync(IEnumerable<string> tables, bool related)
    {
        ArgumentNullException.ThrowIfNull(tables);
        if (LiveSource is not { } source)
        {
            return 0;
        }

        SelectedPage = Diagram ?? Pages.OfType<DiagramViewModel>().First(); // the tables go onto the diagram shown, or the first
        var diagram = Diagram!.Diagram;
        var wanted = tables.ToHashSet(StringComparer.OrdinalIgnoreCase);
        try
        {
            await using var connection = await _services.Connections.OpenAsync(source, _services.DataSources).ConfigureAwait(true);
            if (related)
            {
                var keys = await MySqlQueries.TableAsync(connection.Session, """
                    SELECT OBJECT_SCHEMA_NAME(parent_object_id), OBJECT_NAME(parent_object_id), OBJECT_SCHEMA_NAME(referenced_object_id), OBJECT_NAME(referenced_object_id)
                    FROM sys.foreign_keys
                    """).ConfigureAwait(true);
                var around = wanted.ToList();
                foreach (var row in keys.Rows)
                {
                    var (child, parent) = (Key(row[0], row[1]), Key(row[2], row[3]));
                    if (around.Contains(child, StringComparer.OrdinalIgnoreCase))
                    {
                        wanted.Add(parent);
                    }

                    if (around.Contains(parent, StringComparer.OrdinalIgnoreCase))
                    {
                        wanted.Add(child);
                    }
                }
            }

            var shown = Model.AllTables().Select(t => Key(t.Schema.Name, t.Table.Name)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var items = await TablesAsync(connection, wanted.Where(t => !shown.Contains(t)).ToHashSet(StringComparer.OrdinalIgnoreCase)).ConfigureAwait(true);
            var count = 0;
            if (items.Count > 0)
            {
                var imported = await ReadAsync(connection, items).ConfigureAwait(true);
                Change(Loc.Instance["MsDiagram.AddTables"], () => count = Place(imported, diagram));
            }

            // Tables already in the model but not on this diagram come onto it as well.
            var missing = Model.AllTables().Where(t => wanted.Contains(Key(t.Schema.Name, t.Table.Name)) && !diagram.Figures.Any(f => f.ObjectId == t.Table.Id)).ToList();
            if (missing.Count > 0)
            {
                Change(Loc.Instance["MsDiagram.AddTables"], () => PlaceFigures(diagram, [.. missing.Select(t => t.Table.Id)]));
                count += missing.Count;
            }

            Status = Loc.Instance.Format("MsDiagram.Added", count);
            StatusIsError = false;
            return count;
        }
        catch (Exception e) when (e is InvalidOperationException or InvalidDataException or IOException or System.Data.Common.DbException or ConnectionException)
        {
            Status = e.Message;
            StatusIsError = true;
            return 0;
        }
    }

    /// <summary>The tables of the live database named in <paramref name="keys"/>, as its catalog lists them.</summary>
    private static async Task<List<DbObject>> TablesAsync(Connection connection, HashSet<string> keys)
    {
        if (keys.Count == 0)
        {
            return [];
        }

        var root = await ((ISchemaInspector)connection.Session).InspectAsync(InspectionScope.All).ConfigureAwait(true);
        // The inspectors of engines with database diagrams put tables in schemas.
        return [.. root.Descendants().Where(o => o.Kind == ObjectKind.Table && !o.IsSystem && keys.Contains(Key(o.Ancestor(ObjectKind.Schema)!.Name, o.Name)))];
    }

    /// <summary>The tables as a model of their own, read from their definitions.</summary>
    private Task<DataModel> ReadAsync(Connection connection, IReadOnlyList<DbObject> items) => ReadTablesAsync(Sql, connection.Session, items, Model);

    /// <summary>
    /// Tables of a database as a model of their own: from their definitions when the engine reads them so (SQL Server,
    /// through its parser), else from the catalog's details.
    /// </summary>
    internal static async Task<DataModel> ReadTablesAsync(IModelSql sql, IDbSession session, IReadOnlyList<DbObject> items, DataModel model)
    {
        if (await sql.ReadObjectsAsync(session, items).ConfigureAwait(true) is { } read)
        {
            return read;
        }

        var catalog = new DataModel { Name = model.Name, Engine = model.Engine, Schemas = [] };
        CatalogImport.Import(catalog, items, ConflictRule.Overwrite);
        return catalog;
    }

    /// <summary>Merges tables read from the database into the model and puts the new ones on the diagram shown.</summary>
    private int Place(DataModel imported, ModelDiagram diagram)
    {
        var before = Model.AllTables().Select(t => t.Table.Id).ToHashSet(StringComparer.Ordinal);
        CatalogImport.Merge(Model, imported, ConflictRule.Skip);
        var added = Model.AllTables().Select(t => t.Table.Id).Where(id => !before.Contains(id)).ToList();
        PlaceFigures(diagram, added);
        return added.Count;
    }

    /// <summary>
    /// Puts tables on a diagram: an empty diagram is arranged by the tables' keys, else the new tables go in a column to
    /// the right of what it shows.
    /// </summary>
    private void PlaceFigures(ModelDiagram diagram, IReadOnlyList<string> tableIds)
    {
        var empty = diagram.Figures.Count == 0;
        var x = empty ? 40 : diagram.Figures.Max(f => f.X + f.Width) + 60;
        var y = 40.0;
        foreach (var id in tableIds)
        {
            var figure = new DiagramFigure { Kind = FigureKind.Table, ObjectId = id, X = x, Y = y };
            diagram.Figures.Add(figure);
            y += 200;
        }

        if (empty)
        {
            DiagramScene.AutoArrange(Model, diagram);
        }
    }

    /// <summary>
    /// Saves what the diagram changed to the live database: the tables of the model are compared with the same tables of
    /// the database, and the differences (new tables, columns, keys and relationships) are applied to the database.
    /// </summary>
    [RelayCommand]
    public async Task SaveToDatabase()
    {
        if (LiveSource is not { } source)
        {
            return;
        }

        try
        {
            await using var connection = await _services.Connections.OpenAsync(source, _services.DataSources).ConfigureAwait(true);
            var items = await TablesAsync(connection, Model.AllTables().Select(t => Key(t.Schema.Name, t.Table.Name)).ToHashSet(StringComparer.OrdinalIgnoreCase)).ConfigureAwait(true);
            var database = items.Count == 0 ? new DataModel { Name = Model.Name, Engine = Model.Engine, Schemas = [] } : await ReadAsync(connection, items).ConfigureAwait(true);
            var differences = ModelSync.Compare(Model, database, Sql, Model.Schemas.Select(s => s.Name)).Where(d => d.Kind == "table").ToList();
            foreach (var difference in differences)
            {
                difference.Direction = SyncDirection.UpdateSource;
            }

            if (differences.Count == 0)
            {
                Status = Loc.Instance["Admin.NoChanges"];
                StatusIsError = false;
                return;
            }

            var script = ModelSync.SourceScript(Model, database, Sql, differences);
            await connection.Session.SetTransactionModeAsync(TransactionMode.Auto).ConfigureAwait(true);
            foreach (var batch in DesignDocumentViewModel.Batches(script, _services.Drivers.Get(source.DriverId).Dialect))
            {
                await foreach (var e in connection.Session.ExecuteAsync(batch, new ExecutionOptions { MaxRows = 1 }).ConfigureAwait(true))
                {
                    if (e is RequestCompleted { Error: { } error })
                    {
                        throw new InvalidOperationException(error.Text);
                    }
                }
            }

            LastSaveScript = script;
            Save();
            Status = Loc.Instance.Format("MsDiagram.Saved", differences.Count, source.Name);
            StatusIsError = false;
        }
        catch (Exception e) when (e is InvalidOperationException or InvalidDataException or IOException or System.Data.Common.DbException or ConnectionException)
        {
            Status = e.Message;
            StatusIsError = true;
        }
    }

    /// <summary>The script the last save to the database ran.</summary>
    public string LastSaveScript { get; private set; } = string.Empty;
}

/// <summary>The diagram's side of a database diagram: related tables and the diagram as an image on the clipboard.</summary>
public sealed partial class DiagramViewModel
{
    /// <summary>Adds the tables related by foreign keys to the selected tables (all tables shown when none is selected).</summary>
    [RelayCommand]
    public async Task AddRelatedTables()
    {
        var figures = SelectedFigures.Count > 0 ? SelectedFigures : Diagram.Figures;
        var tables = figures.Where(f => f.Kind == FigureKind.Table && f.ObjectId is not null && Model.Find(f.ObjectId) is ModelTable)
            .Select(f => $"{Model.SchemaOf(f.ObjectId!)!.Name}.{((ModelTable)Model.Find(f.ObjectId!)!).Name}").ToList();
        await _document.ShowTablesAsync(tables, related: true).ConfigureAwait(true);
    }

    /// <summary>Copies the diagram to the clipboard as an image (PNG).</summary>
    [RelayCommand]
    public async Task CopyImage()
    {
        var path = Path.Combine(Path.GetTempPath(), $"dude-diagram-{Guid.NewGuid():N}.png");
        try
        {
            SavePng(path);
            await _document.CopyImage(await File.ReadAllBytesAsync(path).ConfigureAwait(true)).ConfigureAwait(true);
            _document.Status = Loc.Instance["Model.Copied"];
        }
        finally
        {
            File.Delete(path);
        }
    }
}

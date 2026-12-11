using Dude.Core.Connections;
using Dude.Sdk.Editing;
using Dude.Sdk.Metadata;
using Dude.Sdk.Sessions;

namespace Dude.App.ViewModels;

/// <summary>The main window's side of the data tools: export and import tabs, and the data editor's links to other tables.</summary>
public sealed partial class MainWindowViewModel
{
    /// <summary>Connects a data editor to the window: prompts, confirmations, export, related tables and comparisons.</summary>
    private TableEditorViewModel Wire(TableEditorViewModel editor)
    {
        editor.AskText = Prompt.AskAsync;
        editor.Confirm = Confirm.AskAsync;
        editor.PickFile = PickFileAsync;
        editor.ImportFileRequested += async (_, path) =>
        {
            var import = OpenImport(editor.Source, editor.Table.Schema, editor.Table.Name);
            import.FilePath = path;
            await import.LoadAsync().ConfigureAwait(true);
        };
        editor.ExportRequested += (_, request) => OpenExport(request);
        editor.OpenTableRequested += (_, target) => OpenTableFiltered(editor.Source, target.Table, target.Where);
        editor.CompareRequested += (_, other) => OpenCompare(editor.Source, editor.Table, other);
        editor.MapRequested += (_, map) => Factory.OpenDocument(map);
        editor.XmlEditorRequested += (_, xml) => Factory.OpenDocument(Wire(xml));
        return editor;
    }

    /// <summary>Connects an XML editor to the window: the file picker for schemas.</summary>
    private XmlEditorViewModel Wire(XmlEditorViewModel xml)
    {
        xml.PickFile = PickFileAsync;
        return xml;
    }

    /// <summary>Opens a data editor at the row whose key has a value (a goto query magic without a column).</summary>
    public TableEditorViewModel OpenTableAtKey(DataSource source, TableRef table, object? value)
    {
        ArgumentNullException.ThrowIfNull(source);
        var editor = TableEditor(source, table);
        editor.FilterByKey(value);
        var opened = (TableEditorViewModel)Factory.OpenDocument(editor);
        if (opened != editor)
        {
            opened.FilterByKey(value);
            _ = opened.ReloadAsync();
        }

        return opened;
    }

    /// <summary>Opens a data editor showing only the rows matching a condition (a referenced or referencing row).</summary>
    public TableEditorViewModel OpenTableFiltered(DataSource source, TableRef table, string where)
    {
        ArgumentNullException.ThrowIfNull(source);
        var editor = TableEditor(source, table);
        editor.RestoreState(new Dictionary<string, string> { ["where"] = where });
        var opened = (TableEditorViewModel)Factory.OpenDocument(editor);
        if (opened != editor)
        {
            // The table was open already: show the rows there.
            opened.Where = where;
            _ = opened.ApplyFilterAsync();
        }

        return opened;
    }

    /// <summary>Opens the export dialog for rows (a table, a query result, a selection). The query console calls this for its results.</summary>
    public ExportViewModel OpenExport(ExportRequest request) =>
        (ExportViewModel)Factory.OpenDocument(new ExportViewModel(_services, request) { PickFile = PickFileAsync });

    /// <summary>Opens the import wizard for a data source, aimed at a table (or a new table in a schema).</summary>
    public ImportViewModel OpenImport(DataSource source, string? schema, string? table) =>
        (ImportViewModel)Factory.OpenDocument(new ImportViewModel(_services, source, schema, table) { PickFile = PickFileAsync });

    /// <summary>Asks the platform's file chooser for a file to write or to read.</summary>
    private async Task<string?> PickFileAsync(FileChoice choice)
    {
        if (FileDialogs is not { } dialogs)
        {
            return null;
        }

        return choice.Save
            ? await dialogs.SaveFileAsync(choice.Title, choice.SuggestedName).ConfigureAwait(true)
            : (await dialogs.OpenFilesAsync(choice.Title, multiple: false).ConfigureAwait(true)).FirstOrDefault();
    }

    /// <summary>Opens the comparison of two tables' rows.</summary>
    public CompareDataViewModel OpenCompare(DataSource source, TableRef left, TableRef right) =>
        (CompareDataViewModel)Factory.OpenDocument(new CompareDataViewModel(_services, source, left, right)
        {
            Copy = CopyToClipboard,
            OpenConsole = (target, sql) => OpenConsole(target, sql),
        });

    /// <summary>Explorer "Export data…": every row of the selected table or view.</summary>
    public void ExportObject(ExplorerNode? node)
    {
        if (node is ObjectNode objectNode && IsTableLike(objectNode))
        {
            // Several tables and views selected together are exported at once, one file each.
            var others = Factory.Explorer.SelectedObjects.Contains(objectNode)
                ? Factory.Explorer.SelectedObjects.Where(o => o != objectNode && IsTableLike(o)).Select(ExportRequestFor).ToList()
                : [];
            OpenExport(ExportRequestFor(objectNode) with { More = others });
        }
    }

    /// <summary>A table's reference: its schema (none on engines without schemas) and name.</summary>
    internal static TableRef TableOf(DbObject table) => new(table.Ancestor(ObjectKind.Schema)?.Name, table.Name);

    /// <summary>Every row of a table or view, for the export dialog.</summary>
    private ExportRequest ExportRequestFor(ObjectNode objectNode)
    {
        var dialect = _services.Drivers.Get(objectNode.Source.Source.DriverId).Dialect;
        var name = dialect.Qualify([.. objectNode.Model.Path.Skip(1)]);
        var columns = objectNode.Model.ChildrenOf(ObjectKind.Column).OrderBy(c => c.Column!.Position)
            .Select((c, i) => new ColumnInfo { Ordinal = i, Name = c.Name, TypeName = c.Column!.DataType }).ToList();
        var source = objectNode.EffectiveSource;
        var select = $"SELECT {dialect.ColumnList(columns.Select(c => c.Name))} FROM {name}";
        return new ExportRequest(source, name, columns, ct => TableRows.ReadAsync(_services, source, select, null, ct))
        {
            Table = TableOf(objectNode.Model),
        };
    }

    /// <summary>A data file dropped on a table or schema (explorer) or on a data editor's grid: the import wizard with that file read.</summary>
    public async Task<ImportViewModel?> ImportFileAsync(ExplorerNode? node, string path)
    {
        ImportInto(node);
        if (Factory.ActiveDocument is not ImportViewModel import)
        {
            return null;
        }

        import.FilePath = path;
        await import.LoadAsync().ConfigureAwait(true);
        return import;
    }

    /// <summary>Explorer "Import data…": into the selected table, or a new table in the selected schema.</summary>
    public void ImportInto(ExplorerNode? node)
    {
        if (node is not ObjectNode objectNode)
        {
            return;
        }

        var schema = objectNode.Model.Kind == ObjectKind.Schema ? objectNode.Model.Name : objectNode.Model.Ancestor(ObjectKind.Schema)?.Name;
        OpenImport(objectNode.EffectiveSource, schema, objectNode.Model.Kind == ObjectKind.Table ? objectNode.Model.Name : null);
    }
}

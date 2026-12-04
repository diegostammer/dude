using Dude.Core.Connections;
using Dude.Sdk.Backup;
using Dude.Sdk.Metadata;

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
        explorer.DesignRequested += (_, request) => Factory.OpenDocument(Design(request.Source, request.Designer, request.Form));
        explorer.TemplateRequested += (_, request) => OpenConsole(request.Source, request.Sql);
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

    /// <summary>Recreates a tool tab from the session.</summary>
    private DudeDocument? CreateToolDocument(string kind, string id) => (kind, DataSourceFor(id)) switch
    {
        (BackupDocumentViewModel.KindName, { } source) => Backup(source, id: id),
        (RestoreDocumentViewModel.KindName, { } source) => Restore(source, id),
        (ConnectionDiagnosticsViewModel.KindName, { } source) => Diagnostics(source, id),
        (DockerDatabaseViewModel.KindName, _) => Docker(id),
        (TransferDocumentViewModel.KindName, { } source) when TransferDocumentViewModel.TableOf(id) is { } table
            => Wire(new TransferDocumentViewModel(_services, source, table, [], [], id)),
        (DesignDocumentViewModel.KindName, { } source) when _services.Drivers.Get(source.DriverId).Designer is { } designer
            && DesignDocumentViewModel.FormFromId(designer, id) is { } form => Design(source, designer, form, id),
        _ => null,
    };

}

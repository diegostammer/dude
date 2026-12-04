using Dude.Core.Connections;
using Dude.Sdk.Backup;
using Dude.Sdk.Metadata;

namespace Dude.App.ViewModels;

/// <summary>The main window's side of the tools: backup and restore tabs.</summary>
public sealed partial class MainWindowViewModel
{
    private void WireTools()
    {
        var explorer = Factory.Explorer;
        explorer.SelectedNodeChanged += (_, _) => explorer.ToolSelectionChanged();
        explorer.ToolRequested += (_, request) => OpenTool(request);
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

    /// <summary>Recreates a tool tab from the session.</summary>
    private DudeDocument? CreateToolDocument(string kind, string id) => (kind, DataSourceFor(id)) switch
    {
        (BackupDocumentViewModel.KindName, { } source) => Backup(source, id: id),
        (RestoreDocumentViewModel.KindName, { } source) => Restore(source, id),
        _ => null,
    };

}

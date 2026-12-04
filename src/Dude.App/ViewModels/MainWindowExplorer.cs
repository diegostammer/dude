using Dude.Core.Connections;

namespace Dude.App.ViewModels;

/// <summary>The main window's side of the explorer: clipboard, DDL tabs, monitors and the properties panel.</summary>
public sealed partial class MainWindowViewModel
{
    private void WireExplorer()
    {
        var explorer = Factory.Explorer;
        explorer.CopyRequested += (_, text) => CopyToClipboard(text);
        explorer.DefinitionRequested += (_, request) => Factory.OpenDocument(Definition(request.Source, request.Title, request.Text));
        explorer.MonitorRequested += (_, request) => OpenMonitor(request.Source, request.Kind);
        explorer.RunInConsoleRequested += (_, request) => OpenConsole(request.Source, request.Sql, run: true);
        explorer.AskSecret = async title => (await Prompt.AskSecretAsync(title, canSave: false).ConfigureAwait(true))?.Text;
        explorer.SelectedNodeChanged += (_, node) => Factory.Properties.ShowNode(node, explorer.SelectedReference);
        Factory.ActiveChanged += (_, _) => MarkOpenObjects();
        Factory.DocumentClosed += (_, _) => MarkOpenObjects();
    }

    /// <summary>Tells the explorer which tables are open in tabs (shown in bold).</summary>
    private void MarkOpenObjects() =>
        Factory.Explorer.SetOpenObjects(Factory.OpenDocuments.OfType<TableEditorViewModel>().Select(t => (t.Source.Id, t.Table.Schema, t.Table.Name)));

    private DefinitionDocumentViewModel Definition(DataSource source, string name, string text, string? id = null)
    {
        var document = new DefinitionDocumentViewModel(_services, source, name, text, id);
        document.CopyRequested += (_, ddl) => CopyToClipboard(ddl);
        document.ConsoleRequested += (_, ddl) => OpenConsole(document.Source, ddl);
        return document;
    }

    private SessionsDocumentViewModel Sessions(DataSource source, string? id = null) =>
        new(_services, source, id) { Confirm = Confirm.AskAsync };

    /// <summary>Opens (or brings forward) the sessions or the dashboard of a data source's server.</summary>
    public MonitorDocument OpenMonitor(DataSource source, MonitorKind kind)
    {
        ArgumentNullException.ThrowIfNull(source);
        MonitorDocument document = kind == MonitorKind.Sessions ? Sessions(source) : new ServerDashboardViewModel(_services, source);
        return (MonitorDocument)Factory.OpenDocument(document);
    }
}

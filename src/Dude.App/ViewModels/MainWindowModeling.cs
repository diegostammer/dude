using System.Collections.ObjectModel;
using Dude.App.Localization;
using Dude.Core.Connections;
using Dude.Sdk.Metadata;
using Dude.Tools.Modeling;

namespace Dude.App.ViewModels;

/// <summary>The main window's side of modeling: model files and the table designer of live tables.</summary>
public partial class MainWindowViewModel
{
    /// <summary>A model tab with the window's questions, clipboard and script tabs.</summary>
    private ModelDocumentViewModel Model(string path, string? id = null, string? engine = null) => new(_services, path, id, engine)
    {
        AskPath = AskPathAsync,
        AskText = (title, text) => Prompt.AskAsync(title, text),
        CopyText = CopyToClipboard,
        CopyImage = CopyImageToClipboard,
        OpenScript = text => NewFile().Text = text,
    };

    /// <summary>
    /// Opens the database diagram of a SQL Server database (a model kept with DUDE's data, one per data source and
    /// database) and shows <paramref name="tables"/> on it.
    /// </summary>
    public async Task<ModelDocumentViewModel> OpenDatabaseDiagramAsync(DataSource target, IReadOnlyList<string> tables)
    {
        ArgumentNullException.ThrowIfNull(target);
        var name = string.Concat($"{target.Name} - {target.Database}".Select(c => Path.GetInvalidFileNameChars().Contains(c) || c is '/' or '\\' or ':' ? '_' : c));
        var folder = Path.Combine(_services.Paths.Data, "diagrams");
        Directory.CreateDirectory(folder);
        var document = OpenModel(Path.Combine(folder, name + ModelFile.Extension), target.DriverId);
        document.LiveSource = target;
        document.SelectedPage = document.Pages.OfType<DiagramViewModel>().FirstOrDefault() ?? document.SelectedPage;
        await document.ShowTablesAsync(tables, related: false).ConfigureAwait(true);
        return document;
    }

    /// <summary>Opens a model file (made for <paramref name="engine"/>, MySQL by default, when it does not exist yet).</summary>
    public ModelDocumentViewModel OpenModel(string path, string? engine = null) => (ModelDocumentViewModel)Factory.OpenDocument(Model(Path.GetFullPath(path), engine: engine));

    /// <summary>
    /// Asks where a new model goes and, when <paramref name="askEngine"/>, which engine it targets (a model made from a
    /// database takes the database's), then opens it.
    /// </summary>
    public async Task<ModelDocumentViewModel?> NewModelAsync(bool askEngine = true)
    {
        var folder = _services.Workspaces.Current?.Directory ?? "~";
        var start = Path.Combine(folder, "model" + ModelFile.Extension);
        if (await AskPathAsync(Loc.Instance["Model.NewModel"], start).ConfigureAwait(true) is not { } answer)
        {
            return null;
        }

        string? engine = null;
        if (askEngine)
        {
            var engines = _services.Drivers.All.Where(d => d.ModelSql is not null).OrderBy(d => d.Info.Id, StringComparer.Ordinal).ToList();
            var choice = await Choice.AskAsync(Loc.Instance["Model.NewModel"], Loc.Instance["Model.ChooseEngine"], [.. engines.Select(d => d.ModelSql!.EngineName), Loc.Instance["Common.Cancel"]])
                .ConfigureAwait(true);
            if (choice >= engines.Count)
            {
                return null;
            }

            engine = engines[choice].Info.Id;
        }

        var path = Dude.Core.Platform.PathInput.Expand(answer, _services.Platform);
        return OpenModel(path.EndsWith(ModelFile.Extension, StringComparison.OrdinalIgnoreCase) ? path : path + ModelFile.Extension, engine);
    }

    /// <summary>Asks for a model file and opens it (a path that does not exist is reported, not made).</summary>
    public async Task<ModelDocumentViewModel?> OpenModelAsync()
    {
        var folder = _services.Workspaces.Current?.Directory ?? "~";
        if (await AskPathAsync(Loc.Instance["Cmd.OpenModel"], folder + Path.DirectorySeparatorChar).ConfigureAwait(true) is not { } answer)
        {
            return null;
        }

        return OpenExistingModel(Dude.Core.Platform.PathInput.Expand(answer, _services.Platform));
    }

    /// <summary>Asks where a new model goes, then opens it with reverse engineering from a database ready.</summary>
    public async Task<ModelDocumentViewModel?> ModelFromDatabaseAsync()
    {
        var model = await NewModelAsync(askEngine: false).ConfigureAwait(true);
        model?.ReverseFromDatabase();
        return model;
    }

    /// <summary>The models opened lately, for the File menu.</summary>
    public ObservableCollection<RecentModelItem> RecentModels { get; } = [];

    private void RefreshRecentModels()
    {
        RecentModels.Clear();
        foreach (var entry in _services.Settings.Current.RecentModels)
        {
            RecentModels.Add(new RecentModelItem(entry, path => OpenExistingModel(path)));
        }
    }

    /// <summary>Opens a model file that exists; a missing one is reported and taken off the recent models.</summary>
    public ModelDocumentViewModel? OpenExistingModel(string path)
    {
        if (File.Exists(path))
        {
            return OpenModel(path);
        }

        _services.Notifications.Post(Loc.Instance["Cmd.OpenModel"], Loc.Instance.Format("File.NotFound", path), Dude.Core.Notifications.NotificationSeverity.Warning, "model");
        _services.ForgetModel(Path.GetFullPath(path));
        return null;
    }

    /// <summary>A live table in the table designer: Applied refreshes the explorer, the console button opens the script.</summary>
    private TableDesignDocumentViewModel TableDesign(DataSource source, string schema, string? table, string? id = null)
    {
        var document = new TableDesignDocumentViewModel(_services, source, schema, table, id)
        {
            Metadata = () => DataSourceNodeOf(source) is { } node ? (node.Model, node.Server) : default,
        };
        document.ConsoleRequested += (_, sql) => OpenConsole(document.Source, sql);
        document.AskPath = AskPathAsync;
        document.Applied += async (_, _) =>
        {
            if (DataSourceNodeOf(document.Source) is { IsExpanded: true } node)
            {
                await node.RefreshAsync().ConfigureAwait(true);
            }
        };
        _ = document.Load();
        return document;
    }

    /// <summary>Tables of engines with a model (MySQL, MariaDB, SQL Server) open in the table designer; other objects in their form.</summary>
    private DudeDocument DesignDocument(DesignRequest request)
    {
        if (request.Form.Kind == "table" && _services.Drivers.Get(request.Source.DriverId).ModelSql is not null)
        {
            var place = request.Form.Target ?? request.Form.Context;
            var schema = place?.Kind == ObjectKind.Schema ? place.Name : place?.Ancestor(ObjectKind.Schema)?.Name ?? request.Source.Database ?? string.Empty;
            return TableDesign(request.Source, schema, request.Form.Target?.Name);
        }

        return Design(request.Source, request.Designer, request.Form);
    }
}

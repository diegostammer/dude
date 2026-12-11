using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dock.Model.Mvvm.Controls;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.Core.Connections;
using Dude.Tools.SqlServer;

namespace Dude.App.ViewModels;

/// <summary>What a row of the Projects tree is.</summary>
public enum SqlNodeKind
{
    Project,
    Folder,
    File,
    References,
    Reference,
}

/// <summary>A row of the Projects tree: a project, one of its folders or files, or a database reference.</summary>
public sealed partial class SqlProjectNode(SqlProjectsToolViewModel owner, SqlProject project, SqlNodeKind kind, string label, string? path = null) : ObservableObject
{
    public SqlProjectsToolViewModel Owner { get; } = owner;

    public SqlProject Project { get; } = project;

    public SqlNodeKind Kind { get; } = kind;

    public string Label { get; } = label;

    /// <summary>The file's or folder's path relative to the project (empty for the project itself).</summary>
    public string? Path { get; } = path;

    /// <summary>The reference a reference row stands for.</summary>
    public SqlReference? Reference { get; init; }

    public ObservableCollection<SqlProjectNode> Children { get; } = [];

    [ObservableProperty]
    public partial bool IsExpanded { get; set; }

    public bool IsProject => Kind == SqlNodeKind.Project;

    public bool IsFile => Kind == SqlNodeKind.File;

    public bool CanAdd => Kind is SqlNodeKind.Project or SqlNodeKind.Folder;

    public bool IsReference => Kind == SqlNodeKind.Reference;

    public bool IsExcluded => IsFile && Project.IsExcluded(Path!);

    /// <summary>A .sql file whose first statement creates a table: the table designer can edit it.</summary>
    public bool IsTable => IsFile && Path!.EndsWith(".sql", StringComparison.OrdinalIgnoreCase)
        && File.ReadAllText(Project.PathOf(Path)).TrimStart().StartsWith("CREATE TABLE", StringComparison.OrdinalIgnoreCase);

    public string ExcludeHeader => Loc.Instance[IsExcluded ? "SqlProj.Include" : "SqlProj.Exclude"];

    /// <summary>The item templates, for the Add menu.</summary>
    public IReadOnlyList<SqlTemplateChoice> Templates => [.. SqlItemTemplates.All.Select(t => new SqlTemplateChoice(this, t))];

    public string Icon => Kind == SqlNodeKind.Project ? "Package"
        : Kind == SqlNodeKind.Folder ? "Folder"
        : Kind is SqlNodeKind.References or SqlNodeKind.Reference ? "Link"
        : IsExcluded ? "EyeOff" : "FileCode";
}

/// <summary>An item template offered in a node's Add menu.</summary>
public sealed record SqlTemplateChoice(SqlProjectNode Node, SqlItemTemplate Template)
{
    /// <summary>The templates named like the designer's object kinds; the others have names of their own.</summary>
    private static readonly HashSet<string> DesignKinds = new(StringComparer.Ordinal) { "Table", "View", "Procedure", "Trigger", "Index", "Schema", "Sequence", "User", "Role" };

    public string Name => Loc.Instance[DesignKinds.Contains(Template.Id) ? "Design.Template." + Template.Id.ToLowerInvariant() : "SqlProj.Template." + Template.Id];
}

/// <summary>
/// Projects (left tool window): SDK-style SQL projects (.sqlproj) as a tree of their folders, files and database
/// references; items are added from templates, files left out of the build or put back, tables edited in the table
/// designer; a project builds into a .dacpac (its problems listed below the tree, a double click opening the file at
/// the line), publishes, compares and has its properties. Comparison (.scmp) and publish profile (.publish.xml) files
/// open their tools.
/// </summary>
public sealed partial class SqlProjectsToolViewModel : Tool
{
    public const string ToolId = "sqlprojects";

    private readonly AppServices _services;

    public SqlProjectsToolViewModel(AppServices services)
    {
        _services = services;
        Id = ToolId;
        Title = Loc.Instance["SqlProj.Title"];
        CanClose = false;
    }

    public ObservableCollection<SqlProjectNode> Roots { get; } = [];

    public ObservableCollection<SqlProblem> Problems { get; } = [];

    [ObservableProperty]
    public partial SqlProjectNode? Selected { get; set; }

    [ObservableProperty]
    public partial SqlProblem? SelectedProblem { get; set; }

    [ObservableProperty]
    public partial string? Status { get; private set; }

    [ObservableProperty]
    public partial bool StatusIsError { get; private set; }

    [ObservableProperty]
    public partial bool IsBusy { get; private set; }

    /// <summary>File pickers (set by the window).</summary>
    public IFileDialogs? Dialogs { get; set; }

    /// <summary>Asks for a name (title, initial text); null when cancelled.</summary>
    public Func<string, string, Task<string?>>? AskText { get; set; }

    /// <summary>Asks to choose one of the options; the answer's index (the last option is cancel).</summary>
    public Func<string, string, IReadOnlyList<string>, Task<int>>? Choose { get; set; }

    /// <summary>Opens a file in an editor tab at a line (0 for none).</summary>
    public Action<string, int> OpenFile { get; set; } = (_, _) => { };

    /// <summary>Opens a tab.</summary>
    public Action<DudeDocument> OpenDocument { get; set; } = _ => { };

    /// <summary>The open projects.</summary>
    public IEnumerable<SqlProject> Projects => Roots.Select(r => r.Project);

    /// <summary>The project of the selection (a node stays selected while a project is open).</summary>
    public SqlProject? Current => Selected?.Project;

    private void Say(string text, bool error = false)
    {
        Status = text;
        StatusIsError = error;
    }

    /// <summary>Opens a project file (again: it is read anew).</summary>
    public SqlProject Open(string path)
    {
        var project = SqlProject.Load(path);
        Show(project);
        return project;
    }

    /// <summary>Reads a project's tree again (after its files changed).</summary>
    public void Refresh(SqlProject project) => Show(SqlProject.Load(project.FilePath));

    /// <summary>Shows a project's tree in place of the one already open from its file, or as a new root.</summary>
    private void Show(SqlProject project)
    {
        var index = Roots.ToList().FindIndex(r => string.Equals(r.Project.FilePath, project.FilePath, StringComparison.OrdinalIgnoreCase));
        var root = Build(project);
        if (index >= 0)
        {
            Roots[index] = root;
        }
        else
        {
            Roots.Add(root);
        }

        Selected = root;
    }

    private SqlProjectNode Build(SqlProject project)
    {
        var root = new SqlProjectNode(this, project, SqlNodeKind.Project, project.Name, string.Empty) { IsExpanded = true };
        var references = new SqlProjectNode(this, project, SqlNodeKind.References, Loc.Instance["SqlProj.References"]);
        foreach (var reference in project.References)
        {
            references.Children.Add(new SqlProjectNode(this, project, SqlNodeKind.Reference, reference.Name) { Reference = reference });
        }

        root.Children.Add(references);
        foreach (var file in project.Files())
        {
            var parent = root;
            var parts = file.Split('/');
            for (var i = 0; i < parts.Length - 1; i++)
            {
                var folder = string.Join('/', parts[..(i + 1)]);
                var existing = parent.Children.FirstOrDefault(c => c.Kind == SqlNodeKind.Folder && c.Path == folder);
                if (existing is null)
                {
                    existing = new SqlProjectNode(this, project, SqlNodeKind.Folder, parts[i], folder);
                    parent.Children.Add(existing);
                }

                parent = existing;
            }

            parent.Children.Add(new SqlProjectNode(this, project, SqlNodeKind.File, parts[^1], file));
        }

        return root;
    }

    [RelayCommand]
    public async Task NewProjectAsync()
    {
        if (Dialogs is null || AskText is null || await Dialogs.OpenFolderAsync(Loc.Instance["SqlProj.New"]).ConfigureAwait(true) is not { } folder
            || await AskText(Loc.Instance["SqlProj.New"], Loc.Instance["SqlProj.NewName"]).ConfigureAwait(true) is not { Length: > 0 } name)
        {
            return;
        }

        try
        {
            var project = SqlProject.Create(System.IO.Path.Combine(folder, name), name, SqlPlatform.Default);
            Open(project.FilePath);
            Say(Loc.Instance.Format("SqlProj.Created", project.FilePath));
        }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException)
        {
            Say(e.Message, true);
        }
    }

    [RelayCommand]
    public async Task OpenProjectAsync()
    {
        if (Dialogs is not null && await Dialogs.OpenFilesAsync(Loc.Instance["SqlProj.Open"], false).ConfigureAwait(true) is [var path, ..])
        {
            try
            {
                Open(path);
                Say(string.Empty);
            }
            catch (Exception e) when (e is IOException or System.Xml.XmlException or InvalidDataException)
            {
                Say(e.Message, true);
            }
        }
    }

    /// <summary>Creates a project from a database: its objects become files, one per object, in folders by schema and type.</summary>
    [RelayCommand]
    public async Task ProjectFromDatabaseAsync()
    {
        var sources = SqlServerTools.Sources(_services);
        if (Choose is null || AskText is null || Dialogs is null)
        {
            return;
        }

        if (sources.Count == 0)
        {
            Say(Loc.Instance["SqlTools.NoSources"], true);
            return;
        }

        var choice = await Choose(Loc.Instance["SqlProj.FromDatabase"], Loc.Instance["SqlTools.ChooseSource"], [.. sources.Select(s => s.Name), Loc.Instance["Common.Cancel"]]).ConfigureAwait(true);
        if (choice >= sources.Count
            || await AskText(Loc.Instance["SqlProj.FromDatabase"], Loc.Instance["DataSource.Database"]).ConfigureAwait(true) is not { Length: > 0 } database
            || await Dialogs.OpenFolderAsync(Loc.Instance["SqlProj.FromDatabase"]).ConfigureAwait(true) is not { } folder)
        {
            return;
        }

        await RunAsync(async () =>
        {
            var source = sources[choice];
            var platform = SqlPlatform.Default;
            var project = await SqlServerTools.WithConnectionAsync(_services, source, database,
                connection => DacTasks.ExtractProjectAsync(connection, database, System.IO.Path.Combine(folder, database), database, platform)).ConfigureAwait(true);
            project.Connections.Add(new ProjectConnection(source.Id, database));
            project.Save();
            Open(project.FilePath);
            return Loc.Instance.Format("SqlProj.Created", project.FilePath);
        }).ConfigureAwait(true);
    }

    /// <summary>Adds an item from a template to a project or folder, asking its name.</summary>
    [RelayCommand]
    public async Task AddItemAsync(SqlTemplateChoice choice)
    {
        ArgumentNullException.ThrowIfNull(choice);
        if (AskText is null || await AskText(choice.Name, Loc.Instance["SqlProj.ItemName"]).ConfigureAwait(true) is not { Length: > 0 } name)
        {
            return;
        }

        var node = choice.Node;
        var (schema, item) = name.Split('.', 2) is [var s, var n] ? (s, n) : ("dbo", name);
        try
        {
            var file = SqlItemTemplates.Add(node.Project, choice.Template, item, schema, node.Kind == SqlNodeKind.Folder ? node.Path : null);
            Refresh(node.Project);
            OpenFile(node.Project.PathOf(file), 0);
            Say(Loc.Instance.Format("SqlProj.Added", file));
        }
        catch (Exception e) when (e is IOException or ArgumentException)
        {
            Say(e.Message, true);
        }
    }

    /// <summary>Opens a file of a project: comparisons and publish profiles in their tools, the rest in an editor.</summary>
    [RelayCommand]
    public void OpenNode(SqlProjectNode? node)
    {
        if (node is not { IsFile: true })
        {
            return;
        }

        var path = node.Project.PathOf(node.Path!);
        if (path.EndsWith(SqlSchemaComparison.Extension, StringComparison.OrdinalIgnoreCase))
        {
            OpenComparison(path);
        }
        else if (path.EndsWith(PublishProfile.Extension, StringComparison.OrdinalIgnoreCase))
        {
            OpenDocument(new SqlPublishViewModel(_services, node.Project, path));
        }
        else
        {
            OpenFile(path, 0);
        }
    }

    /// <summary>Opens a saved comparison (set by the window).</summary>
    public Action<string> OpenComparison { get; set; } = _ => { };

    /// <summary>Opens a comparison of a project with a database (set by the window).</summary>
    public Action<SqlProject> CompareProject { get; set; } = _ => { };

    [RelayCommand]
    public void ToggleExcluded(SqlProjectNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        node.Project.SetExcluded(node.Path!, !node.IsExcluded);
        node.Project.Save();
        Refresh(node.Project);
    }

    [RelayCommand]
    public void DesignTable(SqlProjectNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        try
        {
            OpenDocument(new SqlTableDesignViewModel(node.Project.PathOf(node.Path!)));
        }
        catch (InvalidDataException e)
        {
            Say(e.Message, true);
        }
    }

    [RelayCommand]
    public void RemoveReference(SqlProjectNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        node.Project.References.Remove(node.Reference!);
        node.Project.Save();
        Refresh(node.Project);
    }

    [RelayCommand]
    public void CloseProject(SqlProjectNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        Roots.Remove(Roots.First(r => r.Project == node.Project));
        Selected = Roots.FirstOrDefault();
    }

    /// <summary>Builds the project into its .dacpac; the problems are listed.</summary>
    [RelayCommand]
    public Task BuildAsync(SqlProjectNode? node) => BuildProjectAsync(node?.Project ?? Current);

    /// <summary>Builds a project; true when the dacpac was written.</summary>
    public async Task<bool> BuildProjectAsync(SqlProject? project)
    {
        if (project is null)
        {
            Say(Loc.Instance["SqlProj.NoProject"], true);
            return false;
        }

        var built = false;
        await RunAsync(async () =>
        {
            Problems.Clear();
            var result = await SqlProjectBuilder.BuildAsync(project, SqlServerTools.Library!).ConfigureAwait(true);
            foreach (var problem in result.Problems)
            {
                Problems.Add(problem);
            }

            built = result.Succeeded;
            if (!built)
            {
                throw new InvalidOperationException(Loc.Instance.Format("SqlProj.BuildFailed", result.Problems.Count(p => p.IsError)));
            }

            return Loc.Instance.Format("SqlProj.Built", result.Dacpac);
        }).ConfigureAwait(true);
        return built;
    }

    [RelayCommand]
    public void Publish(SqlProjectNode? node) => WithProject(node, project => OpenDocument(new SqlPublishViewModel(_services, project)));

    [RelayCommand]
    public void Compare(SqlProjectNode? node) => WithProject(node, CompareProject);

    [RelayCommand]
    public void Properties(SqlProjectNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        OpenDocument(new SqlProjectPropertiesViewModel(_services, node.Project, () => Refresh(node.Project)) { Dialogs = Dialogs });
    }

    [RelayCommand]
    public void DataTierTasks()
    {
        var document = new SqlDacViewModel(_services) { Dialogs = Dialogs };
        document.Storage.AskText = AskText;
        OpenDocument(document);
    }

    /// <summary>Works on the node's project (from its menu) or the selected one (from the toolbar).</summary>
    private void WithProject(SqlProjectNode? node, Action<SqlProject> work)
    {
        if ((node?.Project ?? Current) is { } project)
        {
            work(project);
        }
        else
        {
            Say(Loc.Instance["SqlProj.NoProject"], true);
        }
    }

    partial void OnSelectedProblemChanged(SqlProblem? value)
    {
        if (value is not null && Current is { } project && value.File.Length > 0)
        {
            OpenFile(project.PathOf(value.File), value.Line);
        }
    }

    /// <summary>Runs DacFx work with the busy flag and the status line (DacFx first downloaded when the user agrees).</summary>
    private async Task RunAsync(Func<Task<string>> work)
    {
        IsBusy = true;
        Say(Loc.Instance["SqlTools.Working"]);
        try
        {
            if (!await SqlServerTools.ReadyAsync(_services).ConfigureAwait(true))
            {
                Say(Loc.Instance["SqlTools.Declined"], true);
                return;
            }

            Say(await work().ConfigureAwait(true));
        }
        catch (Exception e) when (SqlServerTools.Recoverable(e))
        {
            Say(e.Message, true);
        }
        finally
        {
            IsBusy = false;
        }
    }
}

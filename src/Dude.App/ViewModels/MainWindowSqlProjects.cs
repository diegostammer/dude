using Dude.App.Localization;
using Dude.App.Services;
using Dude.Core.Commands;
using Dude.Tools.SqlServer;

namespace Dude.App.ViewModels;

/// <summary>The commands of the SQL Server project tools.</summary>
public static class SqlProjectCommands
{
    public const string Show = "view.sqlProjects";

    public const string Compare = "sqlserver.schemaCompare";

    public const string DataTier = "sqlserver.dataTier";

    public static void Register(AppServices services, Func<MainWindowViewModel> active)
    {
        ArgumentNullException.ThrowIfNull(services);
        var loc = Loc.Instance;
        services.Commands.Register(new CommandDefinition(Show, loc["SqlProj.Title"], loc["Cat.View"], () => active().ShowTool(SqlProjectsToolViewModel.ToolId))
        {
            Keywords = ["sqlproj", "database project", "dacpac", "sql server"],
        });
        services.Commands.Register(new CommandDefinition(Compare, loc["SqlCmp.Command"], loc["Cat.Database"], () => active().OpenSqlCompare())
        {
            Keywords = ["scmp", "schema compare", "sql server", "dacpac"],
        });
        services.Commands.Register(new CommandDefinition(DataTier, loc["Dac.Title"], loc["Cat.Database"], () => active().Factory.SqlProjects.DataTierTasks())
        {
            Keywords = ["dacpac", "bacpac", "extract", "deploy", "copy database", "upgrade assessment", "sql server"],
        });
    }
}

/// <summary>The Projects tool window and the SQL Server files it opens.</summary>
public sealed partial class MainWindowViewModel
{
    private void WireSqlProjects()
    {
        var projects = Factory.SqlProjects;
        projects.Dialogs = new LateFileDialogs(() => FileDialogs);
        projects.AskText = (title, text) => Prompt.AskAsync(title, text);
        projects.Choose = Choice.AskAsync;
        projects.OpenFile = OpenAtLine;
        projects.OpenDocument = document => Factory.OpenDocument(document is SqlPublishViewModel publish ? Dialogged(publish) : document);
        projects.OpenComparison = path => OpenSqlCompare(scmp: path);
        projects.CompareProject = project => OpenSqlCompare(project);
    }

    private SqlPublishViewModel Dialogged(SqlPublishViewModel publish)
    {
        publish.Dialogs = Factory.SqlProjects.Dialogs;
        return publish;
    }

    private void OpenAtLine(string path, int line)
    {
        OpenFiles([path]);
        if (line > 0 && Factory.ActiveDocument is FileDocumentViewModel file)
        {
            file.GoTo(line.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
    }

    /// <summary>Opens a SQL Server schema comparison (of a project, or read from a .scmp file).</summary>
    public SchemaCompareViewModel OpenSqlCompare(SqlProject? project = null, string? scmp = null)
    {
        var compare = SchemaCompareViewModel.ForSqlServer(_services, project, scmp);
        compare.Copy = CopyToClipboard;
        compare.SaveFile = (title, name) => FileDialogs?.SaveFileAsync(title, name) ?? Task.FromResult<string?>(null);
        compare.OpenFile = PickFile;
        compare.Confirm = Confirm.AskAsync;
        compare.Left.PickFile = () => PickFile(Loc.Instance["SchemaCompare.Browse"]);
        compare.Right.PickFile = () => PickFile(Loc.Instance["SchemaCompare.Browse"]);
        compare.ProjectChanged = path =>
        {
            if (Factory.SqlProjects.Projects.FirstOrDefault(p => string.Equals(p.FilePath, path, StringComparison.OrdinalIgnoreCase)) is { } changed)
            {
                Factory.SqlProjects.Refresh(changed);
            }
        };
        Factory.OpenDocument(compare);
        return compare;
    }

    private async Task<string?> PickFile(string title) =>
        FileDialogs is { } dialogs && await dialogs.OpenFilesAsync(title, false).ConfigureAwait(true) is [var file, ..] ? file : null;

    /// <summary>Opens a SQL project in the Projects tool, a comparison or a publish profile in its tool; false for other files.</summary>
    /// <summary>Opens the SQL projects of a Visual Studio solution in the Projects tool (a solution without any says so).</summary>
    private void OpenSolution(string path)
    {
        try
        {
            var projects = SqlSolution.Projects(path);
            foreach (var project in projects)
            {
                Factory.SqlProjects.Open(project);
            }

            if (projects.Count == 0)
            {
                _services.Notifications.Post(Path.GetFileName(path), Loc.Instance["SqlProj.NoProjectsInSolution"], Dude.Core.Notifications.NotificationSeverity.Warning, "files");
                return;
            }

            ShowTool(SqlProjectsToolViewModel.ToolId);
        }
        catch (Exception e) when (e is IOException or System.Xml.XmlException)
        {
            _services.Notifications.Post(Path.GetFileName(path), e.Message, Dude.Core.Notifications.NotificationSeverity.Error, "files");
        }
    }

    private bool OpenSqlServerFile(string path)
    {
        if (path.EndsWith(SqlProject.Extension, StringComparison.OrdinalIgnoreCase))
        {
            Factory.SqlProjects.Open(path);
            ShowTool(SqlProjectsToolViewModel.ToolId);
            return true;
        }

        if (SqlSolution.Handles(path))
        {
            OpenSolution(path);
            return true;
        }

        if (path.EndsWith(SqlSchemaComparison.Extension, StringComparison.OrdinalIgnoreCase))
        {
            OpenSqlCompare(scmp: path);
            return true;
        }

        if (path.EndsWith(SqlPlanViewModel.Extension, StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                Factory.OpenDocument(WirePlan(SqlPlanViewModel.Open(path)));
            }
            catch (Exception e) when (e is System.Xml.XmlException or InvalidOperationException)
            {
                _services.Notifications.Post(Path.GetFileName(path), Loc.Instance["SqlPlan.NotAPlan"], Dude.Core.Notifications.NotificationSeverity.Error, "files");
            }

            return true;
        }

        if (path.EndsWith(PublishProfile.Extension, StringComparison.OrdinalIgnoreCase) && Factory.SqlProjects.Current is { } project)
        {
            Factory.OpenDocument(Dialogged(new SqlPublishViewModel(_services, project, path)));
            return true;
        }

        return false;
    }

    /// <summary>File pickers that are the window's at the time of asking (tests set them after the window is built).</summary>
    private sealed class LateFileDialogs(Func<IFileDialogs?> dialogs) : IFileDialogs
    {
        public Task<IReadOnlyList<string>> OpenFilesAsync(string title, bool multiple) => dialogs()?.OpenFilesAsync(title, multiple) ?? Task.FromResult<IReadOnlyList<string>>([]);

        public Task<string?> OpenFolderAsync(string title) => dialogs()?.OpenFolderAsync(title) ?? Task.FromResult<string?>(null);

        public Task<string?> SaveFileAsync(string title, string suggestedName) => dialogs()?.SaveFileAsync(title, suggestedName) ?? Task.FromResult<string?>(null);
    }
}

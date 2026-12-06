using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using Dude.Tools.SqlServer;
using static Dude.App.Tests.ConnectionUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// Edges of the SQL projects tool that its end-to-end test does not reach: commands with no dialogs to ask through,
/// a project from a database with no SQL Server data source, an item whose name was not given, and a build with no
/// project.
/// </summary>
public sealed class SqlProjectsEdgeTests
{
    [AvaloniaFact]
    public async Task Commands_without_dialogs_sources_a_name_or_a_project_do_nothing_or_say_why()
    {
        using var h = new Harness();
        var tool = new SqlProjectsToolViewModel(h.Services);

        // Not wired to the window yet: nothing to ask the user with.
        await tool.ProjectFromDatabaseAsync();
        tool.Choose = (_, _, _) => Task.FromResult(0);
        await tool.ProjectFromDatabaseAsync();
        tool.AskText = (_, _) => Task.FromResult<string?>(null);
        await tool.ProjectFromDatabaseAsync();
        tool.Status.ShouldBeNull();

        // No SQL Server data source to take the database from.
        tool.Dialogs = new FakeFileDialogs();
        await tool.ProjectFromDatabaseAsync();
        tool.Status.ShouldBe(T("SqlTools.NoSources"));
        tool.StatusIsError.ShouldBeTrue();

        // An item whose name the user did not give is not added.
        var folder = Directory.CreateTempSubdirectory("dude-sqlproj").FullName;
        try
        {
            var project = SqlProject.Create(folder, "shop", SqlPlatform.ForMajorVersion(16));
            var node = new SqlProjectNode(tool, project, SqlNodeKind.Project, "shop");
            await tool.AddItemAsync(node.Templates[0]);
            Directory.GetFiles(folder, "*.sql", SearchOption.AllDirectories).ShouldBeEmpty();

            // A publish profile saved with no data source chosen names none.
            var dialogs = new FakeFileDialogs();
            var publish = new SqlPublishViewModel(h.Services, project) { Dialogs = dialogs };
            publish.Source.ShouldBeNull();
            dialogs.SaveAs.Enqueue(Path.Combine(folder, "shop" + PublishProfile.Extension));
            await publish.SaveProfileAsync();
            PublishProfile.Load(Path.Combine(folder, "shop" + PublishProfile.Extension)).DataSourceId.ShouldBeNull();

            // Publishing without DacFx, its licence not accepted: nothing runs.
            var kept = SqlServerTools.Library;
            try
            {
                SqlServerTools.Library = new DacFxLibrary(Path.Combine(h.Root, "no-dacfx"), useBundled: false);
                h.Services.ConfirmAction = null;
                publish.Source = h.Services.DataSources.Save(new Dude.Core.Connections.DataSource { Name = "Ms", DriverId = "sqlserver", Host = "127.0.0.1" });
                await publish.GenerateScriptAsync();
                publish.Status.ShouldBe(T("SqlTools.Declined"));
                publish.StatusIsError.ShouldBeTrue();
            }
            finally
            {
                SqlServerTools.Library = kept;
            }
        }
        finally
        {
            Directory.Delete(folder, true);
        }

        // A build with no project.
        (await tool.BuildProjectAsync(null)).ShouldBeFalse();
        tool.Status.ShouldBe(T("SqlProj.NoProject"));
        tool.StatusIsError.ShouldBeTrue();
    }
}

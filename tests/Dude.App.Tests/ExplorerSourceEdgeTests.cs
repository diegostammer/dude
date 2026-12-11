using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using Dude.Core.Connections;
using Dude.Sdk.Metadata;

namespace Dude.App.Tests;

/// <summary>
/// The explorer's data source and folder commands at their edges: a refresh whose connection closes under it, nothing
/// or the wrong row selected, questions cancelled or with nobody to ask, nested folders, and data sources of a project.
/// </summary>
public class ExplorerSourceEdgeTests
{
    [AvaloniaFact]
    [Feature("EXPL-0028", "EXPL-0099")]
    public async Task A_refresh_whose_connection_closes_under_it_shows_nothing_and_other_failures_are_reported()
    {
        var driver = new InspectingDriver();
        using var h = new Harness(s => s.Drivers.Register(driver));
        var explorer = new ExplorerToolViewModel(h.Services);
        var saved = h.Services.DataSources.Save(new DataSource { Name = "Insp", DriverId = "inspecting", Host = "x", Port = 1, Database = "db", SingleDatabase = true, PasswordSource = PasswordSource.None });
        var node = explorer.Roots.OfType<DataSourceNode>().Single(n => n.Source.Id == saved.Id);
        node.IsExpanded = true;
        await ConnectionUserExtensions.Until(() => node is { IsLoading: false, Model: not null }, "the load");

        // Nothing selected: nothing is refreshed.
        explorer.Selected = null;
        await explorer.RefreshCommand.ExecuteAsync(null);

        // The connection closed while refreshing (the window or data source closing): nothing to show.
        explorer.Selected = node;
        driver.Failure = new ObjectDisposedException("session");
        await explorer.RefreshCommand.ExecuteAsync(null);
        h.Services.Notifications.History.ShouldBeEmpty();

        // Any other failure is reported.
        driver.Failure = new InvalidOperationException("broken");
        await explorer.RefreshCommand.ExecuteAsync(null);
        h.Services.Notifications.History.ShouldHaveSingleItem().Message.ShouldBe("broken");
    }

    [AvaloniaFact]
    [Feature("EXPL-0092", "EXPL-0055", "EXPL-0099")]
    public async Task Folder_and_data_source_commands_need_their_row_and_an_answer()
    {
        using var h = new Harness();
        var explorer = new ExplorerToolViewModel(h.Services);
        var answers = new Queue<string?>();
        explorer.AskText = (_, _, _) => Task.FromResult(answers.Dequeue());
        h.Services.DataSources.CreateFolder("top/inner");
        var source = h.Services.DataSources.Save(new DataSource { Name = "Pg", Host = "127.0.0.1", Port = 1, Folder = "top", PasswordSource = PasswordSource.None });
        var node = explorer.Roots.SelectMany(r => r.SelfAndDescendants()).OfType<DataSourceNode>().Single(n => n.Source.Id == source.Id);

        // Not a folder: nothing renamed or deleted; no appearance dialog: nothing changes.
        explorer.Selected = node;
        await explorer.RenameFolderCommand.ExecuteAsync(null);
        await explorer.DeleteFolderCommand.ExecuteAsync(null);
        await explorer.ChangeAppearanceCommand.ExecuteAsync(null);

        // A nested folder renamed stays in its parent; a top folder renamed stays on top.
        explorer.Selected = new FolderNode("top/inner");
        answers.Enqueue("renamed");
        await explorer.RenameFolderCommand.ExecuteAsync(null);
        h.Services.DataSources.Folders.ShouldContain("top/renamed");
        explorer.Selected = new FolderNode("top");
        answers.Enqueue("first");
        await explorer.RenameFolderCommand.ExecuteAsync(null);
        h.Services.DataSources.Folders.ShouldContain("first");

        // Moving: the answer cancelled leaves the folder and the data source where they are.
        explorer.Selected = new FolderNode("first/renamed");
        answers.Enqueue(null);
        await explorer.MoveToFolderCommand.ExecuteAsync(null);
        node = explorer.Roots.SelectMany(r => r.SelfAndDescendants()).OfType<DataSourceNode>().Single(n => n.Source.Id == source.Id);
        explorer.Selected = node;
        answers.Enqueue(null);
        await explorer.MoveToFolderCommand.ExecuteAsync(null);
        h.Services.DataSources.Find(source.Id)!.Folder.ShouldBe("first");
        explorer.Selected = null; // nothing to move, nothing asked
        await explorer.MoveToFolderCommand.ExecuteAsync(null);
        answers.ShouldBeEmpty();

        // A folder deleted after asking (declined keeps it).
        explorer.Selected = new FolderNode("first/renamed");
        explorer.Confirm = (_, _) => Task.FromResult(false);
        await explorer.DeleteFolderCommand.ExecuteAsync(null);
        h.Services.DataSources.Folders.ShouldContain("first/renamed");
        explorer.Confirm = null;
        await explorer.DeleteFolderCommand.ExecuteAsync(null);
        h.Services.DataSources.Folders.ShouldNotContain("first/renamed");

        // An object under a data source selected: Delete deletes that data source (nobody asked).
        var db = new DbObject(ObjectKind.Database, "db");
        node.Adopt(db);
        var schema = new ObjectNode(node, null, db.Add(new DbObject(ObjectKind.Schema, "s")));
        node.Children.Add(schema);
        explorer.Selected = schema;
        await explorer.DeleteCommand.ExecuteAsync(null);
        h.Services.DataSources.Find(source.Id).ShouldBeNull();
    }

    [AvaloniaFact]
    [Feature("CONN-0050")]
    public void Data_sources_of_a_project_show_only_in_its_workspace()
    {
        using var h = new Harness();
        var folder = Path.Combine(h.Root, "ws");
        h.Services.DataSources.Save(new DataSource { Name = "Everywhere", Host = "a" });
        h.Services.DataSources.Save(new DataSource { Name = "Mine", Host = "b", Project = Path.GetFullPath(folder) });
        h.Services.DataSources.Save(new DataSource { Name = "Theirs", Host = "c", Project = Path.Combine(h.Root, "other") });
        string[] Shown() => [.. new ExplorerToolViewModel(h.Services).Roots.SelectMany(r => r.SelfAndDescendants()).OfType<DataSourceNode>().Select(n => n.Source.Name).Order(StringComparer.Ordinal)];
        Shown().ShouldBe(["Everywhere"]);
        h.Services.Workspaces.Create(folder, "ws");
        Shown().ShouldBe(["Everywhere", "Mine"]);
    }

    [AvaloniaFact]
    [Feature("CONN-0051")]
    public async Task An_explorer_whose_view_is_not_shown_reads_an_empty_clipboard()
    {
        using var h = new Harness();
        var explorer = new ExplorerToolViewModel(h.Services);
        _ = new Dude.App.Views.ExplorerToolView { DataContext = explorer };
        await explorer.ImportFromClipboardCommand.ExecuteAsync(null);
        h.Services.Notifications.History.ShouldHaveSingleItem().Message.ShouldBe(Dude.App.Localization.Loc.Instance["Explorer.ClipboardEmpty"]);
    }
}

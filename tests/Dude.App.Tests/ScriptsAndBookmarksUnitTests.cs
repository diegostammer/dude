using Avalonia.Headless.XUnit;
using Dude.App.Localization;
using Dude.App.ViewModels;
using Dude.Core.Connections;
using Dude.Core.Notifications;
using Dude.Sdk.Editing;

namespace Dude.App.Tests;

/// <summary>Edges of exporting scripts, SQL bookmarks' database and schema, and the data source's own watermark that the user-level tests do not reach.</summary>
public class ScriptsAndBookmarksUnitTests
{
    [AvaloniaFact]
    [Feature("EDIT-0096")]
    public async Task Exporting_needs_files_a_way_to_export_and_a_folder()
    {
        using var h = new Harness();
        var files = h.ViewModel.Factory.Files;
        var folder = Directory.CreateDirectory(Path.Combine(h.Root, "export-edges")).FullName;
        var script = Path.Combine(folder, "a.sql");
        File.WriteAllText(script, "select 1;");

        // Nothing selected: nothing to export.
        files.SelectedFiles.ShouldBeEmpty();
        files.CanExport.ShouldBeFalse();
        await files.ExportToFolder();

        // Folders, other rows and repeats are left out of a selection.
        var file = new FileNode(files, script, false, folder);
        files.SetSelection([new FileNode(files, folder, true, folder), file, file, "not a row"]);
        files.SelectedFiles.ShouldBe([script]);
        files.CanExport.ShouldBeTrue();
        files.SetSelection([]);
        files.Selected = file;
        files.SelectedFiles.ShouldBe([script]);
        files.ExportFiles = null;
        await files.ExportToFolder(); // nobody to export them
        Should.Throw<ArgumentNullException>(() => files.SetSelection(null!));

        // A file tab: unsaved files and tabs not wired export nothing.
        await new FileDocumentViewModel("new", null).ExportToFolder();
        await new FileDocumentViewModel("loose", script).ExportToFolder();

        // The window: no file dialogs, a cancelled folder, and files that could not be written.
        h.ViewModel.FileDialogs = null;
        (await h.ViewModel.ExportScriptsAsync([script])).ShouldBe(0);
        var dialogs = new FakeFileDialogs();
        h.ViewModel.FileDialogs = dialogs;
        (await h.ViewModel.ExportScriptsAsync([script])).ShouldBe(0);
        var blocked = Directory.CreateDirectory(Path.Combine(h.Root, "blocked", "a.sql")).Parent!.FullName;
        dialogs.Folders.Enqueue(blocked);
        (await h.ViewModel.ExportScriptsAsync([script])).ShouldBe(0);
        var report = h.Services.Notifications.History[0];
        report.Severity.ShouldBe(NotificationSeverity.Warning);
        report.Message.ShouldStartWith(Loc.Instance.Format("Files.Exported", 0, 1, blocked) + Environment.NewLine + "a.sql: ");
        await Should.ThrowAsync<ArgumentNullException>(() => h.ViewModel.ExportScriptsAsync(null!));
    }

    [AvaloniaFact]
    [Feature("EDIT-0126")]
    public void A_bookmark_header_applies_its_database_and_schema_only_on_its_own_data_source()
    {
        using var h = new Harness();
        var folder = Directory.CreateDirectory(Path.Combine(h.Root, "bookmark-edges")).FullName;
        var shop = new DataSource { Name = "Shop", Database = "shop" };
        (string?, string?) Location(string header)
        {
            var path = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".sql");
            File.WriteAllText(path, header + "select 1;");
            return MainWindowViewModel.BookmarkLocation(new FileDocumentViewModel("b", path), shop);
        }

        Location("/*---\ndatasource: Shop\ndatabase: archive\nschema: ledger\n---*/\n").ShouldBe(("archive", "ledger"));
        Location("/*---\ndatasource: shop\ndatabase: shop\nschema: sales\n---*/\n").ShouldBe((null, "sales"));
        Location("/*---\ndatasource: Warehouse\ndatabase: archive\nschema: ledger\n---*/\n").ShouldBe((null, null));
        Location("/*---\ndatabase:\nschema:\n---*/\n").ShouldBe((null, null));
        Location(string.Empty).ShouldBe((null, null));

        // A missing bookmark file says nothing about where it runs.
        var files = h.ViewModel.Factory.Files;
        new FileNode(files, Path.Combine(h.Services.SqlBookmarksFolder, "gone.sql"), false, h.Services.SqlBookmarksFolder).Detail.ShouldBeNull();
    }

    [AvaloniaFact]
    [Feature("ADMN-0043")]
    public void The_data_source_editor_loads_builds_and_checks_its_watermark()
    {
        using var h = new Harness();
        var staging = h.Services.DataSources.SaveConnectionType(new ConnectionType { Name = "Staging", Color = "#123456", WatermarkText = "STAGE", WatermarkColor = "#ABCDEF", WatermarkSize = 52 });

        // Without its own: the type's, shown as hints; the fields are off.
        var editor = new DataSourceEditorViewModel(h.Services, h.Services.DataSources.Save(new DataSource { Name = "plain" }));
        editor.WatermarkMode.Value.ShouldBeNull();
        editor.HasOwnWatermark.ShouldBeFalse();
        (editor.WatermarkText, editor.WatermarkSize, editor.WatermarkColor).ShouldBe((string.Empty, string.Empty, string.Empty));
        editor.TypeWatermark.ShouldBe(new WatermarkLook(ConnectionTypes.Development, 44, "#3FB950"));
        var changed = new List<string?>();
        editor.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        editor.ConnectionType = staging.Name;
        changed.ShouldContain(nameof(DataSourceEditorViewModel.TypeWatermark));
        editor.TypeWatermark.ShouldBe(new WatermarkLook("STAGE", 52, "#ABCDEF"));
        editor.Build()!.Watermark.ShouldBeNull();

        // Shown with nothing of its own: every part comes from the type; a big size is kept to 200.
        editor.WatermarkMode = editor.WatermarkModes[1];
        editor.HasOwnWatermark.ShouldBeTrue();
        editor.Build()!.Watermark.ShouldBe(new WatermarkOverride());
        editor.WatermarkSize = "500";
        editor.Build()!.Watermark!.Size.ShouldBe(200);
        editor.WatermarkSize = "big";
        editor.Build().ShouldBeNull();
        editor.StatusIsError.ShouldBeTrue();

        // Loaded from a data source with its own.
        var own = new DataSourceEditorViewModel(h.Services, h.Services.DataSources.Save(new DataSource { Name = "own", Watermark = new WatermarkOverride { Text = "MINE", Size = 30, Color = "#00FF00" } }));
        (own.WatermarkMode.Value, own.WatermarkText, own.WatermarkSize, own.WatermarkColor).ShouldBe((true, "MINE", "30", "#00FF00"));
        var hidden = new DataSourceEditorViewModel(h.Services, h.Services.DataSources.Save(new DataSource { Name = "hidden", Watermark = new WatermarkOverride { Show = false } }));
        (hidden.WatermarkMode.Value, hidden.WatermarkSize).ShouldBe((false, string.Empty));

        // A table editor of a data source without any watermark draws none.
        var table = new TableEditorViewModel(h.Services, h.Services.DataSources.Find(editor.DataSourceId)!, new TableRef(null, "t"));
        (table.Watermark, table.WatermarkSize, table.WatermarkColor).ShouldBe((null, 44, ConnectionTypes.NeutralColor));
    }

    [AvaloniaFact]
    [Feature("EDIT-0126")]
    public async Task Only_an_edited_tab_of_the_same_file_shown_in_full_gives_its_text_to_an_export()
    {
        using var h = new Harness();
        h.Services.Settings.Current.Text.LargeFileMegabytes = 1;
        var folder = Directory.CreateDirectory(Path.Combine(h.Root, "scripts")).FullName;
        string Write(string name, string text)
        {
            var path = Path.Combine(folder, name);
            File.WriteAllText(path, text);
            return path;
        }

        var plain = Write("plain.sql", "select 1;");
        var edited = Write("edited.sql", "select 2;");
        var big = Write("big.sql", new string('x', (1024 * 1024) + 10));
        h.ViewModel.OpenFiles([plain, edited, big]);
        var tabs = h.ViewModel.Factory.OpenDocuments.OfType<FileDocumentViewModel>().ToList();
        tabs.Single(t => t.Path == edited).Text = "select 22;";
        var large = tabs.Single(t => t.Path == big);
        large.IsTruncated.ShouldBeTrue();
        large.Text += "y";
        large.IsModified.ShouldBeTrue();

        var dialogs = new FakeFileDialogs();
        h.ViewModel.FileDialogs = dialogs;
        var target = Directory.CreateDirectory(Path.Combine(h.Root, "out")).FullName;
        dialogs.Folders.Enqueue(target);
        (await h.ViewModel.ExportScriptsAsync([plain, edited, big])).ShouldBe(3);
        File.ReadAllText(Path.Combine(target, "plain.sql")).ShouldBe("select 1;");
        File.ReadAllText(Path.Combine(target, "edited.sql")).ShouldBe("select 22;");
        new FileInfo(Path.Combine(target, "big.sql")).Length.ShouldBe(new FileInfo(big).Length, "a file shown in part is exported as saved");
    }
}

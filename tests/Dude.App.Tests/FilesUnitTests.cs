using Avalonia.Headless.XUnit;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.App.ViewModels;
using Dude.Core.Connections;
using Dude.Core.Execution;
using Dude.Core.Settings;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>Edges of the file, terminal and permission code that the user-level tests do not reach.</summary>
public class FilesUnitTests
{
    [AvaloniaFact]
    public void A_database_file_is_not_revealed_without_the_files_window()
    {
        using var h = new Harness();
        var explorer = new ExplorerToolViewModel(h.Services);
        var file = Path.Combine(h.Root, "alone.db");
        File.WriteAllText(file, string.Empty);
        explorer.Selected = new DataSourceNode(explorer, new DataSource { Name = "Alone", Database = file });
        explorer.HasDatabaseFile.ShouldBeTrue();
        explorer.Files.ShouldBeNull();
        explorer.RevealDatabaseFile(); // nothing to show it in
        explorer.Selected = null;
        explorer.HasDatabaseFile.ShouldBeFalse();
        explorer.RevealDatabaseFile(); // nothing to show
    }

    [AvaloniaFact]
    public void Only_a_folder_below_a_root_can_be_left_out()
    {
        using var h = new Harness();
        var files = new FilesToolViewModel(h.Services);
        files.Selected = null;
        files.ToggleExcluded();
        files.Selected = new FileNode(files, Path.Combine(h.Root, "a.sql"), false, h.Root);
        files.ToggleExcluded();
        files.Selected = new FileNode(files, h.Root, true, h.Root, FileRootKind.QueryFiles);
        files.ToggleExcluded();
        h.Services.Settings.Current.Files.Excluded.ShouldBeEmpty("neither a file nor a root folder is left out");
    }

    [Fact]
    [Feature("EDIT-0012", "EDIT-0014")]
    public void Shells_are_found_on_the_path_of_each_system()
    {
        TerminalToolViewModel.Detected(Core.Platform.OsFamily.Windows, c => c == "pwsh.exe" ? @"C:\ps\pwsh.exe" : null)
            .Single().ShouldSatisfyAllConditions(p => p.Name.ShouldBe("PowerShell 7"), p => p.Arguments.ShouldContain("-Command -"));
        TerminalToolViewModel.Detected(Core.Platform.OsFamily.Linux, c => "/usr/bin/" + c).Select(p => p.Name).ShouldBe(["sh", "bash", "zsh", "PowerShell 7"]);
        SettingsDocumentViewModel.ParseProfile("x = cmd").ShouldNotBeNull().Arguments.ShouldBeEmpty();
        SettingsDocumentViewModel.ParseProfile("= cmd").ShouldBeNull();
        SettingsDocumentViewModel.ParseProfile("name =").ShouldBeNull();
    }

    [AvaloniaFact]
    [Feature("EDIT-0012")]
    public void A_terminal_without_any_shell_says_so()
    {
        using var h = new Harness();
        var terminal = h.ViewModel.Factory.Terminal;
        terminal.Profile = null;
        terminal.Input = "echo";
        terminal.Send();
        terminal.Output.ShouldContain(T("Terminal.NoShell"));
        terminal.Stop(); // nothing to stop
        terminal.IsRunning.ShouldBeFalse();
    }

    [AvaloniaFact]
    [Feature("EXEC-0111", "EXEC-0110")]
    public async Task Code_objects_and_permission_choices_handle_their_edges()
    {
        using var h = new Harness();
        (await h.Services.ConfirmCodeObjectAsync("Save", "f")).ShouldBeTrue(); // not asked when off
        h.Services.Settings.Current.Permissions.ConfirmCodeObjects = true;
        var asked = 0;
        h.Services.ConfirmAction = (_, _) =>
        {
            asked++;
            return Task.FromResult(true);
        };
        (await h.Services.ConfirmCodeObjectAsync("Save", "f")).ShouldBeTrue();
        asked.ShouldBe(1);
        h.Services.ConfirmAction = null;
        (await h.Services.ConfirmCodeObjectAsync("Save", "f")).ShouldBeFalse();
        await Should.ThrowAsync<ArgumentNullException>(() => PolicyGuard.ConfirmCodeObjectAsync(null!, "a", "b"));

        var settings = h.ViewModel.Settings;
        settings.QueryPermission = settings.PermissionActions[2]; // no connection type chosen: nothing changes
        h.Services.Settings.Current.Permissions.Rules.ShouldBeEmpty();
        settings.PermissionType = ConnectionTypes.Production;
        settings.QueryPermission = null!;
        settings.DataChangePermission = null!;
        settings.StructurePermission = null!;
        settings.OtherPermission = null!;
        h.Services.Settings.Current.Permissions.Rules.Single()[PermissionKind.Query].ShouldBe(PermissionAction.Allow);
        settings.OfflineDialect = null;
        settings.OfflineDialect.ShouldBe(settings.OfflineDialects[0]);
    }

    [AvaloniaFact]
    [Feature("EDIT-0127", "EDIT-0126", "EDIT-0079", "EDIT-0066")]
    public async Task Quick_load_bookmarks_new_query_files_and_lightedit_handle_their_edges()
    {
        using var h = new Harness();
        var vm = h.ViewModel;

        // Quick Load with nothing open puts the text into a new file tab; it lists monitors, bookmarked files and history.
        Directory.CreateDirectory(vm.Factory.Files.MonitorsFolder);
        File.WriteAllText(Path.Combine(vm.Factory.Files.MonitorsFolder, "locks.sql"), "select * from pg_locks;");
        var bookmarked = Path.Combine(h.Root, "kept.sql");
        File.WriteAllText(bookmarked, "select 'kept';");
        h.Services.Settings.Current.Files.Bookmarks.Add(bookmarked);
        h.Services.History.Add(new Core.History.HistoryEntry { Sql = "select 'history'", DataSourceName = "Shop" });
        vm.QuickLoad();
        var titles = vm.Palette.Results.Select(r => r.Title).ToList();
        titles.ShouldContain(t => t.Contains("locks", StringComparison.Ordinal));
        titles.ShouldContain(t => t.Contains("kept.sql", StringComparison.Ordinal));
        titles.ShouldContain(t => t.Contains("select 'history'", StringComparison.Ordinal));
        vm.Palette.Results.First(r => r.Title.Contains("locks", StringComparison.Ordinal)).Activate();
        vm.Factory.ActiveDocument.ShouldBeOfType<FileDocumentViewModel>().Text.ShouldBe("select * from pg_locks;");
        vm.QuickLoad();
        vm.Palette.Results.First(r => r.Title.Contains("kept.sql", StringComparison.Ordinal)).Activate();
        ((FileDocumentViewModel)vm.Factory.ActiveDocument!).Text.ShouldEndWith("select 'kept';");
        vm.Factory.Show(vm.Settings);
        vm.QuickLoad();
        vm.Palette.Results.First(r => r.Title.Contains("history", StringComparison.Ordinal)).Activate();
        vm.Factory.ActiveDocument.ShouldBeOfType<FileDocumentViewModel>().Text.ShouldBe("select 'history'");

        // Bookmarking needs a console with SQL; a cancelled name keeps nothing.
        await vm.BookmarkSqlAsync();
        var source = h.Services.DataSources.Save(new DataSource { Name = "Shop" });
        var console = vm.OpenConsole(source);
        await vm.BookmarkSqlAsync(); // empty console
        console.Text = "select 1";
        var asking = vm.BookmarkSqlAsync();
        vm.Prompt.Cancel();
        await asking;
        Directory.Exists(h.Services.SqlBookmarksFolder).ShouldBeFalse();

        // A new query file from a console's data source; a name in use is refused; a cancelled one makes nothing.
        File.WriteAllText(Path.Combine(Directory.CreateDirectory(h.Services.FilesFolderOf(source)).FullName, "query.sql"), string.Empty);
        vm.Factory.Show(console);
        var creating = vm.NewQueryFileAsync();
        vm.Prompt.Text.ShouldEndWith("query-2.sql");
        vm.Prompt.Text = Path.Combine(h.Services.FilesFolderOf(source), "query");
        vm.Prompt.Accept();
        await creating;
        h.Services.Notifications.History[0].Message.ShouldBe(Loc.Instance.Format("File.Exists", "query.sql"));
        creating = vm.NewQueryFileAsync();
        vm.Prompt.Cancel();
        await creating;

        // From an attached file tab, the new query file is for the file's data source.
        var file = vm.NewFile();
        file.Target.Select(source.Id);
        creating = vm.NewQueryFileAsync();
        vm.Prompt.Title.ShouldBe(Loc.Instance.Format("Files.NewQueryFor", "Shop"));
        vm.Prompt.Cancel();
        await creating;
        file.Target.Select(Guid.NewGuid()); // not a data source: nothing changes
        file.Target.Selected!.Value.ShouldBe(source.Id);

        // LightEdit needs a file tab; a quick load into a read-only big file goes to a new tab.
        vm.Factory.Show(vm.Settings);
        vm.ToggleLightEdit();
        vm.IsLightEdit.ShouldBeFalse();
        vm.ImportSqlFiles(source, [Path.Combine(h.Root, "nothing")]).ShouldBe(0);
        Should.Throw<ArgumentNullException>(() => vm.ImportSqlFiles(null!, []));
        Should.Throw<ArgumentNullException>(() => vm.ImportSqlFiles(source, null!));
        vm.StopFileTimer();
        vm.StopFileTimer();
    }

    [AvaloniaFact]
    [Feature("EDIT-0096", "EDIT-0124", "EDIT-0134")]
    public async Task File_tabs_and_in_place_search_edits_handle_their_edges()
    {
        using var h = new Harness();
        var file = h.ViewModel.NewFile();
        file.CheckDisk().ShouldBeFalse(); // not saved yet
        await file.Revert(); // nothing on disk
        await file.Rename();
        file.Format();
        file.Text.ShouldBeEmpty();

        var path = Path.Combine(h.Root, "same.sql");
        File.WriteAllText(path, "select 1;");
        h.ViewModel.OpenFiles([path]);
        var opened = (FileDocumentViewModel)h.ViewModel.Factory.ActiveDocument!;
        await opened.Revert(); // unchanged: nothing to do
        var renaming = opened.Rename();
        h.ViewModel.Prompt.Accept(); // the same name
        await renaming;
        opened.Path.ShouldBe(path);
        renaming = opened.Rename();
        h.ViewModel.Prompt.Cancel();
        await renaming;
        opened.AskText = null;
        await opened.Rename();
        opened.ReloadFromDisk();
        File.Delete(path);
        opened.ReloadFromDisk(); // gone: nothing to load
        opened.SaveAs(Path.Combine(h.Root, "again.sql")).ShouldBeTrue();
        opened.Dialect = null;
        opened.Format();

        // Find in files: no selection, or no change, saves nothing.
        var find = new FindInFilesViewModel(h.ViewModel.Factory.Files);
        find.SavePreview();
        find.SelectedMatch = new FileMatch(Path.Combine(h.Root, "again.sql"), 1, "select 1;");
        find.SavePreview();
        find.SelectedMatch = new FileMatch(Path.Combine(h.Root, "gone.sql"), 1, "x");
        find.HasPreview.ShouldBeFalse();
    }

    [AvaloniaFact]
    [Feature("EDIT-0073", "EDIT-0074", "EDIT-0016")]
    public void Markdown_renders_every_kind_of_block_and_style()
    {
        var panel = Dude.App.Controls.MarkdownView.Render("# T\n\n- a\n1. b\n> q\n---\n```\ncode\n```\n**b** *i* `c` ==h== [l](u)", 13);
        panel.Children.Count.ShouldBe(7);
        var view = new Dude.App.Controls.MarkdownView { Markdown = "x", BaseSize = 20 };
        view.BaseSize.ShouldBe(20);
        view.Content.ShouldBeOfType<Avalonia.Controls.StackPanel>();
        view.Markdown = null;
        view.Content.ShouldBeOfType<Avalonia.Controls.StackPanel>().Children.ShouldBeEmpty();
    }

    [AvaloniaFact]
    [Feature("EDIT-0012")]
    public async Task The_terminal_keeps_only_the_newest_output_and_finds_shells_on_the_path()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The test starts a POSIX program.");
        TerminalToolViewModel.Find(null, "sh").ShouldBeNull();
        TerminalToolViewModel.Find("/no/such:/bin", "sh").ShouldBe("/bin/sh");
        using var h = new Harness();
        var terminal = h.ViewModel.Factory.Terminal;
        terminal.Profile = new TerminalProfile { Name = "cat", Command = "/bin/cat" };
        terminal.MaxOutput = 40;
        terminal.Input = "a line long enough to push older text away";
        terminal.Send();
        await Until(() => terminal.Output.EndsWith("away" + Environment.NewLine, StringComparison.Ordinal), "the echoed line");
        terminal.Output.Length.ShouldBeLessThanOrEqualTo(40);
        terminal.Stop();
    }

    [AvaloniaFact]
    [Feature("EDIT-0081", "EDIT-0106", "EDIT-0127", "EDIT-0044")]
    public void Files_attach_by_folder_load_into_empty_consoles_and_settings_take_their_defaults()
    {
        using var h = new Harness();
        var vm = h.ViewModel;
        var source = h.Services.DataSources.Save(new DataSource { Name = "Shop" });
        var folder = Directory.CreateDirectory(h.Services.FilesFolderOf(source)).FullName;
        var inFolder = Path.Combine(folder, "a.sql");
        File.WriteAllText(inFolder, "-- ---\n-- datasource: Nobody\n-- ---\nselect 1;");
        vm.OpenFiles([inFolder]);
        ((FileDocumentViewModel)vm.Factory.ActiveDocument!).Target.Selected!.Value.ShouldBe(source.Id); // in the data source's folder

        var console = vm.OpenConsole(source);
        vm.QuickLoad();
        vm.Palette.Results.First(r => r.Detail == T("QuickLoad.Tab")).Activate();
        console.Text.ShouldBe("-- ---\n-- datasource: Nobody\n-- ---\nselect 1;");

        var missing = new FileDocumentViewModel("x", Path.Combine(h.Root, "missing.sql"));
        missing.Error.ShouldNotBeNull();
        var plain = new FileDocumentViewModel("y", null, new TextSettings { UseEditorConfig = false });
        plain.SaveAs(Path.Combine(h.Root, "plain.sql")).ShouldBeTrue();
        plain.Rules.ShouldBe(Dude.Core.Files.EditorConfigRules.None);

        h.Services.Settings.Current.Text.OfflineDialect = "nonsense";
        vm.Settings.OfflineDialect.ShouldBe(vm.Settings.OfflineDialects[0]);
        vm.Settings.TerminalDefault = null;
        h.Services.Settings.Current.Terminal.DefaultProfile.ShouldBeEmpty();
        new QuickListRowViewModel("q", string.Empty, "Ctrl+Q").Conflict.ShouldBeNull();
    }
}

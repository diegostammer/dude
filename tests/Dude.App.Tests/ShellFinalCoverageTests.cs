using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Dude.App.Services;
using Dude.App.ViewModels;
using Dude.App.Views;
using Dude.Core.Connections;
using Dude.Core.Settings;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>The last branches of the shell: reopened tab kinds, key handlers, start-up variants, secrets, previews and file tabs.</summary>
public class ShellFinalCoverageTests
{
    [AvaloniaFact]
    public void Every_kind_of_tab_is_recreated_or_skipped_by_its_saved_id()
    {
        using var h = new Harness();
        var vm = h.ViewModel;
        var source = h.Services.DataSources.Save(new DataSource { Name = "Shop" });
        var known = $"x:{source.Id:N}";
        var unknown = $"x:{Guid.NewGuid():N}";
        foreach (var kind in new[]
        {
            ConnectionCatalogViewModel.KindName, TunnelsViewModel.KindName, CloudExplorerViewModel.KindName, DataSourcesManagerViewModel.KindName,
            AuditLogViewModel.KindName, FilterSetsViewModel.KindName, FindInFilesViewModel.KindName, FileScopesViewModel.KindName,
        })
        {
            vm.CreateDocument(kind, kind + ":1").ShouldNotBeNull(kind);
        }

        foreach (var kind in new[] { ExportViewModel.KindName, ImportViewModel.KindName, CompareDataViewModel.KindName, GenerateSqlViewModel.KindName, CliConsoleViewModel.KindName })
        {
            vm.CreateDocument(kind, kind + ":1").ShouldBeNull(kind);
        }

        var image = Path.Combine(h.Root, "pic.png");
        File.WriteAllBytes(image, [0x89, 0x50]);
        vm.CreateDocument(ImageDocumentViewModel.KindName, ImageDocumentViewModel.KindName + ":" + image).ShouldNotBeNull();
        vm.CreateDocument(ImageDocumentViewModel.KindName, ImageDocumentViewModel.KindName + ":" + image + ".gone").ShouldBeNull();
        vm.CreateDocument(VirtualRulesViewModel.KindName, unknown).ShouldBeNull();
        h.ViewModel.Factory.Explorer.Rebuild();
        vm.CreateDocument(VirtualRulesViewModel.KindName, known).ShouldNotBeNull();
        h.Services.DataSources.Save(new DataSource { Id = Guid.NewGuid(), Name = "Hidden" });
        var hidden = h.Services.DataSources.All.Single(s => s.Name == "Hidden");
        h.Services.Settings.Current.Explorer.HiddenDataSources.Add(hidden.Id);
        h.ViewModel.Factory.Explorer.Rebuild();
        vm.CreateDocument(VirtualRulesViewModel.KindName, $"x:{hidden.Id:N}").ShouldBeNull("not in the explorer");

        // Revealing an object needs the data source loaded in the explorer.
        vm.RevealObject(source, null, "orders").ShouldBeFalse();
        vm.RevealObject(new DataSource { Name = "Elsewhere" }, null, "orders").ShouldBeFalse();
    }

    [AvaloniaFact]
    public void File_previews_of_files_gone_meanwhile_are_empty()
    {
        using var h = new Harness();
        var folder = Directory.CreateDirectory(Path.Combine(h.Root, "ws")).FullName;
        h.ViewModel.OpenWorkspaceFolder(folder, create: true);
        var script = Path.Combine(folder, "a.sql");
        File.WriteAllText(script, "select 1;");
        var item = h.ViewModel.FileItems().Single(i => i.Title == "a.sql");
        item.Preview!().ShouldBe("select 1;");
        File.Delete(script);
        item.Preview!().ShouldBeNull();
    }

    [AvaloniaFact]
    public void The_switcher_palette_and_prompt_keys_leave_other_keys_alone()
    {
        using var h = new Harness();
        var u = new User(h);
        var switcher = h.ViewModel.Switcher;
        MainWindow.HandleSwitcherKey(switcher, Key.Left, KeyModifiers.None).ShouldBeFalse();
        MainWindow.HandleSwitcherKey(switcher, Key.Tab, KeyModifiers.Shift).ShouldBeTrue();
        MainWindow.HandleSwitcherKey(switcher, Key.Tab, KeyModifiers.None).ShouldBeTrue();
        foreach (var key in new[] { Key.Down, Key.Up, Key.Enter, Key.Escape })
        {
            MainWindow.HandleSwitcherKey(switcher, key, KeyModifiers.None).ShouldBeTrue();
        }

        // The palette: a digit is text when the list is not numbered, or once something is typed.
        h.Services.DataSources.Save(new DataSource { Name = "One" });
        u.Press(PhysicalKey.A, RawInputModifiers.Control | RawInputModifiers.Shift);
        h.ViewModel.Palette.IsOpen.ShouldBeTrue();
        u.Press(PhysicalKey.ArrowLeft);
        u.Press(PhysicalKey.Digit1);
        u.Press(PhysicalKey.A);
        h.ViewModel.Palette.IsOpen.ShouldBeTrue();
        u.Press(PhysicalKey.Escape);
        u.Press(PhysicalKey.D, RawInputModifiers.Control | RawInputModifiers.Alt);
        h.ViewModel.Palette.IsQuickList.ShouldBeTrue();
        u.Type("O");
        u.Press(PhysicalKey.Digit1);
        h.ViewModel.Palette.IsOpen.ShouldBeTrue();
        u.Press(PhysicalKey.Escape);

        // The prompt: Tab without suggestions and other keys do nothing special.
        var file = h.ViewModel.NewFile();
        file.Text = "a\nb";
        u.Press(PhysicalKey.G, RawInputModifiers.Control);
        h.ViewModel.Prompt.IsOpen.ShouldBeTrue();
        u.Press(PhysicalKey.Tab);
        u.Press(PhysicalKey.ArrowLeft);
        h.ViewModel.Prompt.IsOpen.ShouldBeTrue();
        u.Press(PhysicalKey.Escape);

        // Tab takes the suggestion of a prompt that has some.
        var asking = h.ViewModel.Prompt.AskAsync("Pick", "al", text => new[] { "alpha", "albatross" }.Where(s => s.StartsWith(text, StringComparison.Ordinal)));
        Harness.Pump();
        u.Click(h.Window.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "PromptText"));
        u.Press(PhysicalKey.End);
        u.Type("p");
        h.ViewModel.Prompt.Suggestions.ShouldNotBeEmpty();
        u.Press(PhysicalKey.Tab);
        h.ViewModel.Prompt.Text.ShouldBe("alpha");
        u.Press(PhysicalKey.Escape);
        asking.IsCompleted.ShouldBeTrue();
    }

    [AvaloniaFact]
    public void The_application_starts_without_command_line_options_or_without_light_edit()
    {
        var root = Path.Combine(Path.GetTempPath(), "dude-ui-tests", Guid.NewGuid().ToString("N"));
        var platform = new Dude.Core.Platform.HostPlatform();
        try
        {
            foreach (var options in new[] { null, new Dude.Core.Cli.CommandLineOptions() })
            {
                using var services = new AppServices(Dude.Core.Platform.AppPaths.Resolve(platform, Path.Combine(root, Guid.NewGuid().ToString("N"))), platform, "0.1.0-test");
                App.StartupOptions = options;
                var window = ((App)Application.Current!).Start(services, _ => { }, () => { });
                ((MainWindowViewModel)window.DataContext!).IsLightEdit.ShouldBeFalse();
                window.Close();
            }
        }
        finally
        {
            App.StartupOptions = null;
            Localization.Loc.Instance.SetLanguage("en");
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [AvaloniaFact]
    public async Task Secrets_files_and_the_terminal_take_their_remaining_paths()
    {
        using var h = new Harness();

        // A store that is already restricted is not wrapped twice.
        var restricted = h.Services.Secrets.ShouldBeOfType<Dude.Core.Secrets.RestrictedSecretStore>();
        h.Services.Secrets = restricted;
        ((Dude.Core.Secrets.RestrictedSecretStore)h.Services.Secrets).Inner.ShouldBeSameAs(restricted.Inner);

        // A file opened with EditorConfig turned off has no rules.
        var folder = Directory.CreateDirectory(Path.Combine(h.Root, "cfg")).FullName;
        File.WriteAllText(Path.Combine(folder, ".editorconfig"), "root = true\n[*]\nindent_size = 2\n");
        File.WriteAllText(Path.Combine(folder, "a.sql"), "select 1;");
        new FileDocumentViewModel("x", Path.Combine(folder, "a.sql"), new TextSettings { UseEditorConfig = false }).Rules.ShouldBe(Dude.Core.Files.EditorConfigRules.None);

        // Quick Load into an empty console.
        var source = h.Services.DataSources.Save(new DataSource { Name = "Shop" });
        var other = h.ViewModel.NewFile();
        other.Text = "select 'other';";
        var console = h.ViewModel.OpenConsole(source);
        console.Text = string.Empty;
        h.ViewModel.QuickLoad();
        h.ViewModel.Palette.Results.First(r => r.Detail == T("QuickLoad.Tab")).Activate();
        console.Text.ShouldBe("select 'other';");

        // The terminal starts in the workspace folder.
        if (!OperatingSystem.IsWindows())
        {
            var workspace = Directory.CreateDirectory(Path.Combine(h.Root, "terminal-ws")).FullName;
            h.ViewModel.OpenWorkspaceFolder(workspace, create: true);
            var terminal = h.ViewModel.Factory.Terminal;
            terminal.Profile = new TerminalProfile { Name = "cat", Command = "/bin/cat" };
            terminal.Input = "hi";
            terminal.Send();
            await Until(() => terminal.Output.Contains(workspace, StringComparison.Ordinal), "the terminal in the workspace");
            terminal.Stop();
        }
    }

    [AvaloniaFact]
    public void A_link_to_a_database_has_no_schema_and_quick_load_skips_a_read_only_file()
    {
        using var h = new Harness();
        var vm = h.ViewModel;
        var source = h.Services.DataSources.Save(new DataSource { Name = "Shop" });
        vm.Factory.Explorer.Rebuild();
        var sourceNode = vm.Factory.Explorer.Roots.OfType<DataSourceNode>().Single();
        vm.Factory.Show(vm.Factory.Explorer);
        vm.Factory.Explorer.Selected = new ObjectNode(sourceNode, null, new Dude.Sdk.Metadata.DbObject(Dude.Sdk.Metadata.ObjectKind.Database, "shop"));
        var link = vm.CurrentLink().ShouldNotBeNull();
        link.Schema.ShouldBeNull();
        link.Name.ShouldBe("shop");

        // Quick Load into a big read-only file opens a new tab instead.
        h.Services.Settings.Current.Text.LargeFileMegabytes = 1;
        var big = Path.Combine(h.Root, "big.sql");
        File.WriteAllText(big, new string('x', (1024 * 1024) + 10));
        var other = vm.NewFile();
        other.Text = "select 'kept';";
        vm.OpenFiles([big]);
        var truncated = vm.Factory.ActiveDocument.ShouldBeOfType<FileDocumentViewModel>();
        truncated.CanEdit.ShouldBeFalse();
        vm.QuickLoad();
        vm.Palette.Results.First(r => r.Detail == T("QuickLoad.Tab")).Activate();
        vm.Factory.ActiveDocument.ShouldNotBe(truncated);
        ((FileDocumentViewModel)vm.Factory.ActiveDocument!).Text.ShouldBe("select 'kept';");
    }

    [AvaloniaFact]
    public void Every_saved_tab_kind_is_recreated_or_skipped_whatever_its_data_source()
    {
        using var h = new Harness();
        var vm = h.ViewModel;
        var source = h.Services.DataSources.Save(new DataSource { Name = "Kinds" });
        var dataSourceKinds = new[]
        {
            DataSourceEditorViewModel.KindName, QueryConsoleViewModel.KindName, TableEditorViewModel.KindName, DefinitionDocumentViewModel.KindName,
            SessionsDocumentViewModel.KindName, ServerDashboardViewModel.KindName, FindInDataViewModel.KindName, SchemaScopeViewModel.KindName,
            RolesViewModel.KindName, HealthViewModel.KindName, PrivilegesViewModel.KindName, VirtualRulesViewModel.KindName,
        };

        // An unknown data source (deleted since the session was saved): nothing is reopened, nothing fails.
        foreach (var kind in dataSourceKinds)
        {
            vm.CreateDocument(kind, $"{kind}:{Guid.NewGuid():N}").ShouldBeNull(kind);
        }

        // Every other kind is created from its id, or skipped on purpose; none falls through to the tool tabs by mistake.
        foreach (var (kind, create) in vm.Creators)
        {
            Should.NotThrow(() => create($"{kind}:{source.Id:N}"), kind);
        }

        // A table tab needs its table in the id.
        vm.CreateDocument(TableEditorViewModel.KindName, $"{TableEditorViewModel.KindName}:{source.Id:N}").ShouldBeNull();
        vm.CreateDocument(TableEditorViewModel.KindName, TableEditorViewModel.NewId(source, new Sdk.Editing.TableRef("public", "items"))).ShouldBeOfType<TableEditorViewModel>();
        vm.CreateDocument(CsvTableViewModel.KindName, $"{CsvTableViewModel.KindName}:/nowhere/x.csv").ShouldBeNull();
    }
}

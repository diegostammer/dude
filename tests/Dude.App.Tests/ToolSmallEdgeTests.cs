using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using Dude.Core.Connections;
using Dude.Sdk.Metadata;
using static Dude.App.Tests.ConnectionUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// Small tools at their edges: a to-do found with or without a tab to reveal it in, XML saved to a file, applied to a cell
/// or kept for its errors, and an SSH hop's key and host key with or without a hop chosen or a file chooser.
/// </summary>
public class ToolSmallEdgeTests
{
    [AvaloniaFact]
    [Feature("EDIT-0062")]
    public void A_todo_opens_its_tab_only_when_someone_reveals_it()
    {
        using var h = new Harness();
        var file = new FileDocumentViewModel("f", null) { Text = "SELECT 1; -- TODO: check this" };
        var todo = new TodoToolViewModel(h.Services) { Tabs = () => [(file, "f", file.Text)] };
        todo.Refresh();
        var row = todo.Rows.ShouldHaveSingleItem();
        row.Open(); // nobody reveals it
        var revealed = new List<int>();
        todo.Reveal = (_, line) => revealed.Add(line);
        row.Open();
        revealed.ShouldBe([row.Line]);
    }

    [AvaloniaFact]
    [Feature("EDIT-0062")]
    public async Task Xml_is_saved_to_its_file_applied_to_its_cell_or_kept_for_its_errors()
    {
        using var h = new Harness();

        // A file.
        var path = Path.Combine(h.Root, "a.xml");
        await File.WriteAllTextAsync(path, "<a/>", TestContext.Current.CancellationToken);
        var file = new XmlEditorViewModel(path) { Text = "<b/>" };
        await file.SaveAsync();
        (await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken)).ShouldBe("<b/>");

        // A cell: applied when well formed, kept when not; without a cell to apply to, nothing happens.
        var applied = new List<string>();
        var cell = new XmlEditorViewModel("cell", "<a/>", [], applied.Add);
        await cell.SaveAsync();
        cell.Text = "<a>";
        await cell.SaveAsync();
        applied.ShouldBe(["<a/>"]);
        var nowhere = new XmlEditorViewModel("cell", "<a/>", [], null);
        await nowhere.SaveAsync();
        nowhere.Status.ShouldNotBe(Dude.App.Localization.Loc.Instance["Xml.Applied"]);
    }

    [AvaloniaFact]
    [Feature("CONN-0316")]
    public async Task An_ssh_hops_key_and_host_key_need_a_hop_chosen_and_a_file_chooser()
    {
        using var h = new Harness();
        var form = new NetworkSettingsEditor(h.Services, editsSecrets: true);

        // No hop chosen.
        form.SelectedHop = null;
        form.ForgetHostKey();
        await form.BrowseKey();

        // A hop: no chooser, the choice cancelled, a key chosen; its host key forgotten.
        form.AddHop();
        var hop = form.SelectedHop.ShouldNotBeNull();
        hop.Fingerprint = "SHA256:x";
        await form.BrowseKey();
        var answers = new Queue<string?>([null, "/keys/id"]);
        form.AskPath = (_, _) => Task.FromResult(answers.Dequeue());
        await form.BrowseKey();
        hop.KeyFile.ShouldBeNull();
        await form.BrowseKey();
        hop.KeyFile.ShouldBe("/keys/id");
        form.ForgetHostKey();
        hop.Fingerprint.ShouldBeNull();
    }

    [AvaloniaFact]
    [Feature("CONN-0316")]
    public async Task The_services_tool_acts_only_on_a_console_and_moves_it_only_to_a_target()
    {
        using var h = new Harness();
        var first = h.Services.DataSources.Save(new Dude.Core.Connections.DataSource { Name = "First", Host = "127.0.0.1", Port = 1, PasswordSource = Dude.Core.Connections.PasswordSource.None });
        var second = h.Services.DataSources.Save(new Dude.Core.Connections.DataSource { Name = "Second", Host = "127.0.0.1", Port = 2, PasswordSource = Dude.Core.Connections.PasswordSource.None });
        var console = h.ViewModel.OpenConsole(first);
        var tool = new ServicesToolViewModel(h.Services) { Clients = () => [console] };
        tool.Refresh();

        // Nothing chosen, then a data source: nothing to act on.
        tool.Selected = null;
        await tool.NewSessionAsync();
        await tool.AttachAsync();
        tool.Selected = tool.Rows.First(r => r.Client is null);
        await tool.NewSessionAsync();
        await tool.AttachAsync();

        // The console: a new session; moved nowhere without a target, then to the target.
        tool.Selected = tool.Rows.Single(r => r.Client == console);
        await tool.NewSessionAsync();
        tool.Selected = tool.Rows.Single(r => r.Client == console);
        tool.Target = null;
        await tool.AttachAsync();
        console.Source.Id.ShouldBe(first.Id);
        tool.Target = second;
        await tool.AttachAsync();
        console.Source.Id.ShouldBe(second.Id);
    }

    [AvaloniaFact]
    [Feature("BKUP-0016")]
    public async Task Dumps_transfers_and_inspections_find_their_data_source_or_say_why()
    {
        var catalog = new CatalogDriver();
        using var h = new Harness(s => s.Drivers.Register(catalog));
        var source = h.Services.DataSources.Save(new DataSource { Name = "Cat", DriverId = "catalog", Host = "localhost", PasswordSource = PasswordSource.None });
        var vm = h.ViewModel;
        var dump = Path.Combine(h.Root, "dump.sql");
        await File.WriteAllTextAsync(dump, "SELECT 1;", TestContext.Current.CancellationToken);

        // A dump with no data source chosen: the user names one, or cancels.
        async Task<RestoreDocumentViewModel?> Import(string? answer)
        {
            var importing = vm.ImportDumpAsync(dump, null);
            await Until(() => vm.Prompt.IsOpen, "the data source question");
            if (answer is null)
            {
                vm.Prompt.Cancel();
            }
            else
            {
                vm.Prompt.Text = answer;
                vm.Prompt.Accept();
            }

            return await importing;
        }

        (await Import(null)).ShouldBeNull();
        (await Import("nobody")).ShouldBeNull();
        (await Import(" cat ")).ShouldNotBeNull().FilePath.ShouldBe(dump);

        // A transfer of a table without a schema.
        var table = new DbObject(ObjectKind.Table, "t");
        vm.OpenTool(new ToolRequest(ExplorerToolViewModel.TransferTool, source, null, table)).ShouldBeOfType<TransferDocumentViewModel>();

        // Inspecting a console: with its data source in the explorer, then gone from it (read from the server).
        var console = vm.OpenConsole(source, "SELECT * FROM shop.nothing");
        await vm.InspectConsoleAsync();
        h.Services.DataSources.Remove(source.Id);
        vm.Factory.Show(console);
        await vm.InspectConsoleAsync();
    }
}

using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using Dude.Core.Connections;
using Dude.Core.Settings;
using Dude.Sdk.Metadata;
using Dude.Sdk.Sessions;

using static Dude.App.Tests.ConnectionUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// The main window's wiring at its edges: which tabs ask before closing, where a template's script runs, tabs made
/// from ids, codes and PINs asked through the prompt, objects with and without a schema, files restored from a saved
/// session and files opened by path.
/// </summary>
public class ShellMainWindowEdgeTests
{
    private static (Harness H, DataSource Source) Scripted()
    {
        var driver = new ScriptedDriver();
        var h = new Harness(s => s.Drivers.Register(driver));
        var source = h.Services.DataSources.Save(new DataSource { Name = "Plain", DriverId = "scripted", Host = "localhost", PasswordSource = PasswordSource.None });
        return (h, source);
    }

    private static DataSourceNode Root(Harness h, DataSource source)
    {
        return h.ViewModel.Factory.Explorer.Roots.OfType<DataSourceNode>().First(n => n.Source.Id == source.Id);
    }

    [AvaloniaFact]
    [Feature("UIUX-0011")]
    public void A_tab_asks_before_closing_only_in_a_transaction_or_with_unsaved_changes()
    {
        var (h, source) = Scripted();
        using var _ = h;
        var asks = h.ViewModel.Factory.NeedsConfirmClose!;
        var console = h.ViewModel.OpenConsole(source);
        asks(console).ShouldBeFalse();
        console.TransactionStatus = TransactionStatus.Active;
        asks(console).ShouldBeTrue();

        var file = h.ViewModel.NewFile();
        asks(file).ShouldBeFalse();
        file.Text = "changed";
        h.Services.Settings.Current.Editor.AskToSaveOnClose = true;
        asks(file).ShouldBeTrue();
        h.Services.Settings.Current.Editor.AskToSaveOnClose = false;
        asks(file).ShouldBeFalse();
        asks(h.ViewModel.Factory.Welcome).ShouldBeFalse();
    }

    [AvaloniaFact]
    [Feature("EDIT-0062")]
    public void A_template_opens_on_the_active_tab_s_source_the_selected_one_or_the_first()
    {
        using var empty = new Harness();
        var before = empty.ViewModel.Factory.OpenDocuments.Count;
        empty.ViewModel.Factory.TemplateExplorer.OpenScript!("SELECT 1");
        empty.ViewModel.Factory.OpenDocuments.Count.ShouldBe(before, "no data source: nowhere to run it");

        var (h, source) = Scripted();
        using var _ = h;
        var other = h.Services.DataSources.Save(new DataSource { Name = "Other", DriverId = "scripted", Host = "localhost", PasswordSource = PasswordSource.None });
        var open = h.ViewModel.Factory.TemplateExplorer.OpenScript!;

        // The first data source, then the one selected in the explorer, then the active console's.
        open("SELECT 1");
        h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<QueryConsoleViewModel>();
        h.ViewModel.Factory.Show(h.ViewModel.Factory.Welcome);
        h.ViewModel.Factory.Explorer.Selected = Root(h, source);
        open("SELECT 2");
        var console = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<QueryConsoleViewModel>();
        console.Source.Id.ShouldBe(source.Id);
        h.ViewModel.Factory.Explorer.Selected = Root(h, other);
        open("SELECT 3");
        h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<QueryConsoleViewModel>().Source.Id.ShouldBe(source.Id);
    }

    [AvaloniaFact]
    [Feature("UIUX-0068")]
    public async Task Tabs_made_from_ids_codes_and_pins_asked_through_the_prompt()
    {
        var (h, source) = Scripted();
        using var _ = h;
        var create = h.ViewModel.Factory.DocumentCreator!;
        create(ServerHelpViewModel.KindName, $"{ServerHelpViewModel.KindName}:{Guid.NewGuid():N}").ShouldBeNull("an unknown data source");
        create(ServerHelpViewModel.KindName, $"{ServerHelpViewModel.KindName}:{source.Id:N}").ShouldBeOfType<ServerHelpViewModel>();

        // A sign-in code for the cloud explorer, asked through the prompt.
        var cloud = h.ViewModel.OpenCloudExplorer();
        var code = cloud.AskCode("Code", TestContext.Current.CancellationToken);
        h.ViewModel.Prompt.IsOpen.ShouldBeTrue();
        h.ViewModel.Prompt.Text = "123456";
        h.ViewModel.Prompt.Accept();
        (await code).ShouldBe("123456");

        // The PIN: cancelled, then given.
        var pin = h.Services.PinPrompt!("Plain", TestContext.Current.CancellationToken);
        await Until(() => h.ViewModel.Prompt.IsOpen, "the PIN question");
        h.ViewModel.Prompt.Cancel();
        (await pin).ShouldBeNull();
        pin = h.Services.PinPrompt!("Plain", TestContext.Current.CancellationToken);
        await Until(() => h.ViewModel.Prompt.IsOpen, "the PIN question");
        h.ViewModel.Prompt.Text = "1234";
        h.ViewModel.Prompt.Accept();
        (await pin).ShouldBe("1234");

        // The menu asked for, without and with someone listening.
        h.ViewModel.RequestMenu();
        var heard = 0;
        h.ViewModel.MenuRequested += (_, _) => heard++;
        h.ViewModel.RequestMenu();
        heard.ShouldBe(1);

        // A console's bookmarks are found by Search everywhere, each time it is asked.
        var marked = h.ViewModel.OpenConsole(source, "SELECT 1\nSELECT 2");
        marked.ToggleBookmark(2);
        h.Services.Search.Search(marked.Title).ShouldContain(r => r.Title.Contains(marked.Title, StringComparison.Ordinal));
        h.Services.Search.Search(marked.Title).ShouldContain(r => r.Title.Contains(marked.Title, StringComparison.Ordinal));

        // Saving with no file or model active does nothing.
        h.ViewModel.Factory.Show(h.ViewModel.Factory.Welcome);
        await h.ViewModel.SaveFileAsync();
    }

    [AvaloniaFact]
    [Feature("EXPL-0088")]
    public async Task Objects_with_and_without_a_schema_open_reveal_and_are_searched()
    {
        var (h, source) = Scripted();
        using var _ = h;
        var root = Root(h, source);
        var database = new DbObject(ObjectKind.Database, "db");
        var schema = database.Add(new DbObject(ObjectKind.Schema, "s"));
        var table = schema.Add(new DbObject(ObjectKind.Table, "t"));
        table.Add(new DbObject(ObjectKind.Column, "id"));
        var loose = database.Add(new DbObject(ObjectKind.Table, "u"));
        root.Adopt(database);

        // Opened from the explorer: with its schema, without one; anything else opens nothing.
        h.ViewModel.OpenObject(new ObjectNode(root, null, table));
        h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<TableEditorViewModel>().Table.Schema.ShouldBe("s");
        h.ViewModel.OpenObject(new ObjectNode(root, null, loose));
        var editor = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<TableEditorViewModel>();
        editor.Table.Schema.ShouldBeNull();
        var count = h.ViewModel.Factory.OpenDocuments.Count;
        h.ViewModel.OpenObject(new ObjectNode(root, null, schema));
        h.ViewModel.Factory.OpenDocuments.Count.ShouldBe(count);

        // The editor reads the table's metadata from the explorer, or from nowhere for a source the explorer lacks.
        await editor.ReloadAsync();
        var unlisted = new DataSource { Name = "Unlisted", DriverId = "scripted", Host = "localhost", PasswordSource = PasswordSource.None };
        var orphan = h.ViewModel.OpenTable(unlisted, new Sdk.Editing.TableRef("s", "t"));
        await orphan.ReloadAsync();

        // Revealed by name: any schema, the right one, a schema the object lacks, another schema; a column is not searched.
        h.ViewModel.RevealObject(source, null, "t").ShouldBeTrue();
        h.ViewModel.RevealObject(source, "S", "t").ShouldBeTrue();
        h.ViewModel.RevealObject(source, "s", "u").ShouldBeFalse();
        h.ViewModel.RevealObject(source, "other", "t").ShouldBeFalse();
        h.ViewModel.RevealObject(source, null, "id").ShouldBeFalse();
        h.ViewModel.RevealObject(unlisted, null, "t").ShouldBeFalse();

        // Search Everywhere: the objects of the explorer's loaded sources (a source not loaded adds nothing).
        h.Services.DataSources.Save(new DataSource { Name = "Not loaded", DriverId = "scripted", Host = "localhost", PasswordSource = PasswordSource.None });
        Root(h, source).Adopt(database);
        var items = h.ViewModel.DatabaseObjectItems().ToList();
        items.Select(i => i.Title).ShouldBe(["s", "t", "u"], ignoreOrder: true);
        items.Single(i => i.Title == "t").Keywords.ShouldBe(["s.t"]);
        items.Single(i => i.Title == "u").Keywords.ShouldBeEmpty();
    }

    [AvaloniaFact]
    [Feature("UIUX-0068")]
    public void Files_come_back_from_a_saved_session_only_while_they_exist()
    {
        var (h, source) = Scripted();
        using var _ = h;
        var kept = Path.Combine(h.Root, "kept.sql");
        File.WriteAllText(kept, "SELECT 1");
        var session = new WindowSession();
        session.Documents.Add(new DocumentSession { Kind = WelcomeDocumentViewModel.KindName, Id = "welcome" });
        session.Documents.Add(new DocumentSession { Kind = FileDocumentViewModel.KindName, Id = "file-kept", State = new() { ["path"] = kept } });
        session.Documents.Add(new DocumentSession { Kind = FileDocumentViewModel.KindName, Id = "file-gone", State = new() { ["path"] = Path.Combine(h.Root, "gone.sql") } });
        session.Documents.Add(new DocumentSession { Kind = FileDocumentViewModel.KindName, Id = "file-new" });
        session.Documents.Add(new DocumentSession { Kind = "settings", Id = "settings" });
        h.ViewModel.RestoreSession(session);
        h.ViewModel.Factory.OpenDocuments.OfType<FileDocumentViewModel>().Select(f => f.Path).ShouldContain(kept);

        // Nothing else to make tabs with: only the file and the welcome page come back.
        h.ViewModel.Factory.DocumentCreator = null;
        h.ViewModel.RestoreSession(session);
        h.ViewModel.Factory.OpenDocuments.Select(d => d.Kind).ShouldBe([WelcomeDocumentViewModel.KindName, FileDocumentViewModel.KindName]);

        // A file's text opened in a console: a saved file's folder becomes the console's, a new file has none.
        var file = h.ViewModel.Factory.OpenDocuments.OfType<FileDocumentViewModel>().Single();
        file.Target.Refresh();
        file.Target.Select(source.Id);
        file.Target.OpenInConsole();
        h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<QueryConsoleViewModel>().BaseDirectory.ShouldBe(h.Root);
        var fresh = h.ViewModel.NewFile();
        fresh.Target.Refresh();
        fresh.Target.Select(source.Id);
        fresh.Target.OpenInConsole();
        h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<QueryConsoleViewModel>().BaseDirectory.ShouldBeEmpty();
    }

    [AvaloniaFact]
    [Feature("UIUX-0018")]
    public void Paths_that_are_not_there_open_nothing()
    {
        using var h = new Harness();
        var count = h.ViewModel.Factory.OpenDocuments.Count;
        h.ViewModel.OpenFiles([Path.Combine(h.Root, "nowhere.sql"), Path.Combine(h.Root, "nowhere.sqlproj")]);
        h.ViewModel.Factory.OpenDocuments.Count.ShouldBe(count);
        var text = Path.Combine(h.Root, "notes.txt");
        File.WriteAllText(text, "notes");
        h.ViewModel.OpenFiles([text]);
        h.ViewModel.Factory.OpenDocuments.Count.ShouldBe(count + 1);

        // Recent scripts that still exist, listed each time they are asked for.
        h.Services.Settings.Current.RecentScripts.Add(text);
        h.Services.Settings.Current.RecentScripts.Add(Path.Combine(h.Root, "gone.sql"));
        h.ViewModel.OpenRecentScripts();
        h.ViewModel.OpenRecentScripts();
        h.ViewModel.Palette.Results.ShouldNotBeEmpty();
        h.ViewModel.Palette.Results.ShouldAllBe(r => r.Title.EndsWith("notes.txt", StringComparison.Ordinal), "the file gone is left out");
    }
}

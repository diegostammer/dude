using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using AvaloniaEdit;
using Dude.App.Localization;
using Dude.App.ViewModels;
using Dude.Core.Connections;
using Dude.Core.Search;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>Database actions as registered commands: run from their shortcuts and from the palette, on the active tab or the explorer's selection.</summary>
[Collection(PostgresUiCollection.Name)]
public class DatabaseCommandsUiTests(PostgresUi pg)
{
    private const RawInputModifiers Ctrl = RawInputModifiers.Control;
    private const RawInputModifiers Shift = RawInputModifiers.Shift;
    private const RawInputModifiers Alt = RawInputModifiers.Alt;

    private static string Unique(string prefix) => $"{prefix}_{Guid.NewGuid():N}"[..(prefix.Length + 9)];

    /// <summary>Clicks into the console's SQL editor and replaces its text by typing.</summary>
    private static void Write(User u, Harness h, QueryConsoleViewModel console, string sql)
    {
        u.Click(h.Window.GetVisualDescendants().OfType<TextEditor>().Single(e => e.IsEffectivelyVisible && e.DataContext == console));
        u.SelectAllAndType(sql);
    }

    [AvaloniaFact]
    [Feature("UIUX-0001", "UIUX-0019", "EXPL-0088", "MONI-0035", "EDIT-0032", "EXEC-0097", "EXEC-0113", "DATA-0016", "DATA-0062", "EXPL-0181", "EXPL-0109", "UIUX-0048")]
    public async Task Database_actions_run_from_their_shortcuts_and_the_palette()
    {
        var table = Unique("cmd");
        var later = Unique("late");
        await ExplorerUiTests.Sql(pg, $"CREATE TABLE public.{table} (id serial PRIMARY KEY, note text); INSERT INTO public.{table} (note) VALUES ('a');");
        try
        {
            using var h = new Harness();
            var u = new User(h);
            var f = h.ViewModel.Factory;
            pg.Add(h, "Cmds");
            var node = await u.ExpandSource(h, "Cmds");
            u.Click(u.TreeRow("Cmds"));

            // New console on the selected data source; format; run the statement; run all.
            u.Press(PhysicalKey.Q, Ctrl | Shift);
            var console = f.ActiveDocument.ShouldBeOfType<QueryConsoleViewModel>();
            console.Source.Name.ShouldBe("Cmds");
            Write(u, h, console, "select   1   as one");
            u.Press(PhysicalKey.L, Ctrl | Alt);
            console.Text.ShouldNotBe("select   1   as one");
            u.Press(PhysicalKey.Enter, Ctrl);
            await Until(() => console.Results.Count == 1 && !console.IsRunning, "the statement");
            // The same from the palette (the console's own buttons also answer Ctrl+Enter and Ctrl+Alt+L).
            Write(u, h, console, "select   2   as two");
            u.RunFromPalette(T("Console.Format"));
            console.Text.ShouldNotBe("select   2   as two");
            u.RunFromPalette(T("Cmd.RunStatement"));
            await Until(() => console.Results.Count == 1 && console.Results[0].Columns[0].Name == "two" && !console.IsRunning, "the statement from the palette");
            Write(u, h, console, "select 1; select 2;");
            u.Press(PhysicalKey.Enter, Ctrl | Shift);
            await Until(() => console.Results.Count == 2 && !console.IsRunning, "both statements");

            // Commit and roll back an open transaction.
            Write(u, h, console, $"begin; insert into public.{table} (note) values ('b');");
            u.Press(PhysicalKey.Enter, Ctrl | Shift);
            await Until(() => console.InTransaction && !console.IsRunning, "the transaction");
            u.Press(PhysicalKey.Enter, Ctrl | Alt | Shift);
            await Until(() => !console.InTransaction, "the commit");
            console.Output.ShouldContain(Loc.Instance["Console.Committed"]);
            Write(u, h, console, $"begin; insert into public.{table} (note) values ('gone');");
            u.Press(PhysicalKey.Enter, Ctrl | Shift);
            await Until(() => console.InTransaction && !console.IsRunning, "the second transaction");
            u.Press(PhysicalKey.Backspace, Ctrl | Alt | Shift);
            await Until(() => !console.InTransaction, "the rollback");
            console.Output.ShouldContain(Loc.Instance["Console.RolledBack"]);

            // Cancel a long statement from the palette.
            Write(u, h, console, "select pg_sleep(30);");
            u.Press(PhysicalKey.Enter, Ctrl);
            await Until(() => console.IsRunning, "the sleep to start");
            await Task.Delay(300, TestContext.Current.CancellationToken);
            u.RunFromPalette(T("Console.Cancel"));
            await Until(() => !console.IsRunning, "the cancel", seconds: 20);

            // Refresh the selected data source: a table made meanwhile appears, and Search Everywhere finds it.
            await ExplorerUiTests.Sql(pg, $"CREATE TABLE public.{later} (id int PRIMARY KEY)");
            u.Click(u.TreeRow("Cmds"));
            var model = node.Model;
            u.Press(PhysicalKey.F5, Ctrl);
            await Until(() => node is { IsLoading: false, Model: not null } && node.Model != model, "the refresh");
            u.Press(PhysicalKey.K, Ctrl);
            u.Type(later);
            h.ViewModel.Palette.Results[0].Kind.ShouldBe(SearchResultKind.DatabaseObject);
            u.Press(PhysicalKey.Escape);

            // Objects that are not tables are shown in the explorer.
            u.Press(PhysicalKey.K, Ctrl);
            u.Type("order_count");
            h.ViewModel.Palette.Results[0].Detail.ShouldStartWith("Function · sales");
            u.Press(PhysicalKey.Enter);
            f.IsToolVisible(f.Explorer).ShouldBeTrue();
            f.Explorer.Selected.ShouldNotBeNull();

            // Search Everywhere opens a table in the data editor; F5 reloads it; submit, commit and roll back data changes.
            u.Press(PhysicalKey.K, Ctrl);
            u.Type(table);
            h.ViewModel.Palette.Results[0].Detail.ShouldBe("Table · public · Cmds");
            h.ViewModel.Palette.Preview.ShouldNotBeNull().ShouldContain("note");
            h.Screenshot("57-search-database-object");
            u.Press(PhysicalKey.Enter);
            var editor = f.ActiveDocument.ShouldBeOfType<TableEditorViewModel>();
            editor.Table.Name.ShouldBe(table);
            await Until(() => editor.Rows.Count == 2 && !editor.IsBusy, "the table's rows");

            // Its link opens it again (on the data source of the same server).
            u.Click(u.TabHeader(h, editor));
            u.RunFromPalette(T("Cmd.CopyLink"));
            var link = await h.ClipboardText();
            link.ShouldBe($"dude://open?kind=table&source=Cmds&host={pg.Host}&port={pg.Port}&database=shop&schema=public&name={table}");
            u.Press(PhysicalKey.H, Ctrl | Shift);
            u.RunFromPalette(T("Cmd.OpenLink"));
            u.SelectAllAndType(link!);
            u.Press(PhysicalKey.Enter);
            f.ActiveDocument.ShouldBe(editor);
            u.Click(u.Find<Button>(T("Table.AddRow")));
            editor.HasChanges.ShouldBeTrue();
            u.RunFromPalette(T("Cmd.SubmitChanges"));
            await Until(() => !editor.HasChanges && editor.Rows.Count == 3 && !editor.IsBusy, "the submitted row");
            u.Press(PhysicalKey.Enter, Ctrl | Alt | Shift); // auto-commit: nothing is pending, commit and roll back change nothing
            u.Press(PhysicalKey.Backspace, Ctrl | Alt | Shift);
            editor.InTransaction.ShouldBeFalse();
            u.Press(PhysicalKey.F5);
            await Until(() => editor.Rows.Count == 3 && !editor.IsBusy, "the reload");
            u.RunFromPalette(T("Cmd.ReloadTable"));
            await Until(() => editor.Rows.Count == 3 && !editor.IsBusy, "the second reload");

            // F4 opens the table selected in the explorer; "Query in console" queries it.
            u.Press(PhysicalKey.W, Ctrl);
            u.Open("public");
            u.Open(T("Explorer.Tables"));
            u.Click(u.TreeRow(table));
            u.Press(PhysicalKey.F4);
            f.ActiveDocument.ShouldBeOfType<TableEditorViewModel>().Table.Name.ShouldBe(table);
            u.Click(u.TreeRow(table));
            u.RunFromPalette(T("Cmd.CopyLinkNoHost"));
            (await h.ClipboardText()).ShouldBe($"dude://open?kind=table&source=Cmds&database=shop&schema=public&name={table}");
            u.Click(u.TreeRow(table));
            u.RunFromPalette(T("Explorer.QueryInConsole"));
            var query = f.ActiveDocument.ShouldBeOfType<QueryConsoleViewModel>();
            query.Text.ShouldContain(table);
            await Until(() => query.Results.Count == 1 && !query.IsRunning, "the query of the table");

            // The data source: edit it, make a new one, disconnect it.
            u.Click(u.TreeRow("Cmds"));
            u.RunFromPalette(T("Explorer.Edit"));
            f.ActiveDocument.ShouldBeOfType<DataSourceEditorViewModel>().IsNew.ShouldBeFalse();
            u.RunFromPalette(T("Explorer.NewConnection"));
            f.ActiveDocument.ShouldBeOfType<DataSourceEditorViewModel>().IsNew.ShouldBeTrue();
            u.Click(u.TreeRow("Cmds"));
            u.RunFromPalette(T("Explorer.Disconnect"));
            await Until(() => !h.SourceNode("Cmds").IsConnected, "the disconnect");

            // Settings → Advanced "grid.maxRows" limits how many rows a console fetches.
            u.OpenSettingsPage(T("Settings.Page.Advanced"));
            u.Fill(T("Settings.AdvancedOptions"), "grid.maxRows = 5");
            u.Click(u.TreeRow("Cmds"));
            u.Press(PhysicalKey.Q, Ctrl | Shift);
            var limited = f.ActiveDocument.ShouldBeOfType<QueryConsoleViewModel>();
            limited.MaxRows.ShouldBe(5);
            Write(u, h, limited, "select generate_series(1, 20)");
            u.Press(PhysicalKey.Enter, Ctrl);
            await Until(() => limited.Results.Count == 1 && !limited.IsRunning, "the limited query");
            limited.Results[0].Rows.Count.ShouldBe(5);
            limited.Results[0].Truncated.ShouldBeTrue();

            // The drivers monitor shows PostgreSQL's open connections and closes them.
            u.OpenSettingsPage(T("Settings.Page.Diagnostics"));
            var row = h.ViewModel.Settings.Drivers.Single();
            row.HasConnections.ShouldBeTrue();
            row.Text.ShouldStartWith("PostgreSQL (postgresql): ");
            u.Click(u.Find<Button>(Loc.Instance.Format("Diagnostics.CloseConnections", "PostgreSQL")));
            await Until(() => h.Services.Connections.Open.Count == 0, "the connections to close");
            h.ViewModel.Settings.Drivers.Single().HasConnections.ShouldBeFalse();
        }
        finally
        {
            await ExplorerUiTests.Sql(pg, $"DROP TABLE IF EXISTS public.{table}; DROP TABLE IF EXISTS public.{later};");
        }
    }

    [AvaloniaFact]
    [Feature("CONN-0031", "UIUX-0049")]
    public async Task A_password_asked_for_can_be_saved_from_the_prompt()
    {
        using var h = new Harness();
        var u = new User(h);
        var source = pg.Add(h, "Asked", password: PasswordSource.Prompt);
        u.Click(u.TreeRow("Asked"));
        u.Press(PhysicalKey.Q, Ctrl | Shift);
        var console = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<QueryConsoleViewModel>();
        Write(u, h, console, "select 1");
        u.Press(PhysicalKey.Enter, Ctrl);
        await Until(() => h.ViewModel.Prompt is { IsOpen: true, IsSecret: true }, "the password prompt");
        u.Type(PostgresUi.Password);
        u.Check(T("DataSource.SavePassword"), false);
        u.Check(T("DataSource.SavePassword"));
        h.Screenshot("58-password-prompt");
        u.Click(u.Find<Button>(T("Common.Ok")));
        await Until(() => console.Results.Count == 1 && !console.IsRunning, "the query");
        (h.Services.Secrets.Get(source.SecretKey) ?? h.Services.SessionSecrets.Get(source.SecretKey)).ShouldBe(PostgresUi.Password);
    }

    [AvaloniaFact]
    [Feature("UIUX-0092")]
    public async Task A_link_to_a_database_has_no_schema()
    {
        using var h = new Harness();
        var u = new User(h);
        pg.Add(h, "Links");
        var node = await u.ExpandSource(h, "Links");
        var database = Flatten(node).OfType<ObjectNode>().FirstOrDefault(n => n.Model.Kind == Dude.Sdk.Metadata.ObjectKind.Database);
        if (database is null)
        {
            return; // this server shows the database's schemas directly
        }

        u.Click(u.TreeRow(database.Label));
        var link = h.ViewModel.CurrentLink().ShouldNotBeNull();
        link.Schema.ShouldBeNull();
        link.Name.ShouldBe("shop");
    }

    private static IEnumerable<ExplorerNode> Flatten(ExplorerNode node) => node.Children.SelectMany(Flatten).Prepend(node);
}

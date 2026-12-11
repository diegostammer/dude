using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using Dude.Core.Settings;
using Dude.Sql.Formatting;
using static Dude.App.Tests.ExplorerUserExtensions;
using static Dude.App.Tests.SqlServerEditorUiTests;

namespace Dude.App.Tests;

/// <summary>
/// The T-SQL formatter's options on the Code style page: JOIN/ON lines, aliases with or without AS and lined up, square
/// brackets, a before-and-after preview in a chosen dialect, and the style shared as a JSON file; the formatted script
/// still runs on SQL Server.
/// </summary>
[Collection(SqlServerUiCollection.Name)]
public sealed class SqlServerFormatterUiTests(SqlServerUi ms)
{
    private const string Query = "select [o].[name] n, count(*) as objects from [sys].[objects] o join sys.schemas s on s.schema_id = o.schema_id group by o.name";

    [AvaloniaFact]
    [Feature("EDIT-0022", "EDIT-0237", "EDIT-0238")]
    public async Task Formatter_options_preview_and_json_style_shape_t_sql_that_still_runs()
    {
        using var h = new Harness();
        var u = new User(h);
        var dialogs = new FakeFileDialogs();
        h.ViewModel.FileDialogs = dialogs;
        var style = () => h.Services.Settings.Current.CodeStyle;

        // The options, seen at once in the preview of a statement of the user's own, in SQL Server's dialect.
        u.OpenSettingsPage(T("Settings.Page.CodeStyle"));
        var server = h.Services.Drivers.Get("sqlserver").Info.Name;
        u.Find<ComboBox>(T("Settings.PreviewDialect")).SelectedItem.ShouldBeOfType<PreviewDialect>().Name.ShouldBe(server);
        u.Fill(T("Settings.PreviewBefore"), "select [a] x, b as y from [t] join u on u.id = t.id");
        Preview(u).ShouldBe("SELECT [a] x,\n    b AS y\nFROM [t]\nJOIN u\n    ON u.id = t.id\n");
        u.Check(T("Settings.BreakBeforeOn"), false);
        u.Pick(T("Settings.AliasStyle"), T("Enum.AliasStyle.WithAs"));
        u.Check(T("Settings.AlignAliases"));
        u.Check(T("Settings.RemoveBrackets"));
        Preview(u).ShouldBe("SELECT a AS x,\n    b    AS y\nFROM t\nJOIN u ON u.id = t.id\n");
        h.Screenshot("mssql-code-style-preview");
        (style().BreakBeforeOn, style().AliasStyle, style().AlignAliases, style().RemoveBrackets).ShouldBe((false, AliasStyle.WithAs, true, true));

        // Brackets are SQL Server's: in PostgreSQL's preview they stay, as in plain standard SQL.
        u.Pick(T("Settings.PreviewDialect"), h.Services.Drivers.Get("postgresql").Info.Name);
        Preview(u).ShouldContain("[a] x,");
        u.Pick(T("Settings.PreviewDialect"), T("Settings.StandardSql"));
        Preview(u).ShouldContain("[a]");
        u.Pick(T("Settings.PreviewDialect"), server);

        // The style goes to a JSON file and comes back from it; a file that is no style changes nothing.
        var json = Path.Combine(h.Root, "codestyle.json");
        dialogs.SaveAs.Enqueue(json);
        u.Click(T("Settings.ExportCodeStyle"));
        await Until(() => File.Exists(json), "the exported style");
        CodeStyleSettings.FromJson(File.ReadAllText(json)).AliasStyle.ShouldBe(AliasStyle.WithAs);
        u.Pick(T("Settings.AliasStyle"), T("Enum.AliasStyle.WithoutAs"));
        u.Check(T("Settings.RemoveBrackets"), false);
        dialogs.Files.Enqueue([json]);
        u.Click(T("Settings.ImportCodeStyle"));
        await Until(() => style().AliasStyle == AliasStyle.WithAs, "the imported style");
        style().RemoveBrackets.ShouldBeTrue();
        u.Find<ComboBox>(T("Settings.AliasStyle")).SelectedItem.ShouldBe(AliasStyle.WithAs);
        var broken = Path.Combine(h.Root, "broken.json");
        File.WriteAllText(broken, "[1, 2]");
        dialogs.Files.Enqueue([broken]);
        u.Click(T("Settings.ImportCodeStyle"));
        await Until(() => h.Services.Notifications.History.Any(n => n.Title == T("Settings.ImportCodeStyle")), "the import error");
        style().AliasStyle.ShouldBe(AliasStyle.WithAs);
        dialogs.Files.Enqueue([]);
        u.Click(T("Settings.ImportCodeStyle"));

        // A T-SQL query formatted in a SQL Server console runs as before.
        var console = h.ViewModel.OpenConsole(ms.Add(h, database: "master"));
        await Run(u, h, console, Query);
        var rows = console.Results.Single().Rows.Count;
        u.Click(h.In<Button>(console, T("Console.Format")));
        console.Text.ShouldBe(
            "SELECT o.name AS n,\n    count(*)  AS objects\nFROM sys.objects AS o\nJOIN sys.schemas AS s ON s.schema_id = o.schema_id\nGROUP BY o.name\n");
        var before = console.Log.Count;
        u.Click(h.In<Button>(console, T("Console.RunScript")));
        await Settled(console, () => console.Log.Count > before, "the formatted query");
        console.Results.Single().Rows.Count.ShouldBe(rows);
        await h.Services.Connections.DisconnectAllAsync();
    }

    private static string Preview(User u) => u.Find<SelectableTextBlock>("StylePreview").Text!;
}

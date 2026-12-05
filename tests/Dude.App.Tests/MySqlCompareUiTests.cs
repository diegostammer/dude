using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Dude.App.ViewModels;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

[Collection(MySqlServerUiCollection.Name)]
public sealed class MySqlCompareUiTests(MySqlServerUi my) : MySqlCompareUiTestsBase(my, mariaDb: false);

[Collection(MySqlServerUiCollection.Name)]
public sealed class MariaDbCompareUiTests(MySqlServerUi my) : MySqlCompareUiTestsBase(my, mariaDb: true);

/// <summary>
/// Comparing on MySQL and MariaDB, as a user does it: two schemas (live, from a script or a model file) with a report
/// of their differences and the script that synchronizes the target (ALTER, or DROP and CREATE into another database);
/// the rows of two tables matched by mapped columns and filtered, with the script that makes them equal.
/// </summary>
public abstract class MySqlCompareUiTestsBase(MySqlServerUi my, bool mariaDb) : MySqlServerTests(my, mariaDb)
{
    private const string Source = """
        CREATE TABLE customers (id INT PRIMARY KEY, name VARCHAR(40) NOT NULL, email VARCHAR(80), INDEX customers_name (name));
        CREATE TABLE orders (id INT PRIMARY KEY, customer_id INT, total DECIMAL(8,2), CONSTRAINT orders_customer FOREIGN KEY (customer_id) REFERENCES customers (id));
        CREATE VIEW names AS SELECT name FROM customers;
        INSERT INTO customers VALUES (1, 'ada', 'ada@example.com'), (2, 'grace', NULL);
        """;

    private const string Target = """
        CREATE TABLE customers (id INT PRIMARY KEY, name VARCHAR(20));
        CREATE TABLE legacy (id INT);
        INSERT INTO customers VALUES (1, 'ada');
        """;

    [AvaloniaFact]
    [Feature("CMPR-0065", "CMPR-0063", "CMPR-0060")]
    public async Task Mysql_schemas_are_compared_reported_and_synchronized_by_alter_or_by_drop_and_create()
    {
        var a = await My.NewDatabaseAsync("cmpa", Source);
        var b = await My.NewDatabaseAsync("cmpb", Target);
        var c = await My.NewDatabaseAsync("cmpc");
        try
        {
            using var h = new Harness();
            var u = new User(h);
            var dialogs = new FakeFileDialogs();
            h.ViewModel.FileDialogs = dialogs;
            My.Add(h);
            await u.ExpandSource(h, "Shop");
            u.Open(a);

            // Two live schemas: what the target lacks, what only it has, what differs.
            u.ChooseFromSubmenu(u.TreeRow(a), T("Explorer.SchemaTools"), T("SchemaCompare.Open"));
            var compare = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<SchemaCompareViewModel>();
            compare.Left.Schema.ShouldBe(a);
            u.Fill(Format("SchemaCompare.SideSchema", T("SchemaCompare.Target")), b);
            u.Click(u.Find<Button>(T("SchemaCompare.Run")));
            await Until(() => !compare.IsBusy && compare.Differences.Count > 0, "the differences");
            compare.StatusIsError.ShouldBeFalse(compare.Status);
            compare.Differences.Select(d => $"{d.Kind} {d.Name}: {d.Change}").ShouldBe(
            [
                $"table customers: {T("SchemaCompare.Change.Changed")}", $"table legacy: {T("SchemaCompare.Change.Extra")}",
                $"table orders: {T("SchemaCompare.Change.Missing")}", $"view names: {T("SchemaCompare.Change.Missing")}",
            ]);
            var customers = compare.Differences[0].Details;
            customers.ShouldContain("+ column email: VARCHAR(80) NULL");
            customers.ShouldContain("~ column name: VARCHAR(20) NULL → VARCHAR(40) NOT NULL");
            customers.ShouldContain("+ index customers_name: Index (name)");
            h.Screenshot(MariaDb ? "mariadb-schema-compare" : "mysql-schema-compare");
            u.ClickCell(u.Find<DataGrid>(T("SchemaCompare.DifferencesGrid")), 1, T("SchemaCompare.Name"));

            // The report, copied and saved.
            u.Click(u.Find<TabItem>(T("SchemaCompare.ReportTab")));
            u.Click(u.Find<Button>(T("SchemaCompare.CopyReport")));
            var report = (await h.ClipboardText()).ShouldNotBeNull();
            report.ShouldContain($"Source: Shop: {a}");
            report.ShouldContain("Missing table orders");
            u.Click(u.Find<TextBox>(T("SchemaCompare.ReportText"))); // read in the tab as well
            var saved = Path.Combine(h.Root, "diff.txt");
            dialogs.SaveAs.Enqueue(saved);
            u.Click(u.Find<Button>(T("SchemaCompare.SaveReport")));
            await Until(() => File.Exists(saved), "the saved report");

            // The ALTER script: copied, then run in a console of the target; afterwards only the extra table differs.
            u.Click(u.Find<TabItem>(T("SchemaCompare.ScriptTab")));
            compare.Script.ShouldContain($"ALTER TABLE `{b}`.`customers`");
            compare.Script.ShouldContain($"CREATE TABLE IF NOT EXISTS `{b}`.`orders`");
            compare.Script.ShouldNotContain("legacy");
            u.Click(u.Find<TextBox>(T("SchemaCompare.ScriptText")));
            u.Check(T("SchemaCompare.DropExtra"));
            compare.Script.ShouldStartWith($"DROP TABLE IF EXISTS `{b}`.`legacy`;");
            u.Check(T("SchemaCompare.DropExtra"), false);
            u.Click(u.Find<Button>(T("SchemaCompare.CopyScript")));
            (await h.ClipboardText()).ShouldBe(compare.Script);
            var script = Path.Combine(h.Root, "sync.sql");
            dialogs.SaveAs.Enqueue(script);
            u.Click(u.Find<Button>(T("SchemaCompare.SaveScript")));
            await Until(() => File.Exists(script), "the saved script");
            u.Click(u.Find<Button>(T("SchemaCompare.OpenScript")));
            var console = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<QueryConsoleViewModel>();
            console.Text.ShouldBe(compare.Script);
            await RunAll(h, u, console);
            (await My.ScalarAsync("SELECT COUNT(*) FROM information_schema.COLUMNS WHERE TABLE_NAME = 'customers' AND COLUMN_NAME = 'email' AND TABLE_SCHEMA = '" + b + "'", null)).ShouldBe(1L);
            (await My.ScalarAsync("SELECT name FROM customers", b)).ShouldBe("ada", "ALTER keeps the rows");
            h.ViewModel.Factory.OpenDocument(compare);
            u.Click(u.Find<Button>(T("SchemaCompare.Run")));
            await Until(() => !compare.IsBusy && compare.Differences.Count == 1, "the comparison after the sync");
            compare.Differences.Single().Name.ShouldBe("legacy");

            // DROP and CREATE into another database, as an export does.
            // With the rows: the tables are created and filled.
            u.Fill(Format("SchemaCompare.SideSchema", T("SchemaCompare.Target")), c);
            u.Check(T("SchemaCompare.CopyData"));
            u.Click(u.Find<Button>(T("SchemaCompare.Run")));
            await Until(() => !compare.IsBusy && compare.Differences.Count == 3, "the empty database's differences");
            u.Click(u.Find<TabItem>(T("SchemaCompare.Differences"))); // back to the list of differences
            u.Find<DataGrid>(T("SchemaCompare.DifferencesGrid")).IsEffectivelyVisible.ShouldBeTrue();
            u.Pick(T("SchemaCompare.Mode"), T("SchemaCompare.ModeRecreate"));
            compare.Script.ShouldContain($"DROP TABLE IF EXISTS `{c}`.`customers`;");
            compare.Script.ShouldContain("ada@example.com");
            u.Click(u.Find<TabItem>(T("SchemaCompare.ScriptTab")));
            u.Click(u.Find<Button>(T("SchemaCompare.OpenScript")));
            await RunAll(h, u, h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<QueryConsoleViewModel>());
            (await My.ScalarAsync("SELECT COUNT(*) FROM information_schema.TABLES WHERE TABLE_SCHEMA = '" + c + "'", null)).ShouldBe(3L);
            (await My.ScalarAsync("SELECT GROUP_CONCAT(CONCAT(name, ':', IFNULL(email, '-')) ORDER BY id) FROM customers", c)).ShouldBe("ada:ada@example.com,grace:-");
            h.ViewModel.Factory.OpenDocument(compare);
            u.Check(T("SchemaCompare.CopyData"), false);
            compare.Script.ShouldNotContain("ada@example.com");

            // A script file as the source, a model file as the target.
            u.Pick(Format("SchemaCompare.SideKind", T("SchemaCompare.Source")), T("SchemaCompare.Script"));
            var sql = Path.Combine(h.Root, "shop.sql");
            await File.WriteAllTextAsync(sql, "CREATE TABLE customers (id INT PRIMARY KEY, name VARCHAR(40) NOT NULL, phone VARCHAR(20));", TestContext.Current.CancellationToken);
            dialogs.Files.Enqueue([sql]);
            u.Click(u.Find<Button>(Format("SchemaCompare.SideBrowse", T("SchemaCompare.Source"))));
            compare.Left.File.ShouldBe(sql);
            u.Fill(Format("SchemaCompare.SideSchema", T("SchemaCompare.Source")), "shop");
            var model = Path.Combine(h.Root, "shop.dudemodel");
            await File.WriteAllTextAsync(model, Dude.Tools.Modeling.ModelFile.Serialize(new Dude.Sdk.Modeling.DataModel
            {
                Schemas = [new() { Name = "shop", Tables = [new() { Name = "customers", Columns = [new() { Name = "id", NotNull = true }, new() { Name = "name", Type = "VARCHAR(40)", NotNull = true }] }] }],
            }), TestContext.Current.CancellationToken);
            u.Pick(Format("SchemaCompare.SideKind", T("SchemaCompare.Target")), T("SchemaCompare.Model"));
            u.Fill(Format("SchemaCompare.SideFile", T("SchemaCompare.Target")), model);
            u.Fill(Format("SchemaCompare.SideSchema", T("SchemaCompare.Target")), string.Empty);
            u.Click(u.Find<Button>(T("SchemaCompare.Run")));
            await Until(() => !compare.IsBusy && compare.Differences.Count == 1, "the file comparison");
            compare.Differences.Single().Details.ShouldContain("+ column phone: VARCHAR(20) NULL");
            u.Click(u.Find<Button>(T("SchemaCompare.OpenScript")));
            compare.Status.ShouldBe(T("SchemaCompare.TargetNotLive"));

            // Files that are not there say so.
            u.Fill(Format("SchemaCompare.SideFile", T("SchemaCompare.Target")), Path.Combine(h.Root, "missing.dudemodel"));
            u.Click(u.Find<Button>(T("SchemaCompare.Run")));
            await Until(() => !compare.IsBusy && compare.StatusIsError, "the error");
        }
        finally
        {
            await My.DropDatabaseAsync(a);
            await My.DropDatabaseAsync(b);
            await My.DropDatabaseAsync(c);
        }
    }

    [AvaloniaFact]
    [Feature("CMPR-0064")]
    public async Task Mysql_rows_of_tables_with_other_column_names_are_mapped_filtered_compared_and_synchronized()
    {
        var db = await My.NewDatabaseAsync("map", """
            CREATE TABLE people (id INT PRIMARY KEY, full_name VARCHAR(40), City VARCHAR(40), note VARCHAR(40));
            CREATE TABLE persons (PersonId INT PRIMARY KEY, fullname VARCHAR(40), city VARCHAR(40), remark VARCHAR(40));
            INSERT INTO people VALUES (1, 'ada', 'london', 'a'), (2, 'grace', 'arlington', 'b'), (3, 'linus', 'helsinki', 'c'), (9, 'ignored', 'x', 'd');
            INSERT INTO persons VALUES (1, 'ada', 'london', 'other'), (2, 'grace', 'new york', 'b'), (4, 'ken', 'murray hill', 'e'), (8, 'old', 'y', 'f');
            """);
        try
        {
            using var h = new Harness();
            var u = new User(h);
            My.Add(h);
            await u.OpenTable(h, db, "people");
            u.Button(T("Table.Compare"));
            await u.AnswerPrompt(h, $"{db}.persons");
            var compare = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<CompareDataViewModel>();

            // Without a mapping only columns of the same name are compared: here there is no shared key.
            u.Button(T("Compare.Run"));
            await Until(() => !compare.IsBusy && compare.SummaryIsError, "no key");

            // Automatic mapping pairs names in another case or without underscores; the key comes from the primary key.
            u.Button(T("Compare.MapColumns"));
            await Until(() => !compare.IsBusy && compare.Mappings.Count == 4, "the mapping");
            compare.Mappings.Select(m => $"{m.Left}={m.Right}{(m.IsKey ? " key" : string.Empty)}").ShouldBe(["id= key", "full_name=fullname", "City=city", "note="]);
            compare.Summary.ShouldBe(Format("Compare.Mapped", 2, 4));

            // Manual mapping: the key and the remaining column, picked from the second table's columns.
            u.Pick(Format("Compare.MapRightOf", "id"), "PersonId");
            u.Pick(Format("Compare.MapRightOf", "note"), "remark");
            u.Check(Format("Compare.MapKeyOf", "id"), false);
            u.Check(Format("Compare.MapKeyOf", "id"));
            compare.Mappings[0].IsKey.ShouldBeTrue();
            u.Check(Format("Compare.MapKeyOf", "note"));
            u.Check(Format("Compare.MapKeyOf", "note"), false);

            // WHERE filters limit the compared rows of each side.
            u.Fill(T("Compare.LeftWhere"), "id < 9");
            u.Fill(T("Compare.RightWhere"), "PersonId <> 8");
            u.Button(T("Compare.Run"));
            await Until(() => !compare.IsBusy && compare.Differences.Count == 4, "the comparison");
            compare.SummaryIsError.ShouldBeFalse(compare.Summary);
            compare.Differences.Select(d => $"{d.Kind} {d.Key} {d.Columns}").ShouldBe(
            [
                $"{T("Compare.Changed")} 1 note", $"{T("Compare.Changed")} 2 City", $"{T("Compare.Removed")} 3 ", $"{T("Compare.Added")} 4 ",
            ]);
            h.Screenshot(MariaDb ? "mariadb-data-compare-mapping" : "mysql-data-compare-mapping");

            // The script that makes the second table like the first, run in a console.
            u.Click(u.Find<Expander>(T("Compare.SyncScript")).GetVisualDescendants().OfType<Avalonia.Controls.Primitives.ToggleButton>().First());
            compare.SyncScript.ShouldBe(string.Join("\n",
                $"UPDATE {db}.persons SET remark = 'a' WHERE PersonId = 1;",
                $"UPDATE {db}.persons SET city = 'arlington' WHERE PersonId = 2;",
                $"INSERT INTO {db}.persons (PersonId, fullname, city, remark) VALUES (3, 'linus', 'helsinki', 'c');"));
            u.Click(u.Find<TextBox>(T("Compare.SyncText")));
            u.Check(T("Compare.DeleteExtra"));
            compare.SyncScript.ShouldEndWith($"DELETE FROM {db}.persons WHERE PersonId = 4;");
            u.Click(u.Find<Button>(T("Compare.CopySync")));
            (await h.ClipboardText()).ShouldBe(compare.SyncScript);
            u.Click(u.Find<Button>(T("Compare.OpenSync")));
            await RunAll(h, u, h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<QueryConsoleViewModel>());
            (await My.ScalarAsync("SELECT GROUP_CONCAT(CONCAT(PersonId, ':', city, ':', remark) ORDER BY PersonId) FROM persons", db))
                .ShouldBe("1:london:a,2:arlington:b,3:helsinki:c,8:y:f");

            // Compared again, the filtered rows are the same; clearing the mapping goes back to names.
            h.ViewModel.Factory.OpenDocument(compare);
            u.Button(T("Compare.Run"));
            await Until(() => !compare.IsBusy && compare.Summary == Format("Compare.Summary", 3, 0, 0, 0), "no differences");
            compare.SyncScript.ShouldBeEmpty();
            u.Button(T("Compare.ClearMapping"));
            compare.HasMappings.ShouldBeFalse();
        }
        finally
        {
            await My.DropDatabaseAsync(db);
        }
    }

    /// <summary>Runs the console's script, saying yes to the confirmations it asks.</summary>
    private static async Task RunAll(Harness h, User u, QueryConsoleViewModel console)
    {
        u.Click(h.In<Button>(console, T("Console.RunScript")));
        await Until(() =>
        {
            if (console.Question is { IsError: true } failed)
            {
                throw new InvalidOperationException(failed.Detail + "\n" + console.Text);
            }

            if (console.Question is { IsError: false })
            {
                u.Click(h.In<Button>(console, T("Common.Ok")));
            }

            return !console.IsRunning && console.Question is null;
        }, "the script");
        console.Output.ShouldNotContain(o => o.Contains("ERROR", StringComparison.OrdinalIgnoreCase), string.Join("\n", console.Output));
    }

    private static string Format(string key, params object[] values) => string.Format(System.Globalization.CultureInfo.CurrentCulture, T(key), values);
}

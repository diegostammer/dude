using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using Dude.Tools.Modeling;
using static Dude.App.Tests.ConnectionUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// Synchronising a model with a live MySQL/MariaDB database as a user does it: compare, read the differences side by
/// side, choose a direction for each, and apply them to the model and to the database.
/// </summary>
[Collection(ModelServerCollection.Name)]
public class ModelSyncUiTests(ModelServer server)
{
    private static string T(string key) => Localization.Loc.Instance[key];

    private static string Direction(string key) => Localization.Loc.Instance.Format("Model.Sync.DirectionOf", key);

    [AvaloniaFact]
    [Feature("CMPR-0061", "CMPR-0062")]
    public async Task A_model_and_its_database_are_compared_and_synchronised_both_ways()
    {
        var schema = $"sync_{Guid.NewGuid():N}"[..13];
        await server.Run($"""
            CREATE DATABASE `{schema}`;
            CREATE TABLE `{schema}`.customers (id INT NOT NULL PRIMARY KEY, name VARCHAR(40));
            CREATE TABLE `{schema}`.legacy (id INT NOT NULL PRIMARY KEY);
            CREATE VIEW `{schema}`.recent AS SELECT id FROM `{schema}`.customers;
            CREATE PROCEDURE `{schema}`.greet() SELECT 1;
            """);
        using var h = new Harness();
        var u = new User(h);
        server.Add(h);
        var model = await u.NewModel(h);
        u.ModelMenu("Model.Menu.Engineering", T("Model.ImportScript"));
        u.Field(T("Model.ScriptToImport"), """
            CREATE TABLE customers (id INT NOT NULL PRIMARY KEY, name VARCHAR(40), email VARCHAR(80));
            CREATE TABLE orders (id INT NOT NULL PRIMARY KEY, customer_id INT, CONSTRAINT fk_customer FOREIGN KEY (customer_id) REFERENCES customers (id));
            CREATE PROCEDURE greet() SELECT 2;
            """);
        u.Field(T("DataSource.DefaultSchema"), schema);
        u.Tap(T("Model.Import"));

        // Compare: the differences are grouped, each with its direction, and both sides' DDL show side by side.
        u.ModelMenu("Model.Menu.Engineering", T("Model.Sync.Menu"));
        var sync = model.ActiveTask.ShouldBeOfType<ModelSyncViewModel>();
        u.Pick(T("Console.DataSource"), "Shop");
        u.Tap(T("Model.Sync.Compare"));
        await Until(() => sync.IsIdle && sync.IsCompared, "the comparison");
        sync.StatusIsError.ShouldBeFalse(sync.Status);
        u.Find<CheckBox>(schema).IsChecked.ShouldBe(true, "the model's schema is compared");
        u.Find<CheckBox>("shop").IsChecked.ShouldBe(false);
        sync.Groups.Select(g => g.Title).ShouldBe(
        [
            Localization.Loc.Instance.Format("Model.Sync.Group.OnlyInModel", 1),
            Localization.Loc.Instance.Format("Model.Sync.Group.OnlyInDatabase", 2),
            Localization.Loc.Instance.Format("Model.Sync.Group.Different", 2),
        ]);
        sync.Status.ShouldBe(Localization.Loc.Instance.Format("Model.Sync.Count", 5));
        u.Click(u.TreeRow($"{schema}.customers"));
        // The two sides and the script are read-only: a click puts the caret there to select and copy.
        foreach (var side in new[] { "Model.Sync.ModelSide", "Model.Sync.DatabaseSide", "Model.Sync.Script" })
        {
            var box = u.Find<TextBox>(T(side));
            u.Click(box);
            box.IsReadOnly.ShouldBeTrue();
        }

        u.Find<TextBox>(T("Model.Sync.ModelSide")).Text!.ShouldContain("`email`");
        u.Find<TextBox>(T("Model.Sync.DatabaseSide")).Text!.ShouldNotContain("`email`");
        h.Screenshot("model-sync-compare");

        // Each object goes its own way: the new column and the new table to the database, the view and the old table
        // into the model, the procedure left alone for now.
        u.Pick(Direction($"{schema}.customers"), T("Model.Sync.UpdateSource"));
        u.Pick(Direction($"{schema}.greet"), T("Model.Sync.Ignore"));
        var script = u.Find<TextBox>(T("Model.Sync.Script")).Text!;
        script.ShouldContain($"ALTER TABLE `{schema}`.`customers`");
        script.ShouldContain($"CREATE TABLE IF NOT EXISTS `{schema}`.`orders`");
        script.ShouldNotContain("greet");
        u.Tap(T("Model.Sync.ApplyToModel"));
        sync.Status.ShouldBe(Localization.Loc.Instance.Format("Model.Sync.ModelUpdated", 2));
        var mine = model.Model.Schemas.Single(s => s.Name == schema);
        mine.Tables.Select(t => t.Name).Order().ShouldBe(["customers", "legacy", "orders"]);
        mine.Views.ShouldHaveSingleItem().Name.ShouldBe("recent");
        sync.Groups.SelectMany(g => g.Items).Select(i => (i.Label, i.Direction)).ShouldBe(
            [($"{schema}.orders", SyncDirection.UpdateSource), ($"{schema}.customers", SyncDirection.UpdateSource), ($"{schema}.greet", SyncDirection.Ignore)],
            "a difference keeps its direction when the comparison is refreshed");

        u.Tap(T("Model.Sync.ApplyToDatabase"));
        await Until(() => sync.IsIdle && sync.Status == Localization.Loc.Instance.Format("Model.Sync.DatabaseUpdated", "Shop"), "the script to run: " + sync.Status);
        (await server.Scalar($"SELECT COUNT(*) FROM information_schema.columns WHERE table_schema = '{schema}' AND table_name = 'customers' AND column_name = 'email'")).ShouldBe(1L);
        (await server.Scalar($"SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = '{schema}' AND table_name = 'orders'")).ShouldBe(1L);
        sync.Groups.SelectMany(g => g.Items).Select(i => i.Label).ShouldBe([$"{schema}.greet"], string.Join("\n=====\n", sync.Groups.SelectMany(g => g.Items).Select(i => i.Difference.ModelDdl + "\n----\n" + i.Difference.DatabaseDdl)));

        // The procedure: all to the database replaces it there.
        u.Tap(T("Model.Sync.IgnoreAll"));
        u.Find<TextBox>(T("Model.Sync.Script")).Text.ShouldBeEmpty();
        u.Tap(T("Model.Sync.AllToModel"));
        u.Find<TextBox>(T("Model.Sync.Script")).Text.ShouldBeEmpty();
        u.Tap(T("Model.Sync.AllToSource"));
        u.Find<TextBox>(T("Model.Sync.Script")).Text!.ShouldContain($"DROP PROCEDURE IF EXISTS `{schema}`.`greet`;");
        u.Tap(T("Model.CopyScript"));
        (await h.ClipboardText()).ShouldBe(sync.Script);
        u.Tap(T("Model.Sync.ApplyToDatabase"));
        await Until(() => sync.IsIdle && !sync.HasDifferences, "the procedure to be replaced: " + sync.Status);
        sync.Status.ShouldBe(Localization.Loc.Instance.Format("Model.Sync.DatabaseUpdated", "Shop"));
        (await server.Scalar($"SELECT ROUTINE_DEFINITION FROM information_schema.routines WHERE routine_schema = '{schema}' AND routine_name = 'greet'")).ShouldBe("SELECT 2");

        // Another schema joins the comparison when it is ticked; whatever the script holds opens in a tab.
        u.Check("shop");
        sync.Groups.SelectMany(g => g.Items).ShouldContain(i => i.Label == "shop.customers");
        u.Check("shop", false);
        sync.HasDifferences.ShouldBeFalse();
        sync.Status.ShouldBe(T("Model.Sync.InSync"));
        u.Tap(T("Model.OpenScript"));
        h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<FileDocumentViewModel>();
        await server.Run($"DROP DATABASE `{schema}`");
        await h.Services.Connections.DisconnectAllAsync();
    }

    [AvaloniaFact]
    [Feature("CMPR-0061", "CMPR-0062")]
    public async Task A_script_that_fails_or_a_database_that_cannot_be_read_says_so()
    {
        var schema = $"syncf_{Guid.NewGuid():N}"[..14];
        await server.Run($"CREATE DATABASE `{schema}`; CREATE TABLE `{schema}`.t (id INT NOT NULL PRIMARY KEY);");
        using var h = new Harness();
        var u = new User(h);
        var source = server.Add(h);
        var model = await u.NewModel(h);
        u.ModelMenu("Model.Menu.Engineering", T("Model.ImportScript"));
        u.Field(T("Model.ScriptToImport"), "CREATE TABLE t (id INT NOT NULL PRIMARY KEY, extra INT);");
        u.Field(T("DataSource.DefaultSchema"), schema);
        u.Tap(T("Model.Import"));
        u.ModelMenu("Model.Menu.Engineering", T("Model.Sync.Menu"));
        var sync = model.ActiveTask.ShouldBeOfType<ModelSyncViewModel>();
        u.Tap(T("Model.Sync.Compare"));
        await Until(() => sync.IsIdle && sync.IsCompared, "the comparison");
        u.Pick(Direction($"{schema}.t"), T("Model.Sync.UpdateSource"));

        // The table went away behind DUDE's back: the ALTER fails and says why.
        await server.Run($"DROP TABLE `{schema}`.t");
        u.Tap(T("Model.Sync.ApplyToDatabase"));
        await Until(() => sync.IsIdle && sync.StatusIsError, "the failure");
        sync.Status.ShouldContain("t");
        h.Screenshot("model-sync-failed");

        // A database that refuses the login cannot be compared.
        h.Services.Secrets.Set(source.SecretKey, "wrong");
        u.Tap(T("Model.Sync.Compare"));
        await Until(() => sync.IsIdle && sync.Status.Contains("denied", StringComparison.OrdinalIgnoreCase), "the login to fail: " + sync.Status);
        await server.Run($"DROP DATABASE `{schema}`");
        await h.Services.Connections.DisconnectAllAsync();
    }
}

/// <summary>A new model made from a live database, from the welcome page and the File menu; it remembers that database.</summary>
[Collection(ModelServerCollection.Name)]
public class ModelFromDatabaseUiTests(ModelServer server)
{
    private static string T(string key) => Localization.Loc.Instance[key];

    [AvaloniaFact]
    [Feature("UIUX-0085", "UIUX-0084")]
    public async Task A_model_is_made_from_a_database_and_lists_it_among_the_recent_models()
    {
        using var h = new Harness();
        var u = new User(h);
        server.Add(h);
        u.Click(u.Find<Button>(T("Welcome.ModelFromDatabase")));
        await u.AnswerPrompt(h, Path.Combine(h.Root, "live"));
        await Until(() => h.ViewModel.Factory.ActiveDocument is ModelDocumentViewModel { ActiveTask: ReverseEngineerViewModel }, "the model with reverse engineering open");
        var model = (ModelDocumentViewModel)h.ViewModel.Factory.ActiveDocument!;
        var reverse = (ReverseEngineerViewModel)model.ActiveTask!;
        u.Pick(T("Console.DataSource"), "Shop");
        u.Tap(T("Model.LoadObjects"));
        await Until(() => reverse.IsIdle && reverse.HasObjects, "the database's objects");
        u.Tap(T("Model.Import"));
        await Until(() => reverse.IsIdle && model.Model.Schemas.Any(s => s.Name == "shop" && s.Tables.Any(t => t.Name == "customers")), "the objects to be imported");
        var entry = h.Services.Settings.Current.RecentModels.ShouldHaveSingleItem();
        (entry.Path, entry.DataSource).ShouldBe((model.Path, "Shop"));
        h.ViewModel.Factory.Welcome.RecentModels.Single().Detail.ShouldEndWith(" · Shop");

        u.Menu(T("Menu.File"), T("Cmd.ModelFromDatabase"));
        await u.AnswerPrompt(h, Path.Combine(h.Root, "second"));
        await Until(() => h.ViewModel.Factory.ActiveDocument is ModelDocumentViewModel { ActiveTask: ReverseEngineerViewModel } m && m.Path.EndsWith("second.dudemodel", StringComparison.Ordinal), "the second model");
        h.ViewModel.RecentModels.Select(m => m.Name).ShouldBe(["second", "live"]);
        await h.Services.Connections.DisconnectAllAsync();
    }
}

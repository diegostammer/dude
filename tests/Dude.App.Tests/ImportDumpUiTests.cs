using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using Npgsql;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>SQL dump files run against a data source to import them: from the explorer and from the Files tool.</summary>
[Collection(PostgresUiCollection.Name)]
public class ImportDumpUiTests(PostgresUi pg)
{
    private static async Task Finish(BackupToolDocument document) =>
        await Until(() => !document.IsRunning && document.Status.Length > 0 && document.Status != T("Backup.Running"), "the import to finish", 120);

    private async Task<long> Count(string table)
    {
        await using var connection = new NpgsqlConnection($"Host={pg.Host};Port={pg.Port};Username=dude;Password={PostgresUi.Password};Database=shop;Pooling=false");
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand($"SELECT count(*) FROM {table}", connection);
        return (long)(await command.ExecuteScalarAsync())!;
    }

    [AvaloniaFact]
    [Feature("IOEX-0030")]
    public async Task Sql_dump_files_are_run_to_import_with_progress_errors_and_cancel()
    {
        var schema = $"imp_{Guid.NewGuid():N}"[..12];
        try
        {
            using var h = new Harness();
            var u = new User(h);
            var shop = pg.Add(h);
            var folder = Directory.CreateDirectory(h.Services.FilesFolderOf(shop)).FullName;
            var dump = Path.Combine(folder, "dump.sql");
            await File.WriteAllTextAsync(dump, $"""
                -- DUDE dump of shop
                CREATE SCHEMA {schema};
                CREATE TABLE {schema}.parts (id integer PRIMARY KEY, name text);
                INSERT INTO {schema}.parts (id, name) VALUES ('1', 'bolt');
                INSERT INTO {schema}.parts (id, name) VALUES ('2', 'nut');
                """, TestContext.Current.CancellationToken);
            var broken = Path.Combine(folder, "broken.sql");
            await File.WriteAllTextAsync(broken, $"""
                CREATE TABLE IF NOT EXISTS {schema}.extra (id integer);
                INSERT INTO {schema}.missing VALUES (1);
                INSERT INTO {schema}.extra VALUES (1);
                """, TestContext.Current.CancellationToken);
            var copy = Path.Combine(folder, "pg_dump.sql");
            await File.WriteAllTextAsync(copy, $"COPY {schema}.parts (id, name) FROM stdin;\n3\twasher\n\\.\n", TestContext.Current.CancellationToken);
            var slow = Path.Combine(folder, "slow.sql");
            await File.WriteAllTextAsync(slow, "SELECT pg_sleep(60);\n", TestContext.Current.CancellationToken);

            // From the explorer: the data source's Restore runs a plain SQL file with the built-in runner, with progress.
            await u.ExpandSource(h, "Shop");
            u.ChooseFromMenu(u.TreeRow("Shop"), T("Explorer.Restore"));
            var restore = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<RestoreDocumentViewModel>();
            u.Pick(T("Backup.Method"), T("Backup.BuiltIn"));
            u.Fill(T("Restore.File"), dump);
            restore.Format.Value.ShouldBe(Sdk.Backup.DumpFormat.Plain);
            u.Click(u.Find<Button>(T("Restore.Run")));
            await Finish(restore);
            restore.StatusIsError.ShouldBeFalse(restore.Status + "\n" + restore.Log);
            restore.Progress.ShouldBe(100);
            (await Count($"{schema}.parts")).ShouldBe(2L);

            // From the Files tool: a .sql file runs against the data source whose files hold it.
            u.Click(u.Find<ToggleButton>(T("Files.Title")));
            u.Open(T("Files.QueryFiles"));
            u.Open("Shop");
            u.ChooseFromMenu(u.TreeRow("broken.sql"), T("Files.ImportDump"));
            var import = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<RestoreDocumentViewModel>();
            (import.Source.Id, import.FilePath, import.Format.Value, import.Status).ShouldBe((shop.Id, broken, Sdk.Backup.DumpFormat.Plain, string.Empty));
            u.Pick(T("Backup.Method"), T("Backup.BuiltIn"));
            h.Screenshot("import-dump");

            // Errors: the first stops the run (by default), or each is logged and the rest runs.
            u.Click(u.Find<Button>(T("Restore.Run")));
            await Finish(import);
            import.StatusIsError.ShouldBeTrue();
            import.Status.ShouldContain("missing");
            u.Check(T("Restore.ExitOnError"), false);
            u.Click(u.Find<Button>(T("Restore.Run")));
            await Finish(import);
            import.StatusIsError.ShouldBeFalse(import.Status);
            import.Log.ShouldContain("ERROR (line 2)");
            (await Count($"{schema}.extra")).ShouldBe(1L);

            // A plain pg_dump that loads rows with COPY needs psql: the built-in runner says so.
            u.ChooseFromMenu(u.TreeRow("pg_dump.sql"), T("Files.ImportDump"));
            var copied = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<RestoreDocumentViewModel>();
            u.Pick(T("Backup.Method"), T("Backup.BuiltIn"));
            u.Click(u.Find<Button>(T("Restore.Run")));
            await Finish(copied);
            (copied.StatusIsError, copied.Status.Contains("psql", StringComparison.Ordinal)).ShouldBe((true, true), copied.Status);

            // A long import is cancelled.
            u.ChooseFromMenu(u.TreeRow("slow.sql"), T("Files.ImportDump"));
            var waiting = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<RestoreDocumentViewModel>();
            u.Pick(T("Backup.Method"), T("Backup.BuiltIn"));
            u.Click(u.Find<Button>(T("Restore.Run")));
            await Until(() => waiting.IsRunning, "the import to start");
            await Task.Delay(500, TestContext.Current.CancellationToken);
            u.Click(u.Find<Button>(T("Common.Cancel")));
            await Finish(waiting);
            waiting.Status.ShouldBe(T("Backup.Cancelled"));
        }
        finally
        {
            await ExplorerUiTests.Sql(pg, $"DROP SCHEMA IF EXISTS {schema} CASCADE");
        }
    }
}

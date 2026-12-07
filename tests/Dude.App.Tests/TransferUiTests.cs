using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using static Dude.App.Tests.BackupUserExtensions;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>Rows copied from a table into a table of another database: mapping, conversions, duplicates, batches, filter.</summary>
[Collection(PostgresUiCollection.Name)]
public class TransferUiTests(PostgresUi pg)
{
    [AvaloniaFact]
    [Feature("XFER-0053")]
    public async Task Rows_copy_into_another_database_with_mapping_conversions_and_duplicate_handling()
    {
        var schema = $"xfer_{Guid.NewGuid():N}"[..13];
        var target = await NewDatabase(pg, "xfertarget");
        await ExplorerUiTests.Sql(pg, $"""
            CREATE SCHEMA {schema};
            CREATE TABLE {schema}.people (id int PRIMARY KEY, name text NOT NULL, note text);
            INSERT INTO {schema}.people VALUES (1, 'ada', 'a'), (2, 'grace', 'g'), (3, 'linus', 'l'), (4, 'ken', 'k'), (5, 'dennis', 'd');
            """);
        await ExplorerUiTests.Sql(pg, "CREATE TABLE public.copies (id int PRIMARY KEY, full_name text, note text); INSERT INTO public.copies VALUES (2, 'already', NULL);", target);
        try
        {
            using var h = new Harness();
            var u = new User(h);
            pg.Add(h);
            var other = h.Services.DataSources.Save(h.Services.DataSources.Find(pg.Add(h, "Target").Id)! with { Database = target });
            await u.ExpandSource(h, "Shop");
            u.Open(schema);
            u.Open(T("Explorer.Tables"));
            u.ChooseFromMenu(u.TreeRow("people"), T("Explorer.CopyRows"));
            var transfer = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<TransferDocumentViewModel>();
            transfer.KeyColumns.ShouldBe("id", "the primary key is the default key");

            u.Pick(T("Transfer.Target"), "Target");
            u.Fill(T("Transfer.Table"), "public.copies");
            u.Fill(T("Transfer.FromOf").Replace("{0}", "name", StringComparison.Ordinal), "upper(name)");
            u.Fill(T("Transfer.IntoOf").Replace("{0}", "name", StringComparison.Ordinal), "full_name");
            u.Check("note", false);
            u.Pick(T("Transfer.Mode"), T("Transfer.Mode.Skip"));
            u.Fill(T("Transfer.Keys"), "id");
            u.Number(T("Transfer.Batch"), 2);
            u.Check(T("Transfer.CommitEach"));
            u.Fill(T("Transfer.Filter"), "id <= 4");
            h.Screenshot("transfer");
            u.Click(u.Find<Button>(T("Transfer.Run")));
            await Until(() => !transfer.IsRunning && transfer.Status != T("Backup.Running"), "the copy");
            transfer.Status.ShouldBe(T("Transfer.Done").Replace("{0}", "4", StringComparison.Ordinal).Replace("{1}", "0", StringComparison.Ordinal));
            transfer.StatusIsError.ShouldBeFalse();
            (await Scalar(pg, "SELECT string_agg(id || ':' || full_name || ':' || coalesce(note, '-'), ',' ORDER BY id) FROM copies", target)).ShouldBe("1:ADA:-,2:already:-,3:LINUS:-,4:KEN:-");

            // Update the rows that exist, now for every row.
            u.Pick(T("Transfer.Mode"), T("Transfer.Mode.Upsert"));
            u.Fill(T("Transfer.Filter"), string.Empty);
            u.Click(u.Find<Button>(T("Transfer.Run")));
            await Until(() => !transfer.IsRunning && transfer.Status != T("Backup.Running"), "the second copy");
            (await Scalar(pg, "SELECT string_agg(full_name, ',' ORDER BY id) FROM copies", target)).ShouldBe("ADA,GRACE,LINUS,KEN,DENNIS");

            // Plain appends of rows that exist fail and are reported; the target is reloaded in the explorer.
            u.Pick(T("Transfer.Mode"), T("Transfer.Mode.Append"));
            u.Click(u.Find<Button>(T("Transfer.Run")));
            await Until(() => !transfer.IsRunning && transfer.Status != T("Backup.Running"), "the failing copy");
            transfer.StatusIsError.ShouldBeTrue();
            u.Pick(T("Transfer.Mode"), T("Transfer.Mode.Truncate"));
            u.Fill(T("Transfer.Filter"), "id = 5");
            u.Click(u.Find<Button>(T("Transfer.Run")));
            await Until(() => !transfer.IsRunning && transfer.Status != T("Backup.Running"), "the copy into an emptied table");
            (await Scalar(pg, "SELECT count(*) FROM copies", target)).ShouldBe(1L);

            // The target open in the explorer is reloaded after a copy; gone from the explorer, the copy still runs.
            await u.ExpandSource(h, "Target");
            u.Click(u.Find<Button>(T("Transfer.Run")));
            await Until(() => !transfer.IsRunning && transfer.Status != T("Backup.Running"), "the copy into an open target");
            await Until(() => !h.SourceNode("Target").IsLoading, "the target to reload");
            h.ViewModel.Factory.Explorer.Roots.Remove(h.SourceNode("Target")).ShouldBeTrue();
            u.Click(u.Find<Button>(T("Transfer.Run")));
            await Until(() => !transfer.IsRunning && transfer.Status != T("Backup.Running"), "the copy into an unlisted target");
            transfer.StatusIsError.ShouldBeFalse(transfer.Status);

            // Nothing to copy into: the user is told.
            u.Fill(T("Transfer.Table"), string.Empty);
            u.Click(u.Find<Button>(T("Transfer.Run")));
            transfer.Status.ShouldBe(T("Transfer.Missing"));
            other.Name.ShouldBe("Target");
        }
        finally
        {
            await ExplorerUiTests.Sql(pg, $"DROP SCHEMA {schema} CASCADE");
            await DropDatabase(pg, target);
        }
    }
}

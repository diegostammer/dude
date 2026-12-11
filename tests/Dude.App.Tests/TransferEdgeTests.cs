using Avalonia.Headless.XUnit;
using Dude.App.Localization;
using Dude.App.ViewModels;
using Dude.Core.Connections;
using Dude.Sdk.Editing;
using static Dude.App.Tests.BackupUserExtensions;

namespace Dude.App.Tests;

/// <summary>Copying rows: what is missing before a copy starts, a copy of no rows into a table without a schema, and one that fails.</summary>
[Collection(PostgresUiCollection.Name)]
public class TransferEdgeTests(PostgresUi pg)
{
    [AvaloniaFact]
    [Feature("XFER-0053")]
    public async Task A_copy_needs_a_target_columns_and_a_table_and_reports_what_it_did()
    {
        var target = await NewDatabase(pg, "xferedge");
        try
        {
            using var h = new Harness();
            var shop = pg.Add(h);
            var other = h.Services.DataSources.Save(h.Services.DataSources.Find(pg.Add(h, "Target").Id)! with { Database = target });
            var transfer = new TransferDocumentViewModel(h.Services, shop, new TableRef("sales", "customers"), ["id", "name"], ["id"]);
            string Missing() => Loc.Instance["Transfer.Missing"];

            transfer.TargetSource = null;
            await transfer.RunCommand.ExecuteAsync(null);
            transfer.Status.ShouldBe(Missing());
            transfer.TargetSource = other;
            transfer.TargetTable = " ";
            transfer.Status = string.Empty;
            await transfer.RunCommand.ExecuteAsync(null);
            transfer.Status.ShouldBe(Missing());
            foreach (var column in transfer.Columns)
            {
                column.Include = false;
            }

            transfer.TargetTable = "copied";
            transfer.Status = string.Empty;
            await transfer.RunCommand.ExecuteAsync(null);
            transfer.Status.ShouldBe(Missing());
            foreach (var column in transfer.Columns)
            {
                column.Include = true;
            }

            // No rows match: an empty table is made in the default schema; nobody is told (no explorer listens).
            transfer.CreateTable = true;
            transfer.Filter = "false";
            var run = transfer.RunCommand.ExecuteAsync(null);
            transfer.IsRunning.ShouldBeTrue();
            await transfer.Run(); // a second run while one runs is refused
            await run;
            transfer.StatusIsError.ShouldBeFalse(transfer.Status);
            (await Scalar(pg, "SELECT count(*) FROM public.copied", target)).ShouldBe(0L);

            // A filter the server cannot read fails the copy.
            transfer.Filter = "no_such_column = 1";
            await transfer.RunCommand.ExecuteAsync(null);
            transfer.StatusIsError.ShouldBeTrue();
            transfer.Status.ShouldStartWith(Loc.Instance["Backup.Failed"].Replace("{0}", string.Empty, StringComparison.Ordinal));
        }
        finally
        {
            await DropDatabase(pg, target);
        }
    }
}

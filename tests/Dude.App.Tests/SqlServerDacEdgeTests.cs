using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using Dude.Core.Connections;
using Dude.Tools.SqlServer;
using static Dude.App.Tests.ConnectionUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// The data-tier tab without a server: files chosen with or without a chooser (named after the database or not), no
/// data source or database to work on, and DacFx not installed with its licence declined.
/// </summary>
public class SqlServerDacEdgeTests
{
    [AvaloniaFact]
    [Feature("CMPR-0082")]
    public async Task Files_targets_and_a_declined_licence_without_a_server()
    {
        using var none = new Harness();
        var empty = new SqlDacViewModel(none.Services);
        await empty.ExtractAsync();
        (empty.Status, empty.StatusIsError).ShouldBe((T("SqlTools.NoTarget"), true));

        using var h = new Harness();
        h.Services.DataSources.Save(new DataSource { Name = "Ms", DriverId = "sqlserver", Host = "127.0.0.1", Port = 1, PasswordSource = PasswordSource.None });
        var dac = new SqlDacViewModel(h.Services);

        // The chooser: none, then one offering a name after the database or a plain one.
        await dac.BrowseDacpacAsync();
        dac.DacpacFile.ShouldBeEmpty();
        var dialogs = new FakeFileDialogs();
        dialogs.SaveAs.Enqueue("/tmp/plain.dacpac");
        dialogs.SaveAs.Enqueue("/tmp/shop.bacpac");
        dac.Dialogs = dialogs;
        await dac.BrowseDacpacAsync();
        dac.DacpacFile.ShouldBe("/tmp/plain.dacpac");
        dac.Database = "shop";
        await dac.BrowseBacpacAsync();
        dac.BacpacFile.ShouldBe("/tmp/shop.bacpac");

        // A database is needed; DacFx missing and its licence declined: nothing runs.
        dac.Database = " ";
        await dac.ExtractAsync();
        (dac.Status, dac.StatusIsError).ShouldBe((T("SqlTools.NoTarget"), true));
        dac.Database = "shop";
        var kept = SqlServerTools.Library;
        try
        {
            SqlServerTools.Library = new DacFxLibrary(Path.Combine(h.Root, "no-dacfx"), useBundled: false);
            h.Services.ConfirmAction = null;
            await dac.ExtractAsync();
            (dac.Status, dac.StatusIsError).ShouldBe((T("SqlTools.Declined"), true));
        }
        finally
        {
            SqlServerTools.Library = kept;
        }
    }
}

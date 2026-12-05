using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using Dude.Core.Logging;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// The log window's database client channel on SQL Server: switched on, it records the commands SqlClient runs for the
/// explorer and the data editor; the channels pick DUDE's own entries or the client's; switched off, nothing more comes.
/// </summary>
[Collection(SqlServerUiCollection.Name)]
public sealed class SqlServerClientLogUiTests(SqlServerUi ms)
{
    [AvaloniaFact]
    [Feature("UIUX-0121")]
    public async Task The_client_channel_records_the_commands_sql_client_runs()
    {
        var db = await ms.NewDatabaseAsync("clog", "CREATE TABLE dbo.fruit (id int PRIMARY KEY, name nvarchar(20)); INSERT INTO dbo.fruit VALUES (1, N'fig');");
        try
        {
            using var h = new Harness();
            var u = new User(h);
            var log = h.ViewModel.Factory.LogTool;
            u.RunFromPalette(T("Cmd.ShowLog"));
            u.Check(T("Log.RecordClientEvents"));
            h.Services.ClientEvents.Enabled.ShouldBeTrue();
            u.Pick(T("Log.Channel"), T("Enum.LogChannel.DatabaseClient"));
            log.Shown.ShouldAllBe(e => e.Category == ClientEventChannel.Category);

            // The explorer's and the data editor's commands come through the channel.
            ms.Add(h, database: db);
            var editor = await u.OpenTable(h, "dbo", "fruit");
            editor.Rows.Count.ShouldBe(1);
            await Until(() => log.Shown.Any(e => e.Message.Contains("fruit", StringComparison.Ordinal) && e.Message.StartsWith($"SqlClient [{db}]", StringComparison.Ordinal)), "the editor's query in the log");
            log.Shown.ShouldAllBe(e => e.Category == ClientEventChannel.Category);
            u.RunFromPalette(T("Cmd.ShowLog"));
            h.Screenshot("mssql-client-log");

            // A failing command is a warning.
            await Should.ThrowAsync<Exception>(() => ms.ScalarAsync("SELECT nope FROM dbo.fruit", db));
            await Until(() => log.Shown.Any(e => e.Level == Microsoft.Extensions.Logging.LogLevel.Warning && e.Message.Contains("nope", StringComparison.Ordinal)), "the failed command");

            // DUDE's own entries are another channel.
            u.Pick(T("Log.Channel"), T("Enum.LogChannel.Application"));
            log.Shown.ShouldNotBeEmpty();
            log.Shown.ShouldAllBe(e => e.Category != ClientEventChannel.Category);
            u.Pick(T("Log.Channel"), T("Enum.LogChannel.All"));
            log.Shown.Count.ShouldBe(log.Entries.Count);

            // Switched off, the client's commands are no longer recorded.
            u.Check(T("Log.RecordClientEvents"), false);
            var before = log.Entries.Count(e => e.Category == ClientEventChannel.Category);
            (await ms.ScalarAsync("SELECT COUNT(*) FROM dbo.fruit", db)).ShouldBe(1);
            Harness.Pump();
            log.Entries.Count(e => e.Category == ClientEventChannel.Category).ShouldBe(before);
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await ms.DropDatabaseAsync(db);
        }
    }
}

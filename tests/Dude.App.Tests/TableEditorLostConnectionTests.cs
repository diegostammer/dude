using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using Dude.Core.Connections;
using Dude.Sdk.Editing;
using Dude.Sdk.Sessions;

namespace Dude.App.Tests;

/// <summary>The data editor when its session is ended by the server, its password no longer works, or it became read-only with changes pending.</summary>
[Collection(PostgresUiCollection.Name)]
public class TableEditorLostConnectionTests(PostgresUi pg) : IAsyncDisposable
{
    private const string Schema = "ed_lost";

    public ValueTask DisposeAsync()
    {
        GC.SuppressFinalize(this);
        return GridUserExtensions.DropTestSchemas(pg);
    }

    private async Task Kill()
    {
        await using var admin = new Npgsql.NpgsqlConnection($"Host={pg.Host};Port={pg.Port};Database=shop;Username=dude;Password={PostgresUi.Password};Pooling=false");
        await admin.OpenAsync(TestContext.Current.CancellationToken);
        await using var kill = new Npgsql.NpgsqlCommand("SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE application_name = 'dude-ed-lost'", admin);
        await kill.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }

    [AvaloniaFact]
    [Feature("DATA-0001")]
    public async Task A_lost_session_keeps_the_changes_pending_and_says_why()
    {
        using var h = new Harness();
        var store = h.Services.DataSources;
        var added = pg.Add(h);
        await h.RunSql(added, $"""
            DROP SCHEMA IF EXISTS {Schema} CASCADE;
            CREATE SCHEMA {Schema};
            CREATE TABLE {Schema}.t (id int PRIMARY KEY, name text);
            INSERT INTO {Schema}.t VALUES (1, 'a');
            """);
        var source = store.Save(store.Find(added.Id)! with { TransactionMode = TransactionMode.Manual, StartupScript = "SET application_name = 'dude-ed-lost'" });
        var editor = new TableEditorViewModel(h.Services, source, new TableRef(Schema, "t"));
        await editor.ReloadAsync();
        editor.StatusIsError.ShouldBeFalse(editor.Status);

        // A change joins the manual transaction; the server ends the session: the commit fails and says why.
        editor.Rows[0][1] = "b";
        await editor.SubmitAsync();
        editor.InTransaction.ShouldBeTrue(editor.Status);
        await Kill();
        await editor.CommitAsync();
        editor.StatusIsError.ShouldBeTrue();
        editor.InTransaction.ShouldBeTrue();

        // A change submitted on the lost session stays pending.
        await editor.ReloadAsync();
        editor.Rows[0][1] = "c";
        await Kill();
        await editor.SubmitAsync();
        editor.StatusIsError.ShouldBeTrue();
        editor.Buffer!.HasChanges.ShouldBeTrue();

        // The password no longer works: connecting again fails, the change stays.
        h.Services.Secrets.Set(source.SecretKey, "no longer the password");
        await Kill();
        await editor.SubmitAsync();
        editor.StatusIsError.ShouldBeTrue();
        editor.Buffer!.HasChanges.ShouldBeTrue();

        // Read-only now: nothing is sent.
        editor.SourceChanged(source with { ReadOnly = true });
        await editor.SubmitAsync();
        editor.Status.ShouldBe(Localization.Loc.Instance["Table.ReadOnlySource"]);
        editor.Buffer!.HasChanges.ShouldBeTrue();
        editor.RevertAll();
    }

    [AvaloniaFact]
    [Feature("DATA-0001")]
    public async Task A_commit_the_server_refuses_keeps_the_change_pending()
    {
        using var h = new Harness();
        var added = pg.Add(h);
        await h.RunSql(added, $"""
            DROP SCHEMA IF EXISTS {Schema} CASCADE;
            CREATE SCHEMA {Schema};
            CREATE TABLE {Schema}.p (id int PRIMARY KEY);
            INSERT INTO {Schema}.p VALUES (1);
            CREATE TABLE {Schema}.t (id int PRIMARY KEY, ref int REFERENCES {Schema}.p (id) DEFERRABLE INITIALLY DEFERRED);
            INSERT INTO {Schema}.t VALUES (1, 1);
            """);
        var source = h.Services.DataSources.Save(added with { TransactionMode = TransactionMode.Auto });
        var editor = new TableEditorViewModel(h.Services, source, new TableRef(Schema, "t"));
        await editor.ReloadAsync();
        editor.StatusIsError.ShouldBeFalse(editor.Status);

        // The update runs; its foreign key, checked at the commit, refuses it: the change stays pending.
        editor.Rows[0][1] = "2";
        await editor.SubmitAsync();
        editor.StatusIsError.ShouldBeTrue();
        editor.Status.ShouldNotBeNull().ShouldContain("foreign key");
        editor.Buffer!.HasChanges.ShouldBeTrue();
        editor.RevertAll();
        await h.Services.Connections.DisconnectAllAsync();
    }
}

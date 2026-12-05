using Dude.Core.Connections;
using Dude.Core.Execution;
using Dude.Core.History;
using Dude.Core.Platform;
using Dude.Core.Secrets;
using Dude.Drivers.PostgreSql;
using Dude.Sdk.Connections;
using Dude.Sdk.Sessions;
using Dude.Sql.Scripts;

namespace Dude.Integration.Tests;

[Collection(NetworkCollection.Name)]
public class ScriptRunnerTests(NetworkFixture net) : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("dude-scripts").FullName;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private sealed class Host : IScriptHost
    {
        public List<string> Confirmed { get; } = [];

        public Task<bool> ConfirmAsync(ConfirmationRequest request, CancellationToken cancellationToken)
        {
            Confirmed.Add(request.Reason);
            return Task.FromResult(true);
        }

        public Task<IReadOnlyDictionary<string, object?>?> AskParametersAsync(ScriptStatement statement, IReadOnlyList<string> names, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyDictionary<string, object?>?>(names.ToDictionary(n => n, n => (object?)(n == "min" ? 2 : "x")));

        public Task<ErrorDecision> DecideOnErrorAsync(ScriptStatement statement, ServerMessage error, CancellationToken cancellationToken) => Task.FromResult(ErrorDecision.Stop);

        public Task<bool> PauseAsync(string message, CancellationToken cancellationToken) => Task.FromResult(true);

        public Task<string?> AcceptAsync(string name, string prompt, CancellationToken cancellationToken) => Task.FromResult<string?>("eu");
    }

    [Fact]
    [Feature("EXEC-0010", "EXEC-0136", "EXEC-0137")]
    public async Task Runs_a_production_script_with_confirmations_parameters_and_history()
    {
        var platform = new HostPlatform();
        var secrets = new SessionSecretStore();
        var runner = new ShellCommandRunner(platform);
        await using var manager = new ConnectionManager(new DriverRegistry().Register(PostgresDriver.Instance),
            new CredentialResolver(secrets, new SessionSecretStore(), platform, runner), runner, platform, secrets);
        var source = new DataSource
        {
            Name = "prod-shop",
            Host = net.Db.Hostname,
            Port = net.Db.GetMappedPublicPort(5432),
            Database = "shop",
            User = "dude",
            ConnectionType = ConnectionTypes.Production,
            Tls = new TlsSettings { Mode = TlsMode.Disable },
        };
        secrets.Set(source.SecretKey, NetworkFixture.DbPassword);
        await using var connection = await manager.OpenAsync(source, cancellationToken: Ct);
        using var history = new QueryHistory(Path.Combine(_dir, "history.db"));
        var scripts = new ScriptRunner(connection.Session, PostgresDialect.Instance, history: history, source: source);
        var host = new Host();
        var script = """
            @set table = script_items
            DROP TABLE IF EXISTS ${table};
            CREATE TABLE ${table} (id int PRIMARY KEY, region text);
            @accept region
            INSERT INTO ${table} SELECT g, '${region}' FROM generate_series(1, 5) g;
            DELETE FROM ${table} WHERE id < :min;
            SELECT count(*) FROM ${table};
            """;
        var events = new List<ScriptEvent>();
        await foreach (var e in scripts.RunAsync(script, new RunOptions { SafeMode = ConnectionTypes.SafeModeOf(source), CommitMode = ScriptCommitMode.CommitAtEnd, Origin = "file" }, host, Ct))
        {
            events.Add(e);
        }

        var summary = events.OfType<ScriptFinished>().Single();
        (summary.Executed, summary.Failed, summary.Blocked).ShouldBe((5, 0, 0));
        host.Confirmed.Count.ShouldBe(4, "production confirms DROP, CREATE, INSERT and DELETE");
        events.OfType<ScriptMessage>().ShouldContain(m => m.Text == "Committed.");
        events.OfType<StatementOutput>().Select(o => o.Event).OfType<RowsChunk>().Last().Rows[0][0].ShouldBe(4L);
        connection.Session.TransactionStatus.ShouldBe(TransactionStatus.Idle);

        var reader = source with { Id = Guid.NewGuid(), ConnectionType = ConnectionTypes.Development };
        secrets.Set(reader.SecretKey, NetworkFixture.DbPassword);
        await using var other = await manager.OpenAsync(reader, cancellationToken: Ct);
        var rows = new List<object?[]>();
        await foreach (var e in other.Session.ExecuteAsync("SELECT count(*), min(region) FROM script_items", null, Ct))
        {
            if (e is RowsChunk chunk)
            {
                rows.AddRange(chunk.Rows);
            }
        }

        rows.Single().ShouldBe([4L, "eu"], "the script's work is committed and visible to other sessions");
        var logged = history.Search(new HistoryQuery { DataSourceId = source.Id });
        logged.Count.ShouldBe(5);
        logged.ShouldAllBe(e => e.Origin == "file" && e.Status == RunStatus.Succeeded);
        logged[1].Sql.ShouldBe("DELETE FROM script_items WHERE id < $1");
    }
}

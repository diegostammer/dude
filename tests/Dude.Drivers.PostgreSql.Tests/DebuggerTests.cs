using DotNet.Testcontainers.Builders;
using Dude.Sdk.Connections;
using Dude.Sdk.Debugging;
using Dude.Sdk.Metadata;
using Npgsql;
using Testcontainers.PostgreSql;

namespace Dude.Drivers.PostgreSql.Tests;

/// <summary>A PostgreSQL 18 server with the pldebugger extension preloaded (image built from tests/Dude.Testing/Docker/pldebugger).</summary>
public sealed class DebuggerServer : IAsyncLifetime
{
    public const string Password = "dude-debug";

    private PostgreSqlContainer _container = null!;

    public static string RepoRoot
    {
        get
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (!File.Exists(Path.Combine(dir!.FullName, "Dude.slnx")))
            {
                dir = dir.Parent;
            }

            return dir.FullName;
        }
    }

    public ConnectionSettings Settings => new()
    {
        DriverId = "postgresql",
        Host = _container.Hostname,
        Port = _container.GetMappedPublicPort(5432),
        Database = "shop",
        User = "dude",
        Password = Password,
        Tls = new TlsSettings { Mode = TlsMode.Disable },
    };

    public async ValueTask InitializeAsync()
    {
        var image = new ImageFromDockerfileBuilder()
            .WithDockerfileDirectory(Path.Combine(RepoRoot, "tests", "Dude.Testing", "Docker", "pldebugger"))
            .WithName("dude-test-pldebugger:latest")
            .WithCleanUp(false)
            .Build();
        await image.CreateAsync();
        _container = new PostgreSqlBuilder(image.FullName)
            .WithName($"dude-test-dbg-{Guid.NewGuid():N}"[..24])
            .WithDatabase("shop").WithUsername("dude").WithPassword(Password)
            .WithCommand("-c", "shared_preload_libraries=plugin_debugger", "-c", "fsync=off")
            .Build();
        await _container.StartAsync();
    }

    public async ValueTask DisposeAsync() => await _container.DisposeAsync();

    public async Task SqlAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(PostgresDriver.ConnectionString(Settings).ConnectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }

    /// <summary>A routine as the explorer knows it.</summary>
    public async Task<DbObject> RoutineAsync(string schema, string name)
    {
        await using var session = (PostgresSession)await PostgresDriver.Instance.OpenAsync(Settings, TestContext.Current.CancellationToken);
        var database = await session.InspectAsync(InspectionScope.Of(schema), TestContext.Current.CancellationToken);
        return database.Find(ObjectKind.Schema, schema)!.Children.First(c => c.Name == name && c.Kind is ObjectKind.Function or ObjectKind.Procedure);
    }
}

[CollectionDefinition(Name)]
public sealed class DebuggerCollection : ICollectionFixture<DebuggerServer>
{
    public const string Name = "pg-debugger";
}

public class DebuggerCallTests
{
    private static DbObject Routine(string arguments, ObjectKind kind = ObjectKind.Function, string language = "plpgsql") =>
        new DbObject(ObjectKind.Schema, "Sales").Add(new DbObject(kind, "calc") { Id = "42", Routine = new RoutineDetails(arguments, "int") { Language = language } });

    [Fact]
    [Feature("DBUG-0012")]
    public void Calls_are_built_from_the_parameters_with_typed_values()
    {
        var debugger = PostgresDebugger.Instance;
        var routine = Routine("n integer, VARIADIC tags text[], price numeric(10,2), character varying, OUT total integer");
        debugger.Parameters(routine).ShouldBe([("n", "integer"), ("tags", "text[]"), ("price", "numeric(10,2)"), (string.Empty, "character varying"), ("total", "integer")]);
        debugger.CallSql(routine, ["3", null, "it's"]).ShouldBe("SELECT * FROM \"Sales\".calc('3'::integer, NULL, 'it''s'::numeric(10,2), NULL, NULL)");
        debugger.CallSql(Routine("int", ObjectKind.Procedure), ["1"]).ShouldBe("CALL \"Sales\".calc('1'::int)");
        debugger.Parameters(Routine(string.Empty)).ShouldBeEmpty();
        debugger.Parameters(new DbObject(ObjectKind.Function, "bare")).ShouldBeEmpty();
        debugger.CanDebug(routine).ShouldBeTrue();
        debugger.CanDebug(Routine(string.Empty, language: "sql")).ShouldBeFalse();
        debugger.CanDebug(new DbObject(ObjectKind.Function, "no id") { Routine = new RoutineDetails(string.Empty, null) { Language = "plpgsql" } }).ShouldBeFalse();
        debugger.CanDebug(new DbObject(ObjectKind.Table, "t")).ShouldBeFalse();
        debugger.CanDebug(new DbObject(ObjectKind.Procedure, "no details") { Id = "1" }).ShouldBeFalse();
        new PostgresDriver().Debugger.ShouldBe(debugger);
        new PostgresDriver().Designer.ShouldBe(PostgresDesigner.Instance);
        PostgresDriver.Instance.Debugger.ShouldBe(debugger);
        Should.Throw<ArgumentNullException>(() => debugger.CanDebug(null!));
        Should.Throw<ArgumentNullException>(() => debugger.Parameters(null!));
        Should.Throw<ArgumentNullException>(() => debugger.CallSql(null!, []));
        Should.Throw<ArgumentNullException>(() => debugger.CallSql(routine, null!));
    }
}

[Collection(DebuggerCollection.Name)]
public class DebuggerTests(DebuggerServer server)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Unique() => $"dbg_{Guid.NewGuid():N}"[..12];

    private async Task<(string Schema, DbObject Outer, DbObject Inner)> RoutinesAsync()
    {
        var schema = Unique();
        await server.SqlAsync($$"""
            CREATE SCHEMA {{schema}};
            CREATE FUNCTION {{schema}}.square(x int) RETURNS int LANGUAGE plpgsql AS $$
            DECLARE
              y int;
            BEGIN
              y := x * x;
              RETURN y;
            END;
            $$;
            CREATE FUNCTION {{schema}}.add_up(n int) RETURNS int LANGUAGE plpgsql AS $$
            DECLARE
              total int := 0;
            BEGIN
              FOR i IN 1..n LOOP
                total := total + {{schema}}.square(i);
              END LOOP;
              RETURN total;
            END;
            $$;
            CREATE FUNCTION {{schema}}.boom() RETURNS int LANGUAGE plpgsql AS $$
            BEGIN
              RAISE EXCEPTION 'boom';
            END;
            $$;
            """);
        return (schema, await server.RoutineAsync(schema, "add_up"), await server.RoutineAsync(schema, "square"));
    }

    [Fact]
    [Feature("DBUG-0012")]
    public async Task Steps_through_nested_calls_with_breakpoints_frames_and_variables()
    {
        var (_, outer, inner) = await RoutinesAsync();
        await using var session = await PostgresDebugger.Instance.StartAsync(server.Settings, outer, ["3"], Ct);
        var state = session.State;
        state.Finished.ShouldBeFalse();
        state.Frame!.Line.ShouldBe(5, "paused at the first statement (the FOR loop)");
        state.Source.Split('\n')[4].Trim().ShouldBe("FOR i IN 1..n LOOP");
        state.Variables.Single(v => v.Name == "n").ShouldBe(new DebugVariable("n", true, "integer", "3", 0));
        state.Variables.Single(v => v.Name == "i").Value.ShouldBeNull();

        state = await session.StepIntoAsync(Ct);
        state.Frame!.Line.ShouldBe(6);
        state = await session.StepIntoAsync(Ct);
        state.Stack.Count.ShouldBe(2, "stepped into square()");
        state.Frame!.RoutineId.ShouldBe(inner.Id);
        state.Frame.Arguments.ShouldContain("x=1");
        state.Source.ShouldContain("y := x * x;");

        state = await session.SelectFrameAsync(1, Ct);
        (state.SelectedFrame, state.Frame!.RoutineId, state.Variables.Any(v => v.Name == "total")).ShouldBe((1, outer.Id, true));
        (await session.SelectFrameAsync(9, Ct)).SelectedFrame.ShouldBe(1);

        state = await session.StepOutAsync(Ct);
        state.Stack.Count.ShouldBe(1, "back in add_up");

        (await session.SetBreakpointAsync(outer.Id!, 8, Ct)).ShouldBeTrue();
        (await session.SetBreakpointAsync(inner.Id!, 5, Ct)).ShouldBeTrue();
        (await session.ClearBreakpointAsync(inner.Id!, 5, Ct)).ShouldBeTrue();
        state = await session.ContinueAsync(Ct);
        state.Frame!.Line.ShouldBe(8, "stopped at RETURN");
        state.Variables.Single(v => v.Name == "total").Value.ShouldBe("14");

        state = await session.SetVariableAsync("total", "100", Ct);
        state.Variables.Single(v => v.Name == "total").Value.ShouldBe("100");
        await Should.ThrowAsync<InvalidOperationException>(() => session.SetVariableAsync("nothing", "1", Ct));

        state = await session.StepOverAsync(Ct);
        state.Finished.ShouldBeTrue();
        state.Result.ShouldBe("100");
        state.Error.ShouldBeNull();
        (await session.StepOverAsync(Ct)).ShouldBeSameAs(state);
        (await session.SetBreakpointAsync(outer.Id!, 8, Ct)).ShouldBeFalse();
        (await session.SetVariableAsync("total", "1", Ct)).ShouldBeSameAs(state);
        (await session.SelectFrameAsync(0, Ct)).ShouldBeSameAs(state);
        (await session.StopAsync(Ct)).ShouldBeSameAs(state);
    }

    [Fact]
    [Feature("DBUG-0012")]
    public async Task A_session_is_stopped_errors_are_reported_and_unsupported_routines_refused()
    {
        var (schema, outer, _) = await RoutinesAsync();
        await using (var session = await PostgresDebugger.Instance.StartAsync(server.Settings, outer, ["2"], Ct))
        {
            var stopped = await session.StopAsync(Ct);
            stopped.Finished.ShouldBeTrue();
            stopped.Error.ShouldNotBeNull();
        }

        await using (var running = await PostgresDebugger.Instance.StartAsync(server.Settings, outer, ["1"], Ct))
        {
            running.State.Finished.ShouldBeFalse(); // disposing stops it
        }

        var boom = await server.RoutineAsync(schema, "boom");
        await using (var failing = await PostgresDebugger.Instance.StartAsync(server.Settings, boom, [], Ct))
        {
            var end = await failing.ContinueAsync(Ct);
            (end.Finished, end.Error).ShouldBe((true, "boom"));
        }

        await server.SqlAsync($"CREATE FUNCTION {schema}.plain() RETURNS int LANGUAGE sql AS 'SELECT 1'");
        var plain = await server.RoutineAsync(schema, "plain");
        await Should.ThrowAsync<NotSupportedException>(() => PostgresDebugger.Instance.StartAsync(server.Settings, plain, [], Ct));
        await Should.ThrowAsync<ArgumentNullException>(() => PostgresDebugger.Instance.StartAsync(null!, outer, [], Ct));
        await Should.ThrowAsync<ArgumentNullException>(() => PostgresDebugger.Instance.StartAsync(server.Settings, null!, [], Ct));
        await Should.ThrowAsync<NpgsqlException>(() => PostgresDebugger.Instance.StartAsync(server.Settings with { Password = "wrong" }, outer, [], Ct));
    }
}

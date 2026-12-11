using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using DotNet.Testcontainers.Builders;
using Dude.App.ViewModels;
using Dude.Core.Connections;
using Dude.Sdk.Connections;
using Npgsql;
using Testcontainers.PostgreSql;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>A PostgreSQL 18 server with pldebugger (image built from tests/Dude.Testing/Docker/pldebugger) and routines to debug.</summary>
public sealed class DebuggerUi : IAsyncLifetime
{
    public const string Password = "dude-debug";
    public const string Schema = "dbg";

    private PostgreSqlContainer _container = null!;

    public async ValueTask InitializeAsync()
    {
        var image = new ImageFromDockerfileBuilder()
            .WithDockerfileDirectory(Path.Combine(Harness.RepoRoot, "tests", "Dude.Testing", "Docker", "pldebugger"))
            .WithName("dude-test-pldebugger:latest")
            .WithCleanUp(false)
            .Build();
        await image.CreateAsync();
        _container = new PostgreSqlBuilder(image.FullName)
            .WithName($"dude-test-uidbg-{Guid.NewGuid():N}"[..24])
            .WithDatabase("shop").WithUsername("dude").WithPassword(Password)
            .WithCommand("-c", "shared_preload_libraries=plugin_debugger", "-c", "fsync=off")
            .Build();
        await _container.StartAsync();
        await using var connection = new NpgsqlConnection(
            $"Host={_container.Hostname};Port={_container.GetMappedPublicPort(5432)};Username=dude;Password={Password};Database=shop;Pooling=false");
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand($$"""
            CREATE SCHEMA {{Schema}};
            CREATE FUNCTION {{Schema}}.square(x int) RETURNS int LANGUAGE plpgsql AS $$
            DECLARE
              y int;
            BEGIN
              y := x * x;
              RETURN y;
            END;
            $$;
            CREATE FUNCTION {{Schema}}.add_up(n int) RETURNS int LANGUAGE plpgsql AS $$
            DECLARE
              total int := 0;
            BEGIN
              FOR i IN 1..n LOOP
                total := total + {{Schema}}.square(i);
              END LOOP;
              RETURN total;
            END;
            $$;
            CREATE FUNCTION {{Schema}}.plain() RETURNS int LANGUAGE sql AS 'SELECT 1';
            """, connection);
        await command.ExecuteNonQueryAsync();
    }

    public async ValueTask DisposeAsync() => await _container.DisposeAsync();

    public DataSource Add(Harness h)
    {
        var source = h.Services.DataSources.Save(new DataSource
        {
            Name = "Debug",
            Host = _container.Hostname,
            Port = _container.GetMappedPublicPort(5432),
            Database = "shop",
            User = "dude",
            Tls = new TlsSettings { Mode = TlsMode.Disable },
        });
        h.Services.Secrets.Set(source.SecretKey, Password);
        return source;
    }
}

[CollectionDefinition(Name)]
public sealed class DebuggerUiCollection : ICollectionFixture<DebuggerUi>
{
    public const string Name = "debugger-ui";
}

/// <summary>The PL/pgSQL debugger end to end: opened from a function and from the console, stepping, breakpoints, frames and variables.</summary>
[Collection(DebuggerUiCollection.Name)]
public class DebuggerUiTests(DebuggerUi server)
{
    private static async Task Settle(DebuggerDocumentViewModel debugger) =>
        await Until(() => !debugger.IsRunning, "the debugger to pause or finish");

    private static DebugLine Current(DebuggerDocumentViewModel debugger) => debugger.Lines.Single(l => l.IsCurrent);

    [AvaloniaFact]
    [Feature("DBUG-0012")]
    public async Task A_function_is_debugged_with_breakpoints_steps_frames_and_variables()
    {
        using var h = new Harness();
        var u = new User(h);
        server.Add(h);
        await u.ExpandSource(h, "Debug");
        u.Open(DebuggerUi.Schema);
        u.Open(T("Explorer.Functions"));
        u.ChooseFromMenu(u.TreeRow("add_up"), T("Explorer.Debug"));
        var debugger = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<DebuggerDocumentViewModel>();
        debugger.Lines.Select(l => l.Text.Trim()).ShouldContain("RETURN total;", "the source shows before starting");

        // The tab comes back with the session while the tree is loaded; an id of no routine brings nothing back.
        h.ViewModel.CreateDocument(DebuggerDocumentViewModel.KindName, debugger.Id!).ShouldBeOfType<DebuggerDocumentViewModel>().Routine.Name.ShouldBe("add_up");
        var model = h.ViewModel.Factory.Explorer.Roots.OfType<DataSourceNode>().Single().Model!;
        var other = model.Descendants().Prepend(model).First(o => o.Id is not null && o.Kind is not (Sdk.Metadata.ObjectKind.Function or Sdk.Metadata.ObjectKind.Procedure));
        var prefix = debugger.Id![..(debugger.Id!.LastIndexOf(':') + 1)];
        h.ViewModel.CreateDocument(DebuggerDocumentViewModel.KindName, prefix + other.Id).ShouldBeNull("not a routine");
        h.ViewModel.CreateDocument(DebuggerDocumentViewModel.KindName, prefix + "0").ShouldBeNull("no such routine");
        h.ViewModel.CreateDocument(DebuggerDocumentViewModel.KindName, $"debugger:{Guid.NewGuid():N}:x:1").ShouldBeNull("no such data source");
        var unloaded = h.Services.DataSources.Save(new DataSource { Name = "Unloaded", Host = "127.0.0.1", Port = 1, Database = "db", PasswordSource = PasswordSource.None });
        var mysql = h.Services.DataSources.Save(new DataSource { Name = "NoDebugger", DriverId = "mysql", Host = "127.0.0.1", Port = 1, PasswordSource = PasswordSource.None });
        var elsewhere = h.Services.DataSources.Save(new DataSource { Name = "Elsewhere", Project = Path.Combine(h.Root, "other-project"), Host = "127.0.0.1", Port = 1, PasswordSource = PasswordSource.None });
        Harness.Pump();
        h.ViewModel.CreateDocument(DebuggerDocumentViewModel.KindName, $"debugger:{elsewhere.Id:N}:x:1").ShouldBeNull("another project's data source is not in the tree");
        h.ViewModel.CreateDocument(DebuggerDocumentViewModel.KindName, $"debugger:{unloaded.Id:N}:x:1").ShouldBeNull("the tree is not loaded");
        h.ViewModel.CreateDocument(DebuggerDocumentViewModel.KindName, $"debugger:{mysql.Id:N}:x:1").ShouldBeNull("a driver with no debugger");
        h.Services.DataSources.Remove(unloaded.Id);
        h.Services.DataSources.Remove(mysql.Id);
        h.Services.DataSources.Remove(elsewhere.Id);
        Harness.Pump();

        // Arguments, with NULL as an option; a breakpoint on RETURN set before starting.
        u.Check(T("Debugger.NullOf").Replace("{0}", "n", StringComparison.Ordinal));
        debugger.CallSql.ShouldBe($"SELECT * FROM {DebuggerUi.Schema}.add_up(NULL)");
        u.Check(T("Debugger.NullOf").Replace("{0}", "n", StringComparison.Ordinal), false);
        u.Fill(T("Debugger.ValueOf").Replace("{0}", "n", StringComparison.Ordinal), "3");
        debugger.CallSql.ShouldBe($"SELECT * FROM {DebuggerUi.Schema}.add_up(3)");

        // The same call runs in a console without debugging.
        u.Click(u.Find<Button>(T("Debugger.RunWithoutDebugging")));
        var plain = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<QueryConsoleViewModel>();
        plain.Text.ShouldBe($"SELECT * FROM {DebuggerUi.Schema}.add_up(3);");
        await Until(() => !plain.IsRunning && plain.Results.Count == 1, "the plain run");
        plain.Results[0].Rows.Single()[0].ShouldBe(14);
        h.ViewModel.Factory.Show(debugger);
        var breakpoint = T("Debugger.BreakpointAt").Replace("{0}", "8", StringComparison.Ordinal);
        u.Click(breakpoint);
        u.Click(breakpoint);
        debugger.Lines[7].IsBreakpoint.ShouldBeFalse();
        u.Click(breakpoint);
        debugger.Lines[7].IsBreakpoint.ShouldBeTrue();

        u.Click(u.Find<Button>(T("Debugger.Start")));
        await Settle(debugger);
        debugger.IsPaused.ShouldBeTrue(debugger.Status);
        Current(debugger).Text.Trim().ShouldBe("FOR i IN 1..n LOOP");
        debugger.Variables.Single(v => v.Name == "n").Value.ShouldBe("3");
        h.Screenshot("debugger");

        u.Click(u.Find<Button>(T("Debugger.StepInto")));
        await Settle(debugger);
        u.Click(u.Find<Button>(T("Debugger.StepInto")));
        await Settle(debugger);
        debugger.Stack.Count.ShouldBe(2, "inside square()");
        Current(debugger).Text.Trim().ShouldBe("y := x * x;");

        // The caller's frame: its variables and source.
        var frames = u.Find<ListBox>(T("Debugger.Stack"));
        u.Click(frames.GetVisualDescendants().OfType<ListBoxItem>().ElementAt(1));
        await Settle(debugger);
        debugger.Variables.ShouldContain(v => v.Name == "total");
        Current(debugger).Text.Trim().ShouldStartWith("total := total +");

        u.Click(u.Find<Button>(T("Debugger.StepOut")));
        await Settle(debugger);
        debugger.Stack.Count.ShouldBe(1, "back in add_up");
        u.Click(u.Find<Button>(T("Debugger.StepOver")));
        await Settle(debugger);
        u.Click(u.Find<Button>(T("Debugger.Continue")));
        await Settle(debugger);
        Current(debugger).Text.Trim().ShouldBe("RETURN total;", "stopped at the breakpoint");
        debugger.Variables.Single(v => v.Name == "total").Value.ShouldBe("14");

        // Change a variable, then run to the end.
        u.Fill(T("Debugger.ValueOf").Replace("{0}", "total", StringComparison.Ordinal), "100");
        u.Click(u.Find<Button>(T("Debugger.SetValueOf").Replace("{0}", "total", StringComparison.Ordinal)));
        await Settle(debugger);
        debugger.Variables.Single(v => v.Name == "total").Value.ShouldBe("100");
        u.Click(u.Find<Button>(T("Debugger.Continue")));
        await Settle(debugger);
        debugger.IsPaused.ShouldBeFalse();
        debugger.Status.ShouldBe(T("Debugger.Finished").Replace("{0}", "100", StringComparison.Ordinal));

        // Again, stopped halfway.
        u.Click(u.Find<Button>(T("Debugger.Start")));
        await Settle(debugger);
        u.Click(u.Find<Button>(T("Debugger.Stop")));
        await Settle(debugger);
        debugger.StatusIsError.ShouldBeTrue();
        debugger.CanStart.ShouldBeTrue();
        h.ViewModel.Factory.CloseDockable(debugger);
    }

    [AvaloniaFact]
    [Feature("DBUG-0012")]
    public async Task The_routine_a_console_statement_calls_is_debugged_from_the_console()
    {
        using var h = new Harness();
        var u = new User(h);
        var source = server.Add(h);
        await u.ExpandSource(h, "Debug");
        var console = h.ViewModel.OpenConsole(source);
        u.Write(h, console, $"SELECT {DebuggerUi.Schema}.add_up(2);");
        u.RunFromPalette(T("Cmd.DebugRoutine"));
        await Until(() => h.ViewModel.Factory.ActiveDocument is DebuggerDocumentViewModel, "the debugger");
        var debugger = (DebuggerDocumentViewModel)h.ViewModel.Factory.ActiveDocument!;
        debugger.Arguments.Rows.Single().Value.ShouldBe("2");
        u.Click(u.Find<Button>(T("Debugger.Start")));
        await Settle(debugger);

        // Breakpoints set and cleared while the session pauses; starting again meanwhile does nothing.
        var breakpoint = T("Debugger.BreakpointAt").Replace("{0}", "8", StringComparison.Ordinal);
        u.Click(breakpoint);
        await Settle(debugger);
        debugger.Lines[7].IsBreakpoint.ShouldBeTrue();
        u.Click(breakpoint);
        await Settle(debugger);
        debugger.Lines[7].IsBreakpoint.ShouldBeFalse();
        debugger.CanStart.ShouldBeFalse();
        await debugger.StartCommand.ExecuteAsync(null);
        debugger.IsPaused.ShouldBeTrue();
        await debugger.ToggleBreakpointCommand.ExecuteAsync(null); // no line: nothing changes
        debugger.Lines.ShouldAllBe(l => !l.IsBreakpoint);

        u.Click(u.Find<Button>(T("Debugger.Continue")));
        await Settle(debugger);
        debugger.Status.ShouldBe(T("Debugger.Finished").Replace("{0}", "5", StringComparison.Ordinal));

        // After the end, a breakpoint is only remembered for the next start.
        u.Click(breakpoint);
        debugger.Lines[7].IsBreakpoint.ShouldBeTrue();
        u.Click(breakpoint);

        // A value the server cannot take is reported.
        u.Click(u.Find<Button>(T("Debugger.Start")));
        await Settle(debugger);
        u.Fill(T("Debugger.ValueOf").Replace("{0}", "total", StringComparison.Ordinal), "not a number");
        u.Click(u.Find<Button>(T("Debugger.SetValueOf").Replace("{0}", "total", StringComparison.Ordinal)));
        await Settle(debugger);
        debugger.StatusIsError.ShouldBeTrue(debugger.Status);
        debugger.Status.ShouldStartWith(T("Backup.Failed").Replace("{0}", string.Empty, StringComparison.Ordinal));
        u.Click(u.Find<Button>(T("Debugger.Stop")));
        await Settle(debugger);

        // Statements that call nothing, or a routine that is not PL/pgSQL, are explained.
        h.ViewModel.Factory.Show(console);
        u.Write(h, console, "SELECT 1;");
        u.RunFromPalette(T("Cmd.DebugRoutine"));
        h.Services.Notifications.History.ShouldContain(n => n.Message == T("Debugger.NoCall"));
        u.Write(h, console, $"SELECT {DebuggerUi.Schema}.plain();");
        u.RunFromPalette(T("Cmd.DebugRoutine"));
        await Until(() => h.Services.Notifications.History.Any(n => n.Message == T("Debugger.CannotDebug").Replace("{0}", "plain", StringComparison.Ordinal)), "the refusal");
        u.Write(h, console, $"SELECT {DebuggerUi.Schema}.no_such_routine();");
        u.RunFromPalette(T("Cmd.DebugRoutine"));
        await Until(() => h.Services.Notifications.History.Any(n => n.Message == T("Debugger.CannotDebug").Replace("{0}", "no_such_routine", StringComparison.Ordinal)), "the refusal of a routine the server lacks");
    }

    [AvaloniaFact]
    [Feature("DBUG-0012", "CONN-0248")]
    public async Task A_session_through_a_proxy_keeps_its_tunnel_until_it_ends()
    {
        // The session's connections go through the proxy's local relay: it stays open as long as the session.
        await using var proxy = new MiniProxy(socks: true);
        using var h = new Harness();
        var u = new User(h);
        var source = server.Add(h);
        source = h.Services.DataSources.Save(source with { Proxy = new ProxySettings { Kind = ProxyKind.Socks5, Host = "127.0.0.1", Port = proxy.Port } });
        await u.ExpandSource(h, "Debug");
        u.Open(DebuggerUi.Schema);
        u.Open(T("Explorer.Functions"));
        u.ChooseFromMenu(u.TreeRow("add_up"), T("Explorer.Debug"));
        var debugger = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<DebuggerDocumentViewModel>();
        u.Fill(T("Debugger.ValueOf").Replace("{0}", "n", StringComparison.Ordinal), "2");

        // A start the server refuses (a wrong password) reports it.
        h.Services.Secrets.Set(source.SecretKey, "not the password");
        u.Click(u.Find<Button>(T("Debugger.Start")));
        await Settle(debugger);
        debugger.StatusIsError.ShouldBeTrue();
        debugger.IsPaused.ShouldBeFalse();
        h.Services.Secrets.Set(source.SecretKey, DebuggerUi.Password);

        // Stepping long after the start still reaches the server through the proxy.
        u.Click(u.Find<Button>(T("Debugger.Start")));
        await Settle(debugger);
        debugger.IsPaused.ShouldBeTrue(debugger.Status);
        await Task.Delay(500, TestContext.Current.CancellationToken);
        u.Click(u.Find<Button>(T("Debugger.StepInto")));
        await Settle(debugger);
        u.Click(u.Find<Button>(T("Debugger.StepInto")));
        await Settle(debugger);
        debugger.Stack.Count.ShouldBe(2, "inside square()");
        for (var pauses = 0; debugger.IsPaused && pauses < 5; pauses++)
        {
            // Back in add_up() after square() the session may pause again: continued until the call finishes.
            u.Click(u.Find<Button>(T("Debugger.Continue")));
            await Settle(debugger);
        }

        debugger.Status.ShouldBe(T("Debugger.Finished").Replace("{0}", "5", StringComparison.Ordinal));
        proxy.Uses.ShouldBeGreaterThan(2);

        // Started again: the last session's relay gives way to the new one; closing the tab ends it.
        u.Click(u.Find<Button>(T("Debugger.Start")));
        await Settle(debugger);
        debugger.IsPaused.ShouldBeTrue(debugger.Status);
        h.ViewModel.Factory.CloseDockable(debugger);
        await Until(() => !debugger.IsRunning, "the session to end");
    }
}

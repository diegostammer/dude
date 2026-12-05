using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>Running functions and procedures with an argument form, from the explorer and from the console.</summary>
[Collection(PostgresUiCollection.Name)]
public class RoutineCallUiTests(PostgresUi pg)
{
    private static string ValueOf(string name) => T("Debugger.ValueOf").Replace("{0}", name, StringComparison.Ordinal);

    [AvaloniaFact]
    [Feature("EXEC-0029")]
    public async Task Routines_run_with_an_argument_form_that_shows_defaults_remembers_values_and_shows_the_call()
    {
        var schema = $"call_{Guid.NewGuid():N}"[..13];
        await ExplorerUiTests.Sql(pg, $"""
            CREATE SCHEMA {schema};
            CREATE FUNCTION {schema}.label(a integer, b text DEFAULT 'x', c integer DEFAULT 7) RETURNS text LANGUAGE sql AS 'SELECT a || b || c';
            CREATE PROCEDURE {schema}.bump(n integer, OUT result integer) LANGUAGE plpgsql AS $$ BEGIN result := n + 1; END $$;
            """);
        try
        {
            using var h = new Harness();
            var u = new User(h);
            var source = pg.Add(h);
            await u.ExpandSource(h, "Shop");
            u.Open(schema);
            u.Open(T("Explorer.Functions"));

            // The form: a value per argument, NULL, and the default for those that have one; the call follows the values.
            u.ChooseFromMenu(u.TreeRow("label"), T("Explorer.RunRoutine"));
            var dialog = h.ViewModel.RoutineCall;
            dialog.IsOpen.ShouldBeTrue();
            dialog.Title.ShouldBe(T("RoutineCall.Title").Replace("{0}", "label", StringComparison.Ordinal));
            dialog.Arguments!.Rows.Select(r => (r.Name, r.Type, r.HasDefault)).ShouldBe([("a", "integer", false), ("b", "text", true), ("c", "integer", true)]);
            u.Fill(ValueOf("a"), "5");
            dialog.Arguments.CallSql.ShouldBe($"SELECT * FROM {schema}.label(5)");
            u.Check(T("Routine.UsesDefault").Replace("{0}", "c", StringComparison.Ordinal), false);
            u.Fill(ValueOf("c"), "9");
            dialog.Arguments.CallSql.ShouldBe($"SELECT * FROM {schema}.label(5, c => 9)", "the skipped default is left to the server");
            u.Check(T("Debugger.NullOf").Replace("{0}", "a", StringComparison.Ordinal));
            dialog.Arguments.CallSql.ShouldBe($"SELECT * FROM {schema}.label(NULL, c => 9)");
            u.Check(T("Debugger.NullOf").Replace("{0}", "a", StringComparison.Ordinal), false);
            h.Screenshot("routine-call");
            u.Click(u.Find<Button>(T("RoutineCall.Run")));
            dialog.IsOpen.ShouldBeFalse();
            var run = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<QueryConsoleViewModel>();
            run.Text.ShouldBe($"SELECT * FROM {schema}.label(5, c => 9);");
            await Until(() => !run.IsRunning && run.Results.Count == 1, "the function result");
            run.Results[0].Rows.Single()[0].ShouldBe("5x9");

            // The next run starts from the last values; cancelling runs nothing.
            var consoles = h.ViewModel.Factory.OpenDocuments.Count;
            u.ChooseFromMenu(u.TreeRow("label"), T("Explorer.RunRoutine"));
            (dialog.Arguments.Rows[0].Value, dialog.Arguments.Rows[1].UseDefault, dialog.Arguments.Rows[2].Value).ShouldBe(("5", true, "9"));
            u.Click(u.Find<Button>(T("Common.Cancel")));
            dialog.IsOpen.ShouldBeFalse();
            h.ViewModel.Factory.OpenDocuments.Count.ShouldBe(consoles);

            // A procedure: its OUT argument is not asked for, the call passes NULL for it.
            u.Open(T("Explorer.Procedures"));
            u.ChooseFromMenu(u.TreeRow("bump"), T("Explorer.RunRoutine"));
            dialog.Arguments!.Rows.ShouldHaveSingleItem().Name.ShouldBe("n");
            u.Fill(ValueOf("n"), "4");
            u.Click(u.Find<Button>(T("RoutineCall.Run")));
            var call = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<QueryConsoleViewModel>();
            call.Text.ShouldBe($"CALL {schema}.bump(4, NULL);");
            await Until(() => !call.IsRunning && call.Results.Count == 1, "the procedure result");
            call.Results[0].Rows.Single()[0].ShouldBe(5);

            // From the console: the statement's values fill the form, and the generated call replaces the statement.
            var console = h.ViewModel.OpenConsole(source);
            u.Write(h, console, $"SELECT 1;\nSELECT {schema}.label(1, 'y');");
            u.RunFromPalette(T("Cmd.RunRoutine"));
            await Until(() => dialog.IsOpen, "the argument form");
            (dialog.Arguments!.Rows[0].Value, dialog.Arguments.Rows[1].Value, dialog.Arguments.Rows[1].UseDefault, dialog.Arguments.Rows[2].UseDefault)
                .ShouldBe(("1", "y", false, true));
            u.Click(u.Find<Button>(T("RoutineCall.Run")));
            console.Text.ShouldBe($"SELECT 1;\nSELECT * FROM {schema}.label(1, 'y'::text);");
            await Until(() => !console.IsRunning && console.Results.Count == 1, "the call's result");
            console.Results[0].Rows.Single()[0].ShouldBe("1y7");

            // Statements that call nothing, or no routine there is, are explained.
            u.Write(h, console, "SELECT 1;");
            u.RunFromPalette(T("Cmd.RunRoutine"));
            h.Services.Notifications.History.ShouldContain(n => n.Message == T("Debugger.NoCall"));
            u.Write(h, console, $"SELECT {schema}.missing(1);");
            u.RunFromPalette(T("Cmd.RunRoutine"));
            await Until(() => h.Services.Notifications.History.Any(n => n.Message == T("Routine.NotFound").Replace("{0}", "missing", StringComparison.Ordinal)),
                "the routine that is not there");
        }
        finally
        {
            await ExplorerUiTests.Sql(pg, $"DROP SCHEMA {schema} CASCADE");
        }
    }
}

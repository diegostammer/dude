using System.Globalization;
using Avalonia.Headless.XUnit;
using Dude.App.Localization;
using Dude.App.ViewModels;
using Dude.Core.Connections;
using Dude.Sdk.Sessions;
using static Dude.App.Tests.ConnectionUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// The query console against scripted servers and on its own: runs that end in odd ways (no connection, a refused
/// statement, a lost session, a pause or a prompt), results kept as text, in files or as plans, and the guards of its
/// commands with and without a view listening.
/// </summary>
public sealed class QueryConsoleScriptedTests
{
    private static readonly string[] One = ["value"];

    private static ColumnInfo Column(int ordinal, string name, string type = "text") => new() { Ordinal = ordinal, Name = name, TypeName = type };

    private static DataSource Unreachable(Harness h, string name = "Nowhere", string driver = "postgresql") =>
        h.Services.DataSources.Save(new DataSource { Name = name, DriverId = driver, Host = "127.0.0.1", Port = 1, Database = "db", PasswordSource = PasswordSource.None });

    /// <summary>Answers the console's next question (waiting for it) with a choice, or declines it.</summary>
    private static async Task Answer(QueryConsoleViewModel console, string? choice, Action<ConsoleQuestion>? fill = null)
    {
        await Until(() => console.Question is not null, "the question");
        var question = console.Question!;
        fill?.Invoke(question);
        if (choice is null)
        {
            question.Decline();
        }
        else
        {
            question.Accept(choice);
        }

        await Until(() => console.Question != question, "the answer taken");
    }

    [AvaloniaFact]
    public void Field_types_show_precision_scale_length_nullability_and_where_a_column_comes_from()
    {
        var tab = new ResultTabViewModel("r",
        [
            Column(0, "a", "numeric") with { Precision = 10, Scale = 2, IsNullable = true, Source = new ColumnSource("s", "t", "a") },
            Column(1, "b", "numeric") with { Precision = 5, IsNullable = false, Source = new ColumnSource(null, "t", "b") },
            Column(2, "c", "varchar") with { Length = 20 },
            Column(3, "d"),
        ], "select 1");
        tab.FieldTypes.ShouldBe(
        [
            new FieldTypeRow("a", "numeric", "10,2", T("Common.Yes"), "s.t.a"),
            new FieldTypeRow("b", "numeric", "5", T("Common.No"), "t.b"),
            new FieldTypeRow("c", "varchar", "20", string.Empty, string.Empty),
            new FieldTypeRow("d", "text", string.Empty, string.Empty, string.Empty),
        ]);
    }

    [AvaloniaFact]
    public void An_edited_data_source_keeps_the_session_template_the_console_was_opened_with_when_it_still_has_it()
    {
        using var h = new Harness();
        var template = new SessionTemplate { Name = "reader", User = "reader" };
        var plain = Unreachable(h);
        var console = new QueryConsoleViewModel(h.Services, template.ApplyTo(plain with { SessionTemplates = [template] }));

        console.SourceChanged(plain with { User = "x", SessionTemplates = [template] });
        console.Source.User.ShouldBe("reader");
        console.SourceChanged(plain with { User = "y" }); // the template is gone
        console.Source.User.ShouldBe("y");

        var untemplated = new QueryConsoleViewModel(h.Services, plain);
        untemplated.SourceChanged(plain with { User = "z" });
        untemplated.Source.User.ShouldBe("z");
    }

    [AvaloniaFact]
    public async Task Titles_name_the_server_login_and_session_or_fall_back_to_the_data_source()
    {
        var driver = new ScriptedSqlServerDriver();
        using var h = new Harness(s => s.Drivers.Register(driver));
        h.Services.Settings.Current.Editor.ConsoleTitle = "{database}{server}{login}({session})";
        var bare = h.Services.DataSources.Save(new DataSource { Name = "Bare", DriverId = "sqlserver", Host = null! });
        new QueryConsoleViewModel(h.Services, bare).Title.ShouldBe("Bare", "nothing to show: the data source's name");

        var console = new QueryConsoleViewModel(h.Services, driver.Source(h));
        await console.ExecuteAsync("select 1");
        await Until(() => !console.IsRunning, "the run");
        console.Title.ShouldBe("master127.0.0.1sa(51)");
    }

    [AvaloniaFact]
    public async Task Unlocking_for_the_default_minute_is_asked_first_and_names_under_the_caret_take_every_part()
    {
        var driver = new ScriptedSqlServerDriver();
        using var h = new Harness(s => s.Drivers.Register(driver));
        var console = new QueryConsoleViewModel(h.Services, driver.Source(h));

        var unlocking = console.UnlockAsync(null);
        await Answer(console, null);
        await unlocking;
        console.Question.ShouldBeNull();

        // A name of letters, digits, _, $, dots and quotes, between a space and an operator.
        console.Text = "select * from a1_$.\"b\"+1";
        console.Caret = 16;
        string? revealed = null;
        console.RevealObject = (_, schema, name) =>
        {
            revealed = $"{schema}|{name}";
            return true;
        };
        console.LookUpObject();
        revealed.ShouldNotBeNull();
        await console.CountRowsAsync();
        await Until(() => !console.IsRunning, "the count");
        driver.Executed.ShouldContain("SELECT count(*) FROM a1_$.\"b\"");
    }

    [AvaloniaFact]
    public async Task Results_as_text_cut_long_values_hide_masked_ones_and_keep_the_others()
    {
        using var h = new Harness();
        var console = new QueryConsoleViewModel(h.Services, Unreachable(h));
        var tab = new ResultTabViewModel("r", [Column(0, "secret"), Column(1, "note"), Column(2, "n", "int")], "select 1");
        tab.Rows.Add(["hidden", "a long note", 7]);
        tab.Rows.Add(["hidden", "ok", 8]);
        tab.Masked.Add(0);
        console.Results.Add(tab);

        h.Services.Settings.Current.Execution.MaxTextColumnLength = 4;
        await console.MergeResultsAsync();
        var cut = console.Output.Last();
        cut.ShouldContain("a lo");
        cut.ShouldNotContain("a long");
        cut.ShouldNotContain("hidden");

        h.Services.Settings.Current.Execution.MaxTextColumnLength = 0;
        await console.MergeResultsAsync();
        console.Output.Last().ShouldContain("a long note");
    }

    [AvaloniaFact]
    public async Task Run_to_file_asks_for_a_file_and_does_nothing_without_one()
    {
        var driver = new ScriptedSqlServerDriver().Answer("select", ["n"], [1]);
        using var h = new Harness(s => s.Drivers.Register(driver));
        var console = new QueryConsoleViewModel(h.Services, driver.Source(h)) { Text = "   " };
        await console.RunToFileAsync(); // nothing to run
        console.Text = "select 1";
        await console.RunToFileAsync(); // nobody to ask for a file
        console.SaveFile = (_, _) => Task.FromResult<string?>(null);
        await console.RunToFileAsync(); // no file chosen
        console.SaveFile = (_, _) => Task.FromResult<string?>(string.Empty);
        await console.RunToFileAsync();
        driver.Executed.ShouldBeEmpty();

        // A file chosen: the rows go there, said in the output nobody listens to.
        var file = Path.Combine(h.Root, "rows.csv");
        console.SaveFile = (_, _) => Task.FromResult<string?>(file);
        console.ResultsToFile = true;
        await console.RunAsync();
        await Until(() => !console.IsRunning, "the run to file");
        File.ReadAllText(file).ShouldContain("n");

        // A connection lost in the middle of the rows: the file written so far is closed.
        driver.Before = e => _ = e is ResultSetCompleted ? throw new InvalidOperationException("The connection was reset.") : 0;
        await console.RunToFileAsync();
        driver.Before = null;
        console.Output.ShouldContain(o => o.Contains("The connection was reset.", StringComparison.Ordinal));
        File.Exists(file).ShouldBeTrue();

        // A failure after the run still closes the file.
        h.Services.Settings.Current.Execution.ActivateOutput = Core.Settings.OutputActivation.Always;
        void Fail(object? sender, EventArgs e) => throw new InvalidOperationException("the window is gone");
        console.OutputRequested += Fail;
        await Should.ThrowAsync<InvalidOperationException>(console.RunToFileAsync);
        console.OutputRequested -= Fail;

        // While a run is going, another run to file does not start.
        var running = console.ExecuteAsync("select 2");
        await console.RunToFileAsync();
        await running;
        await Until(() => !console.IsRunning, "the run");
    }

    [AvaloniaFact]
    public async Task Saving_the_script_and_failing_actions_tell_the_output_even_with_nobody_listening()
    {
        using var h = new Harness();
        var file = Path.Combine(h.Root, "saved.sql");
        foreach (var heard in new[] { false, true })
        {
            var console = new QueryConsoleViewModel(h.Services, Unreachable(h)) { Text = "select 1" };
            var outputs = 0;
            var opened = new List<string>();
            if (heard)
            {
                console.OutputRequested += (_, _) => outputs++;
                console.OpenFile = opened.Add;
            }

            console.SaveFile = (_, _) => Task.FromResult<string?>(file);
            await console.SaveAsScriptAsync();
            File.ReadAllText(file).ShouldBe("select 1");
            console.SaveFile = (_, _) => Task.FromResult<string?>(h.Root); // a folder: cannot be written
            await console.SaveAsScriptAsync();
            console.Output.Count.ShouldBe(2);
            (outputs, opened.Count).ShouldBe(heard ? (1, 1) : (0, 0));
        }
    }

    [AvaloniaFact]
    public async Task Parallel_runs_that_cannot_connect_say_so_per_statement()
    {
        using var h = new Harness();
        var console = new QueryConsoleViewModel(h.Services, Unreachable(h)) { Text = "select 1;\nselect 2;" };
        await console.RunParallelAsync();
        console.Output.Count(o => o.StartsWith(Loc.Instance.Format("Console.ParallelFailed", 1, string.Empty), StringComparison.Ordinal)).ShouldBe(1);
        console.Output.Count(o => o.StartsWith(Loc.Instance.Format("Console.ParallelFailed", 2, string.Empty), StringComparison.Ordinal)).ShouldBe(1);
        console.Results.ShouldBeEmpty();

        // On a server: rows kept per statement, a refused one said.
        var driver = new ScriptedSqlServerDriver().Refuse("broken", "Invalid object name 'broken'.").Answer("select", ["n"], [1], [2]);
        using var scripted = new Harness(s => s.Drivers.Register(driver));
        var server = new QueryConsoleViewModel(scripted.Services, driver.Source(scripted)) { Text = "select 1\nGO\nbroken\nGO" };
        await server.RunParallelAsync();
        server.Results.Count.ShouldBe(1, string.Join(" / ", server.Output));
        server.Results[0].Rows.Count.ShouldBe(2);
        server.Output.ShouldContain(Loc.Instance.Format("Console.ParallelFailed", 2, "Invalid object name 'broken'."));
    }

    [AvaloniaFact]
    public async Task Notices_and_notifications_from_the_server_go_to_the_output()
    {
        var driver = new ScriptedSqlServerDriver();
        using var h = new Harness(s => s.Drivers.Register(driver));
        var console = new QueryConsoleViewModel(h.Services, driver.Source(h));
        await console.ExecuteAsync("select 1");
        await Until(() => !console.IsRunning, "the run");
        driver.Notify(new ServerMessage(MessageSeverity.Notice, "vacuum done"));
        driver.Notify(new ServerMessage(MessageSeverity.Notice, "row 7") { Channel = "orders" });
        await Until(() => console.ServerOutput.Count == 2, "the messages");
        console.Output.ShouldContain($"{MessageSeverity.Notice}: vacuum done");
        console.Output.ShouldContain(Loc.Instance.Format("Console.Notification", "orders", "row 7"));
        console.ServerOutput.Select(r => r.Severity).ShouldBe([MessageSeverity.Notice.ToString(), "NOTIFY"]);
        await h.Services.Connections.DisconnectAllAsync();
    }

    [AvaloniaFact]
    public async Task Evaluating_an_expression_shows_its_value_null_or_the_error_and_plans_need_a_server_that_has_them()
    {
        var driver = new ScriptedSqlServerDriver()
            .Refuse("SELECT 1/0", "Divide by zero error encountered.")
            .Answer("SELECT NULL", One, new object?[] { null })
            .Answer("SELECT 6*7", One, [42]);
        using var h = new Harness(s => s.Drivers.Register(driver));
        var console = new QueryConsoleViewModel(h.Services, driver.Source(h));
        foreach (var (expression, said) in new[] { ("1/0", "Divide by zero error encountered."), ("NULL", "NULL = NULL"), ("6*7", "6*7 = 42") })
        {
            console.Text = expression;
            console.Caret = 0;
            await console.EvaluateAsync();
            console.Output.Last().ShouldBe(said);
        }

        console.Text = "select 1";
        await console.ExplainAsync();
        console.Output.Last().ShouldBe(T("Plan.NotSupported"));
    }

    [AvaloniaFact]
    public async Task The_previous_statement_from_the_caret_and_a_template_from_the_selection_only_when_named()
    {
        using var h = new Harness();
        var console = new QueryConsoleViewModel(h.Services, Unreachable(h)) { Text = "select 1;\n\nselect 2;" };
        var carets = new List<(int, int)>();
        console.CaretRequested += (_, target) => carets.Add(target);
        console.Caret = console.Text.Length; // after the last statement
        console.PreviousStatement();
        carets.ShouldNotBeEmpty();
        console.Text = "select 1;\n\n\n\nselect 2;";
        console.Caret = 11; // on a blank line between the statements
        console.PreviousStatement();
        var moves = carets.Count;
        console.Caret = 0; // in the first statement: none before it
        console.PreviousStatement();
        carets.Count.ShouldBe(moves);
        console.CurrentStatement = new Dude.Sql.Scripts.ScriptStatement("select 2;", 13, 22); // the caret's statement: the one before it
        console.PreviousStatement();
        carets[^1].ShouldBe((0, 0));
        carets.Count.ShouldBe(moves + 1);
        console.Caret = console.Text.Length;
        console.CurrentStatement = null; // no statement at the caret: from the caret itself
        console.PreviousStatement();
        carets[^1].ShouldBe((13, 0));
        new QueryConsoleViewModel(h.Services, Unreachable(h)) { Text = "select 1;\nselect 2;", Caret = 18 }.PreviousStatement(); // nobody to move the caret

        // A template from the selection: none selected, nobody to ask, no name, then a name.
        var templates = h.Services.Settings.Current.Templates.Count;
        await console.SaveSelectionAsTemplateAsync();
        (console.SelectionStart, console.SelectionLength) = (0, 8);
        await console.SaveSelectionAsTemplateAsync();
        console.AskText = (_, _) => Task.FromResult<string?>(null);
        await console.SaveSelectionAsTemplateAsync();
        console.AskText = (_, _) => Task.FromResult<string?>(string.Empty);
        await console.SaveSelectionAsTemplateAsync();
        h.Services.Settings.Current.Templates.Count.ShouldBe(templates);
        console.AskText = (_, _) => Task.FromResult<string?>(" one ");
        await console.SaveSelectionAsTemplateAsync();
        h.Services.Settings.Current.Templates.ShouldContain(t => t.Name == "one" && t.Body == "select 1");
        await console.SaveSelectionAsTemplateAsync(); // the same name again: replaced
        h.Services.Settings.Current.Templates.Count(t => t.Name == "one").ShouldBe(1);
        console.AskText = (_, _) => Task.FromResult<string?>("two");
        await console.SaveSelectionAsTemplateAsync(); // another name: both kept
        h.Services.Settings.Current.Templates.Count(t => t.Name is "one" or "two").ShouldBe(2);
    }

    [AvaloniaFact]
    public async Task Rows_are_copied_masked_from_an_editable_result_and_print_needs_a_file_and_a_grid()
    {
        using var h = new Harness();
        foreach (var heard in new[] { false, true })
        {
            var console = new QueryConsoleViewModel(h.Services, Unreachable(h)) { Text = "select 1;\nselect 2;" };
            var copies = new List<string>();
            if (heard)
            {
                console.CopyRequested += (_, text) => copies.Add(text);
            }

            var editable = new ResultTabViewModel("r",
            [
                Column(0, "id", "int") with { IsKey = true, Source = new ColumnSource("public", "people", "id") },
                Column(1, "secret") with { Source = new ColumnSource("public", "people", "secret") },
            ], "select id, secret from people");
            object?[] row = [1, "pw"];
            editable.Rows.Add(row);
            editable.MakeEditable().ShouldBeTrue();
            editable.Masked.Add(1);
            await console.CopyRowsAsync(editable, [row], Dude.Tools.Export.ExportFormat.SqlInsert);
            await console.CopyRowsAsync(editable, [], Dude.Tools.Export.ExportFormat.Tsv);
            copies.Count.ShouldBe(heard ? 2 : 0);
            copies.ShouldAllBe(c => !c.Contains("pw", StringComparison.Ordinal));

            // Printing: no result, a plan, nobody asking for a file, then the selection and a masked grid to files.
            await console.PrintResultAsync(null);
            await console.PrintResultAsync(new ResultTabViewModel("plan", new PlanViewModel(new Dude.Sdk.Plans.QueryPlan(new Dude.Sdk.Plans.PlanNode("Seq Scan"), "raw", "text")), "select 1"));
            await console.PrintScriptAsync();
            var pdf = Path.Combine(h.Root, heard ? "heard.pdf" : "quiet.pdf");
            console.SaveFile = (_, _) => Task.FromResult<string?>(pdf);
            (console.SelectionStart, console.SelectionLength) = (0, 8);
            await console.PrintScriptAsync();
            File.Exists(pdf).ShouldBeTrue();
            File.Delete(pdf);
            console.SelectedResult = editable;
            await console.PrintResultAsync(null);
            File.Exists(pdf).ShouldBeTrue();
        }
    }

    [AvaloniaFact]
    public async Task Parameters_asked_again_offer_the_last_answers_and_pauses_and_prompts_wait_for_the_user()
    {
        var driver = new ScriptedSqlServerDriver().Answer("select", ["n"], [1]);
        using var h = new Harness(s => s.Drivers.Register(driver));
        var console = new QueryConsoleViewModel(h.Services, driver.Source(h)) { ColonParameters = true };

        var first = console.ExecuteAsync("select :x");
        await Answer(console, "yes", q => q.Fields[0].Value = "7");
        await first;
        var second = console.ExecuteAsync("select :x");
        await Until(() => console.Question is not null, "the parameters again");
        console.Question!.Fields[0].Value.ShouldBe("7");
        await Answer(console, "yes");
        await second;
        driver.Executed.Count(s => s.StartsWith("select", StringComparison.Ordinal)).ShouldBe(2);

        // @pause with and without its own text; @accept answered, then declined.
        var paused = console.ExecuteAsync("@pause\n@pause Check the backup first\n@accept who 'Who are you?'\nselect '&who'");
        await Until(() => console.Question?.Text == T("Console.Paused"), "the pause");
        await Answer(console, "yes");
        await Until(() => console.Question?.Text == "Check the backup first", "the pause with a text");
        await Answer(console, "yes");
        await Until(() => console.Question?.Text == "Who are you?", "the prompt");
        await Answer(console, "yes", q => q.Fields[0].Value = "me");
        await paused;
        await Until(() => !console.IsRunning, "the run");
        var declined = console.ExecuteAsync("@accept who 'Who now?'");
        await Answer(console, null);
        await declined;
        await Until(() => !console.IsRunning, "the declined run");
        console.Output.ShouldContain(o => o.Contains("Cancelled at @accept.", StringComparison.Ordinal));
    }

    [AvaloniaFact]
    public async Task Discarding_switched_off_during_a_result_drops_its_rows_and_messages_go_to_the_output()
    {
        var driver = new ScriptedSqlServerDriver().Answer("select", ["n"], [1]).Says("select", "Printed by the server.");
        using var h = new Harness(s => s.Drivers.Register(driver));
        var console = new QueryConsoleViewModel(h.Services, driver.Source(h)) { DiscardResults = true };
        driver.Before = e =>
        {
            if (e is RowsChunk)
            {
                console.DiscardResults = false; // switched off after the result began
            }
        };
        await console.ExecuteAsync("select 1");
        await Until(() => !console.IsRunning, "the run");
        console.Results.ShouldBeEmpty();
        console.Output.ShouldContain("Info: Printed by the server.");

        // Switched off as the result ends: nothing was kept to show.
        console.DiscardResults = true;
        driver.Before = e => console.DiscardResults = e is not ResultSetCompleted && console.DiscardResults;
        await console.ExecuteAsync("select 2");
        await Until(() => !console.IsRunning, "the second run");
        console.Results.ShouldBeEmpty();
        await h.Services.Connections.DisconnectAllAsync();
    }

    [AvaloniaFact]
    public async Task Cancel_declines_a_question_that_waits()
    {
        var driver = new ScriptedSqlServerDriver();
        using var h = new Harness(s => s.Drivers.Register(driver));
        var console = new QueryConsoleViewModel(h.Services, driver.Source(h)) { ColonParameters = true };
        var run = console.ExecuteAsync("select :x");
        await Until(() => console.Question is not null, "the parameters");
        await console.CancelAsync();
        await run;
        await Until(() => !console.IsRunning, "the cancelled run");
        driver.Executed.ShouldNotContain(s => s.StartsWith("select", StringComparison.Ordinal));
        await h.Services.Connections.DisconnectAllAsync();
    }

    [AvaloniaFact]
    public async Task An_error_on_a_lost_connection_stops_without_asking()
    {
        var driver = new ScriptedSqlServerDriver().Drop("broken");
        using var h = new Harness(s => s.Drivers.Register(driver));
        var console = new QueryConsoleViewModel(h.Services, driver.Source(h)) { OnError = Core.Execution.ErrorPolicy.Ask };
        await console.ExecuteAsync("broken;\nselect 2;");
        await Until(() => !console.IsRunning, "the run on the lost session");
        console.Question.ShouldBeNull();
        console.Output.ShouldContain(T("Console.Reconnecting"));
        driver.Executed.ShouldNotContain("select 2;");
        await h.Services.Connections.DisconnectAllAsync();
    }

    private const string Showplan = """<ShowPlanXML xmlns="http://schemas.microsoft.com/sqlserver/2004/07/showplan"><BatchSequence><Batch><Statements><StmtSimple StatementType="SELECT"><QueryPlan><RelOp NodeId="0" PhysicalOp="Constant Scan" LogicalOp="Constant Scan" /></QueryPlan></StmtSimple></Statements></Batch></BatchSequence></ShowPlanXML>""";

    [AvaloniaFact]
    public async Task Sql_server_plans_become_plan_tabs_or_stay_grids_and_results_are_discarded_kept_as_text_or_written_to_files()
    {
        string[] showplan = [QueryConsoleViewModel.ShowplanColumn];
        var driver = new ScriptedSqlServerDriver()
            .Answer("select 'good plan'", showplan, [Showplan])
            .Answer("select 'bad plan'", showplan, ["<broken"])
            .Answer("select 'odd plan'", showplan, [42])
            .Answer("select", ["n"], [1], [2]);
        using var h = new Harness(s => s.Drivers.Register(driver));
        var console = new QueryConsoleViewModel(h.Services, driver.Source(h));

        await console.ExecuteAsync("select 'good plan'\nGO\nselect 'bad plan'\nGO\nselect 'odd plan'\nGO\n-- named\nselect 3\nGO");
        await Until(() => !console.IsRunning, "the plans");
        console.Results.Count(r => r.Plan is not null).ShouldBe(1);
        var titles = string.Join(" / ", console.Output.Concat(console.Results.Select(r => r.Title + ":" + string.Join(",", r.Columns.Select(c => c.Name)))));
        console.Results.Count(r => r.Plan == null && r.Columns is [{ Name: QueryConsoleViewModel.ShowplanColumn }]).ShouldBe(2, titles);
        console.Results.ShouldContain(r => r.Title == "named");

        // Discarded: counted, not kept.
        console.DiscardResults = true;
        var kept = console.Results.Count;
        await console.ExecuteAsync("select 4;");
        await Until(() => !console.IsRunning, "the discarded run");
        console.Output.ShouldContain(Loc.Instance.Format("Console.Discarded", 2));
        console.DiscardResults = false;

        // As text, and into a file, nobody listening.
        console.ResultsAsText = true;
        await console.ExecuteAsync("select 5;");
        await Until(() => !console.IsRunning, "the text run");
        console.ResultsAsText = false;
        var file = Path.Combine(h.Root, "out.csv");
        console.SaveFile = (_, _) => Task.FromResult<string?>(file);
        console.Text = "select 6;";
        await console.RunToFileAsync();
        await Until(() => !console.IsRunning, "the run to file");
        File.Exists(file).ShouldBeTrue();
        await h.Services.Connections.DisconnectAllAsync();
    }

    [AvaloniaFact]
    public async Task Mysql_rows_asked_for_vertically_print_in_the_output_and_sql_mode_is_read_after_a_change()
    {
        var driver = new ScriptedSqlServerDriver("mysql", Dude.Drivers.MySql.MySqlDialect.Instance, "MySQL", new Version(8, 4))
            .Answer("@@SESSION.sql_mode", One, ["ANSI_QUOTES"])
            .Answer("select", ["n", "m"], [1, 2]);
        using var h = new Harness(s => s.Drivers.Register(driver));
        foreach (var heard in new[] { false, true })
        {
            var console = new QueryConsoleViewModel(h.Services, driver.Source(h, "shop"));
            var outputs = 0;
            if (heard)
            {
                console.OutputRequested += (_, _) => outputs++;
            }

            await console.ExecuteAsync("select 1\\G");
            await Until(() => !console.IsRunning, "the vertical run");
            console.Output.ShouldContain(o => o.Contains("1. row", StringComparison.Ordinal));
            (outputs > 0).ShouldBe(heard);
            await console.ExecuteAsync("SET sql_mode = 'ANSI_QUOTES'");
            await Until(() => !console.IsRunning, "the sql_mode change");
            driver.Executed.ShouldContain("SELECT @@SESSION.sql_mode");
        }

        await h.Services.Connections.DisconnectAllAsync();
    }

    [AvaloniaFact]
    public async Task Sql_server_options_are_sent_when_they_change_refused_ones_said_and_parse_only_reports_either_way()
    {
        var driver = new ScriptedSqlServerDriver()
            .Refuse("SET NOEXEC OFF", "NOEXEC cannot be switched off here.")
            .Affects("SET NOCOUNT", 0)
            .Refuse("broken", "Incorrect syntax near 'broken'.")
            .Answer("SELECT @@SPID", One, [51])
            .Answer("dm_exec_query_profiles", ["node", "operator", "rows", "estimate", "elapsed"], [0, "Scan", 5L, 10L, 3L], [1, "Sort", 1L, 0L, 1L]);
        using var h = new Harness(s => s.Drivers.Register(driver));
        foreach (var heard in new[] { false, true })
        {
            var console = new QueryConsoleViewModel(h.Services, driver.Source(h));
            if (heard)
            {
                console.OutputRequested += (_, _) => { };
            }

            // The defaults: nothing to send.
            await console.ExecuteAsync("select 1");
            await Until(() => !console.IsRunning, "the first run");

            // Changed options go once to the same session; plans and NOEXEC for the run only, the refused OFF said.
            console.SetNoCount = true;
            console.IncludeActualPlan = true;
            console.SetNoExec = true;
            await console.ExecuteAsync("select 2");
            await Until(() => !console.IsRunning, "the run with options");
            console.Output.ShouldContain("NOEXEC cannot be switched off here.");
            var sent = driver.Executed.Count(s => s.Contains("SET NOCOUNT ON", StringComparison.Ordinal));
            console.IncludeActualPlan = false;
            console.SetNoExec = false;
            await console.ExecuteAsync("select 3");
            await Until(() => !console.IsRunning, "the run with the same options");
            driver.Executed.Count(s => s.Contains("SET NOCOUNT ON", StringComparison.Ordinal)).ShouldBe(sent);

            // Live statistics read while the run lasts.
            QueryConsoleViewModel.LiveStatisticsInterval = TimeSpan.FromMilliseconds(1);
            console.LiveStatistics = true;
            await console.ExecuteAsync("select 4;\nselect 5;\nselect 6;");
            await Until(() => !console.IsRunning, "the run with live statistics");
            console.LiveStatistics = false;

            // Parse only: fine, then failing.
            console.Text = "select 7";
            await console.ParseAsync();
            console.Output.Last().ShouldBe(T("Console.ParseOk"));
            console.Text = "broken";
            await console.ParseAsync();
            console.Output.Last().ShouldBe(T("Console.ParseFailed"));
            await h.Services.Connections.DisconnectAllAsync();
        }

        QueryConsoleViewModel.LiveStatisticsInterval = TimeSpan.FromMilliseconds(400);
    }

    [AvaloniaFact]
    public async Task Live_statistics_still_being_read_when_the_run_ends_are_given_up()
    {
        var statementMayEnd = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var driver = new ScriptedSqlServerDriver().Hang("dm_exec_query_profiles").Gate("select 1", statementMayEnd.Task).Answer("SELECT @@SPID", One, [51]);
        using var h = new Harness(s => s.Drivers.Register(driver));
        var console = new QueryConsoleViewModel(h.Services, driver.Source(h)) { LiveStatistics = true };
        var run = console.ExecuteAsync("select 1");
        await Until(() => driver.Executed.Any(s => s.Contains("dm_exec_query_profiles", StringComparison.Ordinal)), "the live statistics being read");
        statementMayEnd.SetResult(); // the run ends while its statistics are still being read
        await run;
        await Until(() => !console.IsRunning, "the run's end");
        var summary = Loc.Instance.Format("Console.Summary", 1, 0, 0, 0);
        var counts = summary[..summary.LastIndexOf(',')]; // ended well, the time aside
        console.Output.ShouldContain(o => o.StartsWith(counts, StringComparison.Ordinal), string.Join(" / ", console.Output));
        await h.Services.Connections.DisconnectAllAsync();
    }

    [AvaloniaFact]
    public async Task Shortcut_arguments_suggestion_case_intellisense_and_connect_without_a_server()
    {
        var tsql = Dude.Sdk.Dialects.TSqlDialect.Instance;
        QueryConsoleViewModel.ShortcutSql("EXEC sp_help;", "  ", tsql).ShouldBe("EXEC sp_help;");
        QueryConsoleViewModel.ShortcutSql("EXEC sp_help;", "dbo.t_1", tsql).ShouldBe("EXEC sp_help 'dbo.t_1'");
        QueryConsoleViewModel.ShortcutSql("EXEC sp_help", "[a_b].\"c\".`d`$#@x", tsql).ShouldStartWith("EXEC sp_help '");
        QueryConsoleViewModel.ShortcutSql("EXEC sp_help", "a.b c", tsql).ShouldBe("EXEC sp_help a.b c");
        foreach (var other in "!%&'()*+,-/:;<=>?\\^{|}~")
        {
            QueryConsoleViewModel.ShortcutSql("EXEC sp_help", $"a.b{other}", tsql).ShouldBe($"EXEC sp_help a.b{other}"); // not a name: as it is
        }

        QueryConsoleViewModel.ShortcutSql("EXEC sp_help", "plain", tsql).ShouldBe("EXEC sp_help plain");

        var driver = new ScriptedSqlServerDriver();
        using var h = new Harness(s => s.Drivers.Register(driver));
        var console = new QueryConsoleViewModel(h.Services, driver.Source(h)) { Text = "sel", Caret = 3 };
        h.Services.Settings.Current.Editor.SuggestionCase = Dude.Sql.Formatting.WordCase.Upper;
        console.Complete().Items.ShouldContain(i => i.Label == "SELECT");
        h.Services.Settings.Current.Editor.SuggestionCase = Dude.Sql.Formatting.WordCase.Lower;
        console.Complete().Items.ShouldContain(i => i.Label == "select");

        // IntelliSense from a server that cannot describe itself, nobody listening.
        await console.RefreshIntelliSenseAsync();
        console.Output.Last().ShouldBe(T("Console.IntelliSenseRefreshed"));
        var asked = 0;
        console.OutputRequested += (_, _) => asked++;
        await console.RefreshIntelliSenseAsync();
        asked.ShouldBe(1);

        // :connect without a server name connects nowhere.
        console.SqlCmdMode = true;
        await console.ExecuteAsync(":connect\nselect 1");
        await Until(() => !console.IsRunning, "the run");
        await console.ExecuteAsync(":connect other\nselect 1");
        await Until(() => !console.IsRunning, "the run on another server");
        await h.Services.Connections.DisconnectAllAsync();
    }

    /// <summary>A console on the scripted server with one editable result whose name was changed.</summary>
    private static (QueryConsoleViewModel Console, ResultTabViewModel Result) Edited(Harness h, DataSource source)
    {
        var console = new QueryConsoleViewModel(h.Services, source);
        var result = new ResultTabViewModel("people",
        [
            Column(0, "id", "int") with { IsKey = true, Source = new ColumnSource("dbo", "people", "id") },
            Column(1, "name") with { Source = new ColumnSource("dbo", "people", "name") },
        ], "select id, name from dbo.people");
        result.Rows.Add([1, "Ann"]);
        result.Rows.Add([2, "Bob"]);
        result.MakeEditable().ShouldBeTrue();
        result.Buffer!.SetValue(result.Buffer.Rows[0], 1, "Bea");
        console.Results.Add(result);
        console.SelectedResult = result;
        return (console, result);
    }

    [AvaloniaFact]
    public async Task Grid_changes_are_refused_read_only_confirmed_and_report_rows_gone_too_many_or_the_error()
    {
        var driver = new ScriptedSqlServerDriver();
        using var h = new Harness(s => s.Drivers.Register(driver));

        // Read-only: refused; unreachable: said.
        var (readOnly, _) = Edited(h, driver.Source(h) with { Id = Guid.NewGuid(), SafeMode = SafeModeLevel.ReadOnly });
        await readOnly.SubmitResultAsync();
        readOnly.Output.Last().ShouldBe(T("Table.ReadOnlySource"));
        var (nowhere, _) = Edited(h, Unreachable(h) with { SafeMode = SafeModeLevel.Off });
        await nowhere.SubmitResultAsync();
        nowhere.Output.ShouldHaveSingleItem();

        // Confirmed changes declined; a destructive one (a delete) accepted.
        var (confirm, _) = Edited(h, driver.Source(h) with { Id = Guid.NewGuid(), SafeMode = SafeModeLevel.ConfirmChanges });
        var declined = confirm.SubmitResultAsync();
        await Answer(confirm, null);
        await declined;
        confirm.Output.Last().ShouldBe(T("Console.NotSubmitted"));
        driver.Affects("DELETE", 1);
        var (destructive, deleting) = Edited(h, driver.Source(h) with { Id = Guid.NewGuid(), SafeMode = SafeModeLevel.ConfirmDestructive });
        deleting.Buffer!.RevertAll();
        deleting.Buffer.Delete([deleting.Buffer.Rows[1]]);
        var accepted = destructive.SubmitResultAsync();
        await Answer(destructive, "yes");
        await accepted;
        destructive.Output.Last().ShouldBe(string.Format(CultureInfo.CurrentCulture, T("Table.Submitted"), 1));

        // Off: in a transaction, the row gone, too many rows, the server's error.
        var source = driver.Source(h) with { Id = Guid.NewGuid(), SafeMode = SafeModeLevel.Off };
        driver.Affects("UPDATE", 1);
        driver.Transaction = TransactionStatus.Active;
        var (pending, _) = Edited(h, source);
        await pending.SubmitResultAsync();
        pending.Output.Last().ShouldBe(string.Format(CultureInfo.CurrentCulture, T("Table.SubmittedPending"), 1));
        driver.Transaction = TransactionStatus.Idle;
        foreach (var (affected, key) in new[] { (0L, "Table.RowGone"), (2L, "Table.TooManyRows") })
        {
            driver.Affects("UPDATE", affected);
            var (failing, _) = Edited(h, source);
            await failing.SubmitResultAsync();
            failing.Output.Last().ShouldStartWith(T(key).Split("{0}")[0]);
        }

        var refusing = new ScriptedSqlServerDriver().Refuse("UPDATE", "The table is locked.");
        using var h2 = new Harness(s => s.Drivers.Register(refusing));
        var (refused, _) = Edited(h2, refusing.Source(h2) with { SafeMode = SafeModeLevel.Off });
        await refused.SubmitResultAsync();
        refused.Output.Last().ShouldContain("The table is locked.");
        await h.Services.Connections.DisconnectAllAsync();
        await h2.Services.Connections.DisconnectAllAsync();
    }

    [AvaloniaFact]
    public async Task Runs_on_several_data_sources_report_errors_unreachable_ones_stops_and_cancellation()
    {
        var driver = new ScriptedSqlServerDriver().Refuse("broken", "Invalid object name 'broken'.").Hang("WAITFOR").Answer("select", ["n"], [1]);
        using var h = new Harness(s => s.Drivers.Register(driver));
        var reachable = driver.Source(h);
        Unreachable(h, "Down");
        var console = new QueryConsoleViewModel(h.Services, reachable) { Text = "select 1;\nbroken;" };

        // No target, or nothing to run: nothing happens.
        await console.RunOnTargetsAsync();
        console.ShowTargets = true;
        foreach (var target in console.Targets)
        {
            target.IsChecked = true;
        }

        // The panel closed and opened again (with a data source added meanwhile) keeps the checked ones.
        console.ShowTargets = false;
        Unreachable(h, "Added");
        console.ShowTargets = true;
        console.Targets.Where(t => t.IsChecked).Select(t => t.Source.Name).ShouldBe(["Down", "Scripted"]);
        console.Targets.Single(t => t.Source.Name == "Added").IsChecked = true;
        console.ShowTargets = false;
        console.ShowTargets = true;
        console.Targets.Count(t => t.IsChecked).ShouldBe(3);
        console.Targets.Single(t => t.Source.Name == "Added").IsChecked = false;

        console.Text = "  ";
        await console.RunOnTargetsAsync();
        console.Output.ShouldBeEmpty();

        // Both: the statement error, the stopped run and the unreachable one, nobody listening.
        console.Text = "select 1;\nbroken;\nselect 2;";
        console.OnError = Core.Execution.ErrorPolicy.Stop;
        await console.RunOnTargetsAsync();
        console.Output.ShouldContain("Scripted: Invalid object name 'broken'.");
        console.Output.ShouldContain(o => o.StartsWith("Down: ", StringComparison.Ordinal));

        // A group console cancels the runs of its targets.
        console.Group = [reachable];
        console.Targets.First(t => t.Source.Name == "Down").IsChecked = false;
        console.Text = "WAITFOR DELAY '01:00';";
        var running = console.RunOnTargetsAsync();
        await Until(() => driver.Executed.Contains("WAITFOR DELAY '01:00';"), "the waiting statement");
        await console.CancelAsync();
        await running;
        console.Output.ShouldContain(T("Console.Cancelled"));

        // A group console's own runs, nobody listening, then heard.
        await console.ExecuteAsync("select 1");
        await Until(() => !console.IsRunning, "the group's run");
        console.Output.Last().ShouldStartWith(Loc.Instance.Format("Console.GroupDone", 1, 1, 0).Split(' ')[0]);
        console.Results.ShouldHaveSingleItem().Rows.ShouldHaveSingleItem();
        var heard = 0;
        console.OutputRequested += (_, _) => heard++;
        await console.ExecuteAsync("select 1");
        await Until(() => !console.IsRunning, "the group's heard run");
        heard.ShouldBeGreaterThan(0);

        // Cancelling a group console with nothing running, then while a slow connection is being made.
        await console.CancelAsync();
        console.Group = [];
        driver.OpenDelay = TimeSpan.FromSeconds(30);
        var slow = new QueryConsoleViewModel(h.Services, reachable with { Id = Guid.NewGuid() });
        var connecting = slow.ExecuteAsync("select 1");
        await Task.Delay(100, TestContext.Current.CancellationToken);
        await slow.CancelAsync();
        await connecting;
        await Until(() => !slow.IsRunning, "the cancelled connection");
        driver.OpenDelay = TimeSpan.Zero;

        // A console that never ran: parameters asked without earlier answers, an error asked about.
        var fresh = new QueryConsoleViewModel(h.Services, reachable with { Id = Guid.NewGuid() }) { Text = "select :x;\nbroken;", ColonParameters = true, OnError = Core.Execution.ErrorPolicy.Ask };
        fresh.ShowTargets = true;
        foreach (var target in fresh.Targets)
        {
            target.IsChecked = target.Source.Id == reachable.Id;
        }

        var several = fresh.RunOnTargetsAsync();
        await Answer(fresh, "yes", q => q.Fields[0].Value = "1");
        await Answer(fresh, null);
        await several;
        await h.Services.Connections.DisconnectAllAsync();
    }

    [AvaloniaFact]
    public async Task Psql_gets_the_socket_or_host_the_user_database_and_password_and_is_stopped_by_cancel()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux() || OperatingSystem.IsMacOS(), "the stand-in psql is a shell script");
        using var h = new Harness();
        var psql = Path.Combine(h.Root, "psql.sh");
        await File.WriteAllTextAsync(psql, "#!/bin/sh\necho \"host=$PGHOST user=$PGUSER db=$PGDATABASE pw=$PGPASSWORD\"\nif [ \"$PGUSER\" = slow ]; then sleep 30; fi\n", TestContext.Current.CancellationToken);
#pragma warning disable CA1416 // skipped on Windows above
        File.SetUnixFileMode(psql, UnixFileMode.UserRead | UnixFileMode.UserExecute);
#pragma warning restore CA1416
        h.Services.Settings.Current.Explorer.PsqlPath = psql;
        var sources = new[]
        {
            new DataSource { Name = "Socket", DriverId = "postgresql", Transport = Dude.Sdk.Connections.Transport.Socket, SocketPath = "/run/pg", User = "u", Database = "d" },
            new DataSource { Name = "NoPath", DriverId = "postgresql", Transport = Dude.Sdk.Connections.Transport.Socket, Host = "h1" },
            new DataSource { Name = "EmptyPath", DriverId = "postgresql", Transport = Dude.Sdk.Connections.Transport.Socket, SocketPath = string.Empty, Host = "h2" },
            new DataSource { Name = "Tcp", DriverId = "postgresql", Host = "h3", User = "u3" },
        };
        foreach (var source in sources.Select(h.Services.DataSources.Save))
        {
            h.Services.SessionSecrets.Set(source.SecretKey, "pw-" + source.Name);
            var console = new QueryConsoleViewModel(h.Services, source) { Text = "select 1" };
            await console.RunWithClientAsync();
            console.Output.ShouldContain(o => o.StartsWith("host=", StringComparison.Ordinal) && o.Contains("pw=pw-" + source.Name, StringComparison.Ordinal));
        }

        // A client that does not end is stopped by Cancel.
        var slow = new QueryConsoleViewModel(h.Services, h.Services.DataSources.Save(new DataSource { Name = "Slow", DriverId = "postgresql", Host = "h", User = "slow" })) { Text = "select 1" };
        var running = slow.RunWithClientAsync();
        await Until(() => slow.Output.Any(o => o.StartsWith("host=", StringComparison.Ordinal)), "the client's first line");
        await slow.CancelAsync();
        await running;
        slow.IsRunning.ShouldBeFalse();
    }

    private static ScriptedSqlServerDriver Mysql() => new("mysql", Dude.Drivers.MySql.MySqlDialect.Instance, "MySQL", new Version(8, 4));

    [AvaloniaFact]
    public async Task Snippets_of_mine_and_shared_ones_are_added_saved_shared_and_deleted_and_server_failures_are_said()
    {
        string[] snippetColumns = ["id", "name", "description", "body", "dialect"];
        var driver = Mysql()
            .Answer("information_schema.TABLES", One, ["1"])
            .Answer("ORDER BY name, id", snippetColumns, ["4", "team", "shared", "select 4", ""]);
        using var h = new Harness(s => s.Drivers.Register(driver));
        h.Services.Settings.Current.Templates.Add(new Dude.Sql.Editing.SqlTemplate("mine", "elsewhere", "select 0") { Dialect = "postgresql" });
        h.Services.Settings.Current.Templates.Add(new Dude.Sql.Editing.SqlTemplate("other", "kept", "select -1") { Dialect = "sqlserver" });
        var console = new QueryConsoleViewModel(h.Services, driver.Source(h, "shop"));
        console.ShowSnippets = true;
        await Until(() => console.Snippets.Any(s => s.Origin == SnippetOrigin.Shared), "the shared snippets");
        console.Templates.ShouldContain(t => t.Name == "team", "shared snippets complete as templates too");

        // Adding: nothing written, nobody to ask, no name, a blank name; then from the selection, then the same name again.
        console.Text = "  ";
        await console.AddSnippetAsync();
        console.Text = "select 1;\nselect 2;";
        await console.AddSnippetAsync();
        console.AskText = (_, _) => Task.FromResult<string?>(null);
        await console.AddSnippetAsync();
        console.AskText = (_, _) => Task.FromResult<string?>("  ");
        await console.AddSnippetAsync();
        console.Snippets.ShouldNotContain(s => s.Origin == SnippetOrigin.Mine && s.Name == "mine");
        console.AskText = (_, _) => Task.FromResult<string?>("mine");
        (console.SelectionStart, console.SelectionLength) = (0, 8);
        await console.AddSnippetAsync();
        (console.SelectionStart, console.SelectionLength) = (0, 0);
        await console.AddSnippetAsync();
        h.Services.Settings.Current.Templates.Count(t => t.Name == "mine").ShouldBe(2, "the other dialect's stays");
        h.Services.Settings.Current.Templates.ShouldContain(t => t.Name == "other", "another name stays");
        console.SelectedSnippet!.Template.Body.ShouldBe("select 1;\nselect 2;");

        // Saving: nothing chosen, a built-in one, a blank name; then mine renamed and the shared one changed.
        console.SelectedSnippet = null;
        await console.SaveSnippetAsync();
        await console.ShareSnippetAsync();
        await console.DeleteSnippetAsync();
        console.SelectedSnippet = console.Snippets.First(s => s.Origin == SnippetOrigin.BuiltIn);
        await console.SaveSnippetAsync();
        await console.DeleteSnippetAsync();
        await console.ShareSnippetAsync();
        console.SelectedSnippet = console.Snippets.First(s => s.Origin == SnippetOrigin.Mine && s.Name == "mine");
        console.SnippetName = "  ";
        await console.SaveSnippetAsync();
        console.SnippetName = "mine2";
        await console.SaveSnippetAsync();
        console.SelectedSnippet!.Name.ShouldBe("mine2");
        console.SelectedSnippet = console.Snippets.First(s => s.Origin == SnippetOrigin.Shared);
        console.SnippetName = "team2";
        await console.SaveSnippetAsync();
        driver.Executed.ShouldContain(s => s.StartsWith("UPDATE", StringComparison.Ordinal) && s.Contains("team2", StringComparison.Ordinal));

        // Shared: mine shared, then the server refuses; the shared one deleted; mine deleted.
        console.SelectedSnippet = console.Snippets.First(s => s.Origin == SnippetOrigin.Mine && s.Name == "mine2");
        await console.ShareSnippetAsync();
        console.SnippetStatus.ShouldBe(Loc.Instance.Format("Snippets.Shared", "mine2"));
        var refusing = Mysql().Refuse("INSERT INTO", "INSERT command denied").Refuse("DELETE FROM", "DELETE command denied")
            .Answer("information_schema.TABLES", One, ["0"]);
        using var h2 = new Harness(s => s.Drivers.Register(refusing));
        h2.Services.Settings.Current.Templates.Add(new Dude.Sql.Editing.SqlTemplate("kept", "kept", "select 9") { Dialect = "mysql" });
        var other = new QueryConsoleViewModel(h2.Services, refusing.Source(h2, "shop"));
        await other.RefreshSnippetsAsync();
        other.SelectedSnippet = other.Snippets.First(s => s.Name == "kept");
        await other.ShareSnippetAsync();
        other.SnippetStatus.ShouldBe(Loc.Instance.Format("Snippets.Failed", "INSERT command denied"));
        console.SelectedSnippet = console.Snippets.First(s => s.Origin == SnippetOrigin.Shared);
        await console.DeleteSnippetAsync();
        driver.Executed.ShouldContain(s => s.StartsWith("DELETE FROM", StringComparison.Ordinal));
        console.SelectedSnippet = console.Snippets.First(s => s.Origin == SnippetOrigin.Mine && s.Name == "mine2");
        await console.DeleteSnippetAsync();
        console.Snippets.ShouldNotContain(s => s.Name == "mine2");

        // A server that cannot be reached: the list says so.
        using var h3 = new Harness();
        var unreachable = new QueryConsoleViewModel(h3.Services, Unreachable(h3, "Down", "mysql"));
        await unreachable.RefreshSnippetsAsync();
        unreachable.SnippetStatus.ShouldNotBeNull().ShouldStartWith(Loc.Instance.Format("Snippets.Failed", string.Empty));
        await h.Services.Connections.DisconnectAllAsync();
        await h2.Services.Connections.DisconnectAllAsync();
    }

    [AvaloniaFact]
    public async Task Server_help_needs_a_mysql_server_and_answers_only_the_latest_question()
    {
        using (var plain = new Harness())
        {
            var console = new QueryConsoleViewModel(plain.Services, Unreachable(plain));
            await console.ShowHelpTopicAsync("select");
            console.HelpStatus.ShouldBe(T("Help.NotAvailable"));
        }

        var driver = Mysql()
            .Answer("HELP 'select'", ["name", "description", "example"], ["SELECT", "Reads rows.", "SELECT 1;"])
            .Refuse("HELP 'boom'", "no help here")
            .Answer("HELP 'insert'", ["name", "description", "example"], ["INSERT", "Adds rows.", "INSERT t VALUES (1);"]);
        using var h = new Harness(s => s.Drivers.Register(driver));
        var mysql = new QueryConsoleViewModel(h.Services, driver.Source(h, "shop"));

        // Two questions at once: only the second one's answer is shown.
        var first = mysql.ShowHelpTopicAsync("select");
        var second = mysql.ShowHelpTopicAsync("insert");
        await first;
        await second;
        mysql.HelpPage!.Topic.ShouldBe("INSERT");

        // A question that fails: said, unless another one was asked meanwhile.
        await mysql.ShowHelpTopicAsync("boom");
        mysql.HelpStatus.ShouldBe(Loc.Instance.Format("Help.Failed", "no help here"));
        var failing = mysql.ShowHelpTopicAsync("boom");
        var after = mysql.ShowHelpTopicAsync("select");
        await failing;
        await after;
        mysql.HelpPage!.Topic.ShouldBe("SELECT");

        // Nothing found; then found once the console knows its server's product.
        await mysql.ShowHelpTopicAsync("nothing");
        mysql.HelpStatus.ShouldBe(Loc.Instance.Format("Help.NothingFound", "nothing"));
        await mysql.ExecuteAsync("select 1");
        await Until(() => !mysql.IsRunning, "the run");
        await mysql.ShowHelpTopicAsync("select");
        mysql.HelpStatus.ShouldNotBeNull();
        await h.Services.Connections.DisconnectAllAsync();
    }

    [AvaloniaFact]
    public async Task A_cancelled_run_that_goes_on_is_ended_from_another_session_when_the_server_can_say()
    {
        var driver = new ScriptedSqlServerDriver().Hang("WAITFOR");
        using var h = new Harness(s => s.Drivers.Register(driver));
        h.Services.Settings.Current.Execution.KillAfterCancelSeconds = 1;
        // One session shared by the tab and the inspections: nothing to end it from; then the server refuses; then it ends it.
        foreach (var (heard, shared, terminates, key) in new[] { (false, true, true, "Console.SessionNotEnded"), (true, false, false, "Console.SessionNotEnded"), (false, false, true, "Console.SessionEnded"), (false, false, true, "") })
        {
            driver.Terminates = terminates;
            var source = driver.Source(h);
            var console = new QueryConsoleViewModel(h.Services, shared ? source with { SessionMode = SessionMode.Shared } : source);
            if (heard)
            {
                console.OutputRequested += (_, _) => { };
            }

            var running = console.ExecuteAsync("WAITFOR DELAY '01:00'");
            await Until(() => driver.Executed.Contains("WAITFOR DELAY '01:00'"), "the waiting statement");
            if (key.Length == 0)
            {
                // The server cannot be reached for a second session: said.
                driver.FailOpens = true;
                await console.CancelAsync();
                await Until(() => console.Output.Any(o => o.Contains("refuses new connections", StringComparison.Ordinal)), "the failed second session");
                driver.FailOpens = false;
            }
            else
            {
                await console.CancelAsync();
                await Until(() => console.Output.Contains(Loc.Instance.Format(key, "51")), "the stalled session's outcome");
            }

            driver.Release();
            await running;
            await Until(() => !console.IsRunning, "the run's end");
            await console.CancelAsync(); // nothing running: nothing to end
            driver.Executed.Clear();
        }

        // A run that ends soon after Cancel is not ended from another session (a wait long enough for a slow machine).
        h.Services.Settings.Current.Execution.KillAfterCancelSeconds = 4;
        var last = new QueryConsoleViewModel(h.Services, driver.Source(h));
        var quick = last.ExecuteAsync("WAITFOR DELAY '00:01'");
        await Until(() => driver.Executed.Contains("WAITFOR DELAY '00:01'"), "the short statement");
        await last.CancelAsync();
        driver.Release();
        await quick;
        await Until(() => !last.IsRunning, "the short run's end");
        var said = last.Output.Count;
        await Task.Delay(4500, TestContext.Current.CancellationToken);
        last.Output.Skip(said).ShouldNotContain(o => o.Contains("51", StringComparison.Ordinal));
        await h.Services.Connections.DisconnectAllAsync();
    }
}

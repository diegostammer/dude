using Dude.Core.Connections;
using Dude.Core.Execution;
using Dude.Core.History;
using Dude.Core.Settings;
using Dude.Sdk.Dialects;
using Dude.Sql.Formatting;
using Dude.Sql.Scripts;

namespace Dude.Core.Tests;

/// <summary>Script commands, batches and the audit trail of console runs, and the console settings.</summary>
public class ConsoleExecutionTests : IDisposable
{
    private readonly TempDir _dir = new();
    private static readonly SqlDialect Dialect = new() { Name = "test", IdentifierCase = IdentifierCase.Lower, Keywords = SqlDialect.Words("select from where delete update insert into set drop table truncate alter create with values") };

    public void Dispose() => _dir.Dispose();

    private static async Task<List<ScriptEvent>> Run(ScriptRunner runner, string script, RunOptions? options = null)
    {
        var events = new List<ScriptEvent>();
        await foreach (var e in runner.RunAsync(script, options ?? new RunOptions(), new ScriptedHost(), TestContext.Current.CancellationToken))
        {
            events.Add(e);
        }

        return events;
    }

    [Fact]
    [Feature("EXEC-0103")]
    public async Task Run_executes_a_file_with_variables_and_cd_sets_the_folder()
    {
        Directory.CreateDirectory(_dir.Combine("lib"));
        File.WriteAllText(_dir.Combine("lib", "report.sql"), "SELECT '${region}', ${top};");
        var session = new FakeSession();
        var runner = new ScriptRunner(session, Dialect);
        var events = await Run(runner, """
            @cd lib
            @run report.sql region='North East' top=5
            @run "report.sql" region=West
            @cd nowhere
            SELECT 'after';
            """, new RunOptions { BaseDirectory = _dir.Path, OnError = ErrorPolicy.Continue });
        session.Executed.Select(e => e.Sql).ShouldBe(["SELECT 'North East', 5", "SELECT 'West', 5", "SELECT 'after'"]);
        events.OfType<ScriptMessage>().Select(m => m.Text).ShouldBe(
        [
            $"Folder: {_dir.Combine("lib")}",
            $"Including {_dir.Combine("lib", "report.sql")} (1 statements).",
            $"Including {_dir.Combine("lib", "report.sql")} (1 statements).",
            $"@cd: {_dir.Combine("lib", "nowhere")} not found.",
        ]);

        // Without a file, or with a missing one, @run stops the script (unless errors continue).
        var empty = await Run(new ScriptRunner(new FakeSession(), Dialect), "@run\nSELECT 1;");
        empty.OfType<ScriptMessage>().Single().Text.ShouldBe("@run: no file given.");
        empty.OfType<ScriptFinished>().Single().Stopped.ShouldBeTrue();
        (await Run(new ScriptRunner(new FakeSession(), Dialect), "@run  \nSELECT 1;", new RunOptions { OnError = ErrorPolicy.Continue }))
            .OfType<ScriptFinished>().Single().Stopped.ShouldBeFalse();
        var missing = await Run(new ScriptRunner(new FakeSession(), Dialect), "@run gone.sql", new RunOptions { BaseDirectory = _dir.Path });
        missing.OfType<ScriptMessage>().Single().Text.ShouldBe($"@run: {_dir.Combine("gone.sql")} not found.");
        (await Run(new ScriptRunner(new FakeSession(), Dialect), "@cd gone\nSELECT 1;", new RunOptions { BaseDirectory = _dir.Path }))
            .OfType<ScriptFinished>().Single().Stopped.ShouldBeTrue();
    }

    [Fact]
    [Feature("EXEC-0119")]
    public async Task A_single_batch_sends_the_whole_script_in_one_request()
    {
        var session = new FakeSession();
        var events = await Run(new ScriptRunner(session, Dialect), "  SELECT 1; SELECT 2;\n@echo not a command here\n", new RunOptions { SingleBatch = true });
        session.Executed.ShouldHaveSingleItem().Sql.ShouldBe("SELECT 1; SELECT 2;\n@echo not a command here");
        var started = events.OfType<StatementStarted>().Single();
        (started.Statement.Start, started.Statement.End).ShouldBe((2, 46));
    }

    [Fact]
    [Feature("ADMN-0034")]
    public async Task Successful_changes_are_written_to_the_audit_log()
    {
        using var history = new QueryHistory(_dir.Combine("h.db"));
        var session = new FakeSession { Respond = sql => sql.Contains("missing", StringComparison.Ordinal) ? FakeSession.Fails("no table") : FakeSession.Changed(1) };
        var runner = new ScriptRunner(session, Dialect, history: history, source: new DataSource { Name = "shop" });
        await Run(runner, "SELECT 1; UPDATE t SET a = 1 WHERE id = 2; CREATE TABLE x (a int); DELETE FROM missing WHERE a = 1;", new RunOptions { Actor = "ann", OnError = ErrorPolicy.Continue });
        var audit = history.AuditLog();
        audit.Select(a => (a.Actor, a.Action, a.Target, a.Details)).ShouldBe(
        [
            ("ann", "dml", "shop", "UPDATE t SET a = 1 WHERE id = 2"),
            ("ann", "ddl", "shop", "CREATE TABLE x (a int)"),
        ]);
        history.VerifyAuditLog().ShouldBeNull();
        (await Run(runner, "DELETE FROM t;", new RunOptions { SafeMode = SafeModeLevel.ReadOnly })).OfType<StatementFinished>().Single().Statement!.Text.ShouldBe("DELETE FROM t");

        // Without a data source the database names the target; the default actor is the signed-in user.
        await Run(new ScriptRunner(new FakeSession { Respond = _ => FakeSession.Changed(1) }, Dialect, history: history), "UPDATE t SET a = 2 WHERE id = 1;");
        var last = history.AuditLog()[^1];
        (last.Actor, last.Target).ShouldBe((Environment.UserName, "shop"));
        new RunOptions().SingleBatch.ShouldBeFalse();
        history.Dispose();
        history.Search().ShouldBeEmpty();
    }

    [Fact]
    public void Console_settings_have_sensible_defaults_and_round_trip()
    {
        var s = new AppSettings();
        s.Editor.DangerWarnings.ShouldBeTrue();
        s.Editor.AutoCloseBrackets.ShouldBeTrue();
        s.Editor.HighlightOccurrences.ShouldBeTrue();
        s.Editor.SplitStringsOnEnter.ShouldBeTrue();
        s.Editor.CloseBlocksOnEnter.ShouldBeTrue();
        s.Editor.KeywordCaseOnEnter.ShouldBeFalse();
        s.Editor.StripCodeOnPaste.ShouldBeTrue();
        s.Editor.ShowWhitespace.ShouldBeFalse();
        s.Editor.ColumnGuide.ShouldBe(0);
        s.Editor.TabInsertsSpaces.ShouldBeTrue();
        s.Editor.TabSize.ShouldBe(4);
        s.Editor.BlockComments.ShouldBeFalse();
        s.Editor.ConsoleTitle.ShouldBe("{datasource}");
        s.Execution.MaxRows.ShouldBe(500);
        s.Execution.TimeoutSeconds.ShouldBe(0);
        s.Execution.OnError.ShouldBe(ErrorPolicy.Ask);
        s.Execution.CommitMode.ShouldBe(ScriptCommitMode.Session);
        s.Execution.Delimiter.ShouldBe(";");
        s.Execution.BatchSeparator.ShouldBeEmpty();
        s.Execution.CommandPrefix.ShouldBe("@");
        s.Execution.PsqlCommands.ShouldBeTrue();
        s.Execution.StripComments.ShouldBeFalse();
        s.Execution.CaretStatement.ShouldBe(CaretStatementMode.Delimiters);
        (s.Execution.QuestionMarkParameters, s.Execution.DollarParameters, s.Execution.ColonParameters, s.Execution.AtParameters, s.Execution.ParametersInStrings)
            .ShouldBe((true, true, true, false, false));
        s.Execution.SingleBatch.ShouldBeFalse();
        s.Execution.ShowSentSql.ShouldBeFalse();
        s.Execution.ClearOutput.ShouldBeFalse();
        s.Execution.NewResultTab.ShouldBeFalse();
        s.Execution.ActivateOutput.ShouldBe(OutputActivation.ErrorsAndNoResults);
        (s.Execution.MaxHistoryEntries, s.Execution.HistoryDoubleClick, s.Execution.NotifyAfterSeconds, s.Execution.KillAfterCancelSeconds).ShouldBe((10000, HistoryAction.Open, 20, 0));
        (s.Editor.CompletionOnTyping, s.Editor.ParameterInfoOnTyping, s.Editor.UnderlineErrors, s.Editor.SuggestionCase, s.Editor.IntelliSenseMaxKb, s.Editor.AskToSaveOnClose)
            .ShouldBe((false, true, true, WordCase.AsIs, 1024, false));
        (s.Editor.ShowLineNumbers, s.Editor.VirtualSpace, s.Editor.FastScrollMultiplier).ShouldBe((true, false, 5));
        new AppearanceSettings().SyntaxColorOverrides.ShouldBeEmpty();

        // The code style travels as JSON; its formatter options follow.
        var style = new CodeStyleSettings { AliasStyle = AliasStyle.WithoutAs, RemoveBrackets = true, BreakBeforeOn = false, AlignAliases = true };
        var copy = CodeStyleSettings.FromJson(style.ToJson());
        (copy.AliasStyle, copy.RemoveBrackets, copy.BreakBeforeOn, copy.AlignAliases).ShouldBe((AliasStyle.WithoutAs, true, false, true));
        style.ToJson().ShouldContain("\"aliasStyle\": \"WithoutAs\"");
        var options = copy.ToFormatOptions();
        (options.AliasStyle, options.Brackets, options.BreakBeforeOn, options.AlignAliases).ShouldBe((AliasStyle.WithoutAs, BracketStyle.Remove, false, true));
        new CodeStyleSettings().ToFormatOptions().Brackets.ShouldBe(BracketStyle.AsIs);
        Should.Throw<System.Text.Json.JsonException>(() => CodeStyleSettings.FromJson("null"));
        Should.Throw<System.Text.Json.JsonException>(() => CodeStyleSettings.FromJson("[1]"));
        s.CodeStyle.ToFormatOptions().ShouldBe(new FormatOptions());

        s.Execution.OnError = ErrorPolicy.Continue;
        s.Execution.CaretStatement = CaretStatementMode.BlankLines;
        s.Execution.ActivateOutput = OutputActivation.Never;
        s.CodeStyle.KeywordCase = WordCase.Lower;
        s.CodeStyle.IdentifierCase = WordCase.Upper;
        s.CodeStyle.IndentSize = 2;
        s.CodeStyle.UseTabs = true;
        s.CodeStyle.OneItemPerLine = false;
        s.CodeStyle.LeadingCommas = true;
        s.CodeStyle.BreakBeforeLogicalOperators = false;
        s.CodeStyle.BlankLineBetweenStatements = false;
        var json = SettingsStore.Serialize(s);
        json.ShouldContain("\"onError\": \"Continue\"");
        json.ShouldContain("\"keywordCase\": \"Lower\"");
        var back = SettingsStore.Deserialize(json);
        back.Execution.CaretStatement.ShouldBe(CaretStatementMode.BlankLines);
        back.Execution.ActivateOutput.ShouldBe(OutputActivation.Never);
        back.CodeStyle.ToFormatOptions().ShouldBe(new FormatOptions
        {
            KeywordCase = WordCase.Lower,
            IdentifierCase = WordCase.Upper,
            IndentSize = 2,
            UseTabs = true,
            OneItemPerLine = false,
            LeadingCommas = true,
            BreakBeforeLogicalOperators = false,
            BlankLineBetweenStatements = false,
        });
    }

    [Fact]
    [Feature("ADMN-0040", "ADMN-0153", "EXPL-0102")]
    public void Unlocks_masking_and_recent_scripts()
    {
        var clock = new ManualClock();
        var unlocks = new WriteUnlocks(clock);
        var reader = new DataSource { Name = "r", ReadOnly = true };
        var changed = new List<Guid>();
        unlocks.Changed += (_, id) => changed.Add(id);
        unlocks.Effective(reader).ShouldBe(SafeModeLevel.ReadOnly);
        unlocks.Lock(reader.Id);
        changed.ShouldBeEmpty();
        unlocks.Unlock(reader.Id, TimeSpan.FromMinutes(1));
        unlocks.UnlockedUntil(reader.Id).ShouldBe(DateTimeOffset.UnixEpoch.AddMinutes(1));
        unlocks.Effective(reader).ShouldBe(SafeModeLevel.ConfirmChanges);
        unlocks.Effective(new DataSource { Name = "w" }).ShouldBe(SafeModeLevel.Off);
        clock.Now += TimeSpan.FromMinutes(2);
        unlocks.UnlockedUntil(reader.Id).ShouldBeNull();
        unlocks.Effective(reader).ShouldBe(SafeModeLevel.ReadOnly);
        unlocks.Unlock(reader.Id, TimeSpan.FromMinutes(5));
        unlocks.Lock(reader.Id);
        unlocks.UnlockedUntil(reader.Id).ShouldBeNull();
        changed.Count.ShouldBe(3);
        Should.Throw<ArgumentNullException>(() => unlocks.Effective(null!));
        new WriteUnlocks().UnlockedUntil(Guid.NewGuid()).ShouldBeNull();
        var quiet = new WriteUnlocks();
        var other = Guid.NewGuid();
        quiet.Unlock(other, TimeSpan.FromMinutes(1));
        quiet.Lock(other);
        quiet.UnlockedUntil(other).ShouldBeNull();

        ColumnMasking.IsSensitive("user_PASSWORD_hash", ColumnMasking.DefaultPatterns).ShouldBeTrue();
        ColumnMasking.IsSensitive("name", ColumnMasking.DefaultPatterns).ShouldBeFalse();
        ColumnMasking.IsSensitive("name", " , ").ShouldBeFalse();

        var scripts = new RecentScripts(_dir.Combine("sub", "recent.json"));
        var id = Guid.NewGuid();
        scripts.Latest(id).ShouldBeNull();
        scripts.Remember(id, "  ");
        scripts.Remember(id, "SELECT 1");
        new RecentScripts(_dir.Combine("sub", "recent.json")).Latest(id).ShouldBe("SELECT 1");
        File.WriteAllText(_dir.Combine("broken.json"), "{ nope");
        new RecentScripts(_dir.Combine("broken.json")).Latest(id).ShouldBeNull();
        File.WriteAllText(_dir.Combine("null.json"), "null");
        new RecentScripts(_dir.Combine("null.json")).Latest(id).ShouldBeNull();

        var s = new AppSettings();
        (s.Execution.MaskSensitiveColumns, s.Execution.SensitiveColumns).ShouldBe((true, ColumnMasking.DefaultPatterns));
        (s.ColorAreas.EditorBorder, s.ColorAreas.EditorBackground, s.ColorAreas.Toolbar, s.ColorAreas.Results, s.ColorAreas.Tabs).ShouldBe((true, false, false, false, true));
    }

    [Fact]
    [Feature("ADMN-0020")]
    public async Task Restrictions_refuse_structure_changes_and_scripts()
    {
        var session = new FakeSession();
        var runner = new ScriptRunner(session, Dialect);
        var events = await Run(runner, "SELECT 1; CREATE TABLE t (a int);", new RunOptions { BlockStructureChanges = true, OnError = ErrorPolicy.Continue });
        session.Executed.Select(e => e.Sql).ShouldBe(["SELECT 1"]);
        events.OfType<StatementFinished>().Last().Error!.Text.ShouldBe("Structure changes are not allowed on this connection.");
        var scripts = await Run(runner, "SELECT 2; SELECT 3;", new RunOptions { BlockScripts = true });
        scripts.OfType<ScriptMessage>().Single().Text.ShouldStartWith("Scripts may not run");
        scripts.OfType<ScriptFinished>().Single().Blocked.ShouldBe(2);
        await Run(runner, "SELECT 4;", new RunOptions { BlockScripts = true });
        session.Executed.Last().Sql.ShouldBe("SELECT 4");
        var source = new DataSource { Name = "x" };
        (source.Restrictions.NoDataEdits, source.Restrictions.NoStructureChanges, source.Restrictions.NoScripts, source.Restrictions.NoImport).ShouldBe((false, false, false, false));
        (source.Explain.Buffers, source.Explain.Verbose, source.Explain.Settings).ShouldBe((false, false, false));
        var restricted = source with { Restrictions = new ConnectionRestrictions { NoDataEdits = true, NoImport = true }, Explain = new ExplainDefaults { Buffers = true, Verbose = true, Settings = true } };
        (restricted.Restrictions.NoDataEdits, restricted.Restrictions.NoImport, restricted.Explain.Settings).ShouldBe((true, true, true));
        var type = new ConnectionType { Name = "Stage" };
        (type.WatermarkText, type.WatermarkSize, type.WatermarkColor).ShouldBe(((string?)null, 44d, (string?)null));
        (type with { WatermarkText = "STAGE", WatermarkSize = 60, WatermarkColor = "#FF0000" }).WatermarkSize.ShouldBe(60);
    }

    [Fact]
    [Feature("EDIT-0064", "EDIT-0242")]
    public void Local_history_keeps_compares_and_trims_versions()
    {
        var keep = 3;
        var history = new LocalHistory(_dir.Combine("local"), () => keep);
        history.Versions("console:a").ShouldBeEmpty();
        var t = DateTimeOffset.UnixEpoch;
        history.Save("console:a", "SELECT 1", t);
        history.Save("console:a", "SELECT 1", t.AddMinutes(1)).Count.ShouldBe(1);
        history.Save("console:a", "SELECT 1", t.AddMinutes(1), "kept").Count.ShouldBe(2);
        history.Save("console:a", "SELECT 2", t.AddMinutes(2));
        history.Save("console:a", "SELECT 3", t.AddMinutes(3));
        var versions = history.Versions("console:a");
        versions.Select(v => v.Text).ShouldBe(["SELECT 3", "SELECT 2", "SELECT 1"]);
        versions[^1].Label.ShouldBe("kept");
        keep = 0;
        history.Save("console:a", "SELECT 4", t.AddMinutes(4)).Select(v => v.Text).ShouldBe(["SELECT 4", "SELECT 1"]);
        File.WriteAllText(Directory.GetFiles(_dir.Combine("local"))[0], "{ broken");
        history.Versions("console:a").ShouldBeEmpty();
        File.WriteAllText(Directory.GetFiles(_dir.Combine("local"))[0], "null");
        history.Versions("console:a").ShouldBeEmpty();

        LocalHistory.Compare("a\nb\nc", "a\nc\nd").ShouldBe("  a\n- b\n  c\n+ d");
        LocalHistory.Compare("x", "y").ShouldBe("+ y\n- x");
    }

    [Fact]
    [Feature("EDIT-0211")]
    public void Changed_lines_mark_new_and_edited_lines_and_where_lines_were_removed()
    {
        LocalHistory.ChangedLines("a\nb\nc", "a\nb\nc").ShouldBeEmpty();
        LocalHistory.ChangedLines("a\nb\nc", "a\nX\nc").Order().ShouldBe([1]);
        LocalHistory.ChangedLines("a\nb\nc", "a\nc").Order().ShouldBe([1]); // the line after the gap
        LocalHistory.ChangedLines("a\nb", "a").Order().ShouldBe([0]); // removed at the end: the last line
        LocalHistory.ChangedLines("a", "a\nb\nc").Order().ShouldBe([1, 2]);
        LocalHistory.ChangedLines("a\nb", "c", maxLines: 1).ShouldBeEmpty("too long to compare");
        LocalHistory.ChangedLines("a", "b\nc", maxLines: 1).ShouldBeEmpty();
        Should.Throw<ArgumentNullException>(() => LocalHistory.ChangedLines(null!, "a"));
        Should.Throw<ArgumentNullException>(() => LocalHistory.ChangedLines("a", null!));
    }

    [Fact]
    [Feature("EXEC-0033", "EXEC-0034", "EXEC-0036")]
    public void Run_configurations_plan_before_launch_tasks_and_compound_members()
    {
        RunConfiguration C(string name, string[]? before = null, string[]? members = null) =>
            new() { Name = name, Sql = $"SELECT '{name}'", Before = [.. before ?? []], Members = [.. members ?? []] };
        var all = new List<RunConfiguration>
        {
            C("seed"),
            C("load", before: ["seed"]),
            C("check", before: ["load", "missing"]),
            C("all", members: ["load", "check", "seed"]),
            C("loop", before: ["loop2"]),
            C("loop2", before: ["loop"]),
        };
        RunConfiguration.Plan("check", all).Select(c => c.Name).ShouldBe(["seed", "load", "check"]);
        RunConfiguration.Plan("ALL", all).Select(c => c.Name).ShouldBe(["seed", "load", "check"]);
        RunConfiguration.Plan("loop", all).Select(c => c.Name).ShouldBe(["loop2", "loop"]);
        RunConfiguration.Plan("nothing", all).ShouldBeEmpty();
        all[3].IsCompound.ShouldBeTrue();
        all[0].Script().ShouldBe("SELECT 'seed'");
        new RunConfiguration().Script().ShouldBe(string.Empty);
        var file = Path.Combine(Path.GetTempPath(), $"dude-run-{Guid.NewGuid():N}.sql");
        File.WriteAllText(file, "SELECT 2");
        try
        {
            new RunConfiguration { ScriptFile = file, Sql = "SELECT 1" }.Script().ShouldBe("SELECT 2");
        }
        finally
        {
            File.Delete(file);
        }

        Should.Throw<ArgumentNullException>(() => RunConfiguration.Plan("x", null!));
    }
}

internal sealed class ManualClock : TimeProvider
{
    public DateTimeOffset Now { get; set; } = DateTimeOffset.UnixEpoch;

    public override DateTimeOffset GetUtcNow() => Now;
}

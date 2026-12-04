using Dude.Core.Execution;
using Dude.Core.Files;
using Dude.Core.History;
using Dude.Sql.Analysis;

namespace Dude.Core.Tests;

public class FrontMatterTests
{
    [Fact]
    [Feature("EDIT-0106")]
    public void A_header_in_a_block_or_line_comments_names_attaches_and_runs_the_file()
    {
        var block = FrontMatter.Parse("""

            /*---
            title: Monthly "report"
            description: Orders per month
            icon: Chart
            run: true
            datasource: Shop
            database: shop
            schema: sales
            no colon here
            ---*/
            select 1;
            """);
        block.Title.ShouldBe("Monthly \"report");
        block.Description.ShouldBe("Orders per month");
        block.Icon.ShouldBe("Chart");
        block.Run.ShouldBeTrue();
        block.DataSource.ShouldBe("Shop");
        block.Database.ShouldBe("shop");
        block.Schema.ShouldBe("sales");
        block.IsEmpty.ShouldBeFalse();

        var lines = FrontMatter.Parse("-- ---\r\n-- title: 'Lines'\r\n-- run: yes\r\n   plain: value\r\n-- ---\r\nselect 2;");
        lines.Title.ShouldBe("Lines");
        lines.Run.ShouldBeTrue();
        lines.Values["plain"].ShouldBe("value");
        FrontMatter.Parse("-----\n-- run: no\n-----").Run.ShouldBeFalse();
        FrontMatter.Parse("/* ---\nrun: TRUE\n--- */").Run.ShouldBeTrue();
        FrontMatter.Parse("select 1;").ShouldBeSameAs(FrontMatter.Empty);
        FrontMatter.Parse(string.Empty).IsEmpty.ShouldBeTrue();
        FrontMatter.Empty.Title.ShouldBeNull();
        FrontMatter.Empty.Run.ShouldBeFalse();
        Should.Throw<ArgumentNullException>(() => FrontMatter.Parse(null!));

        var written = FrontMatter.Write([new("title", "T"), new("schema", " "), new("datasource", "Shop")]);
        written.ShouldBe($"/*---{Environment.NewLine}title: T{Environment.NewLine}datasource: Shop{Environment.NewLine}---*/{Environment.NewLine}");
        FrontMatter.Parse(written).DataSource.ShouldBe("Shop");
        Should.Throw<ArgumentNullException>(() => FrontMatter.Write(null!));
    }
}

public class EditorConfigTests : IDisposable
{
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    [Fact]
    [Feature("EDIT-0044")]
    public void Rules_come_from_the_nearest_files_up_to_the_root_one()
    {
        File.WriteAllText(_dir.Combine(".editorconfig"), """
            root = true
            # comment
            ; also a comment
            [*]
            indent_style = space
            indent_size = 4
            end_of_line = lf
            [*.{sql,md}]
            trim_trailing_whitespace = true
            insert_final_newline = true
            [/scripts/**.sql]
            indent_size = 2
            [bad[]
            charset = latin1
            not a pair
            """);
        Directory.CreateDirectory(_dir.Combine("scripts", "deep"));
        File.WriteAllText(_dir.Combine("scripts", "deep", ".editorconfig"), "[*.sql]\nend_of_line = crlf\ncharset = utf-8\n");
        var rules = EditorConfig.Resolve(_dir.Combine("scripts", "deep", "q.sql"));
        rules.ShouldBe(new EditorConfigRules { IndentStyle = "space", IndentSize = 2, EndOfLine = "crlf", Charset = "utf-8", TrimTrailingWhitespace = true, InsertFinalNewline = true });
        rules.Summary.ShouldBe("2 spaces · CRLF · utf-8");
        rules.Indent.ShouldBe("  ");

        var top = EditorConfig.Resolve(_dir.Combine("notes.txt"));
        top.TrimTrailingWhitespace.ShouldBeNull();
        top.IndentSize.ShouldBe(4);
        EditorConfig.Resolve(_dir.Combine("readme.md")).InsertFinalNewline.ShouldBe(true);

        File.WriteAllText(_dir.Combine("scripts", ".editorconfig"), "[*]\nindent_style = tab\ntab_width = 8\ninsert_final_newline = false\n");
        var tabs = EditorConfig.Resolve(_dir.Combine("scripts", "x.txt"));
        tabs.Indent.ShouldBe("\t");
        tabs.Summary.ShouldBe("tab · LF");
        tabs.InsertFinalNewline.ShouldBe(false);
        EditorConfigRules.None.Summary.ShouldBeEmpty();
        EditorConfigRules.None.Indent.ShouldBe("    ");
        Should.Throw<ArgumentException>(() => EditorConfig.Resolve(" "));

        EditorConfig.Matches("*.sql", "a/b.sql").ShouldBeTrue();
        EditorConfig.Matches("/top.sql", "top.sql").ShouldBeTrue();
        EditorConfig.Matches("a/?.sql", "a/b.sql").ShouldBeTrue();
        EditorConfig.Matches("{x,y}}", "x}").ShouldBeTrue();
        EditorConfig.Matches("[ab].sql", "a.sql").ShouldBeTrue();
        EditorConfig.Matches("[", "x").ShouldBeFalse();
    }

    [Fact]
    [Feature("EDIT-0044", "EDIT-0063")]
    public void Saving_applies_trailing_space_line_end_and_final_newline_rules()
    {
        var rules = new EditorConfigRules { TrimTrailingWhitespace = true, InsertFinalNewline = true, EndOfLine = "crlf" };
        rules.Apply("a  \nb\t\r\nc").ShouldBe("a\r\nb\r\nc\r\n");
        (rules with { EndOfLine = "cr" }).Apply("a\nb").ShouldBe("a\rb\r");
        (rules with { EndOfLine = "lf" }).Apply("a\r\nb\n").ShouldBe("a\nb\n");
        (rules with { EndOfLine = null }).Apply("a \r\nb").ShouldBe("a\r\nb\r\n");
        EditorConfigRules.None.Apply("a  \nb").ShouldBe("a  \nb");
        rules.Apply(string.Empty).ShouldBeEmpty();
        Should.Throw<ArgumentNullException>(() => rules.Apply(null!));
    }
}

public class MarkdownTests
{
    [Fact]
    [Feature("EDIT-0073", "EDIT-0074", "EDIT-0016")]
    public void Blocks_and_inline_styles_are_read()
    {
        var blocks = Markdown.Parse("""
            # Title *one*
            Some **bold** and `code`,
            continued with ==marked== and [a link](https://x.y).

            - item
              - nested
            1. first
            > quoted _text_
            ***
            ```sql
            select 1;
            ```
            #not a heading
            unclosed **bold and [link]( and `tick
            """);
        blocks.Select(b => b.Kind).ShouldBe([MarkdownBlockKind.Heading, MarkdownBlockKind.Paragraph, MarkdownBlockKind.Bullet, MarkdownBlockKind.Bullet,
            MarkdownBlockKind.Numbered, MarkdownBlockKind.Quote, MarkdownBlockKind.Rule, MarkdownBlockKind.Code, MarkdownBlockKind.Paragraph]);
        blocks[0].Level.ShouldBe(1);
        blocks[0].Spans.ShouldBe([new MarkdownSpan("Title ", MarkdownStyle.Plain), new MarkdownSpan("one", MarkdownStyle.Italic)]);
        blocks[1].Spans.Select(s => s.Style).ShouldBe([MarkdownStyle.Plain, MarkdownStyle.Bold, MarkdownStyle.Plain, MarkdownStyle.Code, MarkdownStyle.Plain,
            MarkdownStyle.Highlight, MarkdownStyle.Plain, MarkdownStyle.Link, MarkdownStyle.Plain]);
        blocks[1].Spans[7].Url.ShouldBe("https://x.y");
        blocks[3].Level.ShouldBe(1);
        blocks[4].Marker.ShouldBe("1.");
        blocks[5].Text.ShouldBe("quoted text");
        blocks[7].Text.ShouldBe("select 1;");
        blocks[7].Marker.ShouldBe("sql");
        blocks[8].Text.ShouldBe("#not a heading unclosed **bold and [link]( and `tick");
        Markdown.Parse("12 apples").Single().Kind.ShouldBe(MarkdownBlockKind.Paragraph);
        Markdown.Parse("3.x").Single().Kind.ShouldBe(MarkdownBlockKind.Paragraph);
        Markdown.Parse("```\nnever closed").Single().Code.ShouldBe("never closed");
        Should.Throw<ArgumentNullException>(() => Markdown.Parse(null!));
        Should.Throw<ArgumentNullException>(() => Markdown.Inline(null!));
    }

    [Fact]
    [Feature("EDIT-0016")]
    public void The_highlight_shortcut_marks_and_unmarks_the_selection()
    {
        Markdown.ToggleHighlight("a word here", 2, 4).ShouldBe(("a ==word== here", 2, 8));
        Markdown.ToggleHighlight("a ==word== here", 2, 8).ShouldBe(("a word here", 2, 4));
        Markdown.ToggleHighlight("abc", 5, 9).ShouldBe(("abc====", 3, 4));
        Should.Throw<ArgumentNullException>(() => Markdown.ToggleHighlight(null!, 0, 0));
    }
}

public class GitStatusTests
{
    [Fact]
    [Feature("EDIT-0020")]
    public void Porcelain_status_becomes_a_state_per_file()
    {
        var root = Path.GetFullPath("/repo");
        var states = GitStatus.Parse(" M a.sql\n?? new.sql\r\nA  added.sql\nR  old.sql -> moved.sql\n D gone.sql\nUU both.sql\nAA twice.sql\n\"x\"\n?? \"with space.sql\"\n", root);
        states[Path.Combine(root, "a.sql")].ShouldBe(GitState.Modified);
        states[Path.Combine(root, "new.sql")].ShouldBe(GitState.Untracked);
        states[Path.Combine(root, "added.sql")].ShouldBe(GitState.Added);
        states[Path.Combine(root, "moved.sql")].ShouldBe(GitState.Renamed);
        states[Path.Combine(root, "gone.sql")].ShouldBe(GitState.Deleted);
        states[Path.Combine(root, "both.sql")].ShouldBe(GitState.Conflicted);
        states[Path.Combine(root, "twice.sql")].ShouldBe(GitState.Conflicted);
        states[Path.Combine(root, "with space.sql")].ShouldBe(GitState.Untracked);
        Should.Throw<ArgumentNullException>(() => GitStatus.Parse(null!, root));
    }

    [Fact]
    [Feature("EDIT-0020")]
    public void Status_is_read_with_git_and_is_empty_outside_a_repository()
    {
        var runner = new FakeRunner();
        runner.Respond = (_, args) => args[2] switch
        {
            "rev-parse" => (0, "/repo\n"),
            _ => (0, "?? q.sql\n"),
        };
        GitStatus.Read("/repo/sub", runner).Keys.ShouldBe([Path.GetFullPath("/repo/q.sql")]);
        runner.Calls[1].Args.ShouldContain("--porcelain=v1");

        runner.Respond = (_, args) => args[2] == "rev-parse" ? (0, "/repo") : (128, string.Empty);
        GitStatus.Read("/repo", runner).ShouldBeEmpty();
        runner.Respond = (_, _) => (128, "fatal: not a git repository");
        GitStatus.Read("/tmp", runner).ShouldBeEmpty();
        runner.Respond = (_, _) => (0, " ");
        GitStatus.Read("/tmp", runner).ShouldBeEmpty();
        runner.Respond = (_, _) => null;
        GitStatus.Read("/tmp", runner).ShouldBeEmpty();
        Should.Throw<ArgumentException>(() => GitStatus.Read(" ", runner));
        Should.Throw<ArgumentNullException>(() => GitStatus.Read("/tmp", null!));
    }
}

public class ScriptAttachmentTests : IDisposable
{
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    [Fact]
    [Feature("EDIT-0024", "EDIT-0081")]
    public void Files_remember_their_data_source_by_path_and_keep_it_when_moved()
    {
        var store = new ScriptAttachments(_dir.Combine("data", "attachments.json"));
        var id = Guid.NewGuid();
        store.Get(_dir.Combine("a.sql")).ShouldBeNull();
        store.Set(_dir.Combine("a.sql"), id);
        new ScriptAttachments(store.File).Get(_dir.Combine("a.sql")).ShouldBe(id);
        store.Move(_dir.Combine("a.sql"), _dir.Combine("b.sql"));
        store.Get(_dir.Combine("a.sql")).ShouldBeNull();
        store.Get(_dir.Combine("b.sql")).ShouldBe(id);
        store.Move(_dir.Combine("none.sql"), _dir.Combine("c.sql"));
        store.Get(_dir.Combine("c.sql")).ShouldBeNull();
        store.Set(_dir.Combine("b.sql"), null);
        new ScriptAttachments(store.File).Get(_dir.Combine("b.sql")).ShouldBeNull();
        File.WriteAllText(store.File, "null");
        new ScriptAttachments(store.File).Get(_dir.Combine("b.sql")).ShouldBeNull();
    }
}

public class ExecutionPermissionTests
{
    private static StatementInfo Info(string sql) => StatementAnalyzer.Analyze(sql, new Sdk.Dialects.SqlDialect { Name = "SQL" });

    [Fact]
    [Feature("EXEC-0110")]
    public void Each_connection_type_allows_confirms_or_denies_each_kind_of_statement()
    {
        var settings = new PermissionSettings
        {
            Rules = [new PermissionRule { ConnectionType = "Production", DataChange = PermissionAction.Confirm, Structure = PermissionAction.Deny, Other = PermissionAction.Confirm }],
        };
        ExecutionPermissions.For(settings, "Development").ShouldBeNull();
        var production = ExecutionPermissions.For(settings, "production").ShouldNotBeNull();
        production(Info("select 1")).ShouldBe(PermissionAction.Allow);
        production(Info("update t set a = 1")).ShouldBe(PermissionAction.Confirm);
        production(Info("drop table t")).ShouldBe(PermissionAction.Deny);
        production(Info("vacuum")).ShouldBe(PermissionAction.Confirm);
        ExecutionPermissions.KindOf(Info("begin")).ShouldBe(PermissionKind.Other);
        ExecutionPermissions.KindOf(Info(string.Empty)).ShouldBe(PermissionKind.Query);
        ExecutionPermissions.VerbOf(Info("drop table t")).ShouldBe("DROP");
        ExecutionPermissions.VerbOf(Info(string.Empty)).ShouldBe("STATEMENT");
        settings.ConfirmCodeObjects.ShouldBeFalse();
        var shell = new Settings.TerminalProfile();
        (shell.Name, shell.Command, shell.Arguments).ShouldBe((string.Empty, string.Empty, string.Empty));
        new Settings.AppSettings().Terminal.Profiles.ShouldBeEmpty();
        Should.Throw<ArgumentNullException>(() => ExecutionPermissions.For(null!, "x"));
        Should.Throw<ArgumentNullException>(() => ExecutionPermissions.KindOf(null!));
    }
}

public class PermissionRunTests
{
    private static async Task<List<Dude.Core.Execution.ScriptEvent>> Run(string script, ScriptedHost host, Func<StatementInfo, PermissionAction> permission)
    {
        var runner = new ScriptRunner(new FakeSession(), new Sdk.Dialects.SqlDialect { Name = "SQL" });
        var events = new List<ScriptEvent>();
        await foreach (var e in runner.RunAsync(script, new RunOptions { Permission = permission, OnError = ErrorPolicy.Continue }, host, TestContext.Current.CancellationToken))
        {
            events.Add(e);
        }

        return events;
    }

    [Fact]
    [Feature("EXEC-0110")]
    public async Task The_runner_refuses_denied_statements_and_asks_before_confirmed_ones()
    {
        var host = new ScriptedHost { Confirm = false };
        var events = await Run("select 1; drop table t; update t set a = 1 where a = 2;", host, info => info.Kind switch
        {
            StatementKind.Structure => PermissionAction.Deny,
            StatementKind.DataChange => PermissionAction.Confirm,
            _ => PermissionAction.Allow,
        });
        var finished = events.OfType<StatementFinished>().ToList();
        finished.Select(f => f.Status).ShouldBe([RunStatus.Succeeded, RunStatus.Blocked, RunStatus.Blocked]);
        finished[1].Error!.Text.ShouldContain("do not allow DROP");
        finished[2].Error!.Text.ShouldContain("declined");
        host.Confirmations.Single().Reason.ShouldContain("ask before UPDATE");

        host.Confirm = true;
        (await Run("update t set a = 1 where a = 2;", host, _ => PermissionAction.Confirm)).OfType<StatementFinished>().Single().Status.ShouldBe(RunStatus.Succeeded);
    }
}

public class CoverageEdgeTests : IDisposable
{
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    [Fact]
    [Feature("EDIT-0044")]
    public void Editorconfig_reads_tab_widths_and_plain_commas_and_braces()
    {
        File.WriteAllText(_dir.Combine(".editorconfig"), "root = true\n[*]\nindent_size = tab\ntab_width = 8\n");
        EditorConfig.Resolve(_dir.Combine("a.sql")).IndentSize.ShouldBe(8);
        File.WriteAllText(_dir.Combine(".editorconfig"), "root = true\n[*]\nindent_size = tab\n");
        EditorConfig.Resolve(_dir.Combine("a.sql")).IndentSize.ShouldBeNull();
        EditorConfig.Matches("a,b", "a,b").ShouldBeTrue(); // a comma outside braces is a comma
        EditorConfig.Matches("a}b", "a}b").ShouldBeTrue(); // so is a closing brace without an opening one
        EditorConfig.Matches("**.sql", "x/y.sql").ShouldBeTrue();
        EditorConfig.Matches("data*", "data_2026.sql").ShouldBeTrue(); // a single star at the end
    }

    [Fact]
    [Feature("ADMN-0028")]
    public void A_policy_read_without_a_problem_list_still_skips_bad_entries()
    {
        var policy = Settings.AdminPolicy.From(System.Text.Json.Nodes.JsonNode.Parse("""{ "restrictions": ["nonsense", "copy"], "exportDirectories": "/x" }""")!.AsObject());
        policy.Blocked.ShouldBe([Settings.Restriction.Copy]);
        policy.ExportDirectories.ShouldBeEmpty();
    }

    [Fact]
    [Feature("ADMN-0026", "ADMN-0027")]
    public void Unlocking_and_provisioning_tell_listeners_only_when_there_are_any()
    {
        var file = _dir.Combine("ds.json");
        var store = new Connections.DataSourceStore(file);
        store.Save(new Connections.DataSource { Name = "a" });
        store.Protect("pw");
        new Connections.DataSourceStore(file).Unlock("pw").ShouldBeTrue(); // nobody listening
        var admin = Directory.CreateDirectory(_dir.Combine("admin")).FullName;
        var changes = 0;
        store.Changed += (_, _) => changes++;
        store.LoadProvisioned(admin);
        changes.ShouldBe(1);
    }
}

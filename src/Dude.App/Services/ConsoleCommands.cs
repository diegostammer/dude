using Dude.App.Localization;
using Dude.App.ViewModels;
using Dude.Core.Commands;
using Dude.Sql.Editing;
using Ids = Dude.Core.Commands.ConsoleCommandIds;

namespace Dude.App.Services;

/// <summary>
/// Registers the query console's actions as commands, so that they are rebindable in the keymap, searchable in the
/// palette and the same whether started from a shortcut, a menu or the palette. Database actions run on the active
/// console; editor actions only while its SQL editor has the keyboard focus.
/// </summary>
public static class ConsoleCommands
{
    public static void Register(AppServices services, Func<MainWindowViewModel> active)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(active);
        var loc = Loc.Instance;
        QueryConsoleViewModel? Console() => active().Factory.ActiveDocument as QueryConsoleViewModel;
        void Register(string id, string titleKey, Func<QueryConsoleViewModel, bool> can, Action<QueryConsoleViewModel> run, string[] keywords) =>
            services.Commands.Register(new CommandDefinition(id, loc[titleKey], loc["Cat.Database"], () => run(Console()!))
            {
                Keywords = keywords,
                CanExecute = () => Console() is { } console && can(console),
            });
        void Db(string id, string titleKey, Action<QueryConsoleViewModel> run, params string[] keywords) => Register(id, titleKey, _ => true, run, keywords);
        void Editor(string id, string titleKey, Action<QueryConsoleViewModel> run, params string[] keywords) => Register(id, titleKey, c => c.IsEditorFocused, run, keywords);

        // Scratch files: throw-away .sql files kept outside any workspace.
        services.Commands.Register(new CommandDefinition(Ids.NewScratch, loc["Console.NewScratch"], loc["Cat.File"], () =>
        {
            var folder = Path.Combine(services.Paths.Data, "scratches");
            Directory.CreateDirectory(folder);
            var n = 1;
            string path;
            do
            {
                path = Path.Combine(folder, $"scratch_{n++}.sql");
            }
            while (File.Exists(path));

            File.WriteAllText(path, string.Empty);
            active().OpenFiles([path]);
        })
        {
            Keywords = ["scratch", "buffer", "temporary"],
        });

        // Bookmarks of every open console, found by Search everywhere.
        services.Search.Add(new Dude.Core.Search.ItemSearchProvider(Dude.Core.Search.SearchResultKind.File, () =>
            from console in active().Factory.OpenDocuments.OfType<QueryConsoleViewModel>()
            from line in console.Bookmarks.Order()
            select new Dude.Core.Search.SearchItem(loc.Format("Console.BookmarkAt", line, console.Title ?? console.Id), console.LineText(line), () =>
            {
                active().Factory.Show(console);
                console.GoToLine(line);
            })
            {
                Keywords = ["bookmark"],
            }));

        Db(Ids.RunInNewTab, "Console.RunNewTab", c => c.RunInNewTabCommand.Execute(null), "execute", "keep results");
        Db(Ids.RunAndAdvance, "Console.RunAndAdvance", c => c.RunAndAdvanceCommand.Execute(null), "execute", "step");
        Db(Ids.RunChoose, "Console.RunChoose", c => c.ChooseAndRunCommand.Execute(null), "execute", "subquery", "current statement", "choose");
        Register(Ids.Snippets, "Snippets.Title", _ => true, c => c.ShowSnippets = !c.ShowSnippets, ["snippet", "template", "shared", "clipboard"]);
        Register(Ids.ContextHelp, "Console.ContextHelp", c => c.HasServerHelp, c => _ = c.ShowHelpAtCaretAsync(), ["documentation", "reference", "quick doc", "manual"]);
        services.Commands.Register(new CommandDefinition(Ids.ServerHelp, loc["Help.Browse"], loc["Cat.Help"], () => active().OpenServerHelp(SourceOf()!))
        {
            Keywords = ["documentation", "reference", "manual", "mysql", "mariadb", "topics"],
            CanExecute = () => SourceOf() is { } source && ServerHelp.Supports(source),
        });
        Db(Ids.Explain, "Console.Explain", c => c.ExplainCommand.Execute(null), "plan", "explain");
        Db(Ids.ExplainAnalyze, "Console.ExplainAnalyze", c => c.ExplainAnalyzeCommand.Execute(null), "plan", "analyze", "profile");
        Db(Ids.PreviewChanges, "Console.PreviewChanges", c => c.PreviewChangesCommand.Execute(null), "dry run", "update", "delete");
        Db(Ids.Evaluate, "Console.Evaluate", c => c.EvaluateCommand.Execute(null), "expression", "calculate");
        Db(Ids.CopyOneLine, "Console.CopyOneLine", c => c.CopyOneLine(), "minify", "compact");
        Db(Ids.NextStatement, "Console.NextStatement", c => c.NextStatement(), "navigate");
        Db(Ids.PreviousStatement, "Console.PreviousStatement", c => c.PreviousStatement(), "navigate");
        Db(Ids.SelectStatement, "Console.SelectStatement", c => c.SelectStatement(), "extend selection");
        Db(Ids.HistoryPrevious, "Console.HistoryPrevious", c => c.HistoryPrevious(), "recall");
        Db(Ids.HistoryNext, "Console.HistoryNext", c => c.HistoryNext(), "recall");
        Editor(Ids.Complete, "Console.Complete", c => c.RequestEditorAction(EditorAction.Complete), "autocomplete", "suggest");
        Editor(Ids.Find, "Console.Find", c => c.RequestEditorAction(EditorAction.Find), "search", "replace");
        Editor(Ids.PasteFromStack, "Console.PasteFromStack", c => c.PasteFromStack(), "clipboard history", "paste");
        Editor(Ids.EditInsertValues, "Console.EditInsertValues", c => c.EditInsertValues(), "insert", "grid", "table");
        Editor(Ids.Morph, "Console.Morph", c => c.MorphSelection(), "list", "quote", "delimit");
        Editor(Ids.ToggleComment, "Console.ToggleComment", c => c.ToggleComment(), "uncomment");
        Editor(Ids.UpperCase, "Console.UpperCase", c => c.ChangeCase(upper: true), "case");
        Editor(Ids.LowerCase, "Console.LowerCase", c => c.ChangeCase(upper: false), "case");
        Editor(Ids.TrimLines, "Console.TrimLines", c => c.TrimLines(), "whitespace");
        Editor(Ids.KeywordsUpper, "Console.KeywordsUpper", c => c.RecaseKeywords(upper: true), "case", "capitalize");
        Editor(Ids.KeywordsLower, "Console.KeywordsLower", c => c.RecaseKeywords(upper: false), "case");
        Editor(Ids.RemoveInvisible, "Console.RemoveInvisible", c => c.RemoveInvisible(), "zero-width", "control characters", "whitespace");
        Editor(Ids.WordWrap, "Console.WordWrap", c => c.WordWrap = !c.WordWrap, "wrap lines");
        Editor(Ids.EditorZoomIn, "Console.ZoomIn", c => c.ZoomEditor(+1), "font size", "bigger");
        Editor(Ids.EditorZoomOut, "Console.ZoomOut", c => c.ZoomEditor(-1), "font size", "smaller");
        Editor(Ids.EditorZoomReset, "Console.ZoomReset", c => c.ZoomEditor(0), "font size");
        Editor(Ids.InList, "Console.InList", c => c.ToInList(), "values");
        Editor(Ids.RemoveComments, "Console.RemoveComments", c => c.RemoveComments(), "strip");
        Editor(Ids.Compact, "Console.Compact", c => c.Compact(), "minify", "one line");
        Editor(Ids.InsertUuid, "Console.InsertUuid", c => c.InsertUuid(), "guid");
        Editor(Ids.CopyCSharp, "Console.CopyCSharp", c => c.CopyAsCode(CodeLanguage.CSharp), "string literal");
        Editor(Ids.CopyJava, "Console.CopyJava", c => c.CopyAsCode(CodeLanguage.Java), "string literal");
        Editor(Ids.CopyJavaScript, "Console.CopyJavaScript", c => c.CopyAsCode(CodeLanguage.JavaScript), "string literal");
        Editor(Ids.CopyPython, "Console.CopyPython", c => c.CopyAsCode(CodeLanguage.Python), "string literal");
        Editor(Ids.NextOccurrence, "Console.NextOccurrence", c => c.GoToOccurrence(forward: true), "word");
        Editor(Ids.PreviousOccurrence, "Console.PreviousOccurrence", c => c.GoToOccurrence(forward: false), "word");
        Editor(Ids.ToggleBookmark, "Console.ToggleBookmark", c => c.ToggleBookmarkAtCaret(), "mark");
        Editor(Ids.NextBookmark, "Console.NextBookmark", c => c.GoToNextBookmark(), "mark");
        Editor(Ids.WordPartLeft, "Console.WordPartLeft", c => c.MoveByWordPart(forward: false), "camel", "caret");
        Editor(Ids.WordPartRight, "Console.WordPartRight", c => c.MoveByWordPart(forward: true), "camel", "caret");
        Editor(Ids.LookUpObject, "Console.LookUp", c => c.LookUpObject(), "go to declaration", "find in explorer", "navigate");
        Editor(Ids.GoToDefinition, "Console.GoToDefinition", c => _ = c.GoToDefinitionAsync(peek: false), "ddl", "source", "open definition", "navigate");
        Editor(Ids.PeekDefinition, "Console.PeekDefinition", c => _ = c.GoToDefinitionAsync(peek: true), "ddl", "source", "inline", "navigate");
        Editor(Ids.AddCaretAbove, "Console.AddCaretAbove", c => c.AddCaretVertical(-1), "multiple carets", "multi-cursor");
        Editor(Ids.AddCaretBelow, "Console.AddCaretBelow", c => c.AddCaretVertical(1), "multiple carets", "multi-cursor");
        Editor(Ids.SelectNextOccurrence, "Console.SelectNextOccurrence", c => c.SelectNextOccurrence(), "multiple carets", "multi-cursor");
        Editor(Ids.InsertTemplate, "Console.InsertTemplate", c => c.RequestEditorAction(EditorAction.Templates), "snippet", "live template");
        Editor(Ids.SaveTemplate, "Console.SaveTemplate", c => _ = c.SaveSelectionAsTemplateAsync(), "snippet", "live template");
        Editor(Ids.ParameterInfo, "Console.ParameterInfo", c => c.ShowParameterInfo(), "signature", "arguments", "intellisense");
        Editor(Ids.QuickInfo, "Console.QuickInfo", c => c.ShowQuickInfo(), "type", "declaration", "hover", "intellisense");
        Editor(Ids.MatchingBracket, "Console.MatchingBracket", c => c.GoToMatchingBracket(), "brace", "parenthesis", "begin end");
        Editor(Ids.NavigateBack, "Console.NavigateBack", c => c.NavigateBack(), "previous edit", "last change");
        Editor(Ids.NavigateForward, "Console.NavigateForward", c => c.NavigateForward(), "next edit");
        Editor(Ids.FindInSelection, "Console.FindInSelection", c => c.FindInSelection(), "replace in selection", "regex");
        Editor(Ids.CompleteWord, "Console.CompleteWord", c => c.RequestEditorAction(EditorAction.CompleteWord), "autocomplete", "intellisense");
        Db(Ids.RefreshIntelliSense, "Console.RefreshIntelliSense", c => _ = c.RefreshIntelliSenseAsync(), "metadata", "cache", "reload", "intellisense");
        Editor(Ids.SurroundWith, "Console.SurroundWith", c => c.RequestEditorAction(EditorAction.Surround), "snippet", "wrap", "begin end", "try catch");
        Editor(Ids.SpecifyTemplateValues, "Templates.SpecifyValues", c => c.SpecifyTemplateValues(), "template", "parameters", "placeholders");
        Editor(Ids.CommentLines, "Console.CommentLines", c => c.CommentLines(), "comment out");
        Editor(Ids.UncommentLines, "Console.UncommentLines", c => c.UncommentLines(), "comment");
        Editor(Ids.IndentLines, "Console.IndentLines", c => c.IndentLines(), "indent");
        Editor(Ids.OutdentLines, "Console.OutdentLines", c => c.OutdentLines(), "unindent", "dedent");
        Editor(Ids.Tabify, "Console.Tabify", c => c.TabifyLines(), "tabs", "whitespace");
        Editor(Ids.Untabify, "Console.Untabify", c => c.UntabifyLines(), "spaces", "whitespace");
        Db(Ids.PrintScript, "Console.PrintScript", c => c.PrintScriptCommand.Execute(null), "pdf", "print");
        Db(Ids.ToggleResults, "Console.ToggleResults", c => c.ToggleResults(), "results pane", "hide", "show");
        Db(Ids.MaximizeResults, "Console.MaximizeResults", c => c.MaximizeResults(), "results pane", "full");
        Db(Ids.FocusResults, "Console.FocusResults", c => c.FocusResults(), "results pane", "keyboard");
        Db(Ids.RunToFile, "Console.RunToFile", c => c.RunToFileCommand.Execute(null), "csv", "stream", "save results");
        Db(Ids.ResultsToGrid, "Console.ResultsToGrid", c => c.SetDestination(ResultDestination.Grid), "results", "destination", "grid");
        Db(Ids.ResultsToText, "Console.ResultsToText", c => c.SetDestination(ResultDestination.Text), "results", "destination", "text");
        Db(Ids.ResultsToFile, "Console.ResultsToFile", c => c.SetDestination(ResultDestination.File), "results", "destination", "file");
        for (var number = 1; number <= Ids.QueryShortcutCount; number++)
        {
            var slot = number;
            services.Commands.Register(new CommandDefinition(Ids.QueryShortcut(slot), loc.Format("Console.QueryShortcut", slot), loc["Cat.Database"], () => _ = Console()!.RunQueryShortcutAsync(slot))
            {
                Keywords = ["query shortcut", "macro", "stored statement"],
                CanExecute = () => Console() is not null,
            });
        }

        Db(Ids.RunWithClient, "Console.RunWithClient", c => c.RunWithClientCommand.Execute(null), "psql", "native client", "command line");
        Db(Ids.RunParallel, "Console.RunParallel", c => c.RunParallelCommand.Execute(null), "concurrent", "parallel");
        Db(Ids.RunFile, "Console.RunFile", c => c.RunFileCommand.Execute(null), "large file", "script file");
        Db(Ids.SaveAsScript, "Console.SaveAsScript", c => c.SaveAsScriptCommand.Execute(null), "promote", "save console");
        Db(Ids.ExportNotebook, "Console.ExportNotebook", c => c.ExportNotebookCommand.Execute(null), "notebook", "jupyter", "ipynb");
        Db(Ids.SelectFirstRows, "Console.SelectFirstRows", c => c.SelectFirstRowsCommand.Execute(null), "quick action", "top");
        Db(Ids.CountRows, "Console.CountRows", c => c.CountRowsCommand.Execute(null), "quick action", "count");
        Db(Ids.VisualizePlan, "Console.VisualizePlan", c => c.VisualizePlan(), "explain", "paste", "json");
        Register(Ids.AnalyzeInTuningAdvisor, "Tuning.AnalyzeMenu", c => c.IsSqlServerConsole, c => c.AnalyzeInTuningAdvisor(), ["dta", "index", "tune", "hint"]);

        // The last script of the data source selected in the explorer (or of the active tab).
        Dude.Core.Connections.DataSource? SourceOf() =>
            active().Factory.Explorer.SelectedSource?.Source ?? (active().Factory.ActiveDocument as IDataSourceDocument)?.Source;
        services.Commands.Register(new CommandDefinition(Ids.OpenRecentScript, loc["Console.OpenRecentScript"], loc["Cat.Database"],
            () => active().OpenConsole(SourceOf()!, services.RecentScripts.Latest(SourceOf()!.Id)))
        {
            Keywords = ["last script", "recent", "reopen"],
            CanExecute = () => SourceOf() is { } source && services.RecentScripts.Latest(source.Id) is not null,
        });

        services.Commands.Register(new CommandDefinition(Ids.ShowHistory, loc["History.Title"], loc["Cat.View"], () => active().ShowTool("history"))
        {
            Keywords = ["queries", "recent", "sql log"],
        });
        services.Commands.Register(new CommandDefinition(Ids.ShowServices, loc["Services.Title"], loc["Cat.View"], () =>
        {
            active().ShowTool("services");
            active().Factory.ServicesTool.Refresh();
        })
        {
            Keywords = ["sessions", "connections", "clients"],
        });
        services.Commands.Register(new CommandDefinition(Ids.ShowDatabaseOutput, loc["DbOutput.Title"], loc["Cat.View"], () =>
        {
            active().ShowTool("dboutput");
            active().Factory.DatabaseOutputTool.Follow(active().Factory.ActiveDocument);
        })
        {
            Keywords = ["raise notice", "dbms output", "server output", "messages"],
        });
        services.Commands.Register(new CommandDefinition(Ids.ShowTemplates, loc["Templates.Title"], loc["Cat.View"], () =>
        {
            active().ShowTool("templates");
            active().Factory.TemplateExplorer.Refresh();
        })
        {
            Keywords = ["template explorer", "templates", "scripts"],
        });
        services.Commands.Register(new CommandDefinition(Ids.ShowBookmarks, loc["Bookmarks.Title"], loc["Cat.View"], () =>
        {
            active().ShowTool("bookmarks");
            active().Factory.Bookmarks.Refresh();
        })
        {
            Keywords = ["bookmarks window", "marks", "lines"],
        });
        services.Commands.Register(new CommandDefinition(Ids.ShowTodo, loc["Todo.Title"], loc["Cat.View"], () =>
        {
            active().ShowTool("todo");
            active().Factory.TodoTool.Refresh();
        })
        {
            Keywords = ["fixme", "comments", "tasks"],
        });
        services.Commands.Register(new CommandDefinition(Ids.ShowAuditLog, loc["Audit.Title"], loc["Cat.Database"], () => active().OpenAuditLog())
        {
            Keywords = ["audit", "tamper", "security"],
        });
    }
}

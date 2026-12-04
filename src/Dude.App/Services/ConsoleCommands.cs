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

        Db(Ids.RunInNewTab, "Console.RunNewTab", c => c.RunInNewTabCommand.Execute(null), "execute", "keep results");
        Db(Ids.RunAndAdvance, "Console.RunAndAdvance", c => c.RunAndAdvanceCommand.Execute(null), "execute", "step");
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
        Editor(Ids.ToggleComment, "Console.ToggleComment", c => c.ToggleComment(), "uncomment");
        Editor(Ids.UpperCase, "Console.UpperCase", c => c.ChangeCase(upper: true), "case");
        Editor(Ids.LowerCase, "Console.LowerCase", c => c.ChangeCase(upper: false), "case");
        Editor(Ids.TrimLines, "Console.TrimLines", c => c.TrimLines(), "whitespace");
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
        Editor(Ids.AddCaretAbove, "Console.AddCaretAbove", c => c.AddCaretVertical(-1), "multiple carets", "multi-cursor");
        Editor(Ids.AddCaretBelow, "Console.AddCaretBelow", c => c.AddCaretVertical(1), "multiple carets", "multi-cursor");
        Editor(Ids.SelectNextOccurrence, "Console.SelectNextOccurrence", c => c.SelectNextOccurrence(), "multiple carets", "multi-cursor");
        Editor(Ids.InsertTemplate, "Console.InsertTemplate", c => c.RequestEditorAction(EditorAction.Templates), "snippet", "live template");
        Editor(Ids.SaveTemplate, "Console.SaveTemplate", c => _ = c.SaveSelectionAsTemplateAsync(), "snippet", "live template");
        Db(Ids.PrintScript, "Console.PrintScript", c => c.PrintScriptCommand.Execute(null), "pdf", "print");
        Db(Ids.VisualizePlan, "Console.VisualizePlan", c => c.VisualizePlan(), "explain", "paste", "json");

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
        services.Commands.Register(new CommandDefinition(Ids.ShowAuditLog, loc["Audit.Title"], loc["Cat.Database"], () => active().OpenAuditLog())
        {
            Keywords = ["audit", "tamper", "security"],
        });
    }
}
